using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using BepInEx;
using BepInEx.Configuration;
using Photon.Pun;
using UnityEngine;
using EasyRed2HumanAI.Logic;

namespace EasyRed2HumanAI
{
    /// <summary>
    /// Zero-idle-cost, F6-accessible Bug Report Dumper.
    /// Produces compact sanitized instant text snapshots (saved to <c>BepInEx\BugReports\</c> and copied to clipboard)
    /// and variable-duration (30s / 60s / 90s / 5m) <c>.zip</c> bundles containing Start Snapshot,
    /// BotActionTrace.jsonl, HitchSummary, and End Snapshot.
    /// </summary>
    internal static class BugReportDumper
    {
        private const int MaxReportSquads = 24;
        private const int MaxReportBots = 20;
        private const int MaxReportVehicles = 6;

        public static string ReportsDirectory => Path.Combine(Paths.BepInExRootPath, "BugReports");
        public static int SelectedDurationSeconds { get; private set; } = 30;
        public static bool IsRecording { get; private set; }

        public static float RemainingSeconds
        {
            get
            {
                if (!IsRecording)
                    return 0f;
                return Mathf.Max(0f, _captureEndUnscaledTime - AiCore.FastUnscaledTime);
            }
        }

        private static volatile string _pendingAsyncToast;
        private static float _captureStartUnscaledTime;
        private static float _captureEndUnscaledTime;
        private static string _activeStartSnapshot;
        private static string _activeMapSlug;
        private static string _activeTempTracePath;
        private static int _activeTargetDurationSec;

        public static void CycleDuration()
        {
            SelectedDurationSeconds = CommandAndHqPolicy.NextBugReportDurationSeconds(SelectedDurationSeconds);
        }

        public static void Tick(float unscaledNow)
        {
            string toast = Interlocked.Exchange(ref _pendingAsyncToast, null);
            if (!string.IsNullOrEmpty(toast))
                VisionPatches.ShowToast(toast, 5.5f);

            if (IsRecording && unscaledNow >= _captureEndUnscaledTime)
                FinalizeIfRecording("timer_complete");
        }

        public static void DumpInstantSnapshot(bool copyToClipboard = true)
        {
            try
            {
                string mapSlug = ResolveMapSlug();
                string rawText = BuildSnapshotText("instant_snapshot");
                string text = CommandAndHqPolicy.SanitizeBugReportText(rawText);

                Directory.CreateDirectory(ReportsDirectory);
                string fileName = $"BH_Snapshot_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{mapSlug}.txt";
                string fullPath = Path.Combine(ReportsDirectory, fileName);
                File.WriteAllText(fullPath, text, new UTF8Encoding(false));

                bool copied = false;
                if (copyToClipboard)
                {
                    try
                    {
                        GUIUtility.systemCopyBuffer = text;
                        copied = true;
                    }
                    catch { }
                }

                string msg = copied
                    ? $"[Battle Hardened] Snapshot saved & copied to clipboard! (BepInEx\\BugReports\\{fileName})"
                    : $"[Battle Hardened] Snapshot saved: BepInEx\\BugReports\\{fileName}";
                VisionPatches.ShowToast(msg, 5.0f);
                Plugin.Log?.LogInfo($"[BugReport] {msg}");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[BugReport] Instant snapshot failed: {ex.Message}");
                VisionPatches.ShowToast($"[Battle Hardened] Bug snapshot failed: {ex.Message}", 4.5f);
            }
        }

