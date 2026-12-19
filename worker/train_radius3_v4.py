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
from train_radius3_v3 import (ART, ROOT, PolicyValue, DllGame, DllRuleBook, encode as full_encode, play,
                             observe, snapshot, load_policy, torch, nn, np, summarize, episode)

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


class Ranker(nn.Module):
    def __init__(self, base, names=EXTRA):
        super().__init__()
        self.base = base
        self.base.critic.requires_grad_(False)
        self.head = nn.Sequential(nn.Linear(32+12+len(names), 48), nn.SiLU(), nn.Linear(48, 3))
        nn.init.zeros_(self.head[-1].weight)
        nn.init.zeros_(self.head[-1].bias)

    def forward(self, local, slots, action, state, extra):
        # One formula for training, branch selection and evaluation. Train the map
        # and tile encoders too, keeping only the V2 prior and V3 critic fixed.
        b = self.base
        latent, imitation = b.geometry(local, slots, action)
        state = state.reshape(-1, 12)
        context = torch.cat((state, b.critic(state)), 1).expand(len(action), -1)
        delta = b.advantage(torch.cat((latent, action[:, :20], context), 1)).flatten()
        aux = self.head(torch.cat((latent, context[:, :12], extra), 1))
        scores = b.prior(local, slots, action) + imitation + delta + aux[:, 0]
        return scores, aux[:, 1:]


def load_v4(path, device):
    obj = torch.load(path, map_location=device, weights_only=True)
    names = tuple(obj["features"])
    if obj["schema"] != 4 or names not in (EXTRA, LEGACY_EXTRA):
        raise ValueError("V4 feature mismatch")
    model = Ranker(PolicyValue(), names)
    model.load_state_dict(obj["model"])
    return model.to(device).eval(), Fill(obj["counts"], names)


def pack(frames, device):
    offsets = np.cumsum([0]+[len(f[0]) for f in frames[:-1]])
    x = [np.concatenate([f[k]+off if k == 1 else f[k] for f, off in zip(frames, offsets)])
         for k in range(5)]
    return [torch.as_tensor(v, device=device) for v in x]


def frame(game, batch, fill):
    return (*batch[:3], np.broadcast_to(observe(game), (len(batch[1]), 12)),
            fill.features(game, batch))


@torch.no_grad()
def predict(model, frames, device):
    scores = model(*pack(frames, device))[0].cpu().numpy()
    if not np.isfinite(scores).all():
        raise ValueError("Nonfinite policy")
    return np.split(scores, np.cumsum([len(f[1]) for f in frames[:-1]]))


def advance(g, b, i):
    before = g.state.tiles
    result = play(g,b,i)
    if hasattr(g,'_refund_history'):
        g._refund_history = (*g._refund_history[-29:], g.state.tiles-before+1)
    return result

@torch.no_grad()
def compare(game, batch, choices, model, fill, device, rng, depth, repeats, *, worlds=False):
    # Independent RNG per branch, identical continuation seeds within each comparison.
    branches = []
    for _ in range(repeats):
        seed = rng.randrange(1, 2**31)
        for i in choices:
            g = snapshot(game, seed)
            branches.append([g, advance(g, batch, i)[1]])
    for _ in range(1, depth):
        active = []
        for record in branches:
            g, done = record
            if done:
                continue
            b = encode(g)
            if b is None:
                record[1] = True
            else:
                active.append((record, b, frame(g, b, fill)))
        if not active:
            break
        scores = predict(model, [r[2] for r in active], device)
        for (record, b, _), v in zip(active, scores):
            record[1] = advance(record[0], b, int(v.argmax()))[1]
    obs = torch.as_tensor(np.stack([observe(g) for g, _ in branches]), device=device)
    tail = model.base.critic(obs)[:, 0].cpu().numpy() * 5000
    if hasattr(model, "tail_adjustment"):
        tail += model.tail_adjustment(branches, fill, device)
    results = []
    for (g, done), estimate in zip(branches, tail):
        points = g.state.score - game.state.score
        results.append((points + (0 if done else float(estimate)), points,
                        g.state.tiles - game.state.tiles))
    rows = np.array(results, np.float32).reshape(repeats, len(choices), 3)
    return rows if worlds else rows.mean(0)


def confirmed_pair(rows, margin):
    # First column is always the incumbent's choice. Do not train on a
    # large average driven by one lucky draw, or on contradictory labels.
    target = rows[:,:,0]+20*np.clip(rows[:,:,2],-5,5)
    gain = target[:,1]-target[:,0]
    return (np.all(gain>0) and gain.mean()>=margin) or (
        np.all(gain<0) and gain.mean()<=-margin)


