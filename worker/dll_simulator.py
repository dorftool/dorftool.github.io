"""Offline simulator derived from the game's managed DLL and extracted assets.

This does not load Unity's native player.  It mirrors the managed IL in
TileGenerator/TileStack/QuestTileGenerator and uses the extracted TileGen and
QuestSystemConfiguration objects.  The Unity native RNG is represented by a
deterministic adapter; the seed/counter flow is the part taken directly from
Assembly-CSharp.dll.
"""

from __future__ import annotations

import argparse
import json
import random
import re
from dataclasses import dataclass, field
from pathlib import Path
from typing import Dict, Iterable, List, Optional, Sequence, Tuple

from dorfromantik_env import (
    AGRICULTURE,
    COMMON,
    DIRS,
    EMPTY,
    FOREST,
    LAKE,
    RIVER,
    STATION,
    TRACK,
    VILLAGE,
    WATER,
    Candidate,
    Quest,
    Tile,
    add,
    edge_compatible,
    hard_mismatch,
    rotate_edges,
)


GROUP_IDS = {
    41478: AGRICULTURE,
    41479: FOREST,
    41480: TRACK,
    41481: VILLAGE,
    41482: "Water",
}
GROUP_CONSTRAINING = {TRACK, "Water"}


class UnityRandomAdapter:
    """Deterministic adapter for UnityEngine.Random's calls used by the DLL.

    Unity's native xorshift implementation is not callable without UnityPlayer;
    this adapter keeps the same InitState/Range/value call sequence so the
    simulator can be calibrated against runtime logs without changing the
    generation model.
    """

    def __init__(self) -> None:
        self._rng = random.Random(0)

    def init_state(self, seed: int) -> None:
        self._rng.seed(int(seed))

    def value(self) -> float:
        return self._rng.random()

    def range_int(self, minimum: int, maximum: int) -> int:
        if maximum <= minimum:
            return minimum
        return self._rng.randrange(minimum, maximum)

    def range_float(self, minimum: float, maximum: float) -> float:
        return minimum + (maximum - minimum) * self.value()


@dataclass(frozen=True)
class SegmentSpec:
    path_id: int
    edges: Tuple[int, ...]
    options: Tuple[Tuple[str, float], ...]


@dataclass(frozen=True)
class TilePresetSpec:
    name: str
    weight: float
    segments: Tuple[SegmentSpec, ...]


@dataclass(frozen=True)
class QuestPresetSpec:
    terrain: str
    target: int
    segment_types: Tuple[int, ...]
    weight: float
    layout: Tuple[str, ...] = ()


@dataclass(frozen=True)
class GeneratedTile:
    tile: Tile
    seed: int
    is_quest: bool


def weighted_choice(rng: UnityRandomAdapter, values: Sequence[Tuple[object, float]]) -> object:
    total = sum(max(0.0, float(weight)) for _, weight in values)
    if total <= 0.0:
        return values[rng.range_int(0, len(values))][0]
    point = rng.range_float(0.0, total)
    for value, weight in values:
        point -= max(0.0, float(weight))
        if point <= 0.0:
            return value
    return values[-1][0]


def quest_layout(name, terrain, watched, paths, shapes):
    labels = {"F": FOREST, "V": VILLAGE, "A": AGRICULTURE, "W": RIVER, "T": TRACK}
    parts = re.findall(r"([1-6][A-D])([FVAWT]?)", name)

    def fill(index, edges):
        if index == len(parts):
            return tuple(edges)
        shape, suffix = parts[index]
        kind = labels.get(suffix, terrain)
        if kind == RIVER and shape in ("2A", "3A", "4A", "5A", "6A"):
            kind = LAKE
        offsets = shapes[paths[shape]]
        options = [tuple((e + r) % 6 for e in offsets) for r in range(6)]
        if index == 0:
            options.sort(key=lambda option: set(option) != set(watched))
        for option in options:
            if all(edges[d] == EMPTY for d in option):
                result = edges.copy()
                for d in option:
                    result[d] = kind
                found = fill(index + 1, result)
                if found:
                    return found
        return ()

    return fill(0, [EMPTY] * 6) if parts else ()


def quest_active(quest):
    return not quest.failed and not quest.closed and (not quest.completed or quest.flag)


def spawn_count(quests):
    """LockQuest stays payable but has countsTowardsQuestLimit=0."""
    return sum(not q.completed and quest_active(q) for q in quests)


