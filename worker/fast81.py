"""Cache local coordinates; keep only live quests in the simulator's hot path."""
import numpy as np
from dll_simulator import quest_active,add
from v8_fast import Incremental

class Game(Incremental):
    def reset(self,seed=None):
        super().reset(seed)
        self.geometry={}
        self.past_failed=0

    def step(self,*args):
        reward,done,info=super().step(*args)
        s=self.state
        recent=s.failed
        self.past_failed+=recent
        s.failed=self.past_failed
        s.quests=[q for q in s.quests if quest_active(q)]
        return reward,done,info

    def neighborhood(self,slots):
        ids={p:i for i,p in enumerate(slots)}
        if self._added:
            self.geometry.pop(next(reversed(self.state.board)),None)
        rows=[]
        for p in slots:
            row=self.geometry.get(p)
            if row is None:
                near=tuple(add(p,d) for d in range(6))
                far=tuple(add(q,j) for d,q in enumerate(near) for j in (d-1,d,d+1))
                row=self.geometry[p]=near+far
            rows.append(row)
        coords=np.array([[ids.get(q,-1) for q in row] for row in rows])
        count=np.array([[self.counts.get(q,-1) for q in row[:6]] for row in rows])
        return coords[:,:6],count,coords[:,6:].reshape(-1,6,3)
