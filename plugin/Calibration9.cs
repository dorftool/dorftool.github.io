using System;
using System.Collections.Generic;
using System.Text;
using System.Reflection;
using UnityEngine;

namespace PerfectSlotOnly
{
    public partial class PerfectSlotOnlyBase
    {
        // Calibration does not feed observations, counters or seeds into the scorer.
        private static int frame9, epoch9, lastPlaced9=-1, lastSeed9;
        private static bool traceError9;
        private static Dictionary<Vector2Int,string> prior9 = new Dictionary<Vector2Int,string>();
        private static readonly FieldInfo generatorField9=typeof(TileStack).GetField("tileGenerator",
            BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic);

        private static void Reset9()
        {
            sent971.Clear();
            cached971.Clear();
            reserve971=null;
            epoch9++;
            lastPlaced9=-1;
            prior9.Clear();
            traceError9=false;
        }

        private static string Resources9(Dictionary<ElementType,int> data)
        {
            var values=new List<string>();
            if(data!=null)
                foreach(var e in data)
                    if(e.Key!=null) values.Add(JsonString(e.Key.name)+":"+e.Value);
            return "{"+string.Join(",",values)+"}";
        }

        private static string Task9(QuestTile tile)
        {
            var w=tile?.QuestWatcher;
            var q=w?.CurrentQuest;
            if(q==null) return "null";
            var conditions=new List<string>();
            for(int j=0;q.conditions!=null && j<q.conditions.Count;j++)
            {
                var c=w.GetConditionWatcher(j);
                var rule=c?.Condition ?? q.conditions[j];
                if(rule==null) continue;
                var type=c?.GroupType ?? rule.groupType;
                var el=c?.ElementType ?? rule.elementType;
                conditions.Add("{\"kind\":"+JsonString(rule.conditionType.ToString())+
                    ",\"comparison\":"+JsonString(rule.equalityComparer.ToString())+
                    ",\"terrain\":"+JsonString(type==null?null:type.id.ToString())+
                    ",\"element\":"+JsonString(el==null?null:el.name)+
                    ",\"current\":"+(c==null?"null":c.CurrentValue.ToString())+
                    ",\"target\":"+(c==null?"null":c.TargetValue.ToString())+"}");
            }
            var watched=new List<int>();
            if(tile.State==TileState.placed)
            {
                var groups=w.GetWatchedGroups();
                if(groups!=null) foreach(var g in groups) if(g!=null) watched.Add(g.Id);
            }
            return "{\"index\":"+w.CurrentQuestIndex+",\"status\":"+JsonString(w.CurrentFulfillmentStatus.ToString())+
                ",\"closing\":"+(HasClosingQuestFlag(w)?"true":"false")+
                ",\"directionsLocal\":["+string.Join(",",GetNewQuestWatchDirections(tile,q))+"]"+
                ",\"groups\":["+string.Join(",",watched)+"],\"conditions\":["+string.Join(",",conditions)+"]}";
        }

        private static string Tile9(Tile tile,Dictionary<int,string> groups,bool observation=false)
        {
            if(tile==null) return "null";
            var segments=new List<string>();
            if(tile.AllElementGroupSegments!=null)
            foreach(var s in tile.AllElementGroupSegments)
            {
                if(s==null || s.GroupType==null) continue;
                var g=groups==null && !(observation && tile.State==TileState.placed)?null:s.ElementGroup;
                if(g!=null && groups!=null && !groups.ContainsKey(g.Id))
                    groups[g.Id]="{\"id\":"+g.Id+",\"type\":"+JsonString(s.GroupType.id.ToString())+
                        ",\"open\":"+g.OpenEdges+",\"count\":"+(g.Segments?.Count ?? 0)+
                        ",\"elements\":"+Resources9(g.Elements)+"}";
                segments.Add("{\"type\":"+JsonString(s.GroupType.id.ToString())+
                    ",\"edges\":["+string.Join(",",s.GetEdges(Space.World))+"],\"group\":"+
                    (g==null?"null":g.Id.ToString())+",\"elements\":"+Resources9(s.Elements)+"}");
            }
            string task="null";
            if(tile is QuestTile qt)
            {
                try { task=Task9(qt); }
                catch(Exception) { task="{\"unavailable\":true}"; }
            }
            return (observation?"{":"{\"seed\":"+tile.Seed+",")+"\"rotation\":"+tile.RotationIndex+
                ",\"edges\":"+JsonString(DescribeTileEdges(tile))+
                ",\"segments\":["+string.Join(",",segments)+"],\"quest\":"+task+"}";
        }

