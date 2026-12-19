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
RADIUS3_FEATURE_NAMES = [
    name
    for q, r in RADIUS3_OFFSETS
    for name in (
        [
            f"local_{q}_{r}_occupied", f"local_{q}_{r}_is_quest", f"local_{q}_{r}_quest_flag",
            f"local_{q}_{r}_quest_anchor", f"local_{q}_{r}_quest_completed",
            f"local_{q}_{r}_quest_closed", f"local_{q}_{r}_quest_failed",
            f"local_{q}_{r}_quest_target",
        ]
        + [f"local_{q}_{r}_quest_terrain_{value}" for value in LOCAL_QUEST_VALUES]
        + [f"local_{q}_{r}_edge{direction}_{value}" for direction in range(6) for value in LOCAL_EDGE_VALUES]
    )
]
CURRENT_TILE_FEATURE_NAMES = [
    f"candidate_edge{direction}_{value}"
    for direction in range(6)
    for value in LOCAL_EDGE_VALUES
]
CURRENT_TILE_FEATURE_NAMES += ["candidate_is_quest", "candidate_quest_flag", "candidate_quest_target"]
CURRENT_TILE_FEATURE_NAMES += [f"candidate_quest_terrain_{value}" for value in LOCAL_QUEST_VALUES]
PROBABILITY_FEATURE_NAMES = FEATURE_NAMES + RADIUS3_FEATURE_NAMES + CURRENT_TILE_FEATURE_NAMES


def radius3_features(game: DllGame, candidate: Candidate) -> np.ndarray:
    """Encode the candidate-centered radius-3 neighborhood.

    Occupied cells expose their six directed edge types and quest metadata;
    empty cells stay all-zero except for the explicit occupied bit.  The
    candidate tile is encoded separately in its proposed rotation, so two
    rotations at the same slot remain distinguishable even with identical
    surrounding tiles.
    """
    board = game.state.board
    result = np.zeros(len(RADIUS3_FEATURE_NAMES) + len(CURRENT_TILE_FEATURE_NAMES), dtype=np.float32)
    cursor = 0
    for dq, dr in RADIUS3_OFFSETS:
        position = (candidate.position[0] + dq, candidate.position[1] + dr)
        tile = board.get(position)
        if tile is not None:
            result[cursor] = 1.0
            result[cursor + 1] = float(tile.is_quest)
            result[cursor + 2] = float(tile.quest_flag)
            edge_cursor = cursor + 8 + len(LOCAL_QUEST_VALUES)
            for quest in game.state.quests:
                if quest.anchor != position:
                    continue
                result[cursor + 3] = 1.0
                result[cursor + 4] = float(quest.completed)
                result[cursor + 5] = float(quest.closed)
                result[cursor + 6] = float(quest.failed)
                result[cursor + 7] = min(1.0, max(0.0, quest.target / 12.0))
                if quest.terrain in LOCAL_QUEST_VALUES:
                    result[cursor + 8 + LOCAL_QUEST_VALUES.index(quest.terrain)] = 1.0
                break
            for direction, edge in enumerate(tile.edges):
                try:
                    edge_index = LOCAL_EDGE_VALUES.index(edge)
                except ValueError:
                    continue
                result[edge_cursor + direction * len(LOCAL_EDGE_VALUES) + edge_index] = 1.0
        cursor += 8 + len(LOCAL_QUEST_VALUES) + 6 * len(LOCAL_EDGE_VALUES)

    rotated = candidate.tile.rotated(candidate.rotation)
    for direction, edge in enumerate(rotated.edges):
        try:
            edge_index = LOCAL_EDGE_VALUES.index(edge)
        except ValueError:
            continue
        result[cursor + direction * len(LOCAL_EDGE_VALUES) + edge_index] = 1.0
    metadata_cursor = cursor + 6 * len(LOCAL_EDGE_VALUES)
    result[metadata_cursor] = float(rotated.is_quest)
    result[metadata_cursor + 1] = float(rotated.quest_flag)
    result[metadata_cursor + 2] = min(1.0, max(0.0, rotated.quest_target / 12.0))
    if rotated.quest_terrain in LOCAL_QUEST_VALUES:
        result[metadata_cursor + 3 + LOCAL_QUEST_VALUES.index(rotated.quest_terrain)] = 1.0
    return result