def element_count(tile, terrain):
    # Approximate primary elements from segment prefabs. Adjacent segments
    # of the same terrain are still represented as one group per tile.
    n = tile.edges.count(terrain)
    if terrain == FOREST:
        return (0, 4, 10, 17, 21, 26, 33)[n]
    if terrain == VILLAGE:
        return n
    if terrain == AGRICULTURE:
        return (0, 1, 1, 2, 3, 4, 4)[n]
    return 1


def score_delta(matches, perfect, completions, closures):
    return 10 * matches + 60 * perfect + 100 * completions + 50 * closures


class DllRuleBook:
    def __init__(
        self,
        presets: Sequence[TilePresetSpec],
        segment_edges: Dict[int, Tuple[int, ...]],
        hybrids: Dict[int, Tuple[int, float]],
        quests: Sequence[QuestPresetSpec],
        quest_curve: Sequence[Tuple[float, float]],
    ) -> None:
        self.presets = tuple(presets)
        self.segment_edges = segment_edges
        self.hybrids = hybrids
        self.quests = tuple(quests)
        self.quest_curve = tuple(quest_curve)

    @classmethod
    def from_raw(cls, path: Path, tile_config_path: Optional[int] = None) -> "DllRuleBook":
        document = json.loads(path.read_text(encoding="utf-8-sig"))
        objects = document["objects"]
        by_path = {int(row["pathId"]): row for row in objects}
        configs = [row for row in objects if row["class"] == "TileGenConfiguration"]
        if not configs:
            raise ValueError("raw asset dump contains no TileGenConfiguration")
        if tile_config_path is None:
            generator = next(row for row in objects if row["class"] == "TileGenerator")
            tile_config_path = int(generator["data"]["configuration"]["m_PathID"])
        config = by_path[int(tile_config_path)]["data"]

        segment_edges: Dict[int, Tuple[int, ...]] = {}
        for row in objects:
            if row["class"] != "SegmentType":
                continue
            edges = tuple(int(x) for x in row["data"].get("edges", []))
            # Normal TileGen segments refer to path IDs. Keep both segment
            # identifiers here. Quest allSegmentTypes contains group IDs.
            segment_edges[int(row["pathId"])] = edges
            segment_edges[int(row["data"].get("id", 0))] = edges
        water = next(row for row in objects if row["class"] == "GroupType" and row["name"] == "Water")
        hybrids: Dict[int, Tuple[int, float]] = {}
        for variant in water["data"].get("hybridSegmentVariants", []):
            original = int(variant["originalType"]["m_PathID"])
            hybrid = int(variant["hybridType"]["m_PathID"])
            hybrids[original] = (hybrid, float(variant.get("hybridProbability", 0.0)))

        presets: List[TilePresetSpec] = []
        for raw in config.get("allTilePresets", []):
            segments: List[SegmentSpec] = []
            for segment in raw.get("segmentProbabilities", []):
                path_id = int(segment["segmentType"]["m_PathID"])
                options = []
                for option in segment.get("possibleTypes", []):
                    group = GROUP_IDS.get(int(option["groupType"]["m_PathID"]), EMPTY)
                    options.append((group, float(option.get("probabilityInPercent", 0.0))))
                segments.append(SegmentSpec(path_id, segment_edges.get(path_id, ()), tuple(options)))
            presets.append(
                TilePresetSpec(
                    str(raw.get("name", "")),
                    float(raw.get("tilePresetProbability", raw.get("rawProbability", 0.0))),
                    tuple(segments),
                )
            )

        quest_rows = [row for row in objects if row["class"] == "QuestSystemConfiguration"]
        quest_config = next((row for row in quest_rows if row["name"] == "QuestSystemConfig_Default"), quest_rows[0])
        quest_data = quest_config["data"]
        quests: List[QuestPresetSpec] = []
        # QuestTile references in QuestSystemConfiguration point to the
        # prefab's GameObject path ID.  The prefab ID string encodes the real
        # segment geometry (for example fields_bigtree_2A-4AF).
        quest_prefabs = {
            int(row["data"].get("m_GameObject", {}).get("m_PathID", 0)): row["data"]
            for row in objects
            if row["class"] == "QuestTile"
        }
        shape_to_path = {
            "1A": 41523, "2A": 41527, "2B": 41528, "2C": 41529,
            "3A": 41530, "3B": 41531, "3C": 41532, "3D": 41533,
            "4A": 41534, "4B": 41535, "4C": 41524,
            "5A": 41525, "6A": 41526,
        }

        def quest_terrain_from_id(identifier: str, fallback: str) -> str:
            value = identifier.lower()
            if value.startswith("forest_"):
                return FOREST
            if value.startswith("fields_"):
                return AGRICULTURE
            if value.startswith("village_"):
                return VILLAGE
            if value.startswith("train_"):
                return TRACK
            if value.startswith("water_"):
                return RIVER
            return fallback

        def quest_shapes(identifier: str) -> Tuple[int, ...]:
            result = []
            for match in re.finditer(r"([1-6][A-D])", identifier.upper()):
                path_id = shape_to_path.get(match.group(1))
                if path_id is not None:
                    result.append(path_id)
            return tuple(result)

        for collection in quest_data.get("questTileCollections", []):
            terrain = GROUP_IDS.get(int(collection["groupType"]["m_PathID"]), FOREST)
            if terrain == "Water":
                terrain = RIVER
            for sub in collection.get("subCollections", []):
                weight = float(sub.get("subCollectionProbability", sub.get("subCollectionRawProbability", 0.0)))
                if weight <= 0.0:
                    continue
                quest_tiles = sub.get("questTiles", [])
                if not quest_tiles:
                    quests.append(QuestPresetSpec(terrain, max(1, int(sub.get("occupiedEdges", 1))), tuple(int(x) for x in sub.get("allSegmentTypes", [])), weight))
                    continue
                # The subcollection already includes the terrain probability.
                # Its mass must not grow with the number of cosmetic variants.
                total = sum(max(0., float(q.get("probability", 1))) for q in quest_tiles)
                for quest_tile in quest_tiles:
                    prefab_id = int(quest_tile.get("questTile", {}).get("m_PathID", 0))
                    prefab = quest_prefabs.get(prefab_id)
                    identifier = str(prefab.get("questTileId", "")) if prefab else ""
                    shapes = quest_shapes(identifier)
                    segments = shapes or tuple(int(x) for x in sub.get("allSegmentTypes", []))
                    prefab_terrain = quest_terrain_from_id(identifier, terrain)
                    target = int((prefab or {}).get("minTargetCount", 0))
                    probability = float(quest_tile.get("probability", 1.0))
                    # The subcollection name describes secondary segments too.
                    # Prefer the watched directions for the main segment.
                    layout = quest_layout(sub["name"], prefab_terrain, (prefab or {}).get("watchDirections", []),
                                          shape_to_path, segment_edges)
                    quests.append(QuestPresetSpec(prefab_terrain, target, segments,
                                                 weight * max(0.0, probability) / (total or 1), layout))
        curve = tuple(
            (float(point["time"]), float(point["value"]))
            for point in quest_data.get("questTileProbabilityCurve", {}).get("m_Curve", [])
        )
        return cls(presets, segment_edges, hybrids, quests, curve)

    def quest_chance(self, active_count: int) -> float:
        if not self.quest_curve:
            return 0.05
        x = float(active_count)
        if x <= self.quest_curve[0][0]:
            return self.quest_curve[0][1]
        for (x0, y0), (x1, y1) in zip(self.quest_curve, self.quest_curve[1:]):
            if x0 <= x <= x1:
                ratio = (x - x0) / max(1e-6, x1 - x0)
                return y0 + ratio * (y1 - y0)
        return self.quest_curve[-1][1]

    def _sample_regular(self, rng: UnityRandomAdapter, seed: int, opening=False) -> Tile:
        rng.init_state(seed)
        if not self.presets:
            return Tile((EMPTY,) * 6)
        preset = weighted_choice(rng, [(item, item.weight) for item in self.presets
                                       if not opening or sum(len(s.edges) for s in item.segments) < 5])
        edges = [EMPTY] * 6
        occupied: set[int] = set()
        for segment in preset.segments:
            rotations = [
                rotation
                for rotation in range(6)
                if all((edge + rotation) % 6 not in occupied for edge in segment.edges)
            ]
            if not rotations:
                continue
            rotation = rotations[rng.range_int(0, len(rotations))]
            positions = tuple((edge + rotation) % 6 for edge in segment.edges)
            # GenerateTile excludes repeated constrained types, and also
            # excludes ordinary terrain already adjacent to the new segment.
            blocked = {edges[(e + step) % 6] for e in positions for step in (-1, 1)}
            if TRACK in edges:
                blocked.add(TRACK)
            if RIVER in edges or LAKE in edges:
                blocked.add("Water")
            options = tuple(item for item in segment.options if item[1] > 0.0 and item[0] not in blocked)
            group = str(weighted_choice(rng, options)) if options else EMPTY
            hybrid = self.hybrids.get(segment.path_id) if group == "Water" else None
            # The 6A water prefab itself carries HybridSegment. Only the
            # partial water variants need a separate hybrid roll.
            is_lake = group == "Water" and len(positions) == 6
            if hybrid is not None:
                _, probability = hybrid
                is_lake = rng.value() <= probability
            label = LAKE if is_lake else RIVER if group == "Water" else group
            for position in positions:
                edges[position] = label
                occupied.add(position)
        return Tile(tuple(edges))

    def _sample_quest(self, rng: UnityRandomAdapter, seed: int, opening=False) -> Tile:
        if not self.quests:
            return Tile((EMPTY,) * 6, True, FOREST, 3, False)
        rng.init_state(seed)
        spec = weighted_choice(rng, [(item, item.weight) for item in self.quests
                                     if not opening or item.layout.count(EMPTY) >= 2])
        if spec.layout:
            return Tile(spec.layout, True, spec.terrain, spec.target, rng.value() < 0.30)
        edges = [EMPTY] * 6
        used: set[int] = set()
        for path_id in spec.segment_types:
            segment = self.segment_edges.get(path_id, ())
            rotations = [r for r in range(6) if all((x + r) % 6 not in used for x in segment)]
            if not rotations:
                continue
            rotation = rotations[rng.range_int(0, len(rotations))]
            for edge in segment:
                position = (edge + rotation) % 6
                edges[position] = spec.terrain
                used.add(position)
        return Tile(tuple(edges), True, spec.terrain, spec.target, rng.value() < 0.30)


