"""Visible-state V6.1: expected future perfect refunds, including adjacent tiles."""
import numpy as np
from survival_v6 import environment, fresh, advance, encode, scores, Residual, spawn_count, torch
from train_radius3_fast import INDEX, MATCH, RADIUS3_OFFSETS
from train_radius3_v4 import OPP, POW, RING, AROUND, add
SCHEMA='survival-6.1'

# For a neighbor at d, only its two side holes are changed by our move.
# Its three far holes are within ring 2; requirements are within ring 3.
FAR = np.array([[RADIUS3_OFFSETS.index(add(add((0,0),d),j)) for j in ((d-1)%6,d,(d+1)%6)]
                for d in range(6)])
OUTER = np.array([[[RADIUS3_OFFSETS.index(add(RADIUS3_OFFSETS[h],j))
                    for j in range(6)] for h in group] for group in FAR])
D=np.arange(6)


def load(path):
    model=Residual()
    if path:
        data=torch.load(path,weights_only=True,map_location='cpu')
        if data['schema']!=SCHEMA:
            raise ValueError('Wrong V6.1 schema')
        model.load_state_dict(data['weights'])
    return model.eval()


def cover(cost, fits):
    # Assign previews to distinct holes, most at-risk first, one use per card.
    result=cost.copy()
    for valid in fits:
        j=(valid*result).argmax(1)
        rows=np.flatnonzero(valid[np.arange(len(j)),j])
        result[rows,j[rows]]=0
    return result


def inputs(game,b,fill,reference=False,signals=None):
    fill.prepare(game)
    a=b[2].T
    ids,idx=np.unique(b[1],return_inverse=True)
    layout=b[0][ids].reshape(-1,36,60)[:,:,:48].reshape(-1,36,6,8)
    board=np.zeros((len(ids),37,6),np.int16)
    board[:,:36]=layout@np.arange(1,9,dtype=np.float32)
    center=board[:,RING,OPP]
    old=board[:,AROUND,OPP]
    empty=(center==0)[idx]
    edges=a[20:68].T.reshape(-1,6,8).argmax(2)+1
    codes=old@POW
    after=codes[idx]+edges*POW[OPP]
    def risk(keys):
        q=1.-fill.lookup(keys).astype(np.float64)
        return .45*q**30+.35*q**100+.20*q**300
    pre=risk(codes)[idx]*empty
    post=risk(after)*empty
    previews=[]
    before_masks=[]
    after_masks=[]
    s=game.state
    for t in s.future[:min(2,max(0,s.tiles-1))]:
        e=tuple(INDEX[v] for v in t.tile.edges)
        previews.append(e)
        masks=fill.preview(e)
        fits=np.bitwise_and.reduce(masks[D,old],axis=2)[idx]
        before_masks.append(fits!=0)
        after_masks.append((fits & masks[OPP,edges])!=0)
    pre=cover(pre,before_masks)
    post=cover(post,after_masks)
    clean=(center!=0)&((old==0)|MATCH[old,board[:,RING,:]]).all(2)
    outer=np.where(board[:,:,0][:,FAR]==0,board[:,OUTER,OPP]@POW,-1)
    far=np.where(outer<0,1.,.91*(1.-risk(np.maximum(outer,0)))).prod(2)
    def side(z):
        free=np.where(empty,.91*(1.-z),1.)
        return free[:,(D+1)%6]*free[:,(D+5)%6]
    used=risk(center@POW)[idx]
    remaining=(outer>=0).sum(2)[idx]+empty[:,(D+1)%6]+empty[:,(D+5)%6]
    eligible=clean[idx]
    prior=eligible*far[idx]*side(pre)*(.91*(1.-used[:,None]))
    future=eligible*far[idx]*side(post)*MATCH[center[idx],edges]*(remaining>0)
    own=np.where((a[1]==0)&(a[0]<6),np.where(empty,.91*(1.-post),1.).prod(1),0.)
    # Completed tiles pay immediately and leave the outstanding expectation.
    change=own+(future-prior).sum(1)
    damage=a[8]+(a[1]>0)
    loss=(post-pre).sum(1)-used*(a[1]==0)
    # No contact/consumption bonus for a mismatching edge. Prefer clean moves
    # unless a large real gain or an almost empty stack justifies the cost.
    emergency=min(1.,max(0.,(10-s.tiles)/9))
    basis=(a[0]-3+.90*a[2]+.90*change+2.7*(a[3]+a[4])+.24*a[5]-1.125*a[6]
           -2.35*loss-(1.4-.7*emergency)*a[1]-(.65-.3*emergency)*damage)
    active=spawn_count(s.quests)
    def const(x):
        return np.full_like(loss,x)
    x=np.stack([a[0]/6,a[1]/3,a[2]/3,a[3],a[4],a[5]/4,a[6],damage/2,
                loss,change,own,post.max(1),const(min(s.tiles/80,2)),const(min(s.placed/500,2)),
                const(active/8),a[16]],axis=1).astype(np.float32)
    base=basis.astype(np.float32)
    if signals is not None:
        # A visible card can finish both the hole and clean tiles surrounding it.
        promoted=eligible & MATCH[center[idx],edges] & (remaining==1)
        soon=promoted[:,(D+1)%6].astype(int)+promoted[:,(D+5)%6]
        degree=(old!=0).sum(2)[idx]
        soon+=(degree==5)
        soon+=(a[0]==5)[:,None] & (a[1]==0)[:,None]
        best=np.zeros(len(a[0]))
        for weight,fit in zip((1.,.7),after_masks):
            best=np.maximum(best,weight*((soon+.12*degree)*fit*empty).max(1))
        window=min(60,max(4,s.tiles-1))
        def pressure(keys):
            return (1.-fill.lookup(keys).astype(np.float64))**window
        short=((pressure(after)-pressure(codes)[idx])*empty).sum(1)-pressure(center@POW)[idx]
        signals.extend((best,short))
    if reference:
        return base,x,(center[idx],codes[idx],edges,previews,clean[idx],outer[idx])
    return base,x


def decide(game,fill,net):
    b=encode(game)
    if b is None:
        return None
    base,x=inputs(game,b,fill)
    return b,base,x,scores(net,base,x)
