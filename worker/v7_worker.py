"""Private stdin/stdout inference worker for PerfectSlotOnly."""
from pathlib import Path
import sys
import hashlib

ROOT = Path(__file__).resolve().parent
sys.path.insert(0,str(ROOT))
from dll_simulator import DllGame
from survival_v61 import environment
from train_radius3_fast import INDEX
from dorfromantik_env import Tile, Quest
from dll_simulator import GeneratedTile

T = tuple(INDEX)


def tile(data):
    edges, terrain, target, flags = data.split(',')
    i, f = int(terrain), int(flags)
    kind = T[i] if i else None
    if kind == 'Lake':
        kind = 'River'
    return Tile(tuple(T[int(e)] for e in edges),bool(i),kind,int(target),bool(f&2),bool(f&1))


def unpack(line, rules):
    fields = line.strip().split(';')
    g = DllGame(rules)
    s = g.state
    s.tiles,s.placed,s.score,s.completed,s.perfect,s.flags_closed,s.failed = map(int,fields[0].split(','))
    def draw(data):
        t = tile(data)
        return GeneratedTile(t,0,t.is_quest)
    s.current = draw(fields[1])
    s.future = tuple(map(draw,fields[2:4]))
    for row in fields[4:]:
        x,y,data = row.split(',',2)
        p = int(x),int(y)
        t = s.board[p] = tile(data)
        if t.is_quest:
            f = int(data.split(',')[-1])
            s.quests.append(Quest(p,t.quest_terrain,t.quest_target,t.quest_flag,
                                  bool(f&4),bool(f&8),bool(f&8),t.exact))
    return g
