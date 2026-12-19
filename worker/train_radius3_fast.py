"""Batched radius-three action scorer. One row per distinct legal placement."""
from __future__ import annotations

import argparse
import json
import random
import time
from pathlib import Path

import numpy as np
from dll_simulator import DllGame, DllRuleBook, quest_active, score_delta
from dorfromantik_env import Candidate, add, edge_compatible, hard_mismatch
from train_dll_simulator import LOCAL_EDGE_VALUES, RADIUS3_OFFSETS
ROOT = Path(__file__).parent
INDEX = {t: i + 1 for i, t in enumerate(LOCAL_EDGE_VALUES)}
MATCH = np.array([[bool(a and b and edge_compatible(a, b)) for b in [None, *INDEX]] for a in [None, *INDEX]])
INVALID = np.array([[bool(a and b and hard_mismatch(a, b)) for b in [None, *INDEX]] for a in [None, *INDEX]])
FEATURES = ("matches", "mismatches", "perfect", "completions", "flags", "progress", "failures",
            "clean_neighbors", "spoiled_neighbors", "clean_tile", "near_perfect", "new_slots",
            "river_links", "rail_links", "stack", "active", "is_quest", "exact", "flag", "target")
CELLS = 36
CELL_WIDTH = 6 * 8 + 12
ACTION_WIDTH = len(FEATURES) + 3 * (6 * 8 + 12)


def tile_vector(tile, quest=None):
    v = np.zeros(60, np.float32)
    for i, e in enumerate(tile.edges):
        v[i * 8 + INDEX[e] - 1] = 1
    if tile.is_quest:
        v[48:54] = (1, tile.exact, tile.quest_flag, np.log1p(tile.quest_target) / 6,
                    bool(quest and quest.completed), bool(quest and (quest.failed or quest.closed)))
        v[54 + INDEX[tile.quest_terrain] - 2] = 1
    return v


def encode(game, layout_cache=None):
    state = game.state
    board = state.board
    current = state.current.tile
    # Symmetric rotations have identical actions in this simulator.
    rotations = {}
    for i, tile in enumerate(game._rotations(current)):
        rotations.setdefault(tile, i)
    variants = list(rotations)
    slot_list = game.frontier()
    if not slot_list:
        return None
    ids = {p: i for i, p in enumerate(board, 1)}
    anchors = {q.anchor: q for q in state.quests}
    cells = np.zeros((len(board) + 1, CELL_WIDTH), np.float32)
    clean = {}
    for p, tile in board.items():
        v = tile_vector(tile, anchors.get(p))
        cells[ids[p]] = v
        count = 0
        for d, e in enumerate(tile.edges):
            other = board.get(add(p, d))
            if other is not None:
                if not edge_compatible(e, other.edges[(d + 3) % 6]):
                    count = -1
                    break
                count += 1
        clean[p] = count
    if layout_cache is None:
        layout = np.array([[ids.get((x + dx, y + dy), 0) for dx, dy in RADIUS3_OFFSETS]
                           for x, y in slot_list], dtype=np.int32)
    else:
        layout = layout_cache.indices(board, ids, slot_list)
    surroundings = np.zeros((len(slot_list), 6), np.int8)
    counts = np.full_like(surroundings, -1)
    new = np.zeros(len(slot_list), np.int16)
    frontier = set(slot_list)
    for i, p in enumerate(slot_list):
        for d in range(6):
            n = add(p, d)
            if n in board:
                surroundings[i, d] = INDEX[board[n].edges[(d + 3) % 6]]
                counts[i, d] = clean[n]
            elif n not in frontier:
                new[i] += 1
    edges = np.array([[INDEX[e] for e in t.edges] for t in variants], np.int8)
    invalid = INVALID[surroundings[:, None, :], edges].any(axis=2)
    s, r = np.where(~invalid)
    if not len(s):
        return None
    other = surroundings[s]
    fit = MATCH[other, edges[r]]
    prior = counts[s]
    matches = fit.sum(axis=1)
    wrong = (other != 0).sum(axis=1) - matches
    if getattr(game, '_perfect_first', False):
        # Preserve the unpruned per-slot legality feature seen during V5 training.
        game._legal_counts = np.bincount(s,minlength=len(slot_list))
        keep = wrong == wrong.min()
        s,r,other,fit,prior,matches,wrong = (
            a[keep] for a in (s,r,other,fit,prior,matches,wrong))
    perfect = (matches == 6) + ((prior == 5) & fit).sum(axis=1)
    values = np.zeros((len(s), ACTION_WIDTH), np.float32)
    values[:, 0:3] = np.stack((matches, wrong, perfect), axis=1)
    values[:, 7:14] = np.stack((
        ((prior >= 0) & fit).sum(1), ((prior >= 0) & ~fit).sum(1), wrong == 0,
        ((prior == 4) & fit).sum(1), new[s], (fit & (other == INDEX["River"])).sum(1),
        (fit & (other == INDEX["TrainTracks"])).sum(1)), axis=1)
    active = sum(map(quest_active, state.quests))
    values[:, 14:20] = (state.tiles / 40, active / 10, current.is_quest, current.exact,
                        current.quest_flag, np.log1p(current.quest_target) / 6)
    values[:, 20:80] = np.array([tile_vector(t) for t in variants])[r]
    values[:, 80:] = np.concatenate([tile_vector(t.tile) for t in state.future[:2]])
    game._prepare_baseline_components()
    affected = set().union(*(v[1] for v in game._baseline_components.values()))
    positions = [slot_list[i] for i in s]
    turns = [rotations[variants[j]] for j in r]
    project = getattr(game, 'batch_quests', None)
    if project is not None:
        project(positions, turns, values)
        return cells[layout].reshape(len(slot_list), -1), s, values, positions, turns
    # Only a placement at an open end can affect an existing quest.
    for i, p in enumerate(positions):
        if not current.is_quest and p not in affected:
            continue
        _, _, _, _, progress, completions, closures, quests = game._project(current, p, turns[i])
        values[i, 3:7] = completions, closures, np.log1p(progress), sum(q.failed for q in quests) - state.failed
    return cells[layout].reshape(len(slot_list), -1), s, values, positions, turns


def play(game, batch, i):
    _, _, values, positions, turns = batch
    v = values[i]
    candidate = Candidate(positions[i], turns[i], game.state.current.tile, int(v[0]), int(v[1]), 0,
                          int(v[5]), int(v[3]), int(v[4]), int(v[2] + 5 * (v[3] + v[4])), 0)
    reward, done, _ = game.step(0, [candidate])
    if reward != score_delta(v[0], v[2], v[3], v[4]):
        raise AssertionError("candidate projection disagrees with executed reward")
    return reward, done
