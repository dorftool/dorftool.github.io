"""V8.2: measure only changed vacancies. All action orders are simulator orders."""
import hashlib
import json
import numpy as np
from policy81 import Policy as Base, NAMES as OLD, SCALE as OLD_SCALE
from fast81 import Game as CachedGame
from v8_fast import choose as raw, INDEX, POW, OPP, D

DIGEST='a2ddd9645d8aa5816309f76f9ef369b7fc46225fbbd7c82d91503142aa886eb3'
SCHEMA='v82-frontier-2'
NAMES=OLD+('worst','max_drop','under_5pct','under_1pct','under_0.1pct',
           'competition','perfect_at_risk','wait_over_stack','clean_alternative','refund_shortfall')
START=np.array([.38,.24,.13,.36,.47,.22,.26,.18,.44,.75])
SCALE=np.r_[OLD_SCALE*.55,[.17,.12,.08,.18,.22,.12,.13,.09,.24,.4]]

def initial(path):
    data=path.read_bytes()
    if hashlib.sha256(data).hexdigest()!=DIGEST:
        raise ValueError('V8.1-246 changed')
    return np.r_[json.loads(data)['weights'],START]

def weights(start,z):
    w=start+SCALE*np.clip(z,-3,3)
    w[19:22]=np.maximum(0,w[19:22])
    w[len(OLD):]=np.maximum(0,w[len(OLD):])
    return w

class Game(CachedGame):
    def batch(self):
        self.frame=super().batch()
        return self.frame

    @classmethod
    def snapshot(cls,source):
        # Rebuild from a visible snapshot, never draw a new card.
        from copy import copy
        g=cls(source.rules)
        g.state=copy(source.state)
        g.geometry,g.slots,g.counts,g._added={},{},{},0
        g.state.board={}
        for p,tile in source.state.board.items():
            g.state.board[p]=tile
            g.sync()
        return g

def covered(p,masks,empty):
    # One card, one distinct hole. If both previews compete for the same
    # best hole, give it to the one with the worse alternative.
    out=np.zeros_like(empty)
    rows=np.arange(len(p))
    valid=[m & empty for m in masks]
    if not valid:return out
    score=np.where(valid,1.-p,0.)
    first=score.argmax(2)
    if len(valid)==2:
        conflict=first[0]==first[1]
        alt=score.copy()
        alt[:,rows,first[0]]=0.
        loser=alt.max(2).argmax(0)
        first[loser[conflict],rows[conflict]]=alt[loser[conflict],rows[conflict]].argmax(1)
    for k,j in enumerate(first):
        out[rows,j]|=valid[k][rows,j]
    return out

def hole_features(game,fill,selected):
    b,ring,near,_,clean,vacant,fit,edges=game.frame
    idx=b[1][selected]
    edges=edges[selected]
    fit=fit[selected]
    fill.prepare(game)
    empty=vacant[idx]
    keys=np.append(ring@POW,0)
    pre=keys[near[idx]]
    post=pre+edges*POW[OPP]
    p=fill.lookup(keys)[near[idx]]
    q=fill.lookup(post)
    prior,after=[],[]
    s=game.state
    for card in s.future[:min(2,max(0,s.tiles-1))]:
        mask=fill.preview(tuple(INDEX[e] for e in card.tile.edges))
        bits=np.append(np.bitwise_and.reduce(mask[D,ring],axis=1),63)[near[idx]]
        prior.append(bits!=0)
        after.append((bits & mask[OPP,edges])!=0)
    old_free=covered(p,prior,empty)
    new_free=covered(q,after,empty)
    p=np.where(empty & ~old_free,p,1.).astype(float)
    q=np.where(empty & ~new_free,q,1.).astype(float)
    # Log-scale severity: 5%, 0.5%, 0.05% are very different waits.
    def severity(x):return np.maximum(0.,np.log10(.1/np.maximum(.0001,x)))
    worse=np.maximum(0.,severity(q)-severity(p))
    worst=worse.max(1)
    drop=np.maximum(0.,p-q).max(1)
    crossed=[((p>=cut)&(q<cut)).sum(1) for cut in (.05,.01,.001)]
    # Require identical demands up to rotation. Count collisions on the entire
    # frontier, subtracting the occupied slot and replacing all modified slots.
    old=fill.canon[pre]
    new=fill.canon[post]
    all_keys=fill.canon[keys[:-1]]
    ordered=np.sort(all_keys)
    def count(c):
        return np.searchsorted(ordered,c,'right')-np.searchsorted(ordered,c)
    rare=(q<.05)&(q<p)
    rows,dirs=np.where(rare)
    competition=np.zeros(len(idx))
    if len(rows):
        query=new[rows,dirs]
        rivals=count(query)-(query==all_keys[idx[rows]])
        rivals-=((query[:,None]==old[rows])&empty[rows]).sum(1)
        rivals+=((query[:,None]==new[rows])&(q[rows]<.05)).sum(1)-1
        prev=np.maximum(0,count(old[rows,dirs])-1)*(p[rows,dirs]<.05)
        collision=np.maximum(0,np.log1p(rivals)-np.log1p(prev))
        np.add.at(competition,rows,collision)
    # Lost chance of a perfect refund for still-intact tiles bordering each hole.
    # Only count clean tiles not already broken by this move.
    at_risk=np.append(clean.sum(1),0)[near[idx]]
    broken=clean[idx]&~fit
    at_risk-=broken[:,(D-1)%6].astype(int)+broken[:,(D+1)%6]
    at_risk+=~((ring[idx]!=0)&~fit).any(1)[:,None]
    horizon=max(1,s.tiles-1-len(after))
    deficit=np.maximum(0,(1.-q)**horizon-(1.-p)**horizon)
    exposure=(deficit*np.maximum(0,at_risk)).sum(1)
    wait=(np.log1p(1/(np.maximum(q,.0001)*horizon))-
          np.log1p(1/(np.maximum(p,.0001)*horizon))).clip(0,5).max(1)
    return np.stack((worst,drop,*crossed,competition,exposure,wait))

