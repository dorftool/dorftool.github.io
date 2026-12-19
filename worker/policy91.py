"""V9.1 expert gates and optional learned tie breaking. Visible state only."""
import numpy as np
from policy82 import Game
from v8_fast import D,OPP,POW,INDEX,choose as baseline
from train_radius3_fast import MATCH
from train_radius3_v41 import Quality
from supply91 import DEST,sha
import json


def supply(rules,root=DEST):
    path=root/'supply.npy'
    if sha(path)!=json.loads((root/'config.json').read_text())['table']:
        raise ValueError('Invalid V9.1 distribution')
    return Quality(rules,np.load(path,mmap_mode='r'))


def cost(n,p):
    # Sum over every copy, including untouched distant copies of a changed key.
    rate=p/np.maximum(n,1)
    stress=np.maximum(0.,np.log10(.05/np.maximum(rate,1.e-6)))
    return n*(rate<.001),n*(rate<.01),n*stress**2


def changes(all_keys,removed,added,lookup):
    """Canonical codes, zero denotes absent. Exact whole-board histogram delta."""
    keys=np.concatenate((removed,added),axis=1)
    sign=np.r_[-np.ones(removed.shape[1],int),np.ones(added.shape[1],int)]
    order=np.argsort(keys,axis=1)
    sorted_keys=np.take_along_axis(keys,order,axis=1)
    rows,cols=np.where((sorted_keys!=0)&np.concatenate((np.ones((len(keys),1),bool),
                                     sorted_keys[:,1:]!=sorted_keys[:,:-1]),axis=1))
    # Include the first key even when all 13 keys happen to agree.
    ids=sorted_keys[rows,cols]
    before=np.sort(all_keys)
    old=np.searchsorted(before,ids,'right')-np.searchsorted(before,ids)
    new=old+((keys[rows]==ids[:,None])*sign).sum(1)
    if (new<0).any():raise ValueError('negative demand')
    p=lookup(ids).astype(float)
    diff=[np.bincount(rows,weights=y-x,minlength=len(keys))
          for x,y in zip(cost(old,p),cost(new,p))]
    # Report the worst effective opportunity made scarcer by this action.
    worst=np.ones(len(keys))
    more=new>old
    np.minimum.at(worst,rows[more],p[more]/new[more])
    return *diff,worst


def frontier(game,fill,ids):
    b,ring,near,_,_,vacant,fit,edges=game.frame
    idx=b[1][ids]
    empty=vacant[idx]
    edges=edges[ids]
    codes=np.append(ring@POW,0)
    old=codes[near[idx]]
    post=np.where(empty,old+edges*POW[OPP],0)
    fill.prepare(game)
    all_keys=fill.canon[codes[:-1]]
    removed=np.column_stack((all_keys[idx],fill.canon[old]))
    risk=changes(all_keys,removed,fill.canon[post],fill.lookup)
    # Only credit preview slots improved by this move; one card per vacancy.
    degree=np.append((ring!=0).sum(1),0)[near[idx]]+1
    offers=[]
    s=game.state
    for t in s.future[:min(2,max(0,s.tiles-1))]:
        masks=fill.preview(tuple(INDEX[e] for e in t.tile.edges))
        bits=np.append(np.bitwise_and.reduce(masks[D,ring],axis=1),63)
        valid=empty & ((bits[near[idx]] & masks[OPP,edges])!=0)
        offers.append(valid*np.where(degree==6,10,np.where(degree==5,3,np.where(degree==4,.5,0))))
    preview=offers[0].max(1) if offers else np.zeros(len(ids))
    if len(offers)==2:
        pair=offers[0][:,:,None]+offers[1][:,None,:]
        pair[:,D,D]=0
        preview=pair.max((1,2))
    transport=np.isin(edges,[INDEX['TrainTracks'],INDEX['River'],INDEX['Station']])
    links=(transport & fit[ids] & np.isin(ring[idx],[INDEX['River'],INDEX['Lake'],
                          INDEX['Station'],INDEX['TrainTracks']])).sum(1)
    return *risk,preview,links


def rank(game,fill,scores,native=None,expert=False,balanced=False):
    b=game.frame[0]
    a=b[2].T
    allowed=np.arange(len(b[1]))
    mapped={}
    if native is not None:
        edges=game.state.current.tile.edges
        rotations=[edges[-i:]+edges[:-i] for i in range(6)]
        lookup={(x,y,rotations[t]):i for i,((x,y),t) in enumerate(zip(b[3],b[4]))}
        for row in native:
            x,y,t,wrong,spoiled,_=row
            j=lookup.get((x,y,rotations[t]))
            if j is not None and a[1,j]==wrong and a[8,j]==spoiled:
                mapped.setdefault(j,row)
        allowed=np.array(sorted(mapped),int)
        if not len(allowed) or a[1,allowed].min()!=native[:,3].min():return None
    ids=allowed if balanced else allowed[a[1,allowed]==a[1,allowed].min()]
    cash=a[2]+5*(a[3]+a[4])
    if game.state.tiles==1 and (cash[ids]>0).any():
        ids=ids[cash[ids]>0]
    if expert:ids=ids[a[6,ids]==a[6,ids].min()]
    extreme,rare,stress,worst,preview,links=frontier(game,fill,ids)
    progress,shared,seal=game.strategic[ids].T
    fixed=(.42*progress+.2*shared+.5*seal+.3*links+.14*a[10,ids]
           -.12*a[11,ids]+.22*preview+.05*a[5,ids])
    # No trained coefficients in Expert: use only the analytical survival prior.
    # Make degradation expensive but bounded, so filling old holes stays attractive.
    penalty=.35*np.clip(stress,-4,4)+.24*np.clip(rare,-3,3)
    quality=scores[ids]-penalty+fixed*(1 if expert else .12)
    safe=worst>=.001
    if balanced:
        # Experimental control: preserve a learned tradeoff for urgent/valuable
        # mismatches. Penalize the scarcity tail and unrewarded damage.
        quality=scores[ids]-.065*np.clip(stress,-1,4)-.08*rare-.65*(~safe)
        quality-=.38*((a[1,ids]>0)&(cash[ids]==0))
    elif safe.any():quality[~safe]=-np.inf
    k=int(quality.argmax())
    i=int(ids[k])
    game.details=dict(extreme=int(extreme[k]),rare=int(rare[k]),stress=float(stress[k]),
                      worst=float(worst[k]),preview=float(preview[k]),links=int(links[k]))
    return mapped[i][:3] if native is not None else (b,i)


def decide(game,legacy,fill,policy,mode,native=None):
    if mode not in ('baseline','expert','hybrid','balanced'):raise ValueError(mode)
    weights=np.zeros(14) if mode=='expert' else policy
    out=baseline(game,legacy,weights,return_scores=True)
    if out is None:return None
    if mode=='baseline':
        if native is not None:raise ValueError('Use original V8.1 worker for baseline')
        return out[0],int(out[1].argmax())
    return rank(game,fill,out[1],native,mode=='expert',mode=='balanced')
