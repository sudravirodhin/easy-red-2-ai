using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Corvostudio.Weapons;
using EasyRed2HumanAI.Logic;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Photon.Pun;
using UnityEngine;

namespace EasyRed2HumanAI
{
    public static partial class AiCore
    {
        [PersistentAcrossScenes("Process-wide string interning pool for faction names")]
        private static readonly Dictionary<string, string> _internedFactions = new Dictionary<string, string>(16, StringComparer.Ordinal);
        private static readonly Dictionary<(string, string), bool> _sameSideFactionCache = new Dictionary<(string, string), bool>(32);
        private static readonly Dictionary<(string, string), bool> _enemyFactionCache = new Dictionary<(string, string), bool>(32);
        private static float _nextLocalPlayerRadioHintTime;
        private static IntPtr _richTextEnabledObjectiveGuiPtr;
        private static float _nextRadioBannerAudioTime;
        private static float _nextNonUrgentBannerTime;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string InternFaction(string raw)
        {
            if (string.IsNullOrEmpty(raw))
                return string.Empty;
            if (_internedFactions.TryGetValue(raw, out string canonical))
                return canonical;
            _internedFactions[raw] = raw;
            return raw;
        }

        public static bool IsAsymmetricDefender(Soldier soldier)
        {
            if (soldier == null || soldier.Pointer == IntPtr.Zero)
                return false;
            return IsAsymmetricDefender(GetCachedFaction(soldier));
        }

        public static bool IsAsymmetricDefender(string faction)
        {
            if (string.IsNullOrEmpty(faction))
                return false;
            BattleData bd = BattleManager.GetCurrentBattleData();
            return bd != null &&
                   bd.invadersTickets > 0 &&
                   !bd.IsInvaderFaction(faction);
        }

        /// <summary>
        /// Returns true when <paramref name="faction"/> is null/empty or the non-combatant <c>Civilian</c> sentinel.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsNeutralFaction(string faction)
        {
            return string.IsNullOrEmpty(faction) || string.Equals(faction, "Civilian", StringComparison.OrdinalIgnoreCase);
        }

        public static bool AreSameSideFactions(string fA, string fB)
        {
            if (IsNeutralFaction(fA) || IsNeutralFaction(fB))
                return false;
            if (ReferenceEquals(fA, fB) || fA == fB)
                return true;

            var key = (fA, fB);
            if (_sameSideFactionCache.TryGetValue(key, out bool same))
                return same;

            same = ResourcesManager.IsSameFaction(fA, fB);
            if (_sameSideFactionCache.Count > 128)
                _sameSideFactionCache.Clear();
            _sameSideFactionCache[key] = same;
            _sameSideFactionCache[(fB, fA)] = same;
            return same;
        }

        public static bool AreEnemyFactions(string fA, string fB)
        {
            // Vanilla ResourcesManager.IsEnemyFaction (0x1806BE3F0) only checks "Civilian" on arg 0,
            // so IsEnemyFaction("Ussr_allies", "Civilian") returns true; short-circuit neutrals before caching.
            if (IsNeutralFaction(fA) || IsNeutralFaction(fB))
                return false;
            if (ReferenceEquals(fA, fB) || fA == fB)
                return false;

            var key = (fA, fB);
            if (_enemyFactionCache.TryGetValue(key, out bool enemy))
                return enemy;

            enemy = VehicleAndTurretPolicy.ShouldTreatFactionsAsEnemies(
                factionAIsNeutral: false,
                factionBIsNeutral: false,
                sameFaction: false,
                nativeAreEnemies: ResourcesManager.IsEnemyFaction(fA, fB));
            if (_enemyFactionCache.Count > 128)
                _enemyFactionCache.Clear();
            _enemyFactionCache[key] = enemy;
            _enemyFactionCache[(fB, fA)] = enemy;
            return enemy;
        }

