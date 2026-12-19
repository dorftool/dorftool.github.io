"""V9.2 deterministic, segment-based simulation; independent of the inference worker."""
import hashlib
import json
import math
from dataclasses import dataclass
from pathlib import Path
from collections import Counter,defaultdict
from generation_v9 import Rules9,Unity9,weighted_choice,signed
from dorfromantik_env import add,edge_compatible,hard_mismatch,rotate_edges
from dll_simulator import score_delta,GROUP_IDS

ROOT=Path(__file__).resolve().parent
RAW=ROOT/'game-generation-config.quest.raw.json'
META=ROOT/'rules92.json'
ELEMENT={'Agriculture':'Field','Forest':'Tree','Village':'House','Water':'River','TrainTracks':'Traintrack'}


def curve(points,x):
    for a,b in zip(points,points[1:]):
        if x<b[0]:
            if b[2] is None or a[3] is None:return a[1]
            h=b[0]-a[0]
            u=max(0.,(x-a[0])/h)
            return (1-u)**2*((1+2*u)*a[1]+u*h*a[3])+u*u*((3-2*u)*b[1]+(u-1)*h*b[2])
    return points[-1][1]


@dataclass(frozen=True)
class Segment:
    terrain:str
    edges:tuple
    amount:int


@dataclass(frozen=True)
class Card:
    seed:int|None
    edges:tuple
    segments:tuple
    task:str|None=None
    minimum:int=0
    watched:tuple=()

    def rotate(self,n):
        return Card(self.seed,rotate_edges(self.edges,n),
                    tuple(Segment(s.terrain,tuple((j+n)%6 for j in s.edges),s.amount)
                          for s in self.segments),self.task,self.minimum,
                    tuple((j+n)%6 for j in self.watched))


GRASS=Card(0,('Empty',)*6,())
STATION=Card(None,('Station',)*6,tuple(Segment(k,tuple(range(6)),1) for k in ('TrainTracks','Water')))


def shape(edges):
    return min(tuple(sorted((d+i)%6 for d in edges)) for i in range(6))


def amount(kind,dirs):
    # Shape-specific default for regular prefabs, not the number of occupied edges.
    n=len(dirs)
    s=shape(dirs)
    if kind=='Forest':
        if n==2 and s!=(0,1):return 15
        if n==3 and s!=(0,1,2):return 20
        if n==4 and s!=(0,1,2,3):return 24
        return (0,4,10,17,21,26,33)[n]
    if kind=='Village':
        if n==2 and s!=(0,1):return 3
        if n==3 and s!=(0,1,2):return 4
        return (0,1,2,3,5,7,7)[n]
    if kind=='Agriculture':
        if n==6 or s in ((0,1,3,4),(0,2,4)):return 3
        return 1 if s==tuple(range(n)) and n<=3 else 2
    return 1


def make_card(parts,seed,task=None,minimum=0,watched=()):
    edges=['Empty']*6
    segments=[]
    for label,dirs,n in parts:
        kind='Water' if label in ('Lake','River') else label
        for d in dirs:
            if edges[d]!='Empty':raise ValueError('overlapping segments')
            edges[d]=label
        segments.append(Segment(kind,tuple(dirs),n or amount(kind,dirs)))
    return Card(seed,tuple(edges),tuple(segments),task,minimum,tuple(watched))


@dataclass
class Job:
    pos:tuple
    terrain:str
    target:int
    exact:bool
    flag:bool
    closing:bool=False