def refund_shortfall(wrong,spoiled,refund,tiles):
    clean=wrong==0
    if not clean.any():return np.zeros_like(refund,dtype=float)
    extra=np.maximum(0.,refund-refund[clean].max())
    # A tile loses eligibility only once, not once per mismatched contact.
    # Price the uncovered part of the loss. Immediate survival takes priority.
    risk=np.maximum(0.,(wrong>0).astype(int)+spoiled-extra)
    return risk*min(1.,max(0.,(tiles-1)/10.))

def select(scores,wrong,refund,penalty,valid=None):
    valid=np.ones(len(wrong),bool) if valid is None else valid
    clean=wrong==0
    if not valid.any() or wrong[valid].min()!=wrong.min():
        return None
    if clean.any():
        # Penalize paying for a mismatch if a clean move pays just as much.
        allowed=valid & (clean | (refund>0))
        extra=refund-refund[clean].max()
        scores=scores-penalty*(~clean)/(1.+np.maximum(0,extra))
    else:
        allowed=valid & (wrong==wrong.min())
    return int(np.where(allowed,scores,-np.inf).argmax())

class Policy:
    def __init__(self,w):
        self.w=np.asarray(w,dtype=float)
        if self.w.shape!=(len(NAMES),) or not np.isfinite(self.w).all() or (self.w[len(OLD):]<0).any():
            raise ValueError('Invalid V8.2 weights')
        self.base=Base(self.w[:len(OLD)])

    def decide(self,game,fill,native=None):
        out=raw(game,fill,self.base,return_scores=True)
        if out is None:return None
        b,scores,_=out
        a=b[2].T
        wrong=a[1]
        refund=a[2]+5*(a[3]+a[4])
        ref=int(scores.argmax())
        ids=np.arange(len(scores))
        valid=np.ones(len(ids),bool)
        if native is not None:
            rows=native
            edge=game.state.current.tile.edges
            rotations=[edge[-i:]+edge[:-i] for i in range(6)]
            lookup={(x,y,rotations[r]):j for j,((x,y),r) in enumerate(zip(b[3],b[4]))}
            ids=np.array([lookup.get((x,y,rotations[r]),-1) for x,y,r in rows[:,:3]])
            wrong=rows[:,3]
            valid=(ids>=0)&(a[1,ids]==wrong)&(a[8,ids]==rows[:,4])
            refund=np.where(wrong==0,np.maximum(refund[ids],rows[:,5]),np.minimum(refund[ids],rows[:,5]))
        keep=valid & (((wrong==0)|(refund>0)) if wrong.min()==0 else (wrong==wrong.min()))
        selected=np.unique(ids[keep])
        if not len(selected):return None
        features=hole_features(game,fill,selected)
        scores[selected]-=self.w[len(OLD):-2]@features
        # V8.1's short-term pressure feature credits consumption even for a
        # spoiled hole. Only a clean fill should earn this credit.
        _,pressure=fill.atlas.at(game)
        center=game.frame[1]@POW
        scores-=self.w[14]*pressure(center)[b[1]]*(a[1]>0)
        spoiled=rows[:,4] if native is not None else a[8]
        risk=refund_shortfall(wrong,spoiled,refund,game.state.tiles)
        if not np.isfinite(scores[selected]).all():raise ValueError('Nonfinite frontier score')
        order=np.argsort(ids,kind='stable') if native is not None else ids
        best=select((scores[ids]-self.w[-1]*risk)[order],wrong[order],refund[order],self.w[-2],valid[order])
        if best is None:return None
        j=order[best]
        i=ids[j]
        self.details=features[:,np.searchsorted(selected,i)]
        if native is not None:return rows[j,:3]
        return b,int(i),ref
