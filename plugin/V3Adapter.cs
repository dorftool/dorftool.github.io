using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace PerfectSlotOnly
{
    public partial class PerfectSlotOnlyBase
    {
        private static V3Network V3;
        private static bool V3Fallback;
        private static void LoadV3(string directory)
        {
            Load6(directory);
            if(survival61!=null) Start5(directory,true);
            V3 = null;
            try
            {
                string path = Path.Combine(directory, "radius3-v41.bin");
                if(!File.Exists(path)) path = Path.Combine(directory, "radius3-v4.bin");
                if(File.Exists(path))
                {
                    try
                    {
                        var net = new V3Network(path);
                        if(!net.IsV4) throw new InvalidDataException("Expected V4");
                        V3 = net;
                        if(survival==null) Start5(directory);
                        Instance?.Logger.LogInfo($"{V3.Generation} {V3.Id}: {V3.Checks} reference scores verified.");
                        WriteSessionEvent("v4_loaded", "\"id\":" + JsonString(V3.Id));
                        return;
                    }
                    catch(Exception ex)
                    {
                        Instance?.Logger.LogWarning("V4 rejected: " + ex.Message);
                    }
                }
                path = Path.Combine(directory, "radius3-v3.bin");
                if (!File.Exists(path)) return;
                V3 = new V3Network(path);
                Instance?.Logger.LogInfo($"V3 {V3.Id}: {V3.Checks} reference scores verified.");
                WriteSessionEvent("v3_loaded", $"\"id\":{JsonString(V3.Id)},\"checks\":{V3.Checks}");
            }
            catch (Exception e)
            {
                Instance?.Logger.LogWarning("V3 unavailable; using legacy policy: " + e.Message);
            }
        }

        // Axial (q, r) = (y + floor(x / 2), -x). Arithmetic right shift
        // preserves floor division for negative odd columns too.
        private static Vector2Int OffsetV3(Vector2Int p, int q, int r)
        {
            int x = p.x - r;
            return new Vector2Int(x, p.y + (p.x >> 1) + q - (x >> 1));
        }

        private static readonly int[] V3DQ = { 1, 1, 0, -1, -1, 0 };
        private static readonly int[] V3DR = { 0, -1, -1, 0, 1, 1 };
        private static readonly List<Vector2Int> V3Offsets = MakeV3Offsets();
        private static List<Vector2Int> MakeV3Offsets()
        {
            var offsets = new List<Vector2Int>();
            for (int ring = 1; ring <= 3; ring++)
                for (int q = -ring; q <= ring; q++)
                    for (int r = -ring; r <= ring; r++)
                        if (Math.Max(Math.Max(Math.Abs(q), Math.Abs(r)), Math.Abs(q + r)) == ring)
                            offsets.Add(new Vector2Int(q, r));
            return offsets;
        }

        private static int TerrainV3(string name)
        {
            switch (name)
            {
                case "Forest": return 1;
                case "Village": return 2;
                case "Agriculture": return 3;
                case "Water": case "River": return 4;
                case "Lake": return 5;
                case "TrainTracks": return 6;
                case "Station": return 7;
                default: return 0;
            }
        }

        private static float LogV3(int v) { return (float)Math.Log(1d + Math.Max(0, v)); }

        private static float[] TileV3(Tile tile)
        {
            var v = new float[60];
            for (int d = 0; d < 6; d++)
                v[d * 8 + TerrainV3(DescribeEdgeForModel(tile, d))] = 1;
            var watcher = (tile as QuestTile)?.QuestWatcher;
            if (watcher == null) return v;
            v[48] = 1;
            try
            {
                bool closing = HasClosingQuestFlag(watcher);
                bool resolved = ExecutedQuestIndices.TryGetValue(watcher, out int index) &&
                                index == watcher.CurrentQuestIndex;
                bool failed = watcher.CurrentFulfillmentStatus == FulfillmentStatus.Unfulfillable;
                v[50] = closing || FlaggedQuestIndices.ContainsKey(watcher) ? 1 : 0;
                v[52] = closing || (resolved && !failed) ? 1 : 0;
                v[53] = failed || (v[50] == 1 && !closing && resolved) ? 1 : 0;
                if (watcher.CurrentQuest?.conditions?.Count > 0)
                {
                    var c = watcher.GetConditionWatcher(0);
                    var condition = c?.Condition ?? watcher.CurrentQuest.conditions[0];
                    var type = c?.GroupType ?? condition?.groupType;
                    int terrain = type == null ? 0 : TerrainV3(type.id.ToString());
                    if (terrain > 0 && terrain <= 6) v[53 + terrain] = 1;
                    v[49] = condition?.equalityComparer == EqualityComparison.Exactly ? 1 : 0;
                    v[51] = LogV3(c?.TargetValue ?? 0) / 6f;
                }
            }
            catch (Exception)
            {
                // A visible stack tile can lack a condition watcher until it reaches the top.
                // Keep its visible edges; do not infer hidden conditions or flag probabilities.
            }
            return v;
        }

        private static float[] StateV3()
        {
            int placed = GetCurrentPlacedTileCount();
            int closed = 0;
            foreach (int count in ClosedFlagsByType.Values) closed += count;
            int active = 0, exact = 0, flags = 0, openings = 0, narrow = 0;
            foreach (var w in CurrentQuestWatchers)
            {
                if (w == null || w.QuestTile == null || w.QuestTile.State != TileState.placed ||
                    HiddenPreplacedTiles.Contains(w.QuestTile)) continue;
                bool closing = HasClosingQuestFlag(w);
                if (!closing && (!w.Watching || w.CurrentFulfillmentStatus == FulfillmentStatus.Unfulfillable ||
                    (ExecutedQuestIndices.TryGetValue(w, out int index) && index == w.CurrentQuestIndex))) continue;
                active++;
                if (closing) flags++;
                if (w.CurrentQuest?.conditions?.Count > 0 &&
                    w.CurrentQuest.conditions[0]?.equalityComparer == EqualityComparison.Exactly) exact++;
                try
                {
                    int n = 0;
                    var groups = w.GetWatchedGroups();
                    if (groups == null) continue;
                    foreach (var g in new HashSet<ElementGroup>(groups))
                        if (g != null) n += Math.Max(0, g.OpenEdges);
                    openings += n;
                    if (n <= 1) narrow++;
                }
                catch (Exception) { /* Group transitions may be in flight. */ }
            }
            var reward = CachedRewardSystem;
            return new float[] { Math.Max(0, GetCurrentStackHeight()) / 40f, placed / 200f,
                (reward?.Score ?? 0) / 10000f, (reward?.QuestFulfilledCount ?? 0) / 20f,
                (reward?.PerfectPlacementCount ?? 0) / (float)Math.Max(1, placed), closed / 5f,
                (reward?.QuestFailedCount ?? 0) / 10f, active / 10f, exact / 5f,
                flags / 5f, openings / 40f, narrow / 5f };
        }

        private static int CleanV3(Tile tile, Tile preview)
        {
            int count = 0;
            var neighbors = tile.NeighborTiles;
            if (neighbors == null) return 0;
            for (int d = 0; d < 6; d++)
            {
                var other = neighbors[d];
                if (other == null || other == preview || other.State != TileState.placed ||
                    HiddenPreplacedTiles.Contains(other)) continue;
                if (!EdgesMatch(tile, d, other, (d + 3) % 6, out bool unknown) || unknown) return -1;
                count++;
            }
            return count;
        }

        private static bool TryScoreV3(List<RecommendationCandidate> candidates, Tile current, World world)
        {
            if (V3 == null || candidates.Count == 0) return false;
            try
            {
                var state = StateV3();
                var board = new Dictionary<Vector2Int, float[]>();
                var clean = new Dictionary<Vector2Int, int>();
                foreach (var t in world.GetAllPlacedTiles())
                {
                    if (t == null || t == current || t.State != TileState.placed ||
                        HiddenPreplacedTiles.Contains(t)) continue;
                    board[t.GridPos] = TileV3(t);
                }
                var action = new float[200];
                var tile = TileV3(current);
                var future = GetVisibleFutureTiles();
                int depth = Math.Min(2, future.Count);
                for (int i = 0; i < depth; i++)
                    Array.Copy(TileV3(future[i]), 0, action, 80 + 60 * i, 60);
                Score5(candidates,board,state,tile,action,depth);
                if (!used5)
                {
                V3.SetState(state);
                if(V3.Is41)
                {
                    foreach(var pos in CachedRuntimeTileSlots.Keys)
                    {
                        int code=0;
                        for(int d=5;d>=0;d--)
                        {
                            code*=9;
                            float[] cellEdges;
                            if(!board.TryGetValue(OffsetV3(pos,V3DQ[d],V3DR[d]),out cellEdges)) continue;
                            int edge=8*((d+3)%6);
                            for(int t=0;t<8;t++) if(cellEdges[edge+t]!=0) { code+=t+1; break; }
                        }
                        if(code!=0) V3.AddHole(code);
                    }
                }
                var geometry = new float[2160];
                action[14] = state[0];
                action[15] = state[7];
                Array.Copy(tile, 48, action, 16, 4);
                Array.Copy(tile, 48, action, 68, 12);
                TileSlot previous = null;
                int newSlots = 0;
                foreach (var c in candidates)
                {
                    if (previous != c.Slot)
                    {
                        previous = c.Slot;
                        var pos = c.Slot.GridPos;
                        Array.Clear(geometry, 0, geometry.Length);
                        int block = 0;
                        foreach (var delta in V3Offsets)
                        {
                            if (board.TryGetValue(OffsetV3(pos, delta.x, delta.y), out var cell))
                                Array.Copy(cell, 0, geometry, block, 60);
                            block += 60;
                        }
                        V3.SetSlot(geometry);
                        newSlots = 0;
                        for (int d = 0; d < 6; d++)
                        {
                            var n = OffsetV3(pos, V3DQ[d], V3DR[d]);
                            if (c.Slot.NeighborTiles[d] == null && !board.ContainsKey(n) &&
                                !CachedRuntimeTileSlots.ContainsKey(n)) newSlots++;
                        }
                    }
                    Array.Clear(action, 0, 14);
                    action[0] = c.MatchingEdges;
                    action[1] = c.MismatchingEdges;
                    action[2] = c.ProjectedPerfectTileRewards;
                    action[3] = c.QuestCompletions;
                    action[4] = c.FlagClosures;
                    action[5] = LogV3(c.QuestProgress);
                    action[6] = c.QuestFailures;
                    action[9] = c.MismatchingEdges == 0 ? 1 : 0;
                    action[11] = newSlots;
                    for (int d = 0; d < 6; d++)
                    {
                        int edge = (d - c.AdditionalRotation + 6) % 6;
                        Array.Copy(tile, 8 * edge, action, 20 + 8 * d, 8);
                        var n = c.Slot.NeighborTiles[d];
                        if (n == null || HiddenPreplacedTiles.Contains(n)) continue;
                        if (!clean.TryGetValue(n.GridPos, out int prior))
                            clean[n.GridPos] = prior = CleanV3(n, current);
                        int opposite = (d + 3) % 6;
                        bool match = EdgesMatch(current, edge, n, opposite, out bool unknown);
                        if (unknown) continue;
                        if (prior >= 0) action[match ? 7 : 8]++;
                        if (!match) continue;
                        if (prior == 4) action[10]++;
                        if (board.TryGetValue(n.GridPos, out var neighbor))
                        {
                            action[12] += neighbor[8 * opposite + 4];
                            action[13] += neighbor[8 * opposite + 6];
                        }
                    }
                    c.V3Score = V3.Score(action);
                }
                }
                // Publish only after every legal move was evaluated successfully.
                foreach (var c in candidates)
                {
                    c.HasV3 = true;
                    c.Score = (int)Math.Round(c.V3Score * 1000d);
                    c.ImmediateScore = c.Score;
                    c.FutureTilesConsidered = depth;
                }
                V3Fallback = false;
                return true;
            }
            catch (Exception e)
            {
                if (!V3Fallback)
                {
                    Instance?.Logger.LogWarning("V3 turn fell back to legacy policy: " + e);
                    WriteSessionEvent("v3_fallback", "\"reason\":" + JsonString(e.Message));
                }
                V3Fallback = true;
                return false;
            }
        }
    }
}