def staged_teacher(g,batch,choices,model,fill,device,rng,args,close):
    # Same seed across actions, independent draws across worlds. The screen
    # uses only the first move and the learned value, never the hidden deck.
    screen = compare(g,batch,choices,model,fill,device,rng,1,1)
    target = screen[:,0]+20*np.clip(screen[:,2],-5,5)
    rival = int(target[1:].argmax())+1
    if not close and target[rival]-target[0]<args.teacher_margin:
        return None,False
    pair = choices[[0,rival]]
    rows = compare(g,batch,pair,model,fill,device,rng,args.depth+args.extra_depth,
                   args.repeats,worlds=True)
    rows[:,:,2] = np.clip(rows[:,:,2],-5,5)
    if not confirmed_pair(rows,args.teacher_margin):
        return None,True
    return (pair,rows.mean(0)),True


def collect(g, model, fill, device, rng, args):
    start = time.perf_counter()
    actions = changes = 0
    screened = reviewed = 0
    samples = []
    while True:
        batch = encode(g)
        if batch is None:
            break
        x = frame(g, batch, fill)
        scores = predict(model, [x], device)[0]
        actions += len(scores)
        order = np.argsort(-scores, kind="stable")
        i = order[0]
        if rng is not None and hasattr(fill, "record"):
            fill.record(g)
        if rng is not None and len(order) >= 2:
            choices = order[:args.width].copy()
            if len(order) > args.width and rng.random() < .35:
                choices[-1] = rng.choice(order[args.width-1:])
            close = scores[i]-scores[order[1]] < args.close_gap
            if getattr(args,'staged_teacher',False):
                screened += 1
                result,deep = staged_teacher(g,batch,choices,model,fill,device,rng,args,close)
                reviewed += int(deep)
                if result is None:
                    if advance(g,batch,int(i))[1]:
                        break
                    continue
                choices,labels = result
            else:
                labels = compare(g, batch, choices, model, fill, device, rng,
                                 args.depth + (args.extra_depth if close else 0),
                                 args.repeats if close else 1)
            subset = (x[0][x[1][choices]], np.arange(len(choices)), *(v[choices] for v in x[2:]))
            samples.append((subset, labels))
            j = choices[labels[:, 0].argmax()]
            changes += int(i != j)
            if not getattr(model, "on_policy", False):
                i = j
        if advance(g, batch, int(i))[1]:
            break
    s = g.state
    return dict(seed=g.seed, score=s.score, placed=s.placed, actions=actions,
                perfect=s.perfect, flags=s.flags_closed, failed=s.failed, completed=s.completed,
                comparisons=len(samples), changed=changes, screened=screened, reviewed=reviewed,
                seconds=time.perf_counter()-start), samples


class Replay:
    """Uniform reservoir for long-term examples, plus every fresh example once."""
    def __init__(self, capacity):
        self.items, self.capacity, self.seen = [], capacity, 0

    def add(self, fresh, rng):
        for row in fresh:
            self.seen += 1
            if len(self.items) < self.capacity:
                self.items.append(row)
            else:
                i = rng.randrange(self.seen)
                if i < self.capacity:
                    self.items[i] = row


def update(model, optimizer, samples, device, rng):
    rng.shuffle(samples)
    losses = []
    for width in sorted({len(s[1]) for s in samples}):
        rows = [s for s in samples if len(s[1]) == width]
        for k in range(0, len(rows), 64):
            frames, labels = zip(*rows[k:k+64])
            scores, aux = model(*pack(frames, device))
            targets = torch.as_tensor(np.stack(labels), device=device)
            # Pairwise differences cancel the common value of the current board.
            i, j = torch.triu_indices(width, width, offset=1, device=device)
            logits = scores.reshape(-1, width)
            diff = targets[:, i, 0] - targets[:, j, 0]
            ranking = nn.functional.binary_cross_entropy_with_logits(
                logits[:, i]-logits[:, j], (diff/150).sigmoid())
            aux_target = targets[:, :, 1:].reshape(-1, 2) / targets.new_tensor([200, 5])
            loss = ranking + .2 * nn.functional.smooth_l1_loss(aux, aux_target)
            optimizer.zero_grad(set_to_none=True)
            loss.backward()
            nn.utils.clip_grad_norm_(model.parameters(), 1., error_if_nonfinite=True)
            optimizer.step()
            losses.append(loss.item())
    return float(np.mean(losses)) if losses else None


