"""Read-only V9 trace decoder. Frozen, pre-action observations; never policy inputs."""
import argparse
import json
from collections import Counter, defaultdict
from pathlib import Path
from dorfromantik_env import add, edge_compatible, rotate_edges

def records(path):
    with Path(path).open(encoding='utf-8-sig') as src:
        for n,line in enumerate(src,1):
            try: yield json.loads(line)
            except ValueError:
                if line.endswith('\n'):raise ValueError(f'Invalid log line {n}')
                return  # active writer

def raw_trace(rows):
    board=None
    previous=None
    events=[]
    epoch=None
    for row in rows:
        kind=row['event']
        if kind in ('native_loading_started','game_reset','session_start','v9_error'):
            board=previous=None
        if kind=='v9_frame':
            if row['schema']!=1:raise ValueError('Unknown schema')
            if (previous and row['full'] and row['epoch']!=epoch and
                previous['placed']==row['placed']+1 and
                previous.get('generator',{}).get('seed') is not None and
                previous['generator']['seed']==row.get('generator',{}).get('seed') and
                row['size']==previous['size']):
                # Undo can reset the counters before the old tile is removed.
                # Apply its deltas but do not train on the transitional board.
                row=dict(row,unstable=True)
            if previous and (epoch!=row['epoch'] or previous['frame']+1!=row['frame'] or
                             previous['placed']+1!=row['placed']):
                previous=board=None
            if row['full']:board={}
            if board is None:continue
            board=board.copy()
            for p in row['removed']:del board[tuple(p)]
            for p,t in row['changes']:board[tuple(p)]=t
            if len(board)!=row['size'] or any(tuple(h) in board for h in row['hidden']):
                raise ValueError('Board mismatch at frame '+str(row['frame']))
            if previous is not None:yield previous,events,row
            previous=dict(row,board=board)
            events=[]
            epoch=row['epoch']
        elif previous is not None:
            if kind=='game_over':
                if row['placedTiles']==previous['placed']+1:
                    yield previous,events,dict(placed=row['placedTiles'],score=row['score'],
                        stack=row['stackHeight'],perfect=row['perfectPlacements'],
                        completed=row['questsFulfilled'],failed=row['questsFailed'],terminal=True)
                previous=board=None
            elif kind in ('placement_score','auto_place','quest_status'):events.append(row)
    if previous is not None:yield previous,events,None

def _paired(rows):
    # Unity animates quest payouts one tile at a time. Reassign only an exact
    # deficit observed before the very next move, never invent a pending payout.
    pending=None
    for frame,events,end in raw_trace(rows):
        if pending:
            prev,actions,prior_end=pending
            if (frame.get('unstable') and prior_end and not prior_end.get('terminal')
                and prior_end['frame']+1==frame['frame'] and
                (prev.get('generator') or {}).get('seed')==frame['generator']['seed'] and
                all(prev[k]==frame[k] for k in ('placed','score','stack','perfect','completed','failed'))
                and prev['current']['seed']==frame['current']['seed']
                and all(frame['board'].get(p,{}).get('seed')==t['seed'] for p,t in prev['board'].items())):
                # Restore the last verified board before the undone action.
                # Keep the retry's rotation and event ids, not a stale recommendation.
                restored=dict(frame,board=prev['board'],groups=prev['groups'],size=prev['size'],
                              hidden=prev['hidden'],decision=None,restored=True,unstable=False,
                              full=True,changes=[[list(p),t] for p,t in prev['board'].items()],removed=[])
                pending=restored,events,end
                continue
            if (prior_end is not None and not prior_end.get('terminal') and
                prior_end['frame']==frame['frame'] and prev['epoch']==frame['epoch']):
                moves=[x for x in events if x['event']=='placement_score']
                earned=frame['perfect']-prev['perfect']+5*(frame['completed']-prev['completed'])
                owed=earned-(1+frame['stack']-prev.get('settled',prev['stack']))
                if 0<owed<=earned and len(moves)==1:
                    move=moves[0]
                    # Placement callback includes this new move's perfect payouts.
                    expected=frame['stack']+owed
                    before=move['stackHeight']-(move['perfectPlacements']-frame['perfect'])
                    if (before==expected and move['scoreBefore']==frame['score'] and
                        move['v9Frame']==frame['frame'] and move['v9Epoch']==frame['epoch'] and
                        move['placedTiles']==frame['placed']+1 and move['tileSeed']==frame['current']['seed']):
                        frame=dict(frame,settled=expected)
                        prior_end=dict(prior_end,settled=expected)
            yield prev,actions,prior_end
        pending=None if frame.get('unstable') else (frame,events,end)
    if pending:yield pending

