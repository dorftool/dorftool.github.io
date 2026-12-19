"""Visible-state V3 policy, full-return critic and paired rollout training."""
import argparse
import collections
import copy
import json
import random
import time
from pathlib import Path

import numpy as np
from train_radius3_fast import (
    ROOT, Scorer, CELLS, CELL_WIDTH, ACTION_WIDTH, INDEX, DllGame, DllRuleBook,
    encode, play, tensors, torch, nn, summarize, run,
)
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


class PolicyValue(nn.Module):
    def __init__(self):
        super().__init__()
        self.prior = Scorer().requires_grad_(False)
        self.local = nn.Linear(CELLS * CELL_WIDTH, 32)
        self.action = nn.Linear(ACTION_WIDTH, 32)
        self.policy = nn.Sequential(nn.SiLU(), nn.Linear(32, 1))
        self.direct = nn.Linear(20, 1, bias=False)
        self.critic = nn.Sequential(nn.Linear(STATE, 48), nn.SiLU(), nn.Linear(48, 32),
                                    nn.SiLU(), nn.Linear(32, 2), nn.Softplus())
        # Changes to the pretrained policy start at zero.
        self.advantage = nn.Sequential(nn.Linear(32 + 20 + STATE + 2, 48),
                                       nn.SiLU(), nn.Linear(48, 1))
        nn.init.zeros_(self.advantage[-1].weight)
        nn.init.zeros_(self.advantage[-1].bias)
        nn.init.zeros_(self.direct.weight)

    def geometry(self, local, slots, actions):
        latent = self.local(local)[slots] + self.action(actions)
        imitation = (self.policy(latent) + self.direct(actions[:, :20])).flatten()
        return latent, imitation

    def forward(self, local, slots, actions, state):
        latent, imitation = self.geometry(local, slots, actions)
        estimate = self.critic(state)
        context = torch.cat((state, estimate), -1).expand(len(actions), -1)
        features = torch.cat((latent.detach(), actions[:, :20], context.detach()), -1)
        delta = self.advantage(features).flatten()
        logits = self.prior(local, slots, actions) + imitation + delta
        return logits, estimate, delta

    @torch.no_grad()
    def choose(self, game, batch, device):
        state = torch.as_tensor(observe(game), device=device)
        scores, _, _ = self(*tensors(batch, device), state)
        return int(scores.argmax().item())


def snapshot(game, continuation_seed):
    # step replaces board/quests and copies any affected Quest before editing.
    # Do not let a rollout consume the real game's RNG or future hidden draws.
    branch = copy.copy(game)
    branch.state = copy.copy(game.state)
    branch.generator = copy.copy(game.generator)
    branch.generator.rng = type(game.generator.rng)()
    branch.generator.set_seed(continuation_seed)
    branch.generator.generated_tile_count = game.generator.generated_tile_count
    branch.generator.generated_quest_count = game.generator.generated_quest_count
    branch._rotation_cache = game._rotation_cache.copy()
    branch._baseline_components = None
    return branch


def history_games(path, minimum):
    """Reject partial, multi-run and duplicate logs rather than inventing actions."""
    sessions = collections.defaultdict(list)
    with path.open(encoding="utf-8-sig") as src:
        for line in src:
            row = json.loads(line)
            sessions[row["session"]].append(row)
    seen = set()
    for name, rows in sessions.items():
        end = rows[-1]
        moves = rows[:-1]
        if (end.get("type") != "episode_end" or end.get("score", 0) < minimum or
                len(moves) != end.get("placedTiles") or not moves or moves[0].get("gameScoreBefore") != 0 or
                moves[-1].get("gameScoreAfter") != end["score"] or
                any(a.get("step") != i or "action" not in a for i, a in enumerate(moves))):
            continue
        key = tuple(a["tileSeed"] for a in moves)
        if key in seen:
            continue
        seen.add(key)
        yield name, end["score"], moves