        private static string Position9(Vector2Int p)
        {
            return "["+(p.y+(p.x>>1))+","+(-p.x)+"]";
        }

        // Shared only within one scoring pass. The worker never sees log-only seeds.
        private static Dictionary<Vector2Int,string> logCells93;
        private static Dictionary<int,string> logGroups93;
        private sealed class Static971
        {
            public Tile tile;
            public int rotation,seed;
            public int?[] ids;
            public string data;
        }
        private static Dictionary<Vector2Int,Static971> cached971=new Dictionary<Vector2Int,Static971>();
        private static Dictionary<Vector2Int,string> sent971=new Dictionary<Vector2Int,string>();
        private static string Cell971(Tile t,Dictionary<int,string> groups)
        {
            if(t is QuestTile || t.AllElementGroupSegments==null) return Tile9(t,groups,true);
            var pos=t.GridPos;
            Static971 c;
            bool reuse=cached971.TryGetValue(pos,out c) && ReferenceEquals(c.tile,t) &&
                c.seed==t.Seed && c.rotation==t.RotationIndex;
            int i=0;
            if(reuse) foreach(var seg in t.AllElementGroupSegments)
            {
                if(seg==null || seg.GroupType==null) continue;
                var g=seg.ElementGroup;
                if(i>=c.ids.Length || c.ids[i++]!=g?.Id) { reuse=false; break; }
                if(g!=null && groups!=null && !groups.ContainsKey(g.Id))
                    groups[g.Id]="{\"id\":"+g.Id+",\"type\":"+JsonString(seg.GroupType.id.ToString())+
                        ",\"open\":"+g.OpenEdges+",\"count\":"+(g.Segments?.Count ?? 0)+
                        ",\"elements\":"+Resources9(g.Elements)+"}";
            }
            if(reuse && i==c.ids.Length) return c.data;
            var ids=new List<int?>();
            foreach(var seg in t.AllElementGroupSegments)
                if(seg!=null && seg.GroupType!=null) ids.Add(seg.ElementGroup?.Id);
            cached971[pos]=c=new Static971 {tile=t,rotation=t.RotationIndex,seed=t.Seed,
                ids=ids.ToArray(),data=Tile9(t,groups,true)};
            return c.data;
        }
        private static string Observation93(BoardSnapshot board, Tile current, List<Tile> future, int depth)
        {
            var cells=new List<string>();
            bool compact=id5!=null && id5.StartsWith("93-panel971-");
            bool delta=compact && sent971.Count>0 && board.RealTiles.Count>=sent971.Count;
            var nextWire=new Dictionary<Vector2Int,string>();
            var hidden=new List<string>();
            var revealedEdges=new List<string>();
            bool capture=SessionLogWriter!=null &&
                (lastPlaced9!=GetCurrentPlacedTileCount() || lastSeed9!=current.Seed);
            var logged=capture?new Dictionary<Vector2Int,string>():null;
            var groups=capture?new Dictionary<int,string>():null;
            foreach(var pair in board.RealTiles)
            {
                var pos=Position9(pair.Key);
                if(pair.Value.IsUnknown)
                {
                    hidden.Add(pos);
                    // The hint can be registered before its preview mesh is shown.
                    var previewTile=pair.Value.Tile;
                    if(previewTile!=null && previewTile.gameObject.activeInHierarchy)
                        revealedEdges.Add("["+pos+","+JsonString(DescribeTileEdges(previewTile))+"]");
                }
                else
                {
                    var t=pair.Value.Tile;
                    string data=Cell971(t,groups);
                    nextWire[pair.Key]=data;
                    if(!delta || !sent971.TryGetValue(pair.Key,out string prior) || prior!=data)
                        cells.Add("["+pos+","+data+"]");
                    if(capture) logged[pair.Key]="{\"seed\":"+t.Seed+","+data.Substring(1);
                }
            }
            logCells93=logged;
            logGroups93=groups;
            var removedWire=new List<string>();
            foreach(var key in sent971.Keys)
                if(!nextWire.ContainsKey(key)) { if(delta) removedWire.Add(Position9(key)); cached971.Remove(key); }
            sent971=nextWire;
            var preview=new List<string>();
            for(int i=0;i<depth;i++) preview.Add(JsonString(DescribeTileEdges(future[i])));
            return "{\"delta\":"+(delta?"true":"false")+",\"count\":"+nextWire.Count+
                ",\"drop\":["+string.Join(",",removedWire)+"],\"board\":["+string.Join(",",cells)+"],\"hidden\":["+string.Join(",",hidden)+
                "],\"islandEdges\":["+string.Join(",",revealedEdges)+
                "],\"preview\":["+string.Join(",",preview)+"],\"current\":"+Tile9(current,null,true)+
                ",\"stack\":"+GetCurrentStackHeight()+",\"score\":"+GetCurrentScore()+"}";
        }