class DllTileGenerator:
    """TileGenerator.GenerateTile/SetSeed counter model extracted from IL."""

    def __init__(self, rules: DllRuleBook) -> None:
        self.rules = rules
        self.rng = UnityRandomAdapter()
        self.tile_generation_seed = 0
        self.tile_seed_increment_step = 0
        self.generated_tile_count = 0
        self.generated_quest_count = 0

    def set_seed(self, seed: int) -> None:
        self.tile_generation_seed = int(seed)
        self.rng.init_state(seed)
        self.tile_seed_increment_step = self.rng.range_int(-100000, 100000)
        self.generated_tile_count = 0
        self.generated_quest_count = 0

    def generate_tile(self, active_quests: int = 0, quest_override: float = -1.0) -> GeneratedTile:
        tile_seed = self.tile_generation_seed + (
            self.generated_tile_count - self.generated_quest_count
        ) * self.tile_seed_increment_step
        self.generated_tile_count += 1
        # IL uses the post-increment count for the quest-roll RNG state.
        self.rng.init_state(self.tile_generation_seed + self.generated_tile_count * self.tile_seed_increment_step)
        roll = self.rng.value()
        chance = quest_override if quest_override >= 0.0 else self.rules.quest_chance(active_quests)
        opening = self.generated_tile_count <= 5
        if roll <= chance:
            quest_seed = self.tile_generation_seed + self.generated_quest_count * self.tile_seed_increment_step
            self.generated_quest_count += 1
            return GeneratedTile(self.rules._sample_quest(self.rng, quest_seed, opening), quest_seed, True)
        return GeneratedTile(self.rules._sample_regular(self.rng, tile_seed, opening), tile_seed, False)


