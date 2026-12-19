"""V6 Survival: tile budget policy and optional learned correction. No V5 weights."""
from pathlib import Path
import hashlib
import numpy as np
import torch
from torch import nn
from dll_simulator import DllRuleBook, DllGame, spawn_count
from train_radius3_fast import INDEX
from train_radius3_v4 import encode, advance, RING, AROUND, OPP, POW
from train_radius3_v41 import Quality, RAW

ROOT = Path(__file__).resolve().parent
TABLE = ROOT/'artifacts/v43_hour_1216/probability.npy'
SCHEMA = 'survival-6.0'
WIDTH = 16


class InferenceRates:
    # Scoring only needs the spawn rate, not a raw game data export.
    rates=(1.,.5,.32852281146872403,.2821023430147797,.2356818745608354,
           .18926140610689107,.14284093765294673,.0964204691990024,.05000000074505806)
    def quest_chance(self,n):
        return self.rates[min(8,max(0,n))]

def environment():
    if hashlib.sha256(TABLE.read_bytes()).hexdigest() != 'b02c8186d71fd43f74f8146be96a3bbb67ab4449525a72ddc0972d4bafe4d45c':
        raise ValueError('Wrong tile distribution')
    return Quality(InferenceRates(), np.load(TABLE,allow_pickle=False))


def fresh(fill, seed):
    g = DllGame(fill.rules,seed)
    g.reset()
    return g


class Residual(nn.Module):
    """Bounded correction. Zero initialization preserves the tested baseline."""
    def __init__(self):
        super().__init__()
        self.layers = nn.Sequential(nn.Linear(WIDTH,WIDTH),nn.Tanh(),nn.Linear(WIDTH,1),nn.Tanh())
        nn.init.zeros_(self.layers[2].weight)
        nn.init.zeros_(self.layers[2].bias)

    def forward(self,x):
        return self.layers(x).flatten() * 1.5


def load(path):
    model = Residual()
    if path:
        data = torch.load(path,weights_only=True,map_location='cpu')
        if data['schema']!=SCHEMA:
            raise ValueError('Not a V6 checkpoint')
        model.load_state_dict(data['weights'])
    return model.eval()


def inputs(game,b,fill,reference=False):
    fill.prepare(game)
    a = b[2].T
    ids,idx = np.unique(b[1],return_inverse=True)
    layout = b[0][ids].reshape(-1,36,60)[:,:,:48].reshape(-1,36,6,8)
    board = np.zeros((len(ids),37,6),np.int16)
    board[:,:36] = layout @ np.arange(1,9,dtype=np.float32)
    center = board[:,RING,OPP]
    old = board[:,AROUND,OPP]
    empty = (center==0)[idx]
    edges = a[20:68].T.reshape(-1,6,8).argmax(2)+1
    codes = old @ POW
    after = codes[idx] + edges * POW[OPP]
    def risk(keys):
        p = fill.lookup(keys)
        return .45*(1-p)**14+.55*(1-p)**75
    pre = risk(codes)[idx]
    post = risk(after)
    previews = []
    for t in game.state.future[:min(2,max(0,game.state.tiles-1))]:
        e = tuple(INDEX[v] for v in t.tile.edges)
        previews.append(e)
        masks = fill.preview(e)
        fits = np.bitwise_and.reduce(masks[np.arange(6),old],axis=2)[idx]
        post[(fits & masks[OPP,edges])!=0]=0
        pre[fits!=0]=0
    used = risk(center@POW)[idx]
    loss = ((post-pre)*empty).sum(1)-used
    damage = a[8] + (a[1]>0)
    base = a[0]+a[1]-3 + .4*a[2] + 1.5*(1.8*(a[3]+a[4])+.16*a[5]-.75*a[6])-2*loss-2*damage
    s = game.state
    active = spawn_count(s.quests)
    def const(x):
        return np.full_like(loss,x)
    x = np.stack([a[0]/6,a[1]/3,a[2]/3,a[3],a[4],a[5]/4,a[6],damage/2,
                  loss,used,(post*empty).max(1),a[11]/4,const(min(s.tiles/80,2)),
                  const(min(s.placed/500,2)),const(active/8),a[16]],axis=1).astype(np.float32)
    if reference:
        return base,x,(center[idx],codes[idx],edges,previews)
    return base,x


@torch.no_grad()
def scores(model,base,x):
    result = base if model is None else base+model(torch.from_numpy(x)).numpy()
    if not np.isfinite(result).all():
        raise ValueError('V6 nonfinite score')
    return result


def decide(game,fill,model):
    b = encode(game)
    if b is None:
        return None
    base,x = inputs(game,b,fill)
    values = scores(model,base,x)
    return b,base,x,values
