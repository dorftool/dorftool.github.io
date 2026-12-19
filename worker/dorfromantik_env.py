from __future__ import annotations

import json
import math
import random
from dataclasses import dataclass, field
from pathlib import Path
from typing import Dict, Iterable, List, Optional, Sequence, Tuple

import numpy as np


EMPTY = "Empty"
FOREST = "Forest"
VILLAGE = "Village"
AGRICULTURE = "Agriculture"
RIVER = "River"
LAKE = "Lake"
TRACK = "TrainTracks"
STATION = "Station"
WATER = {RIVER, LAKE}
COMMON = {FOREST, VILLAGE, AGRICULTURE}
HARD = WATER | {TRACK}
DIRS = ((1, 0), (1, -1), (0, -1), (-1, 0), (-1, 1), (0, 1))


def rotate_edges(edges: Sequence[str], rotation: int) -> Tuple[str, ...]:
    rotation %= 6
    return tuple(edges[(index - rotation) % 6] for index in range(6))


def add(pos: Tuple[int, int], direction: int) -> Tuple[int, int]:
    dx, dy = DIRS[direction % 6]
    return pos[0] + dx, pos[1] + dy


def edge_compatible(first: str, second: str) -> bool:
    # This mirrors the constrained-edge behavior extracted from Tile.GetEdgeTypes:
    # stations connect to water/rail/grass, lakes are flexible water/grass edges,
    # and ordinary terrain must meet the same terrain type.
    if first == STATION or second == STATION:
        other = second if first == STATION else first
        return other in {STATION, RIVER, LAKE, TRACK, EMPTY}
    if first == LAKE or second == LAKE:
        other = second if first == LAKE else first
        return other in {EMPTY, RIVER, LAKE}
    if first == RIVER or second == RIVER:
        return first == second
    return first == second


def hard_mismatch(first: str, second: str) -> bool:
    return (first in (RIVER, TRACK) or second in (RIVER, TRACK)) and not edge_compatible(first, second)


@dataclass(frozen=True)
class Tile:
    edges: Tuple[str, ...]
    is_quest: bool = False
    quest_terrain: Optional[str] = None
    quest_target: int = 0
    quest_flag: bool = False
    exact: bool = False

    def rotated(self, rotation: int) -> "Tile":
        return Tile(
            rotate_edges(self.edges, rotation), self.is_quest, self.quest_terrain,
            self.quest_target, self.quest_flag, self.exact,
        )


@dataclass
class Quest:
    anchor: Tuple[int, int]
    terrain: str
    target: int
    flag: bool
    completed: bool = False
    failed: bool = False
    closed: bool = False
    exact: bool = False


@dataclass(frozen=True)
class Candidate:
    position: Tuple[int, int]
    rotation: int
    tile: Tile
    matches: int
    mismatches: int
    hard_mismatches: int
    quest_progress: int
    quest_completions: int
    flag_closures: int
    projected_tiles: int
    frontier_complexity: int
    # Optional strategic metrics populated by the DLL-derived simulator.
    # Keeping this field at the end preserves compatibility with older
    # positional Candidate constructors.
    strategic: Tuple[float, ...] = tuple()


