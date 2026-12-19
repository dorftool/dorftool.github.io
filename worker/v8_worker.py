"""V8 policy worker. Uses only a fresh snapshot of the visible board per request."""
import hashlib
import json
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parent
sys.path.insert(0,str(ROOT))
from v7_worker import unpack, environment, torch
from v8_regions import FastGame
from v8 import choose, NAMES, np


def load(path):
    raw = path.read_bytes()
    model = json.loads(raw)
    weights = np.asarray(model['weights'],dtype=np.float64)
    if model['schema']!='v8-score-1' or weights.shape!=(len(NAMES),) or not np.isfinite(weights).all():
        raise ValueError('Invalid V8 policy')
    return weights,hashlib.sha256(raw).hexdigest()[:10]


def choice(line,fill,weights):
    g = FastGame(fill.rules)
    g.state = unpack(line,fill.rules).state
    b,i,_ = choose(g,fill,weights)
    x,y = b[3][i]
    return f'{x},{y},{b[4][i]}'


if __name__=='__main__':
    torch.set_num_threads(1)
    weights,digest = load(ROOT/'best.json')
    fill = environment()
    print('READY '+digest,flush=True)
    for line in sys.stdin:
        try:
            print(choice(line,fill,weights),flush=True)
        except Exception as e:
            print('ERROR '+type(e).__name__,flush=True)