def replay(rules, moves):
    """Rebuild only observable geometry. Incomplete preview entries are masked."""
    g = DllGame(rules)
    g.reset()
    samples = []
    for row in moves:
        a = row["action"]
        p = (a["y"] + a["x"] // 2, -a["x"])
        edges = tuple(row["tileEdges"].split("|"))
        if p in g.state.board or len(edges) != 6 or not set(edges) <= INDEX.keys():
            return []
        tile = Tile(edges)
        g.state.tiles = row["stackBefore"]
        g.state.current = GeneratedTile(tile, 0, False)
        previews = (row.get("futureEdges") or "").split(";")
        if len(previews) != 2 or any(len(e.split("|")) != 6 or not set(e.split("|")) <= INDEX.keys()
                                     for e in previews):
            previews = []
        g.state.future = tuple(GeneratedTile(Tile(tuple(e.split("|"))), 0, False)
                               for e in previews) or (g.state.current,) * 2
        batch = encode(g)
        if batch is None:
            return []
        if not previews:
            batch[2][:, 80:] = 0
        placed = tile.rotated(a["rotation"])
        choice = next((i for i, (q, r) in enumerate(zip(batch[3], batch[4]))
                       if p == q and tile.rotated(r) == placed), None)
        if choice is None or tuple(batch[2][choice, :2]) != (row["matches"], row["mismatches"]):
            return []
        samples.append((batch[:3], choice))
        g.state.board[p] = placed
    return samples


def imitate(model, rules, device, rng, path, minimum, epochs):
    games, samples = [], []
    for name, score, moves in history_games(path, minimum):
        rows = replay(rules, moves)
        if rows:
            games.append(dict(session=name, score=score, moves=len(rows)))
            samples.extend(rows)
    opt = torch.optim.AdamW([*model.local.parameters(), *model.action.parameters(),
                            *model.policy.parameters(), *model.direct.parameters()], lr=.003)
    losses = []
    for _ in range(epochs):
        if not samples:
            break
        rng.shuffle(samples)
        total = 0.
        for batch, choice in samples:
            _, logits = model.geometry(*tensors(batch, device))
            loss = -logits.log_softmax(0)[choice]
            opt.zero_grad(set_to_none=True)
            loss.backward()
            opt.step()
            total += loss.item()
        losses.append(total / len(samples))
    return dict(games=games, samples=len(samples), losses=losses)


@torch.no_grad()
def continuation(game, batch, index, model, device, seed, depth):
    branch = snapshot(game, seed)
    start = game.state.score
    done = False
    for step in range(depth):
        if step:
            batch = encode(branch)
            if batch is None:
                done = True
                break
            index = model.choose(branch, batch, device)
        _, done = play(branch, batch, index)
        if done:
            break
    tail = 0.
    if not done:
        features = torch.as_tensor(observe(branch), device=device)
        tail = model.critic(features)[0].item() * SCALE[0]
    return branch.state.score - start + tail, branch.state.placed - game.state.placed


@torch.no_grad()
def compare_actions(game, batch, model, device, rng, width, depth, repeats):
    x = tensors(batch, device)
    state = observe(game)
    logits, _, _ = model(*x, torch.as_tensor(state, device=device))
    scores = logits.cpu().numpy()
    order = np.argsort(-scores, kind="stable")
    # Keep the strongest candidates and reserve one slot for broader exploration.
    chosen = order[:width].copy()
    if len(order) > width and width > 2:
        chosen[-1] = rng.choice(order[width-1:])
    targets = np.zeros(len(chosen))
    steps = 0
    for _ in range(repeats):
        seed = rng.randrange(1, 2**31)
        for j, i in enumerate(chosen):
            result, length = continuation(game, batch, i, model, device, seed, depth)
            targets[j] += result / repeats
            steps += length
    # Retain only the compared candidates, not an entire board per search.
    local, slots, actions = batch[:3]
    compressed = (local[slots[chosen]], np.arange(len(chosen)), actions[chosen])
    record = (compressed, state, targets.astype(np.float32))
    return record, int(chosen[targets.argmax()]), steps


def episode(rules, model, device, seed, search=None, collect=False):
    g = DllGame(rules, seed)
    g.reset()
    trajectory, comparisons = [], []
    moves = branch_steps = changed = 0
    start = time.perf_counter()
    while True:
        batch = encode(g)
        if batch is None:
            break
        moves += len(batch[1])
        i = model.choose(g, batch, device)
        if collect or search is not None:
            trajectory.append((observe(g), g.state.score, g.state.placed))
        if search is not None:
            args, rng = search
            if g.state.placed % args.stride == args.stride // 2 and len(batch[1]) > 1:
                record, pick, length = compare_actions(
                    g, batch, model, device, rng, args.width, args.depth, args.repeats)
                comparisons.append(record)
                branch_steps += length
                changed += int(pick != i)
                i = pick
        _, done = play(g, batch, i)
        if done:
            break
    s = g.state
    row = dict(seed=seed, score=s.score, placed=s.placed, completed=s.completed,
               perfect=s.perfect, flags=s.flags_closed, failed=s.failed, remaining=s.tiles,
               actions=moves, branchSteps=branch_steps, searches=len(comparisons),
               changed=changed, seconds=time.perf_counter()-start)
    examples = [(obs, (s.score - score, s.placed - placed)) for obs, score, placed in trajectory]
    return row, examples, comparisons


def fit_value(model, device, samples, optimizer, iterations):
    # Both targets measure the actual remaining trajectory to game over.
    obs, labels = zip(*samples)
    x = torch.as_tensor(np.stack(obs), device=device)
    y = torch.as_tensor(np.asarray(labels, np.float32), device=device)
    y = y / y.new_tensor(SCALE)
    for _ in range(iterations):
        idx = torch.randint(len(x), (min(len(x), 256),), device=device)
        pred = model.critic(x[idx])
        loss = nn.functional.smooth_l1_loss(pred, y[idx])
        optimizer.zero_grad(set_to_none=True)
        loss.backward()
        optimizer.step()
    return float(loss.item())


def fit_policy(model, device, pairs, optimizer, rng, epochs=5):
    """Distill search preferences into the residual policy for fast inference."""
    if not pairs:
        return None
    for _ in range(epochs):
        rng.shuffle(pairs)
        losses = []
        for batch, state, targets in pairs:
            logits, _, delta = model(*tensors(batch, device), torch.as_tensor(state, device=device))
            # The prior's predictions are in different units than return targets.
            # Train the residual on paired log odds, keeping V2b as a prior.
            target = torch.as_tensor(targets, device=device)
            advantage = (target - target.mean()) / 150.
            loss = -(advantage.softmax(0) * (delta + .15 * (logits - delta).detach()).log_softmax(0)).sum()
            loss = loss + .01 * delta.square().mean()
            optimizer.zero_grad(set_to_none=True)
            loss.backward()
            nn.utils.clip_grad_norm_(model.advantage.parameters(), 2.)
            optimizer.step()
            losses.append(loss.item())
    return float(np.mean(losses))


def load_policy(path, device):
    data = torch.load(path, weights_only=True, map_location=device)
    if data["schema"] != 3:
        raise ValueError("Unsupported policy checkpoint")
    model = PolicyValue().to(device)
    model.load_state_dict(data["model"])
    return model.eval()


def train(args):
    torch.manual_seed(args.seed)
    torch.set_num_threads(1)
    rng = random.Random(args.seed)
    device = torch.device(args.device)
    rules = DllRuleBook.from_raw(ROOT / "game-generation-config.quest.raw.json")
    model = PolicyValue().to(device)
    model.prior.load_state_dict(torch.load(args.prior, weights_only=True, map_location=device)["model"])
    if args.resume:
        model = load_policy(args.resume, device)
    args.output.parent.mkdir(exist_ok=True, parents=True)
    stats = dict(settings={k:str(v) if isinstance(v, Path) else v for k,v in vars(args).items()},
                 train=[], validation=[])
    if not args.resume:
        stats["history"] = imitate(model, rules, device, rng, args.history, args.minimum, args.imitation)
        print(json.dumps(stats["history"]), flush=True)
    model.requires_grad_(False)
    model.advantage.requires_grad_(True)
    model.critic.requires_grad_(True)
    critic_opt = torch.optim.AdamW(model.critic.parameters(), lr=.003)
    actor_opt = torch.optim.AdamW(model.advantage.parameters(), lr=.002)
    values, pairs = [], []
    best = -float("inf")
    for number in range(1, args.episodes+1):
        # Warm up on complete trajectories before bootstrapping a cutoff.
        search = None if number <= args.warmup else (args, rng)
        row, examples, comparisons = episode(
            rules, model, device, rng.randrange(1000000, 2**31), search, collect=True)
        values = (values + examples)[-32000:]
        pairs = (pairs + comparisons)[-512:]
        row.update(episode=number, criticLoss=fit_value(model, device, values, critic_opt, 50),
                   policyLoss=fit_policy(model, device, pairs, actor_opt, rng))
        stats["train"].append(row)
        print(json.dumps(row), flush=True)
        if number > args.warmup and (number % args.interval == 0 or number == args.episodes):
            rows = [episode(rules, model, device, s)[0] for s in range(args.val_seed, args.val_seed+args.val_games)]
            summary = summarize(rows)
            print(json.dumps(dict(validation=number, **summary)), flush=True)
            stats["validation"].append(dict(episode=number, summary=summary, rows=rows))
            if summary["score"] > best:
                best = summary["score"]
                stats["selected"] = number
                torch.save(dict(schema=3, episode=number, model=model.state_dict()),
                           args.output.with_suffix(".pt"))
        args.output.with_suffix(".json").write_text(json.dumps(stats, indent=2), encoding="utf-8")
    model = load_policy(args.output.with_suffix(".pt"), device)
    for version in ("v2b", "v3"):
        rows = []
        for seed in range(args.test_seed, args.test_seed+args.test_games):
            row = (run(rules, model.prior, device, seed) if version == "v2b"
                   else episode(rules, model, device, seed)[0])
            rows.append(row)
        stats[version] = dict(rows=rows, summary=summarize(rows))
        print(version, stats[version]["summary"], flush=True)
    stats["wins"] = sum(a["score"] > b["score"] for a,b in zip(stats["v3"]["rows"],stats["v2b"]["rows"]))
    stats["trainingSummary"] = summarize(stats["train"])
    args.output.with_suffix(".json").write_text(json.dumps(stats, indent=2), encoding="utf-8")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--prior", type=Path, default=ART / "radius3_v2b.pt")
    parser.add_argument("--resume", type=Path, help="warm start from V3 with a fresh optimizer")
    parser.add_argument("--history", type=Path, default=ROOT / "data/runtime/historical-transitions.jsonl")
    parser.add_argument("--output", type=Path, default=ART / "radius3_v3")
    parser.add_argument("--device", default="cuda" if torch.cuda.is_available() else "cpu")
    for name, value in dict(seed=20261218, episodes=8, warmup=2, interval=4, depth=20, width=3,
                            stride=32, repeats=1, minimum=6000, imitation=2, val_seed=81201,
                            val_games=4, test_seed=82301, test_games=8).items():
        parser.add_argument("--"+name.replace("_", "-"), type=int, default=value)
    args = parser.parse_args()
    if (args.warmup < 1 or args.episodes <= args.warmup or args.width < 2 or
            min(args.depth, args.stride, args.repeats, args.interval, args.val_games, args.test_games) < 1):
        parser.error("Use positive limits, width >= 2 and episodes > warmup >= 1")
    if set(range(args.val_seed, args.val_seed+args.val_games)).intersection(range(args.test_seed, args.test_seed+args.test_games)):
        parser.error("Selection and evaluation seeds must be disjoint")
    train(args)


if __name__ == "__main__":
    main()