def features(game: DllGame, candidate: Candidate) -> np.ndarray:
    state = game.state
    current = state.current.tile if state.current else None
    hard = candidate.hard_mismatches
    distance = abs(candidate.position[0]) + abs(candidate.position[1])
    base = np.asarray(
        [
            1.0,
            candidate.matches / 6.0,
            float(candidate.matches == 6 and candidate.mismatches == 0),
            -candidate.mismatches / 6.0,
            -hard,
            candidate.quest_progress / 12.0,
            candidate.quest_completions,
            candidate.flag_closures,
            candidate.projected_tiles / 12.0,
            -candidate.frontier_complexity / 6.0,
            -distance / 20.0,
            min(1.0, state.tiles / 100.0),
            min(1.0, sum(map(quest_active, state.quests)) / 10.0),
            float(current.is_quest) if current else 0.0,
            float(current.quest_flag) if current else 0.0,
            float(candidate.tile.edges.count("River") + candidate.tile.edges.count("TrainTracks")) / 6.0,
        ],
        dtype=np.float32,
    )
    strategic = np.zeros(24, dtype=np.float32)
    if candidate.strategic:
        strategic[: min(len(candidate.strategic), len(strategic))] = candidate.strategic[: len(strategic)]
    return np.concatenate((base, strategic))


class CandidateScorer:
    """Score a candidate matrix in one batch.

    The simulator itself remains a CPU state machine.  Candidate scoring is
    deliberately isolated here so it can use CUDA when PyTorch is installed,
    while retaining a zero-dependency NumPy fallback for development machines.
    """

    def __init__(self, weights: np.ndarray, requested: str = "auto") -> None:
        self.requested = requested
        self.backend = "numpy"
        self.device = "cpu"
        self.torch_version = None
        self.gpu_name = None
        self._torch = None
        self._weights = weights
        if requested == "cpu":
            return
        try:
            import torch  # type: ignore
        except ImportError:
            if requested == "cuda":
                raise RuntimeError("--device cuda requires PyTorch; install the CUDA build first")
            return
        if requested == "cuda":
            if not torch.cuda.is_available():
                raise RuntimeError("--device cuda requested, but torch.cuda.is_available() is false")
            device = torch.device("cuda")
        else:
            device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
        self._torch = torch
        self.device = str(device)
        self.backend = "torch-cuda" if device.type == "cuda" else "torch-cpu"
        self.torch_version = str(torch.__version__)
        if device.type == "cuda":
            self.gpu_name = str(torch.cuda.get_device_name(device))
        self._weights = torch.as_tensor(weights, dtype=torch.float32, device=device)

    def score(self, matrix: np.ndarray) -> np.ndarray:
        if self._torch is None:
            return matrix @ self._weights
        torch = self._torch
        with torch.inference_mode():
            values = torch.as_tensor(matrix, dtype=torch.float32, device=self._weights.device)
            return (values @ self._weights).cpu().numpy()


def softmax(values: np.ndarray, temperature: float) -> np.ndarray:
    scaled = (values - np.max(values)) / max(1e-6, temperature)
    result = np.exp(np.clip(scaled, -60.0, 60.0))
    return result / max(1e-12, np.sum(result))


def run_episode(
    rules: DllRuleBook,
    seed: int,
    weights: np.ndarray,
    max_tiles: int,
    explore: float = 0.0,
    device: str = "auto",
    scorer: CandidateScorer = None,
    candidate_limit: int = 180,
) -> dict:
    game = DllGame(rules, seed=seed, max_tiles=max_tiles, candidate_limit=candidate_limit)
    game.reset(seed)
    if scorer is None:
        scorer = CandidateScorer(weights, device)
    total_reward = 0.0
    steps = 0
    while max_tiles <= 0 or steps < max_tiles:
        candidates = game.candidates()
        if not candidates:
            break
        legal_indices = [index for index, candidate in enumerate(candidates) if candidate.hard_mismatches == 0]
        if not legal_indices:
            break
        pool_indices = legal_indices
        pool = [candidates[index] for index in pool_indices]
        matrix = np.vstack([features(game, candidate) for candidate in pool])
        logits = scorer.score(matrix)
        if explore > 0.0 and random.random() < explore:
            index = random.randrange(len(pool))
        else:
            index = int(np.argmax(logits))
        reward, done, info = game.step(pool_indices[index], candidates=candidates)
        total_reward += reward
        steps += 1
        if done:
            break
    pending = sum(map(quest_active, game.state.quests))
    return {
        "score": game.state.score,
        "placed": game.state.placed,
        "perfect": game.state.perfect,
        "completed": game.state.completed,
        "flagsClosed": game.state.flags_closed,
        "failed": game.state.failed,
        "remainingTiles": game.state.tiles,
        "pendingQuests": pending,
        "return": total_reward,
        "seed": seed,
        "increment": game.generator.tile_seed_increment_step,
    }