@dataclass
class DllGameState:
    board: Dict[Tuple[int, int], Tile] = field(default_factory=dict)
    quests: List[Quest] = field(default_factory=list)
    current: Optional[GeneratedTile] = None
    future: Tuple[GeneratedTile, ...] = tuple()
    tiles: int = 40
    placed: int = 0
    score: int = 0
    perfect: int = 0
    completed: int = 0
    flags_closed: int = 0
    failed: int = 0


class DllGame:
    """Small whole-game loop for offline policy training."""

    # Opt in only for reproducing historical seeds before the LockQuest fix.
    legacy_flag_limit = False

    def spawn_quest_count(self):
        if self.legacy_flag_limit:
            return sum(map(quest_active, self.state.quests))
        return spawn_count(self.state.quests)

    def __init__(self, rules: DllRuleBook, seed: int = 0, max_tiles: int = 0, candidate_limit: Optional[int] = None) -> None:
        self.rules = rules
        self.seed = seed
        self.max_tiles = max_tiles
        self.candidate_limit = candidate_limit
        self.generator = DllTileGenerator(rules)
        self.state = DllGameState()
        self._rotation_cache: Dict[Tile, Tuple[Tile, ...]] = {}
        self._baseline_components: Optional[Dict[Tuple[Tuple[int, int], str], Tuple[set, set]]] = None

    def reset(self, seed: Optional[int] = None) -> None:
        if seed is not None:
            self.seed = int(seed)
        self.generator.set_seed(self.seed)
        self.state = DllGameState(board={(0, 0): Tile((EMPTY,) * 6)})
        self._baseline_components = None
        self.state.current = self._draw(0)
        self.state.future = (self._draw(0), self._draw(0))

    def _draw(self, active):
        draw = self.generator.generate_tile(active)
        if not draw.is_quest:
            return draw
        tile = draw.tile
        terrain = tile.quest_terrain
        level = self.state.completed
        rng = random.Random(draw.seed)
        # Default configuration exact-vs-minimum weights (linear interpolation).
        weight = 0 if level < 5 else min(1., .2 + (level - 5) * .8 / 15)
        exact = terrain != FOREST and rng.random() < weight / (1 + weight)
        allowed = WATER | {STATION} if terrain in WATER else ({TRACK, STATION} if terrain == TRACK else {terrain})
        sizes, seen = [], set()
        board = self.state.board
        for p, existing in board.items():
            if p in seen or allowed.isdisjoint(existing.edges):
                continue
            group, openings = self._component(board, p, terrain)
            seen.update(group)
            if openings:
                sizes.append(sum(element_count(board[q], terrain) for q in group))
        sizes.sort(reverse=True)
        reference = rng.choice(sizes[:4]) if exact and sizes else max(sizes, default=0)
        # QuestConditionWatcher ctor / Quest.DifficultyIncrease, Standard mode.
        base, rate = {FOREST: (5, 1.7), AGRICULTURE: (3, .2), VILLAGE: (2 if exact else 3, .3),
                      TRACK: (3, .06), RIVER: (2, .09)}[terrain]
        target = max(reference, tile.quest_target) + base + round(level * 2 * rate)
        return GeneratedTile(Tile(tile.edges, True, terrain, target, tile.quest_flag, exact), draw.seed, True)

    def frontier(self) -> List[Tuple[int, int]]:
        return self._frontier_for_board(self.state.board)

    @staticmethod
    def _frontier_for_board(board: Dict[Tuple[int, int], Tile]) -> List[Tuple[int, int]]:
        result = set()
        for position in board:
            for direction in range(6):
                target = add(position, direction)
                if target not in board:
                    result.add(target)
        return sorted(result)

    @staticmethod
    def _slot_complexity(board: Dict[Tuple[int, int], Tile], slot: Tuple[int, int]) -> int:
        """Count distinct fixed terrain requirements around an empty slot."""
        required = set()
        for direction in range(6):
            neighbor = board.get(add(slot, direction))
            if neighbor is None:
                continue
            edge = neighbor.edges[(direction + 3) % 6]
            if edge in {EMPTY, LAKE, STATION}:
                continue
            required.add(edge)
        return len(required)

    def _rotations(self, tile: Tile) -> Tuple[Tile, ...]:
        rotations = self._rotation_cache.get(tile)
        if rotations is None:
            rotations = tuple(tile.rotated(rotation) for rotation in range(6))
            self._rotation_cache[tile] = rotations
        return rotations

    def _prepare_baseline_components(self) -> None:
        if self._baseline_components is not None:
            return
        self._baseline_components = {}
        for quest in self.state.quests:
            if not quest_active(quest):
                continue
            key = (quest.anchor, quest.terrain)
            if key not in self._baseline_components:
                self._baseline_components[key] = self._component(
                    self.state.board,
                    quest.anchor,
                    quest.terrain,
                )

    def _quick_tile_options(
        self,
        board: Dict[Tuple[int, int], Tile],
        tile: Tile,
        positions: Iterable[Tuple[int, int]],
    ) -> List[Tuple[int, int, int, Tuple[int, int], int, Tile]]:
        """Return cheap legal rotation options without quest projection."""
        options = []
        for position in positions:
            if position in board:
                continue
            for rotation in range(6):
                rotated = self._rotations(tile)[rotation]
                matches = mismatches = hard = 0
                for direction in range(6):
                    neighbor = board.get(add(position, direction))
                    if neighbor is None:
                        continue
                    first = rotated.edges[direction]
                    second = neighbor.edges[(direction + 3) % 6]
                    if self.compatible(first, second):
                        matches += 1
                    else:
                        mismatches += 1
                        hard += int(hard_mismatch(first, second))
                if hard == 0:
                    options.append((matches, mismatches, hard, position, rotation, rotated))
        options.sort(key=lambda item: (item[0], -item[1]), reverse=True)
        return options

    def _strategic_metrics(
        self,
        board: Dict[Tuple[int, int], Tile],
        position: Tuple[int, int],
        placed: Tile,
        quests: Sequence[Quest],
        old_frontier: set,
        include_lookahead: bool,
    ) -> Tuple[float, ...]:
        """Build causal lookahead, local-space and task-risk variables.

        Future opportunities are evaluated only in slots newly created by the
        current placement. This prevents an unrelated old frontier slot from
        making an action look farsighted when the action did not improve it.
        """
        new_slots = [
            add(position, direction)
            for direction in range(6)
            if add(position, direction) not in board
            and add(position, direction) not in old_frontier
        ]
        complexity = [self._slot_complexity(board, slot) for slot in new_slots]
        simple_slots = sum(value <= 1 for value in complexity)
        two_type_slots = sum(value == 2 for value in complexity)
        complex_slots = sum(value >= 3 for value in complexity)

        ring_one = {add(position, direction) for direction in range(6)}
        ring_two = set()
        for first in ring_one:
            for direction in range(6):
                target = add(first, direction)
                if target != position:
                    ring_two.add(target)
        ring_one_tiles = sum(target in board for target in ring_one)
        ring_two_tiles = sum(target in board for target in ring_two if target not in ring_one)
        ring_one_open = sum(target not in board for target in ring_one)
        ring_two_open = sum(
            target not in board for target in ring_two if target not in ring_one and target != position
        )
        local_density = (ring_one_tiles + ring_two_tiles) / 18.0

        path_connections = 0
        path_open_ports = 0
        path_side_complexity = 0
        same_type_links = 0
        for direction, edge in enumerate(placed.edges):
            neighbor = board.get(add(position, direction))
            if edge in {RIVER, TRACK}:
                if neighbor is None:
                    path_open_ports += 1
                elif self.compatible(edge, neighbor.edges[(direction + 3) % 6]):
                    path_connections += 1
            if neighbor is not None and edge == neighbor.edges[(direction + 3) % 6]:
                if edge in COMMON or edge in {RIVER, TRACK}:
                    same_type_links += 1
        for direction, edge in enumerate(placed.edges):
            if edge not in {RIVER, TRACK} or add(position, direction) in board:
                continue
            path_side_complexity += self._slot_complexity(board, add(position, direction))

        task_remaining = 0
        task_openings = 0
        closest_remaining = 12
        task_progress_ratio = 0.0
        for quest in quests:
            if not quest_active(quest):
                continue
            component, openings = self._component(board, quest.anchor, quest.terrain)
            count = sum(element_count(board[p], quest.terrain) for p in component)
            remaining = max(0, quest.target - count)
            if not quest.completed:
                task_remaining += remaining
                task_openings += len(openings)
                closest_remaining = min(closest_remaining, remaining)
            if quest.target > 0:
                task_progress_ratio += min(1.0, count / float(quest.target))

        future_one_match = future_two_match = 0
        future_one_six = future_one_five = 0
        future_two_six = future_two_five = 0
        if include_lookahead and new_slots and self.state.future:
            first_tile = self.state.future[0].tile
            first_options = self._quick_tile_options(board, first_tile, new_slots)
            if first_options:
                future_one_match = first_options[0][0]
                future_one_six = sum(option[0] >= 6 for option in first_options)
                future_one_five = sum(option[0] >= 5 for option in first_options)
                if len(self.state.future) > 1:
                    _, _, _, first_position, _, first_rotated = first_options[0]
                    first_board = dict(board)
                    first_board[first_position] = first_rotated
                    second_slots = set(new_slots)
                    second_slots.update(
                        add(first_position, direction)
                        for direction in range(6)
                        if add(first_position, direction) not in first_board
                    )
                    second_options = self._quick_tile_options(
                        first_board,
                        self.state.future[1].tile,
                        second_slots,
                    )
                    if second_options:
                        future_two_match = second_options[0][0]
                        future_two_six = sum(option[0] >= 6 for option in second_options)
                        future_two_five = sum(option[0] >= 5 for option in second_options)

        board_frontier = len(old_frontier) - 1 + len(new_slots)
        return (
            future_one_match / 6.0,
            future_two_match / 6.0,
            future_one_six / 6.0,
            future_one_five / 6.0,
            future_two_six / 6.0,
            future_two_five / 6.0,
            len(new_slots) / 6.0,
            simple_slots / 6.0,
            two_type_slots / 6.0,
            -complex_slots / 6.0,
            ring_one_tiles / 6.0,
            ring_two_tiles / 12.0,
            ring_one_open / 6.0,
            ring_two_open / 18.0,
            local_density,
            path_connections / 6.0,
            path_open_ports / 6.0,
            -path_side_complexity / 12.0,
            -task_remaining / 40.0,
            -task_openings / 40.0,
            -closest_remaining / 12.0,
            task_progress_ratio / max(1, len(quests)),
            -board_frontier / 100.0,
            same_type_links / 6.0,
        )

    compatible = staticmethod(edge_compatible)

    def _component(self, board: Dict[Tuple[int, int], Tile], anchor: Tuple[int, int], terrain: str) -> Tuple[set, set]:
        if anchor not in board:
            return set(), set()
        allowed = WATER | {STATION} if terrain in WATER else ({TRACK, STATION} if terrain == TRACK else {terrain})
        visited = {anchor}
        queue = [anchor]
        while queue:
            position = queue.pop()
            tile = board[position]
            for direction in range(6):
                if tile.edges[direction] not in allowed:
                    continue
                neighbor_position = add(position, direction)
                neighbor = board.get(neighbor_position)
                if neighbor is None or neighbor_position in visited:
                    continue
                neighbor_edge = neighbor.edges[(direction + 3) % 6]
                if neighbor_edge in allowed:
                    visited.add(neighbor_position)
                    queue.append(neighbor_position)
        openings = set()
        for position in visited:
            tile = board[position]
            for direction in range(6):
                if tile.edges[direction] in allowed and add(position, direction) not in board:
                    openings.add(add(position, direction))
        return visited, openings

    def _project(self, candidate_tile: Tile, position: Tuple[int, int], rotation: int):
        placed = self._rotations(candidate_tile)[rotation]
        board = dict(self.state.board)
        board[position] = placed
        matches = mismatches = hard = 0
        for direction in range(6):
            neighbor = self.state.board.get(add(position, direction))
            if neighbor is None:
                continue
            first = placed.edges[direction]
            second = neighbor.edges[(direction + 3) % 6]
            if self.compatible(first, second):
                matches += 1
            else:
                mismatches += 1
                hard += int(hard_mismatch(first, second))
        self._prepare_baseline_components()
        quests = list(self.state.quests)
        if candidate_tile.is_quest:
            quests.append(Quest(position, candidate_tile.quest_terrain, candidate_tile.quest_target,
                                candidate_tile.quest_flag, exact=candidate_tile.exact))
        completions = closures = progress = 0
        for i, quest in enumerate(quests):
            if not quest_active(quest):
                continue
            key = (quest.anchor, quest.terrain)
            if key in self._baseline_components:
                before, targets = self._baseline_components[key]
                if position not in targets:
                    continue
            else:
                before = set()
            after, openings = self._component(board, quest.anchor, quest.terrain)
            quest = quests[i] = Quest(**vars(quest))
            count = sum(element_count(board[p], quest.terrain) for p in after)
            if not quest.completed:
                prior = sum(element_count(board[p], quest.terrain) for p in before)
                progress += max(0, min(count, quest.target) - prior)
            if not quest.completed and quest.exact and count > quest.target:
                quest.failed = True
            elif not quest.completed and count >= quest.target:
                quest.completed = True
                completions += 1
            elif not quest.completed and not openings:
                quest.failed = True
            if quest.completed and quest.flag and not quest.closed and not openings:
                quest.closed = True
                closures += 1
        return board, matches, mismatches, hard, progress, completions, closures, quests

    def perfect_count(self, position, placed, matches):
        count = int(matches == 6)
        for d, edge in enumerate(placed.edges):
            p = add(position, d)
            neighbor = self.state.board.get(p)
            if neighbor is None or not self.compatible(edge, neighbor.edges[(d + 3) % 6]):
                continue
            for j, other_edge in enumerate(neighbor.edges):
                if j == (d + 3) % 6:
                    continue
                other = self.state.board.get(add(p, j))
                if other is None or not self.compatible(other_edge, other.edges[(j + 3) % 6]):
                    break
            else:
                count += 1
        return count

    def candidates(self) -> List[Candidate]:
        if self.state.current is None:
            return []
        tile = self.state.current.tile
        positions = self.frontier()
        old_frontier = set(positions)
        self._prepare_baseline_components()
        # A quick edge-only pass removes most impossible rotations before the
        # expensive quest-component projection.  Training may additionally cap
        # the beam; evaluation can leave candidate_limit unset for full search.
        quick = []
        for position in positions:
            for rotation in range(6):
                rotated = self._rotations(tile)[rotation]
                matches = mismatches = hard = 0
                for direction in range(6):
                    neighbor = self.state.board.get(add(position, direction))
                    if neighbor is None:
                        continue
                    if self.compatible(rotated.edges[direction], neighbor.edges[(direction + 3) % 6]):
                        matches += 1
                    else:
                        mismatches += 1
                        hard += int(hard_mismatch(rotated.edges[direction], neighbor.edges[(direction + 3) % 6]))
                if hard == 0:
                    quick.append((True, matches, -mismatches, position, rotation))
        # Keep the strategic budget focused on the same high-quality actions
        # that the policy is most likely to choose, even when the frontier is
        # smaller than candidate_limit.
        quick.sort(reverse=True)
        if self.candidate_limit and len(quick) > self.candidate_limit:
            quick = quick[: self.candidate_limit]
        values: List[Candidate] = []
        # Strategic lookahead is the expensive part. Compute it for the most
        # promising quick-pass candidates; lower-ranked candidates still keep
        # their exact immediate legality and score features.
        strategic_limit = 48
        for candidate_index, (_, _, _, position, rotation) in enumerate(quick):
            board, matches, mismatches, hard, progress, completions, closures, quests = self._project(tile, position, rotation)
            complexity = sum(
                int(board[position].edges[d] not in {EMPTY, LAKE})
                for d in range(6)
                if add(position, d) not in board
            )
            strategic = self._strategic_metrics(
                board,
                position,
                board[position],
                quests,
                old_frontier,
                include_lookahead=candidate_index < strategic_limit,
            ) if candidate_index < strategic_limit else tuple()
            values.append(
                Candidate(
                    position,
                    rotation,
                    tile,
                    matches,
                    mismatches,
                    hard,
                    progress,
                    completions,
                    closures,
                    self.perfect_count(position, board[position], matches) + completions * 5 + closures * 5,
                    complexity,
                    strategic,
                )
            )
        return values

    def step(
        self,
        action_index: int,
        candidates: Optional[Sequence[Candidate]] = None,
    ) -> Tuple[float, bool, Dict[str, int]]:
        # The trainer already enumerates candidates to score them. Reusing that
        # immutable list avoids a second full frontier/quest projection pass.
        values = candidates if candidates is not None else self.candidates()
        if not values:
            return -1000.0, True, {"reason": "no_candidate"}
        candidate = values[max(0, min(action_index, len(values) - 1))]
        if candidate.position in self.state.board or not any(add(candidate.position, d) in self.state.board for d in range(6)):
            raise ValueError("Placement must occupy a frontier slot")
        board, matches, mismatches, hard, progress, completions, closures, quests = self._project(self.state.current.tile, candidate.position, candidate.rotation)
        if hard:
            raise ValueError("Illegal river/rail connection")
        perfect = self.perfect_count(candidate.position, board[candidate.position], matches)
        before_score = self.state.score
        self.state.board = board
        self.state.quests = quests
        self.state.tiles -= 1
        self.state.placed += 1
        self.state.perfect += perfect
        self.state.completed += completions
        self.state.flags_closed += closures
        self.state.score += score_delta(matches, perfect, completions, closures)
        self.state.tiles += perfect + completions * 5 + closures * 5
        self.state.failed = sum(q.failed for q in quests)
        # All board/quest-dependent caches describe the previous decision.
        self._baseline_components = None
        self.state.current = self.state.future[0]
        self.state.future = (self.state.future[1], self._draw(self.spawn_quest_count()))
        # max_tiles <= 0 follows the game's own tile-stack/game-over condition
        # without adding an artificial placement cap.
        capped = self.max_tiles > 0 and self.state.placed >= self.max_tiles
        done = self.state.tiles <= 0 or capped
        reward = float(self.state.score - before_score)
        return reward, done, {"matches": matches, "mismatches": mismatches, "hard": hard, "score": self.state.score, "tiles": self.state.tiles, "completed": completions, "closures": closures}


