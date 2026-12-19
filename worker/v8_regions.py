"""One immutable connectivity index per turn. Actual steps still use DllGame._project."""
from collections import defaultdict
import math
import numpy as np
from dll_simulator import DllGame, element_count, quest_active, add, WATER, STATION, TRACK


class FastGame(DllGame):
    def batch_quests(self, positions, turns, values):
        self.strategic = np.zeros((len(values), 3), np.float32)
        board = self.state.board
        tile = self.state.current.tile
        rotations = self._rotations(tile)
        touched = defaultdict(lambda: defaultdict(list))
        index = {}
        def region(p, terrain):
            key = p, terrain
            if key not in index:
                group, ends = self._baseline_components.get(key) or self._component(board, p, terrain)
                data = (sum(element_count(board[x], terrain) for x in group), ends)
                for x in group:
                    index[x, terrain] = data
            return index[key]

        for q in self.state.quests:
            if quest_active(q):
                group = region(q.anchor, q.terrain)
                for pos in group[1]:
                    touched[pos][q.terrain].append((q, group))
        options = {}
        for i, (p, turn) in enumerate(zip(positions, turns)):
            jobs = touched.get(p)
            if tile.is_quest:
                jobs = dict(jobs or {})
                jobs.setdefault(tile.quest_terrain, ())
            if not jobs:
                continue
            progress = won = flags = failed = 0
            gain = stack = seal = 0.
            for terrain, tasks in jobs.items():
                key = terrain, turn
                if key not in options:
                    allow = WATER | {STATION} if terrain in WATER else (
                        {TRACK, STATION} if terrain == TRACK else {terrain})
                    options[key] = allow, [d for d,e in enumerate(rotations[turn].edges) if e in allow]
                allow, directions = options[key]
                count = element_count(tile, terrain)
                merged = set()
                opened = False
                for d in directions:
                    at = add(p,d)
                    other = board.get(at)
                    if other is None:
                        opened = True
                    elif other.edges[(d+3)%6] in allow:
                        part = region(at, terrain)
                        if id(part) not in merged:
                            merged.add(id(part))
                            count += part[0]
                            opened |= len(part[1]) > 1
                for q, group in tasks:
                    joined = id(group) in merged
                    size = count if joined else group[0]
                    free = opened if joined else len(group[1]) > 1
                    complete = q.completed
                    if not complete:
                        if not (q.exact and size > q.target):
                            gain += max(0,min(size,q.target)-group[0])/max(1,q.target-group[0])
                            if joined:
                                stack += 1
                        progress += max(0, min(size,q.target)-group[0])
                        if q.exact and size > q.target:
                            failed += 1
                        elif size >= q.target:
                            won += 1
                            complete = True
                        elif not free:
                            failed += 1
                    flags += int(complete and q.flag and not free)
                    if q.completed and q.flag:
                        # Payable flags: value steps toward closure, penalize extending the region.
                        old = len(group[1])
                        if not joined:
                            seal += 1/max(1,old-1)-1/old
                        else:
                            ends = set()
                            for d in directions:
                                at = add(p,d)
                                if at not in board:
                                    ends.add(at)
                                elif board[at].edges[(d+3)%6] in allow:
                                    ends.update(region(at, terrain)[1])
                            seal += 1/max(1,len(ends-{p}))-1/old
                if tile.is_quest and tile.quest_terrain == terrain:
                    progress += min(count,tile.quest_target)
                    if tile.exact and count > tile.quest_target:
                        failed += 1
                    elif count >= tile.quest_target:
                        won += 1
                        flags += int(tile.quest_flag and not opened)
                    elif not opened:
                        failed += 1
            values[i,3:7] = won, flags, math.log1p(progress), failed
            self.strategic[i] = gain, max(0,stack-1), seal