class Rules92:
    def __init__(self,custom=True):
        self.meta=json.loads(META.read_bytes())
        if hashlib.sha256(RAW.read_bytes()).hexdigest()!=self.meta['raw']:
            raise ValueError('Re-extract rule metadata')
        self.rules=Rules9.from_raw(RAW)
        objects=json.loads(RAW.read_text(encoding='utf-8-sig'))['objects']
        generator=next(x['data']for x in objects if x['class']=='TileGenerator')
        raw=next(x['data']for x in objects if x['pathId']==generator['configuration']['m_PathID'])
        dense={x['data']['m_GameObject']['m_PathID'] for x in objects if x['class']=='TilePreset'
               and x['data']['generateSegmentsWithoutSpaces']}
        self.dense={s['name'] for s in raw['allTilePresets'] if s['tilePreset']['m_PathID'] in dense}
        standard={GROUP_IDS[x['groupType']['m_PathID']]:x['rawProbability']
                  for x in raw['globalGroupTypeProbabilities']}
        self.factor={k:self.meta['custom'][k]/v if custom else 1. for k,v in standard.items()}
        self.opening=next(x['data']['atLeastTwoEmptyEdgesForXTurns'] for x in objects if x['class']=='TileGenerator')
        config=next(x['data']for x in objects if x['name']=='QuestSystemConfig_Default')
        self.prefabs={x['data']['m_GameObject']['m_PathID']:x['data'] for x in objects
                      if x['class']=='QuestTile' and x['asset']=='sharedassets0.assets'}
        self.collections=[(q['subCollections'],q['collectionProbability'])for q in config['questTileCollections']]

    def quest(self,seed,early):
        rng=Unity9()
        rng.init_state(seed*2)
        pool=weighted_choice(rng,self.collections)
        sub=weighted_choice(rng,[(s,s['subCollectionProbability']) for s in pool
                                  if not early or s['occupiedEdges']<5])
        key=weighted_choice(rng,[(o['questTile']['m_PathID'],o['probability']) for o in sub['questTiles']])
        prefab=self.prefabs[key]
        watched=prefab['watchDirections']
        parts=self.meta['prefabs'][str(key)]
        label=next(k for k,d,_ in parts if set(d)==set(watched))
        task='Water' if label in ('Lake','River') else label
        return make_card(parts,seed,task,prefab['minTargetCount'],watched)

    def regular(self,seed,early):
        rng=Unity9()
        rng.init_state(seed)
        preset=weighted_choice(rng,self.rules.regular_pools[early])
        used={}
        parts=[]
        for spec in preset.segments:
            start=max(used,default=0)
            rots=[tuple((e+j)%6 for e in spec.edges) for j in range(start,start+6)]
            choices=[pos for pos in rots if not any(d in used for d in pos)]
            if not choices:continue
            dirs=choices[0] if used and preset.name in self.dense else choices[rng.range_int(0,len(choices))]
            blocked={used.get((e+k)%6) for e in dirs for k in (-1,1)}
            blocked.update({'Water','TrainTracks'}.intersection(used.values()))
            options=[(kind,w*self.factor[kind])for kind,w in spec.options if w>0 and kind not in blocked]
            if not options:continue
            kind=weighted_choice(rng,options)
            used.update(dict.fromkeys(dirs,kind))
            roll=rng.value()
            if kind=='Water':
                hybrid=self.rules.hybrids.get(spec.path_id)
                lake=roll<=hybrid[1] if hybrid else len(dirs)==6
                kind='Lake' if lake else 'River'
            if kind!='Empty':parts.append((kind,dirs,0))
        return make_card(parts,seed)

    def job(self,card,pos,groups,preview,level):
        # Watchers initialize on becoming current. Include each open preview
        # segment independently, not a union by terrain or a count of edges.
        terrain=card.task
        rng=Unity9()
        rng.init_state(card.seed)
        spec=weighted_choice(rng,[(v,curve(v['weight'],level)) for v in self.meta['rules'][terrain]])
        sizes=[g.size for g in groups if g.terrain==terrain and g.open]
        sizes.extend(s.amount for t in (card,*preview) for s in t.segments if s.terrain==terrain)
        sizes.sort(reverse=True)
        rng.init_state(card.seed)
        index=rng.range_int(0,min(4,len(sizes))) if spec['exact'] else 0
        ref=max(card.minimum,sizes[index] if sizes else 0)
        delta=round(level**self.meta['exponent']*spec['rate']*self.meta['scale'])
        rng.init_state(card.seed)
        flag=rng.value()<=spec['lock']*self.meta['lock_scale']*curve(self.meta['lock'],level)
        return Job(pos,terrain,ref+spec['base']+delta,spec['exact'],flag)


@dataclass
class Group:
    terrain:str
    size:int
    open:set


def regions(board):
    ports={}
    for p,t in board.items():
        for i,s in enumerate(t.segments):
            for d in s.edges:ports[p,d,s.terrain]=p,i
    owner={}
    groups=[]
    for p,t in board.items():
        for i,seg in enumerate(t.segments):
            if (p,i) in owner:continue
            g=Group(seg.terrain,0,set())
            groups.append(g)
            pending=[(p,i)]
            while pending:
                x,j=pending.pop()
                if (x,j) in owner:continue
                owner[x,j]=g
                s=board[x].segments[j]
                g.size+=s.amount
                for d in s.edges:
                    y=add(x,d)
                    if y not in board:g.open.add(y)
                    other=ports.get((y,(d+3)%6,s.terrain))
                    if other is not None:pending.append(other)
    return groups,owner


def region(job,board,owner):
    t=board[job.pos]
    j=next(i for i,s in enumerate(t.segments) if s.terrain==job.terrain
           and (not t.watched or set(s.edges).intersection(t.watched)))
    return owner[job.pos,j]


