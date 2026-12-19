"""Training accelerator: only V8's required board fields, updated at changed cells."""
import numpy as np
from v8_regions import FastGame
from train_radius3_fast import INDEX, MATCH, INVALID, add
from survival_v61 import D, OPP, POW, cover


class Incremental(FastGame):
    def reset(self,seed=None):
        super().reset(seed)
        self.slots = {}
        self.counts = {}
        self._added = 0

    def sync(self):
        board = self.state.board
        if self._added == len(board):
            return
        assert len(board)==self._added+1
        self._added += 1
        p = next(reversed(board))
        self.slots.pop(p,None)
        self.counts[p] = 0
        for d,e in enumerate(board[p].edges):
            n = add(p,d)
            j = (d+3)%6
            if n not in board:
                if n not in self.slots:
                    self.slots[n] = np.zeros(6,np.int8)
                self.slots[n][j] = INDEX[e]
            elif not MATCH[INDEX[e],INDEX[board[n].edges[j]]]:
                self.counts[n] = self.counts[p] = -1
            else:
                if self.counts[p]>=0:
                    self.counts[p]+=1
                if self.counts[n]>=0:
                    self.counts[n]+=1

    def batch(self):
        self.sync()
        slots = sorted(self.slots)
        variants = {}
        for i,t in enumerate(self._rotations(self.state.current.tile)):
            variants.setdefault(t,i)
        ring = np.array([self.slots[p] for p in slots])
        rotations = list(variants.values())
        edges = np.array([[INDEX[e] for e in t.edges] for t in variants],np.int8)
        s,r = np.where(~INVALID[ring[:,None,:],edges].any(2))
        if not len(s):
            return None
        # The slots array is sorted exactly as DllGame.frontier().
        # Adjacent and distance-two slot requirements use a sentinel for non-holes.
        near,count,far=self.neighborhood(slots)
        clean = count>=0
        empty = ring==0
        fit = MATCH[ring[s],edges[r]]
        a = np.zeros((len(s),12),np.float32)
        a[:,0] = fit.sum(1)
        a[:,1] = (~empty[s]).sum(1)-a[:,0]
        a[:,2] = (a[:,0]==6)+((count[s]==5)&fit).sum(1)
        a[:,8] = (clean[s]&~fit).sum(1)
        a[:,10] = ((count[s]==4)&fit).sum(1)
        a[:,11] = (empty & (near<0)).sum(1)[s]
        positions = [slots[i] for i in s]
        turns = [rotations[i] for i in r]
        self._prepare_baseline_components()
        self.batch_quests(positions,turns,a)
        b = (None,s,a,positions,turns)
        return b,ring,near,far,clean,empty,fit,edges[r].astype(np.int64)

    def neighborhood(self,slots):
        ids = {p:i for i,p in enumerate(slots)}
        neighbors = [[add(p,d) for d in range(6)] for p in slots]
        near = np.array([[ids.get(q,-1) for q in row] for row in neighbors])
        count = np.array([[self.counts.get(q,-1) for q in row] for row in neighbors])
        far = np.array([[[ids.get(add(q,j),-1) for j in (d-1,d,d+1)] for d,q in enumerate(row)]
                        for row in neighbors])
        return near,count,far

def choose(g,fill,weights,*,return_scores=False):
    result = g.batch()
    if result is None:
        return None
    b,ring,near,far_ids,clean,vacant,fit,edges = result
    _,idx,values = b[:3]
    a = values.T
    empty = vacant[idx]
    risk,pressure = fill.atlas.at(g)
    keys = np.append(ring@POW,0)
    codes = keys[near]
    after = codes[idx]+edges*POW[OPP]
    all_risk = risk(keys)
    pre = all_risk[near][idx]*empty
    post = risk(after)*empty
    s = g.state
    before_masks,after_masks = [],[]
    for t in s.future[:min(2,max(0,s.tiles-1))]:
        masks = fill.preview(tuple(INDEX[v] for v in t.tile.edges))
        bits = np.append(np.bitwise_and.reduce(masks[D,ring],axis=1),63)
        fits = bits[near][idx]
        before_masks.append(fits!=0)
        after_masks.append((fits & masks[OPP,edges])!=0)
    pre,post = cover(pre,before_masks),cover(post,after_masks)
    far = np.where(far_ids<0,1.,.91*(1.-all_risk[far_ids])).prod(2)
    def side(z):
        free = np.where(empty,.91*(1.-z),1.)
        return free[:,(D+1)%6]*free[:,(D+5)%6]
    used = all_risk[idx]
    remaining = (far_ids>=0).sum(2)[idx]+empty[:,(D+1)%6]+empty[:,(D+5)%6]
    eligible = clean[idx]
    prior = eligible*far[idx]*side(pre)*(.91*(1.-used[:,None]))
    future = eligible*far[idx]*side(post)*fit*(remaining>0)
    own = np.where((a[1]==0)&(a[0]<6),np.where(empty,.91*(1.-post),1.).prod(1),0.)
    change = own+(future-prior).sum(1)
    loss = (post-pre).sum(1)-used*(a[1]==0)
    degree = np.append((ring!=0).sum(1),0)[near][idx]
    promoted = eligible & fit & (remaining==1)
    soon = promoted[:,(D+1)%6].astype(int)+promoted[:,(D+5)%6]
    soon += (degree==5)
    soon += (a[0]==5)[:,None] & (a[1]==0)[:,None]
    preview = np.zeros(len(idx))
    for weight,valid in zip((1.,.7),after_masks):
        preview = np.maximum(preview,weight*((soon+.12*degree)*valid*empty).max(1))
    short = ((pressure(after)-pressure(codes)[idx])*empty).sum(1)-pressure(keys)[idx]
    damage = a[8]+(a[1]>0)
    emergency = min(1.,max(0.,(10-s.tiles)/9))
    basis = (a[0]-3+.90*a[2]+.90*change+2.7*(a[3]+a[4])+.24*a[5]-1.125*a[6]
             -2.35*loss-(1.4-.7*emergency)*a[1]-(.65-.3*emergency)*damage)
    base = basis.astype(np.float32)
    progress,shared,seal = g.strategic.T
    urgency = np.clip((20-s.tiles)/18.,0.,1.)
    payday = a[3]+a[4]
    cash = urgency*(np.minimum(2,a[2]+5*payday)+.5*seal)
    features = np.stack((a[2],change.astype(np.float32),-loss.astype(np.float32),-a[1],
                         payday,progress,-a[6],a[10],-a[11],shared,seal,preview,-short,cash))
    scores = (weights(features,values,own,s.tiles,base) if callable(weights)
              else base+weights@features)
    if not np.isfinite(scores).all():
        raise ValueError('Nonfinite fast scores')
    if return_scores:
        return b,scores,base
    return b,int(scores.argmax()),int(base.argmax())