        public static void StartTimedCapture()
        {
            if (IsRecording)
                return;

            try
            {
                Directory.CreateDirectory(ReportsDirectory);
                _activeMapSlug = ResolveMapSlug();
                _activeTargetDurationSec = CommandAndHqPolicy.NormalizeBugReportDurationSeconds(SelectedDurationSeconds);
                _activeStartSnapshot = CommandAndHqPolicy.SanitizeBugReportText(BuildSnapshotText("timed_capture_start"));
                _activeTempTracePath = Path.Combine(ReportsDirectory, $"_tmp_trace_{DateTime.UtcNow:yyyyMMdd_HHmmss}.jsonl");

                HitchProfiler.SetBugReportCaptureActive(true);
                BotActionTrace.StartCaptureMirror(_activeTempTracePath);

                _captureStartUnscaledTime = AiCore.FastUnscaledTime;
                _captureEndUnscaledTime = _captureStartUnscaledTime + _activeTargetDurationSec;
                IsRecording = true;

                string durLabel = CommandAndHqPolicy.FormatBugReportDurationLabel(_activeTargetDurationSec);
                VisionPatches.ShowToast($"[Battle Hardened] Recording {durLabel} bug report... click 'Stop Report' anytime to save early.", 5.0f);
                Plugin.Log?.LogInfo($"[BugReport] Started timed capture ({durLabel}) for {_activeMapSlug}");
            }
            catch (Exception ex)
            {
                IsRecording = false;
                try { HitchProfiler.SetBugReportCaptureActive(false); } catch { }
                Plugin.Log?.LogWarning($"[BugReport] Failed to start timed capture: {ex.Message}");
                VisionPatches.ShowToast($"[Battle Hardened] Failed to start bug report: {ex.Message}", 4.5f);
            }
        }

        public static void FinalizeIfRecording(string reason)
        {
            if (!IsRecording)
                return;

            string startSnap = _activeStartSnapshot ?? string.Empty;
            string mapSlug = string.IsNullOrEmpty(_activeMapSlug) ? "unknown" : _activeMapSlug;
            string tempTracePath = _activeTempTracePath;
            int elapsedSec = Mathf.Max(1, Mathf.RoundToInt(AiCore.FastUnscaledTime - _captureStartUnscaledTime));

            IsRecording = false;
            _activeStartSnapshot = null;
            _activeTempTracePath = null;
            _activeMapSlug = null;

            string endSnap = string.Empty;
            string hitchText = string.Empty;
            try { endSnap = CommandAndHqPolicy.SanitizeBugReportText(BuildSnapshotText("timed_capture_end_" + reason)); } catch { }
            try { hitchText = CommandAndHqPolicy.SanitizeBugReportText(HitchProfiler.BuildBugReportHitchSummaryText()); } catch { }
            try { HitchProfiler.SetBugReportCaptureActive(false); } catch { }

            string zipName = $"BH_Report_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{mapSlug}_{elapsedSec}s.zip";
            string zipPath = Path.Combine(ReportsDirectory, zipName);

            ThreadPool.QueueUserWorkItem(_ => WriteReportZipWorker(zipPath, zipName, startSnap, endSnap, hitchText, tempTracePath));
        }

