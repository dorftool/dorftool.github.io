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
from train_radius3_v4 import (ROOT, ART, BASE, EXTRA, Fill, INDEX, MATCH, POW, OPP,
    DllRuleBook, DllGame, Replay, add, collect, load_policy, observe, pack, summarize,
    torch, nn, np)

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


def load_bundle(path, device):
    """Keep checkpoint and probability distribution paired for offline inference."""
    meta = torch.load(path, map_location="cpu", weights_only=True)
    table = np.load(Path(path).with_name("probability.npy"), allow_pickle=False)
    if table.shape != (4,N) or hashlib.sha256(table.tobytes()).hexdigest() != meta["table"]:
        raise ValueError("Mismatched probability table")
    fill = Quality(DllRuleBook.from_raw(RAW),table)
    fill.long_game = meta['schema']==42
    return load41(path, device), fill

class SafeRank(nn.Module):
    on_policy = True

    def __init__(self, base):
        super().__init__()
        self.base = base.requires_grad_(False)
        self.rank = nn.Sequential(nn.Linear(32+12+len(NAMES),48),nn.SiLU(),nn.Linear(48,1))
        self.value = nn.Sequential(nn.Linear(19,48),nn.SiLU(),nn.Linear(48,16))
        self.register_buffer("games",torch.zeros((),dtype=torch.long))
        nn.init.zeros_(self.rank[-1].weight)
        nn.init.zeros_(self.rank[-1].bias)

    def forward(self, local, slots, actions, state, extra):
        base = self.base(local, slots, actions, state)[0]
        latent = self.base.local(local)[slots]+self.base.action(actions)
        residual = self.rank(torch.cat((latent,state,extra),1)).flatten().tanh()*.5
        return base+residual, residual

    def tail_adjustment(self, branches, fill, device):
        # Warm up on complete games first. Limit the effect of extrapolation.
        if self.games.item()<8:
            return 0.
        x = torch.as_tensor(np.stack([fill.board(g) for g,_ in branches]),device=device)
        correction = self.value(x)[:,-1]-self.base.critic(x[:,:12])[:,0]
        return correction.clamp(-.1,.1).cpu().numpy()*1000


def pair_loss(logits, labels):
    i,j = torch.triu_indices(logits.size(1),logits.size(1),1,device=logits.device)
    diff = labels[:,i]-labels[:,j]
    weight = ((diff.abs()-30)/120).clamp(0,1)
    penalty = nn.functional.softplus(-diff.sign()*(logits[:,i]-logits[:,j]))
    return (weight*penalty).sum()/weight.sum().clamp_min(1)


def update(model, opt, samples, values, rng, device):
    rng.shuffle(samples)
    losses = []
    for width in sorted({len(s[1]) for s in samples}):
        rows = [s for s in samples if len(s[1])==width]
        for k in range(0,len(rows),64):
            frames, labels = zip(*rows[k:k+64])
            scores, residual = model(*pack(frames,device))
            returns = torch.as_tensor(np.stack(labels),device=device)
            targets = returns[:,:,0]
            if hasattr(model,'offset'):
                # Modest auxiliary survival preference. Validation is pure final score.
                targets = targets + 20*returns[:,:,2].clamp(-5,5)
            ranking = pair_loss(scores.reshape(-1,width),targets)
            x,y = zip(*rng.choices(values,k=128))
            pred = model.value(torch.as_tensor(np.stack(x),device=device))
            value = nn.functional.smooth_l1_loss(pred,torch.as_tensor(np.stack(y),device=device))
            loss = ranking + .05*residual.square().mean() + value
            opt.zero_grad(set_to_none=True)
            loss.backward()
            nn.utils.clip_grad_norm_(model.parameters(),1.,error_if_nonfinite=True)
            opt.step()
            losses.append(loss.item())
    model.games.add_(1)
    return float(np.mean(losses)) if losses else None


def load41(path, device):
    ck = torch.load(path, map_location=device, weights_only=True)
    from long_game import LongGame, NEW
    if ck["schema"] not in (41,42) or tuple(ck["features"])!=(NAMES+NEW if ck["schema"]==42 else NAMES):
        raise ValueError("Invalid 4.1 checkpoint")
    from train_radius3_v3 import PolicyValue
    model = SafeRank(PolicyValue()).to(device)
    if ck["schema"]==42:
        model = LongGame(model,len(NAMES+NEW)).to(device)
    model.load_state_dict(ck["model"])
    return model.eval()