        private static int _nextSoldierDiagId;
        private static int _nextSquadDiagId;
        private static readonly Dictionary<IntPtr, int> _squadDiagIds = new Dictionary<IntPtr, int>(96);
        [PersistentAcrossScenes("Process-wide formatted faction display string cache")]
        private static readonly Dictionary<string, string> _formattedFactionDisplayCache = new Dictionary<string, string>(32, StringComparer.Ordinal);
        public static string FormatFactionWithAlliance(string rawFaction)
        {
            if (string.IsNullOrWhiteSpace(rawFaction))
                return string.Empty;

            if (_formattedFactionDisplayCache.TryGetValue(rawFaction, out string cached))
                return cached;

            string trimmed = rawFaction.Trim();
            string alliance = null;
            string core = trimmed;

            if (core.EndsWith("_axis", StringComparison.OrdinalIgnoreCase))
            {
                alliance = "Axis";
                core = core.Substring(0, core.Length - 5);
            }
            else if (core.EndsWith("_allies", StringComparison.OrdinalIgnoreCase))
            {
                alliance = "Allies";
                core = core.Substring(0, core.Length - 7);
            }
            else
            {
                try
                {
                    if (AreSameSideFactions(trimmed, "Germany_axis") && !AreSameSideFactions(trimmed, "UnitedStates_allies"))
                        alliance = "Axis";
                    else if (AreSameSideFactions(trimmed, "UnitedStates_allies") && !AreSameSideFactions(trimmed, "Germany_axis"))
                        alliance = "Allies";
                }
                catch { }
            }

            string prettyNation;
            if (core.StartsWith("UnitedStates_Afrikan", StringComparison.OrdinalIgnoreCase) ||
                core.Equals("UnitedStates", StringComparison.OrdinalIgnoreCase) ||
                core.Equals("USA", StringComparison.OrdinalIgnoreCase))
            {
                prettyNation = "United States";
            }
            else if (core.StartsWith("Germany", StringComparison.OrdinalIgnoreCase))
            {
                prettyNation = "Germany";
            }
            else if (core.StartsWith("Ussr", StringComparison.OrdinalIgnoreCase) ||
                     core.Equals("SovietUnion", StringComparison.OrdinalIgnoreCase))
            {
                prettyNation = "USSR";
            }
            else if (core.StartsWith("England", StringComparison.OrdinalIgnoreCase) ||
                     core.Equals("UK", StringComparison.OrdinalIgnoreCase) ||
                     core.Equals("GreatBritain", StringComparison.OrdinalIgnoreCase) ||
                     core.Equals("Britain", StringComparison.OrdinalIgnoreCase))
            {
                prettyNation = "Britain";
            }
            else if (core.StartsWith("NewZealand", StringComparison.OrdinalIgnoreCase))
            {
                prettyNation = "New Zealand";
            }
            else if (core.StartsWith("SouthAfrica", StringComparison.OrdinalIgnoreCase))
            {
                prettyNation = "South Africa";
            }
            else
            {
                // Humanize underscores and PascalCase / camelCase for all other vanilla & Workshop nations
                var sb = new System.Text.StringBuilder(core.Length + 8);
                bool prevWasSpace = true;
                for (int i = 0; i < core.Length; i++)
                {
                    char c = core[i];
                    if (c == '_' || c == '-')
                    {
                        if (!prevWasSpace && sb.Length > 0)
                        {
                            sb.Append(' ');
                            prevWasSpace = true;
                        }
                        continue;
                    }

                    if (i > 0 &&
                        !prevWasSpace &&
                        char.IsUpper(c) &&
                        (char.IsLower(core[i - 1]) || (i + 1 < core.Length && char.IsLower(core[i + 1]))))
                    {
                        sb.Append(' ');
                        prevWasSpace = true;
                    }

                    sb.Append(prevWasSpace ? char.ToUpperInvariant(c) : c);
                    prevWasSpace = (c == ' ');
                }
                prettyNation = sb.ToString().Trim();
            }

            if (string.IsNullOrEmpty(prettyNation))
                prettyNation = trimmed;

            string result = !string.IsNullOrEmpty(alliance)
                ? $"{prettyNation} ({alliance})"
                : prettyNation;

            if (_formattedFactionDisplayCache.Count > 64)
                _formattedFactionDisplayCache.Clear();
            _formattedFactionDisplayCache[rawFaction] = result;
            return result;
        }

        public static int GetSquadDiagId(IntPtr sqPtr)
        {
            if (sqPtr == IntPtr.Zero)
                return 0;
            if (_squadDiagIds.TryGetValue(sqPtr, out int id))
                return id;
            if (_squadDiagIds.Count > 512)
                _squadDiagIds.Clear();
            id = ++_nextSquadDiagId;
            _squadDiagIds[sqPtr] = id;
            return id;
        }

        private static readonly List<MissionObjective> _reusableFallbackObjectives = new List<MissionObjective>(12);