        private static string Generator9()
        {
            var gen=CachedTileStack==null?null:generatorField9?.GetValue(CachedTileStack) as TileGenerator;
            return gen==null?"null":"{\"seed\":"+gen.TileGenerationSeed+",\"step\":"+gen.TileGenerationStep+
                ",\"generated\":"+gen.GeneratedTileCount+",\"quest\":"+gen.GeneratedQuestCount+"}";
        }

        private static void Record9(World world,Tile current,RecommendationCandidate pick)
        {
            if(SessionLogWriter==null || world==null || current==null || !IsEnabled) return;
            try
            {
                int placed=GetCurrentPlacedTileCount();
                if(placed==lastPlaced9 && current.Seed==lastSeed9) return;
                if(lastPlaced9>=0 && placed!=lastPlaced9+1) Reset9();
                bool full=lastPlaced9<0 || placed%50==0;
                var next=new Dictionary<Vector2Int,string>();
                var groups=logGroups93??new Dictionary<int,string>();
                var changes=new List<string>();
                var removed=new List<string>();
                var hidden=new List<string>();
                foreach(var tile in world.GetAllPlacedTiles())
                {
                    if(tile==null || tile==current || tile.State!=TileState.placed ||
                       HiddenPreplacedTiles.Contains(tile)) continue;
                    var pos=tile.GridPos;
                    string data;
                    if(logCells93==null || !logCells93.TryGetValue(pos,out data))
                        data=Tile9(tile,groups);
                    next[pos]=data;
                    if(full || !prior9.TryGetValue(pos,out string old) || old!=data)
                        changes.Add("["+Position9(pos)+","+data+"]");
                }
                if(!full) foreach(var pos in prior9.Keys)
                    if(!next.ContainsKey(pos)) removed.Add(Position9(pos));
                foreach(var tile in HiddenPreplacedTiles)
                    if(tile!=null) hidden.Add(Position9(tile.GridPos));
                var previews=new List<string>();
                int stack=GetCurrentStackHeight();
                foreach(var tile in GetVisibleFutureTiles())
                {
                    if(previews.Count>=Math.Min(2,stack-1)) break;
                    previews.Add(JsonString(DescribeTileEdges(tile)));
                }
                var reward=CachedRewardSystem;
                if(reward==null) return;
                string decision=pick==null?"null":"{\"pos\":"+Position9(pick.Slot.GridPos)+
                    ",\"rotation\":"+pick.TargetRotation+",\"wrong\":"+pick.MismatchingEdges+
                    ",\"lost\":"+pick.LostPerfectTiles+",\"perfect\":"+pick.ProjectedPerfectTileRewards+
                    ",\"yield\":"+pick.ProjectedTileYield+",\"clean\":"+pick.CleanAlternatives+
                    ",\"bestClean\":"+pick.BestCleanYield+"}";
                WriteSessionEvent("v9_frame","\"schema\":1,\"epoch\":"+epoch9+",\"frame\":"+(++frame9)+
                    ",\"full\":"+(full?"true":"false")+",\"placed\":"+placed+",\"score\":"+reward.Score+
                    ",\"stack\":"+stack+",\"perfect\":"+reward.PerfectPlacementCount+
                    ",\"completed\":"+reward.QuestFulfilledCount+",\"failed\":"+reward.QuestFailedCount+
                    ",\"model\":"+JsonString(ModelId)+",\"generator\":"+Generator9()+
                    ",\"size\":"+next.Count+",\"changes\":["+string.Join(",",changes)+
                    "],\"removed\":["+string.Join(",",removed)+"],\"hidden\":["+string.Join(",",hidden)+
                    "],\"groups\":["+string.Join(",",groups.Values)+"],\"current\":"+Tile9(current,null)+
                    ",\"preview\":["+string.Join(",",previews)+"],\"decision\":"+decision);
                prior9=next;
                lastSeed9=current.Seed;
                lastPlaced9=placed;
            }
            catch(Exception ex)
            {
                if(!traceError9) WriteSessionEvent("v9_error","\"message\":"+JsonString(ex.Message));
                traceError9=true;
                lastPlaced9=-1;
            }
        }
    }
}
