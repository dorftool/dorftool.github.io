"""Build a frozen compatibility table from V9 whole tiles + historical observations."""
import json, hashlib
from collections import Counter
from pathlib import Path
import numpy as np
from generation_v9 import Rules9,Unity9,samples,canon
from train_radius3_fast import INDEX,MATCH
from train_radius3_v41 import RAW,N

ROOT=Path(__file__).resolve().parent
DEST=ROOT/'artifacts/v91_supply'
HISTORY=ROOT/'local-history'
FILES=[]

def sha(p):
    return hashlib.sha256(p.read_bytes()).hexdigest()

def build(n=32768):
    rules=Rules9.from_raw(RAW)
    rng=Unity9()
    layouts={}
    def add(edges,k,mass):
        key=canon(tuple(INDEX[t] for t in edges))
        layouts.setdefault(key,np.zeros(4))[k]+=mass
    observations=[list() for _ in range(4)]
    for _,quest,opening,text,_ in samples_from_files():
        observations[2*int(opening)+int(quest)].append(text.split('|'))
    for k,pool in enumerate(observations):
        # Station insertion is exogenous to regular V9 draws. Reserve its
        # empirical mass separately; smooth non-station counts with V9 samples.
        station=[e for e in pool if 'Station' in e]
        frac=len(station)/max(1,len(pool))
        for e in station:add(e,k,1/len(pool))
        rest=[e for e in pool if 'Station' not in e]
        mass=len(rest)/(len(rest)+4096)
        for e in rest:add(e,k,(1-frac)*mass/len(rest))
        draw=rules._sample_quest if k%2 else rules._sample_regular
        for seed in range(912000000,912000000+n):
            add(draw(rng,seed,k>=2).edges,k,(1-frac)*(1-mass)/n)
    table=np.zeros((4,N))
    compatible=[np.r_[np.flatnonzero(MATCH[:,j]),0] for j in range(9)]
    for edges,w in layouts.items():
        codes=np.array([0])
        for t in reversed(edges):
            codes=(codes[:,None]*9+compatible[t]).ravel()
        variants=[codes]
        for j in range(5):
            codes=codes//9+(codes%9)*9**5
            variants.append(codes)
        table[:,np.unique(np.concatenate(variants))]+=w[:,None]
    assert np.allclose(table[:,0],1) and table.max()<=1+1e-9
    DEST.mkdir(parents=True,exist_ok=True)
    np.save(DEST/'supply.npy',table.clip(0,1).astype(np.float32))
    meta=dict(samples_per_pool=n,layouts=len(layouts),observations=list(map(len,observations)),
              logs={p:sha(HISTORY/p) for p in FILES},config=sha(RAW),table=sha(DEST/'supply.npy'))
    (DEST/'config.json').write_text(json.dumps(meta,indent=2))
    print(meta)

def samples_from_files():
    for p in FILES:yield from samples(HISTORY/p)

if __name__=='__main__':build()
