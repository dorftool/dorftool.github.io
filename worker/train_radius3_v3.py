"""Visible-state V3 policy, full-return critic and paired rollout training."""
import argparse
import collections
import copy
import json
import random
import time
from pathlib import Path

import numpy as np
from train_radius3_fast import ROOT, encode, play, DllGame, DllRuleBook
from dll_simulator import GeneratedTile, quest_active
from dorfromantik_env import Tile

ART = ROOT / "artifacts"
STATE = 12
SCALE = (5000., 120.)


def observe(game):
    """No deck, generator counts or seeds are available to the policy."""
    s = game.state
    active = [q for q in s.quests if quest_active(q)]
    game._prepare_baseline_components()
    openings = [len(game._baseline_components[q.anchor, q.terrain][1]) for q in active]
    n = max(1, s.placed)
    return np.array([s.tiles / 40, s.placed / 200, s.score / 10000, s.completed / 20,
                     s.perfect / n, s.flags_closed / 5, s.failed / 10, len(active) / 10,
                     sum(q.exact for q in active) / 5, sum(q.completed for q in active) / 5,
                     sum(openings) / 40, sum(v <= 1 for v in openings) / 5], np.float32)
