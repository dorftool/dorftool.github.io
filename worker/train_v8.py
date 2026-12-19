"""Paired evolution strategy, out-of-sample tournament and locked final comparison."""
import argparse
import ctypes
import os
import hashlib
import json
import time
from pathlib import Path
from datetime import datetime
from concurrent.futures import ProcessPoolExecutor, as_completed

for name in ('OMP_NUM_THREADS','MKL_NUM_THREADS','OPENBLAS_NUM_THREADS'):
    os.environ[name] = '1'
import numpy as np

ROOT = Path(__file__).resolve().parent
BASE = ROOT/'artifacts/v7_score_1217/candidate_000072.pt'
DIGEST = 'f1fa668809811b408f3f65d31ffa2479b565743b697967147f8b1d0acecbc091'
SCHEMA = 'v8-score-1'


def initialize(atlas=None):
    global fill, baseline
    from v7_worker import load, environment
    baseline = load(BASE)
    fill = environment()
    if atlas is not None:
        from v8_cuda import Atlas
        fill.atlas = Atlas(atlas)


def play(seed, weights):
    from v8_regions import FastGame
    from v8 import choose
    from survival_v61 import advance
    from train_v7 import trajectory
    if weights is not None and hasattr(fill,'atlas'):
        from v8_fast import Incremental as FastGame, choose
    g = FastGame(fill.rules,seed)
    g.reset()
    if weights is None:
        return trajectory(g,fill,baseline)[0]
    s = g.state
    wrong = changed = 0
    w = np.asarray(weights)
    heartbeat = time.monotonic()+30
    while s.tiles>0:
        choice = choose(g,fill,w)
        if choice is None:
            break
        batch,i,ref = choice
        wrong += int(batch[2][i,1]>0)
        changed += int(i!=ref)
        if advance(g,batch,i)[1]:
            break
        if time.monotonic()>=heartbeat and hasattr(fill,'atlas'):
            print(json.dumps(dict(live_seed=seed,worker=os.getpid(),placed=s.placed,
                                  score=s.score,remaining=s.tiles)),flush=True)
            heartbeat = time.monotonic()+30
    assert s.tiles == 40-s.placed+s.perfect+5*(s.completed+s.flags_closed)
    return dict(seed=seed,score=s.score,placed=s.placed,perfect=s.perfect,tasks=s.completed,
                flags=s.flags_closed,failed=s.failed,wrong=wrong,changed=changed,points=s.score)


def write(path, data):
    tmp = path.with_suffix('.tmp')
    tmp.write_text(json.dumps(data,allow_nan=False,indent=2),encoding='utf8')
    tmp.replace(path)


def rank(rows):
    x = np.array([r['score'] for r in rows])
    return float(.65*np.mean(x)+.35*np.median(x))


def evolve(center, noise, pairs):
    # Antithetic perturbations: the same opening for both policies in each pair.
    # Limit outliers in gradient estimates, never truncate a game or its report.
    gaps = (pairs[:,0,:]-pairs[:,1,:])/30000.
    grad = np.tanh(gaps).mean(1) @ noise / len(noise)
    step = .19*grad / max(.10,np.sqrt(np.mean(grad**2)))
    return np.clip(center+step,-2.5,2.5)


