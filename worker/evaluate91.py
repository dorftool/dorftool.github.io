"""Resumable, uncapped, paired V9.1 experiment. Never writes to the game."""
import train_v8 as t
import argparse,json,time,statistics
from pathlib import Path
ROOT=Path(__file__).resolve().parent
MODEL=ROOT/'artifacts/v81_soft_1218/best.json'
MODES=('baseline','expert','hybrid','balanced')

def setup():
    global legacy,fill,policy
    from survival_v6 import environment,torch
    from v8_cuda import Atlas
    from policy91 import supply
    from generation_v9 import Rules9
    from policy81 import Policy
    from policy82 import DIGEST
    from supply91 import sha
    assert sha(MODEL)==DIGEST
    torch.set_num_threads(1)
    legacy=environment()
    legacy.atlas=Atlas(ROOT/'artifacts/v8_score_1218/atlas')
    fill=supply(Rules9.from_raw(ROOT/'game-generation-config.quest.raw.json'))
    policy=Policy(json.loads(MODEL.read_bytes())['weights'])

def trial(seed,mode):
    from policy91 import Game,decide,frontier
    from generation_v9 import Generator9
    from survival_v61 import advance
    g=Game(fill.rules,seed)
    g.generator=Generator9(fill.rules)
    g.reset()
    s=g.state
    wrong=avoidable=extreme=rare=0
    start=last=time.monotonic()
    while s.tiles>0:
        result=decide(g,legacy,fill,policy,mode)
        if result is None:break
        b,i=result
        a=b[2][:,1]
        wrong+=int(a[i]>0)
        avoidable+=int(a[i]>a.min())
        if mode=='baseline':
            w=frontier(g,fill,t.np.array([i]))[3][0]
        else:w=g.details['worst']
        extreme+=int(w<.001)
        rare+=int(w<.01)
        if advance(g,b,i)[1]:break
        if time.monotonic()-last>30:
            print(mode,seed,s.placed,s.score,s.tiles,flush=True)
            last=time.monotonic()
    assert s.tiles==40-s.placed+s.perfect+5*(s.completed+s.flags_closed)
    assert mode in ('baseline','balanced') or not avoidable
    return dict(seed=seed,score=s.score,placed=s.placed,perfect=s.perfect,flags=s.flags_closed,
                tasks=s.completed,failed=s.failed,remaining=s.tiles,wrong=wrong,avoidable=avoidable,
                extreme=extreme,rare=rare,seconds=round(time.monotonic()-start,3))

def run(stage,count,workers):
    from supply91 import sha,DEST
    start=911219000 if stage=='validation' else 919219000
    seeds=list(range(start,start+count))
    target=ROOT/'artifacts'/('v91_c_'+stage)
    target.mkdir(exist_ok=True)
    config=dict(seeds=seeds,modes=MODES,hashes={f.name:sha(f) for f in
        [MODEL,DEST/'supply.npy',ROOT/'generation_v9.py',ROOT/'policy91.py',ROOT/'dll_simulator.py',
         ROOT/'v8_fast.py',ROOT/'v8_regions.py',Path(__file__)]})
    cfg=target/'config.json'
    if cfg.exists() and json.loads(cfg.read_text())!=json.loads(json.dumps(config)):
        raise ValueError('Configuration changed; use a new experiment folder')
    t.write(cfg,config)
    def path(m,s):return target/f'{m}-{s}.json'
    with t.ProcessPoolExecutor(workers,initializer=setup) as pool:
        jobs={pool.submit(trial,s,m):path(m,s) for s in seeds for m in MODES if not path(m,s).exists()}
        for job in t.as_completed(jobs):
            row=job.result()
            t.write(jobs[job],row)
            print(jobs[job].stem,row,flush=True)
    report={}
    for m in MODES:
        games=[json.loads(path(m,s).read_text()) for s in seeds]
        scores=[g['score'] for g in games]
        if m=='baseline':base=scores
        report[m]=dict(mean=statistics.mean(scores),median=statistics.median(scores),scores=scores,
            wins=sum(a>b for a,b in zip(scores,base)),losses=sum(a<b for a,b in zip(scores,base)),
            totals={k:sum(g[k] for g in games) for k in ('wrong','avoidable','placed','extreme','rare','failed','perfect','tasks','flags')})
    t.write(target/'comparison.json',report)
    print(report)

if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('stage',choices=['validation','holdout'])
    p.add_argument('--count',type=int,default=4)
    p.add_argument('--workers',type=int,default=6)
    args=p.parse_args()
    run(args.stage,args.count,args.workers)
