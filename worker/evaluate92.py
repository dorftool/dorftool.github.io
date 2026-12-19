"""Autonomous, uncapped V9.2 games using the original 9.1 decision functions."""
import argparse
import json
import time
from pathlib import Path
import evaluate91 as ev
from policy91 import Game,decide
from sim92 import Episode92,Rules92,ROOT,STATION
from dll_simulator import DllGame,GeneratedTile,Quest,Tile
from supply91 import sha,DEST


def terrain(name):
    return 'River' if name=='Water' else name


def adapter(view,rules,game_class=Game,reuse=None):
    """Match the worker wire protocol. No seeds, unearned flags or hidden objectives."""
    g=reuse if reuse is not None else DllGame(rules)
    s=g.state
    s.tiles,s.score=view['stack'],view['score']
    if reuse is None:
        s.board={p:Tile(t.edges) for p,t in view['board'].items()}
    else:
        s.quests=[]
        for p in view['board'].keys()-s.board.keys():
            s.board[p]=Tile(view['board'][p].edges)
            g.sync()
    s.placed=len(s.board)-1
    for pos,kind,target,exact,closing in view['jobs']:
        s.quests.append(Quest(pos,terrain(kind),target,closing,completed=closing,exact=exact))
    kind,target,exact=view['task'] or (None,0,False)
    t=Tile(view['current'].edges,bool(kind),terrain(kind),target,False,exact)
    s.current=GeneratedTile(t,0,t.is_quest)
    s.future=tuple(GeneratedTile(Tile(edges),0,False) for edges in view['preview'])
    return game_class.snapshot(g) if reuse is None else g


def action(view,mode):
    game=adapter(view,ev.fill.rules)
    result=decide(game,ev.legacy,ev.fill,ev.policy,mode)
    if result is None:raise RuntimeError('No legal candidate; not counted as a finished game')
    batch,i=result
    values=batch[2][i]
    return dict(pos=list(batch[3][i]),turn=int(batch[4][i]),wrong=int(values[1]),
                predictedPerfect=int(values[2]),predictedJobs=int(values[3]+values[4]),
                predictedFailures=int(values[6]),alternatives=len(batch[1]))


def inputs(seed,mode):
    paths=[ev.MODEL,DEST/'supply.npy',Path(__file__)]
    paths.extend(ROOT/f for f in ('sim92.py','rules92.json','game-generation-config.quest.raw.json',
        'generation_v9.py','policy91.py','policy81.py','v8_fast.py','v8_regions.py',
        'dll_simulator.py','evaluate91.py','dorfromantik_env.py','fast81.py','policy82.py'))
    hashes={p.name:sha(p) for p in paths}
    original=json.loads((ROOT/'artifacts/v91_c_validation/config.json').read_bytes())
    for k,v in original['hashes'].items():
        if hashes[k]!=v:raise ValueError('Different V9.1 dependency: '+k)
    return dict(seed=seed,mode=mode,initialStack=40,customDefaults=True,hashes=hashes)


def simulate(seed,mode,root,*,decider=None,experiment=None):
    config=inputs(seed,mode)
    if experiment is not None:config['experiment']=experiment
    folder=root/f'{mode}-{seed}'
    folder.mkdir(exist_ok=True,parents=True)
    cfg=folder/'config.json'
    if cfg.exists() and json.loads(cfg.read_bytes())!=config:raise ValueError('Different run: use --out')
    ev.t.write(cfg,config)
    episode=Episode92(Rules92(),seed)
    state=episode.state
    path=folder/'steps.jsonl'
    n=wrong=edges=fail=forecast=actual=failures=0
    last=time.monotonic()
    with path.open('a+',encoding='utf8') as stream:
        stream.seek(0)
        while state.stack:
            line=stream.readline()
            view=episode.visible()
            if line:
                saved=json.loads(line)
                move=saved['decision']
            else:
                move=decider(view) if decider else action(view,mode)
            pos=tuple(move['pos'])
            outcome=episode.step(pos,move['turn'])
            n+=1
            row=dict(move=n,decision=move,edges=list(view['current'].edges),
                     preview=[list(t) for t in view['preview']],outcome=outcome)
            if line:
                if saved!=row:raise ValueError(f'Resume mismatch: {n}')
            else:
                stream.write(json.dumps(row)+'\n')
                stream.flush()
            wrong+=int(outcome['wrong']>0)
            edges+=outcome['wrong']
            forecast+=move['predictedJobs']
            actual+=outcome['completed']
            fail+=int(move['predictedJobs']!=outcome['completed'])
            failures+=int(move['predictedFailures']!=outcome['premature']+outcome['exceeded'])
            if (state.stack!=40-n+state.perfect+5*actual or move['wrong']!=outcome['wrong']
                or move['predictedPerfect']!=outcome['perfect']):
                raise ValueError(f'Invalid step {n}')
            if time.monotonic()-last>=20:
                print(mode,n,state.score,state.stack,flush=True)
                last=time.monotonic()
        if stream.readline():raise ValueError('Unexpected moves after game over')
    summary=dict(seed=seed,mode=mode,score=state.score,placed=n,remaining=state.stack,
                 perfect=state.perfect,tasks=state.level,flags=state.flags,failed=state.failed,
                 wrongMoves=wrong,wrongEdges=edges,stations=state.stations,
                 predictedTaskPayouts=forecast,actualTaskPayouts=actual,wrongPayoutPredictions=fail,
                 stop='stack_empty',traceHash=sha(path))
    if experiment is not None:summary['wrongFailurePredictions']=failures
    ev.t.write(folder/'summary.json',summary)
    print(json.dumps(summary),flush=True)
    return summary


if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('--out',type=Path,default=ROOT/'artifacts/v92/free')
    p.add_argument('--seed',type=int,default=911219003)
    p.add_argument('--mode',choices=ev.MODES,nargs='+',default=['balanced'])
    args=p.parse_args()
    ev.setup()
    for m in args.mode:simulate(args.seed,m,args.out)
