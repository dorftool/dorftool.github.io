using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using BepInEx;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace PerfectSlotOnly
{
    [BepInPlugin(ModGuid, ModName, ModVersion)]
    public partial class PerfectSlotOnlyBase : BaseUnityPlugin
    {
        private const string ModGuid = "JG.PerfectSlotOnly";
        private const string ModName = "Perfect Slot";
        private const string ModVersion = "1.3.24.2";
        private const string BuildFlavor = "V9.4 Dashboard";
        private const int SpaciousRegionOpenEdgeThreshold = 4;

        private static readonly PropertyInfo QuestWatcherClosingQuestFlagProperty =
            typeof(QuestWatcher).GetProperty(
                "ClosingQuestFlag",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo QuestWatcherClosingQuestFlagField =
            typeof(QuestWatcher).GetField(
                "<ClosingQuestFlag>k__BackingField",
                BindingFlags.Instance | BindingFlags.NonPublic);

        private sealed class RecommendationCandidate
        {
            public Tile Tile;
            public TileSlot Slot;
            public int AdditionalRotation;
            public int TargetRotation;
            public int MatchingEdges;
            public int MismatchingEdges;
            public bool IsFallback;
            public bool IsEmergencyNativeFallback;
            public int WaterConnections;
            public int TrainTrackConnections;
            public int CommonGroupConnections;
            public int VillageConnections;
            public int ClusterMergeCount;
            public int ClusterSizeScore;
            public int UnknownEdges;
            public int ClosedNeighbors;
            public int PerfectClosedNeighbors;
            public int ProjectedGroupClosures;
            public int NearGroupClosures;
            public int QuestProgress;
            public int QuestCompletions;
            public bool IsUniversalStationTile;
            public int HardPathQuestProgress;
            public int HardPathQuestCompletions;
            public int ProjectedPerfectTileRewards;
            public int NewlySpoiledNeighbors;
            public int BestCleanYield = -1;
            public int CleanAlternatives;
            public int LostPerfectTiles => NewlySpoiledNeighbors + (MismatchingEdges>0 ? 1 : 0);
            public int ProjectedQuestTileRewards;
            public int ProjectedFlagTileRewards;
            public int ProjectedTileYield;
            public int QuestFailures;
            public int ExistingExactQuestFailures;
            public int QuestOpenEdges;
            public int QuestRequiredOpenEdges;
            public int QuestSpaceRisks;
            public int QuestOpenEdgeReduction;
            public int QuestOpenEdgeGrowth;
            public int QuestPrematureOpenEdgeReduction;
            public int SpaciousRegionReductionExemption;
            public int BridgeReadySpaciousRegionLinks;
            public int MultiFlagOpenEdgeReduction;
            public int HardPathMultiFlagOpenEdgeReduction;
            public bool IsTaskSpaceFallback;
            public int ConnectedSimilarQuests;
            public int ConnectedFlagQuests;
            public bool IsNewQuestTile;
            public int NewQuestFailures;
            public int NewQuestPredictedValue;
            public int NewQuestTargetValue;
            public string NewQuestSummary = string.Empty;
            public int NewQuestOutwardOpenDirections;
            public int NewQuestWatchDirectionCount;
            public int NewQuestPeripheralOpenNeighbors;
            public int NewQuestForwardOpenSlots;
            public int NewQuestOutwardScore;
            public bool IsCommonExpansionQuestTile;
            public int NewQuestOrdinaryAnchorLinks;
            public int NewQuestOrdinaryAnchorOpenEdges;
            public int FrontierScore;
            public int FrontierGrassSlots;
            public int FrontierSimpleSlots;
            public int FrontierTwoTypeSlots;
            public int FrontierComplexSlots;
            public int ExposedWaterEdges;
            public int ExposedTrainTrackEdges;
            public int RiverConnections;
            public int TrackPathConnections;
            public int LakeToRiverConnections;
            public int OpenRiverEdges;
            public int OpenTrainTrackEdges;
            public int MainBodyDistance;
            public int HardPathScore;
            public int HardPathFlexibleSideOpenEdges;
            public int HardPathFixedSideOpenEdges;
            public int NearbyOpenRiverEnds;
            public int NearbyOpenTrackEnds;
            public int HardEndpointCrowding;
            public int HardEndpointComplexityPenalty;
            public int BridgeReadyRiverLinks;
            public int BridgeReadyTrackLinks;
            public int BridgeReadyVillageLinks;
            public int HardPathOpenEndpointCount;
            public int HardPathMinimumForwardOpenSlots;
            public int HardPathTotalForwardOpenSlots;
            public int FrontierFillabilityScore;
            public int TwoRingFillabilityPermille;
            public int TwoRingMinimumFillabilityPermille;
            public int TwoRingFillabilitySlots;
            public int FlagClosures;
            public int FlagClosureProgress;
            public int MaxConnectedFlagCount;
            public int ClosestQuestRemaining = int.MaxValue;
            public int ClosestFailedQuestRemaining = int.MaxValue;
            public int CommonRegionOpenEdges;
            public int DoomedQuestCount;
            public int ImmediateScore;
            public int LookaheadScore;
            public int FutureTilesConsidered;
            public int FutureFirstMatchingEdges;
            public int FutureSecondMatchingEdges;
            public int FutureSixEdgeSlots;
            public int FutureFiveEdgeSlots;
            public string FuturePlan;
            public int Score;
            // Learned score is deliberately kept separate from the historical
            // heuristic score. In legal-only mode this is the only strategic
            // comparison; matching/task/path priorities are model dimensions,
            // not hard gates.
            public int OfflinePolicyScore;
            public bool HasV3;
            public string AppliedPolicy;
            public string AppliedModel;
            public float V3Score;
        }

        private sealed class VirtualTile
        {
            public Tile Tile;
            public int AdditionalRotation;
            public Vector2Int Position;
            public bool IsUnknown;
        }

        private sealed class BoardSnapshot
        {
            public readonly Dictionary<Vector2Int, VirtualTile> RealTiles =
                new Dictionary<Vector2Int, VirtualTile>();
            public readonly HashSet<Vector2Int> BaseFrontier = new HashSet<Vector2Int>();
            public readonly Vector2Int[] DirectionOffsets = new Vector2Int[6];
            public readonly bool[] HasDirectionOffset = new bool[6];
            public readonly Vector2Int[,] DirectionOffsetsByParity =
                new Vector2Int[2, 6];
            public readonly bool[,] HasDirectionOffsetByParity = new bool[2, 6];
            public int DirectionOffsetConflicts;
        }

        private sealed class SearchState
        {
            public RecommendationCandidate Root;
            public readonly List<VirtualTile> Placements = new List<VirtualTile>();
            public int Score;
            public int FutureDepth;
            public int FutureFirstMatchingEdges;
            public int FutureSecondMatchingEdges;
            public int FutureSixEdgeSlots;
            public int FutureFiveEdgeSlots;
            public string Plan = string.Empty;

            public SearchState Clone()
            {
                SearchState clone = new SearchState
                {
                    Root = Root,
                    Score = Score,
                    FutureDepth = FutureDepth,
                    FutureFirstMatchingEdges = FutureFirstMatchingEdges,
                    FutureSecondMatchingEdges = FutureSecondMatchingEdges,
                    FutureSixEdgeSlots = FutureSixEdgeSlots,
                    FutureFiveEdgeSlots = FutureFiveEdgeSlots,
                    Plan = Plan
                };
                clone.Placements.AddRange(Placements);
                return clone;
            }
        }

        private sealed class VirtualCandidate
        {
            public Vector2Int Position;
            public int AdditionalRotation;
            public int MatchingEdges;
            public int WaterConnections;
            public int TrainTrackConnections;
            public int CommonGroupConnections;
            public int UnknownEdges;
            public int FrontierScore;
            public int Score;
        }

        private sealed class FrontierImpact
        {
            public int ScoreDelta;
            public int GrassSlots;
            public int SimpleSlots;
            public int TwoTypeSlots;
            public int ComplexSlots;
            public int WaterEdges;
            public int TrainTrackEdges;
            public int FillabilityScoreDelta;
            public int TwoRingFillabilityPermille;
            public int TwoRingMinimumFillabilityPermille;
            public int TwoRingFillabilitySlots;
        }

        private sealed class SegmentConnectionInfo
        {
            public ElementGroupSegment Segment;
            public GroupType GroupType;
            public readonly HashSet<ElementGroup> NeighborGroups = new HashSet<ElementGroup>();
            public int Connections;
            public int ExistingOpenEdges;
            public int ProjectedOpenEdges;
            public int OpenEdgeReduction;
            public int ConnectedFlagCount;
        }

        private sealed class FutureTilePreview
        {
            public int StackIndex;
            public Tile Tile;
            public bool Ready;
            public string EdgeSignature = string.Empty;
        }

        private sealed class TilePatternEntry
        {
            public string Key;
            public string[] Edges;
            public int Count;
        }

        private sealed class ActiveFlagQuestInfo
        {
            public QuestWatcher Watcher;
            public List<ElementGroup> WatchedGroups;
        }

        private sealed class QuestTypeStats
        {
            public string Type;
            public int Pending;
            public int Completed;
            public int PendingClosure;
            public int Closed;
            public int Failed;
        }

        // Read only the historical frequency data used by the legacy fallback.
        [Serializable]
        private sealed class PatternHistory
        {
            public string[] tilePatternKeys = null;
            public int[] tilePatternCounts = null;
        }

        [Serializable]
        public sealed class OfflineForesightPolicyFile
        {
            public int formatVersion = 3;
            public string algorithm;
            public int featureCount;
            public string[] featureNames;
            public float[] weights;
            public string policyId;
            public float validationMeanScore;
        }

        private readonly Harmony harmony = new Harmony(ModGuid);

        private const int GVirtualKey = 0x47;
        private const int VVirtualKey = 0x56;
        private const int F8VirtualKey = 0x77;
        private const float AutoRotationSettleDelay = 0.38f;
        private const int LookaheadBeamWidth = 8;
        private const int LookaheadRootWidth = 10;
        private const int NonPerfectFallbackStackThreshold = 10;
        private const int ActiveQuestFailureStackThreshold = 10;
        private const int RescueMinimumPlacedTiles = 100;
        private const float QuestFailurePenalty = 30f;

        private static PerfectSlotOnlyBase Instance;
        private static bool IsEnabled;
        private static bool WasToggleKeyDown;
        private static bool WasHintKeyDown;
        private static bool WasAutoKeyDown;
        private static bool AutoPlacementEnabled;
        private static bool AutoPlacementPreparing;
        private static readonly HashSet<Tile> HiddenPreplacedTiles = new HashSet<Tile>();
        private static readonly Dictionary<Tile, bool> UniversalStationTileCache =
            new Dictionary<Tile, bool>();
        private static readonly Dictionary<QuestWatcher, int> ExecutedQuestIndices =
            new Dictionary<QuestWatcher, int>();
        private static readonly Dictionary<string, int> CompletedQuestsByType =
            new Dictionary<string, int>();
        private static readonly Dictionary<string, int> FailedQuestsByType =
            new Dictionary<string, int>();
        private static readonly Dictionary<string, int> ClosedFlagsByType =
            new Dictionary<string, int>();
        private static readonly Dictionary<QuestWatcher, string> TrackedClosingFlags =
            new Dictionary<QuestWatcher, string>();
        private static readonly Dictionary<QuestWatcher, int> FlaggedQuestIndices =
            new Dictionary<QuestWatcher, int>();
        private static GameObject OverlayRoot;
        private static Font OverlayFont;
        private static Image AccentImage;
        private static Text StatusText;
        private static Text DeploymentVersionText;
        private static Text AutoStatusText;
        private static RecommendationCandidate CurrentRecommendation;
        private static TilePlacer CachedTilePlacer;
        private static TileStack CachedTileStack;
        private static RewardSystem CachedRewardSystem;
        private static QuestManager CachedQuestManager;
        private static readonly List<QuestWatcher> CurrentQuestWatchers =
            new List<QuestWatcher>();
        private static TileSlotPreviewer CachedTileSlotPreviewer;
        private static Dictionary<Vector2Int, TileSlot> CachedRuntimeTileSlots;
        private static Tile PendingAutoTile;
        private static Tile LastNoRecommendationTile;
        private static RecommendationCandidate PendingAutoRecommendation;
        private static float PendingAutoPlacementTime;
        private static float NextAutoPlacementTime;
        private static float NoRecommendationSince;
        private static int AutoRecoveryAttempts;
        private static int AutoPlacementFailureStreak;
        private static Tile CommittedAutoTileAwaitingAdvance;
        private static float CommittedAutoAdvanceDeadline;
        private static int CommittedAutoPlacedCount;
        private static float NextGameplayReadyProbeTime;
        private static bool GameplayReadyLogged;
        private static Dorfromantik.LoadingProgressRouter CachedLoadingProgressRouter;
        private static bool NativeLoadingSignalSeen;
        private static bool NativeLoadingInProgress;
        private static float NativeLoadingReadyTime;
        private static bool PendingPostLoadRecommendationRefresh;
        private static StreamWriter SessionLogWriter;
        private static string SessionLogPath;
        private static string LastRecommendationLogSignature;
        private static string LastQuestStatsLogSignature;
        private static string LastQuestDashboardErrorSignature;
        private static int ScoreBeforePlacement;
        private static int AutoPlacementSequence;
        private static int SessionRound;
        private static bool SessionEndLogged;
        private static bool GameOverLogged;
        private static bool LoggedLookaheadException;
        private static bool LoggedStrategyException;
        private static bool LoggedBoardDirectionTopology;
        private static readonly Dictionary<string, int> TilePatternFrequency =
            new Dictionary<string, int>(StringComparer.Ordinal);
        private static readonly Dictionary<string, TilePatternEntry> CompiledTilePatterns =
            new Dictionary<string, TilePatternEntry>(StringComparer.Ordinal);
        private static readonly Dictionary<string, int> FillabilityScoreCache =
            new Dictionary<string, int>(StringComparer.Ordinal);
        private static readonly List<ActiveFlagQuestInfo> ActiveFlagQuestCache =
            new List<ActiveFlagQuestInfo>();
        private static int ObservedTileCount;
        private static int FillabilityCacheHits;
        private static int FillabilityCacheMisses;
        private static string LastPerformanceLogSignature;
        private static string OfflineForesightPolicyPath;
        private static long OfflineForesightPolicyLastWriteTicks;
        private static float[] ActiveOfflineForesightWeights;
        private const int OfflineForesightFeatureCount = 40;
        private const float OfflineForesightScoreScale = 120f;
        private static readonly bool LegalOnlySoftDecisionMode = true;
        private static int SessionBestGameScore;
        private static int DiagnosticEvaluatedCandidates;
        private static int DiagnosticNativeRejects;
        private static int DiagnosticEdgeRejects;
        private static int DiagnosticQuestFailureRejects;
        private static int DiagnosticQuestSpaceRejects;
        private static int DiagnosticConstrainedEdgeRejects;

        [DllImport("USER32.dll")]
        private static extern short GetAsyncKeyState(int virtualKey);

        private void Awake()
        {
            Instance = this;
            InitializeSessionLog();
            LoadPlayPolicy();
            Application.quitting -= HandleApplicationQuitting;
            Application.quitting += HandleApplicationQuitting;
            harmony.PatchAll(typeof(PerfectSlotOnlyBase));
            WriteSessionEvent(
                "session_start",
                $"\"modVersion\":{JsonString(ModVersion)},\"buildFlavor\":{JsonString(BuildFlavor)}");
            Logger.LogInfo(
                $"Perfect Slot loaded. G toggles filtering, V selects the recommendation, " +
                $"F8 toggles auto placement, F7 cycles the dashboard. " +
                $"Session log: {SessionLogPath ?? "<unavailable>"}");
        }

        private void OnApplicationQuit()
        {
            CloseSessionLog("application_quit");
        }

        private void OnDestroy()
        {
            WriteSessionEvent("plugin_object_destroyed", "\"logKeptOpen\":true");
        }

        private static void HandleApplicationQuitting()
        {
            Stop5();
            CloseSessionLog("application_quit_global");
        }

        private static void InitializeSessionLog()
        {
            try
            {
                string logDirectory = Path.Combine(Paths.BepInExRootPath, "PerfectSlotOnlyLogs");
                Directory.CreateDirectory(logDirectory);
                SessionLogPath = Path.Combine(
                    logDirectory,
                    "session-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".jsonl");
                SessionLogWriter = new StreamWriter(
                    SessionLogPath,
                    false,
                    new UTF8Encoding(false))
                {
                    AutoFlush = true
                };
            }
            catch (Exception exception)
            {
                SessionLogWriter = null;
                SessionLogPath = null;
                Instance?.Logger.LogWarning("Could not create Perfect Slot session log: " + exception.Message);
            }
        }

        private static void LoadPlayPolicy()
        {
            string directory = Path.Combine(Paths.BepInExRootPath, "PerfectSlotOnlyLogs");
            OfflineForesightPolicyPath = Path.Combine(directory, "offline-foresight-policy.json");
            LoadV3(directory);
            LoadOfflineForesightPolicy(true);
            if (HasPolicy) return;
            try
            {
                string path = Path.Combine(directory, "evolution-state.json");
                if (!File.Exists(path)) return;
                var data = JsonUtility.FromJson<PatternHistory>(File.ReadAllText(path));
                if (data?.tilePatternKeys == null || data.tilePatternCounts == null ||
                    data.tilePatternKeys.Length != data.tilePatternCounts.Length) return;
                for (int i = 0; i < data.tilePatternKeys.Length; i++)
                    AddTilePatternObservation(data.tilePatternKeys[i],data.tilePatternCounts[i]);
            }
            catch (Exception e)
            {
                Instance?.Logger.LogWarning("Historical tile patterns unavailable: " + e.Message);
            }
        }

        private static string CanonicalizeEdgeSignature(string signature)
        {
            if (string.IsNullOrEmpty(signature))
            {
                return string.Empty;
            }
            string[] edges = signature.Split('|');
            if (edges == null || edges.Length != 6)
            {
                return string.Empty;
            }
            string best = null;
            for (int shift = 0; shift < 6; shift++)
            {
                StringBuilder builder = new StringBuilder(signature.Length);
                for (int direction = 0; direction < 6; direction++)
                {
                    if (direction > 0) builder.Append('|');
                    builder.Append(edges[(direction + shift) % 6]);
                }
                string rotated = builder.ToString();
                if (best == null || string.CompareOrdinal(rotated, best) < 0)
                {
                    best = rotated;
                }
            }
            return best ?? string.Empty;
        }

        private static void AddTilePatternObservation(string signature, int count)
        {
            string canonical = CanonicalizeEdgeSignature(signature);
            if (string.IsNullOrEmpty(canonical) || count <= 0)
            {
                return;
            }
            int existing;
            TilePatternFrequency.TryGetValue(canonical, out existing);
            TilePatternFrequency[canonical] = existing + count;
            TilePatternEntry entry;
            if (!CompiledTilePatterns.TryGetValue(canonical, out entry))
            {
                entry = new TilePatternEntry
                {
                    Key = canonical,
                    Edges = canonical.Split('|')
                };
                CompiledTilePatterns.Add(canonical, entry);
            }
            entry.Count += count;
            ObservedTileCount += count;
            FillabilityScoreCache.Clear();
        }

        private static bool LoadOfflineForesightPolicy(bool force)
        {
            if (string.IsNullOrEmpty(OfflineForesightPolicyPath) ||
                !File.Exists(OfflineForesightPolicyPath))
            {
                return false;
            }
            try
            {
                long writeTicks = File.GetLastWriteTimeUtc(OfflineForesightPolicyPath).Ticks;
                if (!force && writeTicks == OfflineForesightPolicyLastWriteTicks)
                {
                    return ActiveOfflineForesightWeights != null;
                }
                OfflineForesightPolicyFile loaded = JsonUtility.FromJson<OfflineForesightPolicyFile>(
                    File.ReadAllText(OfflineForesightPolicyPath));
                bool valid = loaded != null && loaded.featureCount >= OfflineForesightFeatureCount &&
                             loaded.weights != null && loaded.weights.Length >= OfflineForesightFeatureCount;
                if (valid)
                {
                    for (int index = 0; index < OfflineForesightFeatureCount; index++)
                    {
                        if (float.IsNaN(loaded.weights[index]) || float.IsInfinity(loaded.weights[index]))
                        {
                            valid = false;
                            break;
                        }
                    }
                }
                if (!valid)
                {
                    ActiveOfflineForesightWeights = null;
                    WriteSessionEvent(
                        "offline_foresight_policy_rejected",
                        $"\"path\":{JsonString(OfflineForesightPolicyPath)}");
                    return false;
                }
                ActiveOfflineForesightWeights = new float[OfflineForesightFeatureCount];
                Array.Copy(loaded.weights, ActiveOfflineForesightWeights, OfflineForesightFeatureCount);
                OfflineForesightPolicyLastWriteTicks = writeTicks;
                WriteSessionEvent(
                    "offline_foresight_policy_loaded",
                    $"\"path\":{JsonString(OfflineForesightPolicyPath)}," +
                    $"\"algorithm\":{JsonString(loaded.algorithm)}," +
                    $"\"featureCount\":{loaded.featureCount}," +
                    $"\"policyId\":{JsonString(loaded.policyId)}," +
                    $"\"validationMeanScore\":{FloatJson(loaded.validationMeanScore)}");
                return true;
            }
            catch (Exception exception)
            {
                ActiveOfflineForesightWeights = null;
                Instance?.Logger.LogWarning("Could not load offline foresight policy: " + exception.Message);
                WriteSessionEvent(
                    "offline_foresight_policy_error",
                    $"\"message\":{JsonString(exception.Message)}");
                return false;
            }
        }

        private static int Weighted(int value, int geneIndex) => value;

        private static float UnitFeature(float value)
        {
            if (value < 0f) return 0f;
            if (value > 1f) return 1f;
            return value;
        }

        private static int GetOfflineForesightScore(RecommendationCandidate candidate)
        {
            if (candidate == null || ActiveOfflineForesightWeights == null ||
                ActiveOfflineForesightWeights.Length < OfflineForesightFeatureCount)
            {
                return 0;
            }

            float[] features = new float[OfflineForesightFeatureCount];
            features[0] = 1f;
            features[1] = candidate.MatchingEdges / 6f;
            features[2] = candidate.MatchingEdges == 6 && candidate.MismatchingEdges == 0 ? 1f : 0f;
            features[3] = -candidate.MismatchingEdges / 6f;
            features[4] = -candidate.HardEndpointComplexityPenalty / 1200f;
            features[5] = UnitFeature(candidate.QuestProgress / 12f);
            features[6] = candidate.QuestCompletions;
            features[7] = candidate.FlagClosures;
            features[8] = UnitFeature(candidate.ProjectedTileYield / 12f);
            features[9] = -UnitFeature(candidate.FrontierComplexSlots / 6f);
            features[10] = -UnitFeature(candidate.MainBodyDistance / 20f);
            int stackHeight = GetCurrentStackHeight();
            features[11] = stackHeight < 0 ? 0f : UnitFeature(stackHeight / 100f);
            features[12] = UnitFeature(CurrentQuestWatchers.Count / 10f);
            features[13] = candidate.IsNewQuestTile ? 1f : 0f;
            features[14] = candidate.IsNewQuestTile && candidate.ConnectedFlagQuests > 0 ? 1f : 0f;
            features[15] = UnitFeature((candidate.RiverConnections + candidate.TrackPathConnections) / 6f);
            features[16] = UnitFeature(candidate.FutureFirstMatchingEdges / 6f);
            features[17] = UnitFeature(candidate.FutureSecondMatchingEdges / 6f);
            features[18] = UnitFeature(candidate.FutureSixEdgeSlots / 6f);
            features[19] = UnitFeature(candidate.FutureFiveEdgeSlots / 6f);
            features[20] = UnitFeature(candidate.FutureSixEdgeSlots / 6f);
            features[21] = UnitFeature(candidate.FutureFiveEdgeSlots / 6f);
            features[22] = UnitFeature((candidate.FrontierGrassSlots + candidate.FrontierSimpleSlots +
                                        candidate.FrontierTwoTypeSlots + candidate.FrontierComplexSlots) / 12f);
            features[23] = UnitFeature(candidate.FrontierSimpleSlots / 6f);
            features[24] = UnitFeature(candidate.FrontierTwoTypeSlots / 6f);
            features[25] = -UnitFeature(candidate.FrontierComplexSlots / 6f);
            features[26] = UnitFeature(candidate.ClusterSizeScore / 12f);
            features[27] = candidate.MainBodyDistance <= 2 ? 1f : 0f;
            features[28] = UnitFeature(candidate.FrontierSimpleSlots / 6f);
            features[29] = UnitFeature(candidate.FrontierComplexSlots / 6f);
            features[30] = UnitFeature(candidate.FrontierFillabilityScore / 100f);
            features[31] = UnitFeature((candidate.RiverConnections + candidate.TrackPathConnections) / 6f);
            features[32] = UnitFeature((candidate.OpenRiverEdges + candidate.OpenTrainTrackEdges) / 6f);
            features[33] = -UnitFeature(candidate.HardEndpointComplexityPenalty / 1200f);
            features[34] = UnitFeature(candidate.QuestOpenEdges / 12f);
            features[35] = UnitFeature(candidate.QuestRequiredOpenEdges / 12f);
            features[36] = candidate.ClosestQuestRemaining == int.MaxValue
                ? 0f
                : 1f - UnitFeature(candidate.ClosestQuestRemaining / 12f);
            features[37] = UnitFeature(candidate.QuestProgress / 12f);
            features[38] = UnitFeature((candidate.FrontierGrassSlots + candidate.FrontierSimpleSlots +
                                        candidate.FrontierTwoTypeSlots + candidate.FrontierComplexSlots) / 12f);
            features[39] = UnitFeature(candidate.CommonGroupConnections / 6f);

            float score = 0f;
            for (int index = 0; index < OfflineForesightFeatureCount; index++)
            {
                score += ActiveOfflineForesightWeights[index] * features[index];
            }
            return (int)Math.Round(score * OfflineForesightScoreScale);
        }

        private static int GetHighPerfectMatchTier(int matchingEdges)
        {
            return matchingEdges >= 4 ? matchingEdges : 0;
        }

        private static int GetPerfectMatchPriorityBonus(
            int matchingEdges,
            int mismatchingEdges)
        {
            if (mismatchingEdges > 0)
            {
                return 0;
            }
            switch (matchingEdges)
            {
                case 6: return 4200;
                case 5: return 2400;
                case 4: return 1200;
                default: return 0;
            }
        }

        private static string FloatJson(float value)
        {
            return value.ToString("0.######", CultureInfo.InvariantCulture);
        }

        private static string JsonString(string value)
        {
            if (value == null)
            {
                return "null";
            }

            StringBuilder builder = new StringBuilder(value.Length + 8);
            builder.Append('"');
            foreach (char character in value)
            {
                switch (character)
                {
                    case '"': builder.Append("\\\""); break;
                    case '\\': builder.Append("\\\\"); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\r': builder.Append("\\r"); break;
                    case '\t': builder.Append("\\t"); break;
                    default:
                        if (character < 32)
                        {
                            builder.Append("\\u");
                            builder.Append(((int)character).ToString("x4"));
                        }
                        else
                        {
                            builder.Append(character);
                        }
                        break;
                }
            }
            builder.Append('"');
            return builder.ToString();
        }

        private static void WriteSessionEvent(string eventName, string fields = null)
        {
            StreamWriter writer = SessionLogWriter;
            if (writer == null)
            {
                return;
            }

            try
            {
                string suffix = string.IsNullOrEmpty(fields) ? string.Empty : "," + fields;
                writer.WriteLine(
                    "{\"time\":" + JsonString(DateTime.Now.ToString("o")) +
                    ",\"run\":" + SessionRound +
                    ",\"event\":" + JsonString(eventName) + suffix + "}");
            }
            catch (Exception exception)
            {
                Instance?.Logger.LogWarning("Could not write Perfect Slot session event: " + exception.Message);
            }
        }

        private static void CloseSessionLog(string reason)
        {
            if (SessionEndLogged)
            {
                return;
            }

            SessionEndLogged = true;
            WriteSessionEvent(
                "session_end",
                $"\"reason\":{JsonString(reason)},\"autoPlacements\":{AutoPlacementSequence}");
            try
            {
                SessionLogWriter?.Dispose();
            }
            catch (Exception)
            {
                // The process is already shutting down; there is nothing useful to recover here.
            }
            SessionLogWriter = null;
        }

        private static Font GetOverlayFont()
        {
            if (OverlayFont != null)
            {
                return OverlayFont;
            }

            try
            {
                OverlayFont = Font.CreateDynamicFontFromOSFont(
                    new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "Noto Sans CJK SC" },
                    24);
                if (OverlayFont != null)
                {
                    return OverlayFont;
                }
            }
            catch (Exception)
            {
                // Fall back to Unity's built-in Latin font below.
            }

            try
            {
                OverlayFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
                if (OverlayFont != null)
                {
                    return OverlayFont;
                }
            }
            catch (ArgumentException)
            {
                // Newer Unity versions renamed the built-in Arial resource.
            }

            try
            {
                OverlayFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                return OverlayFont;
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        private static Text CreateText(
            string name,
            Transform parent,
            Vector2 anchoredPosition,
            Vector2 size,
            int fontSize)
        {
            GameObject textObject = new GameObject(name, typeof(RectTransform), typeof(Text));
            textObject.transform.SetParent(parent, false);

            RectTransform rect = textObject.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = anchoredPosition;
            rect.sizeDelta = size;

            Text text = textObject.GetComponent<Text>();
            text.font = GetOverlayFont();
            text.fontSize = fontSize;
            text.fontStyle = FontStyle.Bold;
            text.alignment = TextAnchor.MiddleLeft;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.supportRichText = true;
            text.raycastTarget = false;
            text.color = Color.white;
            text.resizeTextForBestFit = true;
            text.resizeTextMinSize = 11;
            text.resizeTextMaxSize = fontSize;
            return text;
        }

        private static void CreateOverlay()
        {
            if (OverlayRoot != null)
            {
                return;
            }

            Canvas hostCanvas = null;
            int bestCanvasScore = int.MinValue;
            Canvas[] canvases = UnityEngine.Object.FindObjectsOfType<Canvas>();
            foreach (Canvas canvas in canvases)
            {
                if (canvas == null || !canvas.enabled || !canvas.gameObject.activeInHierarchy || !canvas.isRootCanvas)
                {
                    continue;
                }

                int canvasScore = canvas.sortingOrder;
                if (canvas.renderMode == RenderMode.ScreenSpaceOverlay)
                {
                    canvasScore += 1000000;
                }
                else if (canvas.renderMode == RenderMode.ScreenSpaceCamera)
                {
                    canvasScore += 500000;
                }

                if (canvasScore > bestCanvasScore)
                {
                    bestCanvasScore = canvasScore;
                    hostCanvas = canvas;
                }
            }

            if (hostCanvas == null)
            {
                return;
            }

            OverlayRoot = new GameObject("PerfectSlotOnlyPanel", typeof(RectTransform), typeof(Image));
            OverlayRoot.transform.SetParent(hostCanvas.transform, false);
            OverlayRoot.transform.SetAsLastSibling();

            RectTransform panelRect = OverlayRoot.GetComponent<RectTransform>();
            panelRect.anchorMin = new Vector2(0f, 1f);
            panelRect.anchorMax = new Vector2(0f, 1f);
            panelRect.pivot = new Vector2(0f, 1f);
            panelRect.anchoredPosition = new Vector2(18f, -18f);
            BuildDashboard();
        }

        private static void IncrementQuestTypeCount(
            Dictionary<string, int> counts,
            string type)
        {
            if (counts == null)
            {
                return;
            }
            type = string.IsNullOrEmpty(type) ? "\u5176\u4ed6" : type;
            int value;
            counts.TryGetValue(type, out value);
            counts[type] = value + 1;
        }

        private static int GetQuestTypeCount(
            Dictionary<string, int> counts,
            string type)
        {
            int value;
            return counts != null && counts.TryGetValue(type, out value) ? value : 0;
        }

        private static void DecrementQuestTypeCount(
            Dictionary<string, int> counts,
            string type)
        {
            int value;
            if (counts == null || !counts.TryGetValue(type, out value) || value <= 0)
            {
                return;
            }
            if (value == 1)
            {
                counts.Remove(type);
            }
            else
            {
                counts[type] = value - 1;
            }
        }

        private static string GetQuestTypeName(QuestWatcher watcher)
        {
            Quest quest = watcher?.CurrentQuest;
            if (quest?.conditions == null)
            {
                return "\u5176\u4ed6";
            }
            HashSet<string> types = new HashSet<string>();
            for (int index = 0; index < quest.conditions.Count; index++)
            {
                QuestCondition condition = quest.conditions[index];
                QuestConditionWatcher conditionWatcher = null;
                try
                {
                    conditionWatcher = watcher.GetConditionWatcher(index);
                }
                catch (Exception)
                {
                    // The watcher may be switching quest indices during a reward animation.
                }
                GroupType groupType = conditionWatcher?.GroupType ?? condition?.groupType;
                if (IsGroupType(groupType, GroupTypeId.Forest))
                {
                    types.Add("\u68ee\u6797");
                }
                else if (IsGroupType(groupType, GroupTypeId.Village))
                {
                    types.Add("\u6751\u5e84");
                }
                else if (IsGroupType(groupType, GroupTypeId.Agriculture))
                {
                    types.Add("\u519c\u7530");
                }
                else if (IsGroupType(groupType, GroupTypeId.Water))
                {
                    types.Add("\u6c34\u57df");
                }
                else if (IsGroupType(groupType, GroupTypeId.TrainTracks))
                {
                    types.Add("\u94c1\u8def");
                }
            }
            if (types.Count == 1)
            {
                foreach (string type in types)
                {
                    return type;
                }
            }
            return types.Count > 1 ? "\u6df7\u5408" : "\u5176\u4ed6";
        }

        private static string GetQuestTypeColor(string type)
        {
            switch (type)
            {
                case "\u68ee\u6797": return "#72D98B";
                case "\u6751\u5e84": return "#E8B56A";
                case "\u519c\u7530": return "#F1D866";
                case "\u6c34\u57df": return "#67D5FF";
                case "\u94c1\u8def": return "#D6B071";
                case "\u6df7\u5408": return "#D8A7FF";
                default: return "#B8C0C8";
            }
        }

        private static void RefreshCurrentQuestWatchers()
        {
            HashSet<QuestWatcher> unique = new HashSet<QuestWatcher>();
            QuestManager bestManager = null;
            int bestManagerWatcherCount = -1;
            try
            {
                QuestManager[] managers =
                    UnityEngine.Object.FindObjectsOfType<QuestManager>();
                if (managers != null)
                {
                    foreach (QuestManager manager in managers)
                    {
                        List<QuestWatcher> managerWatchers = manager?.AllQuestWatchers;
                        int watcherCount = managerWatchers?.Count ?? 0;
                        if (manager != null && watcherCount > bestManagerWatcherCount)
                        {
                            bestManager = manager;
                            bestManagerWatcherCount = watcherCount;
                        }
                        if (managerWatchers == null)
                        {
                            continue;
                        }
                        foreach (QuestWatcher watcher in managerWatchers)
                        {
                            if (watcher != null)
                            {
                                unique.Add(watcher);
                            }
                        }
                    }
                }

                // A restart can leave an obsolete manager alive while the placed
                // watcher components already belong to the new board. Read both
                // sources so task protection cannot silently disappear.
                QuestWatcher[] sceneWatchers =
                    UnityEngine.Object.FindObjectsOfType<QuestWatcher>();
                if (sceneWatchers != null)
                {
                    foreach (QuestWatcher watcher in sceneWatchers)
                    {
                        if (watcher != null)
                        {
                            unique.Add(watcher);
                        }
                    }
                }
            }
            catch (Exception exception)
            {
                ReportStrategyException(exception);
            }

            CachedQuestManager = bestManager;
            CurrentQuestWatchers.Clear();
            CurrentQuestWatchers.AddRange(unique);
        }

        private static int CountActiveQuestWatchers()
        {
            int count = 0;
            foreach (QuestWatcher watcher in CurrentQuestWatchers)
            {
                if (watcher != null && watcher.QuestTile != null && watcher.Watching &&
                    !HasClosingQuestFlag(watcher) && watcher.QuestTile.State == TileState.placed &&
                    watcher.CurrentFulfillmentStatus != FulfillmentStatus.Unfulfillable)
                {
                    count++;
                }
            }
            return count;
        }

        private static void RefreshTrackedClosingFlags(bool countClosures)
        {
            Dictionary<QuestWatcher, string> current =
                new Dictionary<QuestWatcher, string>();
            List<QuestWatcher> watchers = CurrentQuestWatchers;
            if (watchers != null)
            {
                foreach (QuestWatcher watcher in watchers)
                {
                    if (watcher != null && HasClosingQuestFlag(watcher))
                    {
                        string type = GetQuestTypeName(watcher);
                        current[watcher] = type;
                        int executedIndex;
                        int flaggedIndex;
                        bool resolved = ExecutedQuestIndices.TryGetValue(
                            watcher,
                            out executedIndex) &&
                            executedIndex == watcher.CurrentQuestIndex;
                        bool alreadyMoved = FlaggedQuestIndices.TryGetValue(
                            watcher,
                            out flaggedIndex) &&
                            flaggedIndex == watcher.CurrentQuestIndex;
                        if (resolved && !alreadyMoved)
                        {
                            // Mutually exclusive dashboard states: once a completed
                            // task exposes a closing flag, move it out of Completed
                            // and into PendingClosure instead of counting it twice.
                            DecrementQuestTypeCount(CompletedQuestsByType, type);
                            FlaggedQuestIndices[watcher] = watcher.CurrentQuestIndex;
                        }
                    }
                }
            }
            if (countClosures && !GameOverLogged)
            {
                foreach (KeyValuePair<QuestWatcher, string> tracked in
                         new List<KeyValuePair<QuestWatcher, string>>(TrackedClosingFlags))
                {
                    if (!current.ContainsKey(tracked.Key))
                    {
                        IncrementQuestTypeCount(ClosedFlagsByType, tracked.Value);
                    }
                }
            }
            TrackedClosingFlags.Clear();
            foreach (KeyValuePair<QuestWatcher, string> pair in current)
            {
                TrackedClosingFlags[pair.Key] = pair.Value;
            }
        }

        private static Dictionary<string, QuestTypeStats> BuildQuestTypeStats()
        {
            RefreshCurrentQuestWatchers();
            RefreshTrackedClosingFlags(true);
            Dictionary<string, QuestTypeStats> result =
                new Dictionary<string, QuestTypeStats>();
            Action<string> ensure = type =>
            {
                if (!result.ContainsKey(type))
                {
                    result[type] = new QuestTypeStats { Type = type };
                }
            };
            foreach (string type in CompletedQuestsByType.Keys) ensure(type);
            foreach (string type in FailedQuestsByType.Keys) ensure(type);
            foreach (string type in ClosedFlagsByType.Keys) ensure(type);

            List<QuestWatcher> watchers = CurrentQuestWatchers;
            if (watchers != null)
            {
                foreach (QuestWatcher watcher in watchers)
                {
                    try
                    {
                        if (watcher == null || watcher.QuestTile == null || watcher.QuestTile.State == TileState.topStackPreview)
                        {
                            continue;
                        }
                        string type = GetQuestTypeName(watcher);
                        if (string.IsNullOrEmpty(type))
                        {
                            type = "\u5176\u4ed6";
                        }
                        ensure(type);
                        int executedIndex;
                        bool executed = ExecutedQuestIndices.TryGetValue(
                                            watcher,
                                            out executedIndex) &&
                                        executedIndex == watcher.CurrentQuestIndex;
                        bool closing971=HasClosingQuestFlag(watcher);
                        if (!closing971 && watcher.Watching && !executed &&
                            watcher.CurrentFulfillmentStatus != FulfillmentStatus.Fulfilled &&
                            watcher.CurrentFulfillmentStatus != FulfillmentStatus.Unfulfillable)
                        {
                            result[type].Pending++;
                        }
                        if (closing971)
                        {
                            result[type].PendingClosure++;
                        }
                    }
                    catch (Exception)
                    {
                        // Watchers can be destroyed between scene/event phases. One
                        // transient component must not invalidate the whole dashboard.
                    }
                }
            }
            foreach (QuestTypeStats stats in result.Values)
            {
                stats.Completed = GetQuestTypeCount(CompletedQuestsByType, stats.Type);
                stats.Failed = GetQuestTypeCount(FailedQuestsByType, stats.Type);
                stats.Closed = GetQuestTypeCount(ClosedFlagsByType, stats.Type);
            }
            return result;
        }

        private static void UpdateQuestStatsPanel()
        {
            try
            {
                UpdateQuestStatsPanelCore();
            }
            catch (Exception exception)
            {
                // Dashboard data is advisory. It must never escape through
                // TileSlotPreviewer.UpdateTileSlotValidity and abort the game's
                // native TileStack.Advance/scene initialization event chain.
                ReportStrategyException(exception);
                string signature = exception.GetType().FullName + ":" + exception.Message;
                if (signature != LastQuestDashboardErrorSignature)
                {
                    LastQuestDashboardErrorSignature = signature;
                    WriteSessionEvent(
                        "quest_dashboard_error",
                        $"\"type\":{JsonString(exception.GetType().FullName)}," +
                        $"\"message\":{JsonString(exception.Message)}");
                }
            }
        }

        private static void UpdateQuestStatsPanelCore()
        {
            if (!IsPlayableGameReady() || OverlayRoot == null)
            {
                return;
            }
            Dictionary<string, QuestTypeStats> statsByType = BuildQuestTypeStats();
            int pending = 0;
            int completed = 0;
            int pendingClosure = 0;
            int closed = 0;
            int failed = 0;
            foreach (QuestTypeStats stats in statsByType.Values)
            {
                pending += stats.Pending;
                completed += stats.Completed;
                pendingClosure += stats.PendingClosure;
                closed += stats.Closed;
                failed += stats.Failed;
            }
            string[] order = QuestOrder;
            DrawQuestRows(statsByType, new QuestTypeStats {
                Type="合计", Pending=pending, Completed=completed, PendingClosure=pendingClosure,
                Closed=closed, Failed=failed });

            StringBuilder logBreakdown = new StringBuilder();
            foreach (string type in order)
            {
                QuestTypeStats stats;
                if (!statsByType.TryGetValue(type, out stats))
                {
                    continue;
                }
                if (logBreakdown.Length > 0) logBreakdown.Append(';');
                logBreakdown.Append(type).Append(':')
                    .Append(stats.Pending).Append('/')
                    .Append(stats.Completed).Append('/')
                    .Append(stats.PendingClosure).Append('/')
                    .Append(stats.Closed).Append('/')
                    .Append(stats.Failed);
            }
            string signature = pending + "/" + completed + "/" + pendingClosure +
                               "/" + closed + "/" + failed + "|" + logBreakdown;
            if (signature != LastQuestStatsLogSignature)
            {
                LastQuestStatsLogSignature = signature;
                WriteSessionEvent(
                    "quest_dashboard",
                    $"\"pending\":{pending},\"completed\":{completed}," +
                    $"\"pendingClosure\":{pendingClosure},\"closed\":{closed}," +
                    $"\"failed\":{failed},\"byType\":{JsonString(logBreakdown.ToString())}");
            }
        }


        private static void PollToggleKey()
        {
            if (!Application.isFocused)
            {
                WasToggleKeyDown = false;
                WasHintKeyDown = false;
                WasAutoKeyDown = false;
                return;
            }

            bool isToggleKeyDown = (GetAsyncKeyState(GVirtualKey) & 0x8000) != 0 ||
                                   Input.GetKey(KeyCode.G);

            if (isToggleKeyDown && !WasToggleKeyDown)
            {
                IsEnabled = !IsEnabled;
                if (IsEnabled)
                {
                }
                else
                {
                    SetAutoPlacement(false, "filter_disabled");
                    CurrentRecommendation = null;
                }
                UpdateStatusText();
                RefreshSlotsAfterToggle();
                Instance.Logger.LogInfo($"Perfect Slot is now {(IsEnabled ? "enabled" : "disabled")}.");
            }

            WasToggleKeyDown = isToggleKeyDown;
        }

        private static void PollHintKey()
        {
            if (!Application.isFocused)
            {
                WasHintKeyDown = false;
                return;
            }

            bool isHintKeyDown = (GetAsyncKeyState(VVirtualKey) & 0x8000) != 0 ||
                                 Input.GetKey(KeyCode.V);
            if (isHintKeyDown && !WasHintKeyDown && IsEnabled && CurrentRecommendation != null)
            {
                RecommendationCandidate recommendation = CurrentRecommendation;
                if (CachedTilePlacer == null)
                {
                    CachedTilePlacer = UnityEngine.Object.FindObjectOfType<TilePlacer>();
                }

                TilePlacer tilePlacer = CachedTilePlacer;
                if (tilePlacer != null && tilePlacer.CurrentTile != null && recommendation.Slot != null)
                {
                    tilePlacer.ShowPreviewTileAt(recommendation.Slot);
                    tilePlacer.RotatePreviewTileTo(recommendation.TargetRotation, false);
                    Instance.Logger.LogInfo(
                        $"Recommendation selected: edges={recommendation.MatchingEdges}, " +
                        $"water={recommendation.WaterConnections}, " +
                        $"tracks={recommendation.TrainTrackConnections}, " +
                        $"rotation={recommendation.TargetRotation}, score={recommendation.Score}.");
                }
            }

            WasHintKeyDown = isHintKeyDown;
        }

        private static void SetAutoPlacement(bool enabled, string reason)
        {
            if (AutoPlacementEnabled == enabled && !(enabled && !IsEnabled))
            {
                return;
            }

            AutoPlacementEnabled = enabled;
            LastAutoStamp=0;
            AutoSeconds=0;
            AutoPlacementPreparing = false;
            PendingAutoTile = null;
            PendingAutoRecommendation = null;
            CommittedAutoTileAwaitingAdvance = null;
            CommittedAutoAdvanceDeadline = 0f;
            CommittedAutoPlacedCount = 0;
            LastNoRecommendationTile = null;
            NoRecommendationSince = 0f;
            AutoRecoveryAttempts = 0;
            AutoPlacementFailureStreak = 0;
            if (enabled)
            {
                if (!IsEnabled)
                {
                    IsEnabled = true;
                    UpdateStatusText();
                }
                NextAutoPlacementTime = Time.unscaledTime + 0.35f;
                if (CachedTilePlacer == null)
                {
                    CachedTilePlacer = UnityEngine.Object.FindObjectOfType<TilePlacer>();
                }
            }

            UpdateAutoStatusText();
            WriteSessionEvent(
                "auto_toggle",
                $"\"enabled\":{(enabled ? "true" : "false")},\"reason\":{JsonString(reason)}");
            Instance?.Logger.LogInfo(
                $"Automatic placement is now {(enabled ? "enabled" : "disabled")} ({reason}).");

            if (enabled && CachedTilePlacer != null)
            {
                try
                {
                    CachedTilePlacer.UpdateTileSlotValidity();
                }
                catch (Exception exception)
                {
                    Instance?.Logger.LogWarning(
                        "Recommendation refresh failed while enabling auto placement; " +
                        "auto mode will retry on the next normal game refresh: " + exception.Message);
                    WriteSessionEvent(
                        "auto_refresh_error",
                        $"\"type\":{JsonString(exception.GetType().Name)}," +
                        $"\"message\":{JsonString(exception.Message)}");
                }
            }
        }

        private static void PollAutoPlacementKey()
        {
            if (!Application.isFocused)
            {
                WasAutoKeyDown = false;
                return;
            }

            bool isAutoKeyDown = (GetAsyncKeyState(F8VirtualKey) & 0x8000) != 0 ||
                                 Input.GetKey(KeyCode.F8);
            if (isAutoKeyDown && !WasAutoKeyDown)
            {
                SetAutoPlacement(!AutoPlacementEnabled, "F8");
            }
            WasAutoKeyDown = isAutoKeyDown;
        }

        private static SaveGameLoadingInitiator GetSaveGameLoadingInitiator()
        {
            SaveGameLoadingInitiator[] initiators =
                Resources.FindObjectsOfTypeAll<SaveGameLoadingInitiator>();
            if (initiators == null)
            {
                return null;
            }
            foreach (SaveGameLoadingInitiator initiator in initiators)
            {
                if (initiator != null)
                {
                    return initiator;
                }
            }
            return null;
        }

        private static void ClearSceneRunCaches()
        {
            CachedTilePlacer = null;
            CachedTileStack = null;
            CachedRewardSystem = null;
            CachedQuestManager = null;
            CurrentQuestWatchers.Clear();
            CachedTileSlotPreviewer = null;
            CurrentRecommendation = null;
            PendingAutoTile = null;
            PendingAutoRecommendation = null;
            CommittedAutoTileAwaitingAdvance = null;
            CommittedAutoAdvanceDeadline = 0f;
            CommittedAutoPlacedCount = 0;
            LastNoRecommendationTile = null;
            NoRecommendationSince = 0f;
            AutoRecoveryAttempts = 0;
            AutoPlacementFailureStreak = 0;
            LastRecommendationLogSignature = null;
            LastPerformanceLogSignature = null;
            LastAutoStamp=0;
            AutoSeconds=elapsed971=0;
            NextGameplayReadyProbeTime = 0f;
            GameplayReadyLogged = false;
            AutoPlacementPreparing = false;
            LoggedLookaheadException = false;
            LoggedStrategyException = false;
            HiddenPreplacedTiles.Clear();
            UniversalStationTileCache.Clear();
            ExecutedQuestIndices.Clear();
            CompletedQuestsByType.Clear();
            FailedQuestsByType.Clear();
            ClosedFlagsByType.Clear();
            TrackedClosingFlags.Clear();
            FlaggedQuestIndices.Clear();
            LastQuestStatsLogSignature = null;
            ActiveFlagQuestCache.Clear();
        }

        private static int GetCurrentScore()
        {
            if (CachedRewardSystem == null)
            {
                CachedRewardSystem = UnityEngine.Object.FindObjectOfType<RewardSystem>();
            }
            return CachedRewardSystem == null ? 0 : CachedRewardSystem.Score;
        }

        private static int GetCurrentStackHeight()
        {
            if (CachedTileStack == null)
            {
                CachedTileStack = UnityEngine.Object.FindObjectOfType<TileStack>();
            }
            return CachedTileStack == null ? -1 : CachedTileStack.Height;
        }

        private static int GetCurrentPlacedTileCount()
        {
            if (CachedRewardSystem == null)
            {
                CachedRewardSystem = UnityEngine.Object.FindObjectOfType<RewardSystem>();
            }
            return CachedRewardSystem == null ? 0 : CachedRewardSystem.PlacedTileCount;
        }

        private static bool IsLowStackRescueAllowed(int stackThreshold)
        {
            int stackHeight = GetCurrentStackHeight();
            return stackHeight >= 0 &&
                   stackHeight < stackThreshold &&
                   GetCurrentPlacedTileCount() > RescueMinimumPlacedTiles;
        }

        private static bool HasActiveExactQuestProtection()
        {
            RefreshCurrentQuestWatchers();
            List<QuestWatcher> watchers = CurrentQuestWatchers;
            if (watchers == null)
            {
                return false;
            }
            foreach (QuestWatcher watcher in watchers)
            {
                if (watcher == null || watcher.QuestTile == null || watcher.QuestTile.State == TileState.topStackPreview ||
                    watcher.CurrentFulfillmentStatus == FulfillmentStatus.Unfulfillable ||
                    watcher.CurrentQuest?.conditions == null)
                {
                    continue;
                }
                int executedIndex;
                if (ExecutedQuestIndices.TryGetValue(watcher, out executedIndex) &&
                    executedIndex == watcher.CurrentQuestIndex)
                {
                    continue;
                }
                foreach (QuestCondition condition in watcher.CurrentQuest.conditions)
                {
                    if (condition != null &&
                        condition.equalityComparer == EqualityComparison.Exactly)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool RefreshAutoRecommendation(
            TilePlacer tilePlacer,
            Tile tile,
            string reason)
        {
            if (tilePlacer == null || tile == null)
            {
                return false;
            }
            try
            {
                tilePlacer.UpdateTileSlotValidity();
                bool recovered = CurrentRecommendation != null &&
                                 CurrentRecommendation.Tile == tile &&
                                 CurrentRecommendation.Slot != null;
                WriteSessionEvent(
                    "auto_recovery_refresh",
                    $"\"reason\":{JsonString(reason)},\"tileSeed\":{tile.Seed}," +
                    $"\"attempt\":{AutoRecoveryAttempts}," +
                    $"\"recovered\":{(recovered ? "true" : "false")}");
                return recovered;
            }
            catch (Exception exception)
            {
                WriteSessionEvent(
                    "auto_recovery_refresh_error",
                    $"\"reason\":{JsonString(reason)},\"tileSeed\":{tile.Seed}," +
                    $"\"attempt\":{AutoRecoveryAttempts}," +
                    $"\"type\":{JsonString(exception.GetType().Name)}," +
                    $"\"message\":{JsonString(exception.Message)}");
                return false;
            }
        }

        private static RecommendationCandidate EvaluateNativeEmergencyCandidate(
            TileSlot slot,
            Tile tile,
            int additionalRotation)
        {
            if (slot == null || tile == null)
            {
                return null;
            }
            int targetRotation = (tile.RotationIndex + additionalRotation + 6) % 6;
            try
            {
                // Slot state may have been invalidated by a prior strategy pass.
                // Temporarily expose it, then let the game's own fitter be the sole
                // authority. No custom edge, quest, or scoring call is made here.
                slot.SetState(TileSlotState.Valid);
                if (!TileFitter.TileFitsInSlotAtRotation(tile, slot, targetRotation))
                {
                    return null;
                }
                RecommendationCandidate candidate = new RecommendationCandidate
                {
                    Tile = tile,
                    Slot = slot,
                    AdditionalRotation = additionalRotation,
                    TargetRotation = targetRotation,
                    IsUniversalStationTile = IsUniversalStationTileCached(tile),
                    IsFallback = true,
                    IsEmergencyNativeFallback = true
                };

                // The native fitter remains the sole legality authority in this
                // last-resort pass, but legal candidates must still be ranked by
                // their real edge result. Earlier versions left every candidate at
                // 0/0, so lookahead or enumeration order could choose a mismatch
                // even when a zero-mismatch native placement existed.
                if (slot.NeighborTiles != null)
                {
                    for (int direction = 0; direction < 6; direction++)
                    {
                        Tile neighbor = slot.NeighborTiles[direction];
                        if (neighbor == null)
                        {
                            continue;
                        }
                        int tileDirection =
                            (direction - additionalRotation + 6) % 6;
                        int neighborDirection = (direction + 3) % 6;
                        if (!NativeConstrainedEdgesCompatible(
                            tile,
                            tileDirection,
                            neighbor,
                            neighborDirection))
                        {
                            return null;
                        }
                        bool edgeUnknown;
                        if (EdgesMatch(
                            tile,
                            tileDirection,
                            neighbor,
                            neighborDirection,
                            out edgeUnknown))
                        {
                            if (edgeUnknown)
                            {
                                candidate.UnknownEdges++;
                            }
                            else
                            {
                                candidate.MatchingEdges++;
                            }
                        }
                        else
                        {
                            if (IsHardConstrainedEdge(tile, tileDirection) ||
                                IsHardConstrainedEdge(neighbor, neighborDirection))
                            {
                                return null;
                            }
                            candidate.MismatchingEdges++;
                        }
                    }
                }
                UpdateProjectedTileYield(candidate);
                return candidate;
            }
            catch (Exception exception)
            {
                WriteSessionEvent(
                    "native_emergency_validation_error",
                    $"\"tileSeed\":{tile.Seed}," +
                    $"\"x\":{slot.GridPos.x},\"y\":{slot.GridPos.y}," +
                    $"\"rotation\":{targetRotation}," +
                    $"\"type\":{JsonString(exception.GetType().Name)}," +
                    $"\"message\":{JsonString(exception.Message)}");
                return null;
            }
        }

        private static RecommendationCandidate BuildRuntimeEmergencyRecommendation(Tile tile)
        {
            if (tile == null)
            {
                return null;
            }

            List<TileSlot> slots = new List<TileSlot>();
            if (CachedRuntimeTileSlots != null)
            {
                slots.AddRange(CachedRuntimeTileSlots.Values);
            }
            else if (CachedTileSlotPreviewer?.AllValidTileSlots != null)
            {
                slots.AddRange(CachedTileSlotPreviewer.AllValidTileSlots);
            }
            RecommendationCandidate best = null;
            foreach (TileSlot slot in slots)
            {
                if (slot == null)
                {
                    continue;
                }
                // A previous strategy pass may have marked every slot invalid. The
                // native fitter itself also consults slot state, so temporarily make
                // the slot testable before asking the game for exact legality.
                slot.SetState(TileSlotState.Valid);
                bool slotHasNativeCandidate = false;
                for (int rotation = 0; rotation < 6; rotation++)
                {
                    RecommendationCandidate candidate =
                        EvaluateNativeEmergencyCandidate(slot, tile, rotation);
                    slotHasNativeCandidate |= candidate != null;
                    if (IsBetterRecommendation(candidate, best))
                    {
                        best = candidate;
                    }
                }
                if (!slotHasNativeCandidate)
                {
                    slot.SetState(TileSlotState.Invalid);
                }
            }
            foreach (TileSlot slot in slots)
            {
                if (slot != null)
                {
                    slot.SetState(best != null && slot == best.Slot
                        ? TileSlotState.Valid
                        : TileSlotState.Invalid);
                }
            }
            if (best != null)
            {
                WriteSessionEvent(
                    "auto_recovery_native_candidate",
                    $"\"tileSeed\":{tile.Seed}," +
                    $"\"x\":{best.Slot.GridPos.x},\"y\":{best.Slot.GridPos.y}," +
                    $"\"rotation\":{best.TargetRotation}," +
                    $"\"questFailures\":{best.QuestFailures}," +
                    $"\"questSpaceRisks\":{best.QuestSpaceRisks}");
            }
            return best;
        }

        private static void InvalidateAutoRecommendationAndRefresh(
            TilePlacer tilePlacer,
            Tile tile,
            string reason)
        {
            CurrentRecommendation = null;
            LastNoRecommendationTile = null;
            NoRecommendationSince = Time.unscaledTime;
            AutoRecoveryAttempts++;
            RefreshAutoRecommendation(tilePlacer, tile, reason);
            NextAutoPlacementTime = Time.unscaledTime + 0.45f;
        }

        private static bool IsPlayableCurrentTile(Tile tile)
        {
            if (tile == null)
            {
                return false;
            }
            try
            {
                return tile.State == TileState.topStackPreview ||
                       tile.State == TileState.placementPreview ||
                       tile.State == TileState.stackPreview;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool IsPlayableGameReady()
        {
            if (NativeLoadingSignalSeen &&
                (NativeLoadingInProgress || Time.unscaledTime < NativeLoadingReadyTime))
            {
                return false;
            }

            TilePlacer tilePlacer = CachedTilePlacer;
            if (tilePlacer != null && tilePlacer.isActiveAndEnabled &&
                IsPlayableCurrentTile(tilePlacer.CurrentTile))
            {
                return true;
            }

            if (Time.unscaledTime < NextGameplayReadyProbeTime)
            {
                return false;
            }
            NextGameplayReadyProbeTime = Time.unscaledTime + 0.5f;
            TilePlacer[] tilePlacers = UnityEngine.Object.FindObjectsOfType<TilePlacer>();
            TilePlacer playableTilePlacer = null;
            if (tilePlacers != null)
            {
                foreach (TilePlacer candidate in tilePlacers)
                {
                    if (candidate != null && candidate.isActiveAndEnabled &&
                        IsPlayableCurrentTile(candidate.CurrentTile))
                    {
                        playableTilePlacer = candidate;
                        break;
                    }
                }
            }
            CachedTilePlacer = playableTilePlacer;
            if (playableTilePlacer == null)
            {
                GameplayReadyLogged = false;
                return false;
            }

            if (!GameplayReadyLogged)
            {
                GameplayReadyLogged = true;
                Tile currentTile = playableTilePlacer.CurrentTile;
                WriteSessionEvent(
                    "gameplay_ready",
                    $"\"tileSeed\":{currentTile.Seed}," +
                    $"\"tileState\":{JsonString(currentTile.State.ToString())}," +
                    $"\"tilePlacerCount\":{(tilePlacers == null ? 0 : tilePlacers.Length)}");
            }
            return true;
        }

        private static int PreviewRetries93, OpeningRetries93;
        private static World PreviewWorld93;

        private static bool PreviewMatches93(TilePlacer placer,Tile tile,TileSlot slot)
        {
            if (PreviewWorld93==null || PreviewWorld93.GetTile(slot.GridPos)!=tile ||
                placer.CurrentTileSlot!=slot || tile.GridPos!=slot.GridPos ||
                tile.NeighborTiles==null || slot.NeighborTiles==null) return false;
            for(int d=0;d<6;d++)
            {
                var expected=slot.NeighborTiles[d];
                if(expected!=null && HiddenPreplacedTiles.Contains(expected)) continue;
                var at=OffsetV3(slot.GridPos,V3DQ[d],V3DR[d]);
                if(tile.NeighborTiles[d]!=expected || PreviewWorld93.GetTile(at)!=expected ||
                   (expected!=null && expected.GridPos!=at)) return false;
            }
            return true;
        }

        private static void ProcessAutoPlacement()
        {
            if (!AutoPlacementEnabled || !IsEnabled)
            {
                return;
            }

            if (CachedTilePlacer == null)
            {
                CachedTilePlacer = UnityEngine.Object.FindObjectOfType<TilePlacer>();
            }
            TilePlacer tilePlacer = CachedTilePlacer;
            if (tilePlacer == null || !IsPlayableCurrentTile(tilePlacer.CurrentTile))
            {
                return;
            }

            if (CommittedAutoTileAwaitingAdvance != null)
            {
                if (tilePlacer.CurrentTile != CommittedAutoTileAwaitingAdvance)
                {
                    WriteSessionEvent(
                        "auto_committed_tile_advanced",
                        $"\"tileSeed\":{CommittedAutoTileAwaitingAdvance.Seed}," +
                        $"\"placedTiles\":{GetCurrentPlacedTileCount()}," +
                        $"\"nextTileSeed\":{tilePlacer.CurrentTile.Seed}");
                    CommittedAutoTileAwaitingAdvance = null;
                    CommittedAutoAdvanceDeadline = 0f;
                    CommittedAutoPlacedCount = 0;
                    CurrentRecommendation = null;
                    NextAutoPlacementTime = Time.unscaledTime + 0.45f;
                    return;
                }
                if (Time.unscaledTime < CommittedAutoAdvanceDeadline)
                {
                    return;
                }

                // Never submit a tile twice after placement score/state already
                // confirmed the first commit. Stop auto mode instead of corrupting
                // the run if the game's event chain still did not advance the tile.
                WriteSessionEvent(
                    "auto_committed_tile_stalled",
                    $"\"tileSeed\":{CommittedAutoTileAwaitingAdvance.Seed}," +
                    $"\"placedTiles\":{GetCurrentPlacedTileCount()}," +
                    $"\"placedTilesAtCommit\":{CommittedAutoPlacedCount}");
                SetAutoPlacement(false, "committed_tile_did_not_advance");
                return;
            }

            if (PendingAutoTile != null)
            {
                if (tilePlacer.CurrentTile != PendingAutoTile)
                {
                    PendingAutoTile = null;
                    PendingAutoRecommendation = null;
                    AutoPlacementPreparing = false;
                    UpdateAutoStatusText();
                    NextAutoPlacementTime = Time.unscaledTime + 0.45f;
                    return;
                }
                if (Time.unscaledTime < PendingAutoPlacementTime)
                {
                    return;
                }

                Tile tileToPlace = PendingAutoTile;
                RecommendationCandidate recommendation = PendingAutoRecommendation;
                if (recommendation?.Slot != null && recommendation.Slot.IsValid &&
                    (tileToPlace.RotationIndex != recommendation.TargetRotation ||
                     !PreviewMatches93(tilePlacer,tileToPlace,recommendation.Slot)))
                {
                    int actualRotation = tileToPlace.RotationIndex;
                    if (++PreviewRetries93>3)
                    {
                        PreviewRetries93=0;
                        PendingAutoTile=null;
                        PendingAutoRecommendation=null;
                        AutoPlacementPreparing=false;
                        InvalidateAutoRecommendationAndRefresh(tilePlacer,tileToPlace,"preview_changed");
                        return;
                    }
                    tilePlacer.ShowPreviewTileAt(recommendation.Slot);
                    tilePlacer.RotatePreviewTileTo(recommendation.TargetRotation, true);
                    PendingAutoPlacementTime =
                        Time.unscaledTime + AutoRotationSettleDelay;
                    WriteSessionEvent(
                        "auto_wait_rotation",
                        $"\"tileSeed\":{tileToPlace.Seed}," +
                        $"\"actualRotation\":{actualRotation}," +
                        $"\"targetRotation\":{recommendation.TargetRotation}");
                    return;
                }
                PreviewRetries93=0;
                PendingAutoTile = null;
                PendingAutoRecommendation = null;
                AutoPlacementPreparing = false;
                UpdateAutoStatusText();
                if (recommendation?.Slot == null || !recommendation.Slot.IsValid)
                {
                    WriteSessionEvent(
                        "auto_blocked",
                        $"\"reason\":\"slot_invalid\",\"tileSeed\":{tileToPlace.Seed}");
                    InvalidateAutoRecommendationAndRefresh(
                        tilePlacer,
                        tileToPlace,
                        "slot_invalid");
                    return;
                }

                bool targetRotationValid = false;
                try
                {
                    targetRotationValid = TileFitter.TileFitsInSlotAtRotation(
                        tileToPlace,
                        recommendation.Slot,
                        recommendation.TargetRotation);
                }
                catch (Exception exception)
                {
                    WriteSessionEvent(
                        "auto_validation_error",
                        $"\"type\":{JsonString(exception.GetType().Name)}," +
                        $"\"message\":{JsonString(exception.Message)}");
                }
                if (!targetRotationValid)
                {
                    WriteSessionEvent(
                        "auto_blocked",
                        $"\"reason\":\"target_rotation_invalid\"," +
                        $"\"tileSeed\":{tileToPlace.Seed}," +
                        $"\"rotation\":{recommendation.TargetRotation}");
                    InvalidateAutoRecommendationAndRefresh(
                        tilePlacer,
                        tileToPlace,
                        "target_rotation_invalid");
                    return;
                }

                int scoreBefore = GetCurrentScore();
                int stackBefore = GetCurrentStackHeight();
                int placedTilesBefore = GetCurrentPlacedTileCount();
                WriteSessionEvent(
                    "auto_place",
                    $"\"v9Frame\":{frame9},\"v9Epoch\":{epoch9},\"placedBefore\":{placedTilesBefore}," +
                    $"\"sequence\":{AutoPlacementSequence + 1},\"tileSeed\":{tileToPlace.Seed}," +
                    $"\"decisionPolicy\":{JsonString(recommendation.AppliedPolicy ?? "legacy")},\"modelId\":{JsonString(recommendation.AppliedModel ?? "")}," +
                    $"\"x\":{recommendation.Slot.GridPos.x},\"y\":{recommendation.Slot.GridPos.y}," +
                    $"\"rotation\":{recommendation.TargetRotation}," +
                    $"\"actualRotation\":{tileToPlace.RotationIndex}," +
                    $"\"rotationSettleSeconds\":{AutoRotationSettleDelay:0.00}," +
                    $"\"matches\":{recommendation.MatchingEdges}," +
                    $"\"mismatches\":{recommendation.MismatchingEdges}," +
                        $"\"fallback\":{(recommendation.IsFallback ? "true" : "false")}," +
                        $"\"emergencyNativeFallback\":{(recommendation.IsEmergencyNativeFallback ? "true" : "false")}," +
                    $"\"water\":{recommendation.WaterConnections},\"tracks\":{recommendation.TrainTrackConnections}," +
                    $"\"commonConnections\":{recommendation.CommonGroupConnections}," +
                    $"\"villageConnections\":{recommendation.VillageConnections}," +
                    $"\"clusterMerges\":{recommendation.ClusterMergeCount}," +
                    $"\"clusterSizeScore\":{recommendation.ClusterSizeScore}," +
                    $"\"groupClosures\":{recommendation.ProjectedGroupClosures}," +
                    $"\"nearGroupClosures\":{recommendation.NearGroupClosures}," +
                        $"\"questProgress\":{recommendation.QuestProgress}," +
                        $"\"questCompletions\":{recommendation.QuestCompletions}," +
                        $"\"stationTile\":{(recommendation.IsUniversalStationTile ? "true" : "false")}," +
                        $"\"hardPathQuestProgress\":{recommendation.HardPathQuestProgress}," +
                        $"\"hardPathQuestCompletions\":{recommendation.HardPathQuestCompletions}," +
                        $"\"lostPerfectTiles\":{recommendation.LostPerfectTiles}," +
                        $"\"cleanAlternatives\":{recommendation.CleanAlternatives}," +
                        $"\"bestCleanYield\":{recommendation.BestCleanYield}," +
                        $"\"projectedPerfectTileRewards\":{recommendation.ProjectedPerfectTileRewards}," +
                        $"\"projectedQuestTileRewards\":{recommendation.ProjectedQuestTileRewards}," +
                        $"\"projectedFlagTileRewards\":{recommendation.ProjectedFlagTileRewards}," +
                        $"\"projectedTileYield\":{recommendation.ProjectedTileYield}," +
                        $"\"similarQuests\":{recommendation.ConnectedSimilarQuests}," +
                        $"\"connectedFlags\":{recommendation.ConnectedFlagQuests}," +
                        $"\"riverPathConnections\":{recommendation.RiverConnections}," +
                        $"\"trackPathConnections\":{recommendation.TrackPathConnections}," +
                        $"\"openRiverEdges\":{recommendation.OpenRiverEdges}," +
                        $"\"openTrackEdges\":{recommendation.OpenTrainTrackEdges}," +
                        $"\"mainBodyDistance\":{recommendation.MainBodyDistance}," +
                        $"\"hardPathScore\":{recommendation.HardPathScore}," +
                        $"\"hardPathFlexibleSideOpenEdges\":{recommendation.HardPathFlexibleSideOpenEdges}," +
                        $"\"hardPathFixedSideOpenEdges\":{recommendation.HardPathFixedSideOpenEdges}," +
                        $"\"hardPathOpenEndpointCount\":{recommendation.HardPathOpenEndpointCount}," +
                        $"\"hardPathMinimumForwardOpenSlots\":{recommendation.HardPathMinimumForwardOpenSlots}," +
                        $"\"hardPathTotalForwardOpenSlots\":{recommendation.HardPathTotalForwardOpenSlots}," +
                        $"\"nearbyOpenRiverEnds\":{recommendation.NearbyOpenRiverEnds}," +
                        $"\"nearbyOpenTrackEnds\":{recommendation.NearbyOpenTrackEnds}," +
                        $"\"hardEndpointCrowding\":{recommendation.HardEndpointCrowding}," +
                        $"\"hardEndpointComplexityPenalty\":{recommendation.HardEndpointComplexityPenalty}," +
                        $"\"bridgeReadyRiverLinks\":{recommendation.BridgeReadyRiverLinks}," +
                        $"\"bridgeReadyTrackLinks\":{recommendation.BridgeReadyTrackLinks}," +
                        $"\"bridgeReadyVillageLinks\":{recommendation.BridgeReadyVillageLinks}," +
                    $"\"existingExactQuestFailures\":{recommendation.ExistingExactQuestFailures}," +
                    $"\"flagClosures\":{recommendation.FlagClosures}," +
                    $"\"doomedQuests\":{recommendation.DoomedQuestCount}," +
                    $"\"questFailures\":{recommendation.QuestFailures}," +
                    $"\"questOpenEdges\":{recommendation.QuestOpenEdges}," +
                    $"\"questRequiredOpenEdges\":{recommendation.QuestRequiredOpenEdges}," +
                    $"\"questSpaceRisks\":{recommendation.QuestSpaceRisks}," +
                    $"\"questOpenEdgeReduction\":{recommendation.QuestOpenEdgeReduction}," +
                    $"\"questOpenEdgeGrowth\":{recommendation.QuestOpenEdgeGrowth}," +
                    $"\"questPrematureOpenEdgeReduction\":{recommendation.QuestPrematureOpenEdgeReduction}," +
                    $"\"spaciousRegionReductionExemption\":{recommendation.SpaciousRegionReductionExemption}," +
                    $"\"bridgeReadySpaciousRegionLinks\":{recommendation.BridgeReadySpaciousRegionLinks}," +
                    $"\"multiFlagOpenEdgeReduction\":{recommendation.MultiFlagOpenEdgeReduction}," +
                    $"\"hardPathMultiFlagOpenEdgeReduction\":{recommendation.HardPathMultiFlagOpenEdgeReduction}," +
                    $"\"newQuestTile\":{(recommendation.IsNewQuestTile ? "true" : "false")}," +
                    $"\"newQuestFailures\":{recommendation.NewQuestFailures}," +
                    $"\"newQuestPredictedValue\":{recommendation.NewQuestPredictedValue}," +
                    $"\"newQuestTargetValue\":{recommendation.NewQuestTargetValue}," +
                    $"\"newQuestSummary\":{JsonString(recommendation.NewQuestSummary)}," +
                    $"\"newQuestOutwardOpenDirections\":{recommendation.NewQuestOutwardOpenDirections}," +
                    $"\"newQuestWatchDirectionCount\":{recommendation.NewQuestWatchDirectionCount}," +
                    $"\"newQuestPeripheralOpenNeighbors\":{recommendation.NewQuestPeripheralOpenNeighbors}," +
                    $"\"newQuestForwardOpenSlots\":{recommendation.NewQuestForwardOpenSlots}," +
                    $"\"newQuestOutwardScore\":{recommendation.NewQuestOutwardScore}," +
                    $"\"commonExpansionQuest\":{(recommendation.IsCommonExpansionQuestTile ? "true" : "false")}," +
                    $"\"newQuestOrdinaryAnchorLinks\":{recommendation.NewQuestOrdinaryAnchorLinks}," +
                    $"\"newQuestOrdinaryAnchorOpenEdges\":{recommendation.NewQuestOrdinaryAnchorOpenEdges}," +
                    $"\"frontierScore\":{recommendation.FrontierScore}," +
                    $"\"frontierFillabilityScore\":{recommendation.FrontierFillabilityScore}," +
                    $"\"twoRingFillabilityPermille\":{recommendation.TwoRingFillabilityPermille}," +
                    $"\"twoRingMinimumFillabilityPermille\":{recommendation.TwoRingMinimumFillabilityPermille}," +
                    $"\"twoRingFillabilitySlots\":{recommendation.TwoRingFillabilitySlots}," +
                    $"\"tileFrequencyObservations\":{ObservedTileCount}," +
                        $"\"frontierGrassSlots\":{recommendation.FrontierGrassSlots}," +
                        $"\"frontierSimpleSlots\":{recommendation.FrontierSimpleSlots}," +
                        $"\"frontierTwoTypeSlots\":{recommendation.FrontierTwoTypeSlots}," +
                        $"\"frontierComplexSlots\":{recommendation.FrontierComplexSlots}," +
                    $"\"exposedWaterEdges\":{recommendation.ExposedWaterEdges}," +
                    $"\"exposedTrackEdges\":{recommendation.ExposedTrainTrackEdges}," +
                    $"\"immediateScore\":{recommendation.ImmediateScore}," +
                    $"\"lookaheadScore\":{recommendation.LookaheadScore}," +
                    $"\"futureDepth\":{recommendation.FutureTilesConsidered}," +
                    $"\"futurePlan\":{JsonString(recommendation.FuturePlan)}," +
                    $"\"gameScoreBefore\":{scoreBefore},\"stackBefore\":{stackBefore}");
                try
                {
                    AutoPlacementSequence++;
                    long stamp=System.Diagnostics.Stopwatch.GetTimestamp();
                    tilePlacer.PlaceCurrentTile(recommendation.Slot);
                    AutoSeconds=LastAutoStamp!=0 && placedTilesBefore==LastAutoCount+1
                        ? (stamp-LastAutoStamp)/(double)System.Diagnostics.Stopwatch.Frequency : 0;
                    LastAutoStamp=stamp;
                    LastAutoCount=placedTilesBefore;
                }
                catch (Exception exception)
                {
                    AutoPlacementFailureStreak++;
                    int placedTilesAfter = GetCurrentPlacedTileCount();
                    bool tileReportsPlaced = false;
                    try
                    {
                        tileReportsPlaced = tileToPlace != null &&
                                            tileToPlace.State == TileState.placed;
                    }
                    catch (Exception)
                    {
                        tileReportsPlaced = false;
                    }
                    bool placementCommitted = placedTilesAfter > placedTilesBefore ||
                                              tileReportsPlaced;
                    WriteSessionEvent(
                        "auto_error",
                        $"\"type\":{JsonString(exception.GetType().FullName)}," +
                        $"\"message\":{JsonString(exception.Message)}," +
                        $"\"stackTrace\":{JsonString(exception.ToString())}," +
                        $"\"placementCommitted\":{(placementCommitted ? "true" : "false")}," +
                        $"\"placedTilesBefore\":{placedTilesBefore}," +
                        $"\"placedTilesAfter\":{placedTilesAfter}," +
                        $"\"failureStreak\":{AutoPlacementFailureStreak}");
                    if (placementCommitted)
                    {
                        CurrentRecommendation = null;
                        LastNoRecommendationTile = null;
                        CommittedAutoTileAwaitingAdvance = tileToPlace;
                        CommittedAutoPlacedCount = placedTilesAfter;
                        CommittedAutoAdvanceDeadline = Time.unscaledTime + 1.5f;
                        NextAutoPlacementTime = CommittedAutoAdvanceDeadline;
                        WriteSessionEvent(
                            "auto_place_committed_after_exception",
                            $"\"tileSeed\":{tileToPlace.Seed}," +
                            $"\"x\":{recommendation.Slot.GridPos.x}," +
                            $"\"y\":{recommendation.Slot.GridPos.y}," +
                            $"\"placedTiles\":{placedTilesAfter}");
                        return;
                    }

                    // No irreversible state change: this was a genuine failed attempt,
                    // so it is safe to discard the stale recommendation and rescan.
                    InvalidateAutoRecommendationAndRefresh(
                        tilePlacer,
                        tileToPlace,
                        "placement_exception");
                    return;
                }
                AutoPlacementFailureStreak = 0;
                NextAutoPlacementTime = Time.unscaledTime + 0.7f;
                return;
            }

            if (Time.unscaledTime < NextAutoPlacementTime)
            {
                return;
            }

            Tile currentTile = tilePlacer.CurrentTile;
            RecommendationCandidate currentRecommendation = CurrentRecommendation;
            if(SegmentMode && GetCurrentPlacedTileCount()==0 &&
               (id5==null || currentRecommendation?.AppliedPolicy!="V9.3" ||
                currentRecommendation.Tile!=currentTile))
            {
                if(++OpeningRetries93<=20)
                {
                    if(id5!=null) RefreshAutoRecommendation(tilePlacer,currentTile,"await_v93_opening");
                    NextAutoPlacementTime=Time.unscaledTime+.35f;
                    return;
                }
                OpeningRetries93=0;
                SetAutoPlacement(false,"v93_opening_unavailable");
                return;
            }
            OpeningRetries93=0;
            if (currentRecommendation == null ||
                currentRecommendation.Tile != currentTile ||
                currentRecommendation.Slot == null)
            {
                if (LastNoRecommendationTile != currentTile)
                {
                    LastNoRecommendationTile = currentTile;
                    NoRecommendationSince = Time.unscaledTime;
                    AutoRecoveryAttempts = 0;
                    WriteSessionEvent(
                        "no_recommendation",
                        $"\"tileSeed\":{currentTile.Seed},\"score\":{GetCurrentScore()}," +
                        $"\"stackHeight\":{GetCurrentStackHeight()}");
                }

                AutoRecoveryAttempts++;
                RefreshAutoRecommendation(tilePlacer, currentTile, "no_recommendation");
                currentRecommendation = CurrentRecommendation;
                if (currentRecommendation == null ||
                    currentRecommendation.Tile != currentTile ||
                    currentRecommendation.Slot == null)
                {
                    float stalledSeconds = Math.Max(0f, Time.unscaledTime - NoRecommendationSince);
                    if (stalledSeconds >= 1.0f)
                    {
                        currentRecommendation = BuildRuntimeEmergencyRecommendation(currentTile);
                        if (currentRecommendation != null)
                        {
                            CurrentRecommendation = currentRecommendation;
                        }
                    }
                }
                if (currentRecommendation != null &&
                    currentRecommendation.Tile == currentTile &&
                    currentRecommendation.Slot != null)
                {
                    LastNoRecommendationTile = null;
                    NoRecommendationSince = 0f;
                    AutoRecoveryAttempts = 0;
                    PendingAutoTile = currentTile;
                    PendingAutoRecommendation = currentRecommendation;
                    PendingAutoPlacementTime =
                        Time.unscaledTime + AutoRotationSettleDelay;
                    AutoPlacementPreparing = true;
                    UpdateAutoStatusText();
                    tilePlacer.ShowPreviewTileAt(currentRecommendation.Slot);
                    tilePlacer.RotatePreviewTileTo(currentRecommendation.TargetRotation, true);
                    return;
                }
                NextAutoPlacementTime = Time.unscaledTime + 0.35f;
                return;
            }

            LastNoRecommendationTile = null;
            NoRecommendationSince = 0f;
            AutoRecoveryAttempts = 0;
            PendingAutoTile = currentTile;
            PendingAutoRecommendation = currentRecommendation;
            PendingAutoPlacementTime =
                Time.unscaledTime + AutoRotationSettleDelay;
            AutoPlacementPreparing = true;
            UpdateAutoStatusText();
            tilePlacer.ShowPreviewTileAt(currentRecommendation.Slot);
            tilePlacer.RotatePreviewTileTo(currentRecommendation.TargetRotation, true);
        }

        private static int GetPerfectMatchCountForRotation(TileSlot slot, Tile tile, int rot)
        {
            int matchingEdges = 0;
            for (int i = 0; i < 6; i++)
            {
                int directionIndex = (i - rot + 6) % 6;
                Tile neighbor = slot.NeighborTiles[i];
                if (neighbor == null)
                {
                    continue;
                }

                // Unrevealed preplaced tiles are real QuestTile instances, but their
                // edge groups may be hidden until the player connects to them. Treat
                // those edges as wildcards without changing how ordinary null/grass
                // edges are evaluated.
                if (HiddenPreplacedTiles.Contains(neighbor))
                {
                    matchingEdges++;
                    continue;
                }

                GroupType groupType = tile.GetElementGroup(directionIndex, Space.World)?.GroupType;
                GroupType neighborGroupType = neighbor.GetElementGroup((i + 3) % 6, Space.World)?.GroupType;
                if (groupType == neighborGroupType)
                {
                    matchingEdges++;
                }
                else if (groupType != null && neighborGroupType != null &&
                         (groupType == neighbor.GetElementGroup((i + 3) % 6, Space.World, groupType)?.GroupType ||
                          neighborGroupType == tile.GetElementGroup(directionIndex, Space.World, neighborGroupType)?.GroupType))
                {
                    matchingEdges++;
                }
                else if ((tile.GetHybridEdges(directionIndex, Space.World).Count > 0 && neighborGroupType == null) ||
                         (neighbor.GetHybridEdges((i + 3) % 6, Space.World).Count > 0 && groupType == null))
                {
                    matchingEdges++;
                }
                else
                {
                    return -1;
                }
            }

            return matchingEdges;
        }

        private static int GetBestPerfectMatchCount(TileSlot slot, Tile tile)
        {
            int bestMatchCount = -1;
            for (int i = 0; i < 6; i++)
            {
                int matchCount = GetPerfectMatchCountForRotation(slot, tile, i);
                if (matchCount > bestMatchCount)
                {
                    bestMatchCount = matchCount;
                }
            }

            return bestMatchCount;
        }

        private static bool EdgesMatch(
            Tile first,
            int firstDirection,
            Tile second,
            int secondDirection,
            out bool isUnknown)
        {
            isUnknown = HiddenPreplacedTiles.Contains(first) || HiddenPreplacedTiles.Contains(second);
            if (isUnknown)
            {
                return true;
            }

            if (first == null || second == null)
            {
                return false;
            }

            // Mirror the game's MatchingTileEdgeCount rules. Adaptive station
            // edges can supply water or train tracks through the requested-type
            // overload, while their hybrid segment also matches ordinary grass.
            GroupType firstGroupType =
                first.GetElementGroup(firstDirection, Space.World)?.GroupType;
            GroupType secondGroupType =
                second.GetElementGroup(secondDirection, Space.World)?.GroupType;
            bool firstStation = IsUniversalStationEdge(first, firstDirection);
            bool secondStation = IsUniversalStationEdge(second, secondDirection);
            bool firstWater = EdgeHasGroupType(first, firstDirection, GroupTypeId.Water);
            bool secondWater = EdgeHasGroupType(second, secondDirection, GroupTypeId.Water);
            bool firstTracks = EdgeHasGroupType(first, firstDirection, GroupTypeId.TrainTracks);
            bool secondTracks = EdgeHasGroupType(second, secondDirection, GroupTypeId.TrainTracks);
            bool firstLake = IsLakeEdge(first, firstDirection);
            bool secondLake = IsLakeEdge(second, secondDirection);

            // GroupTypeId exposes only Water. Hybrid metadata distinguishes a lake
            // shoreline from a constrained river edge.
            if (firstStation || secondStation)
            {
                if (firstStation && secondStation)
                {
                    return true;
                }
                GroupType otherGroup = firstStation ? secondGroupType : firstGroupType;
                bool otherWater = firstStation ? secondWater : firstWater;
                bool otherTracks = firstStation ? secondTracks : firstTracks;
                return otherGroup == null || otherWater || otherTracks;
            }
            if (firstLake || secondLake)
            {
                if (firstLake && secondLake)
                {
                    return true;
                }
                GroupType otherGroup = firstLake ? secondGroupType : firstGroupType;
                bool otherWater = firstLake ? secondWater : firstWater;
                return otherGroup == null || otherWater;
            }
            if (firstGroupType == secondGroupType)
            {
                return true;
            }
            if (firstGroupType != null && secondGroupType != null)
            {
                GroupType firstTypeSuppliedBySecond =
                    second.GetElementGroup(
                        secondDirection,
                        Space.World,
                        firstGroupType)?.GroupType;
                GroupType secondTypeSuppliedByFirst =
                    first.GetElementGroup(
                        firstDirection,
                        Space.World,
                        secondGroupType)?.GroupType;
                if (firstGroupType == firstTypeSuppliedBySecond ||
                    secondGroupType == secondTypeSuppliedByFirst)
                {
                    return true;
                }
            }

            return (first.GetHybridEdges(firstDirection, Space.World).Count > 0 &&
                    secondGroupType == null) ||
                   (second.GetHybridEdges(secondDirection, Space.World).Count > 0 &&
                    firstGroupType == null);
        }

        private static List<GroupType> GetEdgeGroupTypes(Tile tile, int direction)
        {
            List<GroupType> result = new List<GroupType>();
            if (tile == null)
            {
                return result;
            }

            List<GroupType> edgeTypes = tile.GetEdgeTypes(direction, Space.World, TileEdgeType.Any);
            if (edgeTypes != null)
            {
                foreach (GroupType groupType in edgeTypes)
                {
                    if (groupType == null)
                    {
                        continue;
                    }
                    bool duplicate = false;
                    foreach (GroupType existing in result)
                    {
                        if (existing != null && existing.id == groupType.id)
                        {
                            duplicate = true;
                            break;
                        }
                    }
                    if (!duplicate)
                    {
                        result.Add(groupType);
                    }
                }
            }

            GroupType primary = tile.GetElementGroup(direction, Space.World)?.GroupType;
            if (primary != null)
            {
                bool hasPrimary = false;
                foreach (GroupType existing in result)
                {
                    if (existing != null && existing.id == primary.id)
                    {
                        hasPrimary = true;
                        break;
                    }
                }
                if (!hasPrimary)
                {
                    result.Add(primary);
                }
            }
            return result;
        }

        private static bool EdgeHasGroupType(Tile tile, int direction, GroupTypeId groupTypeId)
        {
            foreach (GroupType groupType in GetEdgeGroupTypes(tile, direction))
            {
                if (groupType != null && groupType.id == groupTypeId)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsUniversalStationEdge(Tile tile, int direction)
        {
            if (tile == null)
            {
                return false;
            }
            try
            {
                if (tile.GetHybridEdges(direction, Space.World).Count == 0)
                {
                    return false;
                }

                bool adaptiveWater = EdgeHasGroupType(
                    tile,
                    direction,
                    GroupTypeId.Water);
                bool adaptiveTracks = EdgeHasGroupType(
                    tile,
                    direction,
                    GroupTypeId.TrainTracks);
                Dictionary<GroupType, int> adaptiveEdges = tile.AdaptiveEdges;
                if (adaptiveEdges != null)
                {
                    foreach (GroupType groupType in adaptiveEdges.Keys)
                    {
                        adaptiveWater |= IsGroupType(groupType, GroupTypeId.Water);
                        adaptiveTracks |= IsGroupType(groupType, GroupTypeId.TrainTracks);
                    }
                }
                return adaptiveWater && adaptiveTracks;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool IsLakeEdge(Tile tile, int direction)
        {
            if (tile == null || IsUniversalStationEdge(tile, direction))
            {
                return false;
            }
            try
            {
                return EdgeHasGroupType(tile, direction, GroupTypeId.Water) &&
                       tile.GetHybridEdges(direction, Space.World).Count > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool IsHardConstrainedEdge(Tile tile, int direction)
        {
            if (HasPolicy && (IsUniversalStationEdge(tile, direction) || IsLakeEdge(tile, direction)))
                return false; // Native fitter and directional requirements have already passed.
            return IsUniversalStationEdge(tile, direction) ||
                   EdgeHasGroupType(tile, direction, GroupTypeId.Water) ||
                   EdgeHasGroupType(tile, direction, GroupTypeId.TrainTracks);
        }

        private static bool IsFlexibleHardPathSideEdge(Tile tile, int direction)
        {
            if (tile == null)
            {
                return true;
            }
            if (IsUniversalStationEdge(tile, direction) || IsLakeEdge(tile, direction))
            {
                return true;
            }
            try
            {
                // A null primary element group is the game's ordinary grass edge.
                // Forest, village, agriculture and other concrete groups remain
                // fixed side requirements around a river/rail extension.
                return tile.GetElementGroup(direction, Space.World)?.GroupType == null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool NativeConstrainedEdgesCompatible(
            Tile first,
            int firstDirection,
            Tile second,
            int secondDirection)
        {
            if (first == null || second == null ||
                HiddenPreplacedTiles.Contains(first) ||
                HiddenPreplacedTiles.Contains(second))
            {
                return true;
            }
            try
            {
                List<GroupType> firstRequired =
                    first.GetEdgeTypes(firstDirection, Space.World, TileEdgeType.NonHybrid);
                List<GroupType> secondRequired =
                    second.GetEdgeTypes(secondDirection, Space.World, TileEdgeType.NonHybrid);
                List<GroupType> firstSupplied =
                    first.GetEdgeTypes(firstDirection, Space.World, TileEdgeType.Any);
                List<GroupType> secondSupplied =
                    second.GetEdgeTypes(secondDirection, Space.World, TileEdgeType.Any);
                foreach (GroupType required in firstRequired)
                {
                    if (required != null && required.constraining &&
                        !secondSupplied.Contains(required))
                    {
                        return false;
                    }
                }
                foreach (GroupType required in secondRequired)
                {
                    if (required != null && required.constraining &&
                        !firstSupplied.Contains(required))
                    {
                        return false;
                    }
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool IsUniversalStationTile(Tile tile)
        {
            if (tile == null)
            {
                return false;
            }
            try
            {
                for (int direction = 0; direction < 6; direction++)
                {
                    if (!IsUniversalStationEdge(tile, direction))
                    {
                        return false;
                    }
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool IsUniversalStationTileCached(Tile tile)
        {
            if (tile == null)
            {
                return false;
            }
            bool cached;
            if (UniversalStationTileCache.TryGetValue(tile, out cached))
            {
                return cached;
            }
            cached = IsUniversalStationTile(tile);
            UniversalStationTileCache[tile] = cached;
            return cached;
        }

        private static bool IsGroupType(GroupType groupType, GroupTypeId expectedId)
        {
            return groupType != null && groupType.id == expectedId;
        }

        private static void ReportStrategyException(Exception exception)
        {
            if (LoggedStrategyException || exception == null)
            {
                return;
            }
            LoggedStrategyException = true;
            Instance?.Logger.LogWarning(
                "Clustering/quest scoring fell back to base matching: " + exception);
            WriteSessionEvent(
                "strategy_error",
                $"\"type\":{JsonString(exception.GetType().Name)}," +
                $"\"message\":{JsonString(exception.Message)}");
        }

        private static bool IsCommonGroupType(GroupType groupType)
        {
            return IsGroupType(groupType, GroupTypeId.Village) ||
                   IsGroupType(groupType, GroupTypeId.Forest) ||
                   IsGroupType(groupType, GroupTypeId.Agriculture);
        }

        private static bool SameGroupType(GroupType first, GroupType second)
        {
            return first != null && second != null && first.id == second.id;
        }

        private static bool ConnectsAnyWatchedGroup(
            SegmentConnectionInfo info,
            List<ElementGroup> watchedGroups)
        {
            if (info == null || watchedGroups == null)
            {
                return false;
            }
            foreach (ElementGroup neighborGroup in info.NeighborGroups)
            {
                if (neighborGroup == null)
                {
                    continue;
                }
                foreach (ElementGroup watchedGroup in watchedGroups)
                {
                    if (watchedGroup == neighborGroup ||
                        ElementGroupsShareSegment(watchedGroup, neighborGroup))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool ElementGroupsShareSegment(
            ElementGroup first,
            ElementGroup second)
        {
            if (first == null || second == null ||
                first.Segments == null || second.Segments == null)
            {
                return false;
            }
            foreach (ElementGroupSegment segment in first.Segments)
            {
                if (segment != null && second.Segments.Contains(segment))
                {
                    return true;
                }
            }
            return false;
        }

        private static int GetConditionContribution(
            QuestConditionWatcher conditionWatcher,
            SegmentConnectionInfo info,
            List<ElementGroup> watchedGroups,
            HashSet<ElementGroup> mergedGroupsCounted)
        {
            if (conditionWatcher == null || info?.Segment == null)
            {
                return 0;
            }
            GroupType conditionGroupType = conditionWatcher.GroupType ?? conditionWatcher.Condition?.groupType;
            if (conditionGroupType != null && !SameGroupType(conditionGroupType, info.GroupType))
            {
                return 0;
            }

            QuestCondition condition = conditionWatcher.Condition;
            if (condition == null)
            {
                return 0;
            }
            if (condition.conditionType == QuestConditionType.CloseGroup)
            {
                return info.ProjectedOpenEdges == 0 ? 1 : 0;
            }
            if (condition.conditionType == QuestConditionType.CountSegments)
            {
                ElementGroup candidateGroup = info.Segment.ElementGroup;
                int segmentCount = 0;
                if (candidateGroup?.Segments != null && candidateGroup.Segments.Count > 0)
                {
                    if (mergedGroupsCounted == null || mergedGroupsCounted.Add(candidateGroup))
                    {
                        // Connecting any segment attaches the candidate tile's entire
                        // internally connected group, not just the edge segment that
                        // touched the old quest group.
                        segmentCount += candidateGroup.Segments.Count;
                    }
                }
                else
                {
                    segmentCount = 1;
                }
                foreach (ElementGroup neighborGroup in info.NeighborGroups)
                {
                    if (neighborGroup != null &&
                        (watchedGroups == null || !watchedGroups.Contains(neighborGroup)) &&
                        (mergedGroupsCounted == null || mergedGroupsCounted.Add(neighborGroup)))
                    {
                        segmentCount += neighborGroup.Segments?.Count ?? 0;
                    }
                }
                return segmentCount;
            }
            if (condition.conditionType == QuestConditionType.CountElements)
            {
                ElementType elementType = conditionWatcher.ElementType;
                int elementCount;
                int totalElements = 0;
                ElementGroup candidateGroup = info.Segment.ElementGroup;
                if (elementType != null && candidateGroup?.Elements != null)
                {
                    if ((mergedGroupsCounted == null || mergedGroupsCounted.Add(candidateGroup)) &&
                        candidateGroup.Elements.TryGetValue(elementType, out elementCount))
                    {
                        // Segment preview dictionaries may contain only the elements
                        // rendered on that edge. Native merging contributes the whole
                        // tile-side ElementGroup, which is what exact quests count.
                        totalElements += elementCount;
                    }
                }
                else if (elementType != null &&
                         info.Segment.Elements != null &&
                         info.Segment.Elements.TryGetValue(elementType, out elementCount))
                {
                    totalElements += elementCount;
                }
                if (elementType != null)
                {
                    foreach (ElementGroup neighborGroup in info.NeighborGroups)
                    {
                        if (neighborGroup == null ||
                            (watchedGroups != null && watchedGroups.Contains(neighborGroup)) ||
                            (mergedGroupsCounted != null && !mergedGroupsCounted.Add(neighborGroup)) ||
                            neighborGroup.Elements == null)
                        {
                            continue;
                        }
                        if (neighborGroup.Elements.TryGetValue(elementType, out elementCount))
                        {
                            totalElements += elementCount;
                        }
                    }
                }
                return totalElements;
            }
            return 0;
        }

        private static int GetQuestOpenEdgeReserve(
            QuestConditionWatcher watcher,
            int remainingAfterPlacement)
        {
            if (watcher?.Condition == null || remainingAfterPlacement <= 0)
            {
                return 0;
            }

            switch (watcher.Condition.conditionType)
            {
                case QuestConditionType.CloseGroup:
                    return 1;
                case QuestConditionType.CountSegments:
                    if (remainingAfterPlacement >= 7) return 4;
                    if (remainingAfterPlacement >= 4) return 3;
                    if (remainingAfterPlacement >= 2) return 2;
                    return 1;
                case QuestConditionType.CountElements:
                    if (remainingAfterPlacement >= 15) return 4;
                    if (remainingAfterPlacement >= 8) return 3;
                    if (remainingAfterPlacement >= 3) return 2;
                    return 1;
                default:
                    return Math.Min(3, Math.Max(1, remainingAfterPlacement));
            }
        }

        private static bool IsConditionSatisfied(
            QuestConditionWatcher watcher,
            int contribution,
            out bool failed)
        {
            failed = false;
            QuestCondition condition = watcher?.Condition;
            if (watcher == null || condition == null)
            {
                return false;
            }
            if (condition.conditionType == QuestConditionType.CloseGroup)
            {
                return contribution > 0 || watcher.RemainingValue <= 0;
            }

            int predictedValue = watcher.CurrentValue + contribution;
            int targetValue = watcher.TargetValue;
            switch (condition.equalityComparer)
            {
                case EqualityComparison.Exactly:
                    failed = predictedValue > targetValue;
                    return predictedValue == targetValue;
                case EqualityComparison.FewerThan:
                    failed = predictedValue > targetValue;
                    return predictedValue <= targetValue;
                case EqualityComparison.MoreThan:
                    return predictedValue >= targetValue;
                default:
                    return watcher.RemainingValue <= contribution;
            }
        }

        private static List<int> GetNewQuestWatchDirections(QuestTile questTile, Quest quest)
        {
            if (questTile?.watchDirections != null && questTile.watchDirections.Count > 0)
            {
                return questTile.watchDirections;
            }
            if (quest?.defaultWatchDirections != null && quest.defaultWatchDirections.Count > 0)
            {
                return quest.defaultWatchDirections;
            }
            return new List<int>();
        }

        private static bool IsCommonExpansionQuest(QuestTile questTile)
        {
            QuestWatcher watcher = questTile?.QuestWatcher;
            Quest quest = watcher?.CurrentQuest;
            if (watcher == null || quest?.conditions == null || quest.conditions.Count == 0)
            {
                return false;
            }

            bool foundCommonCondition = false;
            try
            {
                for (int index = 0; index < quest.conditions.Count; index++)
                {
                    QuestCondition condition = quest.conditions[index];
                    GroupType groupType = watcher.GetConditionWatcher(index)?.GroupType ??
                                          condition?.groupType;
                    if (groupType == null)
                    {
                        continue;
                    }
                    if (!IsCommonGroupType(groupType))
                    {
                        return false;
                    }
                    foundCommonCondition = true;
                }
            }
            catch (Exception)
            {
                return false;
            }
            return foundCommonCondition;
        }

        private static int CountNewQuestOrdinaryAnchorLinks(
            RecommendationCandidate candidate,
            QuestTile questTile)
        {
            if (candidate?.Slot?.NeighborTiles == null || questTile == null)
            {
                return 0;
            }

            int links = 0;
            for (int worldDirection = 0; worldDirection < 6; worldDirection++)
            {
                Tile neighbor = candidate.Slot.NeighborTiles[worldDirection];
                if (neighbor == null || neighbor is QuestTile ||
                    HiddenPreplacedTiles.Contains(neighbor))
                {
                    continue;
                }

                int questDirection =
                    (worldDirection - candidate.TargetRotation + 6) % 6;
                int neighborDirection = (worldDirection + 3) % 6;
                bool commonTypeLink = false;
                try
                {
                    foreach (GroupType questType in GetEdgeGroupTypes(
                                 questTile,
                                 questDirection))
                    {
                        if (!IsCommonGroupType(questType))
                        {
                            continue;
                        }
                        foreach (GroupType neighborType in GetEdgeGroupTypes(
                                     neighbor,
                                     neighborDirection))
                        {
                            if (SameGroupType(questType, neighborType))
                            {
                                commonTypeLink = true;
                                break;
                            }
                        }
                        if (commonTypeLink)
                        {
                            break;
                        }
                    }
                }
                catch (Exception)
                {
                    commonTypeLink = false;
                }

                if (commonTypeLink)
                {
                    links++;
                }
            }
            return links;
        }

        private static void EvaluateNewQuestOutwardPlacement(
            RecommendationCandidate candidate,
            QuestTile questTile,
            BoardSnapshot board)
        {
            if (candidate == null || questTile == null || candidate.Slot?.NeighborTiles == null)
            {
                return;
            }

            candidate.IsCommonExpansionQuestTile = IsCommonExpansionQuest(questTile);
            if (candidate.IsCommonExpansionQuestTile)
            {
                candidate.NewQuestOrdinaryAnchorLinks =
                    CountNewQuestOrdinaryAnchorLinks(candidate, questTile);
                candidate.NewQuestOrdinaryAnchorOpenEdges =
                    candidate.CommonRegionOpenEdges;
            }

            int openNeighbors = 0;
            for (int direction = 0; direction < 6; direction++)
            {
                if (candidate.Slot.NeighborTiles[direction] == null)
                {
                    openNeighbors++;
                }
            }
            candidate.NewQuestPeripheralOpenNeighbors = openNeighbors;

            List<int> localWatchDirections = GetNewQuestWatchDirections(
                questTile,
                questTile.QuestWatcher?.CurrentQuest);
            HashSet<int> worldWatchDirections = new HashSet<int>();
            foreach (int localDirection in localWatchDirections)
            {
                worldWatchDirections.Add((localDirection + candidate.TargetRotation + 12) % 6);
            }
            candidate.NewQuestWatchDirectionCount = worldWatchDirections.Count;

            HashSet<Vector2Int> forwardOpenPositions = new HashSet<Vector2Int>();
            foreach (int worldDirection in worldWatchDirections)
            {
                if (candidate.Slot.NeighborTiles[worldDirection] != null)
                {
                    continue;
                }
                candidate.NewQuestOutwardOpenDirections++;

                Vector2Int forwardPosition;
                if (board == null ||
                    !TryGetNeighborPosition(
                        board,
                        candidate.Slot.GridPos,
                        worldDirection,
                        out forwardPosition))
                {
                    continue;
                }
                for (int surroundingDirection = 0; surroundingDirection < 6; surroundingDirection++)
                {
                    Vector2Int probe;
                    if (!TryGetNeighborPosition(
                        board,
                        forwardPosition,
                        surroundingDirection,
                        out probe))
                    {
                        continue;
                    }
                    if (probe == candidate.Slot.GridPos || board.RealTiles.ContainsKey(probe))
                    {
                        continue;
                    }
                    forwardOpenPositions.Add(probe);
                }
            }
            candidate.NewQuestForwardOpenSlots = forwardOpenPositions.Count;

            int blockedWatchDirections = Math.Max(
                0,
                candidate.NewQuestWatchDirectionCount - candidate.NewQuestOutwardOpenDirections);
            candidate.NewQuestOutwardScore =
                candidate.NewQuestOutwardOpenDirections * 600 +
                candidate.NewQuestForwardOpenSlots * 90 +
                candidate.NewQuestPeripheralOpenNeighbors * 100 -
                blockedWatchDirections * 500;
        }

        private static void AddNewQuestNeighborGroup(
            HashSet<ElementGroup> groups,
            Tile neighbor,
            int worldDirection,
            GroupType groupType)
        {
            if (groups == null || neighbor == null || HiddenPreplacedTiles.Contains(neighbor))
            {
                return;
            }
            ElementGroup group = neighbor.GetElementGroup(
                worldDirection,
                Space.World,
                groupType);
            if (group != null)
            {
                groups.Add(group);
            }
        }

        private static bool SharesNewQuestGroup(
            SegmentConnectionInfo info,
            HashSet<SegmentConnectionInfo> selectedInfos,
            HashSet<ElementGroup> selectedGroups)
        {
            if (info == null)
            {
                return false;
            }
            foreach (ElementGroup neighborGroup in info.NeighborGroups)
            {
                if (neighborGroup == null)
                {
                    continue;
                }
                if (selectedGroups.Contains(neighborGroup))
                {
                    return true;
                }
                foreach (SegmentConnectionInfo selectedInfo in selectedInfos)
                {
                    if (selectedInfo.NeighborGroups.Contains(neighborGroup))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static int GetNewQuestElementCount(
            ElementGroupSegment segment,
            ElementType elementType)
        {
            int count;
            return segment?.Elements != null &&
                   elementType != null &&
                   segment.Elements.TryGetValue(elementType, out count)
                ? count
                : 0;
        }

        private static int GetNewQuestElementCount(
            ElementGroup group,
            ElementType elementType)
        {
            int count;
            return group?.Elements != null &&
                   elementType != null &&
                   group.Elements.TryGetValue(elementType, out count)
                ? count
                : 0;
        }

        private static bool IsNewQuestConditionSatisfied(
            QuestCondition condition,
            int predictedValue,
            int targetValue,
            bool hasWatchedTargets,
            bool allWatchedGroupsClosed,
            out bool failed)
        {
            failed = false;
            if (condition == null)
            {
                return false;
            }
            if (condition.conditionType == QuestConditionType.CloseGroup)
            {
                return hasWatchedTargets && allWatchedGroupsClosed;
            }

            bool satisfied;
            switch (condition.equalityComparer)
            {
                case EqualityComparison.Exactly:
                    failed = predictedValue > targetValue;
                    satisfied = predictedValue == targetValue;
                    break;
                case EqualityComparison.FewerThan:
                    failed = predictedValue > targetValue;
                    satisfied = predictedValue <= targetValue;
                    break;
                case EqualityComparison.MoreThan:
                    satisfied = predictedValue >= targetValue;
                    break;
                default:
                    satisfied = predictedValue >= targetValue;
                    break;
            }
            if (hasWatchedTargets && allWatchedGroupsClosed && !satisfied)
            {
                failed = true;
            }
            return satisfied;
        }

        private static void EvaluateNewQuestTileStrategy(
            RecommendationCandidate candidate,
            QuestTile questTile,
            List<SegmentConnectionInfo> connectionInfos)
        {
            if (candidate == null || questTile == null)
            {
                return;
            }
            candidate.IsNewQuestTile = true;

            QuestWatcher questWatcher = questTile.QuestWatcher;
            Quest quest = questWatcher?.CurrentQuest;
            if (questWatcher == null || quest?.conditions == null)
            {
                candidate.NewQuestSummary = "\u6570\u636e\u672a\u5c31\u7eea";
                return;
            }

            List<ElementGroup> previewWatchedGroups;
            try
            {
                previewWatchedGroups = questWatcher.GetWatchedGroups() ?? new List<ElementGroup>();
            }
            catch (Exception)
            {
                previewWatchedGroups = new List<ElementGroup>();
            }

            WatchType watchType = quest.watchType;
            bool watchesQuestTile = watchType == null || watchType.watchOnQuestTile;
            bool watchesNeighborTile = watchType != null && watchType.watchOnNeighborTile;
            bool watchesWholeTile = watchType != null && watchType.watchWholeTile;
            List<int> watchDirections = GetNewQuestWatchDirections(questTile, quest);
            bool allConditionsSatisfied = true;
            bool questWouldFail = false;
            bool evaluatedAnyCondition = false;
            bool recordedPrimaryCount = false;
            bool evaluatedHardPathCondition = false;
            int closestRemainingAfterPlacement = int.MaxValue;
            StringBuilder summary = new StringBuilder();

            for (int conditionIndex = 0;
                 conditionIndex < quest.conditions.Count;
                 conditionIndex++)
            {
                QuestConditionWatcher conditionWatcher =
                    questWatcher.GetConditionWatcher(conditionIndex);
                QuestCondition condition = conditionWatcher?.Condition ?? quest.conditions[conditionIndex];
                if (conditionWatcher == null || condition == null)
                {
                    allConditionsSatisfied = false;
                    continue;
                }
                evaluatedAnyCondition = true;

                GroupType conditionGroupType = conditionWatcher.GroupType ?? condition.groupType;
                bool hardPathCondition =
                    IsGroupType(conditionGroupType, GroupTypeId.Water) ||
                    IsGroupType(conditionGroupType, GroupTypeId.TrainTracks);
                evaluatedHardPathCondition |= hardPathCondition;
                List<SegmentConnectionInfo> matchingInfos = new List<SegmentConnectionInfo>();
                foreach (SegmentConnectionInfo info in connectionInfos)
                {
                    if (info?.Segment != null &&
                        (conditionGroupType == null || SameGroupType(conditionGroupType, info.GroupType)))
                    {
                        matchingInfos.Add(info);
                    }
                }

                HashSet<SegmentConnectionInfo> ownInfos = new HashSet<SegmentConnectionInfo>();
                foreach (SegmentConnectionInfo info in matchingInfos)
                {
                    if (info.Segment.ElementGroup != null &&
                        previewWatchedGroups.Contains(info.Segment.ElementGroup))
                    {
                        ownInfos.Add(info);
                    }
                }

                if (watchesQuestTile)
                {
                    if (watchesWholeTile || watchDirections.Count == 0)
                    {
                        foreach (SegmentConnectionInfo info in matchingInfos)
                        {
                            ownInfos.Add(info);
                        }
                    }
                    else
                    {
                        foreach (int localDirection in watchDirections)
                        {
                            ElementGroupSegment watchedSegment = questTile.GetElementGroupSegment(
                                localDirection,
                                Space.Self,
                                conditionGroupType);
                            if (watchedSegment == null)
                            {
                                continue;
                            }
                            foreach (SegmentConnectionInfo info in matchingInfos)
                            {
                                if (info.Segment == watchedSegment)
                                {
                                    ownInfos.Add(info);
                                }
                            }
                        }
                    }
                }

                HashSet<ElementGroup> selectedExistingGroups = new HashSet<ElementGroup>();
                HashSet<int> emptyNeighborWatchDirections = new HashSet<int>();
                if (watchesNeighborTile && candidate.Slot?.NeighborTiles != null)
                {
                    foreach (int localDirection in watchDirections)
                    {
                        int worldDirection = (localDirection + candidate.TargetRotation + 12) % 6;
                        Tile neighbor = candidate.Slot.NeighborTiles[worldDirection];
                        if (neighbor == null)
                        {
                            emptyNeighborWatchDirections.Add(worldDirection);
                            continue;
                        }
                        if (watchesWholeTile)
                        {
                            for (int neighborEdge = 0; neighborEdge < 6; neighborEdge++)
                            {
                                AddNewQuestNeighborGroup(
                                    selectedExistingGroups,
                                    neighbor,
                                    neighborEdge,
                                    conditionGroupType);
                            }
                        }
                        else
                        {
                            AddNewQuestNeighborGroup(
                                selectedExistingGroups,
                                neighbor,
                                (worldDirection + 3) % 6,
                                conditionGroupType);
                        }
                    }
                }

                HashSet<SegmentConnectionInfo> selectedInfos =
                    new HashSet<SegmentConnectionInfo>(ownInfos);
                bool changed;
                do
                {
                    changed = false;
                    foreach (SegmentConnectionInfo info in matchingInfos)
                    {
                        if (!selectedInfos.Contains(info) &&
                            SharesNewQuestGroup(info, selectedInfos, selectedExistingGroups))
                        {
                            selectedInfos.Add(info);
                            changed = true;
                        }
                    }
                    foreach (SegmentConnectionInfo info in selectedInfos)
                    {
                        foreach (ElementGroup neighborGroup in info.NeighborGroups)
                        {
                            if (neighborGroup != null && selectedExistingGroups.Add(neighborGroup))
                            {
                                changed = true;
                            }
                        }
                    }
                }
                while (changed);

                HashSet<ElementGroupSegment> selectedSegments = new HashSet<ElementGroupSegment>();
                HashSet<ElementGroupSegment> baseSegments = new HashSet<ElementGroupSegment>();
                int projectedOpenEdges = emptyNeighborWatchDirections.Count;
                foreach (SegmentConnectionInfo info in selectedInfos)
                {
                    if (selectedSegments.Add(info.Segment))
                    {
                        projectedOpenEdges += info.Segment.Edges?.Count ?? info.Segment.OpenEdgeCount;
                    }
                    projectedOpenEdges -= info.Connections * 2;
                }
                foreach (SegmentConnectionInfo info in ownInfos)
                {
                    if (info?.Segment != null)
                    {
                        baseSegments.Add(info.Segment);
                    }
                }
                foreach (ElementGroup existingGroup in selectedExistingGroups)
                {
                    if (existingGroup != null)
                    {
                        projectedOpenEdges += existingGroup.OpenEdges;
                    }
                }
                projectedOpenEdges = Math.Max(0, projectedOpenEdges);

                int predictedValue = 0;
                int baseValue = 0;
                if (condition.conditionType == QuestConditionType.CountSegments)
                {
                    predictedValue = selectedSegments.Count;
                    baseValue = baseSegments.Count;
                    foreach (ElementGroup existingGroup in selectedExistingGroups)
                    {
                        predictedValue += existingGroup?.Segments?.Count ?? 0;
                    }
                }
                else if (condition.conditionType == QuestConditionType.CountElements)
                {
                    ElementType elementType = conditionWatcher.ElementType ?? condition.elementType;
                    foreach (ElementGroupSegment segment in selectedSegments)
                    {
                        predictedValue += GetNewQuestElementCount(segment, elementType);
                    }
                    foreach (ElementGroupSegment segment in baseSegments)
                    {
                        baseValue += GetNewQuestElementCount(segment, elementType);
                    }
                    foreach (ElementGroup existingGroup in selectedExistingGroups)
                    {
                        predictedValue += GetNewQuestElementCount(existingGroup, elementType);
                    }
                }

                bool hasWatchedTargets = selectedSegments.Count > 0 || selectedExistingGroups.Count > 0;
                bool allWatchedGroupsClosed = hasWatchedTargets && projectedOpenEdges == 0;
                int targetValue = conditionWatcher.TargetValue;
                bool conditionFailed;
                bool conditionSatisfied = IsNewQuestConditionSatisfied(
                    condition,
                    predictedValue,
                    targetValue,
                    hasWatchedTargets,
                    allWatchedGroupsClosed,
                    out conditionFailed);
                if (survival == null && !conditionFailed &&
                    condition.equalityComparer == EqualityComparison.Exactly &&
                    targetValue >= 10 &&
                    (CachedRewardSystem == null || CachedRewardSystem.PlacedTileCount > 0) &&
                    predictedValue < targetValue &&
                    targetValue - predictedValue <= 2 &&
                    selectedExistingGroups.Count > 0)
                {
                    // Native quest initialization can include a few elements that are
                    // not yet exposed by the preview copies. Near an exact limit, use a
                    // conservative upper bound instead of risking immediate failure.
                    conditionFailed = true;
                    conditionSatisfied = false;
                }
                allConditionsSatisfied &= conditionSatisfied;
                questWouldFail |= conditionFailed;

                if (condition.conditionType == QuestConditionType.CloseGroup)
                {
                    if (conditionSatisfied)
                    {
                        candidate.QuestProgress++;
                        if (hardPathCondition)
                        {
                            candidate.HardPathQuestProgress++;
                        }
                    }
                }
                else if (condition.equalityComparer != EqualityComparison.FewerThan)
                {
                    int addedProgress = Math.Max(0, predictedValue - baseValue);
                    int usefulProgress = Math.Min(
                        addedProgress,
                        Math.Max(0, targetValue - baseValue));
                    candidate.QuestProgress += usefulProgress;
                    if (hardPathCondition)
                    {
                        candidate.HardPathQuestProgress += usefulProgress;
                    }
                }

                int remainingAfterPlacement;
                if (condition.conditionType == QuestConditionType.CloseGroup)
                {
                    remainingAfterPlacement = conditionSatisfied ? 0 : 1;
                }
                else if (condition.equalityComparer == EqualityComparison.FewerThan)
                {
                    remainingAfterPlacement = 0;
                }
                else
                {
                    remainingAfterPlacement = Math.Max(0, targetValue - predictedValue);
                }
                if (!conditionSatisfied && remainingAfterPlacement > 0)
                {
                    closestRemainingAfterPlacement = Math.Min(
                        closestRemainingAfterPlacement,
                        remainingAfterPlacement);
                }
                int requiredOpenEdges = GetQuestOpenEdgeReserve(
                    conditionWatcher,
                    remainingAfterPlacement);
                if (!conditionSatisfied && requiredOpenEdges > 0)
                {
                    bool openingMove = CachedRewardSystem != null &&
                                       CachedRewardSystem.PlacedTileCount == 0;
                    int safeRequiredOpenEdges = requiredOpenEdges + (openingMove ? 0 : 1);
                    candidate.QuestOpenEdges += projectedOpenEdges;
                    candidate.QuestRequiredOpenEdges += safeRequiredOpenEdges;
                    if (projectedOpenEdges < safeRequiredOpenEdges)
                    {
                        candidate.QuestSpaceRisks += safeRequiredOpenEdges - projectedOpenEdges;
                    }
                }

                if (summary.Length > 0)
                {
                    summary.Append(" \u00b7 ");
                }
                if (condition.conditionType == QuestConditionType.CloseGroup)
                {
                    summary.Append(conditionSatisfied ? "\u5df2\u95ed\u5408" : "\u5f85\u95ed\u5408");
                }
                else
                {
                    summary.Append(condition.conditionType == QuestConditionType.CountSegments
                        ? "\u533a\u5757 "
                        : "\u5143\u7d20 ");
                    summary.Append(predictedValue);
                    summary.Append('/');
                    summary.Append(targetValue);
                    if (!recordedPrimaryCount)
                    {
                        candidate.NewQuestPredictedValue = predictedValue;
                        candidate.NewQuestTargetValue = targetValue;
                        recordedPrimaryCount = true;
                    }
                }
            }

            candidate.NewQuestSummary = summary.Length > 0
                ? summary.ToString()
                : "\u6570\u636e\u672a\u5c31\u7eea";
            if (questWouldFail)
            {
                candidate.NewQuestFailures = 1;
                candidate.QuestFailures++;
                candidate.ClosestFailedQuestRemaining = Math.Min(
                    candidate.ClosestFailedQuestRemaining,
                    closestRemainingAfterPlacement == int.MaxValue
                        ? Math.Max(1, candidate.NewQuestTargetValue - candidate.NewQuestPredictedValue)
                        : closestRemainingAfterPlacement);
            }
            else if (evaluatedAnyCondition && allConditionsSatisfied)
            {
                candidate.QuestCompletions++;
                if (evaluatedHardPathCondition)
                {
                    candidate.HardPathQuestCompletions++;
                }
            }
            else if (closestRemainingAfterPlacement != int.MaxValue)
            {
                candidate.ClosestQuestRemaining = Math.Min(
                    candidate.ClosestQuestRemaining,
                    closestRemainingAfterPlacement);
            }
        }

        private static bool HasSimilarQuestCondition(
            QuestTile newQuestTile,
            QuestWatcher existingWatcher)
        {
            QuestWatcher newWatcher = newQuestTile?.QuestWatcher;
            Quest newQuest = newWatcher?.CurrentQuest;
            Quest existingQuest = existingWatcher?.CurrentQuest;
            if (newQuest?.conditions == null || existingQuest?.conditions == null)
            {
                return false;
            }
            try
            {
                for (int newIndex = 0; newIndex < newQuest.conditions.Count; newIndex++)
                {
                    QuestCondition newCondition = newQuest.conditions[newIndex];
                    GroupType newGroup = newWatcher.GetConditionWatcher(newIndex)?.GroupType ??
                                         newCondition?.groupType;
                    for (int oldIndex = 0; oldIndex < existingQuest.conditions.Count; oldIndex++)
                    {
                        QuestCondition oldCondition = existingQuest.conditions[oldIndex];
                        GroupType oldGroup = existingWatcher.GetConditionWatcher(oldIndex)?.GroupType ??
                                             oldCondition?.groupType;
                        if ((newGroup != null && oldGroup != null &&
                             SameGroupType(newGroup, oldGroup)) ||
                            (newGroup == null && oldGroup == null &&
                             newCondition != null && oldCondition != null &&
                             newCondition.conditionType == oldCondition.conditionType))
                        {
                            return true;
                        }
                    }
                }
            }
            catch (Exception)
            {
                return false;
            }
            return false;
        }

        private static void EvaluateQuestStrategy(
            RecommendationCandidate candidate,
            List<SegmentConnectionInfo> connectionInfos)
        {
            List<QuestWatcher> questWatchers = CurrentQuestWatchers;
            if (questWatchers == null || connectionInfos.Count == 0)
            {
                return;
            }

            foreach (QuestWatcher questWatcher in questWatchers)
            {
                int executedQuestIndex;
                if (questWatcher == null ||
                    questWatcher.QuestTile == null ||
                    (survival != null && HasClosingQuestFlag(questWatcher)) ||
                    !questWatcher.Watching ||
                    questWatcher.QuestTile.State == TileState.topStackPreview ||
                    questWatcher.CurrentFulfillmentStatus == FulfillmentStatus.Unfulfillable ||
                    (ExecutedQuestIndices.TryGetValue(questWatcher, out executedQuestIndex) &&
                     executedQuestIndex == questWatcher.CurrentQuestIndex) ||
                    questWatcher.CurrentQuest?.conditions == null)
                {
                    continue;
                }

                List<ElementGroup> watchedGroups;
                try
                {
                    watchedGroups = questWatcher.GetWatchedGroups();
                }
                catch (Exception)
                {
                    continue;
                }
                watchedGroups = watchedGroups ?? new List<ElementGroup>();
                if (IsQuestWatcherDoomed(questWatcher, watchedGroups))
                {
                    // A group with no remaining open edge cannot receive another segment
                    // or element. Treat it as strategically lost so it does not sacrifice
                    // healthy tasks or deadlock every legal placement.
                    candidate.DoomedQuestCount++;
                    continue;
                }

                bool affected = false;
                bool wasAlreadyFulfilled =
                    questWatcher.CurrentFulfillmentStatus == FulfillmentStatus.Fulfilled;
                bool allConditionsSatisfied = true;
                bool questWouldFail = false;
                bool contributesToSimilarQuest = false;
                bool questNeedsClosure = false;
                bool hasExactCondition = false;
                bool closesAffectedGroup = false;
                bool closesPotentialQuestGroup = false;
                bool hardPathQuestAffected = false;
                int closestRemainingAfterPlacement = int.MaxValue;
                HashSet<SegmentConnectionInfo> questConnectedInfos =
                    new HashSet<SegmentConnectionInfo>();
                Dictionary<SegmentConnectionInfo, int> requiredOpenEdgesByInfo =
                    new Dictionary<SegmentConnectionInfo, int>();
                for (int conditionIndex = 0;
                     conditionIndex < questWatcher.CurrentQuest.conditions.Count;
                     conditionIndex++)
                {
                    QuestConditionWatcher conditionWatcher =
                        questWatcher.GetConditionWatcher(conditionIndex);
                    if (conditionWatcher == null)
                    {
                        allConditionsSatisfied = false;
                        continue;
                    }

                    int contribution = 0;
                    questNeedsClosure |= conditionWatcher.Condition?.conditionType ==
                                         QuestConditionType.CloseGroup;
                    hasExactCondition |= conditionWatcher.Condition?.equalityComparer ==
                                         EqualityComparison.Exactly;
                    List<SegmentConnectionInfo> conditionAffectedInfos =
                        new List<SegmentConnectionInfo>();
                    HashSet<ElementGroup> mergedGroupsCounted =
                        new HashSet<ElementGroup>();
                    GroupType conditionGroupType =
                        conditionWatcher.GroupType ?? conditionWatcher.Condition?.groupType;
                    bool hardPathCondition =
                        IsGroupType(conditionGroupType, GroupTypeId.Water) ||
                        IsGroupType(conditionGroupType, GroupTypeId.TrainTracks);
                    foreach (SegmentConnectionInfo info in connectionInfos)
                    {
                        bool connectsWatchedGroup = ConnectsAnyWatchedGroup(info, watchedGroups);
                        if ((survival == null || connectsWatchedGroup) && info.ProjectedOpenEdges == 0 &&
                            (conditionGroupType == null || SameGroupType(conditionGroupType, info.GroupType)))
                        {
                            closesPotentialQuestGroup = true;
                        }
                        if (!connectsWatchedGroup)
                        {
                            continue;
                        }
                        affected = true;
                        closesAffectedGroup |= info.ProjectedOpenEdges == 0;
                        if (conditionGroupType == null ||
                            SameGroupType(conditionGroupType, info.GroupType))
                        {
                            conditionAffectedInfos.Add(info);
                            questConnectedInfos.Add(info);
                        }
                        contribution += GetConditionContribution(
                            conditionWatcher,
                            info,
                            watchedGroups,
                            mergedGroupsCounted);
                    }

                    if (hardPathCondition && conditionAffectedInfos.Count > 0)
                    {
                        hardPathQuestAffected = true;
                    }

                    if (contribution > 0 && conditionWatcher.RemainingValue > 0)
                    {
                        contributesToSimilarQuest = true;
                        int creditedProgress =
                            Math.Min(contribution, conditionWatcher.RemainingValue);
                        candidate.QuestProgress += creditedProgress;
                        if (hardPathCondition)
                        {
                            candidate.HardPathQuestProgress += creditedProgress;
                        }
                    }
                    int remainingAfterPlacement = Math.Max(
                        0,
                        conditionWatcher.RemainingValue - Math.Max(0, contribution));
                    if (remainingAfterPlacement > 0)
                    {
                        closestRemainingAfterPlacement = Math.Min(
                            closestRemainingAfterPlacement,
                            remainingAfterPlacement);
                    }
                    int requiredOpenEdges = GetQuestOpenEdgeReserve(
                        conditionWatcher,
                        remainingAfterPlacement);
                    if (requiredOpenEdges > 0)
                    {
                        foreach (SegmentConnectionInfo info in conditionAffectedInfos)
                        {
                            int existingRequirement;
                            requiredOpenEdgesByInfo.TryGetValue(
                                info,
                                out existingRequirement);
                            requiredOpenEdgesByInfo[info] = Math.Max(
                                existingRequirement,
                                requiredOpenEdges);
                        }
                    }
                    bool conditionFailed;
                    if (!IsConditionSatisfied(conditionWatcher, contribution, out conditionFailed))
                    {
                        allConditionsSatisfied = false;
                    }
                    questWouldFail |= conditionFailed;
                }

                foreach (SegmentConnectionInfo info in questConnectedInfos)
                {
                    int openEdgeDelta =
                        info.ProjectedOpenEdges - info.ExistingOpenEdges;
                    if (questNeedsClosure)
                    {
                        candidate.QuestOpenEdgeReduction += Math.Max(0, -openEdgeDelta);
                    }
                    else if (openEdgeDelta < 0)
                    {
                        int reduction = -openEdgeDelta;
                        if (info.ExistingOpenEdges > SpaciousRegionOpenEdgeThreshold)
                        {
                            // A task region with at least five open edges has enough
                            // room to accept an inward move. Do not force every new
                            // quest or ordinary tile to keep growing that frontier.
                            candidate.SpaciousRegionReductionExemption += reduction;
                        }
                        else
                        {
                            candidate.QuestPrematureOpenEdgeReduction += reduction;
                        }
                    }
                    else
                    {
                        candidate.QuestOpenEdgeGrowth += openEdgeDelta;
                    }
                }
                affected |= closesPotentialQuestGroup;
                if (candidate.IsNewQuestTile && contributesToSimilarQuest &&
                    HasSimilarQuestCondition(candidate.Tile as QuestTile, questWatcher))
                {
                    candidate.ConnectedSimilarQuests++;
                }
                if (!affected)
                {
                    continue;
                }
                if (!allConditionsSatisfied)
                {
                    foreach (KeyValuePair<SegmentConnectionInfo, int> pair in
                             requiredOpenEdgesByInfo)
                    {
                        int availableOpenEdges = Math.Max(0, pair.Key.ProjectedOpenEdges);
                        candidate.QuestOpenEdges += availableOpenEdges;
                        candidate.QuestRequiredOpenEdges += pair.Value;
                        bool spaciousRegionReductionAllowed =
                            pair.Key.ExistingOpenEdges > SpaciousRegionOpenEdgeThreshold &&
                            availableOpenEdges > 0;
                        if (availableOpenEdges < pair.Value &&
                            !spaciousRegionReductionAllowed)
                        {
                            candidate.QuestSpaceRisks += pair.Value - availableOpenEdges;
                        }
                    }
                }
                if ((closesAffectedGroup || closesPotentialQuestGroup) && !allConditionsSatisfied)
                {
                    questWouldFail = true;
                }
                if (questWouldFail)
                {
                    candidate.QuestFailures++;
                    candidate.ClosestFailedQuestRemaining = Math.Min(
                        candidate.ClosestFailedQuestRemaining,
                        closestRemainingAfterPlacement == int.MaxValue
                            ? 1
                            : closestRemainingAfterPlacement);
                    if (hasExactCondition)
                    {
                        candidate.ExistingExactQuestFailures++;
                    }
                }
                else if (allConditionsSatisfied && !wasAlreadyFulfilled)
                {
                    candidate.QuestCompletions++;
                    if (hardPathQuestAffected)
                    {
                        candidate.HardPathQuestCompletions++;
                    }
                }
                else if (contributesToSimilarQuest &&
                         closestRemainingAfterPlacement != int.MaxValue)
                {
                    candidate.ClosestQuestRemaining = Math.Min(
                        candidate.ClosestQuestRemaining,
                        closestRemainingAfterPlacement);
                }
            }
        }

        private static bool IsQuestWatcherDoomed(
            QuestWatcher questWatcher,
            List<ElementGroup> watchedGroups)
        {
            if (questWatcher?.CurrentQuest?.conditions == null ||
                watchedGroups == null || watchedGroups.Count == 0)
            {
                return false;
            }
            HashSet<ElementGroup> uniqueGroups = new HashSet<ElementGroup>();
            int openEdges = 0;
            foreach (ElementGroup group in watchedGroups)
            {
                if (group != null && uniqueGroups.Add(group))
                {
                    openEdges += Math.Max(0, group.OpenEdges);
                }
            }
            if (openEdges > 0)
            {
                return false;
            }
            for (int index = 0; index < questWatcher.CurrentQuest.conditions.Count; index++)
            {
                QuestConditionWatcher watcher = questWatcher.GetConditionWatcher(index);
                QuestCondition condition = watcher?.Condition;
                if (watcher == null || condition == null || watcher.RemainingValue <= 0)
                {
                    continue;
                }
                if (condition.equalityComparer != EqualityComparison.FewerThan)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool HasClosingQuestFlag(QuestWatcher questWatcher)
        {
            if (questWatcher == null)
            {
                return false;
            }
            try
            {
                // Inactive flag components also exist on ordinary quests.
                if (!questWatcher.Watching || questWatcher.QuestTile == null ||
                    questWatcher.QuestTile.State != TileState.placed ||
                    questWatcher.CurrentFulfillmentStatus == FulfillmentStatus.Unfulfillable ||
                    questWatcher.CurrentQuest?.conditions == null) return false;
                bool closing=false;
                foreach (var condition in questWatcher.CurrentQuest.conditions)
                    if (condition?.conditionType == QuestConditionType.CloseGroup) closing=true;
                if (!closing) return false;
                object value = QuestWatcherClosingQuestFlagProperty != null
                    ? QuestWatcherClosingQuestFlagProperty.GetValue(questWatcher, null)
                    : QuestWatcherClosingQuestFlagField?.GetValue(questWatcher);
                if (value is bool)
                {
                    return (bool)value;
                }
                UnityEngine.Object unityValue = value as UnityEngine.Object;
                if (value is UnityEngine.Object)
                {
                    // A destroyed Unity object retains its managed wrapper. Use
                    // Unity's overloaded null comparison so a closed flag is no
                    // longer counted as active.
                    return unityValue != null;
                }
                return value != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static int CountClosingQuestFlags(
            List<SegmentConnectionInfo> connectionInfos)
        {
            if (connectionInfos == null)
            {
                return 0;
            }
            int count = 0;
            foreach (ActiveFlagQuestInfo flagInfo in ActiveFlagQuestCache)
            {
                foreach (SegmentConnectionInfo info in connectionInfos)
                {
                    if (info.ProjectedOpenEdges == 0 &&
                        ConnectsAnyWatchedGroup(info, flagInfo.WatchedGroups))
                    {
                        count++;
                        break;
                    }
                }
            }
            return count;
        }

        private static int CountConnectedQuestFlags(
            List<SegmentConnectionInfo> connectionInfos)
        {
            if (connectionInfos == null)
            {
                return 0;
            }
            int count = 0;
            foreach (ActiveFlagQuestInfo flagInfo in ActiveFlagQuestCache)
            {
                bool connected = false;
                foreach (SegmentConnectionInfo info in connectionInfos)
                {
                    if (ConnectsAnyWatchedGroup(info, flagInfo.WatchedGroups))
                    {
                        connected = true;
                        break;
                    }
                }
                if (connected)
                {
                    count++;
                }
            }
            return count;
        }

        private static int CountConnectedQuestFlags(SegmentConnectionInfo info)
        {
            if (info == null)
            {
                return 0;
            }
            int count = 0;
            foreach (ActiveFlagQuestInfo flagInfo in ActiveFlagQuestCache)
            {
                if (ConnectsAnyWatchedGroup(info, flagInfo.WatchedGroups))
                {
                    count++;
                }
            }
            return count;
        }

        private static int CountActiveClosingQuestFlags()
        {
            return ActiveFlagQuestCache.Count;
        }

        private static void RefreshActiveFlagQuestCache()
        {
            ActiveFlagQuestCache.Clear();
            List<QuestWatcher> questWatchers = CurrentQuestWatchers;
            if (questWatchers == null)
            {
                return;
            }
            foreach (QuestWatcher watcher in questWatchers)
            {
                if (watcher == null || watcher.QuestTile == null || !HasClosingQuestFlag(watcher))
                {
                    continue;
                }
                try
                {
                    ActiveFlagQuestCache.Add(new ActiveFlagQuestInfo
                    {
                        Watcher = watcher,
                        WatchedGroups = watcher.GetWatchedGroups() ?? new List<ElementGroup>()
                    });
                }
                catch (Exception)
                {
                    // A flag can disappear during its closure animation.
                }
            }
        }

        private static void EvaluateClusteringAndQuests(
            RecommendationCandidate candidate,
            TileSlot slot,
            Tile tile,
            int additionalRotation,
            BoardSnapshot board)
        {
            Dictionary<ElementGroupSegment, SegmentConnectionInfo> infoBySegment =
                new Dictionary<ElementGroupSegment, SegmentConnectionInfo>();
            for (int direction = 0; direction < 6; direction++)
            {
                Tile neighbor = slot.NeighborTiles[direction];
                int tileDirection = (direction - additionalRotation + 6) % 6;
                try
                {
                    bool commonGroupConnected = false;
                    foreach (GroupType connectionType in GetEdgeGroupTypes(tile, tileDirection))
                    {
                        ElementGroupSegment segment = tile.GetElementGroupSegment(
                            tileDirection,
                            Space.World,
                            connectionType);
                        if (segment == null)
                        {
                            continue;
                        }

                        SegmentConnectionInfo info;
                        if (!infoBySegment.TryGetValue(segment, out info))
                        {
                            info = new SegmentConnectionInfo
                            {
                                Segment = segment,
                                GroupType = connectionType
                            };
                            infoBySegment.Add(segment, info);
                        }

                        if (neighbor == null ||
                            HiddenPreplacedTiles.Contains(neighbor) ||
                            connectionType == null)
                        {
                            continue;
                        }
                        ElementGroup neighborGroup = neighbor.GetElementGroup(
                            (direction + 3) % 6,
                            Space.World,
                            connectionType);
                        if (neighborGroup == null)
                        {
                            continue;
                        }
                        if (!commonGroupConnected && IsCommonGroupType(connectionType))
                        {
                            candidate.CommonGroupConnections++;
                            commonGroupConnected = true;
                        }
                        info.Connections++;
                        info.NeighborGroups.Add(neighborGroup);
                    }
                }
                catch (Exception exception)
                {
                    // Adaptive preview data can be incomplete; base matching remains valid.
                    ReportStrategyException(exception);
                }
            }

            List<SegmentConnectionInfo> connectionInfos =
                new List<SegmentConnectionInfo>(infoBySegment.Values);
            candidate.IsNewQuestTile = tile is QuestTile;
            foreach (SegmentConnectionInfo info in connectionInfos)
            {
                int neighboringSegments = 0;
                int neighboringOpenEdges = 0;
                foreach (ElementGroup neighborGroup in info.NeighborGroups)
                {
                    neighboringSegments += neighborGroup.Segments?.Count ?? 0;
                    neighboringOpenEdges += neighborGroup.OpenEdges;
                }
                candidate.ClusterSizeScore += Math.Min(neighboringSegments, 30) * 6;
                candidate.ClusterMergeCount += Math.Max(0, info.NeighborGroups.Count - 1);

                int newSegmentEdges = info.Segment.Edges?.Count ?? info.Segment.OpenEdgeCount;
                info.ExistingOpenEdges = Math.Max(0, neighboringOpenEdges);
                info.ProjectedOpenEdges = Math.Max(
                    0,
                    neighboringOpenEdges + newSegmentEdges - info.Connections * 2);
                ApplyUniqueOpenTargetCounts(
                    info,
                    slot,
                    tile,
                    additionalRotation,
                    board,
                    neighboringOpenEdges,
                    newSegmentEdges);
                info.OpenEdgeReduction = Math.Max(
                    0,
                    info.ExistingOpenEdges - info.ProjectedOpenEdges);
                info.ConnectedFlagCount = CountConnectedQuestFlags(info);
                if (IsCommonGroupType(info.GroupType) && info.NeighborGroups.Count > 0)
                {
                    candidate.CommonRegionOpenEdges = Math.Max(
                        candidate.CommonRegionOpenEdges,
                        info.ExistingOpenEdges);
                }
                if (info.ConnectedFlagCount > 0 &&
                    info.ProjectedOpenEdges > 0 && info.OpenEdgeReduction > 0)
                {
                    candidate.MaxConnectedFlagCount = Math.Max(
                        candidate.MaxConnectedFlagCount,
                        info.ConnectedFlagCount);
                    candidate.FlagClosureProgress += info.OpenEdgeReduction;
                }
                if (info.ConnectedFlagCount >= 2 && info.OpenEdgeReduction > 0)
                {
                    int weightedReduction =
                        info.OpenEdgeReduction * info.ConnectedFlagCount;
                    candidate.MultiFlagOpenEdgeReduction += weightedReduction;
                    if (IsGroupType(info.GroupType, GroupTypeId.Water) ||
                        IsGroupType(info.GroupType, GroupTypeId.TrainTracks))
                    {
                        candidate.HardPathMultiFlagOpenEdgeReduction +=
                            weightedReduction;
                    }
                }
                if (info.ProjectedOpenEdges == 0)
                {
                    candidate.ProjectedGroupClosures++;
                }
                else if (info.ProjectedOpenEdges <= 2)
                {
                    candidate.NearGroupClosures++;
                }
            }
            candidate.FlagClosures = CountClosingQuestFlags(connectionInfos);
            candidate.ConnectedFlagQuests = CountConnectedQuestFlags(connectionInfos);

            try
            {
                EvaluateQuestStrategy(candidate, connectionInfos);
                EvaluateNewQuestTileStrategy(candidate, tile as QuestTile, connectionInfos);
            }
            catch (Exception exception)
            {
                ReportStrategyException(exception);
            }
        }

        private static void ApplyUniqueOpenTargetCounts(
            SegmentConnectionInfo info,
            TileSlot slot,
            Tile tile,
            int additionalRotation,
            BoardSnapshot board,
            int expectedExistingOpenEdges,
            int expectedNewSegmentEdges)
        {
            // V6 only consumes closed vs. open, never the number of distinct exits.
            // Raw open-edge counts have the same zero test without a frontier scan.
            if (survival != null || info == null || slot == null || tile == null || board == null)
            {
                return;
            }

            HashSet<Vector2Int> existingTargets = new HashSet<Vector2Int>();
            int observedExistingOpenEdges = 0;
            foreach (VirtualTile placed in board.RealTiles.Values)
            {
                if (placed?.Tile == null)
                {
                    continue;
                }
                for (int worldDirection = 0; worldDirection < 6; worldDirection++)
                {
                    Vector2Int target;
                    if (!TryGetNeighborPosition(
                        board,
                        placed.Position,
                        worldDirection,
                        out target) ||
                        board.RealTiles.ContainsKey(target))
                    {
                        continue;
                    }

                    try
                    {
                        int placedDirection = GetVirtualDirection(placed, worldDirection);
                        ElementGroup group = placed.Tile.GetElementGroup(
                            placedDirection,
                            Space.World,
                            info.GroupType);
                        if (group == null || !info.NeighborGroups.Contains(group))
                        {
                            continue;
                        }
                        observedExistingOpenEdges++;
                        existingTargets.Add(target);
                    }
                    catch (Exception exception)
                    {
                        ReportStrategyException(exception);
                        return;
                    }
                }
            }

            // A frontier snapshot may omit data during animations. Only replace the
            // game's aggregate edge count when every raw open edge was observed.
            if (observedExistingOpenEdges != Math.Max(0, expectedExistingOpenEdges))
            {
                return;
            }

            HashSet<Vector2Int> projectedTargets =
                new HashSet<Vector2Int>(existingTargets);
            projectedTargets.Remove(slot.GridPos);
            int observedNewSegmentEdges = 0;
            for (int worldDirection = 0; worldDirection < 6; worldDirection++)
            {
                int tileDirection = (worldDirection - additionalRotation + 6) % 6;
                ElementGroupSegment segment;
                try
                {
                    segment = tile.GetElementGroupSegment(
                        tileDirection,
                        Space.World,
                        info.GroupType);
                }
                catch (Exception exception)
                {
                    ReportStrategyException(exception);
                    return;
                }
                if (segment != info.Segment)
                {
                    continue;
                }

                observedNewSegmentEdges++;
                Vector2Int target;
                if (!TryGetNeighborPosition(
                    board,
                    slot.GridPos,
                    worldDirection,
                    out target) ||
                    board.RealTiles.ContainsKey(target))
                {
                    continue;
                }
                projectedTargets.Add(target);
            }

            if (observedNewSegmentEdges != Math.Max(0, expectedNewSegmentEdges))
            {
                return;
            }

            info.ExistingOpenEdges = existingTargets.Count;
            info.ProjectedOpenEdges = projectedTargets.Count;
        }

        private static bool EvaluateNeighborClosure(
            Tile neighbor,
            int incomingDirection,
            bool incomingEdgeUnknown,
            out bool isPerfectClosure)
        {
            isPerfectClosure = false;
            if (neighbor == null || HiddenPreplacedTiles.Contains(neighbor) || neighbor.State != TileState.placed)
            {
                return false;
            }

            bool allExistingEdgesPerfect = !incomingEdgeUnknown;
            Tile[] neighborTiles = neighbor.NeighborTiles;
            if (neighborTiles == null || neighborTiles.Length < 6)
            {
                return false;
            }

            for (int direction = 0; direction < 6; direction++)
            {
                if (direction == incomingDirection)
                {
                    continue;
                }

                Tile otherNeighbor = neighborTiles[direction];
                if (otherNeighbor == null || otherNeighbor.State != TileState.placed)
                {
                    return false;
                }

                bool edgeUnknown;
                if (!EdgesMatch(neighbor, direction, otherNeighbor, (direction + 3) % 6, out edgeUnknown) || edgeUnknown)
                {
                    allExistingEdgesPerfect = false;
                }
            }

            isPerfectClosure = allExistingEdgesPerfect;
            return true;
        }

        private static void UpdateProjectedTileYield(RecommendationCandidate candidate)
        {
            if (candidate == null)
            {
                return;
            }

            int placedTilePerfectReward =
                candidate.MismatchingEdges == 0 && candidate.MatchingEdges == 6
                    ? 1
                    : 0;
            candidate.ProjectedPerfectTileRewards = Math.Max(
                0,
                candidate.PerfectClosedNeighbors + placedTilePerfectReward);
            candidate.ProjectedQuestTileRewards =
                Math.Max(0, candidate.QuestCompletions) * 5;
            candidate.ProjectedFlagTileRewards =
                Math.Max(0, candidate.FlagClosures) * 5;
            candidate.ProjectedTileYield =
                candidate.ProjectedPerfectTileRewards +
                candidate.ProjectedQuestTileRewards +
                candidate.ProjectedFlagTileRewards;
        }

        private static void ScoreTasks(RecommendationCandidate candidate, BoardSnapshot board)
        {
            var tile = candidate.Tile;
            var slot = candidate.Slot;
            int additionalRotation = candidate.AdditionalRotation;
            EvaluateClusteringAndQuests(candidate, slot, tile, additionalRotation, board);
            if (survival != null)
            {
                UpdateProjectedTileYield(candidate);
                candidate.IsFallback = candidate.MismatchingEdges > 0;
                return;
            }
            EvaluateNewQuestOutwardPlacement(candidate, tile as QuestTile, board);
            bool newQuestHasNoContinuation =
                candidate.IsNewQuestTile &&
                candidate.NewQuestTargetValue > candidate.NewQuestPredictedValue &&
                candidate.NewQuestWatchDirectionCount > 0 &&
                candidate.NewQuestOutwardOpenDirections == 0 &&
                candidate.NewQuestForwardOpenSlots == 0;
            if (newQuestHasNoContinuation && candidate.NewQuestFailures == 0)
            {
                // A newly placed task can report enough abstract "open edges" while
                // every watched direction is already blocked by neighboring tiles.
                // The game resolves that state immediately as GroupClosedPrematurely.
                candidate.NewQuestFailures = 1;
                candidate.QuestFailures++;
            }
            UpdateProjectedTileYield(candidate);
            candidate.IsFallback = candidate.MismatchingEdges > 0;
        }

        private static RecommendationCandidate EvaluateCandidate(
            TileSlot slot,
            Tile tile,
            int additionalRotation)
        {
            return EvaluateCandidate(slot, tile, additionalRotation, true, null);
        }

        private static RecommendationCandidate EvaluateCandidate(
            TileSlot slot,
            Tile tile,
            int additionalRotation,
            bool requirePerfectEdges)
        {
            return EvaluateCandidate(
                slot,
                tile,
                additionalRotation,
                requirePerfectEdges,
                null);
        }

        private static RecommendationCandidate EvaluateCandidate(
            TileSlot slot,
            Tile tile,
            int additionalRotation,
            bool requirePerfectEdges,
            BoardSnapshot board)
        {
            return EvaluateCandidate(
                slot,
                tile,
                additionalRotation,
                requirePerfectEdges,
                board,
                false);
        }

        private static RecommendationCandidate EvaluateCandidate(
            TileSlot slot,
            Tile tile,
            int additionalRotation,
            bool requirePerfectEdges,
            BoardSnapshot board,
            bool allowQuestSpaceRisk)
        {
            return EvaluateCandidate(
                slot,
                tile,
                additionalRotation,
                requirePerfectEdges,
                board,
                allowQuestSpaceRisk,
                false);
        }

        private static RecommendationCandidate EvaluateCandidate(
            TileSlot slot,
            Tile tile,
            int additionalRotation,
            bool requirePerfectEdges,
            BoardSnapshot board,
            bool allowQuestSpaceRisk,
            bool emergencyNativeFallback,
            bool deferTasks = false)
        {
            if (slot == null || tile == null || slot.NeighborTiles == null)
            {
                return null;
            }
            DiagnosticEvaluatedCandidates++;

            RecommendationCandidate candidate = new RecommendationCandidate
            {
                Tile = tile,
                Slot = slot,
                AdditionalRotation = additionalRotation,
                TargetRotation = (tile.RotationIndex + additionalRotation + 6) % 6,
                IsUniversalStationTile = IsUniversalStationTileCached(tile),
                IsFallback = !requirePerfectEdges,
                IsEmergencyNativeFallback = emergencyNativeFallback
            };

            try
            {
                if (!TileFitter.TileFitsInSlotAtRotation(
                    tile,
                    slot,
                    candidate.TargetRotation))
                {
                    DiagnosticNativeRejects++;
                    return null;
                }
            }
            catch (Exception exception)
            {
                ReportStrategyException(exception);
                return null;
            }

            for (int direction = 0; direction < 6; direction++)
            {
                Tile neighbor = slot.NeighborTiles[direction];
                int tileDirection = (direction - additionalRotation + 6) % 6;
                bool stationEdge = IsUniversalStationEdge(tile, tileDirection);
                bool riverEdge = !stationEdge &&
                    EdgeHasGroupType(tile, tileDirection, GroupTypeId.Water) &&
                    !IsLakeEdge(tile, tileDirection);
                bool trackPathEdge = !stationEdge &&
                    EdgeHasGroupType(tile, tileDirection, GroupTypeId.TrainTracks);
                if (neighbor == null)
                {
                    if (riverEdge) candidate.OpenRiverEdges++;
                    if (trackPathEdge) candidate.OpenTrainTrackEdges++;
                    if (!riverEdge && !trackPathEdge)
                    {
                        if (IsFlexibleHardPathSideEdge(tile, tileDirection))
                            candidate.HardPathFlexibleSideOpenEdges++;
                        else
                            candidate.HardPathFixedSideOpenEdges++;
                    }
                    continue;
                }

                int neighborDirection = (direction + 3) % 6;
                bool neighborStationEdge = IsUniversalStationEdge(neighbor, neighborDirection);
                bool neighborRiverEdge = !neighborStationEdge &&
                    EdgeHasGroupType(neighbor, neighborDirection, GroupTypeId.Water) &&
                    !IsLakeEdge(neighbor, neighborDirection);
                bool neighborTrackPathEdge = !neighborStationEdge &&
                    EdgeHasGroupType(neighbor, neighborDirection, GroupTypeId.TrainTracks);
                if (!NativeConstrainedEdgesCompatible(
                    tile,
                    tileDirection,
                    neighbor,
                    neighborDirection))
                {
                    DiagnosticConstrainedEdgeRejects++;
                    DiagnosticEdgeRejects++;
                    return null;
                }
                bool edgeUnknown;
                bool edgeMatches = EdgesMatch(
                    tile,
                    tileDirection,
                    neighbor,
                    neighborDirection,
                    out edgeUnknown);

                if (!edgeMatches)
                {
                    bool constrainedMismatch =
                        IsHardConstrainedEdge(tile, tileDirection) ||
                        IsHardConstrainedEdge(neighbor, neighborDirection);
                    if (requirePerfectEdges || constrainedMismatch)
                    {
                        if (constrainedMismatch)
                        {
                            DiagnosticConstrainedEdgeRejects++;
                        }
                        DiagnosticEdgeRejects++;
                        return null;
                    }
                    candidate.MismatchingEdges++;
                    continue;
                }

                if (edgeUnknown)
                {
                    // An unrevealed preplaced tile is compatible for native placement,
                    // but its hidden edge must not manufacture a 6/5/4-edge priority.
                    candidate.UnknownEdges++;
                    continue;
                }
                candidate.MatchingEdges++;
                if (EdgeHasGroupType(tile, tileDirection, GroupTypeId.Village) &&
                    EdgeHasGroupType(neighbor, neighborDirection, GroupTypeId.Village))
                {
                    candidate.VillageConnections++;
                }
                if (EdgeHasGroupType(tile, tileDirection, GroupTypeId.Water) &&
                    EdgeHasGroupType(neighbor, neighborDirection, GroupTypeId.Water))
                {
                    candidate.WaterConnections++;
                    if (riverEdge || (stationEdge && neighborRiverEdge))
                    {
                        candidate.RiverConnections++;
                    }
                    else if (IsLakeEdge(tile, tileDirection) && neighborRiverEdge)
                    {
                        candidate.LakeToRiverConnections++;
                    }
                }
                if (EdgeHasGroupType(tile, tileDirection, GroupTypeId.TrainTracks) &&
                    EdgeHasGroupType(neighbor, neighborDirection, GroupTypeId.TrainTracks))
                {
                    candidate.TrainTrackConnections++;
                    if (trackPathEdge || (stationEdge && neighborTrackPathEdge))
                    {
                        candidate.TrackPathConnections++;
                    }
                }

                bool isPerfectClosure;
                if (EvaluateNeighborClosure(
                    neighbor,
                    (direction + 3) % 6,
                    edgeUnknown,
                    out isPerfectClosure))
                {
                    candidate.ClosedNeighbors++;
                    if (isPerfectClosure)
                    {
                        candidate.PerfectClosedNeighbors++;
                    }
                }
            }

            if (deferTasks) return candidate;
            ScoreTasks(candidate, board);
            if (HasPolicy)
            {
                // The selected policy scores the legal batch after the slot pass.
                return candidate;
            }
            // Keep failing candidates in the legal set. The lexicographic comparer
            // rejects them while any safe alternative exists (except a true 6-edge
            // placement), then deliberately chooses the fewest failures if every
            // native-legal placement must sacrifice a task. This prevents deadlocks.
            // Quest-space pressure is only a prediction: it must not discard a
            // higher-edge zero-mismatch placement. Keep it as a same-tier ranking
            // penalty below, while actual/immediate quest failures remain vetoes.
            candidate.IsTaskSpaceFallback = candidate.QuestSpaceRisks > 0;

            FrontierImpact frontierImpact = EvaluateFrontierImpact(
                board,
                new SearchState(),
                new VirtualTile
                {
                    Tile = tile,
                    AdditionalRotation = additionalRotation,
                    Position = slot.GridPos,
                    IsUnknown = false
                });
            candidate.FrontierScore = frontierImpact.ScoreDelta;
            candidate.FrontierGrassSlots = frontierImpact.GrassSlots;
            candidate.FrontierSimpleSlots = frontierImpact.SimpleSlots;
            candidate.FrontierTwoTypeSlots = frontierImpact.TwoTypeSlots;
            candidate.FrontierComplexSlots = frontierImpact.ComplexSlots;
            candidate.ExposedWaterEdges = frontierImpact.WaterEdges;
            candidate.ExposedTrainTrackEdges = frontierImpact.TrainTrackEdges;
            candidate.FrontierFillabilityScore = frontierImpact.FillabilityScoreDelta;
            candidate.TwoRingFillabilityPermille = frontierImpact.TwoRingFillabilityPermille;
            candidate.TwoRingMinimumFillabilityPermille =
                frontierImpact.TwoRingMinimumFillabilityPermille;
            candidate.TwoRingFillabilitySlots = frontierImpact.TwoRingFillabilitySlots;
            candidate.MainBodyDistance = GetMainBodyDistance(board, slot.GridPos);
            candidate.BridgeReadySpaciousRegionLinks =
                CountBridgeReadySpaciousRegionLinks(
                    board,
                    tile,
                    additionalRotation,
                    slot.GridPos);
            EvaluateSharedOpeningExtensions(
                candidate,
                board,
                tile,
                additionalRotation);
            EvaluateHardPathEndpointSpace(
                candidate,
                board,
                tile,
                additionalRotation);
            int hardPathConnections =
                candidate.RiverConnections + candidate.TrackPathConnections;
            int hardPathOpenEdges =
                candidate.OpenRiverEdges + candidate.OpenTrainTrackEdges;
            int hardPathBridgeLinks =
                candidate.BridgeReadyRiverLinks + candidate.BridgeReadyTrackLinks;
            if (hardPathConnections > 0 || hardPathOpenEdges > 0)
            {
                candidate.HardPathScore =
                    hardPathConnections * 1000 +
                    hardPathBridgeLinks * 700 +
                    Math.Min(3, hardPathOpenEdges) * 40 +
                    candidate.HardPathFlexibleSideOpenEdges * 80 -
                    candidate.HardPathFixedSideOpenEdges * 120 +
                    candidate.HardPathMinimumForwardOpenSlots * 100 +
                    candidate.HardPathTotalForwardOpenSlots * 25;
                if (hardPathConnections == 0)
                {
                    candidate.HardPathScore -= 600;
                }
                if (hardPathOpenEdges == 0)
                {
                    candidate.HardPathScore -= 80;
                }
                if (candidate.MainBodyDistance == 2 || candidate.MainBodyDistance == 3)
                {
                    candidate.HardPathScore += 300;
                }
                else if (candidate.MainBodyDistance == 1)
                {
                    candidate.HardPathScore += 100;
                }
                else if (candidate.MainBodyDistance > 3)
                {
                    candidate.HardPathScore -=
                        Math.Min(900, (candidate.MainBodyDistance - 3) * 220);
                }
            }
            if (candidate.IsUniversalStationTile && candidate.MatchingEdges < 4)
            {
                if (candidate.HardPathQuestCompletions > 0 ||
                    candidate.HardPathQuestProgress > 0)
                {
                    candidate.HardPathScore +=
                        candidate.HardPathQuestCompletions * 1400 +
                        Math.Min(8, candidate.HardPathQuestProgress) * 180;
                }
                else
                {
                    // Preserve a scarce station instead of spending its adaptive
                    // edges merely to create an attractive-looking 1-3 edge path.
                    candidate.HardPathScore = Math.Min(0, candidate.HardPathScore) - 300;
                }
            }
            CountNearbyOpenHardEndpoints(
                board,
                slot.GridPos,
                out candidate.NearbyOpenRiverEnds,
                out candidate.NearbyOpenTrackEnds,
                out candidate.HardEndpointCrowding);
            if (hardPathConnections == 0 && hardPathOpenEdges == 0)
            {
                candidate.HardEndpointComplexityPenalty =
                    candidate.HardEndpointCrowding *
                    (candidate.HardPathFixedSideOpenEdges * 4 +
                     candidate.FrontierComplexSlots * 3 +
                     candidate.FrontierTwoTypeSlots);
            }
            else
            {
                candidate.HardEndpointCrowding = 0;
            }

            int currentStackHeight = GetCurrentStackHeight();
            bool lowStack = currentStackHeight >= 0 &&
                            currentStackHeight < NonPerfectFallbackStackThreshold;
            int questProgressWeight = lowStack ? 900 : 650;
            int questCompletionWeight = lowStack ? 7000 : 5000;
            int flagClosureWeight = CountActiveClosingQuestFlags() >= 2
                ? 6000
                : 1800;
            int questSpaceSurplus = Math.Max(
                0,
                candidate.QuestOpenEdges - candidate.QuestRequiredOpenEdges);
            candidate.Score =
                Weighted(candidate.MatchingEdges * 100, 0) +
                Weighted(
                    GetPerfectMatchPriorityBonus(
                        candidate.MatchingEdges,
                        candidate.MismatchingEdges),
                    1) +
                Weighted(candidate.WaterConnections * 300, 4) +
                Weighted(candidate.TrainTrackConnections * 360, 5) +
                Weighted(
                    candidate.CommonGroupConnections * 70 +
                    candidate.ClusterMergeCount * 180 + candidate.ClusterSizeScore,
                    6) +
                Weighted(
                    candidate.ClosedNeighbors * 40 +
                    candidate.PerfectClosedNeighbors * 350 +
                    candidate.ProjectedGroupClosures * 320 +
                    candidate.NearGroupClosures * 70,
                    7) +
                Weighted(candidate.QuestProgress * questProgressWeight, 2) +
                Weighted(candidate.QuestCompletions * questCompletionWeight, 3) +
                candidate.FlagClosures * flagClosureWeight +
                candidate.MultiFlagOpenEdgeReduction * 1800 +
                candidate.QuestOpenEdgeReduction * 280 -
                candidate.QuestPrematureOpenEdgeReduction * 900 +
                candidate.QuestOpenEdgeGrowth * 180 -
                (int)Math.Round(candidate.QuestFailures * QuestFailurePenalty * 1000f) -
                Weighted(candidate.QuestSpaceRisks * 900, 13) +
                Weighted(Math.Min(8, questSpaceSurplus) * 70, 13) +
                candidate.HardPathScore -
                candidate.HardEndpointCrowding * 650 -
                candidate.HardEndpointComplexityPenalty * 700 -
                Weighted(candidate.UnknownEdges * 25 + candidate.MismatchingEdges * 700, 12) +
                Weighted(candidate.FrontierScore, 8) +
                candidate.BridgeReadySpaciousRegionLinks * 240;
            candidate.OfflinePolicyScore = GetOfflineForesightScore(candidate);
            candidate.Score += candidate.OfflinePolicyScore;
            candidate.ImmediateScore = candidate.Score;
            return candidate;
        }

        private static int GetDirectPathTypeTier(RecommendationCandidate candidate)
        {
            if (candidate != null && candidate.IsUniversalStationTile &&
                candidate.MatchingEdges < 4)
            {
                // A station's six adaptive edges must not manufacture the highest
                // direct-path tier from a low-edge placement. Hard-path quest value
                // is compared separately, while this generic connection bonus is off.
                return 0;
            }
            bool track = candidate != null && candidate.TrackPathConnections > 0;
            bool river = candidate != null && candidate.RiverConnections > 0;
            if (track && river) return 6; // station connects both networks
            if (track) return 5;          // direct railway connection
            if (river) return 4;          // direct river connection
            if (candidate != null && candidate.BridgeReadyTrackLinks > 0)
                return 2;                 // railway openings share a future bridge hex
            if (candidate != null && candidate.BridgeReadyRiverLinks > 0)
                return 1;                 // river openings share a future bridge hex
            return 0;
        }

        private static int GetDirectPathShapeTier(RecommendationCandidate candidate)
        {
            if (candidate == null) return 0;
            int connections = candidate.TrackPathConnections + candidate.RiverConnections;
            int openEdges = candidate.OpenTrainTrackEdges + candidate.OpenRiverEdges;
            if (connections >= 2) return 3; // join two existing endpoints/sections
            if (connections == 1 && openEdges == 1) return 2; // stable continuation
            if (connections == 1 && openEdges > 1) return 1;  // branch only if needed
            return 0;
        }

        private static int GetVillageExpansionTier(RecommendationCandidate candidate)
        {
            if (candidate == null) return 0;
            if (candidate.VillageConnections > 0) return 2;
            return candidate.BridgeReadyVillageLinks > 0 ? 1 : 0;
        }

        private static int GetNewQuestRegionTier(RecommendationCandidate candidate)
        {
            if (candidate == null || !candidate.IsNewQuestTile) return 0;
            int taskCount = candidate.ConnectedSimilarQuests + candidate.ConnectedFlagQuests;
            if (taskCount > 0 && taskCount < 5 &&
                candidate.CommonRegionOpenEdges > SpaciousRegionOpenEdgeThreshold)
            {
                return 50;
            }
            if (taskCount == 0 && candidate.IsCommonExpansionQuestTile)
            {
                bool hasTaskSpace = candidate.NewQuestOutwardOpenDirections > 0 &&
                                    candidate.NewQuestForwardOpenSlots > 0;
                if (candidate.NewQuestOrdinaryAnchorLinks > 0 && hasTaskSpace &&
                    candidate.NewQuestOrdinaryAnchorOpenEdges >
                    SpaciousRegionOpenEdgeThreshold)
                {
                    return 40;
                }
                if (candidate.NewQuestOrdinaryAnchorLinks > 0 && hasTaskSpace)
                {
                    return 35;
                }
                if (candidate.NewQuestOrdinaryAnchorLinks > 0)
                {
                    return 30;
                }
                if (candidate.BridgeReadySpaciousRegionLinks > 0 && hasTaskSpace)
                {
                    return 20;
                }
                return 10;
            }
            if (taskCount == 0 && candidate.BridgeReadySpaciousRegionLinks > 0) return 20;
            if (taskCount == 0) return 10;
            return 0; // cramped or five-task region: start another region
        }

        private static int GetConfirmedRuleTier(
            RecommendationCandidate candidate,
            bool lowStack)
        {
            if (candidate == null) return 0;
            bool directPath = GetDirectPathTypeTier(candidate) > 0;
            bool flagProgress = candidate.FlagClosureProgress > 0;
            bool questProgress = candidate.QuestProgress > 0;
            if (lowStack)
            {
                if (candidate.FlagClosures > 0) return 900;
                if (candidate.QuestCompletions > 0) return 800;
                if (directPath) return 700;
                if (candidate.MatchingEdges == 4) return 600;
                if (candidate.MatchingEdges == 3) return 500;
                if (flagProgress) return 400;
                if (questProgress) return 300;
                return 100;
            }
            if (directPath) return 900;
            if (candidate.FlagClosures > 0) return 800;
            if (candidate.QuestCompletions > 0) return 700;
            if (candidate.MatchingEdges == 4) return 600;
            if (flagProgress) return 500;
            if (questProgress) return 400;
            return 100;
        }

        private static int ComparableRemaining(int value)
        {
            return value == int.MaxValue ? int.MaxValue / 2 : Math.Max(0, value);
        }

        private static bool IsLowMatchOrdinaryQuestProgress(
            RecommendationCandidate candidate)
        {
            bool hasRiverOrRailPath = candidate != null &&
                (candidate.RiverConnections > 0 ||
                 candidate.TrackPathConnections > 0 ||
                 candidate.OpenRiverEdges > 0 ||
                 candidate.OpenTrainTrackEdges > 0);
            return candidate != null &&
                   !hasRiverOrRailPath &&
                   candidate.MatchingEdges < 4 &&
                   candidate.QuestProgress > 0 &&
                   candidate.QuestCompletions == 0 &&
                   candidate.FlagClosures == 0 &&
                   candidate.FlagClosureProgress == 0;
        }

        private static int GetLowMatchQuestOpenEdgeReduction(
            RecommendationCandidate candidate)
        {
            if (candidate == null)
            {
                return int.MaxValue / 2;
            }
            // Include reductions previously exempted for a spacious (>4 edges)
            // ordinary region. River/rail path candidates never enter this guard.
            return candidate.QuestPrematureOpenEdgeReduction +
                   candidate.SpaciousRegionReductionExemption;
        }

        private static bool IsNonImmediateTaskContribution(
            RecommendationCandidate candidate)
        {
            return candidate != null &&
                   candidate.QuestCompletions == 0 &&
                   candidate.FlagClosures == 0 &&
                   GetDirectPathTypeTier(candidate) == 0 &&
                   (candidate.QuestProgress > 0 ||
                    candidate.FlagClosureProgress > 0);
        }

        private static bool IsBetterRecommendation(
            RecommendationCandidate candidate,
            RecommendationCandidate currentBest)
        {
            if (candidate == null) return false;
            if (currentBest == null) return true;

            // The native fitter and constrained-edge checks in EvaluateCandidate
            // are the sole legality gate. Once a move is native-legal, do not
            // discard it because it is non-perfect, spends a station, changes a
            // task region, or extends a path. Those outcomes are represented as
            // learned input dimensions and compared by the policy score. This is
            // intentionally before the historical lexicographic rules below so a
            // stale rule cannot silently reintroduce a hard priority.
            if (LegalOnlySoftDecisionMode)
            {
                if (candidate.HasV3 && currentBest.HasV3 && candidate.V3Score != currentBest.V3Score)
                    return candidate.V3Score > currentBest.V3Score;
                if (used6 && candidate.HasV3 && currentBest.HasV3)
                {
                    // Same tie order as the simulator's sorted (q,r) frontier.
                    var left = candidate.Slot.GridPos;
                    var right = currentBest.Slot.GridPos;
                    int qLeft = left.y+(left.x>>1), qRight = right.y+(right.x>>1);
                    if (qLeft != qRight) return qLeft < qRight;
                    if (left.x != right.x) return left.x > right.x;
                    return candidate.AdditionalRotation < currentBest.AdditionalRotation;
                }
                int candidatePolicyScore = ActiveOfflineForesightWeights == null
                    ? 0
                    : candidate.OfflinePolicyScore;
                int currentPolicyScore = ActiveOfflineForesightWeights == null
                    ? 0
                    : currentBest.OfflinePolicyScore;
                if (!candidate.HasV3 && !currentBest.HasV3 && candidatePolicyScore != currentPolicyScore)
                {
                    return candidatePolicyScore > currentPolicyScore;
                }
                // Stable deterministic tie-break only; it is not a game rule.
                int candidateX = candidate.Slot == null ? int.MaxValue : candidate.Slot.GridPos.x;
                int currentX = currentBest.Slot == null ? int.MaxValue : currentBest.Slot.GridPos.x;
                if (candidateX != currentX) return candidateX < currentX;
                int candidateY = candidate.Slot == null ? int.MaxValue : candidate.Slot.GridPos.y;
                int currentY = currentBest.Slot == null ? int.MaxValue : currentBest.Slot.GridPos.y;
                if (candidateY != currentY) return candidateY < currentY;
                return candidate.AdditionalRotation < currentBest.AdditionalRotation;
            }

            bool candidatePerfect = candidate.MismatchingEdges == 0;
            bool currentPerfect = currentBest.MismatchingEdges == 0;
            if (candidatePerfect != currentPerfect) return candidatePerfect;

            // Wrong edges are permitted only after the zero-mismatch set is empty.
            // In that rescue set, minimize wrong edges before every strategic reward,
            // then preserve as many real matching edges as possible.
            if (!candidatePerfect)
            {
                if (candidate.MismatchingEdges != currentBest.MismatchingEdges)
                    return candidate.MismatchingEdges < currentBest.MismatchingEdges;
                if (candidate.MatchingEdges != currentBest.MatchingEdges)
                    return candidate.MatchingEdges > currentBest.MatchingEdges;
            }

            // A genuine six-edge placement is the sole task-failure exception.
            bool candidateSix = candidatePerfect && candidate.MatchingEdges == 6;
            bool currentSix = currentPerfect && currentBest.MatchingEdges == 6;
            if (candidateSix != currentSix) return candidateSix;

            // Outside that exception, a safe move beats every task-failing move. If
            // all candidates fail, continue with the fewest failures and sacrifice
            // the task that was farther from completion.
            if (candidate.QuestFailures != currentBest.QuestFailures)
                return candidate.QuestFailures < currentBest.QuestFailures;
            if (candidate.QuestFailures > 0 &&
                candidate.ClosestFailedQuestRemaining != currentBest.ClosestFailedQuestRemaining)
            {
                return ComparableRemaining(candidate.ClosestFailedQuestRemaining) >
                       ComparableRemaining(currentBest.ClosestFailedQuestRemaining);
            }

            bool candidateFive = candidatePerfect && candidate.MatchingEdges == 5;
            bool currentFive = currentPerfect && currentBest.MatchingEdges == 5;
            if (candidateFive != currentFive) return candidateFive;

            // When both moves immediately complete an ordinary quest, the task
            // outcome class is already equal. Preserve the higher real match count
            // before comparing how much raw quest value each move accumulates.
            if (candidate.FlagClosures == 0 && currentBest.FlagClosures == 0 &&
                candidate.QuestCompletions > 0 &&
                currentBest.QuestCompletions > 0 &&
                candidate.MatchingEdges != currentBest.MatchingEdges)
            {
                return candidate.MatchingEdges > currentBest.MatchingEdges;
            }

            // At the same real matching-edge count, maximize the immediate number
            // of tiles returned to the stack: perfect closures (+1 each), completed
            // quests (+5 each), and closed flags (+5 each).
            if (candidate.MatchingEdges == currentBest.MatchingEdges &&
                candidate.ProjectedTileYield != currentBest.ProjectedTileYield)
            {
                return candidate.ProjectedTileYield > currentBest.ProjectedTileYield;
            }

            int candidateLowMatchQuestReduction =
                IsLowMatchOrdinaryQuestProgress(candidate)
                    ? GetLowMatchQuestOpenEdgeReduction(candidate)
                    : 0;
            int currentLowMatchQuestReduction =
                IsLowMatchOrdinaryQuestProgress(currentBest)
                    ? GetLowMatchQuestOpenEdgeReduction(currentBest)
                    : 0;
            if (candidateLowMatchQuestReduction != currentLowMatchQuestReduction)
            {
                // A low-match task move that contracts its active region may lose
                // to a move that does not work on the task at all. Only unavoidable
                // contraction remains, in which case minimize the lost open edges.
                return candidateLowMatchQuestReduction <
                       currentLowMatchQuestReduction;
            }

            // If both safe candidates contribute to an unfinished task, prefer the
            // placement with more real matching neighbors before comparing ordinary
            // progress amount or distance-to-target. Immediate completion/flag
            // closure and direct river/rail extension retain their higher rules.
            if (IsNonImmediateTaskContribution(candidate) &&
                IsNonImmediateTaskContribution(currentBest) &&
                candidate.MatchingEdges != currentBest.MatchingEdges)
            {
                return candidate.MatchingEdges > currentBest.MatchingEdges;
            }

            int stackHeight = GetCurrentStackHeight();
            bool lowStack = stackHeight >= 0 && stackHeight < 10;
            int candidateTier = GetConfirmedRuleTier(candidate, lowStack);
            int currentTier = GetConfirmedRuleTier(currentBest, lowStack);
            if (candidateTier != currentTier) return candidateTier > currentTier;

            if (candidate.FlagClosures > 0 || currentBest.FlagClosures > 0)
            {
                if (candidate.FlagClosures != currentBest.FlagClosures)
                    return candidate.FlagClosures > currentBest.FlagClosures;
            }

            int candidatePathType = GetDirectPathTypeTier(candidate);
            int currentPathType = GetDirectPathTypeTier(currentBest);
            if (candidatePathType > 0 || currentPathType > 0)
            {
                // Station-to-both > railway > river. The railway preference applies
                // even when the river alternative joins more endpoints.
                if (candidatePathType != currentPathType)
                    return candidatePathType > currentPathType;
                // Within the same hard-path type, consume the placement that also
                // matches the most ordinary neighboring edges. Only after that do
                // we choose endpoint joining, branch shape, and forward space.
                if (candidate.MatchingEdges != currentBest.MatchingEdges)
                    return candidate.MatchingEdges > currentBest.MatchingEdges;
                if (candidate.BridgeReadyTrackLinks !=
                    currentBest.BridgeReadyTrackLinks)
                {
                    return candidate.BridgeReadyTrackLinks >
                           currentBest.BridgeReadyTrackLinks;
                }
                if (candidate.BridgeReadyRiverLinks !=
                    currentBest.BridgeReadyRiverLinks)
                {
                    return candidate.BridgeReadyRiverLinks >
                           currentBest.BridgeReadyRiverLinks;
                }
                if (candidate.FlagClosures != currentBest.FlagClosures)
                    return candidate.FlagClosures > currentBest.FlagClosures;
                int candidateShape = GetDirectPathShapeTier(candidate);
                int currentShape = GetDirectPathShapeTier(currentBest);
                if (candidateShape != currentShape) return candidateShape > currentShape;
                if (candidate.TrackPathConnections != currentBest.TrackPathConnections)
                    return candidate.TrackPathConnections > currentBest.TrackPathConnections;
                if (candidate.RiverConnections != currentBest.RiverConnections)
                    return candidate.RiverConnections > currentBest.RiverConnections;
                if (candidate.HardPathFixedSideOpenEdges !=
                    currentBest.HardPathFixedSideOpenEdges)
                {
                    return candidate.HardPathFixedSideOpenEdges <
                           currentBest.HardPathFixedSideOpenEdges;
                }
                if (candidate.HardPathFlexibleSideOpenEdges !=
                    currentBest.HardPathFlexibleSideOpenEdges)
                {
                    return candidate.HardPathFlexibleSideOpenEdges >
                           currentBest.HardPathFlexibleSideOpenEdges;
                }
                if (candidate.HardPathOpenEndpointCount > 0 &&
                    currentBest.HardPathOpenEndpointCount > 0)
                {
                    // Once legality, network type, connection count, and branch
                    // shape are tied, point the remaining ports into the widest
                    // forward cone. Protect the most cramped endpoint first, then
                    // maximize the combined room available to every endpoint.
                    if (candidate.HardPathMinimumForwardOpenSlots !=
                        currentBest.HardPathMinimumForwardOpenSlots)
                    {
                        return candidate.HardPathMinimumForwardOpenSlots >
                               currentBest.HardPathMinimumForwardOpenSlots;
                    }
                    if (candidate.HardPathTotalForwardOpenSlots !=
                        currentBest.HardPathTotalForwardOpenSlots)
                    {
                        return candidate.HardPathTotalForwardOpenSlots >
                               currentBest.HardPathTotalForwardOpenSlots;
                    }
                }
            }

            // The same endpoint-space rule also orients a new legal river/rail
            // segment that does not yet connect an existing network. Both choices
            // must actually expose hard-path ports so ordinary tiles are unaffected.
            if (candidatePathType == currentPathType &&
                candidate.TrackPathConnections == currentBest.TrackPathConnections &&
                candidate.RiverConnections == currentBest.RiverConnections &&
                candidate.HardPathOpenEndpointCount > 0 &&
                currentBest.HardPathOpenEndpointCount > 0)
            {
                if (candidate.HardPathFixedSideOpenEdges !=
                    currentBest.HardPathFixedSideOpenEdges)
                {
                    return candidate.HardPathFixedSideOpenEdges <
                           currentBest.HardPathFixedSideOpenEdges;
                }
                if (candidate.HardPathFlexibleSideOpenEdges !=
                    currentBest.HardPathFlexibleSideOpenEdges)
                {
                    return candidate.HardPathFlexibleSideOpenEdges >
                           currentBest.HardPathFlexibleSideOpenEdges;
                }
                if (candidate.HardPathMinimumForwardOpenSlots !=
                    currentBest.HardPathMinimumForwardOpenSlots)
                {
                    return candidate.HardPathMinimumForwardOpenSlots >
                           currentBest.HardPathMinimumForwardOpenSlots;
                }
                if (candidate.HardPathTotalForwardOpenSlots !=
                    currentBest.HardPathTotalForwardOpenSlots)
                {
                    return candidate.HardPathTotalForwardOpenSlots >
                           currentBest.HardPathTotalForwardOpenSlots;
                }
            }

            if (candidate.QuestCompletions != currentBest.QuestCompletions)
                return candidate.QuestCompletions > currentBest.QuestCompletions;

            bool compareLowStationTaskUse =
                candidate.IsUniversalStationTile && currentBest.IsUniversalStationTile &&
                candidate.MatchingEdges < 4 && currentBest.MatchingEdges < 4;
            if (compareLowStationTaskUse)
            {
                if (candidate.HardPathQuestCompletions !=
                    currentBest.HardPathQuestCompletions)
                {
                    return candidate.HardPathQuestCompletions >
                           currentBest.HardPathQuestCompletions;
                }
            }

            if (candidate.FlagClosureProgress > 0 || currentBest.FlagClosureProgress > 0)
            {
                if (candidate.MaxConnectedFlagCount != currentBest.MaxConnectedFlagCount)
                    return candidate.MaxConnectedFlagCount > currentBest.MaxConnectedFlagCount;
                if (candidate.FlagClosureProgress != currentBest.FlagClosureProgress)
                    return candidate.FlagClosureProgress > currentBest.FlagClosureProgress;
            }

            if (compareLowStationTaskUse &&
                candidate.HardPathQuestProgress != currentBest.HardPathQuestProgress)
            {
                return candidate.HardPathQuestProgress >
                       currentBest.HardPathQuestProgress;
            }

            if (candidate.QuestProgress > 0 || currentBest.QuestProgress > 0)
            {
                int candidateRemaining = ComparableRemaining(candidate.ClosestQuestRemaining);
                int currentRemaining = ComparableRemaining(currentBest.ClosestQuestRemaining);
                if (candidateRemaining != currentRemaining)
                    return candidateRemaining < currentRemaining;
            }

            // When a forest/farm/village task starts a separate region, prefer a
            // normal same-type tile as the physical anchor to the main body. The task
            // tile then remains on the outside with watched directions and forward
            // slots available for completion and later flag closure.
            if (candidate.IsNewQuestTile && currentBest.IsNewQuestTile)
            {
                int candidateRegionTier = GetNewQuestRegionTier(candidate);
                int currentRegionTier = GetNewQuestRegionTier(currentBest);
                if (candidateRegionTier != currentRegionTier)
                    return candidateRegionTier > currentRegionTier;

                int candidateTaskCount =
                    candidate.ConnectedSimilarQuests + candidate.ConnectedFlagQuests;
                int currentTaskCount =
                    currentBest.ConnectedSimilarQuests + currentBest.ConnectedFlagQuests;
                if (candidateTaskCount > 0 && currentTaskCount > 0 &&
                    candidateTaskCount != currentTaskCount)
                {
                    return candidateTaskCount < currentTaskCount;
                }
                if (candidateTaskCount == 0 && currentTaskCount == 0 &&
                    candidate.IsCommonExpansionQuestTile &&
                    currentBest.IsCommonExpansionQuestTile)
                {
                    if (candidate.NewQuestOrdinaryAnchorLinks !=
                        currentBest.NewQuestOrdinaryAnchorLinks)
                    {
                        return candidate.NewQuestOrdinaryAnchorLinks >
                               currentBest.NewQuestOrdinaryAnchorLinks;
                    }
                    if (candidate.NewQuestOrdinaryAnchorOpenEdges !=
                        currentBest.NewQuestOrdinaryAnchorOpenEdges)
                    {
                        return candidate.NewQuestOrdinaryAnchorOpenEdges >
                               currentBest.NewQuestOrdinaryAnchorOpenEdges;
                    }
                    if (candidate.NewQuestOutwardOpenDirections !=
                        currentBest.NewQuestOutwardOpenDirections)
                    {
                        return candidate.NewQuestOutwardOpenDirections >
                               currentBest.NewQuestOutwardOpenDirections;
                    }
                    if (candidate.NewQuestForwardOpenSlots !=
                        currentBest.NewQuestForwardOpenSlots)
                    {
                        return candidate.NewQuestForwardOpenSlots >
                               currentBest.NewQuestForwardOpenSlots;
                    }
                    if (candidate.NewQuestPeripheralOpenNeighbors !=
                        currentBest.NewQuestPeripheralOpenNeighbors)
                    {
                        return candidate.NewQuestPeripheralOpenNeighbors >
                               currentBest.NewQuestPeripheralOpenNeighbors;
                    }
                }
            }

            // Current -> future 1 -> future 2 is simulated sequentially. Only slots
            // causally created or improved by the current placement are searched.
            // The best single future edge count dominates totals (6+1 > 5+5).
            if (candidate.FutureFirstMatchingEdges != currentBest.FutureFirstMatchingEdges)
                return candidate.FutureFirstMatchingEdges > currentBest.FutureFirstMatchingEdges;
            if (candidate.FutureSecondMatchingEdges != currentBest.FutureSecondMatchingEdges)
                return candidate.FutureSecondMatchingEdges > currentBest.FutureSecondMatchingEdges;
            if (candidate.FutureSixEdgeSlots != currentBest.FutureSixEdgeSlots)
                return candidate.FutureSixEdgeSlots > currentBest.FutureSixEdgeSlots;
            if (candidate.FutureFiveEdgeSlots != currentBest.FutureFiveEdgeSlots)
                return candidate.FutureFiveEdgeSlots > currentBest.FutureFiveEdgeSlots;

            // Current real matching-edge count defines the comparison class for
            // local slot quality. A safer-looking one-edge placement must not beat
            // an otherwise equivalent three-edge placement merely because its
            // two-ring historical fillability is higher.
            if (candidate.MatchingEdges != currentBest.MatchingEdges)
                return candidate.MatchingEdges > currentBest.MatchingEdges;

            // Keep the turning/forward neighborhood around an open river or rail
            // endpoint available. Flexible grass/lake/station-side placements have
            // zero pressure; complex fixed-terrain openings yield to an equally
            // matched placement away from the reserved corridor.
            if (candidate.HardEndpointComplexityPenalty !=
                currentBest.HardEndpointComplexityPenalty)
            {
                return candidate.HardEndpointComplexityPenalty <
                       currentBest.HardEndpointComplexityPenalty;
            }

            // A village opening that shares one empty bridge hex with an existing
            // village opening counts as expansion without immediate contact. A real
            // direct connection remains preferable when all higher rules are tied.
            int candidateVillageExpansion = GetVillageExpansionTier(candidate);
            int currentVillageExpansion = GetVillageExpansionTier(currentBest);
            if (candidateVillageExpansion != currentVillageExpansion)
                return candidateVillageExpansion > currentVillageExpansion;
            if (candidateVillageExpansion == 1 &&
                candidate.BridgeReadyVillageLinks !=
                currentBest.BridgeReadyVillageLinks)
            {
                return candidate.BridgeReadyVillageLinks >
                       currentBest.BridgeReadyVillageLinks;
            }

            // Only within the same real matching-edge class do complete historical
            // patterns and coarse terrain complexity break ties. Protect the hardest
            // local slot first, then the mean.
            if (candidate.TwoRingMinimumFillabilityPermille !=
                currentBest.TwoRingMinimumFillabilityPermille)
            {
                return candidate.TwoRingMinimumFillabilityPermille >
                       currentBest.TwoRingMinimumFillabilityPermille;
            }
            if (candidate.TwoRingFillabilityPermille !=
                currentBest.TwoRingFillabilityPermille)
            {
                return candidate.TwoRingFillabilityPermille >
                       currentBest.TwoRingFillabilityPermille;
            }
            if (candidate.FrontierComplexSlots != currentBest.FrontierComplexSlots)
                return candidate.FrontierComplexSlots < currentBest.FrontierComplexSlots;
            if (candidate.FrontierTwoTypeSlots != currentBest.FrontierTwoTypeSlots)
                return candidate.FrontierTwoTypeSlots < currentBest.FrontierTwoTypeSlots;
            if (candidate.FrontierSimpleSlots != currentBest.FrontierSimpleSlots)
                return candidate.FrontierSimpleSlots > currentBest.FrontierSimpleSlots;

            if (candidate.CommonGroupConnections != currentBest.CommonGroupConnections)
                return candidate.CommonGroupConnections > currentBest.CommonGroupConnections;
            if (candidate.CommonGroupConnections > 0 &&
                currentBest.CommonGroupConnections > 0)
            {
                if (candidate.CommonRegionOpenEdges != currentBest.CommonRegionOpenEdges)
                    return candidate.CommonRegionOpenEdges > currentBest.CommonRegionOpenEdges;
                if (candidate.ClusterSizeScore != currentBest.ClusterSizeScore)
                    return candidate.ClusterSizeScore < currentBest.ClusterSizeScore;
            }
            if (candidate.ClusterMergeCount != currentBest.ClusterMergeCount)
                return candidate.ClusterMergeCount > currentBest.ClusterMergeCount;

            // Lake is a flexible connector, but spending it on an existing river end
            // is preferable to using the same lake edge against ordinary grass.
            if (candidate.LakeToRiverConnections != currentBest.LakeToRiverConnections)
                return candidate.LakeToRiverConnections > currentBest.LakeToRiverConnections;

            if (candidate.QuestSpaceRisks != currentBest.QuestSpaceRisks)
                return candidate.QuestSpaceRisks < currentBest.QuestSpaceRisks;
            if (candidate.UnknownEdges != currentBest.UnknownEdges)
                return candidate.UnknownEdges < currentBest.UnknownEdges;
            if (candidate.Score != currentBest.Score)
                return candidate.Score > currentBest.Score;
            if (candidate.AdditionalRotation != currentBest.AdditionalRotation)
                return candidate.AdditionalRotation < currentBest.AdditionalRotation;

            Vector2Int candidatePosition = candidate.Slot.GridPos;
            Vector2Int bestPosition = currentBest.Slot.GridPos;
            return candidatePosition.x < bestPosition.x ||
                   (candidatePosition.x == bestPosition.x && candidatePosition.y < bestPosition.y);
        }

        private static RecommendationCandidate GetBestRecommendationForSlot(TileSlot slot, Tile tile)
        {
            RecommendationCandidate best = null;
            for (int rotation = 0; rotation < 6; rotation++)
            {
                RecommendationCandidate candidate = EvaluateCandidate(slot, tile, rotation);
                if (IsBetterRecommendation(candidate, best))
                {
                    best = candidate;
                }
            }

            return best;
        }

        private static int GetVirtualDirection(VirtualTile tile, int worldDirection)
        {
            return (worldDirection - tile.AdditionalRotation + 6) % 6;
        }

        private static GroupType GetVirtualGroupType(VirtualTile tile, int worldDirection)
        {
            if (tile?.Tile == null)
            {
                return null;
            }
            try
            {
                return tile.Tile.GetElementGroup(
                    GetVirtualDirection(tile, worldDirection),
                    Space.World)?.GroupType;
            }
            catch (NullReferenceException)
            {
                return null;
            }
        }

        private static bool VirtualEdgesMatch(
            VirtualTile first,
            int firstWorldDirection,
            VirtualTile second,
            int secondWorldDirection,
            out bool isUnknown)
        {
            isUnknown = first.IsUnknown || second.IsUnknown;
            if (isUnknown)
            {
                return true;
            }

            if (first?.Tile == null || second?.Tile == null)
            {
                return false;
            }

            try
            {
                int firstDirection = GetVirtualDirection(first, firstWorldDirection);
                int secondDirection = GetVirtualDirection(second, secondWorldDirection);
                bool nativeUnknown;
                return EdgesMatch(
                    first.Tile,
                    firstDirection,
                    second.Tile,
                    secondDirection,
                    out nativeUnknown);
            }
            catch (NullReferenceException)
            {
                // Some visible stack previews are only partially initialized. They
                // cannot participate in virtual lookahead yet, but must never break
                // the current-tile recommendation or automatic placement.
                return false;
            }
        }

        private static int GetColumnParity(Vector2Int position)
        {
            return position.x & 1;
        }

        private static void SetParityDirectionOffset(
            BoardSnapshot board,
            int parity,
            int direction,
            Vector2Int offset)
        {
            if (board == null || parity < 0 || parity > 1 ||
                direction < 0 || direction >= 6 || offset == Vector2Int.zero)
            {
                return;
            }
            if (board.HasDirectionOffsetByParity[parity, direction])
            {
                if (board.DirectionOffsetsByParity[parity, direction] != offset)
                {
                    board.DirectionOffsetConflicts++;
                }
                return;
            }
            board.DirectionOffsetsByParity[parity, direction] = offset;
            board.HasDirectionOffsetByParity[parity, direction] = true;
            if (!board.HasDirectionOffset[direction])
            {
                board.DirectionOffsets[direction] = offset;
                board.HasDirectionOffset[direction] = true;
            }
        }

        private static void RecordDirectionOffset(
            BoardSnapshot board,
            Vector2Int origin,
            int direction,
            Vector2Int offset)
        {
            if (board == null || offset == Vector2Int.zero)
            {
                return;
            }
            int parity = GetColumnParity(origin);
            SetParityDirectionOffset(board, parity, direction, offset);

            Vector2Int neighbor = origin + offset;
            int neighborParity = GetColumnParity(neighbor);
            int opposite = (direction + 3) % 6;
            SetParityDirectionOffset(
                board,
                neighborParity,
                opposite,
                new Vector2Int(-offset.x, -offset.y));
        }

        private static bool TryGetDirectionOffset(
            BoardSnapshot board,
            Vector2Int position,
            int direction,
            out Vector2Int offset)
        {
            offset = Vector2Int.zero;
            if (board == null || direction < 0 || direction >= 6)
            {
                return false;
            }
            int parity = GetColumnParity(position);
            if (board.HasDirectionOffsetByParity[parity, direction])
            {
                offset = board.DirectionOffsetsByParity[parity, direction];
                return true;
            }
            if (board.HasDirectionOffset[direction])
            {
                // Only an early-board fallback. Normal snapshots learn all twelve
                // parity/direction combinations from real slot-neighbor pairs.
                offset = board.DirectionOffsets[direction];
                return true;
            }
            return false;
        }

        private static bool TryGetNeighborPosition(
            BoardSnapshot board,
            Vector2Int position,
            int direction,
            out Vector2Int neighbor)
        {
            neighbor = position;
            Vector2Int offset;
            if (!TryGetDirectionOffset(board, position, direction, out offset))
            {
                return false;
            }
            neighbor = position + offset;
            return true;
        }

        private static Vector2Int GetNeighborPosition(
            BoardSnapshot board,
            Vector2Int position,
            int direction)
        {
            Vector2Int neighbor;
            return TryGetNeighborPosition(board, position, direction, out neighbor)
                ? neighbor
                : position;
        }

        private static string DescribeParityOffsets(BoardSnapshot board, int parity)
        {
            StringBuilder builder = new StringBuilder();
            for (int direction = 0; direction < 6; direction++)
            {
                if (direction > 0) builder.Append('|');
                if (!board.HasDirectionOffsetByParity[parity, direction])
                {
                    builder.Append('?');
                    continue;
                }
                Vector2Int offset = board.DirectionOffsetsByParity[parity, direction];
                builder.Append(offset.x);
                builder.Append(':');
                builder.Append(offset.y);
            }
            return builder.ToString();
        }

        private static BoardSnapshot BuildBoardSnapshot(
            Dictionary<Vector2Int, TileSlot> tileSlots,
            Tile currentTile)
        {
            if (tileSlots == null || tileSlots.Count == 0)
            {
                return null;
            }

            BoardSnapshot board = new BoardSnapshot();
            foreach (KeyValuePair<Vector2Int, TileSlot> pair in tileSlots)
            {
                board.BaseFrontier.Add(pair.Key);
                TileSlot slot = pair.Value;
                if (slot?.NeighborTiles == null)
                {
                    continue;
                }

                for (int direction = 0; direction < 6; direction++)
                {
                    Tile neighbor = slot.NeighborTiles[direction];
                    if (neighbor == null)
                    {
                        continue;
                    }

                    Vector2Int neighborPosition = neighbor.GridPos;
                    Vector2Int slotPosition = slot.GridPos;
                    Vector2Int offset = new Vector2Int(
                        neighborPosition.x - slotPosition.x,
                        neighborPosition.y - slotPosition.y);
                    if (offset != Vector2Int.zero)
                    {
                        RecordDirectionOffset(
                            board,
                            slotPosition,
                            direction,
                            offset);
                    }

                    if (neighbor != currentTile &&
                        (neighbor.State == TileState.placed || HiddenPreplacedTiles.Contains(neighbor)))
                    {
                        board.RealTiles[neighbor.GridPos] = new VirtualTile
                        {
                            Tile = neighbor,
                            AdditionalRotation = 0,
                            Position = neighbor.GridPos,
                            IsUnknown = HiddenPreplacedTiles.Contains(neighbor)
                        };
                    }
                }
            }

            for (int direction = 0; direction < 6; direction++)
            {
                int opposite = (direction + 3) % 6;
                if (!board.HasDirectionOffset[direction] && board.HasDirectionOffset[opposite])
                {
                    Vector2Int oppositeOffset = board.DirectionOffsets[opposite];
                    board.DirectionOffsets[direction] =
                        new Vector2Int(-oppositeOffset.x, -oppositeOffset.y);
                    board.HasDirectionOffset[direction] = true;
                }
            }

            // Vertical moves keep the same offset on both column parities. Copying
            // these observations closes the only combinations that may be absent on
            // a tiny opening board; diagonal pairs are learned through the real edge
            // and its opposite above.
            for (int parity = 0; parity < 2; parity++)
            {
                int otherParity = 1 - parity;
                for (int direction = 0; direction < 6; direction++)
                {
                    if (!board.HasDirectionOffsetByParity[parity, direction] &&
                        board.HasDirectionOffsetByParity[otherParity, direction])
                    {
                        Vector2Int otherOffset =
                            board.DirectionOffsetsByParity[otherParity, direction];
                        if (otherOffset.x == 0)
                        {
                            SetParityDirectionOffset(
                                board,
                                parity,
                                direction,
                                otherOffset);
                        }
                    }
                }
            }

            for (int direction = 0; direction < 6; direction++)
            {
                if (!board.HasDirectionOffset[direction])
                {
                    return null;
                }
            }
            int parityZeroDirections = 0;
            int parityOneDirections = 0;
            for (int direction = 0; direction < 6; direction++)
            {
                if (board.HasDirectionOffsetByParity[0, direction])
                    parityZeroDirections++;
                if (board.HasDirectionOffsetByParity[1, direction])
                    parityOneDirections++;
            }
            bool parityTopologyComplete =
                parityZeroDirections == 6 && parityOneDirections == 6;
            if (!LoggedBoardDirectionTopology)
            {
                LoggedBoardDirectionTopology = true;
                WriteSessionEvent(
                    "board_direction_topology",
                    $"\"parityZeroDirections\":{parityZeroDirections}," +
                    $"\"parityOneDirections\":{parityOneDirections}," +
                    $"\"complete\":{(parityTopologyComplete ? "true" : "false")}," +
                    $"\"conflicts\":{board.DirectionOffsetConflicts}," +
                    $"\"parityZeroOffsets\":{JsonString(DescribeParityOffsets(board, 0))}," +
                    $"\"parityOneOffsets\":{JsonString(DescribeParityOffsets(board, 1))}");
            }
            if (!parityTopologyComplete || board.DirectionOffsetConflicts > 0)
            {
                // Never feed a partially learned or contradictory topology into
                // virtual lookahead. Immediate native-slot evaluation remains safe
                // and can continue while a later board snapshot learns all offsets.
                return null;
            }
            return board;
        }

        private static bool HasMainBodyTerrain(VirtualTile tile)
        {
            if (tile?.Tile == null || tile.IsUnknown)
            {
                return true;
            }
            try
            {
                for (int worldDirection = 0; worldDirection < 6; worldDirection++)
                {
                    int tileDirection = GetVirtualDirection(tile, worldDirection);
                    GroupType primary = tile.Tile.GetElementGroup(
                        tileDirection,
                        Space.World)?.GroupType;
                    if (primary == null || IsCommonGroupType(primary))
                    {
                        return true;
                    }
                }
            }
            catch (Exception)
            {
                // Incomplete stack previews should bias toward the nearby, safe
                // interpretation rather than aborting recommendation generation.
                return true;
            }
            return false;
        }

        private static int GetMainBodyDistance(
            BoardSnapshot board,
            Vector2Int start,
            int maximumDistance = 6)
        {
            if (board == null)
            {
                return 0;
            }
            Queue<Vector2Int> pending = new Queue<Vector2Int>();
            Dictionary<Vector2Int, int> distanceByPosition =
                new Dictionary<Vector2Int, int>();
            pending.Enqueue(start);
            distanceByPosition[start] = 0;
            while (pending.Count > 0)
            {
                Vector2Int position = pending.Dequeue();
                int distance = distanceByPosition[position];
                VirtualTile tile;
                if (distance > 0 && board.RealTiles.TryGetValue(position, out tile) &&
                    HasMainBodyTerrain(tile))
                {
                    return distance;
                }
                if (distance >= maximumDistance)
                {
                    continue;
                }
                for (int direction = 0; direction < 6; direction++)
                {
                    Vector2Int next = GetNeighborPosition(board, position, direction);
                    if (distanceByPosition.ContainsKey(next))
                    {
                        continue;
                    }
                    distanceByPosition[next] = distance + 1;
                    pending.Enqueue(next);
                }
            }
            return maximumDistance + 1;
        }

        private static int CountHardPathForwardOpenSlots(
            BoardSnapshot board,
            Vector2Int origin,
            int worldDirection)
        {
            if (board == null || worldDirection < 0 || worldDirection >= 6)
            {
                return 0;
            }

            int leftDirection = (worldDirection + 5) % 6;
            int rightDirection = (worldDirection + 1) % 6;
            HashSet<Vector2Int> probes = new HashSet<Vector2Int>();
            Vector2Int forward = origin;
            for (int depth = 1; depth <= 3; depth++)
            {
                Vector2Int nextForward;
                if (!TryGetNeighborPosition(
                    board,
                    forward,
                    worldDirection,
                    out nextForward))
                {
                    break;
                }
                forward = nextForward;
                probes.Add(forward);
                if (depth <= 2)
                {
                    // Include the two natural 60-degree continuation choices. This
                    // rewards room for an S-bend as well as a straight extension.
                    Vector2Int left;
                    if (TryGetNeighborPosition(
                        board,
                        forward,
                        leftDirection,
                        out left))
                    {
                        probes.Add(left);
                    }
                    Vector2Int right;
                    if (TryGetNeighborPosition(
                        board,
                        forward,
                        rightDirection,
                        out right))
                    {
                        probes.Add(right);
                    }
                }
            }

            int openSlots = 0;
            foreach (Vector2Int probe in probes)
            {
                if (probe != origin && !board.RealTiles.ContainsKey(probe))
                {
                    openSlots++;
                }
            }
            return openSlots;
        }

        private static void EvaluateHardPathEndpointSpace(
            RecommendationCandidate candidate,
            BoardSnapshot board,
            Tile tile,
            int additionalRotation)
        {
            if (candidate == null || board == null || tile == null ||
                candidate.Slot?.NeighborTiles == null)
            {
                return;
            }

            int minimumOpenSlots = int.MaxValue;
            int totalOpenSlots = 0;
            int endpointCount = 0;
            for (int worldDirection = 0; worldDirection < 6; worldDirection++)
            {
                if (candidate.Slot.NeighborTiles[worldDirection] != null)
                {
                    continue;
                }

                int tileDirection = (worldDirection - additionalRotation + 6) % 6;
                bool stationEdge = IsUniversalStationEdge(tile, tileDirection);
                bool riverEdge = !stationEdge &&
                    EdgeHasGroupType(tile, tileDirection, GroupTypeId.Water) &&
                    !IsLakeEdge(tile, tileDirection);
                bool trackEdge = !stationEdge &&
                    EdgeHasGroupType(tile, tileDirection, GroupTypeId.TrainTracks);
                if (!riverEdge && !trackEdge)
                {
                    continue;
                }

                int openSlots = CountHardPathForwardOpenSlots(
                    board,
                    candidate.Slot.GridPos,
                    worldDirection);
                endpointCount++;
                minimumOpenSlots = Math.Min(minimumOpenSlots, openSlots);
                totalOpenSlots += openSlots;
            }

            candidate.HardPathOpenEndpointCount = endpointCount;
            candidate.HardPathMinimumForwardOpenSlots =
                endpointCount > 0 ? minimumOpenSlots : 0;
            candidate.HardPathTotalForwardOpenSlots = totalOpenSlots;
        }

        private static int CountBridgeReadySpaciousRegionLinks(
            BoardSnapshot board,
            Tile tile,
            int additionalRotation,
            Vector2Int proposedPosition)
        {
            if (board == null || tile == null)
            {
                return 0;
            }

            HashSet<Vector2Int> bridgePositions = new HashSet<Vector2Int>();
            for (int direction = 0; direction < 6; direction++)
            {
                Vector2Int bridgePosition =
                    GetNeighborPosition(board, proposedPosition, direction);
                if (board.RealTiles.ContainsKey(bridgePosition))
                {
                    continue;
                }

                int tileDirection = (direction - additionalRotation + 6) % 6;
                foreach (GroupType groupType in GetEdgeGroupTypes(tile, tileDirection))
                {
                    if (!IsCommonGroupType(groupType))
                    {
                        continue;
                    }

                    bool foundSpaciousRegion = false;
                    for (int outerDirection = 0; outerDirection < 6; outerDirection++)
                    {
                        Vector2Int outerPosition =
                            GetNeighborPosition(board, bridgePosition, outerDirection);
                        if (outerPosition == proposedPosition)
                        {
                            continue;
                        }

                        VirtualTile outerTile;
                        if (!board.RealTiles.TryGetValue(outerPosition, out outerTile) ||
                            outerTile?.Tile == null || outerTile.IsUnknown)
                        {
                            continue;
                        }

                        try
                        {
                            int outerWorldDirection = (outerDirection + 3) % 6;
                            int outerTileDirection =
                                GetVirtualDirection(outerTile, outerWorldDirection);
                            ElementGroup outerGroup = outerTile.Tile.GetElementGroup(
                                outerTileDirection,
                                Space.World,
                                groupType);
                            if (outerGroup != null &&
                                outerGroup.OpenEdges > SpaciousRegionOpenEdgeThreshold)
                            {
                                foundSpaciousRegion = true;
                                break;
                            }
                        }
                        catch (Exception)
                        {
                            // Preview tiles can be incomplete. A missing bridge
                            // signal should never invalidate a native-legal move.
                        }
                    }

                    if (foundSpaciousRegion)
                    {
                        bridgePositions.Add(bridgePosition);
                        break;
                    }
                }
            }
            return bridgePositions.Count;
        }

        private static void EvaluateSharedOpeningExtensions(
            RecommendationCandidate candidate,
            BoardSnapshot board,
            Tile tile,
            int additionalRotation)
        {
            if (candidate?.Slot == null || board == null || tile == null)
            {
                return;
            }

            HashSet<Vector2Int> riverBridges = new HashSet<Vector2Int>();
            HashSet<Vector2Int> trackBridges = new HashSet<Vector2Int>();
            HashSet<Vector2Int> villageBridges = new HashSet<Vector2Int>();
            Vector2Int proposedPosition = candidate.Slot.GridPos;
            for (int direction = 0; direction < 6; direction++)
            {
                Vector2Int bridgePosition;
                if (!TryGetNeighborPosition(
                    board,
                    proposedPosition,
                    direction,
                    out bridgePosition) ||
                    board.RealTiles.ContainsKey(bridgePosition))
                {
                    continue;
                }

                int tileDirection = (direction - additionalRotation + 6) % 6;
                bool station = IsUniversalStationEdge(tile, tileDirection);
                bool candidateRiver = !station &&
                    EdgeHasGroupType(tile, tileDirection, GroupTypeId.Water) &&
                    !IsLakeEdge(tile, tileDirection);
                bool candidateTrack = !station &&
                    EdgeHasGroupType(tile, tileDirection, GroupTypeId.TrainTracks);
                bool candidateVillage = !station &&
                    EdgeHasGroupType(tile, tileDirection, GroupTypeId.Village);
                if (!candidateRiver && !candidateTrack && !candidateVillage)
                {
                    continue;
                }

                for (int outerDirection = 0; outerDirection < 6; outerDirection++)
                {
                    Vector2Int outerPosition;
                    if (!TryGetNeighborPosition(
                        board,
                        bridgePosition,
                        outerDirection,
                        out outerPosition) ||
                        outerPosition == proposedPosition)
                    {
                        continue;
                    }

                    VirtualTile outerTile;
                    if (!board.RealTiles.TryGetValue(outerPosition, out outerTile) ||
                        outerTile?.Tile == null || outerTile.IsUnknown)
                    {
                        continue;
                    }

                    try
                    {
                        int outerWorldDirection = (outerDirection + 3) % 6;
                        int outerTileDirection =
                            GetVirtualDirection(outerTile, outerWorldDirection);
                        bool outerStation = IsUniversalStationEdge(
                            outerTile.Tile,
                            outerTileDirection);
                        if (outerStation)
                        {
                            // A station is universally compatible but does not
                            // identify which network should own this future bridge.
                            continue;
                        }
                        if (candidateRiver &&
                            EdgeHasGroupType(
                                outerTile.Tile,
                                outerTileDirection,
                                GroupTypeId.Water) &&
                            !IsLakeEdge(outerTile.Tile, outerTileDirection))
                        {
                            riverBridges.Add(bridgePosition);
                        }
                        if (candidateTrack &&
                            EdgeHasGroupType(
                                outerTile.Tile,
                                outerTileDirection,
                                GroupTypeId.TrainTracks))
                        {
                            trackBridges.Add(bridgePosition);
                        }
                        if (candidateVillage &&
                            EdgeHasGroupType(
                                outerTile.Tile,
                                outerTileDirection,
                                GroupTypeId.Village))
                        {
                            villageBridges.Add(bridgePosition);
                        }
                    }
                    catch (Exception exception)
                    {
                        // Stack previews can be incomplete; a missing bridge bonus
                        // must never reject an otherwise native-legal placement.
                        ReportStrategyException(exception);
                    }
                }
            }

            candidate.BridgeReadyRiverLinks = riverBridges.Count;
            candidate.BridgeReadyTrackLinks = trackBridges.Count;
            candidate.BridgeReadyVillageLinks = villageBridges.Count;
        }

        private static bool IsSameOrAdjacentPosition(
            BoardSnapshot board,
            Vector2Int first,
            Vector2Int second)
        {
            if (first == second)
            {
                return true;
            }
            for (int direction = 0; direction < 6; direction++)
            {
                if (GetNeighborPosition(board, second, direction) == first)
                {
                    return true;
                }
            }
            return false;
        }

        private static void CountNearbyOpenHardEndpoints(
            BoardSnapshot board,
            Vector2Int proposedPosition,
            out int riverEnds,
            out int trackEnds,
            out int distinctEnds)
        {
            riverEnds = 0;
            trackEnds = 0;
            distinctEnds = 0;
            if (board == null)
            {
                return;
            }
            HashSet<Vector2Int> nearbyRiverTargets = new HashSet<Vector2Int>();
            HashSet<Vector2Int> nearbyTrackTargets = new HashSet<Vector2Int>();
            foreach (VirtualTile placed in board.RealTiles.Values)
            {
                if (placed?.Tile == null || placed.IsUnknown)
                {
                    continue;
                }
                for (int worldDirection = 0; worldDirection < 6; worldDirection++)
                {
                    Vector2Int target =
                        GetNeighborPosition(board, placed.Position, worldDirection);
                    if (board.RealTiles.ContainsKey(target) ||
                        !IsSameOrAdjacentPosition(board, proposedPosition, target))
                    {
                        continue;
                    }
                    try
                    {
                        int tileDirection = GetVirtualDirection(placed, worldDirection);
                        bool station = IsUniversalStationEdge(placed.Tile, tileDirection);
                        bool river = !station &&
                            EdgeHasGroupType(
                                placed.Tile,
                                tileDirection,
                                GroupTypeId.Water) &&
                            !IsLakeEdge(placed.Tile, tileDirection);
                        bool track = !station &&
                            EdgeHasGroupType(
                                placed.Tile,
                                tileDirection,
                                GroupTypeId.TrainTracks);
                        if (river)
                        {
                            nearbyRiverTargets.Add(target);
                        }
                        if (track)
                        {
                            nearbyTrackTargets.Add(target);
                        }
                    }
                    catch (Exception)
                    {
                        // A partially initialized tile cannot reserve a reliable
                        // endpoint corridor; native legality remains authoritative.
                    }
                }
            }
            riverEnds = nearbyRiverTargets.Count;
            trackEnds = nearbyTrackTargets.Count;
            nearbyRiverTargets.UnionWith(nearbyTrackTargets);
            distinctEnds = nearbyRiverTargets.Count;
        }

        private static bool TryGetVirtualTile(
            BoardSnapshot board,
            SearchState state,
            Vector2Int position,
            out VirtualTile tile)
        {
            for (int index = state.Placements.Count - 1; index >= 0; index--)
            {
                VirtualTile placement = state.Placements[index];
                if (placement.Position == position)
                {
                    tile = placement;
                    return true;
                }
            }
            return board.RealTiles.TryGetValue(position, out tile);
        }

        private static HashSet<Vector2Int> GetVirtualFrontier(BoardSnapshot board, SearchState state)
        {
            HashSet<Vector2Int> frontier = new HashSet<Vector2Int>(board.BaseFrontier);
            foreach (VirtualTile placement in state.Placements)
            {
                frontier.Remove(placement.Position);
                for (int direction = 0; direction < 6; direction++)
                {
                    frontier.Add(
                        GetNeighborPosition(board, placement.Position, direction));
                }
            }

            List<Vector2Int> occupiedPositions = new List<Vector2Int>();
            foreach (Vector2Int position in frontier)
            {
                VirtualTile ignored;
                if (TryGetVirtualTile(board, state, position, out ignored))
                {
                    occupiedPositions.Add(position);
                }
            }
            foreach (Vector2Int occupiedPosition in occupiedPositions)
            {
                frontier.Remove(occupiedPosition);
            }
            return frontier;
        }

        private static bool IsCausallyRelevantFuturePosition(
            BoardSnapshot board,
            SearchState state,
            Vector2Int position)
        {
            if (board == null || state == null || state.Placements.Count == 0)
            {
                return false;
            }
            // Placements[0] is the current root candidate. At depth one this requires
            // direct contact with it. At depth two, contact with either the root or the
            // first future placement forms a continuous causal chain.
            foreach (VirtualTile priorPlacement in state.Placements)
            {
                for (int direction = 0; direction < 6; direction++)
                {
                    if (GetNeighborPosition(
                        board,
                        priorPlacement.Position,
                        direction) == position)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool IsVirtualFrontierPosition(
            BoardSnapshot board,
            SearchState state,
            Vector2Int position)
        {
            VirtualTile occupied;
            if (TryGetVirtualTile(board, state, position, out occupied))
            {
                return false;
            }
            if (board.BaseFrontier.Contains(position))
            {
                return true;
            }
            foreach (VirtualTile placement in state.Placements)
            {
                for (int direction = 0; direction < 6; direction++)
                {
                    if (GetNeighborPosition(
                        board,
                        placement.Position,
                        direction) == position)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool PatternCanFillRequirements(
            TilePatternEntry pattern,
            string[] requirements)
        {
            string[] edges = pattern?.Edges;
            if (edges.Length != 6)
            {
                return false;
            }
            for (int rotation = 0; rotation < 6; rotation++)
            {
                bool fits = true;
                for (int direction = 0; direction < 6; direction++)
                {
                    string required = requirements[direction];
                    if (string.IsNullOrEmpty(required))
                    {
                        continue;
                    }
                    string edge = edges[(direction - rotation + 6) % 6];
                    if (!PatternEdgesCompatible(edge, required))
                    {
                        fits = false;
                        break;
                    }
                }
                if (fits)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool PatternEdgesCompatible(string first, string second)
        {
            if (string.IsNullOrEmpty(first) || string.IsNullOrEmpty(second))
            {
                return true;
            }
            if (first == second)
            {
                return true;
            }
            if (first == "Hybrid" || second == "Hybrid")
            {
                return true;
            }
            if (first == "Station" || second == "Station")
            {
                string other = first == "Station" ? second : first;
                return other == "Empty" || other == "River" || other == "Lake" ||
                       other == "Water" || other == "TrainTracks" || other == "Station";
            }
            if (first == "Lake" || second == "Lake")
            {
                string other = first == "Lake" ? second : first;
                return other == "Empty" || other == "River" || other == "Lake" ||
                       other == "Water";
            }
            // Old observations used Water for both river and lake.
            if (first == "Water" || second == "Water")
            {
                string other = first == "Water" ? second : first;
                return other == "Empty" || other == "River" || other == "Lake" ||
                       other == "Water";
            }
            return false;
        }

        private static string GetRequirementCacheKey(string[] requirements)
        {
            string best = null;
            for (int shift = 0; shift < 6; shift++)
            {
                StringBuilder builder = new StringBuilder(64);
                for (int direction = 0; direction < 6; direction++)
                {
                    if (direction > 0) builder.Append('|');
                    string value = requirements[(direction + shift) % 6];
                    builder.Append(string.IsNullOrEmpty(value) ? "*" : value);
                }
                string rotated = builder.ToString();
                if (best == null || string.CompareOrdinal(rotated, best) < 0)
                {
                    best = rotated;
                }
            }
            return best ?? "*|*|*|*|*|*";
        }

        private static int GetFrontierFillabilityPermille(
            BoardSnapshot board,
            SearchState state,
            Vector2Int position)
        {
            if (ObservedTileCount < 12 || TilePatternFrequency.Count == 0)
            {
                return 500;
            }
            string[] requirements = new string[6];
            bool hasNeighbor = false;
            for (int direction = 0; direction < 6; direction++)
            {
                VirtualTile neighbor;
                Vector2Int neighborPosition =
                    GetNeighborPosition(board, position, direction);
                if (!TryGetVirtualTile(board, state, neighborPosition, out neighbor))
                {
                    continue;
                }
                hasNeighbor = true;
                if (neighbor.IsUnknown)
                {
                    continue;
                }
                int oppositeDirection = (direction + 3) % 6;
                int neighborTileDirection = GetVirtualDirection(neighbor, oppositeDirection);
                requirements[direction] = DescribeEdgeForModel(
                    neighbor.Tile,
                    neighborTileDirection);
            }
            if (!hasNeighbor)
            {
                return 0;
            }

            string cacheKey = GetRequirementCacheKey(requirements);
            int cachedScore;
            if (FillabilityScoreCache.TryGetValue(cacheKey, out cachedScore))
            {
                FillabilityCacheHits++;
                return cachedScore;
            }
            FillabilityCacheMisses++;
            int compatible = 0;
            foreach (TilePatternEntry pattern in CompiledTilePatterns.Values)
            {
                if (PatternCanFillRequirements(pattern, requirements))
                {
                    compatible += pattern.Count;
                }
            }
            float probability = (compatible + 2f) / (ObservedTileCount + 4f);
            int permille = Mathf.Clamp(Mathf.RoundToInt(probability * 1000f), 1, 1000);
            FillabilityScoreCache[cacheKey] = permille;
            return permille;
        }

        private static int ScoreFrontierFillability(
            BoardSnapshot board,
            SearchState state,
            Vector2Int position)
        {
            float probability = GetFrontierFillabilityPermille(board, state, position) / 1000f;
            return Mathf.Clamp(Mathf.RoundToInt((probability - 0.35f) * 220f), -140, 110);
        }

        private static int ScoreVirtualFrontierPosition(
            BoardSnapshot board,
            SearchState state,
            Vector2Int position,
            out bool hasGrass,
            out int nonGrassTypeCount,
            out int waterEdges,
            out int trainTrackEdges)
        {
            hasGrass = false;
            waterEdges = 0;
            trainTrackEdges = 0;
            bool hasNeighbor = false;
            HashSet<GroupTypeId> nonGrassTypes = new HashSet<GroupTypeId>();
            for (int direction = 0; direction < 6; direction++)
            {
                VirtualTile neighbor;
                Vector2Int neighborPosition =
                    GetNeighborPosition(board, position, direction);
                if (!TryGetVirtualTile(board, state, neighborPosition, out neighbor))
                {
                    continue;
                }

                hasNeighbor = true;
                if (neighbor.IsUnknown)
                {
                    // An unrevealed quest edge is flexible for planning purposes.
                    hasGrass = true;
                    continue;
                }

                int neighborWorldDirection = (direction + 3) % 6;
                int neighborTileDirection =
                    GetVirtualDirection(neighbor, neighborWorldDirection);
                if (IsUniversalStationEdge(neighbor.Tile, neighborTileDirection))
                {
                    // A station edge accepts grass, water, or train tracks and does
                    // not impose a fixed rare requirement on this frontier slot.
                    hasGrass = true;
                    continue;
                }

                GroupType groupType = GetVirtualGroupType(
                    neighbor,
                    neighborWorldDirection);
                if (groupType == null)
                {
                    hasGrass = true;
                    continue;
                }

                if (groupType.id == GroupTypeId.Water &&
                    IsLakeEdge(neighbor.Tile, neighborTileDirection))
                {
                    // Lake edges are flexible: the game lets them meet grass, lake,
                    // river and station. They should not make an empty slot look like
                    // it requires a rare river tile.
                    hasGrass = true;
                    continue;
                }

                nonGrassTypes.Add(groupType.id);
                if (groupType.id == GroupTypeId.Water)
                {
                    waterEdges++;
                }
                else if (groupType.id == GroupTypeId.TrainTracks)
                {
                    trainTrackEdges++;
                }
            }

            nonGrassTypeCount = nonGrassTypes.Count;
            if (!hasNeighbor)
            {
                return 0;
            }

            int score;
            if (hasGrass)
            {
                score = nonGrassTypeCount == 0
                    ? 110
                    : nonGrassTypeCount == 1
                        ? 95
                        : nonGrassTypeCount == 2
                            ? 25
                            : -170 - 150 * (nonGrassTypeCount - 3);
            }
            else
            {
                score = nonGrassTypeCount <= 1
                    ? 60
                    : nonGrassTypeCount == 2
                        ? 0
                        : -200 - 170 * (nonGrassTypeCount - 3);
            }

            // Water and especially train-track boundaries are scarce, so prefer
            // consuming them now instead of leaving them on the future frontier.
            score -= waterEdges * 120;
            score -= trainTrackEdges * 150;
            score += ScoreFrontierFillability(board, state, position);
            return score;
        }

        private static FrontierImpact EvaluateFrontierImpact(
            BoardSnapshot board,
            SearchState state,
            VirtualTile proposedPlacement)
        {
            FrontierImpact impact = new FrontierImpact();
            if (board == null || state == null || proposedPlacement == null)
            {
                return impact;
            }

            try
            {
                SearchState after = state.Clone();
                after.Placements.Add(proposedPlacement);
                HashSet<Vector2Int> affectedPositions = new HashSet<Vector2Int>
                {
                    proposedPlacement.Position
                };
                for (int direction = 0; direction < 6; direction++)
                {
                    affectedPositions.Add(
                        GetNeighborPosition(
                            board,
                            proposedPlacement.Position,
                            direction));
                }

                foreach (Vector2Int position in affectedPositions)
                {
                    int beforeScore = 0;
                    int beforeFillability = 0;
                    if (IsVirtualFrontierPosition(board, state, position))
                    {
                        bool ignoredGrass;
                        int ignoredTypes;
                        int ignoredWater;
                        int ignoredTracks;
                        beforeScore = ScoreVirtualFrontierPosition(
                            board,
                            state,
                            position,
                            out ignoredGrass,
                            out ignoredTypes,
                            out ignoredWater,
                            out ignoredTracks);
                        beforeFillability = ScoreFrontierFillability(board, state, position);
                    }

                    int afterScore = 0;
                    int afterFillability = 0;
                    if (IsVirtualFrontierPosition(board, after, position))
                    {
                        bool ignoredGrass;
                        int ignoredTypes;
                        int ignoredWater;
                        int ignoredTracks;
                        afterScore = ScoreVirtualFrontierPosition(
                            board,
                            after,
                            position,
                            out ignoredGrass,
                            out ignoredTypes,
                            out ignoredWater,
                            out ignoredTracks);
                        afterFillability = ScoreFrontierFillability(board, after, position);
                    }
                    impact.ScoreDelta += afterScore - beforeScore;
                    impact.FillabilityScoreDelta += afterFillability - beforeFillability;
                }

                // The directly changed slots above cover only the first ring. Also
                // inspect the complete two-step neighborhood after placement. This
                // differentiates equally legal moves by the actual edge combinations
                // they leave nearby, even when a second-ring slot itself did not
                // change during this placement.
                HashSet<Vector2Int> firstRing = new HashSet<Vector2Int>();
                HashSet<Vector2Int> twoRingNeighborhood = new HashSet<Vector2Int>();
                for (int direction = 0; direction < 6; direction++)
                {
                    Vector2Int first =
                        GetNeighborPosition(
                            board,
                            proposedPlacement.Position,
                            direction);
                    firstRing.Add(first);
                    twoRingNeighborhood.Add(first);
                }
                foreach (Vector2Int first in firstRing)
                {
                    for (int direction = 0; direction < 6; direction++)
                    {
                        Vector2Int second =
                            GetNeighborPosition(board, first, direction);
                        if (second != proposedPlacement.Position)
                        {
                            twoRingNeighborhood.Add(second);
                        }
                    }
                }

                double weightedLogProbability = 0.0;
                int probabilityWeight = 0;
                int minimumPermille = 1000;
                foreach (Vector2Int position in twoRingNeighborhood)
                {
                    if (!IsVirtualFrontierPosition(board, after, position))
                    {
                        continue;
                    }
                    int permille = GetFrontierFillabilityPermille(board, after, position);
                    int weight = firstRing.Contains(position) ? 2 : 1;
                    weightedLogProbability +=
                        Math.Log(Math.Max(0.001, permille / 1000.0)) * weight;
                    probabilityWeight += weight;
                    minimumPermille = Math.Min(minimumPermille, permille);
                    impact.TwoRingFillabilitySlots++;
                }
                if (probabilityWeight > 0)
                {
                    impact.TwoRingFillabilityPermille = Mathf.Clamp(
                        (int)Math.Round(
                            Math.Exp(weightedLogProbability / probabilityWeight) * 1000.0),
                        1,
                        1000);
                    impact.TwoRingMinimumFillabilityPermille = minimumPermille;
                    int localProbabilityScore = Mathf.Clamp(
                        Mathf.RoundToInt((impact.TwoRingFillabilityPermille - 350) * 0.70f),
                        -245,
                        455);
                    if (minimumPermille < 120)
                    {
                        localProbabilityScore -= 120 - minimumPermille;
                    }
                    impact.ScoreDelta += localProbabilityScore;
                    impact.FillabilityScoreDelta += localProbabilityScore;
                }

                for (int direction = 0; direction < 6; direction++)
                {
                    Vector2Int frontierPosition =
                        GetNeighborPosition(
                            board,
                            proposedPlacement.Position,
                            direction);
                    if (!IsVirtualFrontierPosition(board, after, frontierPosition))
                    {
                        continue;
                    }

                    bool hasGrass;
                    int typeCount;
                    int waterEdges;
                    int trainTrackEdges;
                    ScoreVirtualFrontierPosition(
                        board,
                        after,
                        frontierPosition,
                        out hasGrass,
                        out typeCount,
                        out waterEdges,
                        out trainTrackEdges);
                    if (hasGrass)
                    {
                        impact.GrassSlots++;
                    }
                    if (typeCount <= 1)
                    {
                        impact.SimpleSlots++;
                    }
                    else if (typeCount == 2)
                    {
                        impact.TwoTypeSlots++;
                    }
                    else
                    {
                        impact.ComplexSlots++;
                    }
                    impact.WaterEdges += waterEdges;
                    impact.TrainTrackEdges += trainTrackEdges;
                }
            }
            catch (Exception exception)
            {
                ReportStrategyException(exception);
                return new FrontierImpact();
            }
            return impact;
        }

        private static VirtualCandidate EvaluateVirtualCandidate(
            BoardSnapshot board,
            SearchState state,
            Tile tile,
            Vector2Int position,
            int additionalRotation)
        {
            VirtualTile existing;
            if (TryGetVirtualTile(board, state, position, out existing))
            {
                return null;
            }

            VirtualTile candidateTile = new VirtualTile
            {
                Tile = tile,
                AdditionalRotation = additionalRotation,
                Position = position,
                IsUnknown = false
            };
            VirtualCandidate candidate = new VirtualCandidate
            {
                Position = position,
                AdditionalRotation = additionalRotation
            };

            bool hasNeighbor = false;
            for (int direction = 0; direction < 6; direction++)
            {
                VirtualTile neighbor;
                Vector2Int neighborPosition =
                    GetNeighborPosition(board, position, direction);
                if (!TryGetVirtualTile(board, state, neighborPosition, out neighbor))
                {
                    continue;
                }

                hasNeighbor = true;
                bool edgeUnknown;
                if (!VirtualEdgesMatch(
                    candidateTile,
                    direction,
                    neighbor,
                    (direction + 3) % 6,
                    out edgeUnknown))
                {
                    return null;
                }

                candidate.MatchingEdges++;
                if (edgeUnknown)
                {
                    candidate.UnknownEdges++;
                    continue;
                }

                GroupType candidateGroupType = GetVirtualGroupType(candidateTile, direction);
                GroupType neighborGroupType = GetVirtualGroupType(neighbor, (direction + 3) % 6);
                int candidateDirection = GetVirtualDirection(candidateTile, direction);
                int neighborDirection = GetVirtualDirection(neighbor, (direction + 3) % 6);
                if (EdgeHasGroupType(candidateTile.Tile, candidateDirection, GroupTypeId.Water) &&
                    EdgeHasGroupType(neighbor.Tile, neighborDirection, GroupTypeId.Water))
                {
                    candidate.WaterConnections++;
                }
                if (EdgeHasGroupType(candidateTile.Tile, candidateDirection, GroupTypeId.TrainTracks) &&
                    EdgeHasGroupType(neighbor.Tile, neighborDirection, GroupTypeId.TrainTracks))
                {
                    candidate.TrainTrackConnections++;
                }
                if (SameGroupType(candidateGroupType, neighborGroupType) &&
                    IsCommonGroupType(candidateGroupType))
                {
                    candidate.CommonGroupConnections++;
                }
            }

            if (!hasNeighbor)
            {
                return null;
            }

            FrontierImpact frontierImpact = EvaluateFrontierImpact(
                board,
                state,
                candidateTile);
            candidate.FrontierScore = frontierImpact.ScoreDelta;
            candidate.Score =
                Weighted(candidate.MatchingEdges * 100, 0) +
                Weighted(GetPerfectMatchPriorityBonus(candidate.MatchingEdges, 0), 1) +
                Weighted(candidate.WaterConnections * 300, 4) +
                Weighted(candidate.TrainTrackConnections * 360, 5) +
                Weighted(candidate.CommonGroupConnections * 70, 6) -
                Weighted(candidate.UnknownEdges * 25, 12) +
                Weighted(candidate.FrontierScore, 8);
            return candidate;
        }

        private static void AddTopVirtualCandidate(
            List<VirtualCandidate> candidates,
            VirtualCandidate candidate,
            int maximumCount)
        {
            if (candidate == null)
            {
                return;
            }

            int insertIndex = 0;
            while (insertIndex < candidates.Count)
            {
                VirtualCandidate existing = candidates[insertIndex];
                if (existing.MatchingEdges < candidate.MatchingEdges ||
                    (existing.MatchingEdges == candidate.MatchingEdges &&
                     existing.Score < candidate.Score))
                {
                    break;
                }
                insertIndex++;
            }
            candidates.Insert(insertIndex, candidate);
            if (candidates.Count > maximumCount)
            {
                candidates.RemoveAt(candidates.Count - 1);
            }
        }

        private static List<FutureTilePreview> GetFutureTilePreviews()
        {
            if (CachedTileStack == null)
            {
                CachedTileStack = UnityEngine.Object.FindObjectOfType<TileStack>();
            }

            List<FutureTilePreview> previews = new List<FutureTilePreview>();
            for (int index = 1; index <= 2; index++)
            {
                FutureTilePreview preview = new FutureTilePreview { StackIndex = index };
                if (CachedTileStack != null)
                {
                    try
                    {
                        preview.Tile = CachedTileStack.GetStackedTile(index);
                        preview.Ready = CanEvaluateFutureTile(preview.Tile);
                        if (preview.Ready)
                        {
                            preview.EdgeSignature = DescribeTileEdges(preview.Tile);
                        }
                    }
                    catch (Exception)
                    {
                        preview.Ready = false;
                        preview.EdgeSignature = string.Empty;
                    }
                }
                previews.Add(preview);
            }
            return previews;
        }

        private static List<FutureTilePreview> GetPanelTilePreviews()
        {
            if (CachedTilePlacer == null)
            {
                CachedTilePlacer = UnityEngine.Object.FindObjectOfType<TilePlacer>();
            }
            if (CachedTileStack == null)
            {
                CachedTileStack = UnityEngine.Object.FindObjectOfType<TileStack>();
            }

            Tile currentTile = CachedTilePlacer == null ? null : CachedTilePlacer.CurrentTile;
            if (currentTile == null && CachedTileStack != null)
            {
                try
                {
                    currentTile = CachedTileStack.GetStackedTile(0);
                }
                catch (Exception)
                {
                    currentTile = null;
                }
            }

            FutureTilePreview currentPreview = new FutureTilePreview
            {
                StackIndex = 0,
                Tile = currentTile,
                Ready = CanEvaluateFutureTile(currentTile)
            };
            if (currentPreview.Ready)
            {
                try
                {
                    currentPreview.EdgeSignature = DescribeTileEdges(currentTile);
                }
                catch (Exception)
                {
                    currentPreview.Ready = false;
                    currentPreview.EdgeSignature = string.Empty;
                }
            }

            List<FutureTilePreview> previews = new List<FutureTilePreview>
            {
                currentPreview
            };
            previews.AddRange(GetFutureTilePreviews());
            return previews;
        }

        private static List<Tile> GetVisibleFutureTiles()
        {
            List<Tile> futureTiles = new List<Tile>();
            foreach (FutureTilePreview preview in GetFutureTilePreviews())
            {
                // Future order is significant. Never compress away a missing preview,
                // otherwise stack[2] could be simulated as if it were stack[1].
                if (!preview.Ready || preview.Tile == null)
                {
                    break;
                }
                futureTiles.Add(preview.Tile);
            }
            return futureTiles;
        }

        private static bool CanEvaluateFutureTile(Tile tile)
        {
            if (tile == null || !tile.Generated)
            {
                return false;
            }
            try
            {
                for (int direction = 0; direction < 6; direction++)
                {
                    tile.GetElementGroup(direction, Space.World);
                    tile.GetHybridEdges(direction, Space.World);
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static int CompareLookaheadStates(SearchState left, SearchState right)
        {
            if (ReferenceEquals(left, right)) return 0;
            if (left == null) return 1;
            if (right == null) return -1;
            int result = right.FutureFirstMatchingEdges.CompareTo(left.FutureFirstMatchingEdges);
            if (result != 0) return result;
            result = right.FutureSecondMatchingEdges.CompareTo(left.FutureSecondMatchingEdges);
            if (result != 0) return result;
            result = right.FutureSixEdgeSlots.CompareTo(left.FutureSixEdgeSlots);
            if (result != 0) return result;
            result = right.FutureFiveEdgeSlots.CompareTo(left.FutureFiveEdgeSlots);
            if (result != 0) return result;
            result = right.FutureDepth.CompareTo(left.FutureDepth);
            return result != 0 ? result : right.Score.CompareTo(left.Score);
        }

        private static bool IsBetterLookaheadState(SearchState candidate, SearchState current)
        {
            return current == null || CompareLookaheadStates(candidate, current) < 0;
        }

        private static void ApplyVisibleTileLookahead(
            List<RecommendationCandidate> candidates,
            BoardSnapshot board,
            Tile currentTile)
        {
            if (candidates == null || candidates.Count == 0)
            {
                return;
            }

            foreach (RecommendationCandidate candidate in candidates)
            {
                candidate.Score = candidate.ImmediateScore;
                candidate.OfflinePolicyScore = GetOfflineForesightScore(candidate);
                candidate.LookaheadScore = 0;
                candidate.FutureTilesConsidered = 0;
                candidate.FutureFirstMatchingEdges = 0;
                candidate.FutureSecondMatchingEdges = 0;
                candidate.FutureSixEdgeSlots = 0;
                candidate.FutureFiveEdgeSlots = 0;
                candidate.FuturePlan = string.Empty;
            }

            List<Tile> futureTiles = GetVisibleFutureTiles();
            if (futureTiles.Count == 0 || board == null)
            {
                return;
            }

            candidates.Sort((left, right) =>
            {
                if (ReferenceEquals(left, right))
                {
                    return 0;
                }
                if (IsBetterRecommendation(left, right))
                {
                    return -1;
                }
                return IsBetterRecommendation(right, left) ? 1 : 0;
            });
            int rootCount = Math.Min(LookaheadRootWidth, candidates.Count);
            List<SearchState> states = new List<SearchState>();
            for (int index = 0; index < rootCount; index++)
            {
                RecommendationCandidate root = candidates[index];
                SearchState state = new SearchState
                {
                    Root = root,
                    Score = root.ImmediateScore
                };
                state.Placements.Add(new VirtualTile
                {
                    Tile = currentTile,
                    AdditionalRotation = root.AdditionalRotation,
                    Position = root.Slot.GridPos,
                    IsUnknown = false
                });
                states.Add(state);
            }

            int[] futureWeights =
            {
                Weighted(55, 10),
                Weighted(32, 11)
            };
            for (int depth = 0; depth < futureTiles.Count && depth < futureWeights.Length; depth++)
            {
                List<SearchState> nextStates = new List<SearchState>();
                foreach (SearchState state in states)
                {
                    HashSet<Vector2Int> frontier = GetVirtualFrontier(board, state);
                    List<VirtualCandidate> bestExpansions = new List<VirtualCandidate>();
                    foreach (Vector2Int position in frontier)
                    {
                        if (!IsCausallyRelevantFuturePosition(board, state, position))
                        {
                            continue;
                        }
                        for (int rotation = 0; rotation < 6; rotation++)
                        {
                            AddTopVirtualCandidate(
                                bestExpansions,
                                EvaluateVirtualCandidate(
                                    board,
                                    state,
                                    futureTiles[depth],
                                    position,
                                    rotation),
                                LookaheadBeamWidth);
                        }
                    }

                    HashSet<Vector2Int> sixEdgePositions = new HashSet<Vector2Int>();
                    HashSet<Vector2Int> fiveEdgePositions = new HashSet<Vector2Int>();
                    foreach (VirtualCandidate expansion in bestExpansions)
                    {
                        if (expansion.MatchingEdges == 6) sixEdgePositions.Add(expansion.Position);
                        else if (expansion.MatchingEdges == 5) fiveEdgePositions.Add(expansion.Position);
                    }

                    foreach (VirtualCandidate expansion in bestExpansions)
                    {
                        SearchState child = state.Clone();
                        child.Placements.Add(new VirtualTile
                        {
                            Tile = futureTiles[depth],
                            AdditionalRotation = expansion.AdditionalRotation,
                            Position = expansion.Position,
                            IsUnknown = false
                        });
                        child.Score += expansion.Score * futureWeights[depth] / 100;
                        child.FutureDepth = depth + 1;
                        int strategicFutureMatch = expansion.MatchingEdges >= 4
                            ? expansion.MatchingEdges
                            : 0;
                        if (strategicFutureMatch > child.FutureFirstMatchingEdges)
                        {
                            child.FutureSecondMatchingEdges = child.FutureFirstMatchingEdges;
                            child.FutureFirstMatchingEdges = strategicFutureMatch;
                        }
                        else if (strategicFutureMatch > child.FutureSecondMatchingEdges)
                        {
                            child.FutureSecondMatchingEdges = strategicFutureMatch;
                        }
                        child.FutureSixEdgeSlots += sixEdgePositions.Count;
                        child.FutureFiveEdgeSlots += fiveEdgePositions.Count;
                        string planStep =
                            $"{depth + 1}:({expansion.Position.x},{expansion.Position.y})" +
                            $"r{expansion.AdditionalRotation}/s{expansion.Score}";
                        child.Plan = string.IsNullOrEmpty(child.Plan)
                            ? planStep
                            : child.Plan + ";" + planStep;
                        nextStates.Add(child);
                    }
                }

                if (nextStates.Count == 0)
                {
                    break;
                }
                nextStates.Sort(CompareLookaheadStates);
                if (nextStates.Count > LookaheadBeamWidth)
                {
                    nextStates.RemoveRange(LookaheadBeamWidth, nextStates.Count - LookaheadBeamWidth);
                }
                states = nextStates;
            }

            Dictionary<RecommendationCandidate, SearchState> bestStates =
                new Dictionary<RecommendationCandidate, SearchState>();
            foreach (SearchState state in states)
            {
                RecommendationCandidate root = state.Root;
                SearchState current;
                bestStates.TryGetValue(root, out current);
                if (IsBetterLookaheadState(state, current)) bestStates[root] = state;
            }
            foreach (KeyValuePair<RecommendationCandidate, SearchState> pair in bestStates)
            {
                RecommendationCandidate root = pair.Key;
                SearchState state = pair.Value;
                root.Score = state.Score;
                root.LookaheadScore = state.Score - root.ImmediateScore;
                root.FutureTilesConsidered = state.FutureDepth;
                root.FutureFirstMatchingEdges = state.FutureFirstMatchingEdges;
                root.FutureSecondMatchingEdges = state.FutureSecondMatchingEdges;
                root.FutureSixEdgeSlots = state.FutureSixEdgeSlots;
                root.FutureFiveEdgeSlots = state.FutureFiveEdgeSlots;
                root.FuturePlan = state.Plan;
                // Future fields are part of the learned observation. Recompute
                // after lookahead so the soft comparator sees the full state.
                root.OfflinePolicyScore = GetOfflineForesightScore(root);
            }
        }

        private static string DescribeTileEdges(Tile tile)
        {
            if (tile == null)
            {
                return string.Empty;
            }

            StringBuilder builder = new StringBuilder();
            for (int direction = 0; direction < 6; direction++)
            {
                if (direction > 0)
                {
                    builder.Append('|');
                }
                builder.Append(DescribeEdgeForModel(tile, direction));
            }
            return builder.ToString();
        }

        private static string DescribeEdgeForModel(Tile tile, int direction)
        {
            if (tile == null)
            {
                return "Empty";
            }
            if (IsUniversalStationEdge(tile, direction))
            {
                return "Station";
            }
            if (IsLakeEdge(tile, direction))
            {
                return "Lake";
            }
            if (EdgeHasGroupType(tile, direction, GroupTypeId.Water))
            {
                return "River";
            }
            GroupType groupType = tile.GetElementGroup(direction, Space.World)?.GroupType;
            if (groupType != null)
            {
                return groupType.id.ToString();
            }
            return tile.GetHybridEdges(direction, Space.World).Count > 0
                ? "Hybrid"
                : "Empty";
        }

        private static void LogRecommendation(
            Tile tile,
            RecommendationCandidate recommendation,
            int compatibleSlots)
        {
            if (!IsEnabled || tile == null)
            {
                return;
            }

            string signature = recommendation == null
                ? $"{tile.Seed}:none:{compatibleSlots}"
                : $"{tile.Seed}:{recommendation.Slot.GridPos.x}:{recommendation.Slot.GridPos.y}:" +
                  $"{recommendation.TargetRotation}:{recommendation.Score}:{compatibleSlots}:" +
                  $"{recommendation.IsFallback}:{recommendation.MismatchingEdges}";
            if (signature == LastRecommendationLogSignature)
            {
                return;
            }
            LastRecommendationLogSignature = signature;

            List<FutureTilePreview> futurePreviews = GetFutureTilePreviews();
            string futureSeeds = string.Empty;
            string futureEdges = string.Empty;
            string futureReady = string.Empty;
            for (int index = 0; index < futurePreviews.Count; index++)
            {
                FutureTilePreview preview = futurePreviews[index];
                string separator = index == 0 ? string.Empty : ",";
                futureSeeds += separator + (preview.Tile == null ? -1 : preview.Tile.Seed);
                futureReady += separator + (preview.Ready ? "true" : "false");
                string edgeStatus = preview.Ready
                    ? preview.EdgeSignature
                    : preview.Tile == null
                        ? "missing"
                        : preview.Tile.Generated ? "not_ready" : "not_generated";
                futureEdges += (index == 0 ? string.Empty : ";") + edgeStatus;
            }

            if (recommendation == null)
            {
                WriteSessionEvent(
                    "recommendation",
                    $"\"tileSeed\":{tile.Seed},\"available\":false," +
                    $"\"tileEdges\":{JsonString(DescribeTileEdges(tile))}," +
                    $"\"compatibleSlots\":{compatibleSlots},\"futureSeeds\":{JsonString(futureSeeds)}," +
                    $"\"futureReady\":{JsonString(futureReady)}," +
                    $"\"futureEdges\":{JsonString(futureEdges)}," +
                    $"\"gameScore\":{GetCurrentScore()},\"stackHeight\":{GetCurrentStackHeight()}");
                return;
            }

            WriteSessionEvent(
                "recommendation",
                $"\"tileSeed\":{tile.Seed},\"available\":true," +
                $"\"tileEdges\":{JsonString(DescribeTileEdges(tile))}," +
                $"\"x\":{recommendation.Slot.GridPos.x},\"y\":{recommendation.Slot.GridPos.y}," +
                $"\"rotation\":{recommendation.TargetRotation},\"additionalRotation\":{recommendation.AdditionalRotation}," +
                $"\"matches\":{recommendation.MatchingEdges}," +
                $"\"mismatches\":{recommendation.MismatchingEdges}," +
                $"\"fallback\":{(recommendation.IsFallback ? "true" : "false")}," +
                $"\"emergencyNativeFallback\":{(recommendation.IsEmergencyNativeFallback ? "true" : "false")}," +
                $"\"water\":{recommendation.WaterConnections}," +
                $"\"tracks\":{recommendation.TrainTrackConnections},\"unknown\":{recommendation.UnknownEdges}," +
                $"\"commonConnections\":{recommendation.CommonGroupConnections}," +
                $"\"villageConnections\":{recommendation.VillageConnections}," +
                $"\"clusterMerges\":{recommendation.ClusterMergeCount}," +
                $"\"clusterSizeScore\":{recommendation.ClusterSizeScore}," +
                $"\"groupClosures\":{recommendation.ProjectedGroupClosures}," +
                $"\"nearGroupClosures\":{recommendation.NearGroupClosures}," +
                $"\"questProgress\":{recommendation.QuestProgress}," +
                $"\"questCompletions\":{recommendation.QuestCompletions}," +
                $"\"stationTile\":{(recommendation.IsUniversalStationTile ? "true" : "false")}," +
                $"\"hardPathQuestProgress\":{recommendation.HardPathQuestProgress}," +
                $"\"hardPathQuestCompletions\":{recommendation.HardPathQuestCompletions}," +
                $"\"lostPerfectTiles\":{recommendation.LostPerfectTiles}," +
                $"\"cleanAlternatives\":{recommendation.CleanAlternatives}," +
                $"\"bestCleanYield\":{recommendation.BestCleanYield}," +
                $"\"projectedPerfectTileRewards\":{recommendation.ProjectedPerfectTileRewards}," +
                $"\"projectedQuestTileRewards\":{recommendation.ProjectedQuestTileRewards}," +
                $"\"projectedFlagTileRewards\":{recommendation.ProjectedFlagTileRewards}," +
                $"\"projectedTileYield\":{recommendation.ProjectedTileYield}," +
                $"\"similarQuests\":{recommendation.ConnectedSimilarQuests}," +
                $"\"connectedFlags\":{recommendation.ConnectedFlagQuests}," +
                $"\"riverPathConnections\":{recommendation.RiverConnections}," +
                $"\"trackPathConnections\":{recommendation.TrackPathConnections}," +
                $"\"lakeToRiverConnections\":{recommendation.LakeToRiverConnections}," +
                $"\"openRiverEdges\":{recommendation.OpenRiverEdges}," +
                $"\"openTrackEdges\":{recommendation.OpenTrainTrackEdges}," +
                $"\"mainBodyDistance\":{recommendation.MainBodyDistance}," +
                $"\"hardPathScore\":{recommendation.HardPathScore}," +
                $"\"hardPathFlexibleSideOpenEdges\":{recommendation.HardPathFlexibleSideOpenEdges}," +
                $"\"hardPathFixedSideOpenEdges\":{recommendation.HardPathFixedSideOpenEdges}," +
                $"\"hardPathOpenEndpointCount\":{recommendation.HardPathOpenEndpointCount}," +
                $"\"hardPathMinimumForwardOpenSlots\":{recommendation.HardPathMinimumForwardOpenSlots}," +
                $"\"hardPathTotalForwardOpenSlots\":{recommendation.HardPathTotalForwardOpenSlots}," +
                $"\"nearbyOpenRiverEnds\":{recommendation.NearbyOpenRiverEnds}," +
                $"\"nearbyOpenTrackEnds\":{recommendation.NearbyOpenTrackEnds}," +
                $"\"hardEndpointCrowding\":{recommendation.HardEndpointCrowding}," +
                $"\"hardEndpointComplexityPenalty\":{recommendation.HardEndpointComplexityPenalty}," +
                $"\"bridgeReadyRiverLinks\":{recommendation.BridgeReadyRiverLinks}," +
                $"\"bridgeReadyTrackLinks\":{recommendation.BridgeReadyTrackLinks}," +
                $"\"bridgeReadyVillageLinks\":{recommendation.BridgeReadyVillageLinks}," +
                $"\"existingExactQuestFailures\":{recommendation.ExistingExactQuestFailures}," +
                $"\"flagClosures\":{recommendation.FlagClosures}," +
                $"\"flagClosureProgress\":{recommendation.FlagClosureProgress}," +
                $"\"maxConnectedFlagCount\":{recommendation.MaxConnectedFlagCount}," +
                $"\"closestQuestRemaining\":{(recommendation.ClosestQuestRemaining == int.MaxValue ? -1 : recommendation.ClosestQuestRemaining)}," +
                $"\"doomedQuests\":{recommendation.DoomedQuestCount}," +
                $"\"questFailures\":{recommendation.QuestFailures}," +
                $"\"questOpenEdges\":{recommendation.QuestOpenEdges}," +
                $"\"questRequiredOpenEdges\":{recommendation.QuestRequiredOpenEdges}," +
                $"\"questSpaceRisks\":{recommendation.QuestSpaceRisks}," +
                $"\"questOpenEdgeReduction\":{recommendation.QuestOpenEdgeReduction}," +
                $"\"questOpenEdgeGrowth\":{recommendation.QuestOpenEdgeGrowth}," +
                $"\"questPrematureOpenEdgeReduction\":{recommendation.QuestPrematureOpenEdgeReduction}," +
                $"\"spaciousRegionReductionExemption\":{recommendation.SpaciousRegionReductionExemption}," +
                $"\"bridgeReadySpaciousRegionLinks\":{recommendation.BridgeReadySpaciousRegionLinks}," +
                $"\"multiFlagOpenEdgeReduction\":{recommendation.MultiFlagOpenEdgeReduction}," +
                $"\"hardPathMultiFlagOpenEdgeReduction\":{recommendation.HardPathMultiFlagOpenEdgeReduction}," +
                $"\"taskSpaceFallback\":{(recommendation.IsTaskSpaceFallback ? "true" : "false")}," +
                $"\"newQuestTile\":{(recommendation.IsNewQuestTile ? "true" : "false")}," +
                $"\"newQuestFailures\":{recommendation.NewQuestFailures}," +
                $"\"newQuestPredictedValue\":{recommendation.NewQuestPredictedValue}," +
                $"\"newQuestTargetValue\":{recommendation.NewQuestTargetValue}," +
                $"\"newQuestSummary\":{JsonString(recommendation.NewQuestSummary)}," +
                $"\"newQuestOutwardOpenDirections\":{recommendation.NewQuestOutwardOpenDirections}," +
                $"\"newQuestWatchDirectionCount\":{recommendation.NewQuestWatchDirectionCount}," +
                $"\"newQuestPeripheralOpenNeighbors\":{recommendation.NewQuestPeripheralOpenNeighbors}," +
                $"\"newQuestForwardOpenSlots\":{recommendation.NewQuestForwardOpenSlots}," +
                $"\"newQuestOutwardScore\":{recommendation.NewQuestOutwardScore}," +
                $"\"commonExpansionQuest\":{(recommendation.IsCommonExpansionQuestTile ? "true" : "false")}," +
                $"\"newQuestOrdinaryAnchorLinks\":{recommendation.NewQuestOrdinaryAnchorLinks}," +
                $"\"newQuestOrdinaryAnchorOpenEdges\":{recommendation.NewQuestOrdinaryAnchorOpenEdges}," +
                $"\"frontierScore\":{recommendation.FrontierScore}," +
                $"\"frontierFillabilityScore\":{recommendation.FrontierFillabilityScore}," +
                $"\"twoRingFillabilityPermille\":{recommendation.TwoRingFillabilityPermille}," +
                $"\"twoRingMinimumFillabilityPermille\":{recommendation.TwoRingMinimumFillabilityPermille}," +
                $"\"twoRingFillabilitySlots\":{recommendation.TwoRingFillabilitySlots}," +
                $"\"tileFrequencyObservations\":{ObservedTileCount}," +
                $"\"frontierGrassSlots\":{recommendation.FrontierGrassSlots}," +
                $"\"frontierSimpleSlots\":{recommendation.FrontierSimpleSlots}," +
                $"\"frontierTwoTypeSlots\":{recommendation.FrontierTwoTypeSlots}," +
                $"\"frontierComplexSlots\":{recommendation.FrontierComplexSlots}," +
                $"\"exposedWaterEdges\":{recommendation.ExposedWaterEdges}," +
                $"\"exposedTrackEdges\":{recommendation.ExposedTrainTrackEdges}," +
                $"\"closedNeighbors\":{recommendation.ClosedNeighbors}," +
                $"\"perfectClosedNeighbors\":{recommendation.PerfectClosedNeighbors}," +
                $"\"immediateScore\":{recommendation.ImmediateScore}," +
                $"\"lookaheadScore\":{recommendation.LookaheadScore},\"totalScore\":{recommendation.Score}," +
                $"\"v3Model\":{JsonString(recommendation.HasV3 ? ModelId : string.Empty)}," +
                $"\"decisionPolicy\":{JsonString(recommendation.HasV3 ? ModelName : "legacy")},\"survivalStatus\":{JsonString(status6)}," +
                $"\"v3Score\":{recommendation.V3Score.ToString("R", CultureInfo.InvariantCulture)}," +
                $"\"futureDepth\":{recommendation.FutureTilesConsidered}," +
                $"\"futureBestMatch\":{recommendation.FutureFirstMatchingEdges}," +
                $"\"futureSecondMatch\":{recommendation.FutureSecondMatchingEdges}," +
                $"\"futureSixSlots\":{recommendation.FutureSixEdgeSlots}," +
                $"\"futureFiveSlots\":{recommendation.FutureFiveEdgeSlots}," +
                $"\"futurePlan\":{JsonString(recommendation.FuturePlan)}," +
                $"\"futureSeeds\":{JsonString(futureSeeds)}," +
                $"\"futureReady\":{JsonString(futureReady)}," +
                $"\"futureEdges\":{JsonString(futureEdges)}," +
                $"\"compatibleSlots\":{compatibleSlots}," +
                 $"\"gameScore\":{GetCurrentScore()},\"stackHeight\":{GetCurrentStackHeight()}");
        }

        [HarmonyPatch(typeof(TileSlotPreviewer), "UpdateTileSlotValidity")]
        [HarmonyPostfix]
        private static void ShowPerfectSlotOnly(
            TileSlotPreviewer __instance,
            Tile newTile,
            World ___world,
            ref Dictionary<Vector2Int, TileSlot> ___tileSlots,
            ref Dictionary<Vector2Int, Tile> ___preplacedTiles)
        {
            // Native loading/reset passes can call this method for temporary placed
            // tiles. They are not player-selectable stack previews and must never run
            // the full recommendation search or mutate slot validity.
            if (!IsPlayableCurrentTile(newTile) || !IsPlayableGameReady())
            {
                CurrentRecommendation = null;
                return;
            }

            long performanceStart = System.Diagnostics.Stopwatch.GetTimestamp();
            logCells93=null;
            logGroups93=null;
            FillabilityCacheHits = 0;
            FillabilityCacheMisses = 0;
            CachedTileSlotPreviewer = __instance;
            PreviewWorld93=___world;
            CachedRuntimeTileSlots = ___tileSlots;
            if (IsEnabled)
            {
                RefreshCurrentQuestWatchers();
                RefreshActiveFlagQuestCache();
            }
            HiddenPreplacedTiles.Clear();
            if (___preplacedTiles != null)
            {
                foreach (Tile preplacedTile in ___preplacedTiles.Values)
                {
                    if (preplacedTile != null)
                    {
                        HiddenPreplacedTiles.Add(preplacedTile);
                    }
                }
            }

            BoardSnapshot board = IsEnabled
                ? BuildBoardSnapshot(___tileSlots, newTile)
                : null;

            int compatibleSlots = 0;
            RecommendationCandidate bestRecommendation = null;
            List<RecommendationCandidate> recommendationCandidates =
                new List<RecommendationCandidate>();
            HashSet<TileSlot> acceptedSlots = new HashSet<TileSlot>();
            bool usedEmergencyNativeFallback = false;
            int currentStackHeight = GetCurrentStackHeight();
            bool allowNonPerfectFallback = true;
            DiagnosticEvaluatedCandidates = 0;
            DiagnosticNativeRejects = 0;
            DiagnosticEdgeRejects = 0;
            DiagnosticQuestFailureRejects = 0;
            DiagnosticQuestSpaceRejects = 0;
            DiagnosticConstrainedEdgeRejects = 0;
            foreach (TileSlot slot in ___tileSlots.Values)
            {
                if (!IsEnabled) break;
                RecommendationCandidate slotRecommendation = null;
                for (int rotation = 0; rotation < 6; rotation++)
                {
                    RecommendationCandidate candidate = EvaluateCandidate(
                        slot,
                        newTile,
                        rotation,
                        false, board, false, false, HasPolicy);
                    if (candidate != null)
                    {
                        recommendationCandidates.Add(candidate);
                    }
                    if (HasPolicy ? candidate != null && (slotRecommendation == null ||
                        candidate.MatchingEdges > slotRecommendation.MatchingEdges) :
                        IsBetterRecommendation(candidate, slotRecommendation))
                    {
                        slotRecommendation = candidate;
                    }
                }
                if (slotRecommendation != null)
                {
                    acceptedSlots.Add(slot);
                    compatibleSlots++;
                }
            }

            bool deferred = HasPolicy && recommendationCandidates.Count > 0;
            // The main pass already contains every native-legal placement. This
            // reserve remains only for an unusual transient where the runtime
            // preview dictionary was incomplete; it never becomes a strategic
            // preference over ordinary legal candidates.
            if (IsEnabled && recommendationCandidates.Count == 0 &&
                allowNonPerfectFallback)
            {
                acceptedSlots.Clear();
                compatibleSlots = 0;

                foreach (TileSlot slot in ___tileSlots.Values)
                {
                    RecommendationCandidate slotRecommendation = null;
                    for (int rotation = 0; rotation < 6; rotation++)
                    {
                        RecommendationCandidate candidate = EvaluateCandidate(
                            slot,
                            newTile,
                            rotation,
                            false,
                            board);
                        if (candidate != null)
                        {
                            recommendationCandidates.Add(candidate);
                        }
                        if (IsBetterRecommendation(candidate, slotRecommendation))
                        {
                            slotRecommendation = candidate;
                        }
                    }

                    if (slotRecommendation == null)
                    {
                        continue;
                    }

                    // Exact target-rotation legality was verified above, so restore
                    // only this slot after the strict pass marked the board invalid.
                    slot.SetState(TileSlotState.Valid);
                    acceptedSlots.Add(slot);
                    compatibleSlots++;
                }
            }

            // A reserve is deliberately conservative and may reject every legal move,
            // especially when several quest tiles arrive at the beginning of a game.
            // If both normal passes are empty, relax only the open-space reserve. Known
            // quest failure/exact overflow and native placement legality remain vetoes.
            if (IsEnabled && recommendationCandidates.Count == 0)
            {
                acceptedSlots.Clear();
                foreach (TileSlot slot in ___tileSlots.Values)
                {
                    RecommendationCandidate slotRecommendation = null;
                    for (int rotation = 0; rotation < 6; rotation++)
                    {
                        RecommendationCandidate candidate = EvaluateCandidate(
                            slot,
                            newTile,
                            rotation,
                            !allowNonPerfectFallback,
                            board,
                            true);
                        if (candidate != null)
                        {
                            recommendationCandidates.Add(candidate);
                        }
                        if (IsBetterRecommendation(candidate, slotRecommendation))
                        {
                            slotRecommendation = candidate;
                        }
                    }
                    if (slotRecommendation == null)
                    {
                        continue;
                    }
                    slot.SetState(TileSlotState.Valid);
                    acceptedSlots.Add(slot);
                    compatibleSlots++;
                }
            }

            // Final native anti-deadlock pass. Hard river/rail incompatibilities are
            // still rejected inside EvaluateNativeEmergencyCandidate.
            if (IsEnabled && recommendationCandidates.Count == 0)
            {
                acceptedSlots.Clear();
                usedEmergencyNativeFallback = true;
                foreach (TileSlot slot in ___tileSlots.Values)
                {
                    RecommendationCandidate slotRecommendation = null;
                    for (int rotation = 0; rotation < 6; rotation++)
                    {
                        RecommendationCandidate candidate =
                            EvaluateNativeEmergencyCandidate(slot, newTile, rotation);
                        if (candidate != null)
                        {
                            recommendationCandidates.Add(candidate);
                        }
                        if (IsBetterRecommendation(candidate, slotRecommendation))
                        {
                            slotRecommendation = candidate;
                        }
                    }
                    if (slotRecommendation == null)
                    {
                        continue;
                    }
                    slot.SetState(TileSlotState.Valid);
                    acceptedSlots.Add(slot);
                    compatibleSlots++;
                }
            }

            // Mutate preview validity only after all candidate passes have finished.
            // Earlier versions invalidated slots during the strict pass, causing the
            // native fitter in every fallback pass to reject otherwise legal openings.
            if (IsEnabled)
            {
                foreach (TileSlot slot in ___tileSlots.Values)
                {
                    slot.SetState(acceptedSlots.Contains(slot)
                        ? TileSlotState.Valid
                        : TileSlotState.Invalid);
                }
            }

            if (IsEnabled)
            {
                try
                {
                    used7=used6=used5=false;
                    bool direct=deferred && TryDirect94(recommendationCandidates,newTile,___world);
                    if (!direct && survival != null && deferred)
                        foreach (var c in recommendationCandidates) ScoreTasks(c, board);
                    if (!direct && !TryScore6(recommendationCandidates, newTile, board, ___world))
                    {
                        int minimum = int.MaxValue;
                        foreach (var c in recommendationCandidates)
                            minimum = Math.Min(minimum, c.MismatchingEdges);
                        recommendationCandidates.RemoveAll(c => c.MismatchingEdges != minimum);
                        if (survival == null && deferred)
                            foreach (var c in recommendationCandidates) ScoreTasks(c, board);
                        if (!TryScoreV3(recommendationCandidates, newTile, ___world))
                            ApplyVisibleTileLookahead(recommendationCandidates, board, newTile);
                    }
                    foreach (var c in recommendationCandidates)
                    {
                        if (!c.HasV3) continue;
                        c.AppliedPolicy = ModelName;
                        c.AppliedModel = ModelId;
                    }
                    UpdateDeploymentVersionText();
                }
                catch (Exception exception)
                {
                    used7=used5=used6=false;
                    V3Fallback=true;
                    status6="evaluation_exception";
                    foreach (RecommendationCandidate candidate in recommendationCandidates)
                    {
                        candidate.Score = candidate.ImmediateScore;
                        candidate.LookaheadScore = 0;
                        candidate.FutureTilesConsidered = 0;
                        candidate.FutureFirstMatchingEdges = 0;
                        candidate.FutureSecondMatchingEdges = 0;
                        candidate.FutureSixEdgeSlots = 0;
                        candidate.FutureFiveEdgeSlots = 0;
                        candidate.FuturePlan = string.Empty;
                    }
                    if (!LoggedLookaheadException)
                    {
                        LoggedLookaheadException = true;
                        Instance?.Logger.LogWarning(
                            "Current-plus-two lookahead fell back to immediate scoring: " + exception);
                        WriteSessionEvent(
                            "lookahead_error",
                            $"\"type\":{JsonString(exception.GetType().Name)}," +
                            $"\"message\":{JsonString(exception.Message)}");
                    }
                }
                // With the worker unavailable, never let a fallback bypass the clean option.
                if (!used7 && recommendationCandidates.Count>0)
                {
                    int minimum = 6;
                    foreach (var c in recommendationCandidates) minimum=Math.Min(minimum,c.MismatchingEdges);
                    recommendationCandidates.RemoveAll(c=>c.MismatchingEdges!=minimum);
                }
                foreach (RecommendationCandidate candidate in recommendationCandidates)
                {
                    if (IsBetterRecommendation(candidate, bestRecommendation))
                    {
                        bestRecommendation = candidate;
                    }
                }
            }
            CurrentRecommendation = IsEnabled ? bestRecommendation : null;
            if (bestRecommendation!=null && used7 && status6=="v93_direct")
            {
                try { ScoreTasks(bestRecommendation,board); }
                catch(Exception e) { ReportStrategyException(e); }
            }
            LogRecommendation(newTile, bestRecommendation, compatibleSlots);
            Record9(___world,newTile,bestRecommendation);
            logCells93=null;
            logGroups93=null;

            if (IsEnabled && newTile != null)
            {
                int placed = CachedRewardSystem == null ? 0 : CachedRewardSystem.PlacedTileCount;
                string performanceSignature = $"{SessionRound}:{placed}:{newTile.Seed}";
                if (performanceSignature != LastPerformanceLogSignature)
                {
                    LastPerformanceLogSignature = performanceSignature;
                    double elapsedMilliseconds =
                        (System.Diagnostics.Stopwatch.GetTimestamp() - performanceStart) * 1000.0 /
                        System.Diagnostics.Stopwatch.Frequency;
                    elapsed971=elapsedMilliseconds;
                    WriteSessionEvent(
                        "recommendation_performance",
                        $"\"tileSeed\":{newTile.Seed},\"milliseconds\":" +
                        elapsedMilliseconds.ToString("0.###", CultureInfo.InvariantCulture) + "," +
                        $"\"candidateCount\":{recommendationCandidates.Count}," +
                        $"\"decisionPolicy\":{JsonString(bestRecommendation?.AppliedPolicy ?? "legacy")},\"survivalStatus\":{JsonString(status6)}," +
                        $"\"fillabilityCacheHits\":{FillabilityCacheHits}," +
                        $"\"fillabilityCacheMisses\":{FillabilityCacheMisses}," +
                        $"\"fillabilityCacheSize\":{FillabilityScoreCache.Count}," +
                        $"\"lookaheadRoots\":{LookaheadRootWidth}," +
                        $"\"lookaheadBeam\":{LookaheadBeamWidth}," +
                        $"\"stackHeight\":{currentStackHeight}," +
                        $"\"placedTiles\":{GetCurrentPlacedTileCount()}," +
                        $"\"nonPerfectFallbackAllowed\":{(allowNonPerfectFallback ? "true" : "false")}," +
                        $"\"nonPerfectFallbackThreshold\":{NonPerfectFallbackStackThreshold}," +
                        $"\"rescueMinimumPlacedTiles\":{RescueMinimumPlacedTiles}," +
                        $"\"activeQuestFailureAllowed\":{(IsLowStackRescueAllowed(ActiveQuestFailureStackThreshold) ? "true" : "false")}," +
                        $"\"activeQuestFailureThreshold\":{ActiveQuestFailureStackThreshold}," +
                        $"\"activeQuestWatchers\":{CountActiveQuestWatchers()}," +
                        $"\"emergencyNativeFallback\":{(usedEmergencyNativeFallback ? "true" : "false")}," +
                        $"\"evaluatedCandidates\":{DiagnosticEvaluatedCandidates}," +
                        $"\"nativeRejects\":{DiagnosticNativeRejects}," +
                        $"\"edgeRejects\":{DiagnosticEdgeRejects}," +
                        $"\"questFailureRejects\":{DiagnosticQuestFailureRejects}," +
                        $"\"questSpaceRejects\":{DiagnosticQuestSpaceRejects}," +
                        $"\"constrainedEdgeRejects\":{DiagnosticConstrainedEdgeRejects}");
                }
            }

        }

        [HarmonyPatch(typeof(RewardSystem), "AddTilePlacementScore")]
        [HarmonyPrefix]
        private static void BeforeTilePlacementScore(RewardSystem __instance)
        {
            CachedRewardSystem = __instance;
            ScoreBeforePlacement = __instance.Score;
        }

        [HarmonyPatch(typeof(RewardSystem), "AddTilePlacementScore")]
        [HarmonyPostfix]
        private static void AfterTilePlacementScore(RewardSystem __instance, Tile newTile)
        {
            CachedRewardSystem = __instance;
            int scoreAfter = __instance.Score;
            SessionBestGameScore = Math.Max(SessionBestGameScore, scoreAfter);
            WriteSessionEvent(
                "placement_score",
                $"\"v9Frame\":{frame9},\"v9Epoch\":{epoch9}," +
                $"\"tileSeed\":{(newTile == null ? -1 : newTile.Seed)}," +
                $"\"x\":{(newTile == null ? 0 : newTile.GridPos.x)}," +
                $"\"y\":{(newTile == null ? 0 : newTile.GridPos.y)}," +
                $"\"rotation\":{(newTile == null ? -1 : newTile.RotationIndex)}," +
                $"\"scoreBefore\":{ScoreBeforePlacement},\"scoreAfter\":{scoreAfter}," +
                $"\"scoreDelta\":{scoreAfter - ScoreBeforePlacement}," +
                $"\"placedTiles\":{__instance.PlacedTileCount}," +
                $"\"perfectPlacements\":{__instance.PerfectPlacementCount}," +
                $"\"consecutivePerfectFits\":{__instance.ConsecutivePerfectFits}," +
                $"\"stackHeight\":{GetCurrentStackHeight()}");
        }

        [HarmonyPatch(typeof(RewardSystem), "QuestStatusExecuted")]
        [HarmonyPostfix]
        private static void AfterQuestStatusExecuted(
            RewardSystem __instance,
            QuestWatcher questWatcher,
            FulfillmentStatus fulfillmentStatus,
            QuestFailedReason questFailedReason)
        {
            CachedRewardSystem = __instance;
            string questType = GetQuestTypeName(questWatcher);
            int previousExecutedIndex;
            bool firstResolution = questWatcher != null &&
                (!ExecutedQuestIndices.TryGetValue(questWatcher, out previousExecutedIndex) ||
                 previousExecutedIndex != questWatcher.CurrentQuestIndex);
            bool hasClosingFlagAtResolution = questWatcher != null &&
                                              HasClosingQuestFlag(questWatcher);
            if (firstResolution && fulfillmentStatus == FulfillmentStatus.Fulfilled &&
                !hasClosingFlagAtResolution)
            {
                IncrementQuestTypeCount(CompletedQuestsByType, questType);
            }
            else if (firstResolution && fulfillmentStatus == FulfillmentStatus.Fulfilled)
            {
                FlaggedQuestIndices[questWatcher] = questWatcher.CurrentQuestIndex;
            }
            else if (firstResolution && fulfillmentStatus == FulfillmentStatus.Unfulfillable)
            {
                IncrementQuestTypeCount(FailedQuestsByType, questType);
            }
            if (questWatcher != null &&
                (fulfillmentStatus == FulfillmentStatus.Fulfilled ||
                 fulfillmentStatus == FulfillmentStatus.Unfulfillable))
            {
                // A fulfilled watcher must remain protected until this callback, because
                // placement events can briefly expose Fulfilled before rewards execute.
                // Once execution reaches here it is resolved and must not veto the next tile.
                ExecutedQuestIndices[questWatcher] = questWatcher.CurrentQuestIndex;
            }
            WriteSessionEvent(
                "quest_status",
                $"\"v9Frame\":{frame9},\"v9Epoch\":{epoch9}," +
                $"\"status\":{JsonString(fulfillmentStatus.ToString())}," +
                $"\"failedReason\":{JsonString(questFailedReason.ToString())}," +
                $"\"questType\":{JsonString(questType)}," +
                $"\"questIndex\":{(questWatcher == null ? -1 : questWatcher.CurrentQuestIndex)}," +
                $"\"score\":{__instance.Score}," +
                $"\"questsFulfilled\":{__instance.QuestFulfilledCount}," +
                $"\"questsFailed\":{__instance.QuestFailedCount}," +
                $"\"stackHeight\":{GetCurrentStackHeight()}");
            NextPanelRefresh = 0;
        }

        [HarmonyPatch(typeof(RewardSystem), "GameOver")]
        [HarmonyPostfix]
        private static void AfterGameOver(RewardSystem __instance, bool animate, bool setHighscore)
        {
            CachedRewardSystem = __instance;
            if (!__instance.IsGameOver || GameOverLogged)
            {
                return;
            }
            GameOverLogged = true;

            int stackHeight = GetCurrentStackHeight();
            int validSlots = CachedTileSlotPreviewer?.AllValidTileSlots?.Count ?? -1;
            string likelyCause = stackHeight <= 0
                ? "tile_stack_empty"
                : CurrentRecommendation == null
                    ? "no_perfect_recommendation"
                    : validSlots == 0 ? "no_valid_slots" : "game_rule_or_manual";
            RecommendationCandidate finalRecommendation = CurrentRecommendation;
            WriteSessionEvent(
                "game_over",
                $"\"likelyCause\":{JsonString(likelyCause)},\"score\":{__instance.Score}," +
                $"\"level\":{__instance.Level},\"placedTiles\":{__instance.PlacedTileCount}," +
                $"\"perfectPlacements\":{__instance.PerfectPlacementCount}," +
                $"\"questsFulfilled\":{__instance.QuestFulfilledCount}," +
                $"\"questsFailed\":{__instance.QuestFailedCount}," +
                $"\"surroundedTiles\":{__instance.SurroundedTilesCount}," +
                $"\"consecutivePerfectFits\":{__instance.ConsecutivePerfectFits}," +
                $"\"stackHeight\":{stackHeight},\"validSlots\":{validSlots}," +
                $"\"recommendationAvailable\":{(finalRecommendation == null ? "false" : "true")}," +
                $"\"recommendationScore\":{(finalRecommendation == null ? 0 : finalRecommendation.Score)}," +
                $"\"recommendationMatches\":{(finalRecommendation == null ? 0 : finalRecommendation.MatchingEdges)}," +
                $"\"recommendationFutureDepth\":{(finalRecommendation == null ? 0 : finalRecommendation.FutureTilesConsidered)}," +
                $"\"autoEnabled\":{(AutoPlacementEnabled ? "true" : "false")}," +
                $"\"animate\":{(animate ? "true" : "false")}," +
                $"\"setHighscore\":{(setHighscore ? "true" : "false")}," +
                $"\"decisionPolicy\":{JsonString(ModelName)},\"model\":{JsonString(ModelId)}");
            SessionBestGameScore = Math.Max(SessionBestGameScore, __instance.Score);
            HandleRoundEnd(__instance, animate && setHighscore);
        }

        [HarmonyPatch(typeof(RewardSystem), "ResetScore")]
        [HarmonyPostfix]
        private static void AfterResetScore(RewardSystem __instance, int newScore)
        {
            Reset9();
            CachedRewardSystem = __instance;
            CachedQuestManager = null;
            CurrentQuestWatchers.Clear();
            GameOverLogged = false;
            LastRecommendationLogSignature = null;
            ExecutedQuestIndices.Clear();
            CompletedQuestsByType.Clear();
            FailedQuestsByType.Clear();
            ClosedFlagsByType.Clear();
            TrackedClosingFlags.Clear();
            FlaggedQuestIndices.Clear();
            LastQuestStatsLogSignature = null;
            ActiveFlagQuestCache.Clear();
            CancelCountdown();
            NextPanelRefresh = 0;
            WriteSessionEvent(
                "game_reset",
                $"\"score\":{newScore},\"stackHeight\":{GetCurrentStackHeight()}");
        }

        [HarmonyPatch(typeof(Dorfromantik.LoadingProgressRouter), "StartProgress")]
        [HarmonyPostfix]
        private static void AfterNativeLoadingStarted(
            Dorfromantik.LoadingProgressRouter __instance)
        {
            Reset9();
            CancelCountdown();
            NextSceneStarted=NextLoading;
            SetAutoPlacement(false, "loading");
            ClearSceneRunCaches();
            if (OverlayRoot!=null) OverlayRoot.SetActive(false);
            GameOverLogged=false;
            used7=used6=used5=false;
            status6="ready";
            CachedLoadingProgressRouter = __instance;
            NativeLoadingSignalSeen = true;
            NativeLoadingInProgress = true;
            NativeLoadingReadyTime = float.PositiveInfinity;
            PendingPostLoadRecommendationRefresh = false;
            LastQuestDashboardErrorSignature = null;
            WriteSessionEvent("native_loading_started", "\"blocked\":true");
        }

        [HarmonyPatch(typeof(Dorfromantik.LoadingProgressRouter), "SetProgress")]
        [HarmonyPostfix]
        private static void AfterNativeLoadingProgress(
            Dorfromantik.LoadingProgressRouter __instance)
        {
            CachedLoadingProgressRouter = __instance;
            NativeLoadingSignalSeen = true;
            bool isLoading = __instance != null && __instance.IsLoading;
            if (NativeLoadingInProgress && !isLoading)
            {
                NativeLoadingReadyTime = Time.unscaledTime + 0.75f;
                PendingPostLoadRecommendationRefresh = true;
                WriteSessionEvent(
                    "native_loading_completed",
                    $"\"progress\":{(__instance == null ? 1f : __instance.CurrentProgress).ToString("0.###", CultureInfo.InvariantCulture)}," +
                    "\"settleSeconds\":0.75");
            }
            NativeLoadingInProgress = isLoading;
        }

        [HarmonyPatch(typeof(ChangeCameraBackgroundBasedOnFocus), "Update")]
        [HarmonyPostfix]
        private static void UpdateFrame()
        {
            PollPanelKeys();
            ProcessNextRound();
            if (GameOverLogged && CachedRewardSystem!=null)
            {
                if (CachedRewardSystem.IsGameOver)
                {
                    RefreshPlayPanel();
                    return;
                }
                GameOverLogged=false;
                CancelCountdown();
            }

            // Scene initialization temporarily creates/destroys quest watchers and
            // canvases before a playable top-stack tile exists. Doing global UI/quest
            // scans in that phase can turn loading into a multi-minute operation and
            // also miscount transient watchers as closed flags.
            if (!IsPlayableGameReady())
            {
                return;
            }

            if (PendingPostLoadRecommendationRefresh)
            {
                PendingPostLoadRecommendationRefresh = false;
                try
                {
                    CachedTilePlacer?.UpdateTileSlotValidity();
                    WriteSessionEvent(
                        "post_load_recommendation_refresh",
                        $"\"tileSeed\":{(CachedTilePlacer?.CurrentTile == null ? -1 : CachedTilePlacer.CurrentTile.Seed)}");
                }
                catch (Exception exception)
                {
                    WriteSessionEvent(
                        "post_load_recommendation_refresh_error",
                        $"\"type\":{JsonString(exception.GetType().FullName)}," +
                        $"\"message\":{JsonString(exception.Message)}");
                }
            }

            // Also poll from a known game Update method in case Unity does not invoke
            // the plugin component's Update callback on a particular game version.
            RefreshPlayPanel();
            PollToggleKey();
            PollHintKey();
            PollAutoPlacementKey();
            ProcessAutoPlacement();
        }
    }
}
