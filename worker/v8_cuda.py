"""CUDA risk/pressure atlas. Shared read-only, no per-move CUDA synchronization."""
from pathlib import Path
import numpy as np


def build(root, fill, device='cuda'):
    import torch
    root = Path(root)
    root.mkdir(exist_ok=True,parents=True)
    for k in (0,1):
        table = fill.table[2*k:2*k+2]
        _, ids, rev = np.unique(table.T.copy().view(np.uint64).reshape(-1),
                                return_index=True,return_inverse=True)
        assert len(ids)<65536
        np.save(root/f'map{k}.npy',rev.astype(np.uint16))
        rates = [fill.rules.quest_chance(i) for i in range(9)]
        assert all(fill.rules.quest_chance(i)==rates[-1] for i in range(9,100))
        # Match the simulator's float32 mixture before float64 powers.
        p = np.stack([(1-r)*table[0,ids]+r*table[1,ids] for r in rates])
        q = 1.-torch.as_tensor(p,device=device,dtype=torch.float64)
        powers = torch.arange(4,61,dtype=torch.float64,device=device)
        pressure = q[:,None,:]**powers[None,:,None]
        risk = .45*q**30+.35*q**100+.20*q**300
        result = torch.cat((risk[:,None,:],pressure),1).cpu().numpy()
        # Check all entries and reconcile libm vs CUDA rounding at near ties.
        h = 1.-p.astype(np.float64)
        expected = np.concatenate(((.45*h**30+.35*h**100+.20*h**300)[:,None,:],
                                   h[:,None,:]**np.arange(4,61)[None,:,None]),1)
        error = np.abs(result-expected)
        if not np.isfinite(error).all() or error.max()>1e-13:
            raise ValueError('Bad risk atlas')
        fix = error>0
        result[fix] = expected[fix]
        np.save(root/f'risk{k}.npy',result)
        print('atlas',device,k,len(ids),result.size,'max_error',error.max(),'rounded',fix.sum(),flush=True)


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