        private static void WriteReportZipWorker(
            string zipPath,
            string zipName,
            string startSnap,
            string endSnap,
            string hitchText,
            string tempTracePath)
        {
            string flushedTrace = null;
            try
            {
                flushedTrace = BotActionTrace.StopCaptureMirrorAndFlush(1500) ?? tempTracePath;
                Directory.CreateDirectory(ReportsDirectory);
                Encoding utf8NoBom = new UTF8Encoding(false);

                using (FileStream fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
                {
                    WriteZipTextEntry(zip, "snapshot_start.txt", startSnap, utf8NoBom);
                    WriteZipTextEntry(zip, "snapshot_end.txt", endSnap, utf8NoBom);
                    WriteZipTextEntry(zip, "hitch_summary.txt", hitchText, utf8NoBom);

                    if (!string.IsNullOrEmpty(flushedTrace) && File.Exists(flushedTrace))
                    {
                        ZipArchiveEntry traceEntry = zip.CreateEntry("BotActionTrace.jsonl", System.IO.Compression.CompressionLevel.Optimal);
                        using (FileStream src = new FileStream(flushedTrace, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        using (Stream dst = traceEntry.Open())
                        {
                            src.CopyTo(dst);
                        }
                    }
                }

                long bytes = new FileInfo(zipPath).Length;
                double kb = bytes / 1024.0;
                string msg = $"[Battle Hardened] Saved {zipName} ({kb:F0} KB) in BepInEx\\BugReports";
                _pendingAsyncToast = msg;
                Plugin.Log?.LogInfo($"[BugReport] {msg}");
            }
            catch (Exception ex)
            {
                _pendingAsyncToast = $"[Battle Hardened] Failed to save bug report zip: {ex.Message}";
                Plugin.Log?.LogWarning($"[BugReport] Zip write failed: {ex.Message}");
            }
            finally
            {
                if (!string.IsNullOrEmpty(flushedTrace))
                {
                    try { if (File.Exists(flushedTrace)) File.Delete(flushedTrace); } catch { }
                }
                if (!string.IsNullOrEmpty(tempTracePath) && !string.Equals(tempTracePath, flushedTrace, StringComparison.Ordinal))
                {
                    try { if (File.Exists(tempTracePath)) File.Delete(tempTracePath); } catch { }
                }
            }
        }

        private static void WriteZipTextEntry(ZipArchive zip, string entryName, string content, Encoding enc)
        {
            ZipArchiveEntry entry = zip.CreateEntry(entryName, System.IO.Compression.CompressionLevel.Optimal);
            using (Stream s = entry.Open())
            {
                byte[] bytes = enc.GetBytes(content ?? string.Empty);
                s.Write(bytes, 0, bytes.Length);
            }
        }

        public static void OpenReportsFolder()
        {
            try
            {
                string dir = ReportsDirectory;
                Directory.CreateDirectory(dir);
                string fileUrl = "file:///" + dir.Replace('\\', '/').TrimStart('/').Replace("%", "%25").Replace(" ", "%20").Replace("#", "%23");
                Application.OpenURL(fileUrl);
            }
            catch
            {
                try { GUIUtility.systemCopyBuffer = ReportsDirectory; } catch { }
                VisionPatches.ShowToast("[Battle Hardened] Folder: BepInEx\\BugReports (path copied to clipboard)", 4.5f);
            }
        }

        private static string ResolveMapSlug()
        {
            try
            {
                if (MatchData.data != null && MatchData.data.loadedBattle != null)
                {
                    string name = MatchData.data.loadedBattle.GetBattleName();
                    if (!string.IsNullOrEmpty(name))
                        return CommandAndHqPolicy.SanitizeFileSlug(name, 32);
                }
                BattleData bd = BattleManager.GetCurrentBattleData();
                if (bd != null && !string.IsNullOrEmpty(bd.SaveDataId))
                    return CommandAndHqPolicy.SanitizeFileSlug(bd.SaveDataId, 32);
            }
            catch { }
            return "menu";
        }

        private static string BuildSnapshotText(string reason)
        {
            var sb = new StringBuilder(8192);
            float now = 0f;
            try { now = Time.time; } catch { }

            // 1. Environment & Mod Compat
            sb.AppendLine($"=== Easy Red 2: Battle Hardened v{Plugin.PluginVersion} Bug Report ({reason}) ===");
            sb.AppendLine($"UTC: {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z | GameTime: {now:F1}s | Unscaled: {AiCore.FastUnscaledTime:F1}s");
            try
            {
                bool isLegacy = Plugin.IsLegacyBepInEx6;
                sb.AppendLine(CommandAndHqPolicy.FormatBugReportRuntimeLine(
                    Application.version,
                    Application.unityVersion,
                    "BepInEx",
                    Plugin.GetBepInExVersionLabel(isLegacy),
                    isLegacy,
                    Plugin.PatchesApplied,
                    Plugin.PatchesFailed,
                    Plugin.NativeDetoursInstalled));
            }
            catch (Exception ex)
            {
                sb.AppendLine($"[RuntimeError] {ex.Message}");
            }
            try
            {
                BattleTheaterSnapshotSafe(sb);
                float smoothDt = Time.smoothDeltaTime;
                float fps = smoothDt > 0.0001f ? (1f / smoothDt) : 0f;
                sb.AppendLine($"Perf: FPS={fps:F0} ({smoothDt * 1000f:F1}ms) | MaxMs={AiCore.RollingMaxFrameMs:F1} | Hitches>28ms={AiCore.TotalHitchesOver28ms} | PatchErrs={AiCore.TotalCaughtPatchExceptions}");
                sb.AppendLine($"Lighting: NightDarkness01={AiCore.NightDarkness01:F2} | VanillaNightFactor={AiCore.VanillaNightFactor:F2} | Rain01={AiCore.RainIntensity01:F2} | NightSlider={AiCore.NightLightSliderMultiplier:F2} | Fog={RenderSettings.fog} (density={RenderSettings.fogDensity:F4}, end={RenderSettings.fogEndDistance:F0})");

                bool inRoom = PhotonNetwork.InRoom;
                sb.AppendLine($"Net: InRoom={inRoom} | IsMaster={(inRoom ? PhotonNetwork.IsMasterClient : true)} | Players={AiCore.GetConnectedPlayerCount()}");
                sb.AppendLine($"Compat: {ModCompat.BannerText}");
                string modsCsv = ModCompat.GetDetectedModListCsv();
                if (!string.IsNullOrEmpty(modsCsv))
                    sb.AppendLine($"DetectedMods: {modsCsv}");
                if (ModCompat.HasUnknownThirdPartyMod)
                {
                    string unauditedLine = CommandAndHqPolicy.FormatUnauditedModsLine(ModCompat.GetUnauditedModListCsv());
                    if (!string.IsNullOrEmpty(unauditedLine))
                        sb.AppendLine(unauditedLine);
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine($"[EnvError] {ex.Message}");
            }

            // 2. Non-Default Config Entries
            sb.AppendLine();
            sb.AppendLine("--- Non-Default Config Values ---");
            try
            {
                if (Plugin.Instance != null && Plugin.Instance.Config != null)
                {
                    int nonDef = 0;
                    foreach (KeyValuePair<ConfigDefinition, ConfigEntryBase> kv in Plugin.Instance.Config)
                    {
                        ConfigEntryBase entry = kv.Value;
                        if (entry == null) continue;
                        object cur = entry.BoxedValue;
                        object def = entry.DefaultValue;
                        if (Equals(cur, def)) continue;
                        sb.AppendLine($"  {kv.Key.Section}.{kv.Key.Key} = {cur} (default: {def})");
                        nonDef++;
                    }
                    if (nonDef == 0)
                        sb.AppendLine("  (all defaults)");
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine($"  [CfgError] {ex.Message}");
            }

            BattleManager bm = BattleManager.instance;
            if (!AiCore.IsUnityAlive(bm))
            {
                sb.AppendLine();
                sb.AppendLine("(Not currently inside an active battle)");
                return sb.ToString();
            }

            // Reference position (player if alive, else main camera)
            Vector3 refPos = Vector3.zero;
            Vector3 refFwd = Vector3.forward;
            bool hasRef = false;
            try
            {
                Soldier localPlayer = Soldier.CurrentControlledSoldierOrNull();
                if (AiCore.IsUnityAlive(localPlayer) && AiCore.IsUnityAlive(localPlayer.transform))
                {
                    refPos = localPlayer.transform.position + Vector3.up * 1.4f;
                    refFwd = localPlayer.transform.forward;
                    hasRef = true;
                }
                else
                {
                    Camera cam = Camera.main;
                    if (AiCore.IsUnityAlive(cam) && AiCore.IsUnityAlive(cam.transform))
                    {
                        refPos = cam.transform.position;
                        refFwd = cam.transform.forward;
                        hasRef = true;
                    }
                }
            }
            catch { }

            if (hasRef)
            {
                sb.AppendLine();
                sb.AppendLine($"RefPos: [{refPos.x:F1}, {refPos.y:F1}, {refPos.z:F1}] | RefFwd: [{refFwd.x:F2}, {refFwd.y:F2}, {refFwd.z:F2}]");
            }

            // 3. Objectives & Waterline
            sb.AppendLine();
            sb.AppendLine("--- Objectives & Waterline ---");
            try
            {
                bool hasWater = AiCore.TryGetActiveWaterLevel(out float waterY);
                sb.AppendLine($"WaterLevel: {(hasWater ? waterY.ToString("F2") + "m" : "none")}");
                BattlePhase phase = (bm.phases != null && bm.currentPhaseNum >= 0 && bm.currentPhaseNum < bm.phases.Length)
                    ? bm.phases[bm.currentPhaseNum]
                    : bm.currentPhase;
                sb.AppendLine($"Phase: {bm.currentPhaseNum} | PhaseObjNull={(phase == null)}");
                var activeObjs = new List<MissionObjective>(16);
                AiCore.CollectActiveMissionObjectives(phase, activeObjs);
                for (int i = 0; i < activeObjs.Count; i++)
                {
                    MissionObjective obj = activeObjs[i];
                    if (obj == null || obj.Pointer == IntPtr.Zero) continue;
                    string key = string.Empty;
                    string disp = string.Empty;
                    try { key = obj.objectiveName ?? string.Empty; } catch { }
                    try { disp = obj.GetDisplayName() ?? string.Empty; } catch { }
                    Vector3 op = AiCore.IsUnityAlive(obj.transform) ? obj.transform.position : Vector3.zero;
                    string wDelta = hasWater ? $" (y-water={op.y - waterY:+0.0;-0.0;0.0}m)" : "";
                    string distStr = hasRef ? $" dist={Vector3.Distance(refPos, op):F0}m" : "";
                    string holder = string.Empty;
                    try { holder = obj.GetSecuredFaction() ?? string.Empty; } catch { }
                    sb.AppendLine($"  Obj[{i}] key='{key}' disp='{disp}' holder='{holder}' secured={obj.IsSecured()} y={op.y:F1}{wDelta}{distStr}");
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine($"  [ObjError] {ex.Message}");
            }

            // 4. Squads Summary
            sb.AppendLine();
            sb.AppendLine("--- Squads Summary ---");
            try
            {
                AiCore.EnsureWorldSnapshot();
                int sqLimit = Math.Min(AiCore.WorldSquadCount, MaxReportSquads);
                for (int i = 0; i < sqLimit; i++)
                {
                    ref var sqSnap = ref AiCore.WorldSquads[i];
                    Squad sq = sqSnap.Ref;
                    if (sq == null || sq.Pointer == IntPtr.Zero) continue;
                    int sqId = AiCore.GetSquadDiagId(sq.Pointer);
                    bool hasBoard = VeteranAndTacticsPatches._squadBlackboards.TryGetValue(sq.Pointer, out var board);
                    string taskStr = "none";
                    if (sq.currentTask != null && sq.currentTask.Pointer != IntPtr.Zero)
                    {
                        Vector3 td = sq.currentTask.GetTaskDestination();
                        taskStr = $"{sq.currentTask.GetType().Name}@{Vector3.Distance(sqSnap.RefPos, td):F0}m";
                    }
                    EmergentRuntimeBridge.GetSquadDirectiveForSpectator(sq, out var sqDir, out var balkReason, out _);
                    string threatStr = hasBoard && board.HasActiveThreat ? $"Thr@{Vector3.Distance(sqSnap.RefPos, board.ThreatPosition):F0}m" : "NoThr";
                    bool tickAg = hasBoard && board.IsObjectiveTickingAgainstUs(now);
                    sb.AppendLine($"  Sq#{sqId} {sqSnap.Faction} alive={sqSnap.UnitCount} ord={sq.order} def={(hasBoard && board.IsDefendingObjective)} radio={sqSnap.HasRadioOrRelay} task={taskStr} {threatStr} tickAg={tickAg} dir={sqDir}/{balkReason}");
                }
                if (AiCore.WorldSquadCount > MaxReportSquads)
                    sb.AppendLine($"  ... ({AiCore.WorldSquadCount - MaxReportSquads} more squads omitted)");
            }
            catch (Exception ex)
            {
                sb.AppendLine($"  [SquadError] {ex.Message}");
            }

            // 5. Focused Local Scene (Bots & Vehicles)
            sb.AppendLine();
            sb.AppendLine("--- Local Bots (Aimed + Closest 20 within 55m) ---");
            try
            {
                var candidates = new List<(int idx, float dist, float angleDeg)>(64);
                int aimedIdx = -1;
                float bestAimScore = 999f;
                for (int i = 0; i < AiCore.WorldSoldierCount; i++)
                {
                    ref var ws = ref AiCore.WorldSoldiers[i];
                    if (ws.Ptr == IntPtr.Zero || ws.Ref == null || ws.IsOnVehicle) continue;
                    float dist = hasRef ? Vector3.Distance(refPos, ws.Pos) : 0f;
                    float ang = 180f;
                    if (hasRef && dist > 0.25f)
                    {
                        Vector3 to = (ws.Pos + Vector3.up * 1.1f) - refPos;
                        ang = Vector3.Angle(refFwd, to);
                        if (dist <= 60f && ang <= 18f)
                        {
                            float score = ang * 3f + dist * 0.15f;
                            if (score < bestAimScore)
                            {
                                bestAimScore = score;
                                aimedIdx = i;
                            }
                        }
                    }
                    if (!hasRef || dist <= 55f)
                        candidates.Add((i, dist, ang));
                }

                candidates.Sort((a, b) => a.dist.CompareTo(b.dist));
                int emitted = 0;
                if (aimedIdx >= 0)
                {
                    AppendBotLine(sb, "AIMED ", aimedIdx, refPos, refFwd, hasRef, now);
                    emitted++;
                }
                for (int c = 0; c < candidates.Count && emitted < MaxReportBots; c++)
                {
                    if (candidates[c].idx == aimedIdx) continue;
                    AppendBotLine(sb, "      ", candidates[c].idx, refPos, refFwd, hasRef, now);
                    emitted++;
                }
                if (emitted == 0)
                    sb.AppendLine("  (none in range)");
            }
            catch (Exception ex)
            {
                sb.AppendLine($"  [BotError] {ex.Message}");
            }

            sb.AppendLine();
            sb.AppendLine("--- Local Vehicles (Closest 6 within 75m) ---");
            try
            {
                var allVeh = Vehicle.allVehicles;
                var vehCands = new List<(Vehicle v, float dist)>(16);
                if (allVeh != null)
                {
                    for (int i = 0; i < allVeh.Count; i++)
                    {
                        Vehicle v = allVeh[i];
                        if (!AiCore.IsUnityAlive(v) || !AiCore.IsUnityAlive(v.transform)) continue;
                        float d = hasRef ? Vector3.Distance(refPos, v.transform.position) : 0f;
                        if (!hasRef || d <= 75f)
                            vehCands.Add((v, d));
                    }
                }
                vehCands.Sort((a, b) => a.dist.CompareTo(b.dist));
                int vLim = Math.Min(vehCands.Count, MaxReportVehicles);
                for (int i = 0; i < vLim; i++)
                {
                    Vehicle v = vehCands[i].v;
                    string fac = VeteranAndTacticsPatches.GetVehicleCrewFaction(v) ?? string.Empty;
                    string vName = "Vehicle";
                    try { vName = v.name ?? "Vehicle"; } catch { }
                    bool active = !AiCore.IsVehicleDisabledFast(v);
                    sb.AppendLine($"  Veh '{vName}' fac={fac} dist={vehCands[i].dist:F1}m active={active}");
                }
                if (vLim == 0)
                    sb.AppendLine("  (none in range)");
            }
            catch (Exception ex)
            {
                sb.AppendLine($"  [VehError] {ex.Message}");
            }

            // 6. Heartbeat Counters
            sb.AppendLine();
            sb.AppendLine("--- Counters ---");
            sb.AppendLine(
                $"Drops:{VeteranAndTacticsPatches.SelfPreservationDrops} Peeks:{VeteranAndTacticsPatches.AutoPeeksTriggered} Flip:{VeteranAndTacticsPatches.RapidStanceReversalsCount} Int:{AiCore.GetTacticalIntensityShortLabel()} " +
                $"HvtSw:{VeteranAndTacticsPatches.InfantryHvtSwitchesCount} WkSw:{VeteranAndTacticsPatches.WitnessedKillerSwitchesCount} FtRupt:{VeteranAndTacticsPatches.FlamethrowerTankRupturesCount} UrgWake:{AiCore.TotalUrgentCqbWakes}(Sw:{AiCore.TotalCqbTargetSwitchWakes}) " +
                $"CqbNoTgt:{AiCore.TotalCqbNoTargetPairs}/{AiCore.TotalCqbClosePairs} Handles:{AiCore.ActiveSoldierHandlesCount}/{AiCore.ActiveVehicleHandlesCount} " +
                $"BotRPC:{AiCore.BotRpcBudgetGrantedCount}/{AiCore.BotRpcBudgetThrottledCount} PatchErrs:{AiCore.TotalCaughtPatchExceptions} " +
                $"Anoms[Z:{AiCore.AnomalyZombieCount} V:{AiCore.AnomalyVehicleStuckCount} P:{AiCore.AnomalyPrisonerCount} M:{AiCore.AnomalyMeleeCount} C:{AiCore.AnomalyCrewRoleCount} A:{AiCore.AnomalyArtyZoneCount}]");

            return sb.ToString();
        }

        private static void BattleTheaterSnapshotSafe(StringBuilder sb)
        {
            var t = AiCore.GetBattleTheaterSnapshot();
            string missionName = "unknown";
            try
            {
                if (MatchData.data != null && MatchData.data.loadedBattle != null)
                    missionName = MatchData.data.loadedBattle.GetBattleName() ?? "unknown";
            }
            catch { }
            sb.AppendLine($"Mission: {missionName} | Loc: {t.LocationLower} | Year: {t.Year} | Atmo: {t.Atmosphere} | Amphib: {t.IsAmphibiousBeachMap}");
            sb.AppendLine($"Factions: Inv='{t.InvadersFactionId}' Def='{t.DefendersFactionId}'");
        }

        private static void AppendBotLine(StringBuilder sb, string tag, int idx, Vector3 refPos, Vector3 refFwd, bool hasRef, float now)
        {
            ref var ws = ref AiCore.WorldSoldiers[idx];
            Soldier s = ws.Ref;
            AiCore.SoldierFastHandles h = ws.Handles;
            int id = h != null ? h.DiagId : 0;
            float dist = hasRef ? Vector3.Distance(refPos, ws.Pos) : 0f;
            float ang = hasRef && dist > 0.25f ? Vector3.Angle(refFwd, (ws.Pos + Vector3.up * 1.1f) - refPos) : 0f;
            string pers = VeteranAndTacticsPatches.GetPersonalityShortLabel(VeteranAndTacticsPatches.GetPersonality(s));
            float sup = s.GetSuppressionValue();
            bool inCov = s.IsOnCover();
            bool fort = false;
            if (inCov && h != null && h.CachedCover != null && h.CachedCover.Pointer != IntPtr.Zero &&
                VeteranAndTacticsPatches.TryGetCachedStaticCoverMeta(h.CachedCover.Pointer, out var cm))
            {
                fort = cm.IsFortifiedOrTrench;
            }
            SoldierAI ai = h != null ? h.Ai : s.aiController;
            bool moving = ai != null && ai.IsMoving();
            bool hasPath = ai != null && ai.HasPath;
            float visDist = (ai != null && AiCore.GetRawVisibleTargetPtr(ai) != IntPtr.Zero) ? ai.distFromTarget : -1f;
            float ufAge = (h != null && h.Vision.UnderFireUntil > now) ? (h.Vision.UnderFireUntil - now) : -1f;
            float lsAge = (h != null && h.Vision.LastKnownTarget.LastSeenTime > 0f) ? (now - h.Vision.LastKnownTarget.LastSeenTime) : -1f;
            float seekWait = (h != null && h.Stance.NextLocalCoverSeekTime > now) ? (h.Stance.NextLocalCoverSeekTime - now) : 0f;

            string actStr = "none";
            if (h != null && h.Emergent.HasDecision)
            {
                ref readonly var d = ref h.Emergent.CurrentDecision;
                actStr = $"{EmergentEngine.GetActionShortName(d.Step0)}->{EmergentEngine.GetActionShortName(d.Step1)}({d.Reason} h={d.HarmNow:F2}/{d.HarmProj:F2} rem={Mathf.Max(0f, d.CommitUntil - now):F1}s)";
            }

            sb.AppendLine(
                $"  {tag}#{id} {ws.Faction} d={dist:F1}m ang={ang:F0} {pers} pose={s.m_pose} bld={s.isBleeding} sup={sup:F0} cov={inCov}{(fort ? "[FORT]" : "")} " +
                $"vis={visDist:F1}m ufRem={ufAge:F1}s lsAge={lsAge:F1}s mov={moving}/path={hasPath}/seekW={seekWait:F1}s | {actStr}");
        }
    }
}
