"""Isolated V9.1 plugin worker. Only accepts native candidate rows."""
import sys
from pathlib import Path
ROOT=Path(__file__).resolve().parent
sys.path.insert(0,str(ROOT))
from v81_worker import load_policy,choice as original
from v7_worker import unpack,environment,torch
from v8_cuda import Atlas
from policy91 import Game,decide,supply,np
from policy82 import DIGEST
from supply91 import sha

def choice(text,legacy,fill,policy):
    mode,line=text.strip().split('|',1)
    if mode=='baseline':return original(line,legacy,policy,None)
    board,actions=line.split('#')
    rows=np.array([list(map(int,s.split(','))) for s in actions.split(';')],dtype=np.int64)
    if rows.ndim!=2 or rows.shape[1]!=6:raise ValueError('Bad input')
    _,_,turn,wrong,spoiled,refund=rows.T
    if ((turn<0)|(turn>5)|(wrong<0)|(wrong>6)|(spoiled<0)|(spoiled>wrong)|(refund<0)).any():
        raise ValueError('Bad action')
    g=Game.snapshot(unpack(board,legacy.rules))
    result=decide(g,legacy,fill,policy,mode,rows)
    if result is None:
        # Never introduce a non-native action on incomplete mapping.
        result=rows[np.lexsort((-refund,spoiled,wrong))[0],:3]
    if not (rows[:,:3]==result).all(1).any():raise ValueError('Non-native move')
    return ','.join(map(str,result))

if __name__=='__main__':
    torch.set_num_threads(1)
    if sha(ROOT/'best.json')!=DIGEST:raise ValueError('Unverified baseline')
    policy,digest,_=load_policy(ROOT)
    legacy=environment()
    legacy.atlas=Atlas(ROOT/'atlas')
    fill=supply(legacy.rules,ROOT/'supply')
    print('READY '+digest,flush=True)
    for line in sys.stdin:
        try:print(choice(line,legacy,fill,policy),flush=True)
        except Exception as exc:print('ERROR '+type(exc).__name__,flush=True)
