"""V4: on-policy, same-position ranking over all legal rotations."""
import argparse
import ctypes
import os
from datetime import datetime
from itertools import count
from collections import Counter
from functools import lru_cache
import json
from pathlib import Path
import random
import time

from train_radius3_fast import INDEX, MATCH, RADIUS3_OFFSETS, add, score_delta
from train_radius3_v3 import ART, ROOT, encode as full_encode, observe, np, play
BASE = ART / "v3_hour_1216" / "best.pt"
LEGACY_EXTRA = ("score", "net_tiles", "consumed_p", "new_p", "neighbor_p_delta",
         "min_p", "blocked_delta", "fragile_delta", "open_river", "open_rail",
         "river_p", "rail_p", "next1_gain", "next1_lost", "next1_best",
         "next2_gain", "next2_lost", "next2_best")
EXTRA = LEGACY_EXTRA + ("new_mean_p", "new_min_p", "existing_min_p",
                        "worst_p_drop", "next1_new", "next2_new")
# 0 means no requirement, 1..8 use V3's original edge indices.
POW = 9 ** np.arange(6)
OPP = (np.arange(6) + 3) % 6
RING = np.array([RADIUS3_OFFSETS.index(add((0, 0), d)) for d in range(6)])
AROUND = np.array([[RADIUS3_OFFSETS.index(add(add((0, 0), d), j))
                    if j != OPP[d] else 36 for j in range(6)] for d in range(6)])


class Layout:
    """Cache only board indices, never stale quest or edge values. Simulator steps
    append one tile to an ordered dictionary. Branches share immutable rows."""
    def __init__(self, previous, board):
        self.board = board
        self.rows = {}
        if previous is not None and len(board) == len(previous.board)+1:
            x, y = next(reversed(board))
            dirty = {(x-dx,y-dy) for dx,dy in RADIUS3_OFFSETS}
            self.rows = {p:v for p,v in previous.rows.items() if p not in dirty and p not in board}

    def indices(self, board, ids, slots):
        for p in slots:
            if p not in self.rows:
                x, y = p
                self.rows[p] = np.array([ids.get((x+dx,y+dy),0) for dx,dy in RADIUS3_OFFSETS],
                                        dtype=np.int32)
        return np.asarray([self.rows[p] for p in slots], dtype=np.int32)


def encode(game):
    cache = getattr(game, "_v4_layout", None)
    if cache is None or cache.board is not game.state.board:
        cache = game._v4_layout = Layout(cache, game.state.board)
    return full_encode(game, cache)


def history(path):
    counts = Counter()
    seen = set()
    with path.open(encoding="utf-8-sig") as src:
        for line in src:
            row = json.loads(line)
            edges = row.get("tileEdges", "").split("|")
            if len(edges) != 6 or not set(edges) <= INDEX.keys():
                continue
            key = row["session"], row["step"]
            if key in seen:
                continue
            seen.add(key)
            e = tuple(INDEX[t] for t in edges)
            counts[min(e[i:] + e[:i] for i in range(6))] += 1
    if not counts:
        raise ValueError("No unambiguous historical layouts")
    return sorted(counts.items())


class Fill:
    """One bit per observed layout; union rotations before summing frequencies."""
    def __init__(self, counts, names=EXTRA):
        self.names = names
        self.counts = counts
        self.n = sum(n for _, n in counts)
        self.weights = np.array([n for _, n in counts], np.float64) / self.n
        self.compat = MATCH.copy()
        self.compat[0] = True
        edges = np.array([e for e, _ in counts])
        self.masks = [[int.from_bytes(np.packbits(self.compat[t, edges[:, d]],
                      bitorder="little").tobytes(), "little") for t in range(9)] for d in range(6)]
        self.prob = np.full(9**6, -1, np.float32)

    def lookup(self, code):
        missing = np.unique(code[self.prob[code] < 0])
        for k in missing.tolist():
            req = [(d, k // int(POW[d]) % 9) for d in range(6) if k // int(POW[d]) % 9]
            union = 0
            for turn in range(6):
                possible = (1 << len(self.weights)) - 1
                for d, t in req:
                    possible &= self.masks[(d + turn) % 6][t]
                union |= possible
            bits = np.unpackbits(np.frombuffer(union.to_bytes((len(self.weights)+7)//8, "little"),
                                               np.uint8), bitorder="little")[:len(self.weights)]
            self.prob[k] = self.weights @ bits
        return self.prob[code]

    @lru_cache(maxsize=64)
    def preview(self, edges):
        # Each digit is a required edge. A bit marks a compatible rotation.
        masks = np.zeros((6, 9), np.uint8)
        for turn in range(6):
            masks |= self.compat[:, np.roll(edges, turn)].T.astype(np.uint8) << turn
        return masks

    def features(self, game, batch):
        local, slots, actions = batch[:3]
        ids, idx = np.unique(slots, return_inverse=True)
        layout = local[ids].reshape(-1, 36, 60)[:, :, :48].reshape(-1, 36, 6, 8)
        board = np.zeros((len(ids), 37, 6), np.int16)
        board[:, :36] = layout @ np.arange(1, 9, dtype=np.float32)
        center = board[:, RING, OPP]
        # Only the six surrounding holes can change their requirements.
        old = board[:, AROUND, OPP]
        count = np.count_nonzero(old, axis=2)
        vacant = (center == 0)[idx]
        existed = vacant & (count[idx] > 0)
        created = vacant & ~existed
        edges = actions[:, 20:68].reshape(-1, 6, 8).argmax(2) + 1
        codes = old @ POW
        after = codes[idx] + edges * POW[OPP]
        before_p = self.lookup(codes)[idx]
        p = self.lookup(after)
        river, rail = vacant & (edges == INDEX["River"]), vacant & (edges == INDEX["TrainTracks"])
        a = actions.T
        features = [score_delta(a[0], a[2], a[3], a[4]) / 100, a[2]+5*(a[3]+a[4])-1,
                    self.lookup(center @ POW)[idx], (p * created).sum(1),
                    ((p-before_p)*existed).sum(1), np.where(vacant, p, 1).min(1)]
        for cutoff in (0., .05):
            features.append(((p <= cutoff) & vacant).sum(1) - ((before_p <= cutoff) & existed).sum(1))
        features.extend([river.sum(1), rail.sum(1), (river*p).sum(1), (rail*p).sum(1)])
        new_hits = []
        for draw in game.state.future[:2]:
            masks = self.preview(tuple(INDEX[t] for t in draw.tile.edges))
            fits = np.bitwise_and.reduce(masks[np.arange(6), old], axis=2)[idx]
            improved = vacant & ((fits & masks[OPP, edges]) != 0)
            lost = existed & (fits != 0) & ~improved
            features.extend([improved.sum(1), lost.sum(1), ((count[idx]+1)*improved).max(1)])
            new_hits.append((improved & created).sum(1))
        if self.names == EXTRA:
            # Action[11] already records how many new holes exist. Zero means
            # no sample, not a perfect 100% fill rate for a nonexistent hole.
            n = created.sum(1)
            features.extend([features[3] / np.maximum(n, 1),
                             np.where(n, np.where(created, p, 1).min(1), 0),
                             np.where(existed.any(1), np.where(existed, p, 1).min(1), 0),
                             ((before_p-p)*existed).max(1), *new_hits])
        if hasattr(self, "extend_features"):
            self.extend_features(features, game, batch, center, codes, after, vacant, existed, idx)
        return np.stack(features, axis=1).astype(np.float32)
