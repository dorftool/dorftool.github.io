"""V9.3: candidate-local projection over visible segment components."""
from collections import defaultdict
import math
import numpy as np
from sim92 import add,regions,region,Job,Card,Segment,edge_compatible,hard_mismatch
from policy91 import Game,baseline,rank as original_rank
from evaluate92 import adapter,ev


class Projection:
    room=None
    reserve=None
    def __init__(self,view):
        self.board=board=view['board']
        self.groups,owner=regions(board)
        ids={id(g):i for i,g in enumerate(self.groups)}
        self.touched=defaultdict(list)
        self.ports={}
        self.task=view['task']
        for p,kind,target,exact,closing in view['jobs']:
            job=Job(p,kind,target,exact,closing,closing)
            group=region(job,board,owner)
            for cell in group.open:
                self.touched[cell].append((job,ids[id(group)]))
        for (p,i),g in owner.items():
            for d in board[p].segments[i].edges:
                cell=add(p,d)
                if cell not in board:
                    self.ports[cell,(d+3)%6,g.terrain]=ids[id(g)]

    def at(self,p,card):
        self.plan=0.
        self.cluster=0.
        routes=self.room if hasattr(self.room,'loss') else None
        self.trapped=routes.loss.get(p,0) if routes else 0
        self.blocked=0
        jobs=self.touched.get(p,())
        if not jobs and not self.task:return (0,)*7
        # Disjoint segments may reconnect through the existing board.
        parts=[]
        for seg in card.segments:
            links=set()
            ends=set()
            for d in seg.edges:
                k=self.ports.get((p,d,seg.terrain))
                if k is not None:links.add(k)
                q=add(p,d)
                if q not in self.board:ends.add(q)
            size=seg.amount
            watched=bool(self.task and seg.terrain==self.task[0] and
                         (not card.watched or set(seg.edges).intersection(card.watched)))
            for i in reversed(range(len(parts))):
                if not links.isdisjoint(parts[i][0]):
                    others,more,n,w=parts.pop(i)
                    links.update(others)
                    ends.update(more)
                    size+=n
                    watched|=w
            parts.append((links,ends,size,watched))
        merged={}
        new=None
        for links,ends,size,watched in parts:
            for k in links:
                size+=self.groups[k].size
                ends.update(self.groups[k].open)
            ends.discard(p)
            for k in links:merged[k]=(size,ends,links)
            if watched:new=(size,ends,links)
        won=flags=failed=progress=shared=0
        gain=seal=0.
        def settle(size,ends,links,kind,target,exact,old,job=None):
            nonlocal won,failed,progress,gain,shared
            if (exact and size>target) or (size<target and not ends):
                failed+=1
                return
            if (self.room and size<target and (size>old or (routes and id(job) in routes.viable)) and
                not self.room.possible(p,ends,links,kind,target-size,exact)):
                if routes and (job is None or id(job) in routes.viable):self.trapped+=1
                else:self.blocked+=1
                return
            won+=int(size>=target)
            delta=max(0,min(size,target)-old)
            progress+=delta
            if old and delta:
                gain+=delta/max(1,target-old)
                shared+=1
        for job,k in jobs:
            g=self.groups[k]
            size,ends,links=merged[k] if k in merged else (g.size,g.open-{p},{k})
            free=len(ends)
            if job.closing:
                flags+=int(not free)
                change=1/max(1,free)-1/len(g.open)
                ongoing=False
                if routes and (change>0 or self.reserve):
                    ongoing=any(size<j.target for i in links for j in routes.active.get(i,()))
                    if new and new[2] is links and size<self.task[1]:ongoing=True
                    if ongoing and change>0:change=0
                if self.reserve and not ongoing:
                    self.plan+=self.reserve.flag(k,free)
                seal+=change
            else:
                before=self.trapped+self.blocked+failed
                settle(size,ends,links,job.terrain,job.target,job.exact,g.size,job)
                if self.reserve and before==self.trapped+self.blocked+failed:
                    self.plan+=self.reserve.progress(job,g,size,free)
        if self.task:
            if new is None:raise ValueError('No visible watched segment')
            settle(*new,*self.task,0)
            if getattr(self,'districts',None) and not (failed or self.trapped or self.blocked):
                size,ends,links=new
                compatible,retiring,near=self.districts
                if links & retiring and size<self.task[1]:self.cluster=-.65
                elif links & compatible:self.cluster=.30
                elif ends & near:self.cluster=.09
        return won,flags,math.log1p(progress),failed,gain,max(0,shared-1),seal

def rotations(card):
    for n in range(6):
        t=card.rotate(n)
        # Deduplicate rotations by connectivity and watcher, not just edge colours.
        yield Card(None,t.edges,tuple(sorted(
            (Segment(s.terrain,tuple(sorted(s.edges)),s.amount) for s in t.segments),
            key=lambda s:(s.terrain,s.edges,s.amount))),t.task,0,tuple(sorted(t.watched)))