@dataclass
class RuleBook:
    templates: List[Tuple[Tuple[str, ...], float]]
    occupied_edge_probability: Dict[int, float]
    group_probability: Dict[str, float]
    quest_probability_curve: Tuple[Tuple[float, float], ...]
    quest_collections: Dict[str, List[Tuple[int, float]]]
    fallback: bool = False

    @staticmethod
    def _weighted_choice(rng: random.Random, values: Sequence[Tuple[object, float]]) -> object:
        total = sum(max(0.0, weight) for _, weight in values)
        if total <= 0:
            return values[rng.randrange(len(values))][0]
        point = rng.random() * total
        for value, weight in values:
            point -= max(0.0, weight)
            if point <= 0:
                return value
        return values[-1][0]

    @classmethod
    def from_raw(cls, path: Path) -> "RuleBook":
        document = json.loads(path.read_text(encoding="utf-8-sig"))
        objects = document["objects"]
        by_path = {int(row["pathId"]): row for row in objects}
        names = {int(row["pathId"]): row["name"] for row in objects}
        tile_cfg = next(row for row in objects if row["class"] == "TileGenerator")
        tile_id = int(tile_cfg["data"]["configuration"]["m_PathID"])
        tile = by_path[tile_id]["data"]
        seg_edges = {
            int(row["pathId"]): tuple(row["data"].get("edges", []))
            for row in objects if row["class"] == "SegmentType"
        }
        group_names = {
            41478: AGRICULTURE, 41479: FOREST, 41480: TRACK,
            41481: VILLAGE, 41482: RIVER,
        }
        templates: List[Tuple[Tuple[str, ...], float]] = []
        for preset in tile["allTilePresets"]:
            edges = [EMPTY] * 6
            for segment in preset.get("segmentProbabilities", []):
                positions = seg_edges.get(int(segment["segmentType"]["m_PathID"]), ())
                choices = []
                for option in segment.get("possibleTypes", []):
                    gid = int(option["groupType"]["m_PathID"])
                    choices.append((group_names.get(gid, EMPTY), option.get("probabilityInPercent", 0.0)))
                if not choices:
                    continue
                # The segment distributions are retained in the source config.  At
                # this stage the first option gives a stable geometry label; the
                # environment then samples terrain groups using the global group
                # distribution.  This keeps geometry probabilities exact while
                # avoiding a hard-coded old strategy.
                for pos in positions:
                    edges[int(pos)] = choices[0][0]
                # Store the most probable choice; the raw segment distribution is
                # retained separately in the simplified template probability.
            weight = float(preset.get("tilePresetProbability", 0.0))
            templates.append((tuple(edges), weight))
        group_probability = {}
        for row in tile.get("globalGroupTypeProbabilities", []):
            group_probability[group_names.get(int(row["groupType"]["m_PathID"]), EMPTY)] = float(row.get("probabilityInPercent", 0.0))
        quest_manager = next(row for row in objects if row["class"] == "QuestManager")
        quest_cfg = by_path[int(quest_manager["data"]["configuration"]["m_PathID"])]["data"]
        collections: Dict[str, List[Tuple[int, float]]] = {}
        for collection in quest_cfg.get("questTileCollections", []):
            terrain = group_names.get(int(collection["groupType"]["m_PathID"]), EMPTY)
            values = []
            for sub in collection.get("subCollections", []):
                values.append((int(sub.get("occupiedEdges", 1)), float(sub.get("subCollectionProbability", 0.0))))
            collections[terrain] = values
        curve = tuple((float(row["time"]), float(row["value"])) for row in quest_cfg.get("questTileProbabilityCurve", {}).get("m_Curve", []))
        return cls(
            templates,
            {int(row["name"].split("X", 1)[0].split()[-1]): float(row["collectionProbability"]) for row in tile["tilePresetCollections"]},
            group_probability,
            curve,
            collections,
        )

    @classmethod
    def fallback_model(cls, model_path: Path) -> "RuleBook":
        model = json.loads(model_path.read_text(encoding="utf-8-sig"))
        tile = model["tile"]
        templates = []
        for occupied, probability in tile.get("occupiedEdgeProbability", {}).items():
            count = int(occupied)
            if count == 0:
                edges = (EMPTY,) * 6
            else:
                edges = tuple([FOREST] * count + [EMPTY] * (6 - count))
            templates.append((edges, float(probability)))
        return cls(templates, {int(k): float(v) for k, v in tile.get("occupiedEdgeProbability", {}).items()}, tile.get("groupProbability", {}), tuple(), {}, True)

    def quest_chance(self, active_count: int) -> float:
        if not self.quest_probability_curve:
            return 0.12 if active_count < 3 else 0.03
        x = float(active_count)
        curve = self.quest_probability_curve
        if x <= curve[0][0]:
            return curve[0][1]
        for (x0, y0), (x1, y1) in zip(curve, curve[1:]):
            if x0 <= x <= x1:
                ratio = (x - x0) / max(1e-6, x1 - x0)
                return y0 + ratio * (y1 - y0)
        return curve[-1][1]

    def sample_tile(self, rng: random.Random, active_quests: int = 0, allow_quest: bool = True) -> Tile:
        if not self.templates:
            edges = tuple(rng.choice((EMPTY, FOREST, VILLAGE, AGRICULTURE)) for _ in range(6))
        else:
            edges = tuple(self._weighted_choice(rng, [(item[0], item[1]) for item in self.templates]))
        # The raw config identifies generic Water. Until the refreshed install is
        # extracted with hybrid metadata, split it conservatively into lake/river.
        normalized = tuple(LAKE if edge == RIVER and rng.random() < 0.35 else edge for edge in edges)
        if allow_quest and rng.random() < min(0.28, self.quest_chance(active_quests) * 0.12):
            terrain = rng.choice((FOREST, VILLAGE, AGRICULTURE, RIVER, TRACK))
            options = self.quest_collections.get(terrain, [])
            target = int(self._weighted_choice(rng, options)) if options else rng.randint(2, 6)
            return Tile(normalized, True, terrain, max(1, target), rng.random() < 0.30)
        return Tile(normalized)


