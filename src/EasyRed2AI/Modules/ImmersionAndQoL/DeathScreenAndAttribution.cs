using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;
using UnityEngine.UI;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    public static partial class VeteranAndTacticsPatches
    {
        internal struct DamageAttribution
        {
            public bool IsFriendlyFire;
            public bool IsSelfInflicted;
            public string WeaponOrSource;
            public string HitDetail;
            public int DistanceMeters;
            public float Timestamp;
            public bool CausedBleeding;
            public bool WasIncapacitated;
            public bool IsFallbackGuess;
        }

        private const byte DeathAttributionPhotonEventCode = CoopProtocol.DeathAttributionEventCode;
        private static readonly Dictionary<IntPtr, DamageAttribution> _lastDamageByVictim = new Dictionary<IntPtr, DamageAttribution>(32);
        private static readonly Dictionary<int, DamageAttribution> _pendingRemoteDeathByViewId = new Dictionary<int, DamageAttribution>(16);
        private static readonly Dictionary<IntPtr, float> _lastRemoteAttrSendTimeByPtr = new Dictionary<IntPtr, float>(16);
        private static readonly List<IntPtr> _reusableExpiredAttrKeys = new List<IntPtr>(32);
        private static readonly List<int> _reusableExpiredViewIds = new List<int>(16);

        internal static void PruneExpiredDamageAttributions(float now, bool forceClear = false)
        {
            if (forceClear)
            {
                _lastDamageByVictim.Clear();
                _pendingRemoteDeathByViewId.Clear();
                _lastRemoteAttrSendTimeByPtr.Clear();
                _reusableExpiredAttrKeys.Clear();
                _reusableExpiredViewIds.Clear();
                if (_expPreStateTop > 0)
                    Array.Clear(_expPreStates, 0, _expPreStateTop);
                _expPreStateTop = 0;
                if (_armorCrewPreStateTop > 0)
                    Array.Clear(_armorCrewPreStates, 0, _armorCrewPreStateTop);
                _armorCrewPreStateTop = 0;
                _lastRemoteVisualHitOnLocalPlayer = default;
                _activeRpcSender = null;
                _deathPanelVictimViewId = 0;
                _deathPanelVictimRef = null;
                _deathPanelBaseYearLine = null;
                _deathPanelVanillaReason = null;
                _deathPanelCanUpgradeWithFallback = false;
                return;
            }

            if (_lastDamageByVictim.Count > 0)
            {
                _reusableExpiredAttrKeys.Clear();
                foreach (var kv in _lastDamageByVictim)
                {
                    if (now - kv.Value.Timestamp > 90.0f || now < kv.Value.Timestamp)
                        _reusableExpiredAttrKeys.Add(kv.Key);
                }

                for (int i = 0; i < _reusableExpiredAttrKeys.Count; i++)
                {
                    IntPtr expPtr = _reusableExpiredAttrKeys[i];
                    _lastDamageByVictim.Remove(expPtr);
                    _lastRemoteAttrSendTimeByPtr.Remove(expPtr);
                }
            }

            if (_pendingRemoteDeathByViewId.Count > 0)
            {
                _reusableExpiredViewIds.Clear();
                foreach (var kv in _pendingRemoteDeathByViewId)
                {
                    if (now - kv.Value.Timestamp > 90.0f || now < kv.Value.Timestamp)
                        _reusableExpiredViewIds.Add(kv.Key);
                }

                for (int i = 0; i < _reusableExpiredViewIds.Count; i++)
                {
                    _pendingRemoteDeathByViewId.Remove(_reusableExpiredViewIds[i]);
                }
            }
        }
        private static string _activeExplosionWeaponName;
        private static bool _activeExplosionIsArtillery;
        private static Vector3 _activeExplosionPos;
        private static float _activeExplosionRadius;
        private static Soldier _activeExplosionAttacker;
        private static bool _activeImpactHasContext;
        private static BulletData _activeImpactBulletData;
        private static bool _activeImpactIsMortar;
        private static Vector3 _activeImpactStartPos;
        private static Vector3 _activeImpactDirection;
        private static IntPtr _activeDamageAttackerPtr;

        private struct ExplosionPlayerPreState
        {
            public Soldier Player;
            public IntPtr Ptr;
            public int PreLife;
            public bool PreAlive;
            public bool PreInjured;
            public bool PreBleeding;
            public bool HitPartRecorded;
        }

        private static ExplosionPlayerPreState[] _expPreStates = new ExplosionPlayerPreState[32];
        private static int _expPreStateTop;

        private struct ArmorCrewPreState
        {
            public Soldier Victim;
            public IntPtr Ptr;
            public int PreLife;
            public bool PreAlive;
            public bool PreInjured;
            public bool PreDead;
            public bool PreBleeding;
            public bool HadPrev;
            public DamageAttribution PrevAttr;
            public DamageAttribution WrittenAttr;
        }

        private static ArmorCrewPreState[] _armorCrewPreStates = new ArmorCrewPreState[32];
        private static int _armorCrewPreStateTop;

        private struct RemoteVisualHitRecord
        {
            public IntPtr VictimPtr;
            public IntPtr VehiclePtr;
            public DamageAttribution Attr;
        }

        internal static float ActiveExplosionRadius => _activeExplosionRadius > 0.1f ? _activeExplosionRadius : 4.5f;

        internal static byte ClassifyActiveExplosionDeathCause()
        {
            bool attOnVeh = AiCore.IsUnityAlive(_activeExplosionAttacker) && _activeExplosionAttacker.IsOnVehicle();
            return CombatAndSupportPolicy.ClassifyBotDeathCause(
                hasExplosionContext: true,
                explosionIsArtillery: _activeExplosionIsArtillery,
                explosionWeaponName: _activeExplosionWeaponName,
                attackerOnVehicle: attOnVeh,
                isFireWeaponOrBullet: false,
                isHeOrFlakBullet: false,
                caliberMm: 0f,
                attackerIsMg: false);
        }

        private static RemoteVisualHitRecord _lastRemoteVisualHitOnLocalPlayer;
        private static Photon.Realtime.Player _activeRpcSender;
        private static string _cachedGenericKilledText;
        private static bool _cachedGenericKilledInit;

        public struct ExplosionPatchState
        {
            public IntPtr PrevAttackerPtr;
            public string PrevWeaponName;
            public bool PrevIsArtillery;
            public Vector3 PrevPos;
            public float PrevRadius;
            public Soldier PrevExpAttacker;
            public int SnapStart;
            public int SnapCount;
        }

        public static void BeginProjectileImpactContext(Corvostudio.Weapons.BulletInstance inst, BulletData bulletData, Vector3 hitDirection = default)
        {
            if (inst == null && bulletData == null)
            {
                _activeImpactHasContext = false;
                return;
            }

            _activeImpactHasContext = true;
            _activeImpactBulletData = bulletData ?? (inst != null ? inst.bulletData : null);
            _activeImpactIsMortar = inst != null && inst.isMortar;
            _activeImpactStartPos = inst != null ? inst.startPosition : Vector3.zero;
            _activeImpactDirection = hitDirection.sqrMagnitude > 0.0001f ? hitDirection.normalized : Vector3.zero;
        }

        public static void EndProjectileImpactContext()
        {
            _activeImpactHasContext = false;
            _activeImpactBulletData = null;
            _activeImpactIsMortar = false;
            _activeImpactDirection = Vector3.zero;
        }

        // Active Death Screen Obituary Banner state (rendered on both DeathPanel and OnGUI overlay)
        public static string ActiveDeathAttributionText;
        public static bool ActiveDeathAttributionIsFF;
        public static bool ActiveDeathAttributionIsSelf;
        public static float ActiveDeathAttributionStartTime;
        public static float ActiveDeathAttributionExpireTime;
        public static IntPtr ActiveDeathAttributionVictimPtr;

        // Instant DeathPanel visibility state (bypasses staggered legacy Animation fade-in)
        private static float _deathPanelShowStartUnscaledTime;
        private static float _deathPanelHoldUntilUnscaledTime;
        private static float _deathPanelCleanupUntilUnscaledTime;
        private static IntPtr _deathPanelVictimPtr;
        private static bool _deathPanelSawLightsOut;
        private static bool _deathPanelRespawnAfterFinished;
        private static bool _deathPanelSkipLatched;
        private static float _deathPanelSkipLatchedUntil;
        private static int _deathPanelVictimViewId;
        private static Soldier _deathPanelVictimRef;
        private static string _deathPanelBaseYearLine;
        private static int _deathPanelYearFontSize;
        private static string _deathPanelVanillaReason;
        private static bool _deathPanelCanUpgradeWithFallback;

        // =====================================================================
        // 2. Quick-Tap Squad Orders Keybind (Tab) to Spot in Look Direction
        // =====================================================================
        public static void UpdateQuickTapSpot(bool menuOpen)
        {
            if (!VisionConfig.EnableMod.Value || !ModCompat.IsEnabled(VisionConfig.EnableQuickTapSpot, CompatYieldFlags.QuickTapSpot) || menuOpen)
                return;

            VirtualGamepad gpad = GamepadsAPI.GetGamepad(0);
            if (gpad == null || !gpad.GetButtonUp(GameInput.OrdersMenu, out float heldDuration, 0))
                return;

            float holdThreshold = PlayerController.holdButtonDuration > 0.05f ? PlayerController.holdButtonDuration : 0.25f;
            if (heldDuration <= 0f || heldDuration >= holdThreshold)
                return;

            PlayerController pc = PlayerController.currentController;
            Soldier player = pc != null ? pc.ControlledCharacter : null;
            if (pc != null &&
                !pc.lockRotationAndFiring &&
                player != null &&
                player.IsAlive &&
                !player.HasSurrended() &&
                player.joinedSquad != null)
            {
                PlayerController.TrySpotInLookDirection();
            }
        }

        // =====================================================================
        // 3. Death Screen Kill Attribution & Soldier Age Obituary
        // =====================================================================
        private static string CleanUnityObjectName(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName))
                return "";

            string cleaned = rawName.Replace("(Clone)", "").Replace('_', ' ').Trim();
            while (cleaned.Contains("  "))
                cleaned = cleaned.Replace("  ", " ");
            return cleaned;
        }

        private static string FormatYearLineWithAge(string yearLine)
        {
            if (string.IsNullOrWhiteSpace(yearLine))
                return "";

            string trimmed = yearLine.Trim();
            if (trimmed.IndexOf("Age ", StringComparison.OrdinalIgnoreCase) >= 0)
                return trimmed;

            int firstYear = -1;
            int secondYear = -1;
            int i = 0;
            while (i <= trimmed.Length - 4)
            {
                if (char.IsDigit(trimmed[i]) &&
                    char.IsDigit(trimmed[i + 1]) &&
                    char.IsDigit(trimmed[i + 2]) &&
                    char.IsDigit(trimmed[i + 3]) &&
                    (i == 0 || !char.IsDigit(trimmed[i - 1])) &&
                    (i + 4 == trimmed.Length || !char.IsDigit(trimmed[i + 4])))
                {
                    int yr = (trimmed[i] - '0') * 1000
                           + (trimmed[i + 1] - '0') * 100
                           + (trimmed[i + 2] - '0') * 10
                           + (trimmed[i + 3] - '0');
                    if (yr >= 1850 && yr <= 2050)
                    {
                        if (firstYear < 0)
                        {
                            firstYear = yr;
                        }
                        else
                        {
                            secondYear = yr;
                            break;
                        }
                    }
                    i += 4;
                    continue;
                }
                i++;
            }

            if (firstYear > 0 && secondYear > firstYear)
            {
                int age = secondYear - firstYear;
                if (age >= 12 && age <= 95)
                {
                    return $"{firstYear} - {secondYear} (Age {age})";
                }
            }

            return trimmed;
        }

        private static string FormatCannonShellLabel(BulletData bulletData)
        {
            if (bulletData == null)
                return "Cannon";
            switch (bulletData.shellType)
            {
                case ShellType.HE:
                    return "HE Shell";
                case ShellType.APHE:
                    return "APHE Shell";
                case ShellType.HEAT:
                    return "HEAT Shell";
                case ShellType.AP:
                    return "AP Shell";
                case ShellType.Rocket:
                    return "Rocket";
                default:
                    if (bulletData.IsFlak())
                        return "Flak Shell";
                    return "Cannon";
            }
        }

        private static string FormatVehicleWeaponName(string vehName, Vehicle veh, BulletData bulletData)
        {
            if (bulletData != null)
            {
                float cal = bulletData.caliber;
                if (cal >= 30f)
                {
                    string shellType = FormatCannonShellLabel(bulletData);
                    return $"{vehName} ({Mathf.RoundToInt(cal)}mm {shellType})";
                }
                if (cal >= 18f)
                {
                    return $"{vehName} ({Mathf.RoundToInt(cal)}mm Autocannon)";
                }
                if (cal >= 12f)
                {
                    return $"{vehName} (Heavy MG)";
                }
                if (cal > 0f)
                {
                    return $"{vehName} (Machine Gun)";
                }
            }

            if (veh != null && veh.IsAirVehicle())
                return $"{vehName} (Bomb / Rocket)";

            return vehName;
        }

        private static string GetShooterWeaponOrVehicleName(Soldier shooter, BulletData bulletData = null)
        {
            if (shooter == null)
            {
                if (bulletData != null && bulletData.caliber >= 18f)
                {
                    return bulletData.caliber >= 30f
                        ? $"{Mathf.RoundToInt(bulletData.caliber)}mm {FormatCannonShellLabel(bulletData)}"
                        : $"{Mathf.RoundToInt(bulletData.caliber)}mm Autocannon";
                }
                return "";
            }

            if (shooter.IsOnVehicle())
            {
                Vehicle veh = shooter.GetCurrentVehicle();
                string vehName = (veh != null && !string.IsNullOrWhiteSpace(veh.name))
                    ? CleanUnityObjectName(veh.name)
                    : "Vehicle";

                Seats seat = shooter.GetCurrentVehicleSeat();
                bool usingVehicleWeapon = shooter.IsUsingSeatTurret
                    || !shooter.CanUseHandItem
                    || (seat != null && seat.hasTurret)
                    || (bulletData != null && bulletData.caliber >= 12f);

                // Vehicle crewmen still carry their personal sidearm (e.g. Colt 1911) in GetHeldItem()
                // while operating a turret or vehicle weapon — never report the holstered sidearm.
                if (usingVehicleWeapon)
                {
                    return FormatVehicleWeaponName(vehName, veh, bulletData);
                }

                ItemObject heldInVeh = shooter.GetHeldItem();
                if (heldInVeh != null && !string.IsNullOrWhiteSpace(heldInVeh.name))
                    return $"{CleanUnityObjectName(heldInVeh.name)} ({vehName})";

                return FormatVehicleWeaponName(vehName, veh, bulletData);
            }

            // If a tank/autocannon shell hits after the crewman bailed out on foot carrying a pistol
            if (bulletData != null && bulletData.caliber >= 18f && !shooter.IsATUnit() && !shooter.hasGrenadeLauncher)
            {
                return bulletData.caliber >= 30f
                    ? $"{Mathf.RoundToInt(bulletData.caliber)}mm {(bulletData.IsHe() ? "HE Shell" : (bulletData.IsAp() ? "AP Shell" : "Cannon Shell"))}"
                    : $"{Mathf.RoundToInt(bulletData.caliber)}mm Autocannon";
            }

            GenericGun curWep = shooter.GetHeldGun();
            if (curWep != null && !string.IsNullOrWhiteSpace(curWep.name))
                return CleanUnityObjectName(curWep.name);

            ItemObject held = shooter.GetHeldItem();
            if (held != null && !string.IsNullOrWhiteSpace(held.name) && !IsNonCombatUtilityItemName(held.name))
                return CleanUnityObjectName(held.name);

            return "";
        }

        private static bool IsNonCombatUtilityItemName(string itemName)
        {
            if (string.IsNullOrWhiteSpace(itemName))
                return true;

            return itemName.IndexOf("bandage", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   itemName.IndexOf("syringe", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   itemName.IndexOf("medkit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   itemName.IndexOf("medic", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   itemName.IndexOf("binocular", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   itemName.IndexOf("repair", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   itemName.IndexOf("wrench", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   itemName.IndexOf("sandbag", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   itemName.IndexOf("shovel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   itemName.IndexOf("radio", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   itemName.IndexOf("compass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   itemName.IndexOf("whistle", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string CleanDisplayLabel(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "";

            string cleaned = raw.Replace('_', ' ').Trim();
            while (cleaned.Contains("  "))
                cleaned = cleaned.Replace("  ", " ");
            return cleaned;
        }

        private static bool IsSevereKillDetail(string hitDetail)
        {
            if (string.IsNullOrEmpty(hitDetail))
                return false;

            return hitDetail.IndexOf("Cook-off", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   hitDetail.IndexOf("Destroyed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   hitDetail.IndexOf("Direct Blast", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   hitDetail.IndexOf("Crash", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   hitDetail.IndexOf("Run Over", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   hitDetail.IndexOf("Penetration", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   hitDetail.IndexOf("Spall", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static void RecordPlayerDamageAttribution(Soldier victim, DamageAttribution attr, bool onlyIfNoRecentDetailed = false, bool sendRemote = true)
        {
            if (victim == null || victim.Pointer == IntPtr.Zero)
                return;

            if (victim.IsInjured && !attr.WasIncapacitated)
                attr.WasIncapacitated = true;

            if (_lastDamageByVictim.TryGetValue(victim.Pointer, out DamageAttribution prev))
            {
                float age = Time.time - prev.Timestamp;
                if (onlyIfNoRecentDetailed && age <= 0.35f)
                {
                    bool updated = false;
                    if (attr.CausedBleeding && !prev.CausedBleeding)
                    {
                        prev.CausedBleeding = true;
                        updated = true;
                    }
                    if (attr.WasIncapacitated && !prev.WasIncapacitated)
                    {
                        prev.WasIncapacitated = true;
                        updated = true;
                    }
                    if (updated)
                    {
                        _lastDamageByVictim[victim.Pointer] = prev;
                        if (sendRemote && Photon.Pun.PhotonNetwork.InRoom)
                        {
                            TrySendRemotePlayerDeathAttribution(victim, in prev);
                        }
                    }
                    return;
                }

                // Never replace a recent detailed attribution with a generic fallback guess.
                if (attr.IsFallbackGuess && !prev.IsFallbackGuess && age <= 12.0f && !string.IsNullOrWhiteSpace(prev.WeaponOrSource))
                    return;

                if (prev.WasIncapacitated && victim.IsInjured)
                    attr.WasIncapacitated = true;
            }

            _lastDamageByVictim[victim.Pointer] = attr;
            if (sendRemote && Photon.Pun.PhotonNetwork.InRoom)
            {
                TrySendRemotePlayerDeathAttribution(victim, in attr);
            }
        }

        internal static void MarkPlayerAttributionIncapacitated(Soldier victim)
        {
            try
            {
                if (!VisionConfig.EnableMod.Value ||
                    !VisionConfig.EnableDeathScreenAttribution.Value ||
                    victim == null ||
                    victim.Pointer == IntPtr.Zero ||
                    !IsDeathAttributionTarget(victim))
                {
                    return;
                }

                if (_lastDamageByVictim.TryGetValue(victim.Pointer, out DamageAttribution prev))
                {
                    bool changed = !prev.WasIncapacitated;
                    prev.WasIncapacitated = true;
                    if (victim.isBleeding && !prev.CausedBleeding)
                    {
                        prev.CausedBleeding = true;
                        changed = true;
                    }
                    if (changed)
                    {
                        _lastDamageByVictim[victim.Pointer] = prev;
                        if (Photon.Pun.PhotonNetwork.InRoom)
                        {
                            TrySendRemotePlayerDeathAttribution(victim, in prev);
                        }
                    }
                }
            }
            catch { }
        }

        private static void TrySendRemotePlayerDeathAttribution(Soldier victim, in DamageAttribution attr)
        {
            try
            {
                if (victim == null || victim.Pointer == IntPtr.Zero)
                    return;

                SyncSoldier syn = victim.soldierSyncher;
                if (syn == null || syn.OwnSyncher || syn.ViewID <= 0)
                    return;

                Photon.Realtime.Player owner = syn.Controller ?? syn.Owner;
                if (owner == null || owner.IsLocal || owner.ActorNumber <= 0)
                    return;

                float now = Time.time;
                bool bypassCooldown = !victim.IsAlive || victim.IsInjured || victim.life_total.Value <= 0 || IsSevereKillDetail(attr.HitDetail);
                if (!bypassCooldown &&
                    _lastRemoteAttrSendTimeByPtr.TryGetValue(victim.Pointer, out float lastSent) &&
                    (now - lastSent) < 0.25f)
                {
                    return;
                }

                _lastRemoteAttrSendTimeByPtr[victim.Pointer] = now;

                int flags = (attr.IsSelfInflicted ? 1 : 0) |
                            (attr.IsFriendlyFire ? 2 : 0) |
                            (attr.CausedBleeding ? 4 : 0) |
                            (attr.WasIncapacitated ? 8 : 0);

                var payload = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray(new string[]
                {
                    syn.ViewID.ToString(),
                    flags.ToString(),
                    attr.DistanceMeters.ToString(),
                    attr.WeaponOrSource ?? "",
                    attr.HitDetail ?? ""
                });

                var opts = new Photon.Realtime.RaiseEventOptions
                {
                    TargetActors = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<int>(new int[] { owner.ActorNumber })
                };

                Photon.Pun.PhotonNetwork.RaiseEvent(
                    DeathAttributionPhotonEventCode,
                    payload.Cast<Il2CppSystem.Object>(),
                    opts,
                    ExitGames.Client.Photon.SendOptions.SendReliable);
            }
            catch { }
        }

        private static DamageAttribution StampExplosionPlayerAttribution(
            Soldier player,
            Vector3 expPos,
            float expRadius,
            Soldier attacker,
            bool isOffMapArtilleryOrAir,
            string expSource)
        {
            if (player == null || player.Pointer == IntPtr.Zero)
                return default;

            Vector3 playerPos = player.GetCenterOfUnit();
            float blastDist = Vector3.Distance(expPos, playerPos);

            int distMeters;
            if (isOffMapArtilleryOrAir || attacker == null || attacker.Pointer == player.Pointer)
            {
                // For off-map artillery/aerial bombs or self-damage, report distance from blast impact point
                distMeters = Mathf.RoundToInt(blastDist);
            }
            else if (_activeImpactHasContext && _activeImpactStartPos.sqrMagnitude > 1f)
            {
                distMeters = Mathf.RoundToInt(Vector3.Distance(_activeImpactStartPos, playerPos));
            }
            else
            {
                distMeters = Mathf.RoundToInt(Vector3.Distance(attacker.GetCenterOfUnit(), playerPos));
            }

            bool isSelf = attacker != null && attacker.Pointer == player.Pointer;
            bool isFF = attacker != null &&
                        !isSelf &&
                        !string.IsNullOrEmpty(attacker.faction) &&
                        !string.IsNullOrEmpty(player.faction) &&
                        AiCore.AreSameSideFactions(attacker.faction, player.faction);
            string blastDetail = blastDist <= Mathf.Max(2.5f, expRadius * 0.45f)
                ? "Direct Blast"
                : "Blast Wave";

            DamageAttribution attr = new DamageAttribution
            {
                IsSelfInflicted = isSelf,
                IsFriendlyFire = isFF,
                WeaponOrSource = expSource,
                HitDetail = blastDetail,
                DistanceMeters = Mathf.Max(0, distMeters),
                Timestamp = Time.time,
                CausedBleeding = player.isBleeding
            };

            RecordPlayerDamageAttribution(player, attr, onlyIfNoRecentDetailed: false);
            return attr;
        }

        internal static void RecordVehicleDisabledAttribution(Vehicle veh)
        {
            try
            {
                if (!VisionConfig.EnableMod.Value ||
                    !VisionConfig.EnableDeathScreenAttribution.Value ||
                    veh == null ||
                    veh.Pointer == IntPtr.Zero)
                {
                    return;
                }

                var seats = veh.seats;
                if (seats == null)
                    return;

                bool isAir = veh.IsAirVehicle();
                string vehName = !string.IsNullOrWhiteSpace(veh.name) ? CleanUnityObjectName(veh.name) : (isAir ? "Aircraft" : "Vehicle");
                string cookedDetail = isAir ? "Aircraft Destroyed" : "Vehicle Destroyed (Cook-off)";
                string fallbackDetail = isAir ? "Aircraft Destroyed / Crash" : "Vehicle Destroyed (Cook-off)";
                float now = Time.time;

                for (int i = 0; i < seats.Length; i++)
                {
                    Seats seat = seats[i];
                    if (seat == null || !seat.hasUnitSet || seat.unitSet == null || seat.unitSet.Pointer == IntPtr.Zero)
                        continue;

                    Soldier seated = seat.unitSet;
                    if (!IsDeathAttributionTarget(seated))
                        continue;

                    DamageAttribution writtenAttr;
                    if (_lastDamageByVictim.TryGetValue(seated.Pointer, out DamageAttribution prev) &&
                        (now - prev.Timestamp) <= 6.0f &&
                        !prev.IsFallbackGuess &&
                        !string.IsNullOrWhiteSpace(prev.WeaponOrSource))
                    {
                        prev.HitDetail = cookedDetail;
                        prev.Timestamp = now;
                        if (seated.IsInjured)
                            prev.WasIncapacitated = true;
                        writtenAttr = prev;
                        RecordPlayerDamageAttribution(seated, prev, onlyIfNoRecentDetailed: false);
                    }
                    else
                    {
                        writtenAttr = new DamageAttribution
                        {
                            IsSelfInflicted = false,
                            IsFriendlyFire = false,
                            WeaponOrSource = vehName,
                            HitDetail = fallbackDetail,
                            DistanceMeters = 0,
                            Timestamp = now,
                            CausedBleeding = seated.isBleeding,
                            WasIncapacitated = seated.IsInjured,
                            IsFallbackGuess = true
                        };
                        RecordPlayerDamageAttribution(seated, writtenAttr, onlyIfNoRecentDetailed: false);
                    }

                    TryRefreshLiveDeathPanelAttribution(seated, in writtenAttr, maxWindowSec: 3.0f);
                }
            }
            catch { }
        }

        private static bool TryRefreshLiveDeathPanelAttribution(Soldier victim, in DamageAttribution attr, float maxWindowSec)
        {
            if (victim == null || victim.Pointer == IntPtr.Zero || !IsPlayerCharacter(victim))
                return false;

            if (DeathPanel.instance == null ||
                _deathPanelVictimRef == null ||
                _deathPanelVictimRef.Pointer != victim.Pointer ||
                _deathPanelCleanupUntilUnscaledTime <= Time.unscaledTime ||
                (Time.unscaledTime - _deathPanelShowStartUnscaledTime) > maxWindowSec)
            {
                return false;
            }

            if (attr.IsFallbackGuess && !_deathPanelCanUpgradeWithFallback)
                return false;

            _lastDamageByVictim.Remove(victim.Pointer);
            SyncSoldier syn = victim.soldierSyncher;
            int viewId = syn != null ? syn.ViewID : 0;
            if (viewId > 0)
                _pendingRemoteDeathByViewId.Remove(viewId);

            FormatAndApplyDeathAttribution(
                DeathPanel.instance,
                victim,
                _deathPanelVanillaReason,
                _deathPanelBaseYearLine ?? "",
                _deathPanelYearFontSize > 0 ? _deathPanelYearFontSize : 38,
                hasAttr: true,
                in attr,
                isLateUpdate: true);
            return true;
        }

        internal static int BeginArmorPenetrationCrewAttribution(
            Vehicle targetVeh,
            Soldier shooter,
            BulletData bulletData,
            Vector3 firePos,
            Vector3 impactPos)
        {
            int snapStart = _armorCrewPreStateTop;
            try
            {
                if (!VisionConfig.EnableMod.Value ||
                    !VisionConfig.EnableDeathScreenAttribution.Value ||
                    targetVeh == null ||
                    targetVeh.Pointer == IntPtr.Zero ||
                    targetVeh.seats == null)
                {
                    return snapStart;
                }

                var seats = targetVeh.seats;
                string weaponOrSource = GetShooterWeaponOrVehicleName(shooter, bulletData);
                bool isFallback = false;
                if (string.IsNullOrEmpty(weaponOrSource))
                {
                    isFallback = true;
                    weaponOrSource = !string.IsNullOrWhiteSpace(targetVeh.name)
                        ? CleanUnityObjectName(targetVeh.name)
                        : "Vehicle";
                }

                string hitDetail = ActiveCrewSpallContext ? "Armor Spall" : "Armor Penetration";
                float now = Time.time;

                for (int i = 0; i < seats.Length; i++)
                {
                    if (_armorCrewPreStateTop >= _armorCrewPreStates.Length)
                        break;

                    Seats seat = seats[i];
                    if (seat == null || !seat.hasUnitSet || seat.unitSet == null || seat.unitSet.Pointer == IntPtr.Zero)
                        continue;

                    Soldier seated = seat.unitSet;
                    if (seated.IsDead || !IsDeathAttributionTarget(seated))
                        continue;

                    bool isSelf = shooter != null && shooter.Pointer == seated.Pointer;
                    bool isFF = shooter != null &&
                                !isSelf &&
                                !string.IsNullOrEmpty(shooter.faction) &&
                                !string.IsNullOrEmpty(seated.faction) &&
                                AiCore.AreSameSideFactions(shooter.faction, seated.faction);

                    float dist = 0f;
                    if (firePos.sqrMagnitude > 1f)
                        dist = Vector3.Distance(firePos, impactPos.sqrMagnitude > 1f ? impactPos : seated.GetCenterOfUnit());
                    else if (shooter != null && shooter.transform != null)
                        dist = Vector3.Distance(shooter.transform.position, seated.GetCenterOfUnit());

                    DamageAttribution writtenAttr = new DamageAttribution
                    {
                        IsSelfInflicted = isSelf,
                        IsFriendlyFire = isFF,
                        WeaponOrSource = weaponOrSource,
                        HitDetail = hitDetail,
                        DistanceMeters = Mathf.Max(0, Mathf.RoundToInt(dist)),
                        Timestamp = now,
                        CausedBleeding = seated.isBleeding,
                        WasIncapacitated = seated.IsInjured,
                        IsFallbackGuess = isFallback
                    };

                    bool hadPrev = _lastDamageByVictim.TryGetValue(seated.Pointer, out DamageAttribution prev);
                    _armorCrewPreStates[_armorCrewPreStateTop++] = new ArmorCrewPreState
                    {
                        Victim = seated,
                        Ptr = seated.Pointer,
                        PreLife = seated.life_total.Value,
                        PreAlive = seated.IsAlive,
                        PreInjured = seated.IsInjured,
                        PreDead = seated.IsDead,
                        PreBleeding = seated.isBleeding,
                        HadPrev = hadPrev,
                        PrevAttr = prev,
                        WrittenAttr = writtenAttr
                    };

                    RecordPlayerDamageAttribution(seated, writtenAttr, onlyIfNoRecentDetailed: isFallback, sendRemote: false);
                }
            }
            catch { }
            return snapStart;
        }

        internal static void EndArmorPenetrationCrewAttribution(int snapStart, bool allowConfirm)
        {
            if (snapStart < 0)
                snapStart = 0;
            if (_armorCrewPreStateTop <= snapStart)
                return;

            try
            {
                for (int i = _armorCrewPreStateTop - 1; i >= snapStart; i--)
                {
                    ref ArmorCrewPreState pre = ref _armorCrewPreStates[i];
                    if (pre.Ptr == IntPtr.Zero)
                        continue;

                    Soldier v = pre.Victim;
                    bool valid = v != null && v.Pointer != IntPtr.Zero;
                    bool confirmed = allowConfirm &&
                                     valid &&
                                     ((pre.PreAlive && !v.IsAlive) ||
                                      (!pre.PreInjured && v.IsInjured) ||
                                      (!pre.PreDead && v.IsDead) ||
                                      (v.life_total.Value < pre.PreLife) ||
                                      (!pre.PreBleeding && v.isBleeding));

                    if (!confirmed)
                    {
                        if (pre.HadPrev)
                            _lastDamageByVictim[pre.Ptr] = pre.PrevAttr;
                        else
                            _lastDamageByVictim.Remove(pre.Ptr);
                    }
                    else
                    {
                        DamageAttribution finalAttr = pre.WrittenAttr;
                        if (v.isBleeding)
                            finalAttr.CausedBleeding = true;
                        if (v.IsInjured)
                            finalAttr.WasIncapacitated = true;
                        if (!v.IsDead || !IsPlayerCharacter(v))
                            _lastDamageByVictim[pre.Ptr] = finalAttr;
                        if (Photon.Pun.PhotonNetwork.InRoom)
                            TrySendRemotePlayerDeathAttribution(v, in finalAttr);
                        TryRefreshLiveDeathPanelAttribution(v, in finalAttr, maxWindowSec: 1.5f);
                    }
                }
            }
            catch { }
            finally
            {
                Array.Clear(_armorCrewPreStates, snapStart, _armorCrewPreStateTop - snapStart);
                _armorCrewPreStateTop = snapStart;
            }
        }

        internal static void TryRecordRemoteVisualProjectileHitOnLocalPlayer(
            Corvostudio.Weapons.BulletInstance bullet,
            BulletData bulletData,
            RaycastHit hit,
            Collider col,
            in ColliderImpactEntry colMeta,
            Soldier shooterOverride = null)
        {
            try
            {
                if (!VisionConfig.EnableMod.Value ||
                    !VisionConfig.EnableDeathScreenAttribution.Value ||
                    !AiCore.IsInMultiplayerRoom() ||
                    bullet == null ||
                    bullet.canDamage)
                {
                    return;
                }

                AiCore.LocalPlayerFastHandles lp = AiCore.GetCachedLocalPlayerHandles();
                Soldier localPlayer = lp.Soldier;
                if (!lp.HasPlayer || localPlayer == null || localPlayer.Pointer == IntPtr.Zero)
                    return;

                if (col == null || col.Pointer == IntPtr.Zero)
                    return;

                Vehicle myVeh = lp.ControlledVehicle;
                IntPtr myVehPtr = (myVeh != null && myVeh.Pointer != IntPtr.Zero) ? myVeh.Pointer : IntPtr.Zero;
                float earlyRangeSq = myVehPtr != IntPtr.Zero ? (45.0f * 45.0f) : (18.0f * 18.0f);
                if (lp.SoldierHandles != null && lp.SoldierHandles.Tr != null &&
                    (hit.point - lp.SoldierHandles.Tr.position).sqrMagnitude > earlyRangeSq)
                {
                    return;
                }

                string hitDetail = null;

                BodyPart bp = colMeta.BodyPart;
                if (bp != null && bp.Pointer != IntPtr.Zero && bp.unit != null && bp.unit.Pointer == localPlayer.Pointer)
                {
                    hitDetail = FormatBodyPart(bp.bodyPart);
                }
                else if (myVehPtr != IntPtr.Zero)
                {
                    VehicleDamagablePart vdp = colMeta.VehiclePart;
                    if (vdp != null && vdp.Pointer != IntPtr.Zero && vdp.rootVeh != null && vdp.rootVeh.Pointer == myVehPtr)
                    {
                        hitDetail = (bulletData != null && bulletData.mmPenetration >= 12)
                            ? "Vehicle Hit / Armor Penetration"
                            : "Vehicle Hit";
                    }
                }

                if (hitDetail == null && (hit.point - localPlayer.GetCenterOfUnit()).sqrMagnitude <= 1.25f * 1.25f)
                {
                    hitDetail = "Direct Hit";
                }

                if (hitDetail == null)
                    return;

                Soldier shooter = !ReferenceEquals(shooterOverride, null) ? shooterOverride : bullet.shooter;
                string weaponOrSource = GetShooterWeaponOrVehicleName(shooter, bulletData);
                bool isFallback = false;
                if (string.IsNullOrEmpty(weaponOrSource))
                {
                    weaponOrSource = "Enemy Fire";
                    isFallback = true;
                }

                bool isSelf = shooter != null && shooter.Pointer == localPlayer.Pointer;
                bool isFF = shooter != null &&
                            !isSelf &&
                            !string.IsNullOrEmpty(shooter.faction) &&
                            !string.IsNullOrEmpty(localPlayer.faction) &&
                            AiCore.AreSameSideFactions(shooter.faction, localPlayer.faction);

                float dist = 0f;
                if (bullet.startPosition.sqrMagnitude > 1f)
                    dist = Vector3.Distance(bullet.startPosition, hit.point);
                else if (shooter != null && shooter.transform != null)
                    dist = Vector3.Distance(shooter.transform.position, hit.point);

                _lastRemoteVisualHitOnLocalPlayer = new RemoteVisualHitRecord
                {
                    VictimPtr = localPlayer.Pointer,
                    VehiclePtr = myVehPtr,
                    Attr = new DamageAttribution
                    {
                        IsSelfInflicted = isSelf,
                        IsFriendlyFire = isFF,
                        WeaponOrSource = weaponOrSource,
                        HitDetail = hitDetail,
                        DistanceMeters = Mathf.Max(0, Mathf.RoundToInt(dist)),
                        Timestamp = Time.time,
                        CausedBleeding = localPlayer.isBleeding,
                        WasIncapacitated = localPlayer.IsInjured,
                        IsFallbackGuess = isFallback
                    }
                };
            }
            catch { }
        }

        private static void TryStampRemoteRpcAttributionForLocalPlayer(Soldier victim, bool isFatalRpc)
        {
            try
            {
                if (!VisionConfig.EnableMod.Value ||
                    !VisionConfig.EnableDeathScreenAttribution.Value ||
                    !Photon.Pun.PhotonNetwork.InRoom ||
                    victim == null ||
                    victim.Pointer == IntPtr.Zero ||
                    !IsPlayerCharacter(victim))
                {
                    return;
                }

                float now = Time.time;
                if (_lastDamageByVictim.TryGetValue(victim.Pointer, out DamageAttribution existing) &&
                    !existing.IsFallbackGuess &&
                    (now - existing.Timestamp) <= 1.5f)
                {
                    bool mutated = false;
                    if (victim.isBleeding && !existing.CausedBleeding)
                    {
                        existing.CausedBleeding = true;
                        mutated = true;
                    }
                    if (victim.IsInjured && !existing.WasIncapacitated)
                    {
                        existing.WasIncapacitated = true;
                        mutated = true;
                    }
                    if (mutated)
                        _lastDamageByVictim[victim.Pointer] = existing;
                    return;
                }

                Vehicle curVeh = victim.IsOnVehicle() ? victim.GetCurrentVehicle() : null;
                IntPtr curVehPtr = (curVeh != null && curVeh.Pointer != IntPtr.Zero) ? curVeh.Pointer : IntPtr.Zero;
                bool matchedVisual =
                    (_lastRemoteVisualHitOnLocalPlayer.VictimPtr == victim.Pointer ||
                     (curVehPtr != IntPtr.Zero && _lastRemoteVisualHitOnLocalPlayer.VehiclePtr == curVehPtr)) &&
                    (now - _lastRemoteVisualHitOnLocalPlayer.Attr.Timestamp) <= 2.5f;

                if (matchedVisual)
                {
                    DamageAttribution visAttr = _lastRemoteVisualHitOnLocalPlayer.Attr;
                    visAttr.CausedBleeding |= victim.isBleeding;
                    visAttr.WasIncapacitated |= victim.IsInjured;
                    RecordPlayerDamageAttribution(victim, visAttr, onlyIfNoRecentDetailed: false, sendRemote: false);
                    if (isFatalRpc)
                        TryRefreshLiveDeathPanelAttribution(victim, in visAttr, maxWindowSec: 2.0f);
                    return;
                }

                if (_activeRpcSender != null && !_activeRpcSender.IsLocal)
                {
                    bool isHostSender = _activeRpcSender.IsMasterClient;
                    bool isFriendlyFire = false;
                    bool inVehicle = false;
                    int distMeters = 0;
                    string nick = !string.IsNullOrWhiteSpace(_activeRpcSender.NickName) ? _activeRpcSender.NickName : "Remote Player";
                    string remoteWep = null;

                    AiCore.EnsureWorldSnapshot();
                    int senderActorNr = _activeRpcSender.ActorNumber;
                    Soldier victimPtrCheck = victim;
                    Vector3 victimPos = (victimPtrCheck.transform != null) ? victimPtrCheck.transform.position : Vector3.zero;
                    int solCount = AiCore.WorldSoldierCount;
                    var soldiers = AiCore.WorldSoldiers;
                    for (int i = 0; i < solCount; i++)
                    {
                        ref AiCore.SoldierSnapshot ss = ref soldiers[i];
                        if (!ss.IsPlayer || ss.OwnerActorNr != senderActorNr || ss.Ref == null || ss.Ref.Pointer == IntPtr.Zero)
                            continue;

                        if (!string.IsNullOrEmpty(ss.Faction) && !string.IsNullOrEmpty(victim.faction))
                            isFriendlyFire = AiCore.AreSameSideFactions(ss.Faction, victim.faction);

                        if (victim.transform != null)
                            distMeters = Mathf.Max(0, Mathf.RoundToInt(Vector3.Distance(ss.Pos, victimPos)));

                        inVehicle = ss.IsOnVehicle;
                        remoteWep = GetShooterWeaponOrVehicleName(ss.Ref);
                        break;
                    }

                    string weaponSource;
                    string hitDetail;
                    if (isHostSender && string.IsNullOrEmpty(remoteWep))
                    {
                        weaponSource = "Enemy Fire";
                        hitDetail = string.Empty;
                    }
                    else
                    {
                        weaponSource = !string.IsNullOrEmpty(remoteWep) ? $"{nick} ({remoteWep})" : nick;
                        hitDetail = isFriendlyFire ? "Friendly Fire" : (inVehicle ? "Vehicle Fire" : "Enemy Player Fire");
                    }

                    DamageAttribution rpcAttr = new DamageAttribution
                    {
                        IsSelfInflicted = false,
                        IsFriendlyFire = isFriendlyFire,
                        WeaponOrSource = weaponSource,
                        HitDetail = hitDetail,
                        DistanceMeters = distMeters,
                        Timestamp = now,
                        CausedBleeding = victim.isBleeding,
                        WasIncapacitated = victim.IsInjured,
                        IsFallbackGuess = true
                    };
                    RecordPlayerDamageAttribution(victim, rpcAttr, onlyIfNoRecentDetailed: false, sendRemote: false);
                    if (isFatalRpc)
                        TryRefreshLiveDeathPanelAttribution(victim, in rpcAttr, maxWindowSec: 2.0f);
                }
            }
            catch { }
        }

        [HarmonyPatch(typeof(Photon.Pun.PhotonNetwork), nameof(Photon.Pun.PhotonNetwork.ExecuteRpc))]
        public static class PhotonNetwork_ExecuteRpc_Patch
        {
            public static void Prefix(Photon.Realtime.Player __1, out Photon.Realtime.Player __state)
            {
                __state = _activeRpcSender;
                _activeRpcSender = __1;
            }

            public static void Finalizer(Photon.Realtime.Player __state)
            {
                _activeRpcSender = __state;
            }
        }

        [HarmonyPatch(typeof(SyncSoldier), nameof(SyncSoldier.UpdateSoldierLife))]
        public static class SyncSoldier_UpdateSoldierLife_Patch
        {
            public static void Prefix(SyncSoldier __instance, int __0, out int __state)
            {
                __state = int.MinValue;
                try
                {
                    Soldier s = __instance != null ? __instance.GetSoldier() : null;
                    if (s == null || s.Pointer == IntPtr.Zero)
                        return;

                    __state = s.life_total.Value;
                    if (IsPlayerCharacter(s) && __state > __0)
                    {
                        TryStampRemoteRpcAttributionForLocalPlayer(s, isFatalRpc: __0 <= 0);
                    }
                }
                catch { }
            }

            public static void Postfix(SyncSoldier __instance, int __0, int __state)
            {
                try
                {
                    Soldier s = __instance != null ? __instance.GetSoldier() : null;
                    if (s != null && s.Pointer != IntPtr.Zero && s.IsInjured)
                    {
                        MarkPlayerAttributionIncapacitated(s);
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(SyncSoldier), nameof(SyncSoldier.SyncDeath))]
        public static class SyncSoldier_SyncDeath_Patch
        {
            public static void Prefix(SyncSoldier __instance)
            {
                try
                {
                    Soldier s = __instance != null ? __instance.GetSoldier() : null;
                    if (s != null && s.Pointer != IntPtr.Zero)
                    {
                        AiCore.InvalidateSoldierOwnershipCache(s, markDead: true);
                        if (IsPlayerCharacter(s))
                            TryStampRemoteRpcAttributionForLocalPlayer(s, isFatalRpc: true);
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(Photon.Realtime.LoadBalancingClient), nameof(Photon.Realtime.LoadBalancingClient.OnEvent))]
        public static class LoadBalancingClient_OnEvent_Patch
        {
            public static void Postfix(ExitGames.Client.Photon.EventData __0)
            {
                try
                {
                    if (__0 == null || !VisionConfig.EnableMod.Value)
                    {
                        return;
                    }

                    if (__0.Code == GrenadeKickPhotonEventCode)
                    {
                        HandleRemoteGrenadeKickPhotonEvent(__0);
                        return;
                    }

                    if (__0.Code == CoopVehicleOrderPhotonEventCode)
                    {
                        HandleCoopVehicleOrderPhotonEvent(__0);
                        return;
                    }

                    if (__0.Code == CoopProtocol.FieldStabilizationEventCode)
                    {
                        HandleRemoteFieldStabilizationPhotonEvent(__0);
                        return;
                    }

                    if (__0.Code != DeathAttributionPhotonEventCode ||
                        !VisionConfig.EnableDeathScreenAttribution.Value)
                    {
                        return;
                    }

                    var arr = __0.CustomData != null
                        ? __0.CustomData.TryCast<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray>()
                        : null;
                    if (arr == null || arr.Length < 5)
                        return;

                    if (!int.TryParse(arr[0], out int viewId) || viewId <= 0)
                        return;

                    int.TryParse(arr[1], out int flags);
                    int.TryParse(arr[2], out int distMeters);
                    string weapon = arr[3] ?? "";
                    string hitDetail = arr[4] ?? "";

                    DamageAttribution attr = new DamageAttribution
                    {
                        IsSelfInflicted = (flags & 1) != 0,
                        IsFriendlyFire = (flags & 2) != 0,
                        CausedBleeding = (flags & 4) != 0,
                        WasIncapacitated = (flags & 8) != 0,
                        WeaponOrSource = weapon,
                        HitDetail = hitDetail,
                        DistanceMeters = Mathf.Max(0, distMeters),
                        Timestamp = Time.time
                    };

                    _pendingRemoteDeathByViewId[viewId] = attr;

                    Soldier cur = Soldier.CurrentControlledSoldierOrNull();
                    if (cur != null && cur.Pointer != IntPtr.Zero)
                    {
                        SyncSoldier syn = cur.soldierSyncher;
                        if (syn != null && syn.ViewID == viewId)
                        {
                            _lastDamageByVictim[cur.Pointer] = attr;
                        }
                    }

                    // If SyncDeath RPC opened DeathPanel 1-5 frames before Event 197 arrived, refresh the displayed cause immediately.
                    if (viewId == _deathPanelVictimViewId && _deathPanelVictimRef != null)
                    {
                        TryRefreshLiveDeathPanelAttribution(_deathPanelVictimRef, in attr, maxWindowSec: 3.0f);
                    }
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("Death.PhotonEv", ex);
                }
            }
        }

        private static string FormatBodyPart(BodyPartType part)
        {
            switch (part)
            {
                case BodyPartType.head:
                    return "Headshot";
                case BodyPartType.chest:
                    return "Torso";
                case BodyPartType.arm_l:
                case BodyPartType.arm_r:
                    return "Arm";
                case BodyPartType.leg_l:
                case BodyPartType.leg_r:
                    return "Leg";
                default:
                    return "Torso";
            }
        }

        private static bool IsPlayerCharacter(Soldier s)
        {
            if (s == null || s.Pointer == IntPtr.Zero)
                return false;

            if (AiCore.IsLocalPlayerSoldier(s) || PlayerController.CharacterIsPlayer(s))
                return true;

            Soldier cur = Soldier.CurrentControlledSoldierOrNull();
            return cur != null && cur.Pointer == s.Pointer;
        }

        private static bool IsDeathAttributionTarget(Soldier s)
        {
            if (IsPlayerCharacter(s))
                return true;

            return Photon.Pun.PhotonNetwork.InRoom && AiCore.IsAnyHumanPlayerSoldier(s);
        }

        private static void TryCaptureExplosionPreState(Soldier s, Vector3 expPos, float maxDistSq, ref ExplosionPatchState state)
        {
            if (s == null || s.Pointer == IntPtr.Zero)
                return;

            if ((s.GetCenterOfUnit() - expPos).sqrMagnitude > maxDistSq)
                return;

            if (!AiCore.TryEnsureArrayCapacity(ref _expPreStates, _expPreStateTop + 1, 512))
                return;

            _expPreStates[_expPreStateTop++] = new ExplosionPlayerPreState
            {
                Player = s,
                Ptr = s.Pointer,
                PreLife = s.life_total.Value,
                PreAlive = s.IsAlive,
                PreInjured = s.IsInjured,
                PreBleeding = s.isBleeding,
                HitPartRecorded = false
            };
            state.SnapCount++;
        }

        [HarmonyPatch(typeof(Corvostudio.Weapons.Explosion), nameof(Corvostudio.Weapons.Explosion.CreateExplosion))]
        public static class Explosion_CreateExplosion_Patch
        {
            public static void Prefix(Vector3 __0, float __1, float __2, float __3, Soldier __4, GameObject __5, ref HitType __6, bool __7, out ExplosionPatchState __state)
            {
                __state = new ExplosionPatchState
                {
                    PrevAttackerPtr = _activeDamageAttackerPtr,
                    PrevWeaponName = _activeExplosionWeaponName,
                    PrevIsArtillery = _activeExplosionIsArtillery,
                    PrevPos = _activeExplosionPos,
                    PrevRadius = _activeExplosionRadius,
                    PrevExpAttacker = _activeExplosionAttacker,
                    SnapStart = _expPreStateTop,
                    SnapCount = 0
                };
                try
                {
                    // __7 is canDamage; ignore non-damaging visual explosions
                    if (!__7)
                        return;
                    if (!VisionConfig.EnableMod.Value)
                    {
                        if (BehaviorTelemetry.IsEnabled && __4 != null && __4.Pointer != IntPtr.Zero)
                            _activeDamageAttackerPtr = __4.Pointer;
                        return;
                    }

                    string srcVehFac = null;
                    if (__4 != null && __4.Pointer != IntPtr.Zero)
                    {
                        VisionPatches.RecordExplosionSound(__0, __3, __4);
                        _activeDamageAttackerPtr = __4.Pointer;
                    }
                    else
                    {
                        Vehicle srcVeh = __5 != null ? (__5.GetComponent<Vehicle>() ?? __5.GetComponentInParent<Vehicle>()) : null;
                        srcVehFac = (srcVeh != null && srcVeh.Pointer != IntPtr.Zero) ? srcVeh.GetVehicleFaction() : null;
                        VisionPatches.RecordExplosionSound(__0, __3, null, srcVehFac);

                        IntPtr resolvedVehicleKillerPtr = new IntPtr(-1);
                        if (srcVeh != null &&
                            srcVeh.Pointer != IntPtr.Zero &&
                            IsOnlineScoreboardFixActive() &&
                            _localPlayerDamagedVehicles.TryGetValue(srcVeh.Pointer, out float hitTime) &&
                            (Time.time - hitTime) <= 20.0f)
                        {
                            Soldier curLocal = Soldier.CurrentControlledSoldierOrNull();
                            if (curLocal != null && curLocal.Pointer != IntPtr.Zero)
                                resolvedVehicleKillerPtr = curLocal.Pointer;
                        }
                        _activeDamageAttackerPtr = resolvedVehicleKillerPtr;
                    }

                    // Reclassify Molotov / phosphorus / incendiary grenade shatters from HitType.Explosion -> HitType.Fire
                    // BEFORE native CreateExplosion runs so tank tracks (VehicleDamageableTrackPart) are 100% immune!
                    TryReclassifyIncendiaryGrenadeExplosion(__0, __5, ref __6);

                    if (__6 == HitType.Explosion && (__3 >= 4.5f || (_activeImpactIsMortar && __3 >= 2.0f)))
                    {
                        string shellFac = (__4 != null && __4.Pointer != IntPtr.Zero) ? AiCore.GetCachedFaction(__4) : srcVehFac;
                        RecordHeavyArtilleryShellingImpact(__0, __3, shellFac, isMortar: _activeImpactIsMortar && __3 < 4.5f);
                    }

                    if (VisionConfig.EnableEmergentDecisionEngine != null && VisionConfig.EnableEmergentDecisionEngine.Value)
                    {
                        string expFac = (__4 != null && __4.Pointer != IntPtr.Zero) ? AiCore.GetCachedFaction(__4) : srcVehFac;
                        EmergentRuntimeBridge.NotifyExplosion(__0, __3, expFac, __3 >= 4.5f || __1 >= 45f);
                    }

                    if (!VisionConfig.EnableDeathScreenAttribution.Value)
                        return;

                    string expSource = "";
                    bool isOffMapArtilleryOrAir = false;

                    // 1. Check if this explosion was triggered by an impacting projectile (BulletInstance.OnHit)
                    if (_activeImpactHasContext)
                    {
                        BulletData bd = _activeImpactBulletData;
                        float cal = bd != null ? bd.caliber : 0f;
                        ShellType st = bd != null ? bd.shellType : ShellType.HE;

                        if (__4 != null && __4.IsOnVehicle())
                        {
                            Vehicle shooterVeh = __4.GetCurrentVehicle();
                            string vName = (shooterVeh != null && !string.IsNullOrWhiteSpace(shooterVeh.name))
                                ? CleanUnityObjectName(shooterVeh.name)
                                : "Vehicle";

                            if (shooterVeh != null && shooterVeh.IsAirVehicle())
                            {
                                isOffMapArtilleryOrAir = true;
                                expSource = st == ShellType.Rocket
                                    ? $"{vName} (Aircraft Rocket)"
                                    : (cal >= 45f ? $"{vName} (Aerial Bomb)" : $"{vName} ({Mathf.RoundToInt(cal)}mm Cannon)");
                            }
                            else
                            {
                                expSource = FormatVehicleWeaponName(vName, shooterVeh, bd);
                            }
                        }
                        else if (_activeImpactIsMortar)
                        {
                            if (cal >= 130f)
                            {
                                isOffMapArtilleryOrAir = true;
                                expSource = $"{Mathf.RoundToInt(cal)}mm Heavy Artillery Barrage";
                            }
                            else if (cal >= 95f)
                            {
                                isOffMapArtilleryOrAir = true;
                                expSource = $"{Mathf.RoundToInt(cal)}mm Artillery Barrage";
                            }
                            else if (cal >= 45f)
                            {
                                expSource = $"{Mathf.RoundToInt(cal)}mm Mortar Shell";
                            }
                            else
                            {
                                isOffMapArtilleryOrAir = true;
                                expSource = "Artillery / Mortar Barrage";
                            }
                        }
                        else if (__4 != null)
                        {
                            if (st == ShellType.Rocket || st == ShellType.HEAT || __4.IsATUnit())
                            {
                                string held = GetShooterWeaponOrVehicleName(__4, null);
                                string tag = st == ShellType.Rocket ? "AT Rocket" : "HEAT";
                                expSource = !string.IsNullOrEmpty(held) ? $"{held} ({tag})" : $"Anti-Tank {tag}";
                            }
                            else if (__4.hasGrenadeLauncher)
                            {
                                string held = GetShooterWeaponOrVehicleName(__4, null);
                                expSource = !string.IsNullOrEmpty(held) ? $"{held} (Rifle Grenade)" : "Rifle Grenade";
                            }
                            else if (cal >= 95f)
                            {
                                isOffMapArtilleryOrAir = true;
                                expSource = $"{Mathf.RoundToInt(cal)}mm Artillery Shell";
                            }
                            else if (cal >= 30f)
                            {
                                expSource = $"{Mathf.RoundToInt(cal)}mm HE Shell";
                            }
                        }
                        else if (cal >= 95f)
                        {
                            isOffMapArtilleryOrAir = true;
                            expSource = $"{Mathf.RoundToInt(cal)}mm Artillery Barrage";
                        }
                    }

                    // 2. Check ignoreHittable (__5) for thrown ItemGrenade or exploding Vehicle
                    if (string.IsNullOrEmpty(expSource) && __5 != null)
                    {
                        ItemGrenade gren = __5.GetComponent<ItemGrenade>();
                        if (gren == null)
                            gren = __5.GetComponentInParent<ItemGrenade>();

                        if (gren != null && !string.IsNullOrWhiteSpace(gren.name))
                        {
                            string gName = CleanUnityObjectName(gren.name);
                            string gType = gren.grenadeType == GrenadeType.ATGrenade
                                ? "AT Grenade"
                                : (gren.grenadeType == GrenadeType.phosporusGrenade ? "White Phosphorus" : "Frag Grenade");
                            expSource = gName.IndexOf("Grenade", StringComparison.OrdinalIgnoreCase) >= 0
                                ? gName
                                : $"{gName} ({gType})";
                        }
                        else
                        {
                            Vehicle expVeh = __5.GetComponentInParent<Vehicle>();
                            if (expVeh != null && !string.IsNullOrWhiteSpace(expVeh.name))
                                expSource = $"{CleanUnityObjectName(expVeh.name)} (Vehicle Detonation)";
                        }
                    }

                    // 3. Fallback classification by responsible unit & blast parameters
                    if (string.IsNullOrEmpty(expSource))
                    {
                        if (__4 != null && __4.IsOnVehicle())
                        {
                            Vehicle shooterVeh = __4.GetCurrentVehicle();
                            if (shooterVeh != null && !string.IsNullOrWhiteSpace(shooterVeh.name))
                            {
                                string vName = CleanUnityObjectName(shooterVeh.name);
                                if (shooterVeh.IsAirVehicle())
                                {
                                    isOffMapArtilleryOrAir = true;
                                    expSource = $"{vName} (Aerial Bomb / Rocket)";
                                }
                                else
                                {
                                    expSource = $"{vName} (HE Shell)";
                                }
                            }
                            else
                            {
                                expSource = "Vehicle HE Shell";
                            }
                        }
                        else if (__4 == null)
                        {
                            if (__3 >= 8f)
                            {
                                isOffMapArtilleryOrAir = true;
                                expSource = "Artillery Barrage";
                            }
                            else
                            {
                                expSource = "Landmine / Explosive";
                            }
                        }
                        else
                        {
                            // __2 is maxPenetration: >= 30f on a thrown explosive indicates an AT Grenade or Satchel Charge
                            if (__2 >= 30f)
                            {
                                expSource = "Anti-Tank Grenade / Satchel";
                            }
                            else
                            {
                                expSource = "Frag Grenade";
                            }
                        }
                    }

                    _activeExplosionWeaponName = expSource;
                    _activeExplosionIsArtillery = isOffMapArtilleryOrAir || (__4 == null);
                    _activeExplosionPos = __0;
                    _activeExplosionRadius = __3;
                    _activeExplosionAttacker = __4;

                    // Capture pre-blast HP/state instead of blindly stamping attribution before damage occurs.
                    // Actual attribution is written only when BodyPart.HitPart or Postfix confirms real damage.
                    float maxCapDist = Mathf.Max(22f, __3 * 4.5f);
                    float maxCapDistSq = maxCapDist * maxCapDist;

                    Soldier localPlayer = Soldier.CurrentControlledSoldierOrNull();
                    IntPtr localPlayerPtr = (localPlayer != null && localPlayer.Pointer != IntPtr.Zero) ? localPlayer.Pointer : IntPtr.Zero;
                    if (localPlayerPtr != IntPtr.Zero)
                    {
                        TryCaptureExplosionPreState(localPlayer, __0, maxCapDistSq, ref __state);
                    }

                    if (Photon.Pun.PhotonNetwork.InRoom)
                    {
                        AiCore.EnsureWorldSnapshot();
                        int count = AiCore.WorldSoldierCount;
                        var soldiers = AiCore.WorldSoldiers;
                        for (int i = 0; i < count; i++)
                        {
                            ref AiCore.SoldierSnapshot ss = ref soldiers[i];
                            if (ss.Ref != null && ss.Ptr != IntPtr.Zero && ss.Ptr != localPlayerPtr && IsDeathAttributionTarget(ss.Ref))
                            {
                                TryCaptureExplosionPreState(ss.Ref, __0, maxCapDistSq, ref __state);
                            }
                        }
                    }
                }
                catch { }
            }

            public static void Postfix(ExplosionPatchState __state)
            {
                try
                {
                    if (__state.SnapCount > 0 &&
                        VisionConfig.EnableMod.Value &&
                        VisionConfig.EnableDeathScreenAttribution.Value &&
                        !string.IsNullOrEmpty(_activeExplosionWeaponName))
                    {
                        int end = Mathf.Min(_expPreStateTop, __state.SnapStart + __state.SnapCount);
                        for (int i = __state.SnapStart; i < end; i++)
                        {
                            ref ExplosionPlayerPreState snap = ref _expPreStates[i];
                            if (snap.HitPartRecorded || snap.Player == null || snap.Player.Pointer == IntPtr.Zero)
                                continue;

                            Soldier p = snap.Player;
                            bool tookRealDamage = (snap.PreAlive && !p.IsAlive) ||
                                                  (!snap.PreInjured && p.IsInjured) ||
                                                  (p.life_total.Value < snap.PreLife) ||
                                                  (!snap.PreBleeding && p.isBleeding);
                            if (!tookRealDamage)
                                continue;

                            DamageAttribution stamped = StampExplosionPlayerAttribution(
                                p,
                                _activeExplosionPos,
                                _activeExplosionRadius,
                                _activeExplosionAttacker,
                                _activeExplosionIsArtillery,
                                _activeExplosionWeaponName);

                            if (!p.IsAlive)
                            {
                                TryRefreshLiveDeathPanelAttribution(p, in stamped, maxWindowSec: 1.5f);
                            }
                        }
                    }
                }
                catch { }
                finally
                {
                    if (_expPreStateTop > __state.SnapStart)
                        Array.Clear(_expPreStates, __state.SnapStart, _expPreStateTop - __state.SnapStart);
                    _expPreStateTop = __state.SnapStart;
                    _activeExplosionWeaponName = __state.PrevWeaponName;
                    _activeExplosionIsArtillery = __state.PrevIsArtillery;
                    _activeExplosionPos = __state.PrevPos;
                    _activeExplosionRadius = __state.PrevRadius;
                    _activeExplosionAttacker = __state.PrevExpAttacker;
                    _activeDamageAttackerPtr = __state.PrevAttackerPtr;
                }
            }
        }

        public static int FlamethrowerTankRupturesCount;
        private static bool _inFlamethrowerTankRupture;

        private static string ResolveFlamethrowerFirePrefab(Soldier victim)
        {
            try
            {
                if (AiCore.IsUnityAlive(victim))
                {
                    GenericGun held = victim.GetHeldGun();
                    if (AiCore.IsUnityAlive(held) && held.isFlamethrower)
                    {
                        BulletData bd = held.GetBulletData();
                        if (bd != null && !string.IsNullOrEmpty(bd.explosion_particle_prefab))
                            return bd.explosion_particle_prefab;
                    }

                    if (victim.inventory != null &&
                        victim.inventory.inventory != null &&
                        victim.inventory.inventory.items != null)
                    {
                        var items = victim.inventory.inventory.items;
                        for (int i = 0; i < items.Count; i++)
                        {
                            var item = items[i];
                            if (item == null)
                                continue;
                            GenericGun gun = item.TryCast<GenericGun>();
                            if (AiCore.IsUnityAlive(gun) && gun.isFlamethrower)
                            {
                                BulletData bd = gun.GetBulletData();
                                if (bd != null && !string.IsNullOrEmpty(bd.explosion_particle_prefab))
                                    return bd.explosion_particle_prefab;
                            }
                        }
                    }
                }
            }
            catch { }

            return CachedVanillaFireImpactPrefabName;
        }

        internal static bool ExecuteFlamethrowerTankRupture(Soldier victim, Vector3 rupturePos, Soldier shooter)
        {
            if (_inFlamethrowerTankRupture || !AiCore.IsUnityAlive(victim))
                return false;

            AiCore.SoldierFastHandles vh = AiCore.GetOrCreateSoldierHandles(victim);
            if (vh == null || vh.Combat.FuelTankRuptured)
                return false;

            vh.Combat.FuelTankRuptured = true;
            FlamethrowerTankRupturesCount++;
            _inFlamethrowerTankRupture = true;
            try
            {
                Soldier validShooter = AiCore.IsUnityAlive(shooter) ? shooter : null;
                string firePrefab = ResolveFlamethrowerFirePrefab(victim);

                Corvostudio.Weapons.Explosion.CreateExplosion(
                    rupturePos,
                    115f,
                    15f,
                    3.2f,
                    validShooter,
                    null,
                    HitType.Fire,
                    true);

                try
                {
                    ResourcesManager.ExplosionDecal(rupturePos, 2.2f);
                }
                catch { }

                bool spawnedPrefabFlame = false;
                if (!string.IsNullOrEmpty(firePrefab))
                {
                    try
                    {
                        Soldier capturedShooter = validShooter;
                        var cb = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action<GameObject>>(
                            new Action<GameObject>(hitfx =>
                            {
                                try
                                {
                                    if (!AiCore.IsUnityAlive(hitfx))
                                        return;
                                    Flame f = hitfx.GetComponent(Il2CppType.Of<Flame>())?.TryCast<Flame>();
                                    if (AiCore.IsUnityAlive(f))
                                    {
                                        f.shooter = capturedShooter;
                                        f.damageRadius = 2.4f;
                                        f.damageDuration = 4.5f;
                                        f.damagePerRefresh = 22f;
                                        f.refreshTime = 0.75f;
                                        f.canEnd = true;
                                    }
                                }
                                catch { }
                            }));
                        string fireBundle = (!string.IsNullOrEmpty(CachedVanillaFireImpactBundleName) &&
                                             string.Equals(firePrefab, CachedVanillaFireImpactPrefabName, StringComparison.OrdinalIgnoreCase))
                            ? CachedVanillaFireImpactBundleName
                            : (firePrefab.StartsWith("explosion_", StringComparison.OrdinalIgnoreCase) ? "er2fxs" : "er2bundle");
                        ResourcesManager.PlayImpactEffect(
                            rupturePos,
                            Quaternion.identity,
                            firePrefab,
                            false,
                            true,
                            fireBundle,
                            300,
                            true,
                            cb);
                        spawnedPrefabFlame = true;
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log?.LogWarning($"[FlamethrowerRupture] PlayImpactEffect('{firePrefab}') failed: {ex.Message}");
                    }
                }

                // Always guarantee a short-lived burning ground patch even if no fire prefab name was cached.
                if (!spawnedPrefabFlame)
                {
                    try
                    {
                        GameObject fireGo = new GameObject("BH_FlameTankFire");
                        fireGo.transform.position = rupturePos;
                        Flame f = fireGo.AddComponent<Flame>();
                        if (AiCore.IsUnityAlive(f))
                        {
                            f.refreshTime = 0.75f;
                            f.damagePerRefresh = 22f;
                            f.damageRadius = 2.4f;
                            f.damageDuration = 4.5f;
                            f.canEnd = true;
                            f.shooter = validShooter;
                        }
                        UnityEngine.Object.Destroy(fireGo, 6.0f);
                    }
                    catch { }
                }

                string victimName = victim.name ?? "soldier";
                string shooterName = validShooter != null ? (validShooter.name ?? "shooter") : "none";
                Plugin.Log?.LogInfo($"[FlamethrowerRupture] Triggered carrier={victimName} shooter={shooterName} pos=({rupturePos.x:F1},{rupturePos.y:F1},{rupturePos.z:F1}) prefab={(string.IsNullOrEmpty(firePrefab) ? "<fallback>" : firePrefab)} count={FlamethrowerTankRupturesCount}");
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[FlamethrowerRupture] Failed: {ex.Message}");
                return false;
            }
            finally
            {
                _inFlamethrowerTankRupture = false;
            }
        }

        internal static bool TryBenchSmokeFlamethrowerRupture(Soldier victim, Soldier shooter)
        {
            if (!AiCore.IsUnityAlive(victim) || !victim.IsFlamethrowerCarrier())
                return false;

            Transform vTr = victim.transform;
            Vector3 pos = AiCore.IsUnityAlive(vTr)
                ? AiCore.FastGetPosition(vTr) + Vector3.up * 1.15f - AiCore.FastGetForward(vTr) * 0.25f
                : Vector3.zero;
            return ExecuteFlamethrowerTankRupture(victim, pos, shooter);
        }

        public struct BulletDamagePatchState
        {
            public Soldier BotCalloutVictim;
            public Soldier PlayerAttrVictim;
            public IntPtr PlayerAttrVictimPtr;
            public IntPtr PrevAttackerPtr;
            public bool IsDirectBodyOrHelmet;
            public int PreLife;
            public bool PreAlive;
            public bool PreInjured;
            public bool PreDead;
            public bool PreBleeding;
            public bool HadPrevAttr;
            internal DamageAttribution PrevAttr;
            internal DamageAttribution WrittenAttr;
            public bool PrevAllowDisguisedFF;
            public Soldier DisguiseCheckVictim;
            public int DisguisePreLife;
            public bool DisguisePreAlive;
            public Soldier FlameCheckVictim;
            public Vector3 FlameCheckHitPos;
            public int FlameCheckPreLife;
            public bool FlameCheckPreAlive;
            public bool FlameCheckPreInjured;
            public bool FlameCheckPreBleeding;
            public Soldier WitnessVictim;
            public Vector3 WitnessOrigin;
            public bool WitnessHasOrigin;
            public bool WitnessPreAlive;
            public bool WitnessPreInjured;
        }

        [HarmonyPatch(typeof(Bullet), nameof(Bullet.BulletDamage))]
        [CompatDomain(CompatYieldFlags.RealisticVehicleArmor)]
        [CompatDomain(CompatYieldFlags.FlamethrowerTankRupture)]
        public static class Bullet_BulletDamage_Patch
        {
            public static bool Prefix(
                ImpactSpecifier __0,
                BulletData __1,
                Vector3 __2,
                int __3,
                Soldier __4,
                ref Creature __result,
                out BulletDamagePatchState __state)
            {
                __state = new BulletDamagePatchState
                {
                    PrevAttackerPtr = _activeDamageAttackerPtr,
                    PrevAllowDisguisedFF = AiCore.AllowDisguisedFriendlyFireDamage
                };
                try
                {
                    if (ReferenceEquals(__0, null) || __0.Pointer == IntPtr.Zero)
                        return true;

                    bool hasAttacker = AiCore.IsUnityAlive(__4);
                    IntPtr attackerPtr = hasAttacker ? __4.Pointer : IntPtr.Zero;
                    if (!VisionConfig.EnableMod.Value)
                    {
                        if (BehaviorTelemetry.IsEnabled && attackerPtr != IntPtr.Zero)
                            _activeDamageAttackerPtr = attackerPtr;
                        return true;
                    }
                    if (attackerPtr != IntPtr.Zero)
                        _activeDamageAttackerPtr = attackerPtr;
                    else if (__state.PrevAttackerPtr == IntPtr.Zero)
                        _activeDamageAttackerPtr = IntPtr.Zero;

                    bool hasBullet = !ReferenceEquals(__1, null) && __1.Pointer != IntPtr.Zero;
                    float now = AiCore.FastTime;

                    Soldier victim = null;
                    VehicleDamagablePart hitVehiclePart = null;
                    string hitDetail = "Torso";
                    bool isDirectBodyOrHelmetHit = false;

                    BodyPart bp = __0.TryCast<BodyPart>();
                    if (AiCore.IsUnityAlive(bp) && AiCore.IsUnityAlive(bp.unit))
                    {
                        victim = bp.unit.TryCast<Soldier>();
                        hitDetail = FormatBodyPart(bp.bodyPart);
                        isDirectBodyOrHelmetHit = true;
                    }
                    else
                    {
                        ItemHelmet helmet = __0.TryCast<ItemHelmet>();
                        if (AiCore.IsUnityAlive(helmet) && AiCore.IsUnityAlive(helmet.User))
                        {
                            victim = helmet.User;
                            hitDetail = "Headshot (Helmet)";
                            isDirectBodyOrHelmetHit = true;
                        }
                        else
                        {
                            hitVehiclePart = __0.TryCast<VehicleDamagablePart>();
                            if (AiCore.IsUnityAlive(hitVehiclePart) && AiCore.IsUnityAlive(hitVehiclePart.rootVeh))
                            {
                                Vehicle targetVeh = hitVehiclePart.rootVeh;
                                Soldier vehOccupant = null;
                                Soldier curPlayer = Soldier.CurrentControlledSoldierOrNull();
                                Vehicle curPlayerVeh = (AiCore.IsUnityAlive(curPlayer) && curPlayer.IsOnVehicle()) ? curPlayer.GetCurrentVehicle() : null;
                                if (AiCore.IsUnityAlive(curPlayerVeh) && curPlayerVeh.Pointer == targetVeh.Pointer)
                                {
                                    vehOccupant = curPlayer;
                                }
                                else if (Photon.Pun.PhotonNetwork.InRoom)
                                {
                                    var seats = targetVeh.seats;
                                    if (seats != null)
                                    {
                                        for (int si = 0; si < seats.Length; si++)
                                        {
                                            Seats seat = seats[si];
                                            if (!ReferenceEquals(seat, null) && seat.Pointer != IntPtr.Zero && seat.hasUnitSet && AiCore.IsUnityAlive(seat.unitSet) && seat.unitSet.IsAlive && IsDeathAttributionTarget(seat.unitSet))
                                            {
                                                vehOccupant = seat.unitSet;
                                                break;
                                            }
                                        }
                                    }
                                }

                                if (AiCore.IsUnityAlive(vehOccupant))
                                {
                                    // Ignore harmless non-penetrating small-arms ricochets and non-explosive friendly hull hits
                                    // so stray SMG/rifle pings on tank armor never overwrite _lastDamageByVictim with "Vehicle Hit".
                                    bool fromExp = !string.IsNullOrEmpty(_activeExplosionWeaponName);
                                    bool sameFactionBullet = !fromExp &&
                                                             hasAttacker &&
                                                             AiCore.AreSameSideFactions(AiCore.GetCachedFaction(__4), AiCore.GetCachedFaction(vehOccupant));
                                    bool canThreatenArmor = fromExp ||
                                                            !hasBullet ||
                                                            __1.IsHe() ||
                                                            __1.IsFire() ||
                                                            __1.explosion_penetration > 2.0f ||
                                                            __1.mmPenetration > hitVehiclePart.armorThickness;
                                    if (!sameFactionBullet && canThreatenArmor)
                                    {
                                        victim = vehOccupant;
                                        hitDetail = "Vehicle Hit";
                                    }
                                }
                            }
                        }
                    }

                    bool hasVictim = AiCore.IsUnityAlive(victim);

                    // Enclosed Armored Ground Vehicle Crew Protection:
                    // Stop small-arms bullets (<12mm / non-AP / non-HE / non-Fire) from killing buttoned-up crewmen
                    // (!seat.showUnitSet) inside intact armored hulls via BodyPart/Helmet collider clipping or
                    // point-blank friendly/enemy muzzles poking inside the outer hull collider.
                    if (ModCompat.IsEnabled(VisionConfig.EnableRealisticVehicleArmorAndTopAttack, CompatYieldFlags.RealisticVehicleArmor) &&
                        isDirectBodyOrHelmetHit &&
                        hasVictim &&
                        victim.IsOnVehicle() &&
                        string.IsNullOrEmpty(_activeExplosionWeaponName) &&
                        !ActiveCrewSpallContext)
                    {
                        Vehicle groundVeh = victim.GetCurrentVehicle();
                        if (AiCore.IsUnityAlive(groundVeh) &&
                            !groundVeh.IsAirVehicle() &&
                            !groundVeh.IsCoverDestroyed())
                        {
                            float effArmor = GetEffectiveVehicleExplosionArmor(groundVeh);
                            if (effArmor >= 8.0f &&
                                (!hasBullet ||
                                 (!__1.IsHe() &&
                                  !__1.IsFlak() &&
                                  !__1.IsFire() &&
                                  __1.explosion_penetration < 5.0f &&
                                  __1.mmPenetration < AiCore.Max(12.0f, effArmor))) &&
                                IsSoldierInEnclosedVehicleSeat(groundVeh, victim))
                            {
                                EnclosedCrewBulletClipsBlockedCount++;
                                __result = null;
                                return false;
                            }
                        }
                    }

                    // Realistic Airplane Canopy vs. Armored Belly/Seat Pan Protection:
                    // Allow direct canopy/window BodyPart & Helmet hits from level/above (dogfighting aircraft,
                    // open cockpits) and from heavy .50 cal+ rounds (>= 12.5mm), while stopping rifle-caliber
                    // ground fire (< 12.5mm, non-HE, non-Flak) coming up from steep below through the floor/engine.
                    if (isDirectBodyOrHelmetHit &&
                        hasVictim &&
                        victim.IsOnVehicle() &&
                        hasBullet &&
                        !__1.IsHe() &&
                        !__1.IsFlak() &&
                        __1.caliber < 12.5f &&
                        string.IsNullOrEmpty(_activeExplosionWeaponName))
                    {
                        Vehicle victimVeh = victim.GetCurrentVehicle();
                        if (AiCore.IsUnityAlive(victimVeh) &&
                            victimVeh.IsAirVehicle() &&
                            !victimVeh.IsCoverDestroyed() &&
                            !victimVeh.IsDisabled())
                        {
                            bool fromSteepBelow = _activeImpactHasContext &&
                                                  AiCore.VecSqrMag(in _activeImpactDirection) > 0.001f &&
                                                  _activeImpactDirection.y > 0.30f;

                            if (!fromSteepBelow && !_activeImpactHasContext && hasAttacker)
                            {
                                Transform attTrPre = __4.transform;
                                Transform vicTrPre = victim.transform;
                                if (AiCore.IsUnityAlive(attTrPre) && AiCore.IsUnityAlive(vicTrPre))
                                {
                                    Vehicle shooterVeh = __4.IsOnVehicle() ? __4.GetCurrentVehicle() : null;
                                    bool shooterAirborne = AiCore.IsUnityAlive(shooterVeh) && shooterVeh.IsAirVehicle();
                                    if (!shooterAirborne && (AiCore.FastGetPosition(vicTrPre).y - AiCore.FastGetPosition(attTrPre).y) >= 15.0f)
                                        fromSteepBelow = true;
                                }
                            }

                            if (fromSteepBelow)
                            {
                                AirplanePilotMgHitsBlockedCount++;
                                __result = null;
                                return false;
                            }
                        }
                    }

                    // Attribute direct local-player hits & vehicle hits (runs only after armor/airplane blocks pass)
                    if (IsOnlineScoreboardFixActive() && hasAttacker && IsPlayerCharacter(__4))
                    {
                        if (isDirectBodyOrHelmetHit && hasVictim)
                        {
                            TagVictimDamagedByLocalPlayer(__4, victim, hasBullet && __1.IsFire());
                        }
                        else if (AiCore.IsUnityAlive(hitVehiclePart) && AiCore.IsUnityAlive(hitVehiclePart.rootVeh))
                        {
                            RecordLocalPlayerDamagedVehicle(hitVehiclePart.rootVeh.Pointer);
                        }
                    }

                    // Track pre-hit alive enemy victim for AI Bot Kill Callouts (VoiceClip.enemyDown — "I got him!")
                    if (isDirectBodyOrHelmetHit &&
                        VisionConfig.EnableTacticalVoiceCallouts.Value &&
                        hasVictim &&
                        victim.IsAlive &&
                        hasAttacker &&
                        AiCore.IsLocallyOwnedBot(__4) &&
                        !AiCore.AreSameSideFactions(AiCore.GetCachedFaction(__4), AiCore.GetCachedFaction(victim)))
                    {
                        __state.BotCalloutVictim = victim;
                    }

                    // Trigger nearby cross-squad witness suppression & cover replanning whenever any friendly soldier takes a hit
                    if (isDirectBodyOrHelmetHit &&
                        hasVictim &&
                        victim.IsAlive &&
                        __3 > 0)
                    {
                        Transform attTrHit = hasAttacker ? __4.transform : null;
                        bool hasOrigin = AiCore.IsUnityAlive(attTrHit);
                        Vector3 origin = hasOrigin ? AiCore.FastGetPosition(attTrHit) : __2;
                        bool hasExpCtx = !string.IsNullOrEmpty(_activeExplosionWeaponName);
                        bool attOnVeh = hasAttacker && __4.IsOnVehicle();
                        bool isFireBul = hasBullet && __1.IsFire();
                        bool isHeOrFlakBul = hasBullet && (__1.IsHe() || __1.IsFlak());
                        float bulCal = hasBullet ? __1.caliber : 0f;
                        bool attIsMg = false;
                        if (hasAttacker && !attOnVeh && !hasExpCtx)
                        {
                            AiCore.SoldierFastHandles attH = AiCore.GetOrCreateSoldierHandles(__4);
                            attIsMg = attH != null ? attH.CachedIsGunner : (__4.hasMg || __4.IsGunner());
                        }
                        byte hitKind = 1;
                        if (attOnVeh)
                            hitKind = 2;
                        else if (hasExpCtx || isHeOrFlakBul || isFireBul || bulCal >= 20f)
                            hitKind = 3;
                        byte hitCause = CombatAndSupportPolicy.ClassifyBotDeathCause(
                            hasExpCtx,
                            _activeExplosionIsArtillery,
                            _activeExplosionWeaponName,
                            attOnVeh,
                            isFireBul,
                            isHeOrFlakBul,
                            bulCal,
                            attIsMg);
                        Transform vicTrHit = victim.transform;
                        float hitDist = (hasOrigin && AiCore.IsUnityAlive(vicTrHit))
                            ? AiCore.VecDist(AiCore.FastGetPosition(vicTrHit), in origin)
                            : -1f;
                        EmergentRuntimeBridge.RecordLastHitContext(victim, hitKind, hitDist, now, hitCause);
                        bool enemyHit = hasAttacker &&
                                        victim.Pointer != __4.Pointer &&
                                        !AiCore.AreSameSideFactions(AiCore.GetCachedFaction(__4), AiCore.GetCachedFaction(victim));
                        if (enemyHit)
                        {
                            AiCore.SoldierFastHandles vicH = AiCore.GetOrCreateSoldierHandles(victim);
                            if (vicH != null)
                            {
                                vicH.Combat.LastAttackerSoldier = __4;
                                vicH.Combat.LastAttackerTime = now;
                            }
                            __state.WitnessVictim = victim;
                            __state.WitnessOrigin = origin;
                            __state.WitnessHasOrigin = hasOrigin;
                            __state.WitnessPreAlive = victim.IsAlive;
                            __state.WitnessPreInjured = victim.IsInjured;
                        }
                        NotifyFriendlyHitOrCasualty(victim, origin, hasOrigin, isFatalOrDown: false, killer: enemyHit ? __4 : null);

                        if (!_inFlamethrowerTankRupture &&
                            ModCompat.IsEnabled(VisionConfig.EnableFlamethrowerTankRupture, CompatYieldFlags.FlamethrowerTankRupture) &&
                            !VisionConfig.EnableVanillaPvpMode.Value &&
                            AiCore.IsUnityAlive(bp) &&
                            victim.IsFlamethrowerCarrier())
                        {
                            AiCore.SoldierFastHandles vicFlameH = AiCore.GetOrCreateSoldierHandles(victim);
                            if (vicFlameH != null && !vicFlameH.Combat.FuelTankRuptured)
                            {
                                BodyPartType resolvedPart = bp.bodyPart == BodyPartType.auto_detect
                                    ? bp.GetNearestBodyPart(__2)
                                    : bp.bodyPart;
                                if (resolvedPart == BodyPartType.chest)
                                {
                                    Transform vicTrFlame = victim.transform;
                                    Transform chestTr = bp.transform;
                                    if (AiCore.IsUnityAlive(vicTrFlame))
                                    {
                                        Vector3 chestCenter = AiCore.IsUnityAlive(chestTr)
                                            ? AiCore.FastGetPosition(chestTr)
                                            : AiCore.FastGetPosition(vicTrFlame) + Vector3.up * 1.15f;
                                        Vector3 vicFwd = AiCore.FastGetForward(vicTrFlame);
                                        if (CombatAndSupportPolicy.IsRearChestFlamethrowerHit(
                                                true,
                                                __2.x - chestCenter.x,
                                                __2.z - chestCenter.z,
                                                vicFwd.x,
                                                vicFwd.z))
                                        {
                                            __state.FlameCheckVictim = victim;
                                            __state.FlameCheckHitPos = __2;
                                            __state.FlameCheckPreLife = victim.life_total.Value;
                                            __state.FlameCheckPreAlive = victim.IsAlive;
                                            __state.FlameCheckPreInjured = victim.IsInjured;
                                            __state.FlameCheckPreBleeding = victim.isBleeding;
                                        }
                                    }
                                }
                            }
                        }
                    }

                    if (AiCore.HasAnyDisguisedHuman &&
                        VisionConfig.EnableEnemyUniformDisguise != null &&
                        VisionConfig.EnableEnemyUniformDisguise.Value &&
                        hasVictim &&
                        hasAttacker)
                    {
                        if (AiCore.IsNonSquadSameFactionAttackingDisguisedHuman(__4, victim))
                        {
                            AiCore.AllowDisguisedFriendlyFireDamage = true;
                        }
                        else if (AiCore.IsDisguisedHumanSoldier(__4) &&
                                 !AiCore.AreSameSideFactions(AiCore.GetCachedFaction(__4), AiCore.GetCachedFaction(victim)))
                        {
                            __state.DisguiseCheckVictim = victim;
                            __state.DisguisePreLife = victim.life_total.Value;
                            __state.DisguisePreAlive = victim.IsAlive;
                        }
                    }

                    if (!VisionConfig.EnableDeathScreenAttribution.Value ||
                        !hasVictim ||
                        victim.IsDead ||
                        (!victim.IsAlive && !victim.IsInjured) ||
                        !IsDeathAttributionTarget(victim))
                    {
                        return true;
                    }

                    if (isDirectBodyOrHelmetHit &&
                        hasAttacker &&
                        !BodyPart.AllowDamage(AiCore.GetCachedFaction(__4), victim.faction))
                    {
                        return true;
                    }

                    bool fromExplosion = !string.IsNullOrEmpty(_activeExplosionWeaponName);
                    string expWeaponName = _activeExplosionWeaponName;
                    int preservedDistMeters = -1;

                    // If a flying shrapnel BulletInstance from an explosion hits a few frames after CreateExplosion returned,
                    // preserve the explosion's WeaponOrSource instead of overwriting it with the shooter's holstered sidearm.
                    if (!fromExplosion &&
                        (!hasBullet || __1.IsHe() || __1.caliber <= 0f) &&
                        _lastDamageByVictim.TryGetValue(victim.Pointer, out DamageAttribution recentAttr) &&
                        (now - recentAttr.Timestamp) <= 0.45f &&
                        (string.Equals(recentAttr.HitDetail, "Direct Blast", StringComparison.Ordinal) ||
                         string.Equals(recentAttr.HitDetail, "Blast Wave", StringComparison.Ordinal) ||
                         recentAttr.HitDetail.StartsWith("Shrapnel", StringComparison.Ordinal)))
                    {
                        fromExplosion = true;
                        expWeaponName = recentAttr.WeaponOrSource;
                        preservedDistMeters = recentAttr.DistanceMeters;
                    }

                    string weaponOrSource = fromExplosion
                        ? expWeaponName
                        : GetShooterWeaponOrVehicleName(__4, __1);

                    if (fromExplosion)
                    {
                        hitDetail = hitDetail.StartsWith("Headshot", StringComparison.Ordinal)
                            ? $"Shrapnel {hitDetail}"
                            : $"Shrapnel ({hitDetail})";
                    }

                    IntPtr victimPtr = victim.Pointer;
                    bool isSelf = hasAttacker && attackerPtr == victimPtr;
                    string vicFac = AiCore.GetCachedFaction(victim);
                    string attFac = hasAttacker ? AiCore.GetCachedFaction(__4) : null;
                    bool isFF = hasAttacker &&
                                !isSelf &&
                                !string.IsNullOrEmpty(attFac) &&
                                !string.IsNullOrEmpty(vicFac) &&
                                AiCore.AreSameSideFactions(attFac, vicFac);

                    // Note: __3 in Bullet.BulletDamage is int damage, NOT distance; always compute distance in meters
                    int distMeters;
                    if (preservedDistMeters >= 0)
                    {
                        distMeters = preservedDistMeters;
                    }
                    else if (_activeExplosionIsArtillery)
                    {
                        Vector3 vicCenter = victim.GetCenterOfUnit();
                        distMeters = AiCore.RoundToInt(AiCore.VecDist(in __2, in vicCenter));
                    }
                    else if (hasAttacker && !isSelf)
                    {
                        Vector3 attCenter = __4.GetCenterOfUnit();
                        Vector3 vicCenter = victim.GetCenterOfUnit();
                        distMeters = AiCore.RoundToInt(AiCore.VecDist(in attCenter, in vicCenter));
                    }
                    else
                    {
                        Vector3 vicCenter = victim.GetCenterOfUnit();
                        distMeters = AiCore.RoundToInt(AiCore.VecDist(in __2, in vicCenter));
                    }

                    DamageAttribution bulletAttr = new DamageAttribution
                    {
                        IsSelfInflicted = isSelf,
                        IsFriendlyFire = isFF,
                        WeaponOrSource = !string.IsNullOrEmpty(weaponOrSource) ? weaponOrSource : (_activeExplosionIsArtillery ? "Artillery / Mortar Barrage" : "Enemy Fire"),
                        HitDetail = hitDetail,
                        DistanceMeters = distMeters < 0 ? 0 : distMeters,
                        Timestamp = now,
                        CausedBleeding = victim.isBleeding
                    };

                    __state.PlayerAttrVictim = victim;
                    __state.PlayerAttrVictimPtr = victimPtr;
                    __state.IsDirectBodyOrHelmet = isDirectBodyOrHelmetHit;
                    __state.PreLife = victim.life_total.Value;
                    __state.PreAlive = victim.IsAlive;
                    __state.PreInjured = victim.IsInjured;
                    __state.PreDead = victim.IsDead;
                    __state.PreBleeding = victim.isBleeding;
                    __state.HadPrevAttr = _lastDamageByVictim.TryGetValue(victimPtr, out __state.PrevAttr);
                    __state.WrittenAttr = bulletAttr;

                    RecordPlayerDamageAttribution(victim, bulletAttr, onlyIfNoRecentDetailed: false, sendRemote: false);

                    // Also stamp any additional human crewmates sharing a struck vehicle hull in Co-op.
                    if (!isDirectBodyOrHelmetHit &&
                        AiCore.IsUnityAlive(hitVehiclePart) &&
                        AiCore.IsUnityAlive(hitVehiclePart.rootVeh) &&
                        Photon.Pun.PhotonNetwork.InRoom)
                    {
                        var seats = hitVehiclePart.rootVeh.seats;
                        if (seats != null)
                        {
                            for (int si = 0; si < seats.Length; si++)
                            {
                                Seats seat = seats[si];
                                if (!ReferenceEquals(seat, null) &&
                                    seat.Pointer != IntPtr.Zero &&
                                    seat.hasUnitSet &&
                                    AiCore.IsUnityAlive(seat.unitSet) &&
                                    seat.unitSet.Pointer != victimPtr &&
                                    seat.unitSet.IsAlive &&
                                    IsDeathAttributionTarget(seat.unitSet))
                                {
                                    RecordPlayerDamageAttribution(seat.unitSet, bulletAttr, onlyIfNoRecentDetailed: false);
                                }
                            }
                        }
                    }
                }
                catch { }

                return true;
            }

            public static void Postfix(BulletData __1, Soldier __4, Creature __result, BulletDamagePatchState __state)
            {
                if (BehaviorTelemetry.IsEnabled &&
                    !ReferenceEquals(__result, null) &&
                    __result.Pointer != IntPtr.Zero &&
                    AiCore.IsUnityAlive(__4))
                {
                    Soldier victimSoldier = __result.TryCast<Soldier>();
                    if (victimSoldier != null)
                        BehaviorTelemetry.RecordFriendlyFireHit(victimSoldier, __4, __1);
                }
                _activeDamageAttackerPtr = __state.PrevAttackerPtr;
                AiCore.AllowDisguisedFriendlyFireDamage = __state.PrevAllowDisguisedFF;

                try
                {
                    Soldier dVictim = __state.DisguiseCheckVictim;
                    if (dVictim != null &&
                        dVictim.Pointer != IntPtr.Zero &&
                        __4 != null &&
                        __4.Pointer != IntPtr.Zero &&
                        (dVictim.life_total.Value < __state.DisguisePreLife || (__state.DisguisePreAlive && !dVictim.IsAlive)))
                    {
                        AiCore.NotifyDisguisedPlayerHarmedEnemy(__4, Time.time);
                    }
                }
                catch { }

                try
                {
                    Soldier attrVictim = __state.PlayerAttrVictim;
                    if (__state.PlayerAttrVictimPtr != IntPtr.Zero && attrVictim != null && attrVictim.Pointer != IntPtr.Zero)
                    {
                        bool confirmed = !__state.IsDirectBodyOrHelmet ||
                                         (__state.PreAlive && !attrVictim.IsAlive) ||
                                         (!__state.PreInjured && attrVictim.IsInjured) ||
                                         (!__state.PreDead && attrVictim.IsDead) ||
                                         (attrVictim.life_total.Value < __state.PreLife) ||
                                         (!__state.PreBleeding && attrVictim.isBleeding);

                        if (!confirmed)
                        {
                            if (__state.HadPrevAttr)
                                _lastDamageByVictim[__state.PlayerAttrVictimPtr] = __state.PrevAttr;
                            else
                                _lastDamageByVictim.Remove(__state.PlayerAttrVictimPtr);
                        }
                        else
                        {
                            DamageAttribution finalAttr = __state.WrittenAttr;
                            bool attrMutated = false;
                            if (attrVictim.isBleeding && !finalAttr.CausedBleeding)
                            {
                                finalAttr.CausedBleeding = true;
                                attrMutated = true;
                            }
                            if (attrVictim.IsInjured && !finalAttr.WasIncapacitated)
                            {
                                finalAttr.WasIncapacitated = true;
                                attrMutated = true;
                            }
                            if (attrMutated && (!attrVictim.IsDead || !IsPlayerCharacter(attrVictim)))
                            {
                                _lastDamageByVictim[__state.PlayerAttrVictimPtr] = finalAttr;
                            }
                            if (Photon.Pun.PhotonNetwork.InRoom)
                            {
                                TrySendRemotePlayerDeathAttribution(attrVictim, in finalAttr);
                            }
                        }
                    }
                }
                catch { }

                try
                {
                    Soldier flameVictim = __state.FlameCheckVictim;
                    if (flameVictim != null &&
                        flameVictim.Pointer != IntPtr.Zero &&
                        !_inFlamethrowerTankRupture &&
                        ModCompat.IsEnabled(VisionConfig.EnableFlamethrowerTankRupture, CompatYieldFlags.FlamethrowerTankRupture) &&
                        !VisionConfig.EnableVanillaPvpMode.Value)
                    {
                        bool flameDmgConfirmed =
                            (flameVictim.life_total.Value < __state.FlameCheckPreLife) ||
                            (__state.FlameCheckPreAlive && !flameVictim.IsAlive) ||
                            (!__state.FlameCheckPreInjured && flameVictim.IsInjured) ||
                            (!__state.FlameCheckPreBleeding && flameVictim.isBleeding);
                        AiCore.SoldierFastHandles vfH = AiCore.GetOrCreateSoldierHandles(flameVictim);
                        bool hasAuthority = !Photon.Pun.PhotonNetwork.InRoom;
                        if (!hasAuthority)
                        {
                            SyncSoldier syn = vfH != null ? AiCore.GetCachedSoldierSyncher(vfH) : null;
                            hasAuthority = (syn != null && AiCore.IsOwnSyncherFast(syn)) ||
                                           (Photon.Pun.PhotonNetwork.IsMasterClient && !AiCore.IsAnyHumanPlayerSoldier(flameVictim));
                        }
                        if (flameDmgConfirmed && hasAuthority)
                        {
                            bool alreadyRuptured = vfH != null && vfH.Combat.FuelTankRuptured;
                            bool hasBd = !ReferenceEquals(__1, null) && __1.Pointer != IntPtr.Zero;
                            bool isFire = hasBd && (__1.IsFire() || __1.shellType == ShellType.Fire || __1.behaviour == BulletBehaviour.Fire);
                            bool isHe = hasBd && (__1.IsHe() || __1.IsFlak() || __1.behaviour == BulletBehaviour.ExplodeOnImpact || __1.explosion_radius > 0.1f);
                            bool isTracer = hasBd && (__1.always_tracer || !string.IsNullOrEmpty(__1.tracer_prefab));
                            float caliberMm = hasBd ? __1.caliber : 7.62f;
                            if (CombatAndSupportPolicy.ShouldIgniteFlamethrowerTank(
                                    true,
                                    false,
                                    flameVictim.IsFlamethrowerCarrier(),
                                    alreadyRuptured,
                                    true,
                                    isFire,
                                    isHe,
                                    isTracer,
                                    caliberMm,
                                    UnityEngine.Random.value))
                            {
                                ExecuteFlamethrowerTankRupture(flameVictim, __state.FlameCheckHitPos, __4);
                            }
                        }
                    }
                }
                catch { }

                try
                {
                    Soldier witnessVictim = __state.WitnessVictim;
                    if (witnessVictim != null &&
                        witnessVictim.Pointer != IntPtr.Zero &&
                        ((__state.WitnessPreAlive && !witnessVictim.IsAlive) ||
                         (!__state.WitnessPreInjured && witnessVictim.IsInjured)))
                    {
                        float wNow = AiCore.FastTime;
                        AiCore.SoldierFastHandles wvh = AiCore.GetOrCreateSoldierHandles(witnessVictim);
                        if (wvh == null || wvh.Combat.LastFatalWitnessNotifyTime <= 0f || (wNow - wvh.Combat.LastFatalWitnessNotifyTime) >= 0.75f)
                        {
                            if (wvh != null)
                                wvh.Combat.LastFatalWitnessNotifyTime = wNow;
                            NotifyFriendlyHitOrCasualty(
                                witnessVictim,
                                __state.WitnessOrigin,
                                __state.WitnessHasOrigin,
                                isFatalOrDown: true,
                                killer: __4);
                        }
                    }
                }
                catch { }

                Soldier botVictim = __state.BotCalloutVictim;
                if (botVictim == null)
                    return;

                try
                {
                    // Confirmed lethal hit by an AI bot: match vanilla DamageFeedback.OnSoldierHit (~25% roll)
                    // routed through unified Spectator-safe TrySayTacticalVoice + Co-op SyncSay!
                    if (!botVictim.IsAlive &&
                        __4 != null &&
                        __4.IsAlive &&
                        !__4.isBleeding &&
                        __4.GetSuppressionValue() < 55)
                    {
                        int chance = __4.IsMarksman() ? 35 : 25;
                        if (UnityEngine.Random.Range(0, 100) < chance)
                        {
                            BotKillCalloutsCount++;
                            TrySayTacticalVoice(__4, __4.joinedSquad, VoiceManager.VoiceClip.enemyDown, 0.25f);
                        }
                    }
                }
                catch { }
            }
        }

        public struct BodyPartHitPatchState
        {
            public Soldier Victim;
            public IntPtr VictimPtr;
            public bool DidWrite;
            public bool HadPrev;
            internal DamageAttribution PrevAttr;
            internal DamageAttribution WrittenAttr;
            public int PreLife;
            public bool PreAlive;
            public bool PreInjured;
            public bool PreDead;
            public bool PreBleeding;
        }

        private static bool IsDeathAttributionTargetPtr(IntPtr unitPtr)
        {
            if (unitPtr == IntPtr.Zero)
                return false;

            AiCore.LocalPlayerFastHandles lp = AiCore.GetCachedLocalPlayerHandles();
            IntPtr localPtr = lp.SoldierHandles != null
                ? lp.SoldierHandles.Ptr
                : (!ReferenceEquals(lp.Soldier, null) ? lp.Soldier.Pointer : IntPtr.Zero);
            if (localPtr == unitPtr)
                return true;

            if (AiCore.IsInMultiplayerRoom() &&
                AiCore.TryGetSoldierHandles(unitPtr, out AiCore.SoldierFastHandles sh) &&
                AiCore.IsAnyHumanPlayerSoldier(sh))
            {
                return true;
            }

            return false;
        }

        private static void RunHitPartPrefix(
            BodyPart bodyPart,
            float damage,
            Vector3 hitPoint,
            string fromFaction,
            HitType hitType,
            out BodyPartHitPatchState state)
        {
            state = default;
            long profStart = HitchProfiler.BeginModScope();
            try
            {
                if (!VisionConfig.EnableMod.Value ||
                    !VisionConfig.EnableDeathScreenAttribution.Value ||
                    !AiCore.IsUnityAlive(bodyPart) ||
                    damage <= 0f)
                {
                    return;
                }

                Creature unit = bodyPart.unit;
                if (!AiCore.IsUnityAlive(unit) || !IsDeathAttributionTargetPtr(unit.Pointer))
                    return;

                Soldier victim = unit.TryCast<Soldier>();
                if (!AiCore.IsUnityAlive(victim) ||
                    victim.IsDead ||
                    (!victim.IsAlive && !victim.IsInjured) ||
                    !IsDeathAttributionTarget(victim))
                {
                    return;
                }

                if (!bodyPart.CanBeDamaged() || !BodyPart.AllowDamage(fromFaction, victim.faction))
                    return;

                bool insideExplosion = !string.IsNullOrEmpty(_activeExplosionWeaponName) &&
                                       (hitType == HitType.Explosion || hitType == HitType.Fire);

                string weaponOrSource;
                string hitDetail;
                bool onlyIfNoRecentDetailed;
                int distMeters;
                bool isSelf;
                bool isFF;
                float now = AiCore.FastTime;

                if (insideExplosion)
                {
                    for (int i = 0; i < _expPreStateTop; i++)
                    {
                        if (_expPreStates[i].Ptr == victim.Pointer)
                            _expPreStates[i].HitPartRecorded = true;
                    }

                    Soldier expAttacker = _activeExplosionAttacker;
                    isSelf = expAttacker != null && expAttacker.Pointer == victim.Pointer;
                    isFF = expAttacker != null
                        ? (!isSelf &&
                           !string.IsNullOrEmpty(expAttacker.faction) &&
                           !string.IsNullOrEmpty(victim.faction) &&
                           AiCore.AreSameSideFactions(expAttacker.faction, victim.faction))
                        : (!string.IsNullOrEmpty(fromFaction) &&
                           !string.IsNullOrEmpty(victim.faction) &&
                           AiCore.AreSameSideFactions(fromFaction, victim.faction));

                    Vector3 vPos = victim.GetCenterOfUnit();
                    float blastDist = AiCore.VecDist(_activeExplosionPos, vPos);
                    if (_activeExplosionIsArtillery || expAttacker == null || isSelf)
                    {
                        distMeters = (int)MathF.Round(blastDist);
                    }
                    else if (_activeImpactHasContext && AiCore.VecSqrMag(in _activeImpactStartPos) > 1f)
                    {
                        distMeters = (int)MathF.Round(AiCore.VecDist(_activeImpactStartPos, vPos));
                    }
                    else
                    {
                        distMeters = (int)MathF.Round(AiCore.VecDist(expAttacker.GetCenterOfUnit(), vPos));
                    }

                    weaponOrSource = _activeExplosionWeaponName;
                    hitDetail = hitType == HitType.Fire
                        ? "Burns"
                        : (blastDist <= AiCore.Max(2.5f, _activeExplosionRadius * 0.45f)
                            ? "Direct Blast"
                            : $"Shrapnel ({FormatBodyPart(bodyPart.bodyPart)})");
                    onlyIfNoRecentDetailed = false;
                }
                else
                {
                    switch (hitType)
                    {
                        case HitType.Fire:
                            weaponOrSource = !string.IsNullOrEmpty(_activeExplosionWeaponName) ? _activeExplosionWeaponName : "Fire / Incendiary";
                            hitDetail = "Burns";
                            onlyIfNoRecentDetailed = false;
                            break;
                        case HitType.Melee:
                            weaponOrSource = "Melee / Bayonet";
                            hitDetail = FormatBodyPart(bodyPart.bodyPart);
                            onlyIfNoRecentDetailed = false;
                            break;
                        case HitType.VehicleCollision:
                            weaponOrSource = "Vehicle";
                            hitDetail = "Run Over / Crushed";
                            onlyIfNoRecentDetailed = false;
                            break;
                        case HitType.Explosion:
                            weaponOrSource = !string.IsNullOrEmpty(_activeExplosionWeaponName) ? _activeExplosionWeaponName : "Artillery / Explosion";
                            hitDetail = $"Shrapnel ({FormatBodyPart(bodyPart.bodyPart)})";
                            onlyIfNoRecentDetailed = true;
                            break;
                        default:
                            weaponOrSource = !string.IsNullOrEmpty(fromFaction) ? $"{fromFaction} Fire" : "Enemy Fire";
                            hitDetail = FormatBodyPart(bodyPart.bodyPart);
                            onlyIfNoRecentDetailed = true;
                            break;
                    }

                    Vector3 vPos = victim.GetCenterOfUnit();
                    distMeters = (hitType == HitType.Melee || hitType == HitType.VehicleCollision)
                        ? (int)MathF.Round(AiCore.VecDist(hitPoint, vPos))
                        : 0;
                    isSelf = false;
                    isFF = !string.IsNullOrEmpty(fromFaction) &&
                           !string.IsNullOrEmpty(victim.faction) &&
                           AiCore.AreSameSideFactions(fromFaction, victim.faction);
                }

                if (onlyIfNoRecentDetailed &&
                    _lastDamageByVictim.TryGetValue(victim.Pointer, out DamageAttribution recentPrev) &&
                    (now - recentPrev.Timestamp) <= 0.35f)
                {
                    if (victim.isBleeding && !recentPrev.CausedBleeding)
                    {
                        recentPrev.CausedBleeding = true;
                        _lastDamageByVictim[victim.Pointer] = recentPrev;
                        if (Photon.Pun.PhotonNetwork.InRoom)
                            TrySendRemotePlayerDeathAttribution(victim, in recentPrev);
                    }
                    return;
                }

                DamageAttribution hitAttr = new DamageAttribution
                {
                    IsFriendlyFire = isFF,
                    IsSelfInflicted = isSelf,
                    WeaponOrSource = weaponOrSource,
                    HitDetail = hitDetail,
                    DistanceMeters = AiCore.MaxInt(0, distMeters),
                    Timestamp = now,
                    CausedBleeding = victim.isBleeding
                };

                state.Victim = victim;
                state.VictimPtr = victim.Pointer;
                state.PreLife = victim.life_total.Value;
                state.PreAlive = victim.IsAlive;
                state.PreInjured = victim.IsInjured;
                state.PreDead = victim.IsDead;
                state.PreBleeding = victim.isBleeding;
                state.HadPrev = _lastDamageByVictim.TryGetValue(victim.Pointer, out state.PrevAttr);
                state.WrittenAttr = hitAttr;
                state.DidWrite = true;

                RecordPlayerDamageAttribution(victim, hitAttr, onlyIfNoRecentDetailed: false, sendRemote: false);
            }
            catch (Exception ex)
            {
                AiCore.ReportPatchException("Death.HitPart", ex);
            }
            finally
            {
                HitchProfiler.EndModScope(HitchBucket.DeathHitAttr, profStart);
            }
        }

        private static void RunHitPartPostfix(ref BodyPartHitPatchState state)
        {
            if (!state.DidWrite || state.VictimPtr == IntPtr.Zero)
                return;

            try
            {
                Soldier v = state.Victim;
                bool validObj = AiCore.IsUnityAlive(v);
                bool confirmed = validObj &&
                                 ((state.PreAlive && !v.IsAlive) ||
                                  (!state.PreInjured && v.IsInjured) ||
                                  (!state.PreDead && v.IsDead) ||
                                  (v.life_total.Value < state.PreLife) ||
                                  (!state.PreBleeding && v.isBleeding));

                if (!confirmed)
                {
                    if (state.HadPrev)
                        _lastDamageByVictim[state.VictimPtr] = state.PrevAttr;
                    else
                        _lastDamageByVictim.Remove(state.VictimPtr);
                    return;
                }

                DamageAttribution finalAttr = state.WrittenAttr;
                bool attrMutated = false;
                if (v.isBleeding && !finalAttr.CausedBleeding)
                {
                    finalAttr.CausedBleeding = true;
                    attrMutated = true;
                }
                if (v.IsInjured && !finalAttr.WasIncapacitated)
                {
                    finalAttr.WasIncapacitated = true;
                    attrMutated = true;
                }
                if (attrMutated && (!v.IsDead || !IsPlayerCharacter(v)))
                {
                    _lastDamageByVictim[state.VictimPtr] = finalAttr;
                }

                if (Photon.Pun.PhotonNetwork.InRoom)
                {
                    TrySendRemotePlayerDeathAttribution(v, in finalAttr);
                }
            }
            catch { }
        }

        [HarmonyPatch(typeof(BodyPart), nameof(BodyPart.HitPart))]
        public static class BodyPart_HitPart_Patch
        {
            public static void Prefix(BodyPart __instance, float __0, float __1, Vector3 __2, string __3, HitType __4, out BodyPartHitPatchState __state)
            {
                if (AiCore.HasAnyDisguisedHuman &&
                    __4 == HitType.Melee &&
                    __0 > 0f &&
                    __instance != null &&
                    __instance.unit != null)
                {
                    AiCore.NotifyDisguisedMeleeHitOnEnemy(__instance.unit.TryCast<Soldier>(), Time.time);
                }
                RunHitPartPrefix(__instance, __0, __2, __3, __4, out __state);
            }

            public static void Postfix(bool __result, BodyPartHitPatchState __state)
            {
                RunHitPartPostfix(ref __state);
            }
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.DamageWithAnimation))]
        public static class Soldier_DamageWithAnimation_Patch
        {
            public static void Postfix(Soldier __instance, float __0, BodyPartType __1, HitType __2)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        !VisionConfig.EnableDeathScreenAttribution.Value ||
                        __0 <= 0f ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero ||
                        !IsDeathAttributionTarget(__instance))
                    {
                        return;
                    }

                    if (_lastDamageByVictim.TryGetValue(__instance.Pointer, out DamageAttribution prev) &&
                        (Time.time - prev.Timestamp) <= 0.40f)
                    {
                        if (__instance.isBleeding && !prev.CausedBleeding)
                        {
                            prev.CausedBleeding = true;
                            RecordPlayerDamageAttribution(__instance, prev, onlyIfNoRecentDetailed: false);
                        }
                        return;
                    }

                    string weaponOrSource = __2 == HitType.Fire ? "Fire / Incendiary"
                        : __2 == HitType.Melee ? "Melee / Bayonet"
                        : __2 == HitType.VehicleCollision ? "Vehicle"
                        : __2 == HitType.Explosion ? (!string.IsNullOrEmpty(_activeExplosionWeaponName) ? _activeExplosionWeaponName : "Explosion")
                        : "Enemy Fire";
                    string hitDetail = __2 == HitType.VehicleCollision ? "Run Over / Crushed" : FormatBodyPart(__1);

                    RecordPlayerDamageAttribution(
                        __instance,
                        new DamageAttribution
                        {
                            IsFriendlyFire = false,
                            IsSelfInflicted = false,
                            WeaponOrSource = weaponOrSource,
                            HitDetail = hitDetail,
                            DistanceMeters = 0,
                            Timestamp = Time.time,
                            CausedBleeding = __instance.isBleeding
                        },
                        onlyIfNoRecentDetailed: true);
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("Death.DmgAnim", ex);
                }
            }
        }

        private static bool IsGenericVanillaDeathReason(string cleanedReason)
        {
            if (string.IsNullOrEmpty(cleanedReason))
                return true;

            if (string.Equals(cleanedReason, "Killed in Action", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cleanedReason, "KIA", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!_cachedGenericKilledInit)
            {
                _cachedGenericKilledInit = true;
                try
                {
                    _cachedGenericKilledText = CleanDisplayLabel(Language.GetText("death_killed"));
                }
                catch
                {
                    _cachedGenericKilledText = "";
                }
            }

            return !string.IsNullOrEmpty(_cachedGenericKilledText) &&
                   string.Equals(cleanedReason, _cachedGenericKilledText, StringComparison.OrdinalIgnoreCase);
        }

        private static void FormatAndApplyDeathAttribution(
            DeathPanel dp,
            Soldier victim,
            string vanillaReason,
            string yearLineWithAge,
            int yearFontSize,
            bool hasAttr,
            in DamageAttribution attr,
            bool isLateUpdate = false)
        {
            if (victim == null || victim.Pointer == IntPtr.Zero)
                return;

            bool staleVehicleHit = hasAttr &&
                                   string.Equals(attr.HitDetail, "Vehicle Hit", StringComparison.Ordinal) &&
                                   (Time.time - attr.Timestamp) > 12.0f;
            float hitAge = hasAttr ? Mathf.Max(0f, Time.time - attr.Timestamp) : 999f;
            bool isBleedAttribution = hasAttr && (victim.isBleeding || attr.CausedBleeding);
            bool isBleedOrIncap = isBleedAttribution || (hasAttr && (victim.IsInjured || attr.WasIncapacitated));
            bool isSevere = hasAttr && IsSevereKillDetail(attr.HitDetail);
            float maxAttrAge = isBleedOrIncap ? 90.0f : (isSevere ? 25.0f : 15.0f);

            _deathPanelCanUpgradeWithFallback = !hasAttr || hitAge > maxAttrAge || staleVehicleHit || attr.IsFallbackGuess;

            string causeLine;
            string subColor = "#D8D2C2";
            bool isFriendlyFire = false;
            bool isSelfInflicted = false;

            if (!hasAttr || hitAge > maxAttrAge || staleVehicleHit)
            {
                string cleanedReason = CleanDisplayLabel(vanillaReason);
                if (!IsGenericVanillaDeathReason(cleanedReason))
                {
                    causeLine = cleanedReason;
                }
                else if (victim.IsOnVehicle() && victim.GetCurrentVehicle() != null)
                {
                    Vehicle deadVeh = victim.GetCurrentVehicle();
                    string vName = !string.IsNullOrWhiteSpace(deadVeh.name)
                        ? CleanUnityObjectName(deadVeh.name)
                        : (deadVeh.IsAirVehicle() ? "Aircraft" : "Vehicle");
                    string vDetail = deadVeh.IsAirVehicle() ? "Aircraft Crash" : "Vehicle Destroyed";
                    causeLine = $"{vName}  \u2022  {vDetail}";
                }
                else if (victim.IsOnFire)
                {
                    causeLine = "Fire / Burns";
                }
                else if (victim.isBleeding)
                {
                    causeLine = "Bled out from Wounds";
                }
                else if (AiCore.TryGetActiveWaterLevel(out float wl) &&
                         victim.transform != null &&
                         victim.transform.position.y < wl - 0.5f)
                {
                    causeLine = "Drowned";
                }
                else
                {
                    causeLine = !string.IsNullOrEmpty(cleanedReason) ? cleanedReason : "Killed in Action";
                }
            }
            else
            {
                isFriendlyFire = attr.IsFriendlyFire;
                isSelfInflicted = attr.IsSelfInflicted;
                bool delayedBleedOut = hitAge >= 2.0f && isBleedAttribution;

                string prefixTag = "";
                if (isSelfInflicted)
                {
                    prefixTag = "[SELF-INFLICTED] ";
                    subColor = "#FFB347";
                }
                else if (isFriendlyFire)
                {
                    prefixTag = "[FRIENDLY FIRE] ";
                    subColor = "#FF6666";
                }

                List<string> detailParts = new List<string>(4);
                if (delayedBleedOut)
                {
                    detailParts.Add("Bled out");
                }

                string cleanWep = CleanDisplayLabel(attr.WeaponOrSource);
                if (!string.IsNullOrEmpty(cleanWep))
                    detailParts.Add(cleanWep);

                string cleanHit = CleanDisplayLabel(attr.HitDetail);
                if (!string.IsNullOrEmpty(cleanHit) &&
                    !string.Equals(cleanWep, cleanHit, StringComparison.OrdinalIgnoreCase))
                {
                    detailParts.Add(cleanHit);
                }

                if (!attr.IsSelfInflicted || attr.DistanceMeters > 0)
                {
                    detailParts.Add($"{attr.DistanceMeters}m");
                }

                causeLine = detailParts.Count > 0
                    ? prefixTag + string.Join("  \u2022  ", detailParts)
                    : (prefixTag + "Killed in Action").Trim();
            }

            bool shownOnNativeDeathPanel = false;
            Text yearLabel = dp != null ? dp.text_year : null;
            if (yearLabel != null)
            {
                yearLabel.text = !string.IsNullOrEmpty(causeLine)
                    ? $"<size={yearFontSize}>{yearLineWithAge}</size>\n<size=26><color={subColor}>{causeLine}</color></size>"
                    : $"<size={yearFontSize}>{yearLineWithAge}</size>";
                shownOnNativeDeathPanel = true;
            }

            if (shownOnNativeDeathPanel)
            {
                ActiveDeathAttributionExpireTime = 0f;
                ActiveDeathAttributionText = null;
            }
            else
            {
                ActiveDeathAttributionText = causeLine;
                ActiveDeathAttributionIsFF = isFriendlyFire;
                ActiveDeathAttributionIsSelf = isSelfInflicted;
                ActiveDeathAttributionStartTime = Time.unscaledTime;
                ActiveDeathAttributionExpireTime = Time.unscaledTime + 8.5f;
                ActiveDeathAttributionVictimPtr = victim.Pointer;
            }

            if (IsPlayerCharacter(victim) && Plugin.Log != null)
            {
                string tag = isLateUpdate ? "[PlayerDeath:Updated]" : "[PlayerDeath]";
                string vehTag = (victim.IsOnVehicle() && victim.GetCurrentVehicle() != null)
                    ? CleanUnityObjectName(victim.GetCurrentVehicle().name)
                    : "OnFoot";
                string ageTag = hasAttr ? $"{hitAge:F1}s" : "none";
                Plugin.Log.LogInfo(
                    $"{tag} {causeLine} | vanilla=\"{CleanDisplayLabel(vanillaReason)}\" | attrAge={ageTag} | fallback={(hasAttr ? attr.IsFallbackGuess : true)} | bleed={victim.isBleeding} | fire={victim.IsOnFire} | veh={vehTag}");
            }
        }

        [HarmonyPatch(typeof(DeathPanel), nameof(DeathPanel.ShowDeath))]
        public static class DeathPanel_ShowDeath_Patch
        {
            public static void Postfix(Soldier __0, string __1, bool __2)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || !VisionConfig.EnableDeathScreenAttribution.Value || __0 == null)
                        return;

                    DeathPanel dp = DeathPanel.instance;

                    // If the soldier surrendered or is still alive (showDeath == false), do NOT display cause-of-death attribution
                    if (!__2 || __0.HasSurrended() || __0.IsAlive)
                    {
                        _lastDamageByVictim.Remove(__0.Pointer);
                        _deathPanelVictimViewId = 0;
                        _deathPanelVictimRef = null;
                        ActiveDeathAttributionExpireTime = 0f;
                        ActiveDeathAttributionText = null;

                        if (dp != null)
                            ActivateInstantDeathPanel(dp, __0.Pointer);

                        return;
                    }

                    Text yearLabel = dp != null ? dp.text_year : null;
                    string yearLineWithAge = "";
                    int yearFontSize = 38;

                    if (yearLabel != null)
                    {
                        yearFontSize = yearLabel.fontSize;
                        if (yearLabel.resizeTextForBestFit && yearLabel.resizeTextMaxSize > yearFontSize)
                            yearFontSize = yearLabel.resizeTextMaxSize;
                        if (yearFontSize < 38)
                            yearFontSize = 38;

                        yearLabel.resizeTextForBestFit = false;
                        yearLabel.fontSize = yearFontSize;
                        yearLabel.supportRichText = true;
                        yearLabel.horizontalOverflow = HorizontalWrapMode.Overflow;
                        yearLabel.verticalOverflow = VerticalWrapMode.Overflow;

                        string curYearText = yearLabel.text ?? "";
                        int nlIdx = curYearText.IndexOf('\n');
                        string baseYearLine = nlIdx >= 0 ? curYearText.Substring(0, nlIdx) : curYearText;
                        yearLineWithAge = FormatYearLineWithAge(baseYearLine);
                    }

                    bool hasAttr = _lastDamageByVictim.TryGetValue(__0.Pointer, out DamageAttribution attr);
                    _lastDamageByVictim.Remove(__0.Pointer);

                    SyncSoldier syn = __0.soldierSyncher;
                    int viewId = syn != null ? syn.ViewID : 0;
                    if (viewId > 0 && _pendingRemoteDeathByViewId.TryGetValue(viewId, out DamageAttribution remoteAttr))
                    {
                        _pendingRemoteDeathByViewId.Remove(viewId);
                        if (!hasAttr || attr.IsFallbackGuess || remoteAttr.Timestamp > attr.Timestamp || (Time.time - attr.Timestamp) > 20f)
                        {
                            attr = remoteAttr;
                            hasAttr = true;
                        }
                    }

                    _deathPanelVictimViewId = viewId;
                    _deathPanelVictimRef = __0;
                    _deathPanelBaseYearLine = yearLineWithAge;
                    _deathPanelYearFontSize = yearFontSize;
                    _deathPanelVanillaReason = __1;

                    if (dp != null)
                        ActivateInstantDeathPanel(dp, __0.Pointer);

                    FormatAndApplyDeathAttribution(dp, __0, __1, yearLineWithAge, yearFontSize, hasAttr, in attr);
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(DeathPanel), nameof(DeathPanel.IsSkipping))]
        public static class DeathPanel_IsSkipping_Patch
        {
            public static void Postfix(ref bool __result)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || !VisionConfig.EnableDeathScreenAttribution.Value || !_deathPanelSkipLatched)
                        return;

                    float now = Time.unscaledTime;
                    if (now > _deathPanelSkipLatchedUntil ||
                        RespawnPanel.GUIenabled ||
                        !AiCore.IsUnityAlive(BattleManager.instance))
                    {
                        _deathPanelSkipLatched = false;
                        _deathPanelSkipLatchedUntil = 0f;
                        return;
                    }

                    Soldier cur = Soldier.CurrentControlledSoldierOrNull();
                    if (cur != null && cur.IsAlive && cur.Pointer != _deathPanelVictimPtr)
                    {
                        _deathPanelSkipLatched = false;
                        _deathPanelSkipLatchedUntil = 0f;
                        return;
                    }

                    __result = true;
                }
                catch { }
            }
        }

        [HarmonyPatch]
        public static class DeathPanel_RespawnAfterMoveNext_Patch
        {
            private static Type _stateType;
            private static PropertyInfo _propState;
            private static PropertyInfo _propSec;

            [HarmonyTargetMethod]
            public static MethodBase TargetMethod()
            {
                MethodInfo m = AiCore.ResolveCoroutineMoveNext(typeof(DeathPanel), "_RespawnAfter_d__", out _stateType);
                if (m == null || _stateType == null)
                    return null;
                _propState = _stateType.GetProperty("__1__state", BindingFlags.Public | BindingFlags.Instance);
                _propSec = _stateType.GetProperty("sec", BindingFlags.Public | BindingFlags.Instance);
                return (_propState != null && _propSec != null) ? m : null;
            }

            public static void Prefix(Il2CppObjectBase __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero ||
                        _propState == null ||
                        _propSec == null)
                    {
                        return;
                    }

                    int curState = (int)_propState.GetValue(__instance);
                    if (curState == 1)
                    {
                        _deathPanelRespawnAfterFinished = true;
                        return;
                    }

                    if (curState != 0 || VisionConfig.DeathScreenMaxSeconds == null)
                        return;

                    float maxSec = VisionConfig.DeathScreenMaxSeconds.Value;
                    if (!Logic.DeathScreenAndHotkeyPolicy.ShouldClampDeathScreenDuration(
                            maxSec,
                            ModCompat.HasEnabledLightsOutMod(),
                            ModCompat.IsDeathScreenEffectActive()))
                    {
                        return;
                    }

                    float curSec = (float)_propSec.GetValue(__instance);
                    if (curSec > maxSec)
                        _propSec.SetValue(__instance, maxSec);
                }
                catch { }
            }
        }

        private static void ActivateInstantDeathPanel(DeathPanel dp, IntPtr victimPtr)
        {
            if (dp == null)
                return;

            DisableDeathPanelRaycasts(dp);

            Animation anim = dp.GetComponent<Animation>();
            if (anim != null)
            {
                if (anim.GetStateCount() > 0)
                {
                    AnimationState state = anim.GetStateAtIndex(0);
                    if (state != null && state.length > 0f)
                    {
                        state.enabled = true;
                        state.weight = 1f;
                        state.time = state.length * 0.72f;
                        anim.Sample();
                    }
                }
                anim.Stop();
            }

            _deathPanelShowStartUnscaledTime = Time.unscaledTime;
            _deathPanelHoldUntilUnscaledTime = Time.unscaledTime + 5.5f;
            _deathPanelCleanupUntilUnscaledTime = Time.unscaledTime + 15.0f;
            _deathPanelVictimPtr = victimPtr;
            _deathPanelSawLightsOut = ModCompat.IsDeathScreenEffectActive();
            _deathPanelRespawnAfterFinished = false;
            _deathPanelSkipLatched = false;
            _deathPanelSkipLatchedUntil = 0f;

            ApplyDeathPanelAlpha(dp, 1.0f);
        }

        private static void DisableDeathPanelRaycasts(DeathPanel dp)
        {
            if (dp == null)
                return;

            if (dp.text_reason != null)
                dp.text_reason.raycastTarget = false;
            if (dp.text_name != null)
                dp.text_name.raycastTarget = false;
            if (dp.text_year != null)
                dp.text_year.raycastTarget = false;

            Graphic rootGraphic = dp.GetComponent<Graphic>();
            if (rootGraphic != null)
                rootGraphic.raycastTarget = false;

            CanvasGroup cg = dp.GetComponent<CanvasGroup>();
            if (cg != null)
            {
                cg.blocksRaycasts = false;
                cg.interactable = false;
            }
        }

        private static void FinishInstantDeathPanel(DeathPanel dp)
        {
            _deathPanelCleanupUntilUnscaledTime = 0f;
            _deathPanelVictimViewId = 0;
            _deathPanelVictimRef = null;
            _deathPanelSawLightsOut = false;
            _deathPanelRespawnAfterFinished = false;
            _deathPanelSkipLatched = false;
            _deathPanelSkipLatchedUntil = 0f;
            if (dp == null)
                return;

            Animation anim = dp.GetComponent<Animation>();
            if (anim != null)
            {
                if (anim.GetStateCount() > 0)
                {
                    AnimationState state = anim.GetStateAtIndex(0);
                    if (state != null)
                    {
                        state.enabled = true;
                        state.weight = 1f;
                        state.normalizedTime = 1.0f;
                        anim.Sample();
                    }
                }
                anim.Stop();
            }

            ApplyDeathPanelAlpha(dp, 0.0f);
            DisableDeathPanelRaycasts(dp);
        }

        public static void MaintainInstantDeathPanel()
        {
            if (_deathPanelCleanupUntilUnscaledTime <= 0f)
                return;

            float now = Time.unscaledTime;
            DeathPanel dp = DeathPanel.instance;
            if (dp == null || now > _deathPanelCleanupUntilUnscaledTime)
            {
                FinishInstantDeathPanel(dp);
                return;
            }

            DisableDeathPanelRaycasts(dp);

            Animation anim = dp.GetComponent<Animation>();
            if (anim != null && anim.isPlaying)
                anim.Stop();

            float elapsed = now - _deathPanelShowStartUnscaledTime;
            bool respawnOpen = RespawnPanel.GUIenabled;
            bool selectingSquad = false;
            try { selectingSquad = PlayerGUI.IsSelectingSquad(); } catch { }
            bool hasNewLivingPlayer = false;
            if (elapsed > 0.35f)
            {
                Soldier cur = Soldier.CurrentControlledSoldierOrNull();
                hasNewLivingPlayer = cur != null && cur.IsAlive && cur.Pointer != _deathPanelVictimPtr;
            }

            bool lightsOutActive = ModCompat.IsDeathScreenEffectActive();
            if (Logic.DeathScreenAndHotkeyPolicy.ShouldForceReleaseLightsOut(lightsOutActive, hasNewLivingPlayer, elapsed))
            {
                ModCompat.ReleaseDeathScreenEffectIfActive();
                lightsOutActive = ModCompat.IsDeathScreenEffectActive();
            }

            if (Logic.DeathScreenAndHotkeyPolicy.ShouldDismissInstantDeathPanel(
                    lightsOutActive,
                    respawnOpen,
                    selectingSquad,
                    _deathPanelRespawnAfterFinished,
                    hasNewLivingPlayer))
            {
                ActiveDeathAttributionExpireTime = 0f;
                FinishInstantDeathPanel(dp);
                return;
            }

            if (elapsed > 0.35f)
            {
                if (!lightsOutActive && elapsed > 0.45f && !_deathPanelSkipLatched && DeathPanel.IsSkipping())
                {
                    // Latch skip once Spacebar is held so releasing early never drops timeScale back to slow-mo with a locked cursor.
                    _deathPanelSkipLatched = true;
                    _deathPanelSkipLatchedUntil = now + 7.5f;
                }
            }

            if (lightsOutActive)
            {
                _deathPanelSawLightsOut = true;
                _deathPanelCleanupUntilUnscaledTime = Mathf.Max(_deathPanelCleanupUntilUnscaledTime, now + 5.0f);
                ApplyDeathPanelAlpha(dp, 1.0f);
                return;
            }
            else if (_deathPanelSawLightsOut)
            {
                if (Logic.DeathScreenAndHotkeyPolicy.ShouldDismissDeathPanelForLightsOutEnd(_deathPanelSawLightsOut, lightsOutActive, elapsed, respawnOpen, selectingSquad, hasNewLivingPlayer))
                {
                    ActiveDeathAttributionExpireTime = 0f;
                    FinishInstantDeathPanel(dp);
                    return;
                }
                _deathPanelSawLightsOut = false;
            }

            float maxHoldSec = (VisionConfig.DeathScreenMaxSeconds != null && VisionConfig.DeathScreenMaxSeconds.Value > 0.05f)
                ? Mathf.Min(8.5f, VisionConfig.DeathScreenMaxSeconds.Value + 1.5f)
                : 8.5f;
            if (elapsed < maxHoldSec)
            {
                // Hold readable obituary smoothly until RespawnPanel actually opens and unlocks the cursor.
                _deathPanelHoldUntilUnscaledTime = Mathf.Max(_deathPanelHoldUntilUnscaledTime, now + 0.5f);
                ApplyDeathPanelAlpha(dp, 1.0f);
            }
            else if (now < _deathPanelHoldUntilUnscaledTime)
            {
                float remaining = _deathPanelHoldUntilUnscaledTime - now;
                float alpha = remaining < 0.45f ? Mathf.Clamp01(remaining / 0.45f) : 1.0f;
                ApplyDeathPanelAlpha(dp, alpha);
            }
            else
            {
                FinishInstantDeathPanel(dp);
            }
        }

        [HarmonyPatch(typeof(PlayerController), nameof(PlayerController.SetPlayer))]
        public static class PlayerController_SetPlayer_LightsOutGuard_Patch
        {
            [HarmonyPriority(Priority.First)]
            public static void Prefix(Soldier __0)
            {
                try
                {
                    bool hasLiving = __0 != null && __0.Pointer != IntPtr.Zero && __0.IsAlive;
                    bool respawnOpen = false;
                    try { respawnOpen = RespawnPanel.GUIenabled; } catch { }
                    bool selectingSquad = false;
                    try { selectingSquad = PlayerGUI.IsSelectingSquad(); } catch { }
                    ModCompat.SetSuppressLightsOutNullSetPlayer(
                        Logic.DeathScreenAndHotkeyPolicy.ShouldSuppressLightsOutHideOnSetPlayer(hasLiving, respawnOpen, selectingSquad));
                }
                catch
                {
                    ModCompat.SetSuppressLightsOutNullSetPlayer(false);
                }
            }

            public static void Finalizer()
            {
                ModCompat.SetSuppressLightsOutNullSetPlayer(false);
            }
        }

        private static void ApplyDeathPanelAlpha(DeathPanel dp, float alpha)
        {
            if (dp == null)
                return;

            CanvasGroup cg = dp.GetComponent<CanvasGroup>();
            if (cg != null)
                cg.alpha = alpha;

            SetTextAlpha(dp.text_reason, alpha);
            SetTextAlpha(dp.text_name, alpha);
            SetTextAlpha(dp.text_year, alpha);
        }

        private static void SetTextAlpha(Text txt, float alpha)
        {
            if (txt == null)
                return;

            Color c = txt.color;
            if (Mathf.Abs(c.a - alpha) > 0.002f)
            {
                c.a = alpha;
                txt.color = c;
            }
        }
    }
}
