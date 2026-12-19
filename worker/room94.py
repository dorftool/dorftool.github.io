"""Visible space after occupying p. Capacity is optimistic, not a draw forecast."""
import json
from functools import lru_cache
from sim92 import ROOT,add,amount,shape


@lru_cache(None)
def amounts(kind):
    counts=json.loads((ROOT/'resources932.json').read_bytes())['counts']
    labels={'River','Lake'} if kind=='Water' else {kind}
    values={n for k,n in counts.items() if k.split(':')[0] in labels}
    for parts in json.loads((ROOT/'rules92.json').read_bytes())['prefabs'].values():
        for label,dirs,n in parts:
            if label in labels:
                key=label+':'+''.join(map(str,shape(dirs)))
                values.add(n or counts.get(key) or amount(kind,dirs))
    return tuple(sorted(values-{0}))


class Room:
    def __init__(self,projection,hidden):
        self.view=projection
        self.wall=set(projection.board).union(hidden)
        self.rows={}
        self.cache={}
        for x,y in self.wall:
            lo,hi=self.rows.get(y,(x,x))
            self.rows[y]=min(x,lo),max(x,hi)

    def component(self,p,start):
        # None means a certified unobstructed ray to infinity.
        cache=self.cache.setdefault(p,{})
        if start in cache:return cache[start]
        seen={start}
        todo=[start]
        while todo:
            x,y=q=todo.pop()
            lo,hi=self.rows.get(y,(x+1,x-1))
            if y==p[1]:lo,hi=min(p[0],lo),max(p[0],hi)
            if x<lo or x>hi:
                result=None
                break
            for d in range(6):
                r=add(q,d)
                if r==p or r in seen or r in self.wall:continue
                if r in cache:
                    # A closed component is always cached in full.
                    assert cache[r] is None
                    result=None
                    break
                seen.add(r)
                todo.append(r)
            else:continue
            break
        else:result=frozenset(seen)
        cache.update(dict.fromkeys(seen,result))
        return result

    def possible(self,p,ends,links,kind,need,exact):
        cells=set()
        for q in ends:
            if q in cells or q in self.wall:continue
            area=self.component(p,q)
            if area is None:return True
            cells.update(area)
        if not cells:return False
        values=amounts(kind)
        if not values:return True
        # Joining a separate visible segment may bring resources or reopen
        # the region. Never pool unrelated segments on the same tile.
        adjacent=set()
        for cell in cells:
            for d in range(6):
                k=self.view.ports.get((cell,d,kind))
                if k is not None and k not in links:adjacent.add(k)
        sizes=[]
        for k in adjacent:
            group=self.view.groups[k]
            if exact and group.size+values[0]>need:continue
            if group.open-self.wall-cells-{p}:return True
            sizes.append(group.size)
        if len(cells)*values[-1]+sum(sizes)<need:return False
        if not exact:return True
        # A bridge needs at least one new tile. Each cell is usable once.
        if need<values[0]:return False
        mask=(1<<(need+1))-1
        sums=0
        for _ in range(min(len(cells),need//values[0])):
            prior=sums|1
            for n in values:sums|=(prior<<n)&mask
            if sums>>need:return True
        for n in sizes:sums|=(sums<<n)&mask
        return bool(sums>>need)
