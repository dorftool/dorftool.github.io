using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace PerfectSlotOnly
{
    public partial class PerfectSlotOnlyBase
    {
        private static SurvivalNetwork survival;
        private static Survival61Network survival61;
        private static bool used6;
        private static string status6="not_loaded";
        private static bool HasPolicy => V3 != null || survival != null;

        private static void Load6(string directory)
        {
            string path=Path.Combine(directory,"survival-v6.bin");
            used6=false;
            survival=null;
            survival61=null;
            status6="missing";
            if(!File.Exists(path)) return;
            try
            {
                survival=new SurvivalNetwork(path);
                status6="ready";
                Instance?.Logger.LogInfo($"V6 Survival {survival.Id}: {survival.Checks} checks passed");
                WriteSessionEvent("v6_loaded","\"id\":"+JsonString(survival.Id));
            }
            catch(Exception e)
            {
                survival=null;
                status6="rejected";
                Instance?.Logger.LogWarning("V6 rejected: "+e.Message);
            }
            string next=Path.Combine(directory,"survival-v61.bin");
            if(survival==null || !File.Exists(next)) return;
            try
            {
                survival61=new Survival61Network(next);
                Instance?.Logger.LogInfo($"V6.1 Refund {survival61.Id}: {survival61.Checks} checks passed");
                WriteSessionEvent("v61_loaded","\"id\":"+JsonString(survival61.Id));
            }
            catch(Exception e)
            {
                survival61=null;
                Instance?.Logger.LogWarning("V6.1 rejected, keeping V6: "+e.Message);
            }
        }

        private static int Requirement6(BoardSnapshot board, Vector2Int p,
                                        Dictionary<Vector2Int,int> codes)
        {
            if(codes.TryGetValue(p,out int code)) return code;
            for(int d=5;d>=0;d--)
            {
                code*=9;
                var n=OffsetV3(p,V3DQ[d],V3DR[d]);
                if(board.RealTiles.TryGetValue(n,out var t) && !t.IsUnknown)
                    code+=1+TerrainV3(DescribeEdgeForModel(t.Tile,(d+3)%6));
            }
            codes[p]=code;
            return code;
        }

        // V9.3 ranks the native rows from visible segments. It does not consume
        // the legacy yield/spoil estimates or the V6 network's scores.
        private static bool TryDirect94(List<RecommendationCandidate> candidates,Tile current,World world)
        {
            if(!SegmentMode || id5==null || world==null || candidates.Count==0) return false;
            try
            {
                var future=GetVisibleFutureTiles();
                int depth=Math.Min(2,Math.Max(0,GetCurrentStackHeight()-1));
                if(future.Count<depth) return false;
                var snapshot=new BoardSnapshot();
                foreach(var t in world.GetAllPlacedTiles())
                    if(t!=null && t!=current && t.State==TileState.placed)
                        snapshot.RealTiles[t.GridPos]=new VirtualTile {Tile=t,Position=t.GridPos,
                            IsUnknown=HiddenPreplacedTiles.Contains(t)};
                foreach(var t in HiddenPreplacedTiles)
                    if(t!=null && t!=current)
                        snapshot.RealTiles[t.GridPos]=new VirtualTile {Tile=t,Position=t.GridPos,IsUnknown=true};
                Score5(candidates,null,null,null,null,depth,Observation93(snapshot,current,future,depth));
                if(!used7) return false;
                foreach(var c in candidates)
                {
                    c.HasV3=true;
                    c.FutureTilesConsidered=depth;
                }
                used6=true;
                V3Fallback=false;
                status6="v93_direct";
                return true;
            }
            catch(Exception ex)
            {
                used7=false;
                Instance?.Logger.LogWarning("Direct scoring fallback: "+ex.Message);
                return false;
            }
        }

        private static bool TryScore6(List<RecommendationCandidate> candidates,Tile current,BoardSnapshot board,World world)
        {
            used6=false;
            if(survival==null) return false;
            if((board==null && survival61==null) || candidates.Count==0)
            {
                status6=board==null ? "incomplete_board" : "no_candidate";
                return false;
            }
            try
            {
                if(survival61!=null)
                {
                    // The frontier alone omits occupied cells inside a solid group.
                    board=new BoardSnapshot();
                    foreach(var t in world.GetAllPlacedTiles())
                    {
                        if(t==null || t==current || t.State!=TileState.placed) continue;
                        board.RealTiles[t.GridPos]=new VirtualTile { Tile=t, Position=t.GridPos,
                            IsUnknown=HiddenPreplacedTiles.Contains(t) };
                    }
                    foreach(var t in HiddenPreplacedTiles)
                        if(t!=null && t!=current)
                            board.RealTiles[t.GridPos]=new VirtualTile { Tile=t, Position=t.GridPos, IsUnknown=true };
                }
                var codes=new Dictionary<Vector2Int,int>();
                var clean=new Dictionary<Tile,bool>();
                var row=new int[67];
                var tile=new int[6];
                for(int d=0;d<6;d++) tile[d]=1+TerrainV3(DescribeEdgeForModel(current,d));
                row[0]=Math.Max(0,GetCurrentPlacedTileCount());
                row[1]=Math.Max(0,GetCurrentStackHeight());
                row[2]=CachedQuestManager!=null ? CachedQuestManager.ActiveQuestCount : CountActiveQuestWatchers();
                row[3]=current is QuestTile ? 1 : 0;
                var future=GetVisibleFutureTiles();
                int depth=Math.Min(Math.Max(0,row[1]-1),Math.Min(2,future.Count));
                for(int i=0;i<depth;i++)
                    for(int d=0;d<6;d++)
                        row[31+i*6+d]=1+TerrainV3(DescribeEdgeForModel(future[i],d));
                var scores=new float[candidates.Count];
                TileSlot last=null;
                for(int i=0;i<candidates.Count;i++)
                {
                    var c=candidates[i];
                    row[4]=c.MatchingEdges;
                    row[5]=c.MismatchingEdges;
                    row[6]=c.ProjectedPerfectTileRewards;
                    row[7]=c.QuestCompletions;
                    row[8]=c.FlagClosures;
                    row[9]=Math.Max(0,c.QuestProgress);
                    row[10]=c.QuestFailures;
                    row[11]=0;
                    if(c.Slot!=last)
                    {
                        last=c.Slot;
                        row[12]=0;
                        for(int d=0;d<6;d++)
                        {
                            var n=last.NeighborTiles[d];
                            row[13+d]=0;
                            row[19+d]=0;
                            row[43+d]=0;
                            if(n!=null && n!=current)
                            {
                                // Hidden tiles are occupied but supply no observed requirement.
                                if(HiddenPreplacedTiles.Contains(n)) row[19+d]=-1;
                                else
                                {
                                    row[13+d]=1+TerrainV3(DescribeEdgeForModel(n,(d+3)%6));
                                    if(survival61!=null)
                                    {
                                        if(!clean.TryGetValue(n,out bool eligible))
                                            clean[n]=eligible=CleanV3(n,current)>=0;
                                        row[43+d]=eligible?1:0;
                                        if(eligible)
                                            for(int k=0;k<3;k++)
                                            {
                                                int j=(d+5+k)%6;
                                                var h=OffsetV3(n.GridPos,V3DQ[j],V3DR[j]);
                                                row[49+3*d+k]=board.RealTiles.ContainsKey(h)?-1:Requirement6(board,h,codes);
                                            }
                                    }
                                }
                                continue;
                            }
                            var next=OffsetV3(last.GridPos,V3DQ[d],V3DR[d]);
                            row[19+d]=Requirement6(board,next,codes);
                            if(row[19+d]==0) row[12]++;
                        }
                    }
                    for(int d=0;d<6;d++)
                    {
                        int edge=(d+6-c.AdditionalRotation)%6;
                        row[25+d]=tile[edge];
                        var n=c.Slot.NeighborTiles[d];
                        if(c.MismatchingEdges==0 || n==null || n==current || HiddenPreplacedTiles.Contains(n)) continue;
                        if(EdgesMatch(current,edge,n,(d+3)%6,out bool unknown) || unknown) continue;
                        if(!clean.TryGetValue(n,out bool intact))
                            clean[n]=intact=CleanV3(n,current)>=0;
                        if(intact) row[11]++;
                    }
                    c.NewlySpoiledNeighbors=row[11];
                    scores[i]=survival61!=null ? survival61.Score(row) : survival.Score(row);
                    if(float.IsNaN(scores[i]) || float.IsInfinity(scores[i])) throw new InvalidDataException();
                }
                for(int i=0;i<candidates.Count;i++)
                {
                    var c=candidates[i];
                    c.HasV3=true;
                    c.V3Score=scores[i];
                    c.ImmediateScore=c.Score=(int)Math.Round(scores[i]*1000d);
                    c.FutureTilesConsidered=depth;
                }
                used6=true;
                V3Fallback=false;
                status6="ok";
                if(using7 && id5!=null && depth==Math.Min(2,Math.Max(0,row[1]-1)))
                {
                    try
                    {
                        var visible=new Dictionary<Vector2Int,float[]>();
                        foreach(var p in board.RealTiles)
                            if(!p.Value.IsUnknown) visible[p.Key]=TileV3(p.Value.Tile);
                        var action=new float[200];
                        for(int i=0;i<depth;i++) Array.Copy(TileV3(future[i]),0,action,80+60*i,60);
                        Score5(candidates,visible,StateV3(),TileV3(current),action,depth,
                            SegmentMode?Observation93(board,current,future,depth):null);
                        status6=(SegmentMode?"v93":Mode91==0?"v81":"v91")+(used7?"_ok":"_fallback");
                    }
                    catch(Exception error)
                    {
                        Instance?.Logger.LogWarning("V8.1 input fallback: "+error.Message);
                        status6="v81_input_fallback";
                    }
                }
                return true;
            }
            catch(Exception e)
            {
                if(status6!="error") Instance?.Logger.LogWarning("V6 turn fallback: "+e);
                status6="error";
                WriteSessionEvent("v6_fallback","\"reason\":"+JsonString(e.Message));
                return false;
            }
        }
    }
}
