"""V7: propose moves with a policy, compare them by predicted game returns."""
from dataclasses import dataclass

import numpy as np
import torch
from torch import nn
from dll_simulator import element_count, quest_active
from train_radius3_v3 import observe
from train_radius3_v4 import RING, OPP, POW
from survival_v61 import encode, inputs

SCHEMA = 'v7-action-value-2'
HORIZONS = (20, 100, 300, None)
# points, perfect refunds, quest/flag refunds, tiles retaining perfect eligibility lost
SCALES = np.array([[h*70, h, h, h] for h in (20,100,300,500)], np.float32)
LOCAL = 36*60
CONTEXT = 12+7+5+4
WIDTH = LOCAL+200+16+CONTEXT


def context(g, batch, fill):
    # Summarize even holes that cannot legally receive this particular card.
    cells = batch[0].reshape(-1,36,60)[:,RING,:48].reshape(-1,6,6,8)
    req = (cells[:,np.arange(6),OPP] @ np.arange(1,9,dtype=np.float32)).astype(int)
    chance = fill.lookup(req @ POW)
    counts = np.bincount((req>0).sum(1), minlength=7)
    risk = [(chance<t).mean() for t in (1e-6,.005,.02,.1,.3)]
    state = observe(g)
    needs = []
    for q in g.state.quests:
        if not quest_active(q) or q.completed:
            continue
        group, ends = g._baseline_components[q.anchor,q.terrain]
        size = sum(element_count(g.state.board[p],q.terrain) for p in group)
        needs.append((max(0,q.target-size)/max(1,q.target),len(ends)))
    tasks = [sum(r for r,_ in needs)/10, sum(r<.2 for r,_ in needs)/5,
             sum(n==1 for _,n in needs)/5, np.log1p(len(req))/6]
    return np.concatenate((state,counts/len(req),risk,tasks)).astype(np.float32)


@dataclass
class Frame:
    batch: tuple
    prior: np.ndarray
    action: np.ndarray

    def rows(self, ids):
        local, slots = self.batch[:2]
        return np.concatenate((local[slots[ids]],self.action[ids]),axis=1)


def frame(g, fill):
    batch = encode(g)
    if batch is None:
        return None
    prior, quality = inputs(g,batch,fill)
    action = batch[2].copy()
    # Do not let a real, but not visible, preview leak in near an empty stack.
    depth = min(2,max(0,g.state.tiles-1))
    action[:,80+60*depth:] = 0
    global_state = np.broadcast_to(context(g,batch,fill),(len(action),CONTEXT))
    return Frame(batch,prior,np.concatenate((action,quality,global_state),axis=1))

class Head(nn.Module):
    def __init__(self, outputs):
        super().__init__()
        self.local = nn.Sequential(nn.Linear(LOCAL,48),nn.SiLU())
        self.action = nn.Sequential(nn.Linear(WIDTH-LOCAL,64),nn.SiLU())
        self.head = nn.Sequential(nn.Linear(112,64),nn.SiLU(),nn.Linear(64,outputs))

    def forward(self, rows):
        return self.head(torch.cat((self.local(rows[:,:LOCAL]),self.action(rows[:,LOCAL:])),1))

    def all_moves(self, f):
        cells, slots = f.batch[:2]
        # Shared neighborhood encoding across all six rotations.
        h = self.local(torch.from_numpy(cells))[torch.from_numpy(slots)]
        return self.head(torch.cat((h,self.action(torch.from_numpy(f.action))),1))


class Player(nn.Module):
    def __init__(self):
        super().__init__()
        self.policy = Head(1)
        self.value = Head(16)

    @torch.no_grad()
    def choose(self,f):
        # Policy proposes; V6.1 and the best least-damaging action are always considered.
        policy = self.policy.all_moves(f).flatten().numpy()
        ids = shortlist(f,policy)
        returns = self.value(torch.from_numpy(f.rows(ids))).reshape(-1,4,4).numpy()
        if not (np.isfinite(returns).all() and np.isfinite(policy).all()):
            raise ValueError('Nonfinite V7 output')
        # Predict score-to-go, not a correction added to the heuristic. Other
        # horizons and refund/damage heads supervise the shared representation.
        return supported_move(f,ids,policy,returns)


def supported_move(f,ids,policy,returns):
    """Conservative policy improvement: no extrapolation far from teacher moves."""
    ref = ids[0]
    a = f.action[ids]
    damage = a[:,8]+(a[:,1]>0)
    risky = (damage>damage[0]) | (a[:,1]>a[0,1])
    # Keep challengers in the high-quality neighborhood of the current
    # incumbent. For an extra damaged tile require a predicted net refund gain.
    close = f.prior[ref]-f.prior[ids] <= np.where(risky,.12,.45)
    support = policy[ids] > policy[ref]
    delta = (returns-returns[0])*SCALES
    long_gain = (delta[:,3,0]>0) & (delta[:,2,0]>0)
    refunds = delta[:,2,1]+delta[:,2,2]
    allowed = close & support & long_gain & (~risky | (refunds>damage-damage[0]))
    if not allowed.any():
        return ref
    return ids[int(np.where(allowed,delta[:,3,0],-np.inf).argmax())]


def shortlist(f,policy=None):
    a = f.action
    ref = int(f.prior.argmax())
    order = [ref]
    if policy is not None:
        order.extend(np.argsort(-policy,kind='stable')[:6].tolist())
    for utility in (np.where(np.arange(len(a))!=ref,f.prior,-np.inf),
                    np.where(a[:,1]==a[:,1].min(),f.prior,-np.inf),
                    a[:,2]+5*(a[:,3]+a[:,4]), a[:,0]-a[:,1], f.action[:,200+9]):
        order.append(int(utility.argmax()))
    return list(dict.fromkeys(order))


def targets(events):
    # Row t includes the selected move itself. No zero-padding of unfinished games.
    cumulative = np.vstack((np.zeros(4),np.cumsum(events,axis=0)))
    t = np.arange(len(events))
    return np.stack([cumulative[np.minimum(t+(h or len(t)),len(t))]-cumulative[t]
                     for h in HORIZONS],axis=1).astype(np.float32)/SCALES
