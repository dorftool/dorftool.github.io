"""V8.1: intersect simulated actions with the plugin's native-legal candidates."""
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parent
sys.path.insert(0,str(ROOT))
from v8_worker import load, unpack, torch, FastGame, choose, environment, np, json, hashlib
from v81 import Guard, select
from policy81 import Policy, SCHEMA, NAMES


def load_policy(root):
    path=root/'best.json'
    data=path.read_bytes()
    model=json.loads(data)
    if model.get('schema')==SCHEMA:
        if model['features']!=list(NAMES):
            raise ValueError('V8.1 feature mismatch')
        return Policy(model['weights']),hashlib.sha256(data).hexdigest()[:10],None
    weights,digest=load(path)
    return weights,digest,Guard(**json.loads((root/'guard81.json').read_bytes()))


def native_choice(result,edges,native,guard):
    b,scores,_ = result
    a = b[2].T
    # Only share scores between rotations with identical visible edge layouts.
    rotations = [edges[-i:]+edges[:-i] for i in range(6)]
    ids = {(pos[0],pos[1],rotations[turn]):i for i,(pos,turn) in enumerate(zip(b[3],b[4]))}
    rows = np.array([list(map(int,row.split(','))) for row in native.split(';')],dtype=np.int64)
    q,r,turn,wrong,spoiled,refund = rows.T
    if np.any((turn<0)|(turn>5)|(wrong<0)|(wrong>6)|(spoiled<0)|(spoiled>wrong)|(refund<0)):
        raise ValueError('Invalid native action')
    mapped = np.array([ids.get((x,y,rotations[t]),-1) for x,y,t in rows[:,:3]])
    valid = mapped>=0
    if not valid.any() or wrong[valid].min()!=wrong.min():
        return 'FALLBACK'
    # Require both sides to agree there is an immediate payoff. Use the larger
    # clean payoff and the smaller mismatch payoff on conflicting projections.
    sim = a[2,mapped]+5*(a[3,mapped]+a[4,mapped])
    payoff = np.where(wrong==0,np.maximum(sim,refund),np.minimum(sim,refund))
    payoff[~valid] = refund[~valid]
    rank = np.where(valid,scores[mapped],-np.inf)
    # Resolve exact ties in simulator frontier order, independent of Unity enumeration.
    order = np.argsort(mapped,kind='stable')
    if guard is None:
        consistent=valid & (a[1,mapped]==wrong) & (a[8,mapped]==spoiled)
        if not consistent.any() or wrong[consistent].min()!=wrong.min():
            return 'FALLBACK'
        i=order[np.where(consistent,rank,-np.inf)[order].argmax()]
    else:
        i = order[select(rank[order],wrong[order],spoiled[order],payoff[order],guard)]
    if not valid[i]:
        return 'FALLBACK'
    return f'{q[i]},{r[i]},{turn[i]}'


def choice(line,fill,weights,guard):
    board,native = line.strip().split('#')
    g = FastGame(fill.rules)
    g.state = unpack(board,fill.rules).state
    result = choose(g,fill,weights,return_scores=True)
    if result is None:
        return 'FALLBACK'
    return native_choice(result,g.state.current.tile.edges,native,guard)


if __name__=='__main__':
    torch.set_num_threads(1)
    weights,digest,guard = load_policy(ROOT)
    fill = environment()
    print('READY '+digest,flush=True)
    for line in sys.stdin:
        try:
            print(choice(line,fill,weights,guard),flush=True)
        except Exception as exc:
            print('ERROR '+type(exc).__name__,flush=True)