def trace(rows):
    # A quest can still be paying out after an intervening perfect move.
    # Only bridge one neutral interval with uninterrupted, verified callbacks.
    from collections import deque
    buf=deque()
    for step in _paired(rows):
        buf.append(step)
        if len(buf)<3:continue
        (a,ea,b1),(b,eb,c1),(c,ec,d)=buf
        if (b1 and c1 and not b1.get('terminal') and not c1.get('terminal')
            and a['epoch']==b['epoch']==c['epoch'] and b1['frame']==b['frame'] and c1['frame']==c['frame']
            and b['completed']>a['completed'] and c['completed']==b['completed']
            and 'settled' not in b and 'settled' not in c):
            owed=a.get('settled',a['stack'])-1+b['perfect']-a['perfect']+5*(b['completed']-a['completed'])-b['stack']
            def verified(f,events,offset):
                moves=[x for x in events if x['event']=='placement_score']
                if len(moves)!=1:return False
                m=moves[0]
                return (m['v9Frame']==f['frame'] and m['v9Epoch']==f['epoch'] and
                    m['placedTiles']==f['placed']+1 and m['tileSeed']==f['current']['seed'] and
                    m['scoreBefore']==f['score'] and
                    m['stackHeight']==f['stack']+offset+m['perfectPlacements']-f['perfect'])
            if (0<owed<=5*(b['completed']-a['completed']) and
                c['stack']==b['stack']-1+c['perfect']-b['perfect'] and
                verified(b,eb,0) and verified(c,ec,owed)):
                buf[0]=a,ea,dict(b1,settled=b['stack']+owed)
                buf[1]=dict(b,settled=b['stack']+owed),eb,dict(c1,settled=c['stack']+owed)
                buf[2]=dict(c,settled=c['stack']+owed,carried=True),ec,d
        yield buf.popleft()
    yield from buf

def snapshot(frame):
    return dict(frame,board=[[list(p),t] for p,t in frame['board'].items()])

def graph(board):
    # Nodes are actual segments, not tiles. Independent verification against
    # engine group IDs, never merge isolated segments just because types match.
    ports=defaultdict(list)
    nodes={}
    for p,tile in board.items():
        for j,seg in enumerate(tile['segments']):
            key=p,j
            nodes[key]=seg
            for d in seg['edges']:
                ports[p,d,seg['type']].append(key)
    seen=set()
    for key in nodes:
        if key in seen:continue
        todo=[key]
        group=[]
        while todo:
            node=todo.pop()
            if node in seen:continue
            seen.add(node)
            group.append(node)
            p,j=node
            s=nodes[node]
            for d in s['edges']:
                todo.extend(ports.get((add(p,d),(d+3)%6,s['type']),()))
        yield group

def compare_groups(frame):
    board=frame['board']
    parts=defaultdict(set)
    stats=Counter()
    for j,component in enumerate(graph(board)):
        ids={board[p]['segments'][k]['group'] for p,k in component}-{None}
        if len(ids)>1:stats['overmerged']+=1
        for gid in ids:parts[gid].add(j)
    stats['split']=sum(len(x)>1 for x in parts.values())
    totals=defaultdict(Counter)
    segments=Counter()
    for tile in board.values():
        for seg in tile['segments']:
            if seg['group'] is not None:
                totals[seg['group']].update(seg['elements'])
                segments[seg['group']]+=1
    for group in frame['groups']:
        stats['groups']+=1
        if Counter(group['elements'])!=totals[group['id']]:stats['resource_diff']+=1
    for tile in board.values():
        q=tile.get('quest') or {}
        if q.get('status')!='Changed' or q.get('closing') or not q.get('groups'):continue
        ids=set(q['groups'])
        for c in q['conditions']:
            if c['kind']=='CountElements':
                value=sum(totals[k][c['element']] for k in ids)
            elif c['kind']=='CountSegments':
                value=sum(segments[k] for k in ids)
            else:continue
            stats['quest_checks']+=1
            if value!=c['current']:stats['quest_diff']+=1
    return stats

