from __future__ import annotations

import argparse
import json
import os
import random
import sys
import time
from pathlib import Path
from typing import List, Optional, Sequence, Tuple

import numpy as np


from dll_simulator import DllGame, DllRuleBook, quest_active
from dorfromantik_env import Candidate


FEATURE_NAMES = [
    "bias", "matching_edges", "perfect_six", "mismatch_penalty", "hard_mismatch",
    "quest_progress", "quest_completion", "flag_closure", "projected_tile_yield",
    "frontier_complexity", "distance", "remaining_tiles", "active_quests",
    "current_is_quest", "current_has_flag", "current_path_edges",
    "future1_matching_edges", "future2_matching_edges", "future1_six_slots",
    "future1_five_slots", "future2_six_slots", "future2_five_slots",
    "new_slots", "new_simple_slots", "new_two_type_slots", "new_complex_slots",
    "ring1_tiles", "ring2_tiles", "ring1_open_slots", "ring2_open_slots",
    "local_density", "path_connections", "path_open_ports", "path_side_complexity",
    "task_remaining", "task_openings", "closest_task_remaining", "task_progress_ratio",
    "board_frontier", "same_type_links",
]

# A candidate is not described only by the six neighbors touching its slot.
# These offsets cover every hex within radius three (6 + 12 + 18 = 36 cells),
# in a fixed axial order.  The policy therefore sees the complete local shape
# that can be affected by the next few placements, while the simulator still
# supplies the native hard-mismatch mask separately.
LOCAL_EDGE_VALUES = ("Empty", "Forest", "Village", "Agriculture", "River", "Lake", "TrainTracks", "Station")
LOCAL_QUEST_VALUES = ("Forest", "Village", "Agriculture", "River", "TrainTracks", "Lake")
RADIUS3_OFFSETS = tuple(
    sorted(
        (
        (q, r)
        for q in range(-3, 4)
            for r in range(-3, 4)
            if (q, r) != (0, 0) and max(abs(q), abs(r), abs(q + r)) <= 3
        ),
        key=lambda item: (max(abs(item[0]), abs(item[1]), abs(item[0] + item[1])), item[0], item[1]),
    )
)