def main() -> None:
    parser = argparse.ArgumentParser(description="Smoke-test the DLL-derived offline game simulator")
    parser.add_argument("--raw-config", type=Path, default=Path(__file__).with_name("game-generation-config.quest.raw.json"))
    parser.add_argument("--seed", type=int, default=20261216)
    parser.add_argument("--steps", type=int, default=30)
    args = parser.parse_args()
    rules = DllRuleBook.from_raw(args.raw_config)
    game = DllGame(rules, max_tiles=args.steps + 1)
    game.reset(args.seed)
    print(json.dumps({"seed": args.seed, "increment": game.generator.tile_seed_increment_step, "currentSeed": game.state.current.seed, "futureSeeds": [x.seed for x in game.state.future]}, ensure_ascii=False))
    for step in range(args.steps):
        candidates = game.candidates()
        if not candidates:
            break
        action = max(range(len(candidates)), key=lambda index: (candidates[index].hard_mismatches == 0, candidates[index].matches, candidates[index].projected_tiles, -candidates[index].mismatches))
        reward, done, info = game.step(action)
        if step < 5 or done:
            print(json.dumps({"step": step + 1, "reward": reward, **info, "currentSeed": game.state.current.seed if game.state.current else None}, ensure_ascii=False))
        if done:
            break


if __name__ == "__main__":
    main()