def train(args):
    torch.manual_seed(args.seed)
    torch.set_num_threads(1)
    rng = random.Random(args.seed)
    device = args.device
    rules = DllRuleBook.from_raw(RAW)
    folder = args.folder
    folder.mkdir(parents=True, exist_ok=False)
    from long_game import LongGame, NEW
    if args.long_from:
        incumbent,fill = load_bundle(args.long_from,device)
        if fill.long_game:
            raise ValueError('Expected a 4.1 parent')
        table = fill.table
        fill.long_game = True
        model = LongGame(incumbent,len(NAMES+NEW)).to(device)
    else:
        table = build_tables(rules,args.samples)
        fill = Quality(rules,table)
        model = SafeRank(load_policy(BASE,device)).to(device)
    np.save(folder/'probability.npy',table)
    digest = hashlib.sha256(table.tobytes()).hexdigest()
    replay, values = Replay(4096),Replay(16384)
    lr = .0003
    opt = torch.optim.AdamW([p for p in model.parameters() if p.requires_grad],lr=lr)
    report = dict(settings={k:str(v) for k,v in vars(args).items()},table=digest,
                  train=[],validation={},audit={},rollback=[])
    def save():
        tmp = folder/'report.tmp'
        tmp.write_text(json.dumps(report,indent=2,allow_nan=False),encoding='utf-8')
        tmp.replace(folder/'report.json')

    def run(seed,training=False):
        g = DllGame(rules,seed)
        g.reset()
        if args.long_from:
            g._refund_history = ()
        row, pairs = collect(g,model.eval(),fill,device,rng if training else None,args)
        row['refunded'] = row['perfect'] + 5*(row['flags']+row['completed'])
        row['refundRate'] = row['refunded']/max(1,row['placed'])
        if training:
            values.add(fill.targets(g),rng)
            old = rng.sample(replay.items,min(len(pairs),len(replay.items)))
            row['loss'] = update(model.train(),opt,pairs+old,values.items,rng,device)
            replay.add(pairs,rng)
        return row

    def evaluate(start,n):
        rows = [run(seed) for seed in range(start,start+n)]
        summary = summarize(rows)
        summary['refundRate'] = sum(r['refunded'] for r in rows)/max(1,sum(r['placed'] for r in rows))
        return dict(rows=rows,summary=summary)

    start = time.monotonic()
    report["started"] = datetime.now().astimezone().isoformat()
    save()
    best = None
    n = 0
    while True:
        if n:
            row = run(rng.randrange(1000000,2**31),True)
            row.update(episode=n,elapsed=round(time.monotonic()-start,2))
            print(row,flush=True)
            report['train'].append(row)
            save()
        end = n>0 and (time.monotonic()-start>=args.seconds if args.seconds else n>=args.episodes)
        if n%args.interval==0 or end:
            key = f'e{n:04d}'
            torch.save(dict(schema=42 if args.long_from else 41,model=model.state_dict(),
                            features=NAMES+NEW if args.long_from else NAMES,table=digest),
                       folder/(key+'.pt'))
            check = evaluate(512001 if args.long_from else 310001,args.val_games)
            report['validation'][key] = check
            score = check['summary']['score']
            if best is None or score>best_score:
                best,best_score = key,score
            elif score < .9*best_score:
                model.load_state_dict(load41(folder/(best+'.pt'),device).state_dict())
                lr = max(lr*.5,1e-5)
                opt.state.clear()
                opt.param_groups[0]['lr'] = lr
                replay,values = Replay(4096),Replay(16384)
                report['rollback'].append(dict(at=key,to=best,lr=lr))
            print(key,check['summary'], 'best',best,flush=True)
            report['selected']=best
            save()
            if end or (n and args.seconds and time.monotonic()-start>=args.seconds):
                break
        n+=1
    report["trainingEnd"] = datetime.now().astimezone().isoformat()
    report["elapsed"] = time.monotonic()-start
    save()
    # Compare the strongest trained challenger even if the V3 baseline won validation.
    challenger = max((k for k in report['validation'] if k!='e0000'),
                     key=lambda k:report['validation'][k]['summary']['score'])
    report['challenger'] = challenger
    for k in ('e0000',challenger):
        model,fill = load_bundle(folder/(k+'.pt'),device)
        result = evaluate(612001 if args.long_from else 451001,args.test_games)
        report['audit'][k]=result
        print('audit',k,result['summary'],flush=True)
        save()
    report['better']=report['audit'][challenger]['summary']['score']>report['audit']['e0000']['summary']['score']
    report['completed'] = datetime.now().astimezone().isoformat()
    save()


if __name__=='__main__':
    p = argparse.ArgumentParser()
    p.add_argument('--folder',type=Path,required=True)
    p.add_argument('--long-from',type=Path,help='Start V4.2 from an existing V4.1 model')
    p.add_argument('--device',default='cuda' if torch.cuda.is_available() else 'cpu')
    p.add_argument('--close-gap',type=float,default=.15)
    for k,v in dict(episodes=8,seconds=0,seed=4101,samples=20000,interval=4,val_games=8,
                    test_games=40,width=3,depth=2,extra_depth=2,repeats=2).items():
        p.add_argument('--'+k.replace('_','-'),type=int,default=v)
    args = p.parse_args()
    if args.width<2 or args.seconds<0 or args.extra_depth<0 or min(args.episodes,args.samples,
            args.interval,args.val_games,args.test_games,args.depth,args.repeats)<1:
        p.error('Invalid training settings')
    if os.name == 'nt':
        power = ctypes.windll.kernel32.SetThreadExecutionState
        power.argtypes = [ctypes.c_uint]
        power.restype = ctypes.c_uint
        if not power(0x80000001):
            raise ctypes.WinError()
    try:
        train(args)
    finally:
        if os.name == 'nt':
            power(0x80000000)
