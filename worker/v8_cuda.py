"""CUDA risk/pressure atlas. Shared read-only, no per-move CUDA synchronization."""
from pathlib import Path
import numpy as np


class Atlas:
    def __init__(self, path):
        def read(name):
            return [np.load(Path(path)/f'{name}{k}.npy',mmap_mode='r') for k in (0,1)]
        self.keys = read('map')
        self.values = read('risk')

    def at(self,g):
        k = int(g.state.placed<2)
        i = min(8,g.spawn_quest_count())
        data = np.asarray(self.values[k][i])
        keys = np.asarray(self.keys[k])
        pressure = data[min(60,max(4,g.state.tiles-1))-3]
        return lambda x:data[0,keys[x]],lambda x:pressure[keys[x]]