class Game93(Game):
    def configure_room(self,w):
        from room94 import Room
        self.routes=w.get('routes',0)
        self.finish=w.get('finish',0)
        self.branch=w.get('branch')
        self.project.districts=None
        if self.routes:
            from routes95 import Routes
            self.project.room=Routes(self.project,self.hidden)
        else:self.project.room=Room(self.project,self.hidden) if w.get('room') else None
        if self.branch and self.branch.get('districts') and self.project.task:
            from districts971 import districts
            self.project.districts=districts(self.project,self.hidden)
        self.project.reserve=None
        if w.get('reserve'):
            from reserve96 import Reserve
            self.project.reserve=Reserve(self,w['reserve'])

    @classmethod
    def observe(cls,view,rules,reuse=None,project=None):
        g=adapter(view,rules,cls,reuse)
        g.project=project if project is not None else Projection(view)
        g.rotated=list(rotations(view['current']))
        g.hidden=frozenset(map(tuple,view.get('hidden',())))
        g.islandEdges={p:edges for p,edges in view.get('islandEdges',{}).items()
                       if p in g.hidden and len(edges)==6}
        if g.hidden.intersection(g.state.board):raise ValueError('Island already visible')
        if g.hidden:
            g.slots=g.slots.copy()
            for p in g.hidden:g.slots.pop(p,None)
        return g

    def _rotations(self,tile):
        return self.rotated

    def _prepare_baseline_components(self):
        pass

    def batch_quests(self,positions,turns,values):
        self.clusters=np.zeros(len(values),np.float32)
        self.plans=np.zeros(len(values),np.float32)
        self.trapped=np.zeros(len(values),np.float32)
        self.blocked=np.zeros(len(values),np.float32)
        self.strategic=np.zeros((len(values),3),np.float32)
        self.islands=np.zeros(len(values),np.float32)
        if self.hidden:
            # A visible marker is an opportunity, never a guaranteed payout.
            # Use only the distance to the nearest marker; don't count a second approach.
            for h in self.hidden:
                def dist(p):
                    x,y=p[0]-h[0],p[1]-h[1]
                    return max(abs(x),abs(y),abs(x+y))
                current=min(map(dist,self.state.board))
                for i,p in enumerate(positions):
                    if dist(p)<current:self.islands[i]=max(self.islands[i],1/dist(p))
        for i,(p,n) in enumerate(zip(positions,turns)):
            v=self.project.at(p,self.rotated[n])
            self.plans[i]=self.project.plan
            self.clusters[i]=self.project.cluster
            self.blocked[i]=self.project.blocked
            self.trapped[i]=self.project.trapped
            values[i,3:7]=v[:4]
            self.strategic[i]=v[4:]


def island_bonus(game):
    # Only bridge slots are candidates. An unconnected preview is not playable
    # board geometry and must not open new slots or fabricate quest rewards.
    b=game.frame[0]
    bonus=np.zeros(len(b[1]),np.float32)
    facing=defaultdict(list)
    for h,edges in game.islandEdges.items():
        for d,e in enumerate(edges):
            facing[add(h,d)].append(((d+3)%6,e))
    for i,(p,n) in enumerate(zip(b[3],b[4])):
        if p not in facing:continue
        matches=0
        for d,e in facing[p]:
            here=game.rotated[n].edges[d]
            if hard_mismatch(here,e):
                bonus[i]=-1e6
                break
            if edge_compatible(here,e):matches+=1
            else:bonus[i]-=3.
        else:
            bonus[i]+=matches
            if b[2][i,1]==0 and matches+b[2][i,0]==6:bonus[i]+=1.
    return bonus

def rank(game,fill,score,balanced=True):
    if getattr(game,'islandEdges',None):score=score+island_bonus(game)
    if getattr(game,'routes',0):
        a=game.frame[0][2].T
        score=score-game.routes*(game.trapped+a[6])
        # Prefer actual refunds over merely occupying a clean, isolated edge.
        clean=a[1]==0
        score+=.12*a[2]*clean+.4*(a[3]+a[4])*clean+.18*game.strategic[:,2]*clean
        score-=.22*(~clean)*(a[2:5].sum(0)==0)
    if game.project.reserve:score=game.project.reserve.adjust(game,score)
    if getattr(game,'branch',None) and game.branch.get('districts'):
        a=game.frame[0][2].T
        patient=np.clip((game.state.tiles-8)/16,0,1)
        score=score+game.clusters*(a[1]==0)-patient*1.25*(a[4]>0)*(a[1]>0)
        score+=.25*game.strategic[:,2]*(a[1]==0)
    return original_rank(game,fill,score,balanced=balanced)

def action(view,w):
    game=Game93.observe(view,ev.fill.rules)
    game.configure_room(w)
    out=baseline(game,ev.legacy,ev.policy,return_scores=True)
    if out is None:raise ValueError('No legal candidate')
    batch,scores,_=out
    a=batch[2].T
    gain,shared,seal=game.strategic.T
    score=(scores+w['progress']*gain+w['shared']*shared+w['seal']*seal
           -w['failure']*a[6]-w['damage']*(a[8]+(a[1]>0))+w['island']*game.islands)
    score-=w.get('room',0)*game.blocked
    b,i=rank(game,ev.fill,score,balanced=True)
    v=b[2][i]
    return dict(pos=list(b[3][i]),turn=int(b[4][i]),wrong=int(v[1]),
                predictedPerfect=int(v[2]),predictedJobs=int(v[3]+v[4]),
                predictedFailures=int(v[6]),alternatives=len(b[1]),island=float(game.islands[i]))
