"""V9.3 worker. Native rows constrain positions AND rotations before ranking."""
from pathlib import Path
import sys,json
ROOT=Path(__file__).resolve().parent
sys.path.insert(0,str(ROOT))
from worker91 import choice as old,load_policy,torch,environment,Atlas,supply,DIGEST,sha,np
from policy93 import Game93,Projection,baseline,rank,ev
from generation_v9 import Rules9
from sim92 import Card,Segment,ELEMENT,Group,Job,region,add
from collections import defaultdict

def decode(payload,previous=None):
    jobs=[]
    def task(t):
        if t['quest']:
            c=t['quest']['conditions'][0]
            return c['terrain'],c['target'],c['comparison']=='Exactly'
    def card(t):
        segments=tuple(Segment(s['type'],tuple(s['edges']),
                    1 if s['type'] in ('TrainTracks','Water') else s['elements'][ELEMENT[s['type']]])
                    for s in t['segments'])
        q=t['quest']
        watched=tuple((d+t['rotation'])%6 for d in q['directionsLocal']) if q else ()
        return Card(None,tuple(t['edges'].split('|')),segments,task(t)[0] if q else None,0,watched)
    board={}
    for pos,t in payload['board']:
        p=tuple(pos)
        board[p]=previous.board[p] if previous and previous.raw.get(p)==t else card(t)
        q=t['quest']
        if q and q['status']=='Changed':jobs.append((p,*task(t),q['closing']))
    t=payload['current']
    return dict(board=board,current=card(t),task=task(t),jobs=jobs,
                islandEdges={tuple(p):tuple(edges.split('|')) for p,edges in payload.get('islandEdges',())},
                hidden=list(map(tuple,payload['hidden'])),score=payload['score'],
                stack=payload['stack'],preview=[tuple(s.split('|')) for s in payload['preview']])

def native_groups(g,view,payload):
    # Use visible native membership, not numeric ids as policy features.
    groups={}
    owner={}
    ports={}
    board=view['board']
    for pos,data in payload['board']:
        p=tuple(pos)
        for i,s in enumerate(data['segments']):
            if s['group'] is None:return False
            part=board[p].segments[i]
            key=(part.terrain,s['group'])
            owner[p,i]=key
            obj=groups.setdefault(key,Group(part.terrain,0,set()))
            obj.size+=part.amount
            for d in part.edges:
                q=add(p,d)
                if q not in board:
                    obj.open.add(q)
                    ports[q,(d+3)%6,part.terrain]=key
    touched=defaultdict(list)
    for p,k,v,e,c in view['jobs']:
        job=Job(p,k,v,e,c,c)
        key=region(job,board,owner)
        for cell in groups[key].open:touched[cell].append((job,key))
    g.project.groups,g.project.ports,g.project.touched=groups,ports,touched
    return True

class Frontier:
    """One worker stream. Never assume group ids survive a merge or undo."""
    def __init__(self):
        self.raw={}
        self.board={}
        self.game=None
        self.sizes=defaultdict(int)
        self.ports={}

    def update(self,view,payload):
        from copy import copy
        raw={tuple(p):data for p,data in payload['board']}
        board=view['board']
        if not self.raw.keys()<=raw.keys() or any(
                board[p].edges!=t.edges for p,t in self.board.items()):
            self.__init__()
        changed=[p for p,t in raw.items() if self.raw.get(p)!=t]
        if any(s['group'] is None for p in changed for s in raw[p]['segments']):
            self.__init__()
            return Game93.observe(view,ev.fill.rules)
        for p in changed:
            if p not in self.raw:
                # A newly occupied slot consumes all old openings facing it.
                for d in range(6):
                    q=add(p,d)
                    if q not in self.board:continue
                    for seg in self.board[q].segments:
                        self.ports.pop((p,d,seg.terrain),None)
                continue
            for seg,s in zip(self.board[p].segments,self.raw[p]['segments']):
                k=seg.terrain,s['group']
                self.sizes[k]-=seg.amount
                for d in seg.edges:
                    q=add(p,d)
                    if q not in board:
                        self.ports.pop((q,(d+3)%6,seg.terrain),None)
        for p in changed:
            for seg,s in zip(board[p].segments,raw[p]['segments']):
                k=seg.terrain,s['group']
                self.sizes[k]+=seg.amount
                for d in seg.edges:
                    q=add(p,d)
                    if q not in board:
                        self.ports[q,(d+3)%6,seg.terrain]=k
        # Rebuild distinct open cells from boundary ports only. Multiple
        # ports can face one cell, even when just one of them changed ids.
        openings=defaultdict(set)
        for (cell,_,_),k in self.ports.items():openings[k].add(cell)
        v=Projection.__new__(Projection)
        v.board,v.task,v.ports=board,view['task'],self.ports
        v.groups={k:Group(k[0],self.sizes[k],cells) for k,cells in openings.items()}
        v.touched=defaultdict(list)
        for p,kind,target,exact,closing in view['jobs']:
            job=Job(p,kind,target,exact,closing,closing)
            owner={(p,i):(s['type'],s['group']) for i,s in enumerate(raw[p]['segments'])}
            key=region(job,board,owner)
            for cell in openings.get(key,()):v.touched[cell].append((job,key))
        self.board,self.raw=board,raw
        if self.game is None:
            full=dict(view,hidden=[])
            self.game=Game93.observe(full,ev.fill.rules,project=v)
        full_slots=self.game.slots
        g=Game93.observe(view,ev.fill.rules,self.game,v)
        self.game=copy(g)
        self.game.slots=full_slots
        return g