@dataclass
class EnvState:
    board: Dict[Tuple[int, int], Tile] = field(default_factory=dict)
    quests: List[Quest] = field(default_factory=list)
    tiles: int = 20
    score: int = 0
    placed: int = 0
    perfect: int = 0
    completed: int = 0
    flags_closed: int = 0
    failed: int = 0
    current: Optional[Tile] = None
    future: Tuple[Tile, ...] = tuple()


class DorfromantikEnv:
    """Rules-first compact simulator for policy learning.

    It deliberately exposes candidates instead of a fixed global action index.
    The policy scores candidate features, making it compatible with the game's
    variable frontier and rotation action space.
    """

    def __init__(self, rules: RuleBook, seed: int = 0, max_tiles: int = 150):
        self.rules = rules
        self.seed = seed
        self.rng = random.Random(seed)
        self.max_tiles = max_tiles
        self.state = EnvState()

    def reset(self, seed: Optional[int] = None) -> np.ndarray:
        if seed is not None:
            self.rng.seed(seed)
        self.state = EnvState()
        first = self.rules.sample_tile(self.rng, 0, allow_quest=False)
        self.state.board[(0, 0)] = first
        self.state.placed = 1
        self.state.current = self.rules.sample_tile(self.rng, 0)
        self.state.future = (self.rules.sample_tile(self.rng, 0), self.rules.sample_tile(self.rng, 0))
        self.state.quests = []
        return self.observation()

    def frontier(self) -> List[Tuple[int, int]]:
        result = set()
        for position in self.state.board:
            for direction in range(6):
                target = add(position, direction)
                if target not in self.state.board:
                    result.add(target)
        return sorted(result)

    def _component(self, board: Dict[Tuple[int, int], Tile], anchor: Tuple[int, int], terrain: str) -> Tuple[set, set]:
        if anchor not in board:
            return set(), set()
        visited = {anchor}
        queue = [anchor]
        while queue:
            position = queue.pop()
            tile = board[position]
            for direction in range(6):
                if tile.edges[direction] not in ({terrain} if terrain not in WATER else WATER | {STATION}):
                    continue
                neighbor_position = add(position, direction)
                neighbor = board.get(neighbor_position)
                if neighbor is None:
                    continue
                if neighbor_position in visited:
                    continue
                neighbor_edge = neighbor.edges[(direction + 3) % 6]
                if terrain == TRACK:
                    ok = neighbor_edge in {TRACK, STATION}
                elif terrain in WATER:
                    ok = neighbor_edge in WATER | {STATION}
                else:
                    ok = neighbor_edge == terrain
                if ok:
                    visited.add(neighbor_position)
                    queue.append(neighbor_position)
        open_targets = set()
        for position in visited:
            tile = board[position]
            for direction in range(6):
                if tile.edges[direction] not in ({terrain} if terrain not in WATER else WATER | {STATION}):
                    continue
                target = add(position, direction)
                if target not in board:
                    open_targets.add(target)
        return visited, open_targets

    def _project(self, tile: Tile, position: Tuple[int, int], rotation: int) -> Tuple[Dict[Tuple[int, int], Tile], int, int, int, int, int, int, List[Quest]]:
        placed = tile.rotated(rotation)
        board = dict(self.state.board)
        board[position] = placed
        matches = mismatches = hard_mismatches = 0
        for direction in range(6):
            neighbor = self.state.board.get(add(position, direction))
            if neighbor is None:
                continue
            first = placed.edges[direction]
            second = neighbor.edges[(direction + 3) % 6]
            if edge_compatible(first, second):
                matches += 1
            else:
                mismatches += 1
                hard_mismatches += int(hard_mismatch(first, second))
        quests = [Quest(q.anchor, q.terrain, q.target, q.flag, q.completed, q.failed, q.closed) for q in self.state.quests]
        completions = flag_closures = progress_gain = 0
        for quest in quests:
            component, openings = self._component(board, quest.anchor, quest.terrain)
            before_component, _ = self._component(self.state.board, quest.anchor, quest.terrain)
            before = len(before_component)
            after = len(component)
            progress_gain += max(0, after - before)
            if not quest.completed and after >= quest.target:
                quest.completed = True
                completions += 1
            if quest.completed and quest.flag and not quest.closed and not openings:
                quest.closed = True
                flag_closures += 1
        return board, matches, mismatches, hard_mismatches, progress_gain, completions, flag_closures, quests

    def candidates(self) -> List[Candidate]:
        if self.state.current is None:
            return []
        values: List[Candidate] = []
        for position in self.frontier():
            for rotation in range(6):
                board, matches, mismatches, hard, progress, completions, flag_closures, quests = self._project(self.state.current, position, rotation)
                if hard > 0:
                    continue
                complexity = 0
                for direction in range(6):
                    target = add(position, direction)
                    if target in board:
                        continue
                    edge = board[position].edges[direction]
                    complexity += int(edge in COMMON or edge in HARD)
                refund = int(matches > 0 and mismatches == 0)
                values.append(Candidate(position, rotation, self.state.current, matches, mismatches, hard, progress, completions, flag_closures, refund + completions * 5 + flag_closures * 5, complexity))
        return values

    def _feature(self, candidate: Candidate) -> np.ndarray:
        stack_ratio = min(1.0, self.state.tiles / 100.0)
        active = min(10, len(self.state.quests)) / 10.0
        return np.array([
            1.0, candidate.matches / 6.0, candidate.mismatches / 6.0,
            candidate.quest_progress / 10.0, candidate.quest_completions / 4.0,
            candidate.flag_closures / 4.0, candidate.projected_tiles / 12.0,
            -candidate.frontier_complexity / 6.0, stack_ratio, active,
            int(candidate.tile.is_quest), int(candidate.tile.quest_flag),
        ], dtype=np.float64)

    def action_features(self, values: Sequence[Candidate]) -> np.ndarray:
        return np.vstack([self._feature(candidate) for candidate in values]) if values else np.zeros((0, 12), dtype=np.float64)

    def step(self, action_index: int) -> Tuple[np.ndarray, float, bool, Dict[str, float]]:
        values = self.candidates()
        if not values:
            return self.observation(), -100.0, True, {"reason": "no_legal_candidate"}
        candidate = values[max(0, min(action_index, len(values) - 1))]
        board, matches, mismatches, hard, progress, completions, flag_closures, quests = self._project(self.state.current, candidate.position, candidate.rotation)
        if hard > 0:
            return self.observation(), -100.0, True, {"reason": "hard_mismatch"}
        before_score = self.state.score
        before_closed = sum(1 for q in self.state.quests if q.closed)
        self.state.board = board
        self.state.quests = quests
        self.state.tiles -= 1
        self.state.placed += 1
        self.state.perfect += int(matches > 0 and mismatches == 0)
        self.state.completed += completions
        closed_now = max(0, flag_closures, sum(1 for q in quests if q.closed) - before_closed)
        self.state.flags_closed += closed_now
        self.state.tiles += int(matches > 0 and mismatches == 0) + completions * 5 + closed_now * 5
        self.state.score += matches * 10 + completions * 100 + closed_now * 100
        if self.state.current.is_quest:
            self.state.quests.append(Quest(candidate.position, self.state.current.quest_terrain or FOREST, self.state.current.quest_target or 3, self.state.current.quest_flag))
        self.state.current = self.state.future[0]
        self.state.future = (self.state.future[1], self.rules.sample_tile(self.rng, len(self.state.quests)))
        done = self.state.tiles <= 0 or self.state.placed >= self.max_tiles
        reward = float(self.state.score - before_score)
        if done:
            reward -= 100.0 * len([q for q in self.state.quests if not q.completed and not q.failed])
        return self.observation(), reward, done, {"matches": matches, "mismatches": mismatches, "score": self.state.score, "tiles": self.state.tiles, "completed": completions, "progress": progress}

    def observation(self) -> np.ndarray:
        counts = [0.0] * 8
        for tile in self.state.board.values():
            for edge in tile.edges:
                counts[[EMPTY, FOREST, VILLAGE, AGRICULTURE, RIVER, LAKE, TRACK, STATION].index(edge)] += 1.0
        scale = max(1.0, sum(counts))
        current = self.state.current.edges if self.state.current else (EMPTY,) * 6
        one_hot = []
        for edge in current:
            one_hot.extend([float(edge == value) for value in (EMPTY, FOREST, VILLAGE, AGRICULTURE, RIVER, LAKE, TRACK, STATION)])
        board_features = np.asarray(counts, dtype=np.float64) / scale
        # Include the current tile and the two revealed future tiles so a policy
        # can learn look-ahead instead of relying on hidden state.
        tile_values = (EMPTY, FOREST, VILLAGE, AGRICULTURE, RIVER, LAKE, TRACK, STATION)
        visible = (self.state.current,) + tuple(self.state.future[:2])
        preview = []
        for tile in visible:
            edge_counts = [tile.edges.count(value) / 6.0 for value in tile_values] if tile else [0.0] * 8
            preview.extend(edge_counts)
        return np.concatenate([board_features, np.asarray(preview, dtype=np.float64)])
