using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.Profiling;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    internal enum HitchBucket
    {
        VanBMUpdate = 0,
        ModBMUpdate = 1,
        VanLuaPhase = 2,
        VanRecalcObjs = 3,
        VanSeqTick = 4,
        ModExtraSeqTicks = 5,
        VanSoldierSeq = 6,
        ModSeqUpdate = 7,
        GoapSoldier = 8,
        GoapSquadBoard = 9,
        GoapFlankCovers = 10,
        GoapScavenge = 11,
        GoapFloorSnap = 12,
        WorldSnapshot = 13,
        MacroDirector = 14,
        Emplacements = 15,
        TeamNetGoap = 16,
        CombinedArmsIntel = 17,
        ConquestQM = 18,
        DictCleanup = 19,
        CanSeeTotal = 20,
        CanSeeMod = 21,
        TurretPlaneSee = 22,
        MovementRoutine = 23,
        RotateAndFire = 24,
        UpdateMoveDir = 25,
        CoverAvail = 26,
        TurretRefresh = 27,
        GroundVehicles = 28,
        Aircraft = 29,
        BallisticsExpl = 30,
        BloodImpactFx = 31,
        OnGUI = 32,
        VanSpawnSquad = 33,
        VanSquadLeaderRtn = 34,
        VanSendCovers = 35,
        VanMedicRtn = 36,
        VanSoldierPath = 37,
        VanVehiclePath = 38,
        VehFixedUpdate = 39,
        UiMarkers = 40,
        DeathHitAttr = 41,
        SpecCmdNet = 42,
        Count = 43
    }

    /// <summary>
    /// Zero-allocation Black-Box Flight Recorder for diagnosing frame-time hitches (> 28ms).
    /// Attributes Unity's <c>Time.unscaledDeltaTime</c> on frame transition (Frame N+1) against
    /// the finished Frame N's recorded phases, buckets, event breadcrumbs, and .NET/IL2CPP GC deltas.
    /// Emits unconditional <c>[HitchAutopsy]</c> warnings and 15s <c>[HitchSummary]</c> baselines
    /// even when <c>DebugLogging</c> is OFF or <c>EnableMod</c> is toggled OFF via <c>F8</c>.
    /// </summary>
    internal static class HitchProfiler
    {
        private const int BucketCount = (int)HitchBucket.Count;
        private const float HitchThresholdMs = 28.0f;

        private static readonly string[] _bucketNames = new string[BucketCount]
        {
            "VanBMUpdate",
            "ModBMUpdate",
            "VanLuaPhase",
            "VanRecalcObjs",
            "VanSeqTick",
            "ModExtraSeqTicks",
            "VanSoldierSeq",
            "ModSeqUpdate",
            "GoapSoldier",
            "GoapSquadBoard",
            "GoapFlankCovers",
            "GoapScavenge",
            "GoapFloorSnap",
            "WorldSnapshot",
            "MacroDirector",
            "Emplacements",
            "TeamNetGoap",
            "CombinedArmsIntel",
            "ConquestQM",
            "DictCleanup",
            "CanSeeTotal",
            "CanSeeMod",
            "TurretPlaneSee",
            "MovementRoutine",
            "RotateAndFire",
            "UpdateMoveDir",
            "CoverAvail",
            "TurretRefresh",
            "GroundVehicles",
            "Aircraft",
            "BallisticsExpl",
            "BloodImpactFx",
            "OnGUI",
            "VanSpawnSquad",
            "VanSquadLeaderRtn",
            "VanSendCovers",
            "VanMedicRtn",
            "VanSoldierPath",
            "VanVehiclePath",
            "VehFixedUpdate",
            "UiMarkers",
            "DeathHitAttr",
            "SpecCmdNet"
        };

        private static readonly double _ticksToMs = 1000.0 / Stopwatch.Frequency;
        private static readonly long _recheckIntervalTicks = Math.Max(1L, (long)(Stopwatch.Frequency * 0.00015)); // 0.15ms

        private static readonly long[] _ticks = new long[BucketCount];
        private static readonly int[] _calls = new int[BucketCount];
        private static readonly long[] _maxTicks = new long[BucketCount];
        private static readonly int[] _sortIndices = new int[BucketCount];
        private static readonly StringBuilder _sb = new StringBuilder(1280);
        private static readonly StringBuilder _hudSb = new StringBuilder(192);
        private static readonly int[] _topPickedBuckets = new int[4];

        // Leaf/subsystem pure-mod buckets ranked for "Top:" breakdowns in [HitchSummary 15s] and Perf Pill
        private static readonly int[] _modSubsystemRankBuckets =
        {
            (int)HitchBucket.ModExtraSeqTicks,
            (int)HitchBucket.GoapSoldier,
            (int)HitchBucket.GoapSquadBoard,
            (int)HitchBucket.GoapFlankCovers,
            (int)HitchBucket.GoapScavenge,
            (int)HitchBucket.GoapFloorSnap,
            (int)HitchBucket.WorldSnapshot,
            (int)HitchBucket.MacroDirector,
            (int)HitchBucket.Emplacements,
            (int)HitchBucket.TeamNetGoap,
            (int)HitchBucket.CombinedArmsIntel,
            (int)HitchBucket.ConquestQM,
            (int)HitchBucket.DictCleanup,
            (int)HitchBucket.CanSeeMod,
            (int)HitchBucket.RotateAndFire,
            (int)HitchBucket.UpdateMoveDir,
            (int)HitchBucket.CoverAvail,
            (int)HitchBucket.BallisticsExpl,
            (int)HitchBucket.OnGUI,
            (int)HitchBucket.UiMarkers,
            (int)HitchBucket.DeathHitAttr,
            (int)HitchBucket.SpecCmdNet
        };

        // Active Frame N state
        private static int _activeFrame = -1;
        private static long _lastFrameCheckStamp;
        private static long _firstHookStamp;
        private static long _bmStartStamp;
        private static long _bmEndStamp;
        private static long _lastHookEndStamp;
        private static int _modScopeDepth;
        private static long _frameModCpuTicks;
        private static float _bmFixedTime = -1f;
        private static float _prevBmFixedTime = -1f;
        private static float _bmScaledTime;
        private static float _bmTimeSinceLevelLoad;
        private static float _bmTimeScale = 1f;
        private static bool _bmModEnabled = true;
        private static bool _bmBattleEnded;
        private static bool _bmWasFocused = true;
        private static bool _allowUnfocusedBenchSummary;

        // Per-frame event breadcrumbs (zero allocations)
        private static int _canSeeLinecastPassThroughs;
        private static int _uncachedCoverProbes;
        private static bool _worldSnapRebuilt;
        private static int _floorSnapCount = -1;
        private static int _scavengeInvScanned;
        private static int _macroStepRan = -1;
        private static int _cleanupSliceRan = -1;
        private static int _spawnedSquadCount;
        private static bool _spawnedWithVehicle;
        private static string _lastSpawnedSquadId;
        private static int _netPropFlushesThisFrame;

        // Memory / GC baselines at the start of Frame N
        private static bool _il2cppGcSupported = true;
        private static bool _unityProfilerSupported = true;
        private static int _frameStartIl2CppGc0;
        private static long _frameStartIl2CppUsed;
        private static long _frameStartMonoHeap;
        private static long _frameStartNativeAlloc;
        private static int _frameStartNetGc0;
        private static int _frameStartNetGc1;
        private static int _frameStartNetGc2;
        private static long _frameStartNetMem;
        private static int _bmStartIl2CppGc0;
        private static long _bmStartIl2CppUsed;
        private static int _bmStartNetGcSum;
        private static long _bmStartNetMem;
        private static bool _bmStartMemValid;
        private static int _bmEndIl2CppGc0;
        private static long _bmEndIl2CppUsed;
        private static int _bmEndNetGcSum;
        private static long _bmEndNetMem;
        private static bool _bmEndMemValid;

        // Rolling & global counters
        private static int _totalAutopsyHitches;
        private static int _suppressedBurstHitches;
        private static float _autopsyBurstWindowStart;
        private static int _autopsyLogsInCurrentSecond;
        private static float _ignoreBenchUntilUnscaledTime;

        // 15-second [HitchSummary] rolling telemetry
        private static float _nextSummaryUnscaledTime;
        private static int _winFrames;
        private static int _winHitches;
        private static float _winMaxDtMs;
        private static double _winSumDtMs;
        private static readonly float[] _winDtSamples = new float[4096];
        private static int _winDtCount;
        private static long _winModCpuTicks;
        private static readonly long[] _winBucketTicks = new long[BucketCount];
        private static long _winIl2CppPosAllocBytes;
        private static long _winPeakIl2CppFrameAllocBytes;
        private static int _winIl2CppGcCount;
        private static long _winNetPosAllocBytes;
        private static int _winNetGcCount;
        private static long _winIl2CppPreBytes;
        private static long _winIl2CppBmBytes;
        private static long _winIl2CppPostBytes;
        private static long _winNetPreBytes;
        private static long _winNetBmBytes;
        private static long _winNetPostBytes;

        // 0.5-second Live Performance Overlay telemetry
        private static float _nextHudRefreshUnscaledTime;
        private static int _hudFrames;
        private static double _hudSumDtMs;
        private static float _hudMaxDtMs;
        private static int _hudHitches;
        private static long _hudModCpuTicks;
        private static readonly long[] _hudBucketTicks = new long[BucketCount];
        private static string _hudLine1;
        private static string _hudLine2;
        private static bool _hudModEnabled = true;
        private static double _hudAvgModMs;

        private static bool _flightRecorderActive;
        private static bool _perfOverlayActive;
        private static volatile bool _bugReportCaptureActive;
        private static readonly object _bugReportLock = new object();
        private static readonly System.Collections.Generic.List<string> _bugReportSummaryLines = new System.Collections.Generic.List<string>(32);
        internal static bool FlightRecorderActive => _flightRecorderActive;
        internal static bool PerfOverlayActive => _perfOverlayActive;
        internal static bool Enabled;
        private static Harmony _probeHarmony;
        private static bool _probesPatched;

        internal static void SetBugReportCaptureActive(bool active)
        {
            lock (_bugReportLock)
            {
                if (active)
                    _bugReportSummaryLines.Clear();
            }
            _bugReportCaptureActive = active;
            RefreshConfigState();
        }

        internal static string BuildBugReportHitchSummaryText()
        {
            StringBuilder sb = new StringBuilder(1024);
            sb.AppendLine($"[Battle Hardened v{Plugin.PluginVersion} Hitch Summary]");
            sb.AppendLine($"RollingMaxFrameMs:{AiCore.RollingMaxFrameMs:F1}ms | TotalHitchesOver28ms:{AiCore.TotalHitchesOver28ms} | PatchErrs:{AiCore.TotalCaughtPatchExceptions}");
            lock (_bugReportLock)
            {
                for (int i = 0; i < _bugReportSummaryLines.Count; i++)
                    sb.AppendLine(_bugReportSummaryLines[i]);
            }
            if (_winFrames > 0 && _winSumDtMs > 0.001)
            {
                double avgDtMs = _winSumDtMs / _winFrames;
                double avgFps = 1000.0 / avgDtMs;
                double avgModMs = (_winModCpuTicks * _ticksToMs) / _winFrames;
                sb.Append("[FinalPartialWindow] Frames:").Append(_winFrames)
                  .Append(" AvgFPS:").Append(avgFps.ToString("F0"))
                  .Append(" (").Append(avgDtMs.ToString("F2")).Append("ms, Max:")
                  .Append(_winMaxDtMs.ToString("F1")).Append("ms) | ModCPU:")
                  .Append(avgModMs.ToString("F2")).Append("ms/f (Top:");
                AppendTopModSubsystems(sb, _winBucketTicks, _winFrames, 3);
                sb.Append(") | Hitches:").Append(_winHitches)
                  .Append(" | PatchErrs:").Append(AiCore.TotalCaughtPatchExceptions)
                  .AppendLine();
            }
            return sb.ToString();
        }

        private static void ResetSummaryWindowState(float nextSummaryTime)
        {
            _nextSummaryUnscaledTime = nextSummaryTime;
            _winFrames = 0;
            _winHitches = 0;
            _winMaxDtMs = 0f;
            _winSumDtMs = 0.0;
            _winDtCount = 0;
            _winModCpuTicks = 0L;
            Array.Clear(_winBucketTicks, 0, BucketCount);
            _winIl2CppPosAllocBytes = 0;
            _winPeakIl2CppFrameAllocBytes = 0;
            _winIl2CppGcCount = 0;
            _winNetPosAllocBytes = 0;
            _winNetGcCount = 0;
            _winIl2CppPreBytes = 0;
            _winIl2CppBmBytes = 0;
            _winIl2CppPostBytes = 0;
            _winNetPreBytes = 0;
            _winNetBmBytes = 0;
            _winNetPostBytes = 0;
        }

        private static void ResetHudOverlayWindowState(string statusLine1, string statusLine2 = null, float nextRefreshTime = 0f)
        {
            _nextHudRefreshUnscaledTime = nextRefreshTime;
            _hudFrames = 0;
            _hudSumDtMs = 0.0;
            _hudMaxDtMs = 0f;
            _hudHitches = 0;
            _hudModCpuTicks = 0L;
            Array.Clear(_hudBucketTicks, 0, BucketCount);
            _hudLine1 = statusLine1;
            _hudLine2 = statusLine2;
        }

        private static void RefreshUnfocusedBenchSummaryFlag()
        {
            try
            {
                _allowUnfocusedBenchSummary = string.Equals(
                    Environment.GetEnvironmentVariable("ER2_BENCH_ALLOW_UNFOCUSED_SUMMARY"),
                    "1",
                    StringComparison.Ordinal);
            }
            catch
            {
                _allowUnfocusedBenchSummary = false;
            }
        }

        public static void RefreshConfigState()
        {
            RefreshUnfocusedBenchSummaryFlag();
            bool wantFlight = VisionConfig.EnableHitchFlightRecorder != null && VisionConfig.EnableHitchFlightRecorder.Value;
            bool wantOverlay = VisionConfig.EnablePerformanceOverlay != null && VisionConfig.EnablePerformanceOverlay.Value;
            bool wantAny = wantFlight || wantOverlay || _bugReportCaptureActive;
            if (wantFlight == _flightRecorderActive && wantOverlay == _perfOverlayActive && wantAny == Enabled && wantFlight == _probesPatched)
                return;

            bool enabledChanged = wantAny != Enabled;
            bool flightChanged = wantFlight != _flightRecorderActive;
            bool overlayChanged = wantOverlay != _perfOverlayActive;

            _flightRecorderActive = wantFlight;
            _perfOverlayActive = wantOverlay;
            Enabled = wantAny;

            if (enabledChanged)
            {
                _activeFrame = -1;
                _lastFrameCheckStamp = 0L;
                _firstHookStamp = 0L;
                _bmStartStamp = 0L;
                _bmEndStamp = 0L;
                _lastHookEndStamp = 0L;
                _prevBmFixedTime = -1f;
                _bmFixedTime = -1f;
                _modScopeDepth = 0;
                _frameModCpuTicks = 0L;
            }

            if (flightChanged)
            {
                ResetSummaryWindowState(0f);
            }

            if (overlayChanged)
            {
                if (wantOverlay)
                {
                    bool curOn = VisionConfig.EnableMod != null && VisionConfig.EnableMod.Value;
                    _hudModEnabled = curOn;
                    _hudAvgModMs = 0.0;
                    ResetHudOverlayWindowState(
                        curOn ? $"[BATTLE HARDENED v{Plugin.PluginVersion}]  Sampling performance..." : "[VANILLA AI — F8 OFF]  Sampling performance...",
                        "Waiting for active gameplay frame...",
                        0f);
                }
                else
                {
                    ResetHudOverlayWindowState(null, null, 0f);
                }
            }

            try
            {
                if (wantFlight && !_probesPatched)
                {
                    if (_probeHarmony == null)
                        _probeHarmony = new Harmony(Plugin.PluginGuid + ".hitchprobes");

                    PatchProbe(typeof(SoldierAI), nameof(SoldierAI.UpdatePath), nameof(ProbeBeginPrefix), nameof(SoldierPathPostfix));
                    PatchProbe(typeof(AIVehicle), nameof(AIVehicle.UpdatePath), nameof(ProbeBeginPrefix), nameof(VehiclePathPostfix));
                    PatchProbe(typeof(BattleManager), nameof(BattleManager.TryExecutingPhaseScript), nameof(ProbeBeginPrefix), nameof(LuaPhasePostfix));
                    PatchProbe(typeof(BattleManager), nameof(BattleManager.RecalculateObjectivesForAll), nameof(ProbeBeginPrefix), nameof(RecalcObjsPostfix));
                    _probesPatched = true;
                }
                else if (!wantFlight && _probesPatched && _probeHarmony != null)
                {
                    _probeHarmony.UnpatchSelf();
                    _probesPatched = false;
                }
            }
            catch (Exception ex)
            {
                if (Plugin.Log != null)
                    Plugin.Log.LogError($"[HitchProfiler] Probe patch sync failed: {ex.Message}");
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static long Begin()
        {
            if (!Enabled)
                return 0L;

            long ts = Stopwatch.GetTimestamp();
            if (_activeFrame < 0 || (ts - _lastFrameCheckStamp) >= _recheckIntervalTicks)
            {
                ts = EnsureFrameSlow(ts);
            }
            return ts;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static long BeginTopLevel()
        {
            if (!Enabled)
                return 0L;

            long ts = Stopwatch.GetTimestamp();
            return EnsureFrameSlow(ts);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static long BeginModScope(bool topLevel = false)
        {
            if (!Enabled)
                return 0L;

            long ts = topLevel ? BeginTopLevel() : Begin();
            _modScopeDepth++;
            return ts;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void End(HitchBucket bucket, long startStamp)
        {
            if (!Enabled || startStamp <= 0)
                return;

            long endStamp = Stopwatch.GetTimestamp();
            _lastHookEndStamp = endStamp;
            long elapsed = endStamp - startStamp;
            if (elapsed < 0)
                return;

            int idx = (int)bucket;
            _ticks[idx] += elapsed;
            _calls[idx]++;
            if (elapsed > _maxTicks[idx])
                _maxTicks[idx] = elapsed;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void EndModScope(HitchBucket bucket, long startStamp)
        {
            if (!Enabled || startStamp <= 0)
                return;

            long endStamp = Stopwatch.GetTimestamp();
            _lastHookEndStamp = endStamp;
            if (_modScopeDepth > 0)
                _modScopeDepth--;

            long elapsed = endStamp - startStamp;
            if (elapsed < 0)
                return;

            int idx = (int)bucket;
            _ticks[idx] += elapsed;
            _calls[idx]++;
            if (elapsed > _maxTicks[idx])
                _maxTicks[idx] = elapsed;
            if (_modScopeDepth == 0)
                _frameModCpuTicks += elapsed;
        }

        public static long OnBattleManagerUpdatePrefix()
        {
            bool wantFlight = VisionConfig.EnableHitchFlightRecorder != null && VisionConfig.EnableHitchFlightRecorder.Value;
            bool wantOverlay = VisionConfig.EnablePerformanceOverlay != null && VisionConfig.EnablePerformanceOverlay.Value;
            if (wantFlight != _flightRecorderActive || wantOverlay != _perfOverlayActive)
                RefreshConfigState();
            if (!Enabled)
                return 0L;

            long ts = Stopwatch.GetTimestamp();
            ts = EnsureFrameSlow(ts);
            _bmStartStamp = ts;
            _bmFixedTime = Time.fixedTime;
            _bmScaledTime = AiCore.FastTime;
            _bmTimeSinceLevelLoad = AiCore.FastTimeSinceLevelLoad;
            _bmTimeScale = AiCore.FastTimeScale;
            _bmBattleEnded = BattleManager.isBattleEnded;
            _bmModEnabled = VisionConfig.EnableMod != null && VisionConfig.EnableMod.Value;
            _bmWasFocused = AiCore.IsGameWindowFocused;
            if (_flightRecorderActive)
            {
                SampleFastHeapCounters(out _bmStartIl2CppGc0, out _bmStartIl2CppUsed, out _bmStartNetGcSum, out _bmStartNetMem);
                _bmStartMemValid = true;
            }
            return ts;
        }

        public static long OnBattleManagerUpdatePostfixStart(long vanStartStamp)
        {
            if (!Enabled)
                return 0L;

            End(HitchBucket.VanBMUpdate, vanStartStamp);
            return BeginModScope();
        }

        public static void OnBattleManagerUpdatePostfixEnd(long modStartStamp)
        {
            if (!Enabled)
                return;

            EndModScope(HitchBucket.ModBMUpdate, modStartStamp);
            _bmEndStamp = _lastHookEndStamp;
            if (_flightRecorderActive)
            {
                SampleFastHeapCounters(out _bmEndIl2CppGc0, out _bmEndIl2CppUsed, out _bmEndNetGcSum, out _bmEndNetMem);
                _bmEndMemValid = true;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordCanSeeLinecastPassThrough()
        {
            if (Enabled) _canSeeLinecastPassThroughs++;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordUncachedCoverProbe()
        {
            if (Enabled) _uncachedCoverProbes++;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordWorldSnapshotRebuilt()
        {
            if (Enabled) _worldSnapRebuilt = true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordFloorSnapshotRebuilt(int itemCount)
        {
            if (Enabled) _floorSnapCount = itemCount;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordScavengeInventoriesScanned(int invCount)
        {
            if (Enabled) _scavengeInvScanned += invCount;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordMacroStep(int step)
        {
            if (Enabled) _macroStepRan = step;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordCleanupSlice(int slice, bool forceFull)
        {
            if (Enabled) _cleanupSliceRan = forceFull ? 99 : slice;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RecordSquadSpawned(string squadId, bool onVehicle)
        {
            if (!Enabled)
                return;
            _spawnedSquadCount++;
            if (onVehicle)
                _spawnedWithVehicle = true;
            if (!string.IsNullOrEmpty(squadId))
                _lastSpawnedSquadId = squadId;
        }

        public static void NotifyNetPropFlush()
        {
            if (Enabled)
                _netPropFlushesThisFrame++;
        }

        public static void NotifyModToggled()
        {
            float now = 0f;
            try { now = AiCore.FastUnscaledTime; } catch { }
            _ignoreBenchUntilUnscaledTime = now + 1.0f;
            ResetSummaryWindowState(now + 16.0f);
            bool curOn = VisionConfig.EnableMod != null && VisionConfig.EnableMod.Value;
            _hudModEnabled = curOn;
            _hudAvgModMs = 0.0;
            if (_perfOverlayActive)
            {
                ResetHudOverlayWindowState(
                    curOn ? $"[BATTLE HARDENED v{Plugin.PluginVersion}]  Switching mode..." : "[VANILLA AI — F8 OFF]  Switching mode...",
                    "Measuring live frame time & Mod CPU...",
                    now + 0.5f);
            }
            else
            {
                ResetHudOverlayWindowState(null, null, 0f);
            }
        }

        internal static bool TryGetPerfOverlaySnapshot(out string line1, out string line2, out bool modEnabled, out double avgModMs)
        {
            if (!_perfOverlayActive || string.IsNullOrEmpty(_hudLine1))
            {
                line1 = null;
                line2 = null;
                modEnabled = true;
                avgModMs = 0.0;
                return false;
            }
            line1 = _hudLine1;
            line2 = _hudLine2 ?? "";
            modEnabled = _hudModEnabled;
            avgModMs = _hudAvgModMs;
            return true;
        }

        private static void AppendTopModSubsystems(StringBuilder sb, long[] bucketTicks, int frameCount, int maxItems)
        {
            if (frameCount <= 0)
            {
                sb.Append("none");
                return;
            }

            int picked = 0;
            int limit = Math.Min(maxItems, _topPickedBuckets.Length);
            for (int p = 0; p < limit; p++)
            {
                int bestBucket = -1;
                long bestTicks = 0L;
                for (int i = 0; i < _modSubsystemRankBuckets.Length; i++)
                {
                    int b = _modSubsystemRankBuckets[i];
                    long t = bucketTicks[b];
                    if (t <= bestTicks)
                        continue;

                    bool alreadyPicked = false;
                    for (int k = 0; k < picked; k++)
                    {
                        if (_topPickedBuckets[k] == b)
                        {
                            alreadyPicked = true;
                            break;
                        }
                    }
                    if (!alreadyPicked)
                    {
                        bestBucket = b;
                        bestTicks = t;
                    }
                }

                if (bestBucket < 0 || ((bestTicks * _ticksToMs) / frameCount) < 0.005)
                    break;

                _topPickedBuckets[picked++] = bestBucket;
            }

            if (picked == 0)
            {
                long seqTicks = bucketTicks[(int)HitchBucket.ModSeqUpdate];
                long bmTicks = bucketTicks[(int)HitchBucket.ModBMUpdate];
                int fb = seqTicks >= bmTicks ? (int)HitchBucket.ModSeqUpdate : (int)HitchBucket.ModBMUpdate;
                double fbAvgMs = (bucketTicks[fb] * _ticksToMs) / frameCount;
                if (fbAvgMs >= 0.005)
                    sb.Append(_bucketNames[fb]).Append('=').Append(fbAvgMs.ToString("F2")).Append("ms");
                else
                    sb.Append("none");
                return;
            }

            for (int i = 0; i < picked; i++)
            {
                if (i > 0)
                    sb.Append(", ");
                int b = _topPickedBuckets[i];
                double avgMs = (bucketTicks[b] * _ticksToMs) / frameCount;
                sb.Append(_bucketNames[b]).Append('=').Append(avgMs.ToString("F2")).Append("ms");
            }
        }

        public static void ResetOnSceneChange()
        {
            _prevBmFixedTime = -1f;
            _bmFixedTime = -1f;
            _suppressedBurstHitches = 0;
            _ignoreBenchUntilUnscaledTime = 0f;
            _bmWasFocused = AiCore.IsGameWindowFocused;
            RefreshUnfocusedBenchSummaryFlag();
            ResetSummaryWindowState(0f);
            if (_perfOverlayActive)
            {
                bool curOn = VisionConfig.EnableMod != null && VisionConfig.EnableMod.Value;
                _hudModEnabled = curOn;
                _hudAvgModMs = 0.0;
                ResetHudOverlayWindowState(
                    curOn ? $"[BATTLE HARDENED v{Plugin.PluginVersion}]  Loading scene..." : "[VANILLA AI — F8 OFF]  Loading scene...",
                    "Waiting for active gameplay frame...",
                    0f);
            }
            else
            {
                ResetHudOverlayWindowState(null, null, 0f);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static long EnsureFrameSlow(long nowStamp)
        {
            _lastFrameCheckStamp = nowStamp;
            int curFrame;
            try
            {
                curFrame = AiCore.FastFrameCount;
            }
            catch
            {
                return nowStamp;
            }

            if (curFrame == _activeFrame)
                return nowStamp;

            if (_activeFrame >= 0)
            {
                FlushFinishedFrame(nowStamp);
                // Re-sample timestamp so any log file I/O from Frame N never pollutes Frame N+1's timers
                nowStamp = Stopwatch.GetTimestamp();
                _lastFrameCheckStamp = nowStamp;
            }

            ResetActiveFrameState(curFrame, nowStamp);
            return nowStamp;
        }

        private static void SampleMemoryCounters(
            out int il2cppGc0,
            out long il2cppUsed,
            out long monoHeap,
            out long nativeAlloc,
            out int netGc0,
            out int netGc1,
            out int netGc2,
            out long netMem)
        {
            il2cppGc0 = 0;
            il2cppUsed = 0;
            monoHeap = 0;
            nativeAlloc = 0;

            if (_il2cppGcSupported)
            {
                try
                {
                    il2cppGc0 = Il2CppSystem.GC.CollectionCount(0);
                    il2cppUsed = IL2CPP.il2cpp_gc_get_used_size();
                    if (il2cppUsed <= 0)
                        il2cppUsed = Il2CppSystem.GC.GetTotalMemory(false);
                }
                catch
                {
                    _il2cppGcSupported = false;
                }
            }

            if (_unityProfilerSupported)
            {
                try
                {
                    monoHeap = IL2CPP.il2cpp_gc_get_heap_size();
                    if (monoHeap <= 0)
                        monoHeap = Profiler.GetMonoHeapSizeLong();
                    if (il2cppUsed <= 0)
                        il2cppUsed = Profiler.GetMonoUsedSizeLong();
                    nativeAlloc = Profiler.GetTotalAllocatedMemoryLong();
                }
                catch
                {
                    _unityProfilerSupported = false;
                }
            }

            netGc0 = GC.CollectionCount(0);
            netGc1 = GC.CollectionCount(1);
            netGc2 = GC.CollectionCount(2);
            netMem = GC.GetTotalMemory(false);
        }

        private static void SampleFastHeapCounters(
            out int il2cppGc0,
            out long il2cppUsed,
            out int netGcSum,
            out long netMem)
        {
            il2cppGc0 = 0;
            il2cppUsed = 0;
            if (_il2cppGcSupported)
            {
                try
                {
                    il2cppGc0 = Il2CppSystem.GC.CollectionCount(0);
                    il2cppUsed = IL2CPP.il2cpp_gc_get_used_size();
                    if (il2cppUsed <= 0)
                        il2cppUsed = Il2CppSystem.GC.GetTotalMemory(false);
                }
                catch
                {
                    _il2cppGcSupported = false;
                }
            }

            netGcSum = GC.CollectionCount(0) + GC.CollectionCount(1) + GC.CollectionCount(2);
            netMem = GC.GetTotalMemory(false);
        }

        private static void ResetActiveFrameState(int newFrame, long startStamp)
        {
            Array.Clear(_ticks, 0, BucketCount);
            Array.Clear(_calls, 0, BucketCount);
            Array.Clear(_maxTicks, 0, BucketCount);

            if (_bmFixedTime >= 0f)
                _prevBmFixedTime = _bmFixedTime;

            _activeFrame = newFrame;
            _firstHookStamp = startStamp;
            _bmStartStamp = 0;
            _bmEndStamp = 0;
            _lastHookEndStamp = startStamp;
            _modScopeDepth = 0;
            _frameModCpuTicks = 0L;
            _bmFixedTime = -1f;
            _bmWasFocused = AiCore.IsGameWindowFocused;
            _bmStartMemValid = false;
            _bmEndMemValid = false;

            _canSeeLinecastPassThroughs = 0;
            _uncachedCoverProbes = 0;
            _worldSnapRebuilt = false;
            _floorSnapCount = -1;
            _scavengeInvScanned = 0;
            _macroStepRan = -1;
            _cleanupSliceRan = -1;
            _spawnedSquadCount = 0;
            _spawnedWithVehicle = false;
            _lastSpawnedSquadId = null;
            _netPropFlushesThisFrame = 0;

            if (_flightRecorderActive)
            {
                SampleMemoryCounters(
                    out _frameStartIl2CppGc0,
                    out _frameStartIl2CppUsed,
                    out _frameStartMonoHeap,
                    out _frameStartNativeAlloc,
                    out _frameStartNetGc0,
                    out _frameStartNetGc1,
                    out _frameStartNetGc2,
                    out _frameStartNetMem);
            }
        }

        private static void FlushFinishedFrame(long nextFrameFirstStamp)
        {
            float dtMs = _firstHookStamp > 0L && nextFrameFirstStamp > _firstHookStamp
                ? (float)((nextFrameFirstStamp - _firstHookStamp) * _ticksToMs)
                : (AiCore.FastUnscaledDeltaTime * 1000f);
            float unscaledNow = AiCore.FastUnscaledTime;

            int curIl2CppGc0 = 0;
            long curIl2CppUsed = 0;
            long curMonoHeap = 0;
            long curNativeAlloc = 0;
            int curNetGc0 = 0;
            int curNetGc1 = 0;
            int curNetGc2 = 0;
            long curNetMem = 0;

            int il2cppGcDelta = 0;
            long il2cppUsedDelta = 0;
            long nativeDelta = 0;
            bool il2cppGcRan = false;

            int netG0Delta = 0;
            int netG1Delta = 0;
            int netG2Delta = 0;
            long netMemDelta = 0;
            bool netGcRan = false;

            if (_flightRecorderActive)
            {
                SampleMemoryCounters(
                    out curIl2CppGc0,
                    out curIl2CppUsed,
                    out curMonoHeap,
                    out curNativeAlloc,
                    out curNetGc0,
                    out curNetGc1,
                    out curNetGc2,
                    out curNetMem);

                il2cppGcDelta = curIl2CppGc0 - _frameStartIl2CppGc0;
                il2cppUsedDelta = curIl2CppUsed - _frameStartIl2CppUsed;
                nativeDelta = curNativeAlloc - _frameStartNativeAlloc;
                il2cppGcRan = il2cppGcDelta > 0 || il2cppUsedDelta < -4096L;

                netG0Delta = curNetGc0 - _frameStartNetGc0;
                netG1Delta = curNetGc1 - _frameStartNetGc1;
                netG2Delta = curNetGc2 - _frameStartNetGc2;
                netMemDelta = curNetMem - _frameStartNetMem;
                netGcRan = netG0Delta > 0 || netG1Delta > 0 || netG2Delta > 0 || netMemDelta < -4096L;
            }

            bool inGameplay = _bmStartStamp > 0L &&
                              !_bmBattleEnded &&
                              _bmTimeSinceLevelLoad >= 3.0f &&
                              _bmTimeScale > 0.01f &&
                              dtMs > 0.05f &&
                              dtMs < 500.0f;
            bool pastToggleSettle = unscaledNow >= _ignoreBenchUntilUnscaledTime;
            float focusedHitchThresholdMs = CommandAndHqPolicy.ComputeRelativeSpikeThreshold(AiCore.BaselineFrameDt, HitchThresholdMs * 0.001f, 1.45f) * 1000f;

            if (_perfOverlayActive && inGameplay && _bmWasFocused && pastToggleSettle)
            {
                _hudFrames++;
                _hudSumDtMs += dtMs;
                if (dtMs > _hudMaxDtMs)
                    _hudMaxDtMs = dtMs;
                _hudModCpuTicks += _frameModCpuTicks;
                if (dtMs > focusedHitchThresholdMs)
                    _hudHitches++;
                for (int i = 0; i < BucketCount; i++)
                    _hudBucketTicks[i] += _ticks[i];

                if (unscaledNow >= _nextHudRefreshUnscaledTime && _hudFrames > 0)
                {
                    double avgDt = _hudSumDtMs / _hudFrames;
                    double fps = avgDt > 0.01 ? (1000.0 / avgDt) : 0.0;
                    double avgModMs = (_hudModCpuTicks * _ticksToMs) / _hudFrames;
                    double pct60 = (avgModMs / 16.6667) * 100.0;

                    _hudSb.Clear();
                    if (_bmModEnabled)
                        _hudSb.Append("[BATTLE HARDENED v").Append(Plugin.PluginVersion).Append("]  ");
                    else
                        _hudSb.Append("[VANILLA AI — F8 OFF]  ");

                    _hudSb.Append(fps.ToString("F0")).Append(" FPS (")
                          .Append(avgDt.ToString("F1")).Append("ms | Max ")
                          .Append(_hudMaxDtMs.ToString("F1")).Append("ms)  |  Hitches:")
                          .Append(_hudHitches).Append("  Errs:").Append(AiCore.TotalCaughtPatchExceptions);
                    _hudLine1 = _hudSb.ToString();

                    _hudSb.Clear();
                    if (_bmModEnabled)
                    {
                        _hudSb.Append("Mod CPU: ").Append(avgModMs.ToString("F2"))
                              .Append("ms/f (").Append(pct60.ToString("F1")).Append("% of 60fps)  |  Top: ");
                        AppendTopModSubsystems(_hudSb, _hudBucketTicks, _hudFrames, 2);
                        _hudSb.Append("  |  Bots:").Append(AiCore.WorldSoldierCount);
                    }
                    else
                    {
                        _hudSb.Append("Mod CPU: ").Append(avgModMs.ToString("F2"))
                              .Append("ms/f (Bypassed — Press F8 to A/B Compare)  |  Bots:").Append(AiCore.WorldSoldierCount);
                    }
                    _hudLine2 = _hudSb.ToString();
                    _hudModEnabled = _bmModEnabled;
                    _hudAvgModMs = avgModMs;

                    _hudFrames = 0;
                    _hudSumDtMs = 0.0;
                    _hudMaxDtMs = 0f;
                    _hudHitches = 0;
                    _hudModCpuTicks = 0L;
                    Array.Clear(_hudBucketTicks, 0, BucketCount);
                    _nextHudRefreshUnscaledTime = unscaledNow + 0.5f;
                }
            }

            if (!_flightRecorderActive && !_bugReportCaptureActive)
                return;

            if (inGameplay && pastToggleSettle)
            {
                bool sampleSummaryWindow = _bmWasFocused || _allowUnfocusedBenchSummary;
                if (sampleSummaryWindow)
                {
                    _winFrames++;
                    _winSumDtMs += dtMs;
                    if (dtMs > _winMaxDtMs)
                        _winMaxDtMs = dtMs;
                    _winModCpuTicks += _frameModCpuTicks;
                    for (int i = 0; i < BucketCount; i++)
                        _winBucketTicks[i] += _ticks[i];
                    if (_winDtCount < _winDtSamples.Length)
                        _winDtSamples[_winDtCount++] = dtMs;

                    if (il2cppUsedDelta > 0)
                    {
                        _winIl2CppPosAllocBytes += il2cppUsedDelta;
                        if (il2cppUsedDelta > _winPeakIl2CppFrameAllocBytes)
                            _winPeakIl2CppFrameAllocBytes = il2cppUsedDelta;
                    }
                    if (il2cppGcRan)
                        _winIl2CppGcCount += Math.Max(1, il2cppGcDelta);

                    if (netMemDelta > 0)
                        _winNetPosAllocBytes += netMemDelta;
                    if (netGcRan)
                        _winNetGcCount += Math.Max(1, netG0Delta);
                }

                if (sampleSummaryWindow && _bmStartMemValid)
                {
                    if (_bmStartIl2CppGc0 == _frameStartIl2CppGc0 && _bmStartIl2CppUsed > _frameStartIl2CppUsed)
                        _winIl2CppPreBytes += (_bmStartIl2CppUsed - _frameStartIl2CppUsed);

                    int frameStartNetGcSum = _frameStartNetGc0 + _frameStartNetGc1 + _frameStartNetGc2;
                    if (_bmStartNetGcSum == frameStartNetGcSum && _bmStartNetMem > _frameStartNetMem)
                        _winNetPreBytes += (_bmStartNetMem - _frameStartNetMem);

                    if (_bmEndMemValid)
                    {
                        if (_bmEndIl2CppGc0 == _bmStartIl2CppGc0 && _bmEndIl2CppUsed > _bmStartIl2CppUsed)
                            _winIl2CppBmBytes += (_bmEndIl2CppUsed - _bmStartIl2CppUsed);
                        if (curIl2CppGc0 == _bmEndIl2CppGc0 && curIl2CppUsed > _bmEndIl2CppUsed)
                            _winIl2CppPostBytes += (curIl2CppUsed - _bmEndIl2CppUsed);

                        if (_bmEndNetGcSum == _bmStartNetGcSum && _bmEndNetMem > _bmStartNetMem)
                            _winNetBmBytes += (_bmEndNetMem - _bmStartNetMem);
                        int curNetGcSum = curNetGc0 + curNetGc1 + curNetGc2;
                        if (curNetGcSum == _bmEndNetGcSum && curNetMem > _bmEndNetMem)
                            _winNetPostBytes += (curNetMem - _bmEndNetMem);
                    }
                }
            }

            float effectiveThresholdMs = _bmWasFocused ? focusedHitchThresholdMs : 80.0f;
            if (inGameplay && pastToggleSettle && dtMs > effectiveThresholdMs)
            {
                _totalAutopsyHitches++;
                _winHitches++;

                if (_flightRecorderActive)
                {
                    if (unscaledNow - _autopsyBurstWindowStart >= 1.0f)
                    {
                        _autopsyBurstWindowStart = unscaledNow;
                        _autopsyLogsInCurrentSecond = 0;
                    }

                    if (_autopsyLogsInCurrentSecond < 4)
                    {
                        _autopsyLogsInCurrentSecond++;
                        EmitHitchAutopsyLog(
                            nextFrameFirstStamp,
                            dtMs,
                            il2cppGcRan,
                            il2cppGcDelta,
                            il2cppUsedDelta,
                            curIl2CppUsed,
                            curMonoHeap,
                            nativeDelta,
                            netGcRan,
                            netG0Delta,
                            netG1Delta,
                            netG2Delta,
                            netMemDelta,
                            curNetMem);
                    }
                    else
                    {
                        _suppressedBurstHitches++;
                    }
                }
            }

            if (inGameplay && unscaledNow >= _nextSummaryUnscaledTime)
            {
                if (_nextSummaryUnscaledTime > 0f && _winFrames > 0)
                {
                    EmitRollingSummaryLog(curIl2CppUsed, curMonoHeap, curNetMem);
                }
                ResetSummaryWindowState(unscaledNow + 15.0f);
            }
        }

        private static void EmitHitchAutopsyLog(
            long nextFrameFirstStamp,
            float dtMs,
            bool il2cppGcRan,
            int il2cppGcDelta,
            long il2cppUsedDelta,
            long curIl2CppUsed,
            long curMonoHeap,
            long nativeDelta,
            bool netGcRan,
            int netG0Delta,
            int netG1Delta,
            int netG2Delta,
            long netMemDelta,
            long curNetMem)
        {
            if (Plugin.Log == null)
                return;

            try
            {
                double preBmMs = (_bmStartStamp > _firstHookStamp && _firstHookStamp > 0)
                    ? (_bmStartStamp - _firstHookStamp) * _ticksToMs
                    : 0.0;
                double bmMs = (_bmEndStamp >= _bmStartStamp && _bmStartStamp > 0)
                    ? (_bmEndStamp - _bmStartStamp) * _ticksToMs
                    : 0.0;
                double postBmMs = (_bmEndStamp > 0 && _lastHookEndStamp > _bmEndStamp)
                    ? (_lastHookEndStamp - _bmEndStamp) * _ticksToMs
                    : 0.0;
                double hookSpanMs = (_lastHookEndStamp > _firstHookStamp && _firstHookStamp > 0)
                    ? (_lastHookEndStamp - _firstHookStamp) * _ticksToMs
                    : 0.0;
                double outsideHooksMs = Math.Max(0.0, dtMs - hookSpanMs);
                double wallGapMs = (_lastHookEndStamp > 0 && nextFrameFirstStamp > _lastHookEndStamp)
                    ? (nextFrameFirstStamp - _lastHookEndStamp) * _ticksToMs
                    : 0.0;

                int fixedSteps = -1;
                if (_prevBmFixedTime >= 0f && _bmFixedTime >= _prevBmFixedTime)
                {
                    float fdt = AiCore.Max(0.001f, Time.fixedDeltaTime);
                    fixedSteps = AiCore.RoundToInt((_bmFixedTime - _prevBmFixedTime) / fdt);
                }

                double avgIl2CppKbPerFrame = _winFrames > 0 ? (_winIl2CppPosAllocBytes / 1024.0) / _winFrames : 0.0;

                int creatureCount = 0;
                int squadCount = 0;
                int vehCount = 0;
                int floorItemCount = 0;
                int activeInvCount = 0;
                try
                {
                    var cr = Creature.allCreatures;
                    if (cr != null) creatureCount = cr.Count;
                    var sq = Squad.AllSquads;
                    if (sq != null) squadCount = sq.Count;
                    var vh = Vehicle.allVehicles;
                    if (vh != null) vehCount = vh.Count;
                    var fi = ItemObject.spawnedItems;
                    if (fi != null) floorItemCount = fi.Count;
                    var inv = InventoryManager.activeInventories;
                    if (inv != null) activeInvCount = inv.Count;
                }
                catch { }

                _sb.Clear();
                _sb.Append("[HitchAutopsy] #").Append(_totalAutopsyHitches);
                if (_suppressedBurstHitches > 0)
                {
                    _sb.Append("(+").Append(_suppressedBurstHitches).Append("burst)");
                    _suppressedBurstHitches = 0;
                }
                _sb.Append(" F:").Append(_activeFrame)
                   .Append(" t:").Append(_bmScaledTime.ToString("F1"))
                   .Append("s | dt:").Append(dtMs.ToString("F1")).Append("ms")
                   .Append(" Mod:").Append(_bmModEnabled ? "ON" : "OFF");
                if (!_bmWasFocused)
                    _sb.Append(" Focus:BG");
                _sb.Append(" FixedSteps:").Append(fixedSteps);

                _sb.Append(" | Phases[PreBM:").Append(preBmMs.ToString("F2"))
                   .Append("ms BM:").Append(bmMs.ToString("F2"))
                   .Append("ms PostBM:").Append(postBmMs.ToString("F2"))
                   .Append("ms OutsideHooks(Render/Present/GC):").Append(outsideHooksMs.ToString("F2"))
                   .Append("ms WallGap:").Append(wallGapMs.ToString("F2")).Append("ms]");

                _sb.Append(" | GC[IL2CPP:").Append(il2cppGcRan ? "YES" : "no");
                if (il2cppGcDelta > 0)
                    _sb.Append("(+").Append(il2cppGcDelta).Append(')');
                _sb.Append('(').Append((il2cppUsedDelta / 1024.0).ToString("+0.0;-0.0;0.0")).Append("KB, ")
                   .Append((curIl2CppUsed / (1024.0 * 1024.0)).ToString("F1")).Append('/')
                   .Append((curMonoHeap / (1024.0 * 1024.0)).ToString("F1")).Append("MB, Avg:")
                   .Append(avgIl2CppKbPerFrame.ToString("F1")).Append("KB/f)");

                if (nativeDelta != 0)
                    _sb.Append(" Native:").Append((nativeDelta / 1024.0).ToString("+0;-0;0")).Append("KB");

                _sb.Append(" Net:").Append(netGcRan ? "YES" : "no");
                if (netG0Delta > 0 || netG1Delta > 0 || netG2Delta > 0)
                    _sb.Append('(').Append(netG0Delta).Append('/').Append(netG1Delta).Append('/').Append(netG2Delta).Append(')');
                _sb.Append('(').Append((netMemDelta / 1024.0).ToString("+0.0;-0.0;0.0")).Append("KB, ")
                   .Append((curNetMem / (1024.0 * 1024.0)).ToString("F1")).Append("MB)]");

                _sb.Append(" | Scene[Cr:").Append(creatureCount)
                   .Append("(Alive:").Append(AiCore.WorldSoldierCount).Append(')')
                   .Append(" Sq:").Append(squadCount)
                   .Append(" Veh:").Append(vehCount)
                   .Append(" Floor:").Append(floorItemCount)
                   .Append(" Inv:").Append(activeInvCount).Append(']');

                // Event breadcrumbs
                _sb.Append(" | Events[");
                bool anyEvent = false;
                if (_spawnedSquadCount > 0)
                {
                    _sb.Append("Spawned:").Append(_spawnedSquadCount)
                       .Append('(').Append(_lastSpawnedSquadId ?? "?")
                       .Append(_spawnedWithVehicle ? ",VEH)" : ")");
                    anyEvent = true;
                }
                if (_worldSnapRebuilt)
                {
                    if (anyEvent) _sb.Append(' ');
                    _sb.Append("WorldSnap");
                    anyEvent = true;
                }
                if (_floorSnapCount >= 0)
                {
                    if (anyEvent) _sb.Append(' ');
                    _sb.Append("FloorSnap:").Append(_floorSnapCount);
                    anyEvent = true;
                }
                if (_scavengeInvScanned > 0)
                {
                    if (anyEvent) _sb.Append(' ');
                    _sb.Append("ScavInvScan:").Append(_scavengeInvScanned);
                    anyEvent = true;
                }
                if (_macroStepRan >= 0)
                {
                    if (anyEvent) _sb.Append(' ');
                    _sb.Append("MacroStep:").Append(_macroStepRan);
                    anyEvent = true;
                }
                if (_cleanupSliceRan >= 0)
                {
                    if (anyEvent) _sb.Append(' ');
                    _sb.Append("Cleanup:").Append(_cleanupSliceRan == 99 ? "FULL" : _cleanupSliceRan.ToString());
                    anyEvent = true;
                }
                if (_canSeeLinecastPassThroughs > 0)
                {
                    if (anyEvent) _sb.Append(' ');
                    _sb.Append("SeeRays:").Append(_canSeeLinecastPassThroughs);
                    anyEvent = true;
                }
                if (_uncachedCoverProbes > 0)
                {
                    if (anyEvent) _sb.Append(' ');
                    _sb.Append("CovProbes:").Append(_uncachedCoverProbes);
                    anyEvent = true;
                }
                if (_netPropFlushesThisFrame > 0)
                {
                    if (anyEvent) _sb.Append(' ');
                    _sb.Append("NetFlush:").Append(_netPropFlushesThisFrame);
                    anyEvent = true;
                }
                if (!anyEvent)
                    _sb.Append("none");
                _sb.Append(']');

                // Sort non-zero buckets >= 0.08ms descending by elapsed ticks (insertion sort on <= 40 ints: zero allocs)
                int activeCount = 0;
                long minDisplayTicks = (long)(Stopwatch.Frequency * 0.00008); // 0.08ms
                for (int i = 0; i < BucketCount; i++)
                {
                    if (_ticks[i] >= minDisplayTicks)
                    {
                        _sortIndices[activeCount++] = i;
                    }
                }
                for (int i = 1; i < activeCount; i++)
                {
                    int key = _sortIndices[i];
                    long keyTicks = _ticks[key];
                    int j = i - 1;
                    while (j >= 0 && _ticks[_sortIndices[j]] < keyTicks)
                    {
                        _sortIndices[j + 1] = _sortIndices[j];
                        j--;
                    }
                    _sortIndices[j + 1] = key;
                }

                _sb.Append(" | Buckets[");
                if (activeCount == 0)
                {
                    _sb.Append("<all <0.08ms>");
                }
                else
                {
                    for (int k = 0; k < activeCount; k++)
                    {
                        if (k > 0)
                            _sb.Append(", ");
                        int b = _sortIndices[k];
                        double ms = _ticks[b] * _ticksToMs;
                        int calls = _calls[b];
                        _sb.Append(_bucketNames[b]).Append('=').Append(ms.ToString("F2")).Append("ms(").Append(calls);
                        if (calls > 1)
                        {
                            double maxSingleMs = _maxTicks[b] * _ticksToMs;
                            if (maxSingleMs >= 0.25)
                                _sb.Append(",max:").Append(maxSingleMs.ToString("F2")).Append("ms");
                        }
                        _sb.Append(')');
                    }
                }
                _sb.Append(']');

                AiCore.EnqueueAsyncLog(true, _sb.ToString());
            }
            catch
            {
            }
        }

        private static void EmitRollingSummaryLog(long curIl2CppUsed, long curMonoHeap, long curNetMem)
        {
            if (Plugin.Log == null || _winFrames <= 0)
                return;

            try
            {
                double avgDtMs = _winSumDtMs / _winFrames;
                double avgFps = avgDtMs > 0.01 ? (1000.0 / avgDtMs) : 0.0;
                double p99Ms = _winMaxDtMs;
                double p99Fps = p99Ms > 0.01 ? (1000.0 / p99Ms) : 0.0;
                if (_winDtCount > 0)
                {
                    Array.Sort(_winDtSamples, 0, _winDtCount);
                    int p99Idx = Math.Min(_winDtCount - 1, (int)((_winDtCount - 1) * 0.99));
                    p99Ms = _winDtSamples[p99Idx];
                    p99Fps = p99Ms > 0.01 ? (1000.0 / p99Ms) : 0.0;
                }
                double avgModMs = (_winModCpuTicks * _ticksToMs) / _winFrames;
                double pct60 = (avgModMs / 16.6667) * 100.0;
                double avgIl2CppKb = (_winIl2CppPosAllocBytes / 1024.0) / _winFrames;
                double peakIl2CppKb = _winPeakIl2CppFrameAllocBytes / 1024.0;
                double avgNetKb = (_winNetPosAllocBytes / 1024.0) / _winFrames;

                _sb.Clear();
                _sb.Append("[HitchSummary 15s] Mod:").Append(_bmModEnabled ? "ON" : "OFF")
                   .Append(" | Frames:").Append(_winFrames)
                   .Append(" AvgFPS:").Append(avgFps.ToString("F0"))
                   .Append(" (").Append(avgDtMs.ToString("F2")).Append("ms, P99:")
                   .Append(p99Ms.ToString("F1")).Append("ms/").Append(p99Fps.ToString("F0")).Append("fps, Max:")
                   .Append(_winMaxDtMs.ToString("F1")).Append("ms)")
                   .Append(" | ModCPU:").Append(avgModMs.ToString("F2")).Append("ms/f (")
                   .Append(pct60.ToString("F1")).Append("% of 60fps, Top:");
                AppendTopModSubsystems(_sb, _winBucketTicks, _winFrames, 3);
                _sb.Append(')')
                   .Append(" | Hitches15s:").Append(_winHitches).Append(" (Total:").Append(_totalAutopsyHitches).Append(')')
                   .Append(" | IL2CPP[AvgAlloc:").Append(avgIl2CppKb.ToString("F1"))
                   .Append("KB/f, PeakFrame:").Append(peakIl2CppKb.ToString("F1"))
                   .Append("KB, GCs:").Append(_winIl2CppGcCount)
                   .Append(", Heap:").Append((curIl2CppUsed / (1024.0 * 1024.0)).ToString("F1"))
                   .Append('/').Append((curMonoHeap / (1024.0 * 1024.0)).ToString("F1")).Append("MB]")
                   .Append(" | Net6[AvgAlloc:").Append(avgNetKb.ToString("F2"))
                   .Append("KB/f, GCs:").Append(_winNetGcCount)
                   .Append(", Heap:").Append((curNetMem / (1024.0 * 1024.0)).ToString("F1")).Append("MB]")
                   .Append(" | AllocPhases[IL2CPP:")
                   .Append(((_winIl2CppPreBytes / 1024.0) / _winFrames).ToString("F1")).Append('/')
                   .Append(((_winIl2CppBmBytes / 1024.0) / _winFrames).ToString("F1")).Append('/')
                   .Append(((_winIl2CppPostBytes / 1024.0) / _winFrames).ToString("F1"))
                   .Append(" Net6:")
                   .Append(((_winNetPreBytes / 1024.0) / _winFrames).ToString("F2")).Append('/')
                   .Append(((_winNetBmBytes / 1024.0) / _winFrames).ToString("F2")).Append('/')
                   .Append(((_winNetPostBytes / 1024.0) / _winFrames).ToString("F2")).Append(']')
                   .Append(" | Handles[Sol:").Append(AiCore.ActiveSoldierHandlesCount)
                   .Append(",Veh:").Append(AiCore.ActiveVehicleHandlesCount)
                   .Append("] | NetSync[Flush:").Append(VeteranAndTacticsPatches.ScoreboardCoalescedFlushesCount)
                   .Append(",Sup:").Append(VeteranAndTacticsPatches.ScoreboardVanillaPacketsSuppressedCount)
                   .Append(",BotRPC:").Append(AiCore.BotRpcBudgetGrantedCount)
                   .Append('/').Append(AiCore.BotRpcBudgetThrottledCount);
                if (AiCore.GetConnectedPlayerCount() > 1)
                {
                    _sb.Append(",RTT:").Append(AiCore.CachedEffectiveMaxRttMs)
                       .Append("ms(").Append(AiCore.CachedCoopRpcCongestionScale.ToString("F1")).Append("x)");
                }
                _sb.Append(']')
                   .Append(" | PatchErrs:").Append(AiCore.TotalCaughtPatchExceptions);

                string summaryLine = _sb.ToString();
                if (_bugReportCaptureActive)
                {
                    lock (_bugReportLock)
                    {
                        if (_bugReportSummaryLines.Count < 32)
                            _bugReportSummaryLines.Add(summaryLine);
                    }
                }
                if (_flightRecorderActive)
                    AiCore.EnqueueAsyncLog(false, summaryLine);
            }
            catch
            {
            }
        }

        // =====================================================================
        // Vanilla Subsystem Dynamic Probes (Patched ONLY when EnableHitchFlightRecorder == true)
        // =====================================================================
        private static void PatchProbe(Type targetType, string targetMethod, string prefixName, string postfixName)
        {
            var target = AccessTools.Method(targetType, targetMethod);
            var pre = AccessTools.Method(typeof(HitchProfiler), prefixName);
            var post = AccessTools.Method(typeof(HitchProfiler), postfixName);
            if (target != null && pre != null && post != null)
            {
                _probeHarmony.Patch(target, prefix: new HarmonyMethod(pre), postfix: new HarmonyMethod(post));
            }
        }

        private static void ProbeBeginPrefix(out long __state)
        {
            __state = Begin();
        }

        private static void SoldierPathPostfix(long __state)
        {
            End(HitchBucket.VanSoldierPath, __state);
        }

        private static void VehiclePathPostfix(long __state)
        {
            End(HitchBucket.VanVehiclePath, __state);
        }

        private static void LuaPhasePostfix(long __state)
        {
            End(HitchBucket.VanLuaPhase, __state);
        }

        private static void RecalcObjsPostfix(long __state)
        {
            End(HitchBucket.VanRecalcObjs, __state);
        }
    }
}
