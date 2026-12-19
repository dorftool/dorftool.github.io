"""Autonomous, uncapped V9.2 games using the original 9.1 decision functions."""
import argparse
import json
import time
from pathlib import Path
from types import SimpleNamespace
ev = SimpleNamespace()
from policy91 import Game,decide
from sim92 import Episode92,Rules92,ROOT,STATION
from dll_simulator import DllGame,GeneratedTile,Quest,Tile
from supply91 import sha,DEST


def terrain(name):
    return 'River' if name=='Water' else name


def adapter(view,rules,game_class=Game,reuse=None):
    """Match the worker wire protocol. No seeds, unearned flags or hidden objectives."""
    g=reuse if reuse is not None else DllGame(rules)
    s=g.state
    s.tiles,s.score=view['stack'],view['score']
    if reuse is None:
        s.board={p:Tile(t.edges) for p,t in view['board'].items()}
    else:
        s.quests=[]
        for p in view['board'].keys()-s.board.keys():
            s.board[p]=Tile(view['board'][p].edges)
            g.sync()
    s.placed=len(s.board)-1
    for pos,kind,target,exact,closing in view['jobs']:
        s.quests.append(Quest(pos,terrain(kind),target,closing,completed=closing,exact=exact))
    kind,target,exact=view['task'] or (None,0,False)
    t=Tile(view['current'].edges,bool(kind),terrain(kind),target,False,exact)
    s.current=GeneratedTile(t,0,t.is_quest)
    s.future=tuple(GeneratedTile(Tile(edges),0,False) for edges in view['preview'])
    return game_class.snapshot(g) if reuse is None else g