def choose(view,w,rows,payload=None,cache=None):
    if cache is not None:
        g=cache.update(view,payload)
    else:
        g=Game93.observe(view,ev.fill.rules)
        if payload is not None:native_groups(g,view,payload)
    g.configure_room(w)
    out=baseline(g,ev.legacy,ev.policy,return_scores=True)
    if out is None:return 'FALLBACK'
    b,scores,_=out
    a=b[2].T
    gain,shared,seal=g.strategic.T
    score=(scores+w['progress']*gain+w['shared']*shared+w['seal']*seal
           -w['failure']*a[6]-w['damage']*(a[8]+(a[1]>0))+w['island']*g.islands)
    ids={(p,g.rotated[t]):i for i,(p,t) in enumerate(zip(b[3],b[4]))}
    valid={}
    for x,y,t,wrong,spoiled,_ in rows:
        if not 0<=t<6:raise ValueError('Turn')
        i=ids.get(((x,y),g.rotated[t]))
        # Native rows are the legality gate. Spoilage is an estimate, not a veto.
        if i is not None and wrong==a[1,i]:
            valid.setdefault(i,(x,y,t))
    if not valid or min(a[1,k] for k in valid)!=min(row[3] for row in rows):return 'FALLBACK'
    score-=w.get('room',0)*g.blocked
    k=np.array(sorted(valid),int)
    _,ring,near,far,clean,empty,fit,edges=g.frame
    sliced=(None,b[1][k],b[2][k],[b[3][i] for i in k],[b[4][i] for i in k])
    g.frame=(sliced,ring,near,far,clean,empty,fit[k],edges[k])
    g.strategic=g.strategic[k]
    g.trapped=g.trapped[k]
    g.plans=g.plans[k]
    g.clusters=g.clusters[k]
    _,idx=rank(g,ev.fill,score[k],balanced=True)
    return ','.join(map(str,valid[k[idx]]))

def expand971(payload,wire):
    if not payload.get('delta'):wire.clear()
    for p in payload.get('drop',[]):wire.pop(tuple(p),None)
    for p,t in payload['board']:wire[tuple(p)]=t
    if len(wire)!=payload['count']:raise ValueError('Board delta mismatch')
    payload['board']=list(wire.items())

def reserve971(g,stats):
    from room94 import amounts
    seen=set()
    totals=[0.,0.]
    for pairs in g.project.touched.values():
        for j,k in pairs:
            if id(j) in seen:continue
            seen.add(id(j))
            group=g.project.groups[k]
            n=len(group.open)
            if j.closing:
                keys=['flag',str(min(5,n)),j.terrain]
            else:
                vals=amounts(j.terrain)
                steps=(j.target-group.size)/(vals[len(vals)//2] if vals else 1)
                gap=next((v for v in [1,2,4,8] if steps<=v),9)
                keys=['task',str(gap),j.terrain,'exact' if j.exact else 'minimum',str(min(3,n))]
            prob=0.
            for i in range(1,len(keys)+1):
                wins,total=stats.get('/'.join(keys[:i]),(0,0))
                if total:prob=(wins+30*prob)/(total+30) if i>1 else wins/total
            totals[int(j.closing)]+=5*prob
    return totals

def main():
    torch.set_num_threads(1)
    checkpoint=json.loads((ROOT/'selected.json').read_bytes())
    if checkpoint['base']!=DIGEST or sha(ROOT/'best.json')!=DIGEST:
        raise ValueError('Incorrect policy')
    ev.policy,_,_=load_policy(ROOT)
    ev.legacy=environment()
    ev.legacy.atlas=Atlas(ROOT/'atlas')
    ev.fill=supply(ev.legacy.rules,ROOT/'supply')
    previous=supply(ev.legacy.rules,ROOT/'supply')
    print('READY 93-'+checkpoint['model']+'-'+sha(ROOT/'selected.json')[:8],flush=True)
    cache=Frontier()
    wire={}
    stats=json.loads((ROOT/'equity.json').read_bytes())['counts'] if checkpoint['model']=='panel971' else None
    for line in sys.stdin:
        try:
            if line.startswith('segments|'):
                data,native=line.strip().split('|',1)[1].split('#')
                rows=[list(map(int,row.split(','))) for row in native.split(';')]
                payload=json.loads(data)
                if stats:expand971(payload,wire)
                reply=choose(decode(payload,cache),checkpoint['weights'],rows,payload,cache)
                if stats and cache.game and reply!='FALLBACK':
                    reply+='|'+','.join(format(x,'.2f') for x in reserve971(cache.game,stats))
            else:reply=old(line,ev.legacy,previous,ev.policy)
            print(reply,flush=True)
        except Exception as exc:
            cache=Frontier()
            print('ERROR '+type(exc).__name__,flush=True)

if __name__=='__main__':main()
