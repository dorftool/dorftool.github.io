"""V4.1: frozen V3, bounded pairwise corrections and board-value supervision."""
import argparse
import ctypes
import os
from datetime import datetime
import hashlib
import json
from pathlib import Path
import random
import time

from dll_simulator import UnityRandomAdapter
from train_radius3_v4 import ROOT, EXTRA, Fill, INDEX, MATCH, POW, OPP, add, observe, np
RAW = ROOT / "game-generation-config.quest.raw.json"
N = 9**6
NAMES = EXTRA + ("hit10", "hit30", "hit100", "hit_stack", "worst_stack",
                 "competing", "lost_stack", "created_stack", "preview_covered")
HORIZONS = (10, 30, 60)


def build_tables(rules, samples):
    """Sample complete tiles, then sum the probability of each unique compatible
    requirement code once per layout. No independence assumption between edges."""
    rng = UnityRandomAdapter()
    weights = {}
    for i, method in enumerate((rules._sample_regular, rules._sample_quest)):
        for opening in (False, True):
            for seed in range(samples):
                tile = method(rng, 81000000+seed, opening)
                e = tuple(INDEX[t] for t in tile.edges)
                key = min(e[j:]+e[:j] for j in range(6))
                weights.setdefault(key, np.zeros(4))[2*int(opening)+i] += 1
    table = np.zeros((4, N), np.float64)
    compatible = [np.flatnonzero(MATCH[:, i]).tolist()+[0] for i in range(9)]
    for edges, counts in weights.items():
        codes = np.array([0])
        # Direction 0 is the least significant digit (POW[0]); do not mirror layouts.
        for e in reversed(edges):
            codes = (9*codes[:, None]+compatible[e]).ravel()
        rotations = [codes]
        for _ in range(5):
            codes = codes//9 + (codes%9)*9**5
            rotations.append(codes)
        table[:, np.unique(np.concatenate(rotations))] += counts[:, None]
    return (table/samples).astype(np.float32)


def canonical():
    code = np.arange(N, dtype=np.int32)
    result = code.copy()
    for _ in range(5):
        code = code//9 + (code%9)*9**5
        np.minimum(result, code, out=result)
    return result


def opportunity(normal, opening, n, early):
    """P(at least one compatible draw), conditional on unchanged requirements."""
    k = min(n, early)
    return 1 - (1-opening)**k * (1-normal)**(n-k)


class Quality(Fill):
    def __init__(self, rules, table):
        super().__init__([((1,)*6, 1)])
        self.rules, self.table = rules, table
        self.canon = canonical()
        self.trace = []

    def prepare(self, g):
        self.rate = min(1., max(0., self.rules.quest_chance(g.spawn_quest_count())))
        # Current tile and both known previews are already generated.
        self.early = max(0, 5-g.state.placed-3)
        self.draws = max(0, g.state.tiles-3)

    def mix(self, codes, index):
        return (1-self.rate)*self.table[index,codes] + self.rate*self.table[index+1,codes]

    def lookup(self, code):
        return self.mix(code, 2 if self.early else 0)

    def features(self, game, batch):
        self.prepare(game)
        return super().features(game, batch)

    def horizon(self, code, n):
        return opportunity(self.mix(code, 0), self.mix(code, 2), n, self.early)

    def extend_features(self, out, game, batch, center, codes, after, vacant, existed, idx):
        # Count all frontier holes, including those illegal for this particular tile.
        local = batch[0].reshape(-1,36,60)
        from train_radius3_v4 import RING
        req = local[:,RING,:48].reshape(-1,6,6,8)[:,np.arange(6),OPP] @ np.arange(1,9,dtype=np.float32)
        all_keys = self.canon[req.astype(int) @ POW]
        keys = self.canon[after]
        old = self.canon[codes[idx]]
        used = self.canon[center @ POW][idx]
        sorted_keys = np.sort(all_keys)
        rivals = np.searchsorted(sorted_keys, keys, 'right')-np.searchsorted(sorted_keys, keys)
        rivals -= keys == used[:,None]
        # Replace affected requirements, excluding the hole itself.
        for d in range(6):
            rivals -= (keys == old[:,d,None]) & existed[:,d,None]
            rivals += (keys == keys[:,d,None]) & vacant[:,d,None]
        rivals = np.maximum(0,rivals-1)
        size = np.maximum(1,vacant.sum(1))
        for n in HORIZONS[:2]+(100,):
            out.append((self.horizon(after,n)*vacant).sum(1)/size)
        hit = self.horizon(after,self.draws)
        before = self.horizon(codes,self.draws)[idx]
        covered = np.zeros_like(vacant)
        for t in game.state.future[:min(2,max(0,game.state.tiles-1))]:
            mask = self.preview(tuple(INDEX[e] for e in t.tile.edges))
            bits = np.full(after.shape,63,np.uint8)
            for d in range(6):
                bits &= mask[d,(after//POW[d])%9]
            covered |= bits != 0
        out.extend([(hit*vacant).sum(1)/size, np.where(vacant,hit,1).min(1),
                    (vacant*rivals*(1-hit)).sum(1)/size,
                    ((before-hit)*existed).sum(1), (hit*(vacant & ~existed)).sum(1),
                    (covered & vacant).sum(1)])
        if getattr(self,'long_game',False):
            from long_game import extend
            out.extend(extend(game,batch,self,center,codes,after,vacant,existed,idx))

    def board(self, game):
        self.prepare(game)
        board = game.state.board
        codes = []
        for pos in game.frontier():
            code = 0
            for d in range(6):
                tile = board.get(add(pos,d))
                if tile:
                    code += int(POW[d])*INDEX[tile.edges[(d+3)%6]]
            codes.append(code)
        c = np.asarray(codes or [0],int)
        p = self.lookup(c)
        summary = [len(c)/100,p.mean(),p.min(),(p==0).mean(),(p<.05).mean(),
                   self.horizon(c,self.draws).mean(),1-len(np.unique(self.canon[c]))/len(c)]
        return np.concatenate([observe(game),summary]).astype(np.float32)

    def record(self, g):
        s = g.state
        self.trace.append((self.board(g), (s.score,s.tiles,s.perfect,s.completed,s.placed)))

    def targets(self, g):
        s = g.state
        end = (s.score,s.tiles,s.perfect,s.completed,s.placed)
        samples = []
        for i,(obs,stats) in enumerate(self.trace):
            values = []
            for n in HORIZONS:
                future = self.trace[i+n][1] if i+n<len(self.trace) else end
                values.extend((np.subtract(future,stats)/[1000,10,10,5,50]).tolist())
            values.append((s.score-stats[0])/5000)
            samples.append((obs,np.asarray(values,np.float32)))
        self.trace.clear()
        return samples