def evaluate(
    rules: DllRuleBook,
    weights: np.ndarray,
    seeds: Sequence[int],
    max_tiles: int,
    device: str = "auto",
    candidate_limit: int = 180,
) -> Tuple[float, dict]:
    scorer = CandidateScorer(weights, device)
    rows = [
        run_episode(
            rules,
            seed,
            weights,
            max_tiles,
            device=device,
            scorer=scorer,
            candidate_limit=candidate_limit,
        )
        for seed in seeds
    ]
    summary = {
        "meanScore": float(np.mean([row["score"] for row in rows])),
        "bestScore": int(max(row["score"] for row in rows)),
        "meanPlaced": float(np.mean([row["placed"] for row in rows])),
        "meanPerfect": float(np.mean([row["perfect"] for row in rows])),
        "meanCompleted": float(np.mean([row["completed"] for row in rows])),
        "meanFailed": float(np.mean([row["failed"] for row in rows])),
    }
    return summary["meanScore"], {"summary": summary, "episodes": rows}


def train(
    rules: DllRuleBook,
    generations: int,
    population: int,
    episodes_per_policy: int,
    seed: int,
    max_tiles: int,
    output: Path,
    report_every: int,
    device: str,
    candidate_limit: int,
    time_limit_seconds: float = 0.0,
    initial_policy: Optional[Path] = None,
) -> None:
    rng = np.random.default_rng(seed)
    py_rng = random.Random(seed)
    feature_count = len(FEATURE_NAMES)
    center = np.zeros(feature_count, dtype=np.float64)
    center[1] = 4.0  # matching edges are the strongest initial signal
    center[2] = 2.0  # exact six-edge closure
    center[4] = -12.0  # never trade into a hard illegal edge
    center[5] = 1.8
    center[6] = 4.0
    center[7] = 3.0
    center[8] = 2.0
    center[9] = -1.0
    center[10] = -0.05
    center[16] = 2.5   # current-caused future-one match
    center[17] = 1.5   # current-caused future-two match
    center[18] = 4.5   # future-one six-edge opportunities
    center[19] = 2.5   # future-one five-edge opportunities
    center[20] = 3.0   # future-two six-edge opportunities
    center[21] = 1.5
    center[22] = 0.25  # leave enough new slots
    center[23] = 1.2   # simple grass/lake slots
    center[24] = 0.3
    center[25] = -2.5  # avoid multi-type holes
    center[26] = 0.2   # nearby occupied tiles help clustering
    center[27] = 0.3   # second ring context
    center[28] = 0.1
    center[29] = 0.1
    center[30] = 0.4
    center[31] = 3.5   # extend existing river/rail
    center[32] = 0.4   # retain useful path exits
    center[33] = -1.8  # avoid fixed side requirements around paths
    center[34] = 1.0   # closer tasks are better
    center[35] = 0.5
    center[36] = 1.0
    center[37] = 2.0
    center[38] = 0.25
    center[39] = 2.5
    if initial_policy is not None and initial_policy.exists():
        payload = json.loads(initial_policy.read_text(encoding="utf-8"))
        loaded = np.asarray(payload.get("weights", []), dtype=np.float64)
        if loaded.shape == center.shape:
            center = loaded
    best = center.copy()
    best_score = float("-inf")
    history: List[dict] = []
    started_at = time.monotonic()
    deadline = started_at + time_limit_seconds if time_limit_seconds > 0 else None
    completed_generations = 0
    for generation in range(1, generations + 1):
        if deadline is not None and time.monotonic() >= deadline and completed_generations:
            break
        candidates = [center] + [center + rng.normal(0.0, 0.35, feature_count) for _ in range(max(1, population - 1))]
        seeds = [py_rng.randrange(1, 2**31 - 1) for _ in range(episodes_per_policy)]
        scored = []
        for policy in candidates:
            score, detail = evaluate(
                rules,
                policy,
                seeds,
                max_tiles,
                device=device,
                candidate_limit=candidate_limit,
            )
            scored.append((score, policy, detail))
        scored.sort(key=lambda item: item[0], reverse=True)
        score, center, detail = scored[0]
        if score > best_score:
            best_score = score
            best = center.copy()
        record = {"generation": generation, "meanScore": score, "bestMeanScore": best_score, **detail["summary"]}
        history.append(record)
        completed_generations = generation
        if generation % report_every == 0 or generation == 1:
            print(json.dumps(record, ensure_ascii=False))
    final_seeds = [py_rng.randrange(1, 2**31 - 1) for _ in range(max(8, episodes_per_policy * 2))]
    _, final = evaluate(
        rules,
        best,
        final_seeds,
        max_tiles,
        device=device,
        candidate_limit=candidate_limit,
    )
    backend = CandidateScorer(best, device)
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(
        json.dumps(
            {
                "formatVersion": 3,
                "algorithm": "dll-derived-offline-cross-entropy-foresight-policy",
                "simulator": "Assembly-CSharp TileGenerator IL + extracted TileGen/QuestSystemConfiguration",
                "weights": best.tolist(),
                "featureCount": feature_count,
                "featureNames": FEATURE_NAMES,
                "featureSchemaVersion": 2,
                "seed": seed,
                "requestedDevice": device,
                "scoringBackend": backend.backend,
                "scoringDevice": backend.device,
                "torchVersion": backend.torch_version,
                "gpuName": backend.gpu_name,
                "generations": completed_generations,
                "requestedGenerations": generations,
                "maxTiles": max_tiles,
                "timeLimitSeconds": time_limit_seconds,
                "initialPolicy": str(initial_policy) if initial_policy else None,
                "historyTail": history[-100:],
                "validation": final,
            },
            ensure_ascii=False,
            indent=2,
        ),
        encoding="utf-8",
    )
    print(json.dumps({"saved": str(output), "backend": backend.backend, "device": backend.device, "validation": final["summary"]}, ensure_ascii=False))