def run(a):
    from v8 import START, SCALE, NAMES
    from train_v7 import compare
    if hashlib.sha256(BASE.read_bytes()).hexdigest()!=DIGEST:
        raise ValueError('Baseline changed')
    root = a.folder
    root.mkdir(exist_ok=a.resume,parents=True)
    state_path = root/'last.json'
    sources = ['v8.py','v8_regions.py','train_v8.py','train_radius3_fast.py','survival_v61.py',
               'dll_simulator.py','game-generation-config.quest.raw.json','v7.py','train_v7.py',
               'train_radius3_v4.py','train_radius3_v41.py','survival_v6.py','dorfromantik_env.py']
    config = dict(schema=SCHEMA,base=DIGEST,seed=a.seed,seconds=a.seconds,features=list(NAMES),
                  hashes={k:hashlib.sha256((ROOT/k).read_bytes()).hexdigest() for k in sources},
                  workers=a.workers,directions=6,replicates=3,validation=12,selection=24,holdout=32)
    if a.cuda_atlas:
        for k in ('v8_fast.py','v8_cuda.py'):
            config['hashes'][k] = hashlib.sha256((ROOT/k).read_bytes()).hexdigest()
        config['atlas'] = 'cuda'
    if a.resume:
        state = json.loads(state_path.read_text())
        previous = state['config']
        if previous!=config and a.upgrade:
            import copy
            old = copy.deepcopy(config)
            old['hashes']['train_v8.py'] = '79548825c429e294e1f704ce8982993a56a59cbc39c7d53647c130492e85a9aa'
            old['workers'] = 4
            old.pop('atlas',None)
            for name in ('v8_fast.py','v8_cuda.py'):
                old['hashes'].pop(name,None)
            if old!=previous or 'trained' in state:
                raise ValueError('Not the expected V8 training checkpoint')
            write(root/'pre_acceleration.json',state)
            state['config'] = config
        if config!=state['config']:
            raise ValueError('Resume configuration mismatch')
    else:
        state = dict(config=config,elapsed=0,generation=0,center=[0.]*len(START),candidates=[])
        write(state_path,state)
        write(root/'config.json',config)
    cache = {}
    progress = root/'progress.jsonl'
    if a.resume and progress.exists():
        for line in progress.read_text(encoding='utf8').splitlines():
            item = json.loads(line)
            if 'row' in item:
                cache[item['tag'],item['row']['seed']] = item['row']
    offset = max(state['elapsed'],item['elapsed']) if cache else state['elapsed']
    if a.upgrade and cache and 'atlas' not in previous:
        first = json.loads(progress.open(encoding='utf8').readline())
        offset = max(offset,(datetime.now()-datetime.fromisoformat(first['at'])).total_seconds())
    start = time.monotonic()
    def elapsed():
        return round(offset+time.monotonic()-start,2)
    def log(**fields):
        line = json.dumps(dict(at=datetime.now().isoformat(timespec='seconds'),elapsed=elapsed(),**fields),
                          allow_nan=False)
        with progress.open('a',encoding='utf8') as out:
            print(line,file=out)
        print(line,flush=True)
    def save():
        state['elapsed'] = elapsed()
        write(state_path,state)
    atlas = None
    if a.cuda_atlas:
        from v8_cuda import build
        from survival_v61 import environment, torch
        atlas = root/'atlas'
        build(atlas,environment())
        log(cuda=torch.cuda.get_device_name(),atlas=str(atlas))
    if a.upgrade:
        write(root/'config.json',config)
        write(state_path,state)
    log(started=True,pid=os.getpid(),generation=state['generation'],budget=a.seconds,resume=a.resume,
        workers=a.workers,recovered=len(cache))
    with ProcessPoolExecutor(a.workers,initializer=initialize,initargs=(atlas,)) as pool:
        def games(specs):
            jobs = {}
            for tag,w,seeds in specs:
                for seed in seeds:
                    if (tag,seed) not in cache:
                        jobs[pool.submit(play,seed,w)] = tag,seed
            for job in as_completed(jobs):
                tag,seed = jobs[job]
                row = cache[tag,seed] = job.result()
                log(tag=tag,row=row,games=len(cache))
            return [[cache[tag,seed] for seed in seeds] for tag,w,seeds in specs]
        while (state['elapsed']<a.seconds or not state['candidates']) and 'trained' not in state:
            n = state['generation']+1
            rng = np.random.default_rng(a.seed+n)
            z = np.asarray(state['center'])
            noise = rng.normal(size=(6,len(z)))
            sigma = .70-.38*min(1,state['elapsed']/a.seconds)
            plans = []
            for j,u in enumerate(noise):
                first = 410000000+a.seed+18*n+3*j
                for sign in (1,-1):
                    w = START+SCALE*np.clip(z+sign*sigma*u,-3,3)
                    plans.append((f'train-{n}-{j}-{sign}',w.tolist(),range(first,first+3)))
            plan = dict(trials=[[k,w,list(s)] for k,w,s in plans])
            path = root/f'round_{n:04}.json'
            if path.exists() and json.loads(path.read_text())!=plan:
                raise ValueError('Recovered plan differs from cached trials')
            write(path,plan)
            rows = games(plans)
            y = np.array([[r['score'] for r in group] for group in rows]).reshape(6,2,3)
            z = evolve(z,noise,y)
            weights = (START+SCALE*z).tolist()
            log(generation=n,updated=True,mean=float(y.mean()),maximum=int(y.max()),weights=weights)
            # Common validation seeds: only search centres, not best single games.
            if n==1 or n%3==0 or elapsed()>=a.seconds:
                tag = f'candidate-{n}'
                val = games([(tag,weights,range(510000000+a.seed,510000012+a.seed))])[0]
                model = dict(schema=SCHEMA,tag=tag,weights=weights,validation=rank(val))
                write(root/f'{tag}.json',model)
                state['candidates'].append(model)
                log(candidate=tag,rank=model['validation'])
            state.update(generation=n,center=z.tolist())
            save()
        if 'trained' not in state:
            state['trained'] = elapsed()
            save()
        log(training_finished=state['generation'],training_seconds=state['trained'])
        shortlist = sorted(state['candidates'],key=lambda x:-x['validation'])[:4]
        seeds = range(610000000+a.seed,610000024+a.seed)
        table = games([(c['tag'],c['weights'],seeds) for c in shortlist])
        winner = shortlist[int(np.argmax(list(map(rank,table))))]
        write(root/'ranking.json',[dict(model=m,rank=rank(rows),rows=rows) for m,rows in zip(shortlist,table)])
        write(root/'best.json',winner)
        log(selected=winner['tag'])
        seeds = range(710000000+a.seed,710000032+a.seed)
        control,trial = games([('v7-72',None,seeds),(winner['tag'],winner['weights'],seeds)])
        result = compare(control,trial)
        result.update(model=winner,baseline_sha256=DIGEST)
        write(root/'comparison.json',result)
        log(finished=True,wins=result['wins'],losses=result['losses'],passed=result['passed'],
            v7=result['baseline']['mean'],v8=result['candidate']['mean'])

if __name__=='__main__':
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--folder',type=Path,required=True)
    p.add_argument('--workers',type=int,default=4)
    p.add_argument('--seconds',type=int,default=10800)
    p.add_argument('--seed',type=int,default=81218)
    p.add_argument('--resume',action='store_true')
    p.add_argument('--cuda-atlas',action='store_true')
    p.add_argument('--upgrade',action='store_true')
    a = p.parse_args()
    if a.upgrade and not a.resume:
        p.error('Upgrade requires --resume')
    if min(a.workers,a.seconds)<1 or not 1<=a.seed<10000000:
        p.error('Invalid parameters')
    if os.name=='nt' and not ctypes.windll.kernel32.SetThreadExecutionState(0x80000001):
        raise OSError('Unable to request system awake')
    try:
        run(a)
    finally:
        if os.name=='nt':
            ctypes.windll.kernel32.SetThreadExecutionState(0x80000000)