def observed(frame,events,end):
    placed=[x for x in events if x['event']=='placement_score']
    if end is None or len(placed)!=1:return None
    event=placed[0]
    tile=frame['current']
    if (event['placedTiles']!=end['placed'] or tile['seed']!=event['tileSeed']
        or event['v9Frame']!=frame['frame'] or event['v9Epoch']!=frame['epoch']
        or min(frame['stack'],end['stack'])<0):return None
    p=(event['y']+(event['x']>>1),-event['x'])
    board=frame['board']
    if p in board:return None
    delta=event['rotation']-tile['rotation']
    edges=rotate_edges(tile['edges'].split('|'),delta)
    def fit(x,j,edge):
        y=add(x,j)
        return y in board and edge_compatible(edge,board[y]['edges'].split('|')[(j+3)%6])
    matched=[j for j,e in enumerate(edges) if fit(p,j,e)]
    perfect=int(len(matched)==6)
    for d in matched:
        q=add(p,d)
        if all(j==(d+3)%6 or fit(q,j,e) for j,e in enumerate(board[q]['edges'].split('|'))):
            perfect+=1
    return dict(frame=frame['frame'],placed=end['placed'],pos=p,rotation=event['rotation'],
                score=end['score']-frame['score'],rawRefund=1+end['stack']-frame['stack'],
                refund=1+end.get('settled',end['stack'])-frame.get('settled',frame['stack']),
                perfect=end['perfect']-frame['perfect'],completed=end['completed']-frame['completed'],
                failed=end['failed']-frame['failed'],predictedPerfect=perfect,
                matched=len(matched),terminal=end.get('terminal',False))

def report(rows):
    stats=Counter()
    examples=[]
    for frame,events,end in trace(rows):
        stats['frames']+=1
        if frame.get('restored'):stats['restored']+=1
        stats['stations']+=int('Station' in frame['current']['edges'].split('|'))
        stats.update(compare_groups(frame))
        if 'settled' in frame and not frame.get('carried'):stats['deferred_tiles']+=frame['settled']-frame['stack']
        result=observed(frame,events,end)
        if result is None:
            stats['unpaired']+=1
            continue
        stats['paired']+=1
        stats['terminal']+=int(result['terminal'])
        stats['perfect']+=result['perfect']
        stats['refund']+=result['refund']
        stats['score']+=result['score']
        stats['completed']+=result['completed']
        stats['failed']+=result['failed']
        # Detect unexplained earnings (including closures/special rewards).
        base=10*result['matched']+60*result['perfect']+100*result['completed']
        stats['score_diff']+=int(result['score']!=base)
        stats['refund_diff']+=int(result['refund']!=result['perfect']+5*result['completed'])
        if result['predictedPerfect']!=result['perfect']:
            stats['perfect_diff']+=1
            if len(examples)<10:examples.append(result)
        if (result['refund']-result['perfect'])%5:stats['reward_residual']+=1
    return dict(metrics=stats,examples=examples)

if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('log',type=Path)
    p.add_argument('--frame',type=int)
    p.add_argument('--steps',action='store_true')
    args=p.parse_args()
    if args.frame is not None or args.steps:
        found=False
        for f,events,end in trace(records(args.log)):
            if args.frame is not None and args.frame!=f['frame']:continue
            found=True
            step=observed(f,events,end)
            print(json.dumps(dict(state=snapshot(f),events=events,outcome=step) if args.frame is not None else step))
        if not found:raise SystemExit('No matching V9 frame')
    else:
        data=report(records(args.log))
        if not data['metrics']['frames']:raise SystemExit('No V9 frames: use V9.0 or later with G enabled')
        print(json.dumps(data,indent=2))