def main() -> None:
    project = Path(__file__).resolve().parent
    parser = argparse.ArgumentParser()
    parser.add_argument("--raw-config", type=Path, default=project / "game-generation-config.quest.raw.json")
    parser.add_argument("--output", type=Path, default=project / "artifacts" / "policy_dll_simulator.json")
    parser.add_argument("--generations", type=int, default=40)
    parser.add_argument("--population", type=int, default=8)
    parser.add_argument("--episodes-per-policy", type=int, default=3)
    parser.add_argument(
        "--max-tiles",
        type=int,
        default=0,
        help="maximum placed tiles per episode; 0 follows the game's own stack/game-over limit",
    )
    parser.add_argument("--seed", type=int, default=20261216)
    parser.add_argument("--report-every", type=int, default=5)
    parser.add_argument(
        "--candidate-limit",
        type=int,
        default=180,
        help="maximum quick-pass candidates per step; lower is faster but less exhaustive",
    )
    parser.add_argument(
        "--device",
        choices=("auto", "cpu", "cuda"),
        default="auto",
        help="candidate scoring device; auto selects CUDA when available",
    )
    parser.add_argument(
        "--time-limit-seconds",
        type=float,
        default=0.0,
        help="optional wall-clock budget; 0 trains for the requested generations",
    )
    parser.add_argument(
        "--initial-policy",
        type=Path,
        default=None,
        help="optional previous artifact whose weights seed this round",
    )
    args = parser.parse_args()
    rules = DllRuleBook.from_raw(args.raw_config)
    train(
        rules,
        args.generations,
        args.population,
        args.episodes_per_policy,
        args.seed,
        args.max_tiles,
        args.output,
        args.report_every,
        args.device,
        args.candidate_limit,
        args.time_limit_seconds,
        args.initial_policy,
    )


if __name__ == "__main__":
    main()