def train(args):
    torch.manual_seed(args.seed)
    torch.set_num_threads(1)
    rng = random.Random(args.seed)
    device = args.device
    rules = DllRuleBook.from_raw(ROOT / "game-generation-config.quest.raw.json")
    if args.resume:
        model, fill = load_v4(args.resume, device)
    else:
        model = Ranker(load_policy(BASE, device)).to(device)
        fill = Fill(history(ROOT / "data/runtime/historical-transitions.jsonl"))
    optimizer = torch.optim.AdamW([dict(params=model.base.parameters(), lr=3e-5),
                                   dict(params=model.head.parameters(), lr=.001)])
    replay = Replay(args.capacity)
    folder = args.folder
    folder.mkdir(parents=True, exist_ok=False)
    report = dict(args={k:str(v) for k,v in vars(args).items()}, historicalTiles=fill.n,
                  layouts=len(fill.counts), train=[], validation={}, audit={})
    print("history", fill.n, "layouts", len(fill.counts), flush=True)

    def save():
        tmp = folder / "report.tmp"
        tmp.write_text(json.dumps(report, indent=2, allow_nan=False), encoding="utf-8")
        tmp.replace(folder / "report.json")

    def game(seed):
        g = DllGame(rules, seed)
        g.reset()
        return g

    def evaluate(net, freq, seeds):
        rows = [collect(game(seed), net, freq, device, None, args)[0] for seed in seeds]
        return dict(rows=rows, summary=summarize(rows))

    start = time.monotonic()
    report["started"] = datetime.now().astimezone().isoformat()
    for n in count():
        if n:
            model.eval()
            row, fresh = collect(game(rng.randrange(1000000, 2**31)), model, fill, device, rng, args)
            old = rng.sample(replay.items, min(len(fresh), len(replay.items)))
            model.train()
            row.update(episode=n, loss=update(model, optimizer, fresh+old, device, rng),
                       elapsed=round(time.monotonic()-start, 2))
            replay.add(fresh, rng)
            report["train"].append(row)
            print(json.dumps(row), flush=True)
            save()
        finished = time.monotonic()-start >= args.seconds if args.seconds else n >= args.episodes
        if n % args.interval and not finished:
            continue
        model.eval()
        name = f"e{n:04d}"
        torch.save(dict(schema=4, model=model.state_dict(), counts=fill.counts,
                        features=fill.names, episode=n), folder/(name+".pt"))
        check = evaluate(model, fill, range(135001, 135001+args.val_games))
        report["validation"][name] = check
        print(name, check["summary"], flush=True)
        save()
        if finished or (args.seconds and time.monotonic()-start >= args.seconds):
            break
    report["trainingEnd"] = datetime.now().astimezone().isoformat()
    report["finals"] = {}
    ranking = sorted((k for k in report["validation"] if k != "e0000"),
                     key=lambda k:report["validation"][k]["summary"]["score"], reverse=True)
    if not ranking:
        raise ValueError("No trained checkpoint")
    for key in ranking[:3]:
        check = evaluate(*load_v4(folder/(key+".pt"), device), range(145001,145001+args.final_games))
        report["finals"][key] = check
        print("final", key, check["summary"], flush=True)
        save()
    winner = max(report["finals"], key=lambda k:report["finals"][k]["summary"]["score"])
    report["selected"] = winner
    seeds = range(215001, 215001+args.test_games)
    v3 = load_policy(BASE, device)
    rows = [episode(rules, v3, device, s)[0] for s in seeds]
    report["audit"]["v3"] = dict(rows=rows, summary=summarize(rows))
    save()
    report["audit"][winner] = evaluate(*load_v4(folder/(winner+".pt"), device), seeds)
    report["better"] = report["audit"][winner]["summary"]["score"] > report["audit"]["v3"]["summary"]["score"]
    report["completed"] = datetime.now().astimezone().isoformat()
    save()
    print("selected", winner, "audit", {k:v["summary"] for k,v in report["audit"].items()})


if __name__ == "__main__":
    p = argparse.ArgumentParser()
    p.add_argument("--folder", type=Path, required=True)
    p.add_argument("--device", default="cuda" if torch.cuda.is_available() else "cpu")
    p.add_argument("--resume", type=Path)
    p.add_argument("--seconds", type=int, default=0)
    p.add_argument("--final-games", type=int, default=16)
    p.add_argument("--close-gap", type=float, default=.15)
    for k, v in dict(episodes=8, seed=4701, width=3, depth=2, extra_depth=2, repeats=2,
                     interval=4, val_games=6, test_games=12, capacity=8192).items():
        p.add_argument("--"+k.replace("_","-"), type=int, default=v)
    args = p.parse_args()
    if args.width < 2 or args.extra_depth < 0 or min(args.episodes, args.depth, args.repeats,
            args.interval, args.val_games, args.test_games, args.capacity) <= 0:
        p.error("width >= 2, extra depth >= 0 and positive counts required")
    if args.seconds < 0 or args.final_games < 1:
        p.error("Invalid time or final seeds")
    if os.name == "nt":
        power = ctypes.windll.kernel32.SetThreadExecutionState
        power.argtypes = [ctypes.c_uint]
        power.restype = ctypes.c_uint
        if not power(0x80000001):
            raise ctypes.WinError()
    try:
        train(args)
    finally:
        if os.name == "nt":
            power(0x80000000)
