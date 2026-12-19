"""Offline V9 layout calibration. No future draws are exposed to the plugin."""
import argparse
from collections import Counter
import json
from pathlib import Path
from dll_simulator import (DllRuleBook, DllTileGenerator, UnityRandomAdapter,
                           weighted_choice, Tile, EMPTY, RIVER, TRACK, LAKE, STATION)
from replay_v9 import records,trace

def signed(n):
    return (n + 2**31) % 2**32 - 2**31


class Unity9:
    """Candidate RNG checked against observed steps and tile shapes, not bit-exact float parity."""
    def init_state(self,seed):
        s=[seed&0xffffffff]
        for _ in range(3):s.append((s[-1]*1812433253+1)&0xffffffff)
        self.s=s
    def word(self):
        x,y,z,w=self.s
        t=x^((x<<11)&0xffffffff)
        w=w^(w>>19)^t^(t>>8)
        self.s=y,z,self.s[3],w
        return w
    def range_int(self,a,b):
        return a+self.word()%(b-a) if b>a else a
    def value(self):
        return (self.word()&8388607)/8388607
    def range_float(self,a,b):
        return b+(a-b)*self.value()


class Rules9(DllRuleBook):
    @classmethod
    def from_raw(cls, path, tile_config_path=None):
        rules = super().from_raw(path, tile_config_path)
        objects = json.loads(path.read_text(encoding='utf-8-sig'))['objects']
        config = next(r['data'] for r in objects if r['name']=='QuestSystemConfig_Default')
        # The base reader decodes prefab geometry in asset order. Preserve
        # collection -> subcollection -> cosmetic prefab draw boundaries.
        it = iter(rules.quests)
        rules.collections = []
        for collection in config['questTileCollections']:
            subs = []
            for s in collection['subCollections']:
                weight = s['subCollectionProbability']
                if weight <= 0:
                    continue
                if not s['questTiles']:
                    raise ValueError('Missing quest options: '+s['name'])
                options = [(next(it),o['probability']) for o in s['questTiles']]
                subs.append((options,weight,s['occupiedEdges']))
            rules.collections.append((subs,collection['collectionProbability']))
        if next(it,None) is not None:
            raise ValueError('Quest prefab order mismatch')
        rules.regular_pools = {
            opening: [(p,p.weight) for p in rules.presets
                      if not opening or sum(len(s.edges) for s in p.segments)<5]
            for opening in (True,False)}
        return rules

    def _sample_quest(self,rng,seed,opening=False):
        rng.init_state(2*seed)
        group = weighted_choice(rng,self.collections)
        sub = weighted_choice(rng,[(s,w) for s,w,n in group if not opening or n<5])
        spec = weighted_choice(rng,sub)
        # Target/flag still approximated; only layout is checked by this tool.
        return Tile(spec.layout,True,spec.terrain,spec.target,rng.value()<0.30)

    def _sample_regular(self,rng,seed,opening=False):
        rng.init_state(seed)
        preset = weighted_choice(rng,self.regular_pools[opening])
        edges = [EMPTY]*6
        occupied = set()
        for seg in preset.segments:
            start = max(occupied,default=0)
            fits = [pos for j in range(start,start+6)
                    if not occupied.intersection(pos:=tuple((e+j)%6 for e in seg.edges))]
            if not fits:
                continue
            positions = fits[rng.range_int(0,len(fits))]
            blocked = {edges[(e+d)%6] for e in positions for d in (-1,1)}
            if TRACK in edges:
                blocked.add(TRACK)
            if RIVER in edges or LAKE in edges:
                blocked.add('Water')
            options = [(k,w) for k,w in seg.options if w>0 and k not in blocked]
            if not options:
                continue
            kind = weighted_choice(rng,options)
            roll = rng.value()  # consumed even without a hybrid variant
            if kind=='Water':
                hybrid = self.hybrids.get(seg.path_id)
                lake = roll<=hybrid[1] if hybrid is not None else len(positions)==6
                kind = LAKE if lake else RIVER
            for i in positions:
                edges[i] = kind
            occupied.update(positions)
        return Tile(tuple(edges))


class Generator9(DllTileGenerator):
    """Opt-in offline generator, retaining the old quest scheduler for now."""
    def __init__(self,rules):
        super().__init__(rules)
        self.rng = Unity9()

    def generate_tile(self,*args,**kwargs):
        result = super().generate_tile(*args,**kwargs)
        return type(result)(result.tile,signed(result.seed),result.is_quest)

def canon(edges):
    if len(edges)!=6:
        raise ValueError('Expected six edges')
    return min(edges[i:]+edges[:i] for i in range(6))


def samples(path):
    # Use either V9 observations or legacy recommendation + auto pairs, never both.
    native = any(r['event']=='v9_frame' for r in records(path))
    if native:
        for r,_,_ in trace(records(path)):
            t = r['current']
            if not (t['quest'] or {}).get('unavailable'):
                yield t['seed'],t['quest'] is not None,r['placed']<5,t['edges'],r.get('generator')
        return
    rec = n = None
    for r in records(path):
        if r['event']=='recommendation':
            rec = r
        elif r['event']=='auto_place':
            if r['gameScoreBefore']==0:
                n = 0
            if n is not None:
                n += 1
                if rec and rec['tileSeed']==r['tileSeed']:
                    yield rec['tileSeed'],r['newQuestTile'],n<=5,rec['tileEdges'],None
            rec = None


def check(paths,config):
    old = DllRuleBook.from_raw(config)
    new = Rules9.from_raw(config)
    steps = set()
    stats = Counter()
    rng = Unity9()
    legacy = UnityRandomAdapter()
    for path in paths:
        for seed,quest,opening,layout,gen in samples(path):
            if gen and 'seed' in gen and 'step' in gen:
                steps.add((gen['seed'],gen['step']))
            actual = canon(tuple(layout.split('|')))
            kind = 'quest' if quest else 'station' if STATION in actual else 'ordinary'
            stats[kind] += 1
            for name,book,adapter in [('old',old,legacy),('v9',new,rng)]:
                draw = book._sample_quest if quest else book._sample_regular
                tile = draw(adapter,seed,opening)
                stats[name+'_'+kind] += int(canon(tile.edges)==actual)
    if not stats:
        raise ValueError('No usable tile records')
    for seed,step in steps:
        rng.init_state(seed)
        stats['seed_steps'] += 1
        stats['step_matches'] += int(rng.range_int(-100000,100000)==step)
    return stats


if __name__=='__main__':
    p = argparse.ArgumentParser(description='Check layout given tile seed, phase and quest status')
    p.add_argument('logs',nargs='+',type=Path)
    p.add_argument('--config',type=Path,default=Path(__file__).with_name('game-generation-config.quest.raw.json'))
    args = p.parse_args()
    print(json.dumps(check(args.logs,args.config),indent=2))