        public static bool TryFindFallbackObjectiveOrFriendlyPos(string faction, Vector3 fromPos, out Vector3 fallbackPos)
        {
            fallbackPos = Vector3.zero;
            float bestDistSq = float.MaxValue;
            bool found = false;

            try
            {
                BattleManager bm = BattleManager.instance;
                BattlePhase phase = (bm != null && bm.phases != null && bm.currentPhaseNum >= 0 && bm.currentPhaseNum < bm.phases.Length)
                    ? bm.phases[bm.currentPhaseNum]
                    : null;
                if (phase != null)
                {
                    CollectActiveMissionObjectives(phase, _reusableFallbackObjectives);
                    for (int i = 0; i < _reusableFallbackObjectives.Count; i++)
                    {
                        MissionObjective obj = _reusableFallbackObjectives[i];
                        if (obj == null || obj.transform == null)
                            continue;
                        Vector3 oPos = obj.transform.position;
                        float dSq = (oPos - fromPos).sqrMagnitude;
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            fallbackPos = oPos;
                            found = true;
                        }
                    }
                    _reusableFallbackObjectives.Clear();
                }

                if (!found && !string.IsNullOrEmpty(faction))
                {
                    EnsureWorldSnapshot();
                    for (int s = 0; s < WorldSquadCount; s++)
                    {
                        ref SquadSnapshot sqSnap = ref WorldSquads[s];
                        if (!sqSnap.LeaderIsAlive || sqSnap.RefOnPlane || sqSnap.IsPlayerInSquad || !AreSameSideFactions(faction, sqSnap.Faction))
                            continue;
                        float dSq = (sqSnap.RefPos - fromPos).sqrMagnitude;
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            fallbackPos = sqSnap.RefPos;
                            found = true;
                        }
                    }
                }
            }
            catch { }
            return found;
        }

        [PersistentAcrossScenes("Process-wide formatted vehicle display name cache")]
        private static readonly Dictionary<string, string> _vehicleShortNameCache = new Dictionary<string, string>(64, StringComparer.Ordinal);
        private static void EnsureObjectiveGuiRichTextEnabled()
        {
            try
            {
                PlayerGUI pGui = PlayerGUI.instance;
                if (pGui == null || pGui.Pointer == IntPtr.Zero)
                    return;

                RectTransform objGui = pGui.objectiveGUI;
                if (objGui == null || objGui.Pointer == IntPtr.Zero || objGui.Pointer == _richTextEnabledObjectiveGuiPtr)
                    return;

                _richTextEnabledObjectiveGuiPtr = objGui.Pointer;
                if (ModCompat.HasModernUiOverhaul)
                {
                    Vector2 ap = objGui.anchoredPosition;
                    objGui.anchoredPosition = new Vector2(ap.x, ap.y - 110f);
                }
                int childCount = objGui.childCount;
                for (int i = 0; i < childCount; i++)
                {
                    Transform ch = objGui.GetChild(i);
                    if (ch == null)
                        continue;
                    UnityEngine.UI.Text txt = ch.GetComponent<UnityEngine.UI.Text>();
                    if (txt != null)
                        txt.supportRichText = true;
                }
            }
            catch { }
        }

        private static void TryPlaySubtleRadioClick()
        {
            float now = FastUnscaledTime;
            if (now < _nextRadioBannerAudioTime)
                return;

            _nextRadioBannerAudioTime = now + 1.8f;
            try
            {
                SoundManager.ClickSound();
            }
            catch { }
        }

        /// <summary>
        /// Routes local HQ/squad order notifications to ER2's native center banner with bold semantic rich-text
        /// color coding on the large headline, subtle top context kicker, radio click cue, and 3-tier spam filtering.
        /// </summary>
        public static void ShowPlayerOrderOrRadioNotification(string message, bool isUrgentDanger = false, bool bypassSpamFilter = false)
        {
            if (string.IsNullOrEmpty(message))
                return;

            RadioBannerPolicy.FormatBanner(
                message,
                isUrgentDanger,
                out string coloredKicker,
                out string coloredHeadline,
                out string plainHeadline,
                out _,
                out RadioBannerImportance importance);

            if (!bypassSpamFilter)
            {
                int mode = VisionConfig.OrderNotificationMode != null
                    ? Mathf.Clamp(VisionConfig.OrderNotificationMode.Value, 0, 2)
                    : 0;
                if (!isUrgentDanger && !RadioBannerPolicy.ShouldShowBanner(importance, mode))
                    return;

                if (!isUrgentDanger && importance < RadioBannerImportance.Urgent)
                {
                    float now = FastUnscaledTime;
                    float minGap = mode == 2 ? 3.0f : 6.0f;
                    if (now < _nextNonUrgentBannerTime)
                        return;
                    try
                    {
                        var q = PlayerGUI._pobj_queue;
                        if (q != null && q.Count >= 1)
                            return;
                    }
                    catch { }
                    _nextNonUrgentBannerTime = now + minGap;
                }
            }

            TryPlaySubtleRadioClick();

            try
            {
                if (PlayerGUI.instance != null && PlayerGUI.instance.Pointer != IntPtr.Zero)
                {
                    EnsureObjectiveGuiRichTextEnabled();
                    PlayerGUI.ShowObjectiveToPlayer(coloredKicker, coloredHeadline, isUrgentDanger || bypassSpamFilter);
                    return;
                }
            }
            catch { }

            try { PlayerController.HintToPlayer(plainHeadline, isUrgentDanger || bypassSpamFilter); } catch { }
        }

        public static void TryShowLocalPlayerRadioHint(
            Squad targetSquad,
            string message,
            bool requireLeader = false,
            float minInterval = 14.0f,
            bool notifyRemoteVanillaSquadmates = true,
            bool bypassCooldown = false)
        {
            if (string.IsNullOrEmpty(message))
                return;

            float now = Time.time;
            if ((bypassCooldown || now >= _nextLocalPlayerRadioHintTime) &&
                IsLocalPlayerInSquad(targetSquad, out bool isLeader) &&
                (!requireLeader || isLeader))
            {
                _nextLocalPlayerRadioHintTime = bypassCooldown
                    ? Mathf.Max(_nextLocalPlayerRadioHintTime, now + minInterval)
                    : (now + minInterval);
                ShowPlayerOrderOrRadioNotification(message, isUrgentDanger: false);
            }

            if (!notifyRemoteVanillaSquadmates ||
                !IsInMultiplayerRoom() ||
                !IsMasterClient() ||
                targetSquad == null ||
                targetSquad.Pointer == IntPtr.Zero ||
                !targetSquad.IsPlayerInSquad())
            {
                return;
            }

            try
            {
                var units = targetSquad.units;
                if (units == null)
                    return;

                Soldier sqLeader = targetSquad.Leader;
                IntPtr leaderPtr = sqLeader != null ? sqLeader.Pointer : IntPtr.Zero;
                _reusableNotifiedActors.Clear();

                int count = units.Count;
                for (int i = 0; i < count; i++)
                {
                    Soldier u = units[i];
                    if (u == null || !u.IsAlive || !IsAnyHumanPlayerSoldier(u))
                        continue;
                    if (requireLeader && u.Pointer != leaderPtr)
                        continue;

                    SyncSoldier syncher = u.soldierSyncher;
                    if (syncher == null || syncher.OwnSyncher)
                        continue;

                    Photon.Realtime.Player remotePlayer = syncher.Controller ?? syncher.Owner;
                    if (remotePlayer == null || remotePlayer.IsLocal || IsPhotonPlayerConfirmedModded(remotePlayer))
                        continue;

                    if (_reusableNotifiedActors.Add(remotePlayer.ActorNumber))
                    {
                        SendTargetedVanillaChatMessage(remotePlayer, message, minInterval);
                    }
                }
                _reusableNotifiedActors.Clear();
            }
            catch { }
        }

        private static readonly string[] WwiiPhoneticAlphabet =
        {
            "Able", "Baker", "Charlie", "Dog", "Easy", "Fox", "George", "How", "Item",
            "Jig", "King", "Love", "Mike", "Nan", "Oboe", "Peter", "Queen", "Roger",
            "Sugar", "Tare", "Uncle", "Victor", "William", "X-Ray", "Yoke", "Zebra"
        };

        /// <summary>
        /// Formats single-letter ER2 squad codes (<c>"A"</c>..<c>"Z"</c>) as authentic WWII Phonetic
        /// callsigns (<c>"Able Squad"</c>, <c>"Baker Squad"</c>, <c>"Easy Squad"</c>) so radio calls
        /// never collide mentally with Objective letters (<c>Point A-E</c>) or keybinds (<c>[E]</c>).
        /// </summary>
        // External compat: reflected by ER2.ReduxMinimap >= 0.6.9 (do not rename or alter signature).
        public static string FormatSquadPhoneticCallsign(Squad sq)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero)
                return "Allied Squad";

            string raw = null;
            try { raw = sq.squadName; } catch { }
            if (string.IsNullOrWhiteSpace(raw))
                return "Allied Squad";

            string trimmed = raw.Trim();
            if (trimmed.Length == 1)
            {
                char ch = char.ToUpperInvariant(trimmed[0]);
                if (ch >= 'A' && ch <= 'Z')
                    return $"{WwiiPhoneticAlphabet[ch - 'A']} Squad";
            }
            else if (trimmed.Length == 2 && char.IsLetter(trimmed[0]) && char.IsDigit(trimmed[1]))
            {
                char ch = char.ToUpperInvariant(trimmed[0]);
                if (ch >= 'A' && ch <= 'Z')
                    return $"{WwiiPhoneticAlphabet[ch - 'A']}-{trimmed[1]} Squad";
            }

            if (trimmed.IndexOf("Squad", StringComparison.OrdinalIgnoreCase) >= 0)
                return trimmed;

            return $"Squad {trimmed}";
        }

        public static string GetSoldierClassLabel(Soldier s)
        {
            if (s == null || s.Pointer == IntPtr.Zero)
                return "Soldier";

            try
            {
                if (s.IsAmmoBoxCarrier() &&
                    !s.hasMg &&
                    !s.IsSquadLeader() &&
                    !s.IsRadioman() &&
                    !s.hasSyringe &&
                    !s.isAtUnit &&
                    !s.isSapper &&
                    !s.isMarksMan)
                {
                    return "Ammo Carrier";
                }
            }
            catch { }

            string raw = null;
            try { raw = s.GetClassName(); } catch { }
            if (!string.IsNullOrWhiteSpace(raw) &&
                !raw.StartsWith("Missing", StringComparison.OrdinalIgnoreCase) &&
                !raw.StartsWith("loadout_", StringComparison.OrdinalIgnoreCase))
            {
                string trimmed = raw.Trim();
                return trimmed.Length > 24 ? trimmed.Substring(0, 24) : trimmed;
            }

            try
            {
                if (s.IsSquadLeader()) return "Squad Leader";
                if (s.IsRadioman()) return "Radioman";
                if (s.hasSyringe || s.IsMedic()) return "Medic";
                if (s.isAtUnit) return "Anti-Tank";
                if (s.hasGrenadeLauncher) return "Grenadier";
                if (s.isSapper) return "Sapper";
                if (s.isMarksMan) return "Marksman";
                if (s.hasMg) return "Machine Gunner";
                if (s.IsAmmoBoxCarrier()) return "Ammo Carrier";
            }
            catch { }

            return "Rifleman";
        }

        public static string GetVehicleDisplayNameShort(Vehicle veh)
        {
            if (veh == null || veh.Pointer == IntPtr.Zero)
                return "Allied Armor";

            string nid = null;
            try { nid = veh.name_id; } catch { }
            if (!string.IsNullOrWhiteSpace(nid) && _vehicleShortNameCache.TryGetValue(nid, out string cached))
                return cached;

            string resolved = null;
            if (!string.IsNullOrWhiteSpace(nid))
            {
                try
                {
                    string loc = Language.GetText(nid);
                    if (!string.IsNullOrWhiteSpace(loc) && !loc.StartsWith("Missing", StringComparison.OrdinalIgnoreCase))
                        resolved = loc.Trim();
                }
                catch { }
            }

            if (string.IsNullOrWhiteSpace(resolved))
            {
                try
                {
                    string rawName = veh.name;
                    if (!string.IsNullOrWhiteSpace(rawName))
                        resolved = rawName.Replace("(Clone)", "").Replace('_', ' ').Trim();
                }
                catch { }
            }

            if (string.IsNullOrWhiteSpace(resolved))
                resolved = "Allied Armor";

            if (!string.IsNullOrWhiteSpace(nid))
            {
                if (_vehicleShortNameCache.Count > 96)
                    _vehicleShortNameCache.Clear();
                _vehicleShortNameCache[nid] = resolved;
            }
            return resolved;
        }

        public static string FormatVehicleSupportCallsign(Vehicle veh, Squad crewSq, Vector3? listenerPos = null)
        {
            string vehName = GetVehicleDisplayNameShort(veh);
            string sqCall = crewSq != null && crewSq.Pointer != IntPtr.Zero ? FormatSquadPhoneticCallsign(crewSq) : null;
            string bearing = null;
            if (listenerPos.HasValue && veh != null && veh.Pointer != IntPtr.Zero)
            {
                try
                {
                    Transform tr = veh.transform;
                    if (tr != null)
                        bearing = FormatRelativeBearingAndDistance(listenerPos.Value, tr.position);
                }
                catch { }
            }

            if (!string.IsNullOrEmpty(sqCall) && !string.IsNullOrEmpty(bearing))
                return $"{vehName} ({sqCall}, {bearing})";
            if (!string.IsNullOrEmpty(bearing))
                return $"{vehName} ({bearing})";
            if (!string.IsNullOrEmpty(sqCall))
                return $"{vehName} ({sqCall})";
            return vehName;
        }

        public static string FormatInfantrySupportCallsign(Squad sq, Vector3? listenerPos = null)
        {
            string sqCall = FormatSquadPhoneticCallsign(sq);
            if (listenerPos.HasValue && sq != null && sq.Pointer != IntPtr.Zero)
            {
                try
                {
                    Soldier leader = sq.Leader;
                    if (leader != null && leader.transform != null)
                        return $"{sqCall} ({FormatRelativeBearingAndDistance(listenerPos.Value, leader.transform.position)})";
                }
                catch { }
            }
            return sqCall;
        }

        // =====================================================================
        // Global 0.45s Cached DayNightCycle Darkness / Rain Snapshot & Match Theater
        // =====================================================================
        private static float _nextNightSnapshotTime;
        public static float NightDarkness01 { get; private set; }
        public static float VanillaNightFactor { get; private set; } = 1.0f;
        public static float NightLightSliderMultiplier { get; private set; } = 1.0f;
        public static float NightSilentSightFloorMult { get; private set; } = 0.30f;
        public static float RainIntensity01 { get; private set; }
        public static bool IsHeavyFogActive { get; private set; }

        public static bool IsLowVisibilityForStealth()
        {
            return (IsHotEnabled(HotFlag.EnableRealisticNightDarkness) && NightDarkness01 >= 0.35f) || IsHeavyFogActive;
        }

        public static void UpdateNightVisionSnapshotIfDue()
        {
            float now = FastUnscaledTime;
            if (now < _nextNightSnapshotTime)
                return;

            _nextNightSnapshotTime = now + 0.45f;
            try
            {
                bool fogOn = RenderSettings.fog;
                IsHeavyFogActive = fogOn &&
                                   ((RenderSettings.fogMode == FogMode.Linear && RenderSettings.fogEndDistance > 0.1f && RenderSettings.fogEndDistance <= 140.0f) ||
                                    (RenderSettings.fogMode != FogMode.Linear && RenderSettings.fogDensity >= 0.008f));

                var dnc = Corvostudio.SuperDayNightCycle.DayNightCycle.instance;
                if (!IsUnityAlive(dnc))
                {
                    NightDarkness01 = 0f;
                    VanillaNightFactor = 1.0f;
                    NightLightSliderMultiplier = 1.0f;
                    NightSilentSightFloorMult = 0.30f;
                    RainIntensity01 = 0f;
                    return;
                }

                float rain = Clamp01(Corvostudio.SuperDayNightCycle.DayNightCycle.currentRainIntensity);
                if (rain < 0.01f && Corvostudio.SuperDayNightCycle.DayNightCycle.lastSetWeather == WeatherType.Raining)
                    rain = 1.0f;
                RainIntensity01 = rain;

                float nv = Clamp(Corvostudio.SuperDayNightCycle.DayNightCycle.NightVisionMultiplier, 0.10f, 1.0f);
                VanillaNightFactor = 0.20f + 0.80f * nv;

                float sliderMult = dnc.nightIntensityMultiplier;
                if (sliderMult <= 0.01f)
                {
                    MatchDifficultySettings diff = MatchData.Difficulty;
                    sliderMult = diff != null && diff.nighLightMultiplier > 0.01f ? diff.nighLightMultiplier : 1.0f;
                }
                sliderMult = Clamp(sliderMult, 0.35f, 2.0f);
                NightLightSliderMultiplier = sliderMult;

                float dayCurve = !ReferenceEquals(dnc.dayNightPower, null)
                    ? Clamp01(dnc.DayMultiplier)
                    : Clamp01(dnc.DayLinearValue);

                VisionAcousticsPolicy.ComputeNightDarknessAndSightFloor(
                    dayCurve,
                    nv,
                    dnc.cloudsAmount,
                    Corvostudio.SuperDayNightCycle.DayNightCycle.lightningStrength,
                    sliderMult,
                    out float darkness,
                    out float silentFloorMult);

                NightDarkness01 = darkness;
                NightSilentSightFloorMult = silentFloorMult;
            }
            catch
            {
                NightDarkness01 = 0f;
                VanillaNightFactor = 1.0f;
                NightLightSliderMultiplier = 1.0f;
                NightSilentSightFloorMult = 0.30f;
                RainIntensity01 = 0f;
                IsHeavyFogActive = false;
            }
        }

        public struct BattleTheaterSnapshot
        {
            public IntPtr BattleDataPtr;
            public Gamemap Map;
            public int Year;
            public string InvadersFactionId;
            public string DefendersFactionId;
            public string InvadersBattalionLower;
            public string DefendersBattalionLower;
            public string LocationLower;
            public bool IsNightStart;
            public BattleAtmosphereArchetype Atmosphere;
            public bool IsAmphibiousBeachMap;
            public bool IsOpenDesertOrSteppeMap;
            public bool IsDenseUrbanMap;
            public bool IsJungleOrAtollMap;

            public string GetBattalionLowerForFaction(string faction)
            {
                if (string.IsNullOrEmpty(faction))
                    return string.Empty;
                if (!string.IsNullOrEmpty(InvadersFactionId) && AreSameSideFactions(faction, InvadersFactionId))
                    return InvadersBattalionLower ?? string.Empty;
                if (!string.IsNullOrEmpty(DefendersFactionId) && AreSameSideFactions(faction, DefendersFactionId))
                    return DefendersBattalionLower ?? string.Empty;
                return string.Empty;
            }
        }

        private static BattleTheaterSnapshot _cachedTheaterSnapshot;
        public static int BattleTheaterGeneration { get; private set; } = 1;

        public static MissionAiOverrides ActiveMissionOverrides { get; private set; } = MissionAiOverrides.Default;
        private static bool _missionOverridesExampleChecked;

        private static string SanitizeOverrideFileStem(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return string.Empty;
            char[] invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(raw.Length);
            string trimmed = raw.Trim();
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                bool bad = false;
                for (int k = 0; k < invalid.Length; k++)
                {
                    if (c == invalid[k]) { bad = true; break; }
                }
                sb.Append(bad ? '_' : c);
            }
            return sb.ToString();
        }

        private static MissionAiOverrides LoadActiveMissionOverridesForBattle(BattleData bd)
        {
            MissionAiOverrides ov = MissionAiOverrides.Default;
            try
            {
                string missionsDir = Path.Combine(BepInEx.Paths.ConfigPath, "BattleHardened_Missions");
                if (!_missionOverridesExampleChecked)
                {
                    _missionOverridesExampleChecked = true;
                    try
                    {
                        Directory.CreateDirectory(missionsDir);
                        string examplePath = Path.Combine(missionsDir, "_EXAMPLE.json");
                        if (!File.Exists(examplePath))
                        {
                            File.WriteAllText(examplePath,
                                "{\n" +
                                "  \"_comment\": \"Copy to <battle_id>.json (or place battle_hardened.json in your mission folder). Values shown are defaults.\",\n" +
                                "  \"atmosphere\": \"\",\n" +
                                "  \"noRadiomanHqFallback\": true,\n" +
                                "  \"allowRadioCommandNet\": true,\n" +
                                "  \"defenderFrontlineBias\": 1.0,\n" +
                                "  \"defenderCounterPush\": true,\n" +
                                "  \"invaderObjectiveGuardRatio\": -1.0,\n" +
                                "  \"invaderCounterFlank\": true,\n" +
                                "  \"flankRatio\": 1.0,\n" +
                                "  \"aggression\": 1.0,\n" +
                                "  \"coverDiscipline\": 1.0,\n" +
                                "  \"tankStandoffMeters\": 0.0,\n" +
                                "  \"artilleryStandoffMeters\": 0.0\n" +
                                "}\n",
                                new UTF8Encoding(false));
                        }
                    }
                    catch { }
                }

                string folderPath = bd != null ? bd.battle_folder : null;
                if (!string.IsNullOrEmpty(folderPath))
                {
                    string localMissionJson = Path.Combine(folderPath, "battle_hardened.json");
                    if (File.Exists(localMissionJson))
                    {
                        MissionAiOverrides parsedLocal = CommandAndHqPolicy.ParseMissionOverridesJson(File.ReadAllText(localMissionJson), ov);
                        if (parsedLocal.HasOverride)
                        {
                            parsedLocal.SourcePath = localMissionJson;
                            ov = parsedLocal;
                        }
                    }
                }

                if (bd != null && Directory.Exists(missionsDir))
                {
                    string[] stems =
                    {
                        SanitizeOverrideFileStem(bd.battle_id),
                        SanitizeOverrideFileStem(bd.location_name),
                        SanitizeOverrideFileStem(bd.map.ToString())
                    };
                    for (int s = stems.Length - 1; s >= 0; s--)
                    {
                        string stem = stems[s];
                        if (string.IsNullOrEmpty(stem) || string.Equals(stem, "_EXAMPLE", StringComparison.OrdinalIgnoreCase))
                            continue;
                        string cfgPath = Path.Combine(missionsDir, stem + ".json");
                        if (!File.Exists(cfgPath))
                            continue;
                        MissionAiOverrides parsedCfg = CommandAndHqPolicy.ParseMissionOverridesJson(File.ReadAllText(cfgPath), ov);
                        if (parsedCfg.HasOverride)
                        {
                            parsedCfg.SourcePath = cfgPath;
                            ov = parsedCfg;
                        }
                    }
                }

                if (ov.HasOverride && Plugin.Log != null)
                {
                    Plugin.Log.LogInfo(
                        $"[MissionOverride] Loaded '{ov.SourcePath}' | Atmo={(ov.HasAtmosphereOverride ? ov.AtmosphereOverride.ToString() : "auto")} | " +
                        $"DefFrontBias={ov.DefenderFrontlineBias:F2} CounterPush={ov.DefenderCounterPush} InvGuard={ov.InvaderObjectiveGuardRatio:F2} " +
                        $"InvCounterFlank={ov.InvaderCounterFlank} Flank={ov.FlankRatio:F2} Aggr={ov.Aggression:F2} CovDisc={ov.CoverDiscipline:F2} " +
                        $"NoRadHQ={ov.NoRadiomanHqFallback}");
                }
            }
            catch { }

            return ov;
        }

        public static BattleTheaterSnapshot GetBattleTheaterSnapshot()
        {
            try
            {
                BattleData bd = BattleManager.GetCurrentBattleData();
                IntPtr bdPtr = (bd != null && bd.Pointer != IntPtr.Zero) ? bd.Pointer : IntPtr.Zero;
                if (bdPtr == _cachedTheaterSnapshot.BattleDataPtr)
                    return _cachedTheaterSnapshot;

                if (bdPtr == IntPtr.Zero)
                {
                    _cachedTheaterSnapshot = default;
                    ActiveMissionOverrides = MissionAiOverrides.Default;
                    BattleTheaterGeneration++;
                    return _cachedTheaterSnapshot;
                }

                MissionAiOverrides loadedOverrides = LoadActiveMissionOverridesForBattle(bd);
                ActiveMissionOverrides = loadedOverrides;

                Gamemap map = bd.map;
                int year = bd.year;
                string invFac = InternFaction(bd.invadersFaction_id ?? string.Empty);
                string defFac = InternFaction(bd.defendersFaction_id ?? string.Empty);
                string invBat = ((bd.invadersBatalion_id ?? string.Empty) + " " + (bd.invadersBatalion ?? string.Empty)).Trim().ToLowerInvariant();
                string defBat = ((bd.defendersBatalion_id ?? string.Empty) + " " + (bd.defendersBatalion ?? string.Empty)).Trim().ToLowerInvariant();
                string locDisplay = string.Empty;
                try { locDisplay = bd.GetLocationName() ?? string.Empty; } catch { }
                string safeSaveId = string.Empty;
                try { safeSaveId = bd.SaveDataId ?? string.Empty; } catch { }
                string safeFolder = string.Empty;
                try
                {
                    string rawFolder = bd.battle_folder ?? string.Empty;
                    if (!string.IsNullOrEmpty(rawFolder))
                        safeFolder = Path.GetFileName(rawFolder.TrimEnd('\\', '/')) ?? string.Empty;
                }
                catch { }
                string battleIdLower = ((bd.battle_id ?? string.Empty) + " " + safeSaveId + " " + safeFolder).Trim().ToLowerInvariant();
                string locLower = (locDisplay + " " + (bd.location_name ?? string.Empty) + " " + (bd.location_name_id ?? string.Empty) + " " + battleIdLower).Trim().ToLowerInvariant();
                string mapLower = map.ToString().ToLowerInvariant();
                bool isNightStart = bd.TimeHH >= 20 || bd.TimeHH <= 5;

                bool isIwoJima = mapLower.Contains("iwo") ||
                                 locLower.Contains("iwo") ||
                                 locLower.Contains("suribachi") ||
                                 locLower.Contains("motoyama") ||
                                 locLower.Contains("blackest sands") ||
                                 locLower.Contains("hill 362");
                bool isIwoBeach = isIwoJima &&
                                  (locLower.Contains("blackest sands") ||
                                   locLower.Contains("beach") ||
                                   locLower.Contains("landing"));

                bool isBeach = map == Gamemap.Normandy ||
                               map == Gamemap.Kwajalein ||
                               map == Gamemap.RoiNamur ||
                               map == Gamemap.Makin ||
                               map == Gamemap.Anzio ||
                               map == Gamemap.Kos ||
                               isIwoBeach;

                bool isDesert = map == Gamemap.TunisiaNorth ||
                                map == Gamemap.TunisiaSouth ||
                                map == Gamemap.Balaton ||
                                mapLower.Contains("nomonhan") ||
                                mapLower.Contains("khalkhin") ||
                                mapLower.Contains("aberdeen");

                bool isUrban = map == Gamemap.Stalingrad ||
                               map == Gamemap.Shanghai ||
                               map == Gamemap.Nanking ||
                               map == Gamemap.Budapest ||
                               map == Gamemap.Cassino;

                bool isJungleAtoll = map == Gamemap.Kwajalein ||
                                     map == Gamemap.RoiNamur ||
                                     map == Gamemap.Makin;

                bool isSteepRidge = map == Gamemap.Cassino ||
                                    locLower.Contains("ridge") ||
                                    locLower.Contains("summit") ||
                                    locLower.Contains("hill") ||
                                    locLower.Contains("takrouna") ||
                                    locLower.Contains("snakeshead") ||
                                    (isIwoJima && !isIwoBeach &&
                                     (locLower.Contains("suribachi") ||
                                      locLower.Contains("362") ||
                                      locLower.Contains("hills") ||
                                      locLower.Contains("quarry")));

                BattleAtmosphereArchetype atmosphere = CommandAndHqPolicy.ResolveBattleAtmosphere(
                    mapLower,
                    locLower,
                    invFac,
                    defFac,
                    invBat,
                    defBat,
                    year,
                    isNightStart,
                    isBeach,
                    isUrban,
                    isJungleAtoll,
                    isSteepRidge);
                if (loadedOverrides.HasOverride && loadedOverrides.HasAtmosphereOverride)
                    atmosphere = loadedOverrides.AtmosphereOverride;

                _cachedTheaterSnapshot = new BattleTheaterSnapshot
                {
                    BattleDataPtr = bdPtr,
                    Map = map,
                    Year = year,
                    InvadersFactionId = invFac,
                    DefendersFactionId = defFac,
                    InvadersBattalionLower = invBat,
                    DefendersBattalionLower = defBat,
                    LocationLower = locLower,
                    IsNightStart = isNightStart,
                    Atmosphere = atmosphere,
                    IsAmphibiousBeachMap = isBeach,
                    IsOpenDesertOrSteppeMap = isDesert,
                    IsDenseUrbanMap = isUrban,
                    IsJungleOrAtollMap = isJungleAtoll
                };
                BattleTheaterGeneration++;
            }
            catch { }

            return _cachedTheaterSnapshot;
        }

        private static readonly string[] CompassPoints8 = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };

        /// <summary>
        /// Formats a relative tactical distance (rounded to 5m) and 8-wind compass bearing
        /// so player-facing radio messages never display raw <c>(x, z)</c> world coordinates.
        /// </summary>
        public static string FormatRelativeBearingAndDistance(Vector3 fromPos, Vector3 targetPos)
        {
            float dx = targetPos.x - fromPos.x;
            float dz = targetPos.z - fromPos.z;
            float dist = Mathf.Sqrt(dx * dx + dz * dz);
            int roundedDist = dist < 5f ? 5 : Mathf.RoundToInt(dist / 5f) * 5;
            if (dist <= 0.1f)
                return $"{roundedDist}m";

            float deg = Mathf.Atan2(dx, dz) * Mathf.Rad2Deg;
            if (deg < 0f)
                deg += 360f;
            int idx = Mathf.RoundToInt(deg / 45f) & 7;
            return $"{roundedDist}m {CompassPoints8[idx]}";
        }

        /// <summary>
        /// Resolves a vanilla-style objective label matching <c>ObjectiveGUI.RefreshLetterOrIcon</c>
        /// (<c>Point A</c>, <c>Point B</c>, etc. over <c>BattleManager.ActiveObjectives(true)</c> order)
        /// combined with <see cref="MissionObjective.GetDisplayName"/> when set.
        /// </summary>
        public static string GetVanillaObjectiveDisplayName(MissionObjective obj, Vector3? listenerPos, out string shortLetter)
        {
            shortLetter = string.Empty;
            if (obj == null || obj.Pointer == IntPtr.Zero)
                return "Objective";

            IntPtr targetPtr = obj.Pointer;
            int objIndex = -1;
            try
            {
                int runningIdx = 0;
                BattlePhase phase = TryGetCurrentBattlePhase(BattleManager.instance);
                MissionObjective[] phaseObjs = phase != null ? phase.objectives : null;
                if (phaseObjs != null)
                {
                    for (int i = 0; i < phaseObjs.Length; i++)
                    {
                        MissionObjective cand = phaseObjs[i];
                        if (cand == null || cand.Pointer == IntPtr.Zero)
                            continue;
                        if (cand.Pointer == targetPtr)
                        {
                            objIndex = runningIdx;
                            break;
                        }
                        runningIdx++;
                    }
                }

                if (objIndex < 0)
                {
                    var scriptedList = MissionObjectiveScripted.scriptedMissionObjectives;
                    if (scriptedList != null)
                    {
                        int sCount = scriptedList.Count;
                        for (int i = 0; i < sCount; i++)
                        {
                            MissionObjectiveScripted cand = scriptedList[i];
                            if (cand == null || cand.Pointer == IntPtr.Zero)
                                continue;
                            if (cand.Pointer == targetPtr)
                            {
                                objIndex = runningIdx;
                                break;
                            }
                            runningIdx++;
                        }
                    }
                }
            }
            catch { }

            if (objIndex >= 0 && objIndex < 26)
                shortLetter = $"Point {(char)('A' + objIndex)}";
            else if (objIndex >= 26)
                shortLetter = $"Point #{objIndex + 1}";

            string displayName = string.Empty;
            try { displayName = obj.GetDisplayName(); } catch { }
            if (!string.IsNullOrEmpty(displayName))
                displayName = displayName.Trim();

            if (!string.IsNullOrEmpty(shortLetter))
            {
                if (string.IsNullOrEmpty(displayName))
                    return shortLetter;

                string letterOnly = objIndex < 26 ? ((char)('A' + objIndex)).ToString() : string.Empty;
                if (string.Equals(displayName, shortLetter, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrEmpty(letterOnly) && string.Equals(displayName, letterOnly, StringComparison.OrdinalIgnoreCase)))
                {
                    return shortLetter;
                }

                return $"{shortLetter} ({displayName})";
            }

            if (!string.IsNullOrEmpty(displayName))
                return displayName;

            if (listenerPos.HasValue)
            {
                try { return FormatRelativeBearingAndDistance(listenerPos.Value, obj.GetTaskPosition()); }
                catch { }
            }

            return "Assigned Objective";
        }

        public static string GetVanillaObjectiveDisplayName(MissionObjective obj, Vector3? listenerPos = null)
        {
            return GetVanillaObjectiveDisplayName(obj, listenerPos, out _);
        }

    }
}