class Sim92:
    """Deterministic state transitions; visible queue only. No dependency on gameplay logs."""
    def __init__(self,rules,seed,stack=40):
        self.rules=rules
        self.seed=seed
        rng=Unity9()
        rng.init_state(seed)
        self.step=rng.range_int(-100000,100000)
        self.board={(0,0):GRASS}
        self.groups=[]
        self.owner={}
        self.jobs=[]
        self.stack=stack
        self.score=self.level=self.flags=self.failed=self.perfect=0
        self.generated=self.quest_count=self.stations=self.threshold=0
        self.previous_score=0

    def draw(self,quest_override=None):
        # Station replaces a stack slot and advances neither ordinary nor quest RNG.
        start,inc=self.rules.meta['station']
        gate=self.threshold+start+self.stations*inc
        if self.previous_score>gate and self.stack>=3:
            self.threshold=gate
            self.stations+=1
            return STATION
        self.generated+=1
        rng=Unity9()
        rng.init_state(self.seed+self.step*self.generated)
        chance=curve(self.rules.meta['spawn'],sum(not j.closing for j in self.jobs))
        quest=rng.value()<=chance
        if quest_override is not None:quest=quest_override
        n=self.quest_count if quest else self.generated-1-self.quest_count
        seed=signed(self.seed+self.step*n)
        self.quest_count+=int(quest)
        return (self.rules.quest if quest else self.rules.regular)(seed,self.generated<=self.rules.opening)

    def place(self,card,pos,turn,preview=()):
        if self.stack<=0 or pos in self.board:raise ValueError('Empty stack or occupied slot')
        new=card.rotate(turn)
        def check(p,t):
            for d,e in enumerate(t.edges):
                other=self.board.get(add(p,d))
                if other:
                    edge=other.edges[(d+3)%6]
                    if hard_mismatch(e,edge):raise ValueError('Illegal transport connection')
                    yield edge_compatible(e,edge)
        links=list(check(pos,new))
        if not links:raise ValueError('Non-frontier action')
        job=None
        if card.task:
            job=self.rules.job(card,pos,self.groups,preview,self.level)
            self.jobs.append(job)
        self.board[pos]=new
        self.groups,self.owner=regions(self.board)
        perfect=int(sum(links)==6)
        for d in range(6):
            p=add(pos,d)
            if p in self.board:perfect+=int(sum(check(p,self.board[p]))==6)
        won=closed=early=over=0
        pending=[]
        for q in self.jobs:
            g=region(q,self.board,self.owner)
            if not q.closing:
                if q.exact and g.size>q.target:
                    over+=1
                    continue
                if g.size>=q.target:
                    won+=1
                    if not q.flag:continue
                    q.closing=True
                elif not g.open:
                    early+=1
                    continue
            if q.closing and not g.open:
                closed+=1
            else:pending.append(q)
        self.jobs=pending
        points=score_delta(sum(links),perfect,won,closed)
        refund=perfect+5*(won+closed)
        self.stack+=refund-1
        self.previous_score=self.score
        self.score+=points
        self.perfect+=perfect
        self.level+=won
        self.flags+=closed
        self.failed+=early+over
        return dict(matches=sum(links),wrong=len(links)-sum(links),perfect=perfect,
                    target=job.target if job else None,exact=job.exact if job else None,
                    completed=won+closed,flags=closed,premature=early,exceeded=over,
                    points=points,refund=refund,score=self.score,stack=self.stack)


class Episode92:
    """Advances an autonomous deck from a seed. Policy-facing observations omit RNG state."""
    def __init__(self,rules,seed,stack=40):
        self.state=Sim92(rules,seed,stack)
        self.queue=[self.state.draw() for _ in range(min(3,stack))]

    def visible(self):
        from dataclasses import replace
        public=lambda t:replace(t,seed=None)
        s=self.state
        task=None
        if self.queue and self.queue[0].task:
            job=s.rules.job(self.queue[0],None,s.groups,self.queue[1:],s.level)
            task=(job.terrain,job.target,job.exact)
        return dict(board={p:public(t) for p,t in s.board.items()},
                    current=public(self.queue[0]) if self.queue else None,
                    preview=[t.edges for t in self.queue[1:]],task=task,
                    jobs=[(j.pos,j.terrain,j.target,j.exact,j.closing) for j in s.jobs],
                    stack=s.stack,score=s.score)

    def step(self,pos,turn):
        if not self.queue:raise ValueError('Game over')
        result=self.state.place(self.queue[0],pos,turn,self.queue[1:])
        self.queue.pop(0)
        while len(self.queue)<min(3,self.state.stack):
            self.queue.append(self.state.draw())
        return result
