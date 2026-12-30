$ErrorActionPreference = "Stop"
$workspace = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$aiFile       = Join-Path $workspace "src\EasyRed2AI\Core\AiCore.cs"
$goapFile     = Join-Path $workspace "src\EasyRed2AI\Modules\Goap\GoapDefinitionsAndPlanner.cs"
$persFile     = Join-Path $workspace "src\EasyRed2AI\Modules\ImmersionAndQoL\VeterancyAndPersonalities.cs"
$emergentFile = Join-Path $workspace "src\EasyRed2AI\Modules\Emergent\EmergentDecisionCore.cs"
$buildDir     = Join-Path $workspace "build"
New-Item -ItemType Directory -Force -Path $buildDir | Out-Null

. (Join-Path $PSScriptRoot 'TestHelpers.ps1')

$aiLines = Get-Content $aiFile
$goapLines = Get-Content $goapFile
$logicFiles = Get-ChildItem -Path (Join-Path $workspace "src\EasyRed2AI\Logic") -Filter "*.cs" -Recurse | Select-Object -ExpandProperty FullName
$partA = Slice-LinesBetween $goapLines '^\s*internal enum SquadNetDirective' 'public Vector3 MoveOverrideDest;' 1
$partB = Slice-LinesBetween $goapLines '^\s*internal struct BotMicroVariance' '_factionProfileCache\[faction\] = p;' 2
$persLines = Get-Content $persFile
$partPers = Slice-LinesBetween $persLines '^\s*public enum SoldierPersonality : byte' 'Pilot_Disciplined = 30' 1

$harnessCs = @"
#pragma warning disable 0649, 0414
using System;
using System.Collections.Generic;

namespace UnityEngine
{
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public static Vector3 zero => new Vector3(0f, 0f, 0f);
        public static Vector3 up => new Vector3(0f, 1f, 0f);
        public static Vector3 down => new Vector3(0f, -1f, 0f);
        public static Vector3 forward => new Vector3(0f, 0f, 1f);
        public float sqrMagnitude => x * x + y * y + z * z;
        public float magnitude => MathF.Sqrt(sqrMagnitude);
        public Vector3 normalized
        {
            get
            {
                float m = MathF.Sqrt(sqrMagnitude);
                return m > 1e-6f ? new Vector3(x / m, y / m, z / m) : zero;
            }
        }
        public static float Distance(Vector3 a, Vector3 b) => (a - b).magnitude;
        public static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3 operator *(Vector3 a, float s) => new Vector3(a.x * s, a.y * s, a.z * s);
    }

    public static class Mathf
    {
        public static float Abs(float v) => v < 0f ? -v : v;
        public static float Max(float a, float b) => a > b ? a : b;
        public static float Min(float a, float b) => a < b ? a : b;
        public static int Max(int a, int b) => a > b ? a : b;
        public static int Min(int a, int b) => a < b ? a : b;
        public static float Sqrt(float v) => MathF.Sqrt(v < 0f ? 0f : v);
        public static float Clamp(float v, float mn, float mx) => v < mn ? mn : (v > mx ? mx : v);
        public static int Clamp(int v, int mn, int mx) => v < mn ? mn : (v > mx ? mx : v);
        public static float Clamp01(float v) => Clamp(v, 0f, 1f);
        public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
        public static float Exp(float v) => MathF.Exp(v);
        public static float Cos(float v) => MathF.Cos(v);
        public static float Sin(float v) => MathF.Sin(v);
    }
}

public enum Gamemap
{
    Unknown = 0, Stalingrad = 1, Normandy = 2, Anzio = 3, Kos = 4, Kwajalein = 5,
    Tunisia = 6, Cassino = 7, Ardennes = 8, Shanghai = 9, Nanking = 10, Makin = 11,
    RoiNamur = 12, KhalkhinGol = 13, Budapest = 14, Balaton = 15
}

public class Spottable { }
public class CombatCover { public IntPtr Pointer; }
public class Squad { public IntPtr Pointer; public bool isChargeSquad; }
public class Soldier { public IntPtr Pointer; }
public enum SoldierPose : byte { Idle = 0, Crouch = 1, Prone = 2 }

namespace EasyRed2HumanAI
{
    using EasyRed2HumanAI.Logic;
    using UnityEngine;

    public class ConfigBool { public bool Value = true; }
    public static class VisionConfig
    {
        public static ConfigBool EnableFactionNetDoctrines = new ConfigBool { Value = true };
        public static ConfigBool EnableBattleAtmosphereDirectives = new ConfigBool { Value = true };
    }

    public static partial class AiCore
    {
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
                if (string.IsNullOrEmpty(faction)) return string.Empty;
                if (!string.IsNullOrEmpty(InvadersFactionId) && AreSameSideFactions(faction, InvadersFactionId))
                    return InvadersBattalionLower ?? string.Empty;
                if (!string.IsNullOrEmpty(DefendersFactionId) && AreSameSideFactions(faction, DefendersFactionId))
                    return DefendersBattalionLower ?? string.Empty;
                return string.Empty;
            }
        }

        public static BattleTheaterSnapshot CurrentTheater;
        public static float NightDarkness01;
        public static int BattleTheaterGeneration;
        public static BattleTheaterSnapshot GetBattleTheaterSnapshot() => CurrentTheater;
        public static MissionAiOverrides ActiveMissionOverrides { get; set; } = MissionAiOverrides.Default;

        public static int GetDeterministicHash(IntPtr ptr, int salt)
        {
            unchecked
            {
                uint k = (uint)ptr.ToInt64() ^ ((uint)salt * 0x9E3779B9u);
                k ^= k >> 16;
                k *= 0x85EBCA6Bu;
                k ^= k >> 13;
                k *= 0xC2B2AE35u;
                k ^= k >> 16;
                return (int)(k & 0x7FFFFFFFu);
            }
        }

        public static bool AreSameSideFactions(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
            if (a.EndsWith("_allies", StringComparison.OrdinalIgnoreCase) && b.EndsWith("_allies", StringComparison.OrdinalIgnoreCase)) return true;
            return a.EndsWith("_axis", StringComparison.OrdinalIgnoreCase) && b.EndsWith("_axis", StringComparison.OrdinalIgnoreCase);
        }

        public static float Abs(float v) => v < 0f ? -v : v;
        public static float Min(float a, float b) => a < b ? a : b;
        public static float Max(float a, float b) => a > b ? a : b;
        public static float Clamp(float v, float mn, float mx) => v < mn ? mn : (v > mx ? mx : v);
        public static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
        public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
    }

    public static partial class VeteranAndTacticsPatches
    {
$partPers
$partA
$partB
    }

    public static class EmergentVerifyMain
    {
        private static int _passed = 0;
        private static int _failed = 0;

        private static void Check(string name, bool cond, string detail = "")
        {
            if (cond)
            {
                _passed++;
                Console.WriteLine($"  [PASS] {name}" + (string.IsNullOrEmpty(detail) ? "" : $" ({detail})"));
            }
            else
            {
                _failed++;
                Console.WriteLine($"  [FAIL] {name}" + (string.IsNullOrEmpty(detail) ? "" : $" :: {detail}"));
            }
        }

        public static int Main(string[] args)
        {
            var usProf = VeteranAndTacticsPatches.GetFactionCommandProfile("UnitedStates_allies");
            var gerProf = VeteranAndTacticsPatches.GetFactionCommandProfile("Germany_axis");
            var ussrProf = VeteranAndTacticsPatches.GetFactionCommandProfile("Ussr_allies");
            var finProf = VeteranAndTacticsPatches.GetFactionCommandProfile("Finland_axis");
            var jpnProf = VeteranAndTacticsPatches.GetFactionCommandProfile("Japan_axis");
            var wDefault = EmergentEngine.ComputeWeights(in usProf, VeteranAndTacticsPatches.SoldierPersonality.Rifleman_Regular, 0.5f, 12345u);

            // 1. Doorway Conga-Line Reflex
            Console.WriteLine("[Group 1] Doorway Conga-Line Reflex");
            {
                var ring = new EmergentEngine.DangerStampRing();
                ring.StampIncomingFireLane(new Vector3(0f, 0f, 4f), new Vector3(0f, 0f, 25f), 101L, true, EmergentEngine.DangerWeaponClass.SmallArms, 0.55f, 9.5f);
                ring.EvaluateSpotProjectedHarm(Vector3.zero, Vector3.zero, 101L, true, false, false, EmergentEngine.EmergentTier.Individual, 10.0f, out _, out _, out bool laneCasualty);
                Check("Incoming fire lane alone does not set DoorwayFreshCasualty", !laneCasualty);

                ring.StampFriendlyHarm(new Vector3(0f, 0f, 4f), new Vector3(0f, 0f, 25f), 101L, true, EmergentEngine.DangerWeaponClass.SmallArms, 0.78f, 12f, 20f, 10f);
                float hProj = ring.EvaluateSpotProjectedHarm(Vector3.zero, Vector3.zero, 101L, true, false, false, EmergentEngine.EmergentTier.Individual, 11f, out int stamps, out _, out bool doorwayCas);
                Check("Doorway casual flag set from 4m friendly kill", doorwayCas && stamps >= 1 && hProj > 0.30f, $"hProj={hProj:F2}");

                var inp = new EmergentEngine.EmergentInput
                {
                    Now = 11f, MyPos = Vector3.zero, SquadId = 101L,
                    SmoothedHarmNow = 0.15f, ProjectedHarm = hProj, DoorwayFreshCasualtyAhead = doorwayCas,
                    InCover = false, CoverAvailable = true, HasSmokeGrenade = true, CanHarmTarget = 0.7f
                };
                bool r1 = EmergentEngine.EvaluateFastReflex(in inp, in wDefault, 11f, out var dec1);
                Check("Fast reflex halts conga-line -> SeekCover", r1 && dec1.Reflex == EmergentEngine.EmergentReflexKind.DoorwayFreshCasualty && dec1.Step0 == EmergentEngine.EmergentActionId.SeekCover, $"{dec1.Reflex}/{dec1.Step0}");

                inp.CurrentStep0 = EmergentEngine.EmergentActionId.SeekCover;
                inp.LastReflexKind = dec1.Reflex;
                inp.LastReflexTime = 11f;
                bool rRepeat = EmergentEngine.EvaluateFastReflex(in inp, in wDefault, 11.5f, out _);
                Check("Doorway reflex cooldown prevents double-firing while already seeking cover", !rRepeat);

                inp.CurrentStep0 = EmergentEngine.EmergentActionId.None;
                inp.LastReflexTime = 0f;
                inp.CoverAvailable = false;
                bool r2 = EmergentEngine.EvaluateFastReflex(in inp, in wDefault, 11f, out var dec2);
                Check("No cover + smoke -> PopSmoke reflex", r2 && dec2.Reflex == EmergentEngine.EmergentReflexKind.DoorwayFreshCasualty && dec2.Step0 == EmergentEngine.EmergentActionId.PopSmoke, $"{dec2.Reflex}/{dec2.Step0}");
            }

            // 2. Asymmetric Enemy Relief
            Console.WriteLine("[Group 2] Asymmetric Enemy Relief");
            {
                var ring = new EmergentEngine.DangerStampRing();
                Vector3 lanePos = new Vector3(0f, 0f, 10f);
                ring.StampIncomingFireLane(lanePos, new Vector3(0f, 0f, 40f), 101L, true, EmergentEngine.DangerWeaponClass.SmallArms, 0.55f, 10f);
                float hBefore = ring.EvaluateSpotProjectedHarm(lanePos, Vector3.zero, 101L, true, false, false, EmergentEngine.EmergentTier.Individual, 11f, out _, out float relBefore, out _);
                ring.StampEnemyHarmRelief(lanePos, 101L, true, 0.75f, 11f);
                float hAfter = ring.EvaluateSpotProjectedHarm(lanePos, Vector3.zero, 101L, true, false, false, EmergentEngine.EmergentTier.Individual, 11.5f, out _, out float relAfter, out _);
                Check("Enemy harm relief reduces lane H_proj", relBefore == 0f && relAfter > 0.35f && hAfter < hBefore, $"H:{hBefore:F2}->{hAfter:F2} Rel:{relAfter:F2}");

                var baseInp = new EmergentEngine.EmergentInput
                {
                    Now = 12f, HasObjectiveTask = true, ObjectiveDist = 30f, ObjectiveUrgency = 0.85f,
                    SmoothedHarmNow = 0.15f, ProjectedHarm = hBefore, EnemyRelief = 0f, InCover = true
                };
                var relInp = baseInp;
                relInp.ProjectedHarm = hAfter;
                relInp.EnemyRelief = relAfter;
                var decBase = EmergentEngine.EvaluateDeliberative(in baseInp, in wDefault, default, 12f);
                var decRel  = EmergentEngine.EvaluateDeliberative(in relInp, in wDefault, default, 12f);
                Check("Enemy relief triggers higher-scoring Advance surge", decRel.Step0 == EmergentEngine.EmergentActionId.AdvanceObjective && decRel.Reason == "surge_enemy_relief" && decRel.Score > decBase.Score, $"base={decBase.Score:F2} relief={decRel.Score:F2} ({decRel.Reason})");
            }

            // 3. Platform-Relative Armor Immunity
            Console.WriteLine("[Group 3] Platform-Relative Armor Immunity");
            {
                var ring = new EmergentEngine.DangerStampRing();
                ring.StampFriendlyHarm(new Vector3(0f, 0f, 2f), new Vector3(0f, 0f, 40f), 101L, true, EmergentEngine.DangerWeaponClass.SmallArms, 0.85f, 15f, 20f, 10f);
                float hInf   = ring.EvaluateSpotProjectedHarm(Vector3.zero, Vector3.zero, 101L, true, isHeavyArmor: false, isLightArmor: false, EmergentEngine.EmergentTier.Individual, 11f, out _, out _, out _);
                float hLight = ring.EvaluateSpotProjectedHarm(Vector3.zero, Vector3.zero, 101L, true, isHeavyArmor: false, isLightArmor: true,  EmergentEngine.EmergentTier.Individual, 11f, out _, out _, out _);
                float hHeavy = ring.EvaluateSpotProjectedHarm(Vector3.zero, Vector3.zero, 101L, true, isHeavyArmor: true,  isLightArmor: false, EmergentEngine.EmergentTier.Individual, 11f, out _, out _, out _);
                Check("Heavy armor immune to small-arms H_proj; light scales partial", hHeavy == 0f && hLight > 0.10f && hLight < hInf && hInf > 0.50f, $"inf={hInf:F2} light={hLight:F2} heavy={hHeavy:F2}");

                ring.StampFriendlyHarm(new Vector3(0f, 0f, 3f), new Vector3(0f, 0f, 55f), 101L, true, EmergentEngine.DangerWeaponClass.AntiTank, 0.88f, 18f, 25f, 11f);
                float hHeavyAt = ring.EvaluateSpotProjectedHarm(Vector3.zero, Vector3.zero, 101L, true, isHeavyArmor: true, isLightArmor: false, EmergentEngine.EmergentTier.Individual, 11.5f, out _, out _, out _);
                Check("Heavy armor registers AntiTank sister penetration H_proj", hHeavyAt > 0.50f, $"heavyAT={hHeavyAt:F2}");
            }

            // 4. Safe(x, T) Duration Gating
            Console.WriteLine("[Group 4] Safe(x, T) Duration Gating");
            {
                float riskT = 0.46f;
                bool ok15 = EmergentEngine.IsSafeForDuration(0.42f, 1.5f, riskT);
                bool ok50 = EmergentEngine.IsSafeForDuration(0.42f, 5.0f, riskT);
                bool ok10 = EmergentEngine.IsSafeForDuration(0.42f, 10.0f, riskT);
                bool low10 = EmergentEngine.IsSafeForDuration(0.20f, 10.0f, riskT);
                Check("1.5s resupply allowed while 5s bandage / 10s repair blocked at moderate harm; 10s safe at low harm", ok15 && !ok50 && !ok10 && low10, $"1.5s={ok15} 5s={ok50} 10s={ok10} low10s={low10}");
            }

            // 5. Two-Speed Fast Reflex vs Hysteresis
            Console.WriteLine("[Group 5] Two-Speed Fast Reflex vs Hysteresis");
            {
                var inp = new EmergentEngine.EmergentInput
                {
                    Now = 20f, HasVisibleEnemy = true, CanHarmTarget = 0.85f, VisibleEnemyDist = 35f,
                    InCover = true, HasObjectiveTask = true, ObjectiveDist = 45f, ObjectiveUrgency = 0.4f,
                    SmoothedHarmNow = 0.25f, ProjectedHarm = 0.05f
                };
                var d0 = EmergentEngine.EvaluateDeliberative(in inp, in wDefault, default, 20f);
                var inpPerturb = inp;
                inpPerturb.Now = 20.3f;
                inpPerturb.SmoothedHarmNow = 0.28f;
                inpPerturb.ExposedSideOfWall = false;
                var d1 = EmergentEngine.EvaluateDeliberative(in inpPerturb, in wDefault, in d0, 20.3f);
                Check("Commitment hysteresis holds action on small noise", d0.Step0 == EmergentEngine.EmergentActionId.HoldAndFight && d1.Step0 == d0.Step0, $"{d0.Step0}->{d1.Step0}");

                inpPerturb.LiveGrenadeClose = true;
                bool rGren = EmergentEngine.EvaluateFastReflex(in inpPerturb, in wDefault, 20.3f, out var decGren);
                Check("LiveGrenade reflex overrides commitment immediately", rGren && decGren.Reflex == EmergentEngine.EmergentReflexKind.LiveGrenade && decGren.Step0 == EmergentEngine.EmergentActionId.EvadeGrenade, $"{decGren.Reflex}->{decGren.Step0}");

                var vehInp = new EmergentEngine.EmergentInput { Now = 21f, IsVehicle = true, IsHeavyArmor = true, HullBurningOrDoomed = true, SmoothedHarmNow = 0.95f };
                bool rDoom = EmergentEngine.EvaluateFastReflex(in vehInp, in wDefault, 21f, out var decDoom);
                Check("HullBurningOrDoomed triggers VehicleBailout reflex", rDoom && decDoom.Reflex == EmergentEngine.EmergentReflexKind.HullCookoffDoom && decDoom.Step0 == EmergentEngine.EmergentActionId.VehicleBailout, $"{decDoom.Reflex}->{decDoom.Step0}");

                var holdCovInp = new EmergentEngine.EmergentInput
                {
                    Now = 22f, InCover = true, HasObjectiveTask = true, InsideObjectiveZone = false,
                    HasVisibleEnemy = false, SmoothedHarmNow = 0.70f, ProjectedHarm = 0.15f
                };
                var decHoldCov = EmergentEngine.EvaluateDeliberative(in holdCovInp, in wDefault, default, 22f);
                Check("Covered bot under high harm without visible target holds cover (never default_patrols out)", decHoldCov.Step0 == EmergentEngine.EmergentActionId.HoldAndFight && decHoldCov.Reason == "default_hold_cover", $"{decHoldCov.Step0} ({decHoldCov.Reason})");
            }

            // 6. 2-3 Ply Prerequisite Chaining + Cumulative Chain Harm Rejection
            Console.WriteLine("[Group 6] 2-3 Ply Prerequisite Chains & Cumulative Harm Reject");
            {
                var ammoInp = new EmergentEngine.EmergentInput
                {
                    Now = 30f, AmmoEmpty = true, NearbyAmmoSource = true, HasVisibleEnemy = true,
                    CanHarmTarget = 0.85f, InCover = true, SmoothedHarmNow = 0.25f, ProjectedHarm = 0.0f
                };
                var decAmmo = EmergentEngine.EvaluateDeliberative(in ammoInp, in wDefault, default, 30f);
                Check("AmmoEmpty + VisibleEnemy chains ResupplyAmmo -> HoldAndFight", decAmmo.Step0 == EmergentEngine.EmergentActionId.ResupplyAmmo && decAmmo.Step1 == EmergentEngine.EmergentActionId.HoldAndFight, $"{decAmmo.Step0}->{decAmmo.Step1}");

                var bleedInp = new EmergentEngine.EmergentInput
                {
                    Now = 31f, IsBleeding = true, HasBandage = true, InCover = false, CoverAvailable = true,
                    SmoothedHarmNow = 0.50f, ProjectedHarm = 0.0f
                };
                var decBleed = EmergentEngine.EvaluateDeliberative(in bleedInp, in wDefault, default, 31f);
                Check("Exposed bleeding chains SeekCover -> SelfBandage", decBleed.Step0 == EmergentEngine.EmergentActionId.SeekCover && decBleed.Step1 == EmergentEngine.EmergentActionId.SelfBandage, $"{decBleed.Step0}->{decBleed.Step1}");

                var repairInp = new EmergentEngine.EmergentInput
                {
                    Now = 32f, IsVehicle = true, IsHeavyArmor = true, NeedsTrackOrEngineRepair = true,
                    HasSmokeGrenade = false, SmoothedHarmNow = 0.65f, ProjectedHarm = 0.35f, CanHarmTarget = 0.80f, HasVisibleEnemy = true
                };
                var decRepair = EmergentEngine.EvaluateDeliberative(in repairInp, in wDefault, default, 32f);
                Check("Unsafe 10s tank repair rejected -> fights buttoned", decRepair.UnsafePrereqRejected && decRepair.RejectedPrereqAction == EmergentEngine.EmergentActionId.VehicleFieldRepair && decRepair.Step0 == EmergentEngine.EmergentActionId.VehicleFaceAndFight, $"rej={decRepair.RejectedPrereqAction} act={decRepair.Step0}");

                var crewUpgInp = new EmergentEngine.EmergentInput
                {
                    Now = 33f, NeedsPrimaryWeaponUpgrade = true, NearbyAmmoSource = true, AmmoEmpty = false,
                    HasObjectiveTask = true, InsideObjectiveZone = false, ObjectiveDist = 80f, ObjectiveUrgency = 0.55f,
                    HasVisibleEnemy = true, VisibleEnemyDist = 55f, CanHarmTarget = 0.55f, SmoothedHarmNow = 0.10f
                };
                var decCrewUpg = EmergentEngine.EvaluateDeliberative(in crewUpgInp, in wDefault, default, 33f);
                Check("Pistol-only joined crewman prioritizes primary weapon scavenge over advancing", decCrewUpg.Step0 == EmergentEngine.EmergentActionId.ResupplyAmmo && decCrewUpg.Reason == "scavenge_primary_weapon", $"{decCrewUpg.Step0} ({decCrewUpg.Reason})");

                var crewCqbInp = crewUpgInp;
                crewCqbInp.Now = 34f;
                crewCqbInp.VisibleEnemyDist = 10f;
                crewCqbInp.PointBlankThreat = false;
                crewCqbInp.CanHarmTarget = 0.85f;
                var decCrewCqb = EmergentEngine.EvaluateDeliberative(in crewCqbInp, in wDefault, default, 34f);
                Check("Pistol-only crewman with enemy at CQB range fights instead of scavenging", decCrewCqb.Step0 == EmergentEngine.EmergentActionId.HoldAndFight, $"{decCrewCqb.Step0} ({decCrewCqb.Reason})");
            }

            // 7. IntentBoard Two-Mode Sharing + Non-Mutating Queries
            Console.WriteLine("[Group 7] IntentBoard Exclusive & CanAid MaxHelpers");
            {
                var board = new EmergentEngine.IntentBoard();
                bool q0 = board.IsClaimableExclusive(EmergentEngine.IntentKind.ExclusiveMedicPatient, 900L, 1L, 10f);
                Check("IsClaimableExclusive non-mutating", q0 && board.ActiveSlotCount == 0, $"slots={board.ActiveSlotCount}");
                bool c1 = board.TryClaimExclusive(EmergentEngine.IntentKind.ExclusiveMedicPatient, 900L, 1L, Vector3.zero, 5f, 10f);
                bool c2 = board.TryClaimExclusive(EmergentEngine.IntentKind.ExclusiveMedicPatient, 900L, 2L, Vector3.zero, 5f, 11f);
                board.ReleaseExclusive(EmergentEngine.IntentKind.ExclusiveMedicPatient, 900L, 1L);
                bool c3 = board.TryClaimExclusive(EmergentEngine.IntentKind.ExclusiveMedicPatient, 900L, 2L, Vector3.zero, 5f, 11.5f);
                Check("Exclusive mutex grants owner1, blocks owner2 until release", c1 && !c2 && c3);

                board.PostCanAid(EmergentEngine.IntentKind.CanAidOverwatchMedic, 777L, 50L, new Vector3(10f, 0f, 0f), 2, 8f, 10f);
                bool openCheck = board.HasOpenCanAid(EmergentEngine.IntentKind.CanAidOverwatchMedic, Vector3.zero, 30f, 51L, 10.5f);
                bool j1 = board.TryJoinCanAid(EmergentEngine.IntentKind.CanAidOverwatchMedic, Vector3.zero, 30f, 51L, 10.5f, out _, out _);
                bool j2 = board.TryJoinCanAid(EmergentEngine.IntentKind.CanAidOverwatchMedic, Vector3.zero, 30f, 52L, 10.5f, out _, out _);
                bool anyOverflow = false;
                for (long id = 53L; id <= 60L; id++)
                {
                    if (board.TryJoinCanAid(EmergentEngine.IntentKind.CanAidOverwatchMedic, Vector3.zero, 30f, id, 10.5f, out _, out _))
                        anyOverflow = true;
                }
                bool fullCheck = board.HasOpenCanAid(EmergentEngine.IntentKind.CanAidOverwatchMedic, Vector3.zero, 30f, 61L, 10.5f);
                Check("CanAid accepts 2 helpers, non-mutating check preserves capacity, blocks #3..10", openCheck && j1 && j2 && !anyOverflow && !fullCheck);
            }

            // 8. Radio Fog-of-War Honesty + MIA Timeout
            Console.WriteLine("[Group 8] Radio Fog-of-War Honesty + MIA Timeout");
            {
                var ring = new EmergentEngine.DangerStampRing();
                Vector3 pos = new Vector3(20f, 0f, 20f);
                ring.StampFriendlyHarm(pos, new Vector3(20f, 0f, 45f), 50L, reportedToNet: false, EmergentEngine.DangerWeaponClass.SmallArms, 0.72f, 15f, 20f, 10f);
                float netBlind = ring.EvaluateSpotProjectedHarm(pos, Vector3.zero, 99L, true, false, false, EmergentEngine.EmergentTier.TeamNet, 11f, out _, out _, out _);
                float t1Local  = ring.EvaluateSpotProjectedHarm(pos, pos + new Vector3(4f, 0f, 0f), 50L, false, false, false, EmergentEngine.EmergentTier.Individual, 11f, out _, out _, out _);
                Check("Unreported stamp invisible to TeamNet yet felt by local squad", netBlind == 0f && t1Local > 0.35f, $"net={netBlind:F2} local={t1Local:F2}");

                ring.StampMiaCommsTimeout(pos, 50L, 0.78f, 20f);
                float netMia = ring.EvaluateSpotProjectedHarm(pos, Vector3.zero, 99L, true, false, false, EmergentEngine.EmergentTier.TeamNet, 21f, out _, out _, out _);
                var t3Inp = new EmergentEngine.Tier3NetInput
                {
                    Now = 21f, ActiveSquads = 4, MiaSilentTimeouts = 1, LaneHarmHeat = netMia, TicketRatio01 = 0.75f,
                    SmokeAvailable = true, ArtilleryAvailable = true, AlternativeFlankOpen = true
                };
                var t3Dec = EmergentEngine.EvaluateTier3Net(in t3Inp, in usProf);
                bool validMiaLever = t3Dec.PrimaryLever == EmergentEngine.Tier3NetLever.SmokeBarrage ||
                                     t3Dec.PrimaryLever == EmergentEngine.Tier3NetLever.ArtilleryHE ||
                                     t3Dec.PrimaryLever == EmergentEngine.Tier3NetLever.ShiftAxisFlank;
                Check("MIA comms timeout surfaces in TeamNet & triggers counter-lever", netMia > 0.35f && validMiaLever, $"netMia={netMia:F2} lever={t3Dec.PrimaryLever}");
            }

            // 9. Tier-Inverted Priority + Sector-Scoped DesperationBias
            Console.WriteLine("[Group 9] Tier-Inverted Priority + Sector DesperationBias");
            {
                var baseW = EmergentEngine.ComputeWeights(in gerProf, VeteranAndTacticsPatches.SoldierPersonality.Rifleman_Regular, 0.4f, 555u, desperationBias: 0f);
                var despW = EmergentEngine.ComputeWeights(in gerProf, VeteranAndTacticsPatches.SoldierPersonality.Rifleman_Regular, 0.4f, 555u, desperationBias: 0.45f);
                var t3Crisis = new EmergentEngine.Tier3NetInput
                {
                    Now = 50f, ActiveSquads = 3, BalkingSquads = 1, LaneHarmHeat = 0.60f,
                    TicketRatio01 = 0.18f, CriticalObjectiveThreat01 = 0.80f,
                    SmokeAvailable = false, ArtilleryAvailable = false, TanksAvailable = false, CasAvailable = false
                };
                var t3Dec = EmergentEngine.EvaluateTier3Net(in t3Crisis, in gerProf);
                Check("Baseline T1 WSurvive > WWin; T3 exhaustion emits SectorDesperationBias shifting T1 WWin/Risk",
                    baseW.WSurvive > baseW.WWin &&
                    t3Dec.PrimaryLever == EmergentEngine.Tier3NetLever.SectorDesperationBias &&
                    t3Dec.SectorDesperationBias >= 0.30f &&
                    despW.WWin > baseW.WWin && despW.RiskThreshold > baseW.RiskThreshold && despW.WSurvive < baseW.WSurvive,
                    $"base(S={baseW.WSurvive:F2},W={baseW.WWin:F2},R={baseW.RiskThreshold:F2}) -> desp(S={despW.WSurvive:F2},W={despW.WWin:F2},R={despW.RiskThreshold:F2}) T3={t3Dec.PrimaryLever}/{t3Dec.SectorDesperationBias:F2}");

                var auraW = EmergentEngine.ComputeWeights(in usProf, VeteranAndTacticsPatches.SoldierPersonality.Rifleman_Regular, 0.4f, 555u, leaderMoraleDelta: 0.14f);
                var plainW = EmergentEngine.ComputeWeights(in usProf, VeteranAndTacticsPatches.SoldierPersonality.Rifleman_Regular, 0.4f, 555u, leaderMoraleDelta: 0f);
                var shockW = EmergentEngine.ComputeWeights(in usProf, VeteranAndTacticsPatches.SoldierPersonality.Rifleman_Regular, 0.4f, 555u, leaderMoraleDelta: -0.15f);
                Check("Alive SL bravery aura boosts RiskThreshold/WWin & lowers WSurvive",
                    auraW.RiskThreshold > plainW.RiskThreshold && auraW.WWin > plainW.WWin && auraW.WSurvive < plainW.WSurvive,
                    $"plain(S={plainW.WSurvive:F2},W={plainW.WWin:F2},R={plainW.RiskThreshold:F2}) -> aura(S={auraW.WSurvive:F2},W={auraW.WWin:F2},R={auraW.RiskThreshold:F2})");

                var borderInp = new EmergentEngine.EmergentInput
                {
                    Now = 52f, InCover = false, CoverAvailable = true, HasObjectiveTask = true,
                    InsideObjectiveZone = false, ObjectiveDist = 45f, ObjectiveUrgency = 0.55f,
                    SmoothedHarmNow = 0.36f, ProjectedHarm = 0.05f
                };
                var decAuraBorder = EmergentEngine.EvaluateDeliberative(in borderInp, in auraW, default, 52f);
                var decShockBorder = EmergentEngine.EvaluateDeliberative(in borderInp, in shockW, default, 52f);
                Check("SL-death morale shock shifts borderline exposed advancing soldier into SeekCover",
                    shockW.RiskThreshold < plainW.RiskThreshold && shockW.WSurvive > plainW.WSurvive &&
                    decAuraBorder.Step0 == EmergentEngine.EmergentActionId.AdvanceObjective &&
                    decShockBorder.Step0 == EmergentEngine.EmergentActionId.SeekCover,
                    $"aura={decAuraBorder.Step0} shock={decShockBorder.Step0} shockR={shockW.RiskThreshold:F2}");
            }

            // 10. Doctrine x Personality x Individualism Matrix
            Console.WriteLine("[Group 10] Doctrine x Personality x Individualism");
            {
                var wUS   = EmergentEngine.ComputeWeights(in usProf,   VeteranAndTacticsPatches.SoldierPersonality.Rifleman_Regular, 0.4f, 777u);
                var wGer  = EmergentEngine.ComputeWeights(in gerProf,  VeteranAndTacticsPatches.SoldierPersonality.Rifleman_Regular, 0.4f, 777u);
                var wUssr = EmergentEngine.ComputeWeights(in ussrProf, VeteranAndTacticsPatches.SoldierPersonality.Rifleman_Regular, 0.4f, 777u);
                var wFin  = EmergentEngine.ComputeWeights(in finProf,  VeteranAndTacticsPatches.SoldierPersonality.Rifleman_Regular, 0.4f, 777u);
                var wJpn  = EmergentEngine.ComputeWeights(in jpnProf,  VeteranAndTacticsPatches.SoldierPersonality.Rifleman_Regular, 0.4f, 777u);
                Check("5 doctrines mutate biases & individualism distinctly",
                    wUS.BiasSmoke > wUssr.BiasSmoke &&
                    wGer.BiasSuppress > wUssr.BiasSuppress &&
                    wFin.Individualism > wUssr.Individualism &&
                    wFin.BiasFlank > wUS.BiasFlank &&
                    wJpn.BiasBayonet > wUS.BiasBayonet &&
                    wUS.BiasAid > wJpn.BiasAid,
                    $"US.Smk={wUS.BiasSmoke:F2} GER.Sup={wGer.BiasSuppress:F2} FIN.Ind={wFin.Individualism:F2} JPN.Bay={wJpn.BiasBayonet:F2}");

                var wHeroic = EmergentEngine.ComputeWeights(in usProf, VeteranAndTacticsPatches.SoldierPersonality.Medic_Heroic, 0.4f, 888u);
                var wTriage = EmergentEngine.ComputeWeights(in usProf, VeteranAndTacticsPatches.SoldierPersonality.Medic_Triage, 0.4f, 888u);
                var wStalk  = EmergentEngine.ComputeWeights(in finProf, VeteranAndTacticsPatches.SoldierPersonality.Marksman_Stalker, 0.4f, 888u);
                var wAnchor = EmergentEngine.ComputeWeights(in gerProf, VeteranAndTacticsPatches.SoldierPersonality.Gunner_Anchor, 0.4f, 888u);
                Check("Personalities shift Risk/Aid/Individualism cleanly",
                    wHeroic.RiskThreshold > wTriage.RiskThreshold &&
                    wHeroic.WAid > wTriage.WAid &&
                    wStalk.Individualism > wAnchor.Individualism,
                    $"Hero(R={wHeroic.RiskThreshold:F2},A={wHeroic.WAid:F2}) > Triage(R={wTriage.RiskThreshold:F2},A={wTriage.WAid:F2}); StalkInd={wStalk.Individualism:F2} > AncInd={wAnchor.Individualism:F2}");
            }

            // 11. Compact Stimulus Flag Packing
            Console.WriteLine("[Group 11] Compact Stimulus Flag Packing");
            {
                var flagInp = new EmergentEngine.EmergentInput
                {
                    HasVisibleEnemy = true,
                    IsBleeding = true,
                    HasSmokeGrenade = true,
                    IsAtCapable = true,
                    InsideObjectiveZone = true,
                    DoorwayFreshCasualtyAhead = true,
                    LiveGrenadeClose = true,
                    NearbyAmmoSource = true,
                    PointBlankThreat = true
                };
                uint packed = EmergentEngine.PackInputFlags(in flagInp, unsafePrereqRejected: true);
                uint expected = (1u << 0) | (1u << 3) | (1u << 5) | (1u << 8) | (1u << 13) |
                                (1u << 19) | (1u << 21) | (1u << 24) | (1u << 25) | (1u << 27);
                Check("PackInputFlags packs exact 28-bit stimulus mask including UnsafePrereqRejected",
                    packed == expected && (packed & (1u << 1)) == 0u && (packed & (1u << 26)) == 0u,
                    $"packed=0x{packed:X} expected=0x{expected:X}");
            }

            // 12. CQB Immediate Combat Lock (5m enemy beats Flank/Advance/PopSmoke & guards PenetratingFire reflex)
            Console.WriteLine("[Group 12] CQB Immediate Combat Lock");
            {
                var cqbInp = new EmergentEngine.EmergentInput
                {
                    Now = 60f, HasVisibleEnemy = true, CanHarmTarget = 0.90f, VisibleEnemyDist = 5.0f,
                    InCover = false, HasSmokeGrenade = true, HasObjectiveTask = true, ObjectiveDist = 50f,
                    ObjectiveUrgency = 0.85f, FlankCoverAvailable = true, AllyPinningThreat = true,
                    SmoothedHarmNow = 0.82f, ProjectedHarm = 0.45f
                };
                bool reflexFired = EmergentEngine.EvaluateFastReflex(in cqbInp, in wDefault, 60f, out var rDec);
                var prevFlank = new EmergentEngine.EmergentDecision { Step0 = EmergentEngine.EmergentActionId.FlankManeuver, CommitUntil = 62f };
                var cqbDelib = EmergentEngine.EvaluateDeliberative(in cqbInp, in wDefault, in prevFlank, 60.5f);
                Check("CQB 5m armed enemy suppresses SuddenPenetratingFire turn-away & breaks Flank into Engage",
                    !reflexFired && cqbDelib.Step0 == EmergentEngine.EmergentActionId.HoldAndFight && cqbDelib.Reason == "cqb_snap_engage",
                    $"reflex={reflexFired} ({rDec.Reflex}) delib={cqbDelib.Step0} ({cqbDelib.Reason}) vs {cqbDelib.RunnerUp}");
            }

            // 13. Emergent Air Mission (Strike Bombers Run CAS vs Distant Enemy Air, Evade When Jumped, Cleaners Intercept)
            Console.WriteLine("[Group 13] Emergent Air Mission Evaluator");
            {
                var pilotW = EmergentEngine.ComputeWeights(in gerProf, VeteranAndTacticsPatches.SoldierPersonality.Pilot_Ace, 0.5f, 321u, 0f, isLeader: true);
                var distantFighterCas = new EmergentEngine.AirMissionInput
                {
                    IsBomber = false, HasBombs = true, HasPilotGunAmmo = true, HasAntiArmorCannons = false,
                    HasEnemyAir = true, NearestEnemyAirDist = 2400f, EnemyAirIsBomber = false,
                    HasGroundTarget = true, BestGroundTargetScore01 = 0.72f, GroundTargetIsArmorOrCluster = true
                };
                var casDec = EmergentEngine.EvaluateAirMission(in distantFighterCas, in pilotW);

                var jumpedCas = distantFighterCas;
                jumpedCas.UnderFireByAir = true;
                jumpedCas.NearestEnemyAirDist = 520f;
                var jumpDec = EmergentEngine.EvaluateAirMission(in jumpedCas, in pilotW);

                var heavyBomberUnderFighter = new EmergentEngine.AirMissionInput
                {
                    IsBomber = true, HasBombs = true, HasPilotGunAmmo = true,
                    HasEnemyAir = true, NearestEnemyAirDist = 700f, UnderFireByAir = false,
                    HasGroundTarget = true, BestGroundTargetScore01 = 0.75f, GroundTargetIsArmorOrCluster = true
                };
                var bmbDec = EmergentEngine.EvaluateAirMission(in heavyBomberUnderFighter, in pilotW);

                var cleanFighterIntercept = new EmergentEngine.AirMissionInput
                {
                    IsBomber = false, HasBombs = false, HasPilotGunAmmo = true,
                    HasEnemyAir = true, NearestEnemyAirDist = 800f, EnemyAirIsBomber = true,
                    HasGroundTarget = true, BestGroundTargetScore01 = 0.45f, FriendlyGroundUnderThreat = true
                };
                var intDec = EmergentEngine.EvaluateAirMission(in cleanFighterIntercept, in pilotW);

                var midFighterWithBombs = new EmergentEngine.AirMissionInput
                {
                    IsBomber = false, HasBombs = true, HasPilotGunAmmo = true,
                    HasEnemyAir = true, NearestEnemyAirDist = 850f, EnemyAirIsBomber = false,
                    UnderFireByAir = false,
                    HasGroundTarget = true, BestGroundTargetScore01 = 0.72f, GroundTargetIsArmorOrCluster = true
                };
                var midBombRunDec = EmergentEngine.EvaluateAirMission(in midFighterWithBombs, in pilotW);

                var closeFighterDogfight = midFighterWithBombs;
                closeFighterDogfight.NearestEnemyAirDist = 450f;
                var closeDogfightDec = EmergentEngine.EvaluateAirMission(in closeFighterDogfight, in pilotW);

                Check("Strike delivers bombs past >550m air, defends when jumped or <550m, heavy bomber bombs, clean fighter intercepts bomber",
                    casDec.Action == EmergentEngine.AirActionId.AttackGround &&
                    midBombRunDec.Action == EmergentEngine.AirActionId.AttackGround &&
                    closeDogfightDec.Action == EmergentEngine.AirActionId.InterceptAir &&
                    jumpDec.Action == EmergentEngine.AirActionId.InterceptAir &&
                    bmbDec.Action != EmergentEngine.AirActionId.InterceptAir &&
                    intDec.Action == EmergentEngine.AirActionId.InterceptAir,
                    $"cas={casDec.Action} midBomb={midBombRunDec.Action} closeDog={closeDogfightDec.Action} jumped={jumpDec.Action} bmb={bmbDec.Action} clean={intDec.Action}");
            }

            // 14. Squad Affinity Cohesiveness
            Console.WriteLine("[Group 14] Squad Affinity Cohesiveness");
            {
                var medBase = new EmergentEngine.EmergentInput
                {
                    Now = 70f, IsMedic = true, HasInjuredAlly = true, InjuredAllySameSquad = false,
                    SmoothedHarmNow = 0.15f, ProjectedHarm = 0.05f
                };
                var medSquad = medBase;
                medSquad.InjuredAllySameSquad = true;
                var decOther = EmergentEngine.EvaluateDeliberative(in medBase, in wDefault, default, 70f);
                var decSquad = EmergentEngine.EvaluateDeliberative(in medSquad, in wDefault, default, 70f);

                var board = new EmergentEngine.IntentBoard();
                board.PostCanAid(EmergentEngine.IntentKind.CanAidOverwatchMedic, 1001L, 10L, new Vector3(12f, 0f, 0f), 2, 10f, 70f, originSquadId: 999L);
                board.PostCanAid(EmergentEngine.IntentKind.CanAidOverwatchMedic, 1002L, 20L, new Vector3(16f, 0f, 0f), 2, 10f, 70f, originSquadId: 50L);
                bool joinedOwnSq = board.TryJoinCanAid(EmergentEngine.IntentKind.CanAidOverwatchMedic, Vector3.zero, 42f, 77L, 50L, 70.5f, out _, out long joinedKey);
                Check("MedicHeal scores higher for own squad & IntentBoard prefers own-squad CanAid over closer external squad",
                    decSquad.Score > decOther.Score && joinedOwnSq && joinedKey == 1002L,
                    $"ownMed={decSquad.Score:F2} > otherMed={decOther.Score:F2}, joinedKey={joinedKey}");
            }

            // 15. Clustered-Enemy FragFlush & Exposed Drag Guard
            Console.WriteLine("[Group 15] Clustered-Enemy FragFlush & Exposed Drag Guard");
            {
                var clusterInp = new EmergentEngine.EmergentInput
                {
                    Now = 75f, HasFragGrenade = true, HasVisibleEnemy = true, VisibleEnemyDist = 18.0f,
                    CanHarmTarget = 0.70f, TargetBehindCover = false, ClusteredEnemiesAtThreat = 3,
                    InCover = true, SmoothedHarmNow = 0.25f, ProjectedHarm = 0.10f
                };
                var fragDec = EmergentEngine.EvaluateDeliberative(in clusterInp, in wDefault, default, 75f);

                var exposedDragInp = new EmergentEngine.EmergentInput
                {
                    Now = 76f, InCover = false, HasVisibleEnemy = true, VisibleEnemyDist = 16.0f,
                    CanHarmTarget = 0.85f, HasDownedAllyToDrag = true, SmoothedHarmNow = 0.20f, ProjectedHarm = 0.05f
                };
                var dragDec = EmergentEngine.EvaluateDeliberative(in exposedDragInp, in wDefault, default, 76f);

                Check("Visible clustered enemies trigger FragFlush & exposed <=24m enemy blocks open DragCasualty",
                    fragDec.Step0 == EmergentEngine.EmergentActionId.FragFlush &&
                    fragDec.Reason == "frag_cluster" &&
                    dragDec.Step0 != EmergentEngine.EmergentActionId.DragCasualty,
                    $"frag={fragDec.Step0}({fragDec.Reason}) exposedDrag={dragDec.Step0}");
            }

            // 16. Objective Ticking Contrary to Win Condition -> Sweep Contesters
            Console.WriteLine("[Group 16] Objective Ticking Contrary to Win Condition -> Sweep Contesters");
            {
                var sweepInp = new EmergentEngine.EmergentInput
                {
                    Now = 80f, HasObjectiveTask = true, InsideObjectiveZone = true, InCover = true,
                    HasVisibleEnemy = false, ObjectiveTickingAgainstUs = true, ObjectiveUrgency = 0.75f,
                    SmoothedHarmNow = 0.15f, ProjectedHarm = 0.05f
                };
                var sweepDec = EmergentEngine.EvaluateDeliberative(in sweepInp, in wDefault, default, 80f);
                Check("Objective ticking against win condition while inside cap sweeps out contesters instead of passive hold",
                    sweepDec.Step0 == EmergentEngine.EmergentActionId.AdvanceObjective &&
                    sweepDec.Reason == "sweep_cap_contesters",
                    $"sweep={sweepDec.Step0} ({sweepDec.Reason}) score={sweepDec.Score:F2}");
            }

            // 17. H.A.R.M. Pass 4: Radioman Weights & Guards, Blind Long-Range SuppressPin Gate, Safe 0-Sup Bandage
            Console.WriteLine("[Group 17] Radioman Preservation, Blind SuppressPin Range Gate & Safe 0-Sup Bandage");
            {
                var wRifle = EmergentEngine.ComputeWeights(in gerProf, VeteranAndTacticsPatches.SoldierPersonality.Rifleman_Regular, 0.5f, 901u, isLeader: false, isRadioman: false);
                var wRadio = EmergentEngine.ComputeWeights(in gerProf, VeteranAndTacticsPatches.SoldierPersonality.Rifleman_Regular, 0.5f, 901u, isLeader: false, isRadioman: true);
                Check("Radioman weights boost survival and tighten risk threshold",
                    wRadio.WSurvive > wRifle.WSurvive &&
                    wRadio.RiskThreshold < wRifle.RiskThreshold &&
                    wRadio.Individualism < wRifle.Individualism,
                    $"WSurv={wRadio.WSurvive:F2}>{wRifle.WSurvive:F2} Risk={wRadio.RiskThreshold:F2}<{wRifle.RiskThreshold:F2} Ind={wRadio.Individualism:F2}<{wRifle.Individualism:F2}");

                var radInp = new EmergentEngine.EmergentInput
                {
                    Now = 82f, IsRadioman = true, RadioLinkDrifting = true,
                    InCover = true, FlankCoverAvailable = true, AllyPinningThreat = true,
                    HasSurrenderedPrisoner = true, HasVisibleEnemy = false,
                    SmoothedHarmNow = 0.05f, ProjectedHarm = 0.02f
                };
                var radDec = EmergentEngine.EvaluateDeliberative(in radInp, in wRadio, default, 82f);
                Check("Radioman blocks FlankManeuver/LiberatePrisoner and prioritizes MaintainRadioLink",
                    radDec.Step0 != EmergentEngine.EmergentActionId.FlankManeuver &&
                    radDec.Step0 != EmergentEngine.EmergentActionId.LiberatePrisoner &&
                    radDec.Step0 == EmergentEngine.EmergentActionId.MaintainRadioLink,
                    $"radAct={radDec.Step0} ({radDec.Reason})");

                var blindFarSup = new EmergentEngine.EmergentInput
                {
                    Now = 84f, IsMachineGunnerOrBipod = true, InCover = true,
                    HasVisibleEnemy = false, HasLastKnownThreat = true, LastKnownThreatDist = 240f,
                    CanHarmTarget = 0.55f, SquadDirective = EmergentEngine.Tier2SquadDirective.AnvilPin,
                    SmoothedHarmNow = 0.10f, ProjectedHarm = 0.02f
                };
                var blindFarDec = EmergentEngine.EvaluateDeliberative(in blindFarSup, in wDefault, default, 84f);
                Check("Blind long-range (240m) SuppressPin blocked",
                    blindFarDec.Step0 != EmergentEngine.EmergentActionId.SuppressPin,
                    $"blind240={blindFarDec.Step0} ({blindFarDec.Reason})");

                var unharmArmorSup = new EmergentEngine.EmergentInput
                {
                    Now = 85f, IsMachineGunnerOrBipod = true, InCover = true,
                    HasVisibleEnemy = true, VisibleEnemyDist = 60f, CanHarmTarget = 0.0f,
                    SquadDirective = EmergentEngine.Tier2SquadDirective.AnvilPin,
                    SmoothedHarmNow = 0.10f, ProjectedHarm = 0.02f
                };
                var unharmDec = EmergentEngine.EvaluateDeliberative(in unharmArmorSup, in wDefault, default, 85f);
                Check("Unharmable target (CanHarm=0) blocks SuppressPin",
                    unharmDec.Step0 != EmergentEngine.EmergentActionId.SuppressPin,
                    $"armorSup={unharmDec.Step0} ({unharmDec.Reason})");

                var blindNearSup = new EmergentEngine.EmergentInput
                {
                    Now = 86f, IsMachineGunnerOrBipod = true, InCover = true,
                    HasVisibleEnemy = false, HasLastKnownThreat = true, LastKnownThreatDist = 90f,
                    CanHarmTarget = 0.55f, SquadDirective = EmergentEngine.Tier2SquadDirective.AnvilPin,
                    SmoothedHarmNow = 0.10f, ProjectedHarm = 0.02f
                };
                var blindNearDec = EmergentEngine.EvaluateDeliberative(in blindNearSup, in wDefault, default, 86f);
                Check("Blind in-range (90m) MG SuppressPin still allowed",
                    blindNearDec.Step0 == EmergentEngine.EmergentActionId.SuppressPin,
                    $"blind90={blindNearDec.Step0} ({blindNearDec.Reason})");

                var safeBandageInp = new EmergentEngine.EmergentInput
                {
                    Now = 88f, IsBleeding = true, HasBandage = true, InCover = true,
                    SmoothedHarmNow = 0.0f, ProjectedHarm = 0.0f
                };
                var bandageDec = EmergentEngine.EvaluateDeliberative(in safeBandageInp, in wDefault, default, 88f);
                Check("Bleeding in cover at 0 suppression chooses SelfBandage",
                    bandageDec.Step0 == EmergentEngine.EmergentActionId.SelfBandage,
                    $"bandage={bandageDec.Step0} ({bandageDec.Reason})");
            }

            // 18. H.A.R.M. Single-Authority Consolidation Checks
            Console.WriteLine("[Group 18] H.A.R.M. Single-Authority Prereqs, Armor & Sudden-Fire Reflex");
            {
                var expBleedInp = new EmergentEngine.EmergentInput
                {
                    Now = 90f, IsBleeding = true, HasBandage = true, InCover = false, CoverAvailable = true,
                    SmoothedHarmNow = 0.52f, ProjectedHarm = 0.05f
                };
                var expBleedDec = EmergentEngine.EvaluateDeliberative(in expBleedInp, in wDefault, default, 90f);
                Check("Exposed bleeding bot chains SeekCover -> SelfBandage without legacy SequentialUpdate hijack",
                    expBleedDec.Step0 == EmergentEngine.EmergentActionId.SeekCover &&
                    expBleedDec.Step1 == EmergentEngine.EmergentActionId.SelfBandage,
                    $"expBleed={expBleedDec.Step0}->{expBleedDec.Step1}");

                var armorEvadeInp = new EmergentEngine.EmergentInput
                {
                    Now = 92f, HasVisibleEnemy = true, VisibleEnemyDist = 30f, CanHarmTarget = 0.0f,
                    UncounterableArmorClose = true, InCover = false, CoverAvailable = true, HasSmokeGrenade = true,
                    SmoothedHarmNow = 0.65f, ProjectedHarm = 0.30f
                };
                var armorDec = EmergentEngine.EvaluateDeliberative(in armorEvadeInp, in wDefault, default, 92f);
                Check("Rifleman facing uncounterable armor evades/smokes instead of fighting",
                    armorDec.Step0 == EmergentEngine.EmergentActionId.SeekCover ||
                    armorDec.Step0 == EmergentEngine.EmergentActionId.PopSmoke ||
                    armorDec.Step0 == EmergentEngine.EmergentActionId.FallbackRegroup,
                    $"armor={armorDec.Step0} ({armorDec.Reason})");

                var spikeInp = new EmergentEngine.EmergentInput
                {
                    Now = 94f, SmoothedHarmNow = 0.85f, ProjectedHarm = 0.15f,
                    InCover = false, CoverAvailable = true, HasVisibleEnemy = true, VisibleEnemyDist = 35f
                };
                bool gotSpike = EmergentEngine.EvaluateFastReflex(in spikeInp, in wDefault, 94f, out var spikeDec);
                Check("Sudden penetrating fire reflex triggers SeekCover without OnSuppressed legacy halt",
                    gotSpike &&
                    spikeDec.Reflex == EmergentEngine.EmergentReflexKind.SuddenPenetratingFire &&
                    spikeDec.Step0 == EmergentEngine.EmergentActionId.SeekCover,
                    $"got={gotSpike} {spikeDec.Reflex}/{spikeDec.Step0}");

                var bleedCqbInp = new EmergentEngine.EmergentInput
                {
                    Now = 95f, IsBleeding = true, HasBandage = true, InCover = false, CoverAvailable = true,
                    HasVisibleEnemy = true, AmmoEmpty = false, CanHarmTarget = 0.85f, VisibleEnemyDist = 5f,
                    SmoothedHarmNow = 0.70f, ProjectedHarm = 0.15f
                };
                bool gotBleedCqb = EmergentEngine.EvaluateFastReflex(in bleedCqbInp, in wDefault, 95f, out var bleedCqbDec);
                Check("Bleeding bot in <9m CQB does not turn away via reflex_bleed_seek_cover",
                    !gotBleedCqb,
                    $"got={gotBleedCqb} {bleedCqbDec.Reflex}/{bleedCqbDec.Step0}");

                var bleedFarInp = bleedCqbInp;
                bleedFarInp.VisibleEnemyDist = 35f;
                bool gotBleedFar = EmergentEngine.EvaluateFastReflex(in bleedFarInp, in wDefault, 95f, out var bleedFarDec);
                Check("Bleeding bot outside CQB still triggers LethalBleedExposed SeekCover reflex",
                    gotBleedFar &&
                    bleedFarDec.Reflex == EmergentEngine.EmergentReflexKind.LethalBleedExposed &&
                    bleedFarDec.Step0 == EmergentEngine.EmergentActionId.SeekCover,
                    $"got={gotBleedFar} {bleedFarDec.Reflex}/{bleedFarDec.Step0}");

                var acoustAdvInp = new EmergentEngine.EmergentInput
                {
                    Now = 95.5f, CloseAcousticThreat = true, HasVisibleEnemy = false, AmmoEmpty = false,
                    CurrentStep0 = EmergentEngine.EmergentActionId.AdvanceObjective
                };
                bool gotAcoust = EmergentEngine.EvaluateFastReflex(in acoustAdvInp, in wDefault, 95.5f, out var acoustDec);
                var acoustCovInp = acoustAdvInp;
                acoustCovInp.CurrentStep0 = EmergentEngine.EmergentActionId.SeekCover;
                bool gotAcoustInCov = EmergentEngine.EvaluateFastReflex(in acoustCovInp, in wDefault, 95.5f, out _);
                Check("CloseAcousticThreat triggers CloseAcousticAlert HoldAndFight while advancing, but not over SeekCover",
                    gotAcoust && acoustDec.Reflex == EmergentEngine.EmergentReflexKind.CloseAcousticAlert &&
                    acoustDec.Step0 == EmergentEngine.EmergentActionId.HoldAndFight && !gotAcoustInCov,
                    $"got={gotAcoust} {acoustDec.Reflex}/{acoustDec.Step0} inCov={gotAcoustInCov}");

                var covBleedHighHarmInp = new EmergentEngine.EmergentInput
                {
                    Now = 96f, InCover = true, IsBleeding = true, HasBandage = true,
                    SmoothedHarmNow = 0.85f, ProjectedHarm = 0.25f,
                    HasVisibleEnemy = true, VisibleEnemyDist = 35f, CanHarmTarget = 0.80f
                };
                var decCovBleed = EmergentEngine.EvaluateDeliberative(in covBleedHighHarmInp, in wDefault, default, 96f);
                Check("Covered bleeding soldier under high harm bandages instead of peeking",
                    decCovBleed.Step0 == EmergentEngine.EmergentActionId.SelfBandage,
                    $"{decCovBleed.Step0} ({decCovBleed.Reason})");

                var expHeavyFireInp = new EmergentEngine.EmergentInput
                {
                    Now = 97f, InCover = false, CoverAvailable = true,
                    SmoothedHarmNow = 0.66f, AllyPinningThreat = true,
                    HasObjectiveTask = true, ObjectiveDist = 55f, ObjectiveUrgency = 0.60f
                };
                var decExpHeavy = EmergentEngine.EvaluateDeliberative(in expHeavyFireInp, in wDefault, default, 97f);
                Check("Exposed soldier under heavy direct fire seeks cover instead of advancing",
                    decExpHeavy.Step0 == EmergentEngine.EmergentActionId.SeekCover,
                    $"{decExpHeavy.Step0} ({decExpHeavy.Reason})");
            }

            // 19. Battlefield Scavenging: Bandages, AT Weapons, Grenades & Lull Priority
            Console.WriteLine("[Group 19] Battlefield Scavenging: Bandages, AT Weapons, Grenades & Lull Priority");
            {
                var bleedScavInp = new EmergentEngine.EmergentInput
                {
                    Now = 96f, IsBleeding = true, HasBandage = false, NearbyAmmoSource = true,
                    SmoothedHarmNow = 0.22f, ProjectedHarm = 0.0f
                };
                var bleedScavDec = EmergentEngine.EvaluateDeliberative(in bleedScavInp, in wDefault, default, 96f);
                Check("Bleeding soldier without bandage + NearbyAmmoSource chains ResupplyAmmo -> SelfBandage",
                    bleedScavDec.Step0 == EmergentEngine.EmergentActionId.ResupplyAmmo &&
                    bleedScavDec.Step1 == EmergentEngine.EmergentActionId.SelfBandage &&
                    bleedScavDec.Reason == "prereq_bandage_scavenge",
                    $"{bleedScavDec.Step0}->{bleedScavDec.Step1} ({bleedScavDec.Reason})");

                var atScavInp = new EmergentEngine.EmergentInput
                {
                    Now = 98f, HasVisibleEnemy = true, VisibleEnemyDist = 35f, CanHarmTarget = 0.0f,
                    UncounterableArmorClose = true, InCover = true, CoverAvailable = true,
                    NeedsAtWeaponScavenge = true, NearbyAmmoSource = true,
                    SmoothedHarmNow = 0.20f, ProjectedHarm = 0.0f
                };
                var atScavDec = EmergentEngine.EvaluateDeliberative(in atScavInp, in wDefault, default, 98f);
                Check("Covered rifleman facing heavy armor scavenges nearby AT weapon",
                    atScavDec.Step0 == EmergentEngine.EmergentActionId.ResupplyAmmo &&
                    atScavDec.Step1 == EmergentEngine.EmergentActionId.HoldAndFight &&
                    atScavDec.Reason == "scavenge_at_weapon",
                    $"{atScavDec.Step0}->{atScavDec.Step1} ({atScavDec.Reason})");

                var lullInp = new EmergentEngine.EmergentInput
                {
                    Now = 100f, HasVisibleEnemy = false, SmoothedHarmNow = 0.04f, ProjectedHarm = 0.0f,
                    HasObjectiveTask = true, InsideObjectiveZone = false, ObjectiveDist = 60f, ObjectiveUrgency = 0.45f,
                    ObjectiveTickingAgainstUs = false, NearbyAmmoSource = true
                };
                var lullDec = EmergentEngine.EvaluateDeliberative(in lullInp, in wDefault, default, 100f);
                Check("Calm-lull soldier picks scavenge_gear over routine marching",
                    lullDec.Step0 == EmergentEngine.EmergentActionId.ResupplyAmmo &&
                    lullDec.Reason == "scavenge_gear",
                    $"{lullDec.Step0} ({lullDec.Reason})");

                var urgentCapInp = lullInp;
                urgentCapInp.Now = 102f;
                urgentCapInp.ObjectiveTickingAgainstUs = true;
                var urgentCapDec = EmergentEngine.EvaluateDeliberative(in urgentCapInp, in wDefault, default, 102f);
                Check("Urgent ObjectiveTickingAgainstUs skips non-urgent scavenge_gear for AdvanceObjective",
                    urgentCapDec.Step0 == EmergentEngine.EmergentActionId.AdvanceObjective,
                    $"{urgentCapDec.Step0} ({urgentCapDec.Reason})");
            }

            // 20. Qualitative Behavioral Intentions (/grill-me & Live Playtest Invariants)
            Console.WriteLine("[Group 20] Qualitative Behavioral Intentions");
            {
                var defSymInp = new EmergentEngine.EmergentInput
                {
                    Now = 110f, InCover = true, InsideObjectiveZone = true, HasLastKnownThreat = true, LastKnownThreatDist = 35f,
                    ObjectiveTickingAgainstUs = false, IsHomeGroundDefender = false, SmoothedHarmNow = 0.05f
                };
                var defHomeInp = defSymInp;
                defHomeInp.IsHomeGroundDefender = true;
                var decSym = EmergentEngine.EvaluateDeliberative(in defSymInp, in wDefault, default, 110f);
                var decHome = EmergentEngine.EvaluateDeliberative(in defHomeInp, in wDefault, default, 110f);
                Check("Home-ground defender digs in on hold_angle_overwatch and outscores Conquest defender",
                    decHome.Step0 == EmergentEngine.EmergentActionId.HoldAndFight &&
                    decHome.Reason == "hold_angle_overwatch" &&
                    decHome.Score > decSym.Score,
                    $"home={decHome.Step0}({decHome.Reason},{decHome.Score:F2}) sym={decSym.Score:F2}");

                var doorFragInp = new EmergentEngine.EmergentInput
                {
                    Now = 111f, InCover = true, DoorwayFreshCasualtyAhead = true, HasFragGrenade = true,
                    HasLastKnownThreat = true, LastKnownThreatDist = 7.5f, SmoothedHarmNow = 0.25f
                };
                var decDoorFrag = EmergentEngine.EvaluateDeliberative(in doorFragInp, in wDefault, default, 111f);
                Check("Covered bot at hot doorway clears room with FragFlush (frag_doorway_clear)",
                    decDoorFrag.Step0 == EmergentEngine.EmergentActionId.FragFlush &&
                    decDoorFrag.Reason == "frag_doorway_clear",
                    $"{decDoorFrag.Step0} ({decDoorFrag.Reason})");

                var bot172Inp = new EmergentEngine.EmergentInput
                {
                    Now = 112f, InCover = false, SmoothedHarmNow = 0f, HasVisibleEnemy = true, VisibleEnemyDist = 22f,
                    CanHarmTarget = 0.90f, HasObjectiveTask = true, ObjectiveDist = 45f, ObjectiveUrgency = 0.45f
                };
                var dec172 = EmergentEngine.EvaluateDeliberative(in bot172Inp, in wDefault, default, 112f);
                var bot172SmkInp = bot172Inp;
                bot172SmkInp.SmokeActive = true;
                var dec172Smk = EmergentEngine.EvaluateDeliberative(in bot172SmkInp, in wDefault, default, 112f);
                Check("Exposed bot fights unpinned 22m enemy instead of blind-sprinting, but surges under smoke",
                    dec172.Step0 == EmergentEngine.EmergentActionId.HoldAndFight &&
                    dec172Smk.Step0 == EmergentEngine.EmergentActionId.AdvanceObjective,
                    $"unsmoked={dec172.Step0} smoked={dec172Smk.Step0}");

                var radCqbInp = new EmergentEngine.EmergentInput
                {
                    Now = 113f, IsRadioman = true, RadioLinkDrifting = true,
                    HasVisibleEnemy = true, VisibleEnemyDist = 13f, CanHarmTarget = 0.90f
                };
                var decRadCqb = EmergentEngine.EvaluateDeliberative(in radCqbInp, in wDefault, default, 113f);
                Check("Drifting Radioman defends himself against 13m visible enemy instead of jogging back to SL",
                    decRadCqb.Step0 == EmergentEngine.EmergentActionId.HoldAndFight,
                    $"{decRadCqb.Step0} ({decRadCqb.Reason})");

                var aheadRing = new EmergentEngine.DangerStampRing();
                var myP = new Vector3(0f, 0f, 0f);
                var doorP = new Vector3(0f, 0f, 7.0f);
                aheadRing.StampFriendlyHarm(doorP, new Vector3(0f, 0f, 15f), 1L, true, EmergentEngine.DangerWeaponClass.SmallArms, 0.75f, 8.0f, 10.0f, 114f);
                float hereH = aheadRing.EvaluateSpotProjectedHarm(myP, myP, 2L, true, false, false, EmergentEngine.EmergentTier.Individual, 114.2f, out _, out _, out bool hereDoor);
                float aheadH = aheadRing.EvaluateSpotProjectedHarm(new Vector3(0f, 0f, 5.5f), myP, 2L, true, false, false, EmergentEngine.EmergentTier.Individual, 114.2f, out _, out _, out bool aheadDoor);
                Check("5.5m path-ahead probe detects doorway casualty before bot steps into threshold",
                    aheadDoor && aheadH > hereH,
                    $"here=(H={hereH:F2},door={hereDoor}) ahead=(H={aheadH:F2},door={aheadDoor})");

                var safeMedDragInp = new EmergentEngine.EmergentInput
                {
                    Now = 115f, IsMedic = true, InCover = true, HasInjuredAlly = true, InjuredAllyInOpen = true,
                    InjuredAllyHarm = 0.55f, SmoothedHarmNow = 0.12f, HasSmokeGrenade = false, HasDownedAllyToDrag = true
                };
                var decSafeMedDrag = EmergentEngine.EvaluateDeliberative(in safeMedDragInp, in wDefault, default, 115f);
                Check("Safe medic with exposed casualty and no smoke chains DragCasualty -> MedicHeal",
                    decSafeMedDrag.Step0 == EmergentEngine.EmergentActionId.DragCasualty &&
                    decSafeMedDrag.Step1 == EmergentEngine.EmergentActionId.MedicHeal &&
                    decSafeMedDrag.Reason == "prereq_drag_medic",
                    $"{decSafeMedDrag.Step0}->{decSafeMedDrag.Step1} ({decSafeMedDrag.Reason})");

                var riskyMedDragInp = safeMedDragInp;
                riskyMedDragInp.Now = 116f;
                riskyMedDragInp.SmoothedHarmNow = 0.45f;
                var decRiskyMedDrag = EmergentEngine.EvaluateDeliberative(in riskyMedDragInp, in wDefault, default, 116f);
                Check("Medic at immediate personal risk (SmoothedHarmNow=0.45) aborts prereq_drag_medic",
                    decRiskyMedDrag.Step0 != EmergentEngine.EmergentActionId.DragCasualty &&
                    decRiskyMedDrag.UnsafePrereqRejected &&
                    decRiskyMedDrag.RejectedPrereqAction == EmergentEngine.EmergentActionId.MedicHeal,
                    $"{decRiskyMedDrag.Step0} rej={decRiskyMedDrag.RejectedPrereqAction}");
            }

            // 21. Deep-Dive Bot Realism & Stability Invariants
            Console.WriteLine("[Group 21] Deep-Dive Bot Realism & Stability Invariants");
            {
                // 21a. Bleeding in cover overcomes HoldAndFight commitment swCost
                var prevFight = new EmergentEngine.EmergentDecision
                {
                    Step0 = EmergentEngine.EmergentActionId.HoldAndFight,
                    CommitUntil = 122f
                };
                var covBleedCommitInp = new EmergentEngine.EmergentInput
                {
                    Now = 120.5f, IsBleeding = true, HasBandage = true, InCover = true,
                    HasVisibleEnemy = true, VisibleEnemyDist = 30f, CanHarmTarget = 0.85f,
                    SmoothedHarmNow = 0.25f, ProjectedHarm = 0.05f
                };
                var decCovCommit = EmergentEngine.EvaluateDeliberative(in covBleedCommitInp, in wDefault, in prevFight, 120.5f);
                Check("Bleeding in cover overcomes HoldAndFight commitment swCost to SelfBandage",
                    decCovCommit.Step0 == EmergentEngine.EmergentActionId.SelfBandage,
                    $"{decCovCommit.Step0} ({decCovCommit.Reason}) score={decCovCommit.Score:F2}");

                // 21b. Bleeding exposed under fire with cover seeks cover to bandage even with objective task
                var expBleedObjInp = new EmergentEngine.EmergentInput
                {
                    Now = 121f, IsBleeding = true, HasBandage = true, InCover = false, CoverAvailable = true,
                    SmoothedHarmNow = 0.42f, ProjectedHarm = 0.15f,
                    HasObjectiveTask = true, ObjectiveDist = 55f, ObjectiveUrgency = 0.85f
                };
                var decExpBleedObj = EmergentEngine.EvaluateDeliberative(in expBleedObjInp, in wDefault, default, 121f);
                Check("Exposed bleeding bot with cover and objective chains SeekCover -> SelfBandage",
                    decExpBleedObj.Step0 == EmergentEngine.EmergentActionId.SeekCover &&
                    decExpBleedObj.Step1 == EmergentEngine.EmergentActionId.SelfBandage,
                    $"{decExpBleedObj.Step0}->{decExpBleedObj.Step1} ({decExpBleedObj.Reason})");

                // 21c. Prolonged open-field bleedout (>= 7s) without cover or smoke performs desperate open SelfBandage
                var despBleedInp = new EmergentEngine.EmergentInput
                {
                    Now = 122f, IsBleeding = true, BleedDurationSec = 7.0f, HasBandage = true,
                    InCover = false, CoverAvailable = false, HasSmokeGrenade = false,
                    SmoothedHarmNow = 0.35f, ProjectedHarm = 0.05f
                };
                var decDespBleed = EmergentEngine.EvaluateDeliberative(in despBleedInp, in wDefault, default, 122f);
                Check("Prolonged open-field bleed (>=7s, no cover/smoke) attempts bandage_desperate_open instead of starving",
                    decDespBleed.Step0 == EmergentEngine.EmergentActionId.SelfBandage &&
                    decDespBleed.Reason == "bandage_desperate_open" &&
                    !decDespBleed.UnsafePrereqRejected,
                    $"{decDespBleed.Step0} ({decDespBleed.Reason}) rej={decDespBleed.UnsafePrereqRejected}");

                // 21d. Uncounterable close armor without AT picks FallbackRegroup (never Flank or Advance)
                var armorCloseInp = new EmergentEngine.EmergentInput
                {
                    Now = 123f, UncounterableArmorClose = true, IsAtCapable = false,
                    InCover = false, CoverAvailable = false,
                    HasObjectiveTask = true, ObjectiveDist = 45f, ObjectiveUrgency = 0.70f,
                    FlankCoverAvailable = true, AllyPinningThreat = true,
                    SmoothedHarmNow = 0.25f, ProjectedHarm = 0.10f
                };
                var decArmorFallback = EmergentEngine.EvaluateDeliberative(in armorCloseInp, in wDefault, default, 123f);
                Check("Non-AT infantry exposed to close heavy armor picks FallbackRegroup over Flank/Advance",
                    decArmorFallback.Step0 == EmergentEngine.EmergentActionId.FallbackRegroup,
                    $"{decArmorFallback.Step0} ({decArmorFallback.Reason})");

                // 21e. HammerFlank directive with flank cover selects FlankManeuver over frontal AdvanceObjective
                var hammerInp = new EmergentEngine.EmergentInput
                {
                    Now = 124f, InCover = false, CoverAvailable = true, FlankCoverAvailable = true,
                    HasObjectiveTask = true, ObjectiveDist = 55f, ObjectiveUrgency = 0.65f,
                    HasLastKnownThreat = true, LastKnownThreatDist = 45f,
                    SquadDirective = EmergentEngine.Tier2SquadDirective.HammerFlank,
                    SmoothedHarmNow = 0.20f, ProjectedHarm = 0.08f
                };
                var decHammer = EmergentEngine.EvaluateDeliberative(in hammerInp, in wDefault, default, 124f);
                Check("HammerFlank directive with claimable flank cover selects FlankManeuver",
                    decHammer.Step0 == EmergentEngine.EmergentActionId.FlankManeuver,
                    $"{decHammer.Step0} ({decHammer.Reason}) runner={decHammer.RunnerUp}:{decHammer.RunnerUpScore:F2}");

                // 21f. Default-fallback holds SeekCover when distant unengageable target flickers (CanHarmTarget=0)
                var flicker0 = new EmergentEngine.EmergentInput
                {
                    Now = 125f, InCover = false, CoverAvailable = true, InsideObjectiveZone = true,
                    HasVisibleEnemy = false, CanHarmTarget = 0f, SmoothedHarmNow = 0f, ProjectedHarm = 0f
                };
                var dFlick0 = EmergentEngine.EvaluateDeliberative(in flicker0, in wDefault, default, 125f);
                var flicker1 = flicker0;
                flicker1.Now = 125.4f;
                flicker1.HasVisibleEnemy = true;
                flicker1.VisibleEnemyDist = 350f;
                flicker1.CanHarmTarget = 0f;
                var dFlick1 = EmergentEngine.EvaluateDeliberative(in flicker1, in wDefault, in dFlick0, 125.4f);
                Check("Default-fallback holds SeekCover cleanly when unengageable 350m target flickers",
                    dFlick0.Step0 == EmergentEngine.EmergentActionId.SeekCover &&
                    dFlick1.Step0 == EmergentEngine.EmergentActionId.SeekCover,
                    $"t0={dFlick0.Step0}({dFlick0.Reason}) -> t1={dFlick1.Step0}({dFlick1.Reason})");

                // 21g. PointBlankAmbush reflex fires once on entry and EvaluateDeliberative holds CloseBreach smoothly
                var cqbRef0 = new EmergentEngine.EmergentInput
                {
                    Now = 130f, PointBlankThreat = true, CanHarmTarget = 0.85f,
                    CurrentStep0 = EmergentEngine.EmergentActionId.AdvanceObjective
                };
                bool fired0 = EmergentEngine.EvaluateFastReflex(in cqbRef0, in wDefault, 130f, out var decRef0);
                var cqbRef1 = cqbRef0;
                cqbRef1.Now = 131.0f;
                cqbRef1.CurrentStep0 = EmergentEngine.EmergentActionId.CloseBreach;
                cqbRef1.LastReflexKind = decRef0.Reflex;
                cqbRef1.LastReflexTime = 130f;
                bool fired1 = EmergentEngine.EvaluateFastReflex(in cqbRef1, in wDefault, 131.0f, out _);
                var decHoldCqb = EmergentEngine.EvaluateDeliberative(in cqbRef1, in wDefault, in decRef0, 131.0f);
                Check("PointBlankAmbush reflex fires once on entry and deliberative holds CloseBreach without ping-pong",
                    fired0 && decRef0.Step0 == EmergentEngine.EmergentActionId.CloseBreach &&
                    !fired1 && decHoldCqb.Step0 == EmergentEngine.EmergentActionId.CloseBreach &&
                    decHoldCqb.Reason == "cqb_melee_breach",
                    $"entry={fired0}/{decRef0.Step0} repeat={fired1} delib={decHoldCqb.Step0}({decHoldCqb.Reason})");

                // 21h. Covered soldier under heavy direct fire stays in cover instead of stepping out into AdvanceObjective
                var covHeavyAdvInp = new EmergentEngine.EmergentInput
                {
                    Now = 132f, InCover = true, AllyPinningThreat = true,
                    HasObjectiveTask = true, ObjectiveDist = 50f, ObjectiveUrgency = 0.65f,
                    SmoothedHarmNow = 0.72f, ProjectedHarm = 0.05f
                };
                var decCovHeavyAdv = EmergentEngine.EvaluateDeliberative(in covHeavyAdvInp, in wDefault, default, 132f);
                Check("Covered soldier under heavy direct fire (>=0.68) stays in cover instead of advancing",
                    decCovHeavyAdv.Step0 != EmergentEngine.EmergentActionId.AdvanceObjective,
                    $"{decCovHeavyAdv.Step0} ({decCovHeavyAdv.Reason})");
            }

            // 22. F6 Cover Discipline Preset Sensitivity (Aggressive / Balanced / Cautious)
            Console.WriteLine("[Group 22] Cover Discipline Preset Sensitivity");
            {
                var lightFireInp = new EmergentEngine.EmergentInput
                {
                    Now = 140f, InCover = false, CoverAvailable = true,
                    HasVisibleEnemy = true, VisibleEnemyDist = 45f, CanHarmTarget = 0.60f,
                    HasObjectiveTask = true, ObjectiveDist = 50f, ObjectiveUrgency = 0.45f,
                    SmoothedHarmNow = 0.22f, ProjectedHarm = 0.0f, CoverDisciplineMult = 1.32f
                };
                var decCautious = EmergentEngine.EvaluateDeliberative(in lightFireInp, in wDefault, default, 140f);
                var balancedInp = lightFireInp;
                balancedInp.CoverDisciplineMult = 1.0f;
                var decBalanced = EmergentEngine.EvaluateDeliberative(in balancedInp, in wDefault, default, 140f);
                var aggrInp = lightFireInp;
                aggrInp.CoverDisciplineMult = 0.78f;
                aggrInp.SmoothedHarmNow = 0.36f;
                var decAggr = EmergentEngine.EvaluateDeliberative(in aggrInp, in wDefault, default, 140f);
                var balMidInp = balancedInp;
                balMidInp.SmoothedHarmNow = 0.36f;
                var decBalMid = EmergentEngine.EvaluateDeliberative(in balMidInp, in wDefault, default, 140f);

                Check("Cautious CoverDiscipline (1.32x) lowers SeekCover harm threshold below Balanced (1.0x) and Aggressive (0.78x)",
                    decCautious.Step0 == EmergentEngine.EmergentActionId.SeekCover &&
                    decBalanced.Step0 != EmergentEngine.EmergentActionId.SeekCover &&
                    decBalMid.Step0 == EmergentEngine.EmergentActionId.SeekCover &&
                    decAggr.Step0 != EmergentEngine.EmergentActionId.SeekCover,
                    $"caut(0.22)={decCautious.Step0} bal(0.22)={decBalanced.Step0} bal(0.36)={decBalMid.Step0} aggr(0.36)={decAggr.Step0}");
            }

            // 23. Cover Settling, Post-Kill Consolidation & Invader Anti-Solo-Charge Brakes
            Console.WriteLine("[Group 23] Cover Settling, Post-Kill Hold & Anti-Solo-Charge");
            {
                var postKillInp = new EmergentEngine.EmergentInput
                {
                    Now = 150f, InCover = true, CoverAvailable = true,
                    HasVisibleEnemy = false, HasLastKnownThreat = true, LastKnownThreatDist = 45f,
                    HasObjectiveTask = true, ObjectiveDist = 35f, ObjectiveUrgency = 0.65f,
                    SmoothedHarmNow = 0.14f, EnemyRelief = 0.55f,
                    PostKillOrContactHold = true, CoverSettledHold = true
                };
                var decPostKill = EmergentEngine.EvaluateDeliberative(in postKillInp, in wDefault, default, 150f);
                Check("Post-kill intact cover holds lane (HoldAndFight) instead of bolting on EnemyRelief",
                    decPostKill.Step0 == EmergentEngine.EmergentActionId.HoldAndFight &&
                    decPostKill.Reason == "hold_angle_overwatch",
                    $"{decPostKill.Step0} ({decPostKill.Reason})");

                var vantageInp = postKillInp;
                vantageInp.PostKillOrContactHold = false;
                vantageInp.IsVantageOrOverwatchSpot = true;
                vantageInp.CoverSettledHold = true;
                var decVantage = EmergentEngine.EvaluateDeliberative(in vantageInp, in wDefault, default, 150f);
                Check("Settled vantage overwatch spot holds lane against calm EnemyRelief",
                    decVantage.Step0 == EmergentEngine.EmergentActionId.HoldAndFight &&
                    decVantage.Reason == "hold_angle_overwatch",
                    $"{decVantage.Step0} ({decVantage.Reason})");

                var overextInp = new EmergentEngine.EmergentInput
                {
                    Now = 152f, InCover = true, CoverAvailable = true,
                    HasObjectiveTask = true, ObjectiveDist = 35f, ObjectiveUrgency = 0.55f,
                    HasLastKnownThreat = true, LastKnownThreatDist = 35f,
                    SmoothedHarmNow = 0.18f, OverextendedAheadOfSquad = true
                };
                var decOverext = EmergentEngine.EvaluateDeliberative(in overextInp, in wDefault, default, 152f);
                Check("Overextended Invader ahead of squad holds cover instead of pushing solo",
                    decOverext.Step0 == EmergentEngine.EmergentActionId.HoldAndFight,
                    $"{decOverext.Step0} ({decOverext.Reason})");

                var outnumInp = new EmergentEngine.EmergentInput
                {
                    Now = 154f, InCover = false, CoverAvailable = true, FlankCoverAvailable = true,
                    HasObjectiveTask = true, ObjectiveDist = 45f, ObjectiveUrgency = 0.75f,
                    HasLastKnownThreat = true, LastKnownThreatDist = 38f,
                    SmoothedHarmNow = 0.25f, OutnumberedWithoutSupport = true
                };
                var decOutnum = EmergentEngine.EvaluateDeliberative(in outnumInp, in wDefault, default, 154f);
                Check("Unsupported outnumbered Invader does not solo-charge AdvanceObjective or FlankManeuver",
                    decOutnum.Step0 != EmergentEngine.EmergentActionId.AdvanceObjective &&
                    decOutnum.Step0 != EmergentEngine.EmergentActionId.FlankManeuver,
                    $"{decOutnum.Step0} ({decOutnum.Reason})");

                var surgeUrgentInp = new EmergentEngine.EmergentInput
                {
                    Now = 156f, InCover = true, HasObjectiveTask = true, ObjectiveDist = 30f, ObjectiveUrgency = 0.85f,
                    SmoothedHarmNow = 0.10f, EnemyRelief = 0.55f
                };
                var decUrgent = EmergentEngine.EvaluateDeliberative(in surgeUrgentInp, in wDefault, default, 156f);
                Check("Non-settled assault unit at high urgency still exploits EnemyRelief surge",
                    decUrgent.Step0 == EmergentEngine.EmergentActionId.AdvanceObjective &&
                    decUrgent.Reason == "surge_enemy_relief",
                    $"{decUrgent.Step0} ({decUrgent.Reason})");
            }

            // 12. Kuribayashi Late-War Pacific Doctrine & Nation Specials
            Console.WriteLine("[Group 12] Kuribayashi Late-War Pacific & Nation Specials");
            var savedTheater = AiCore.CurrentTheater;
            int savedGen = AiCore.BattleTheaterGeneration;
            try
            {
                AiCore.CurrentTheater = new AiCore.BattleTheaterSnapshot
                {
                    Year = 1945,
                    InvadersFactionId = "UnitedStates_allies",
                    DefendersFactionId = "Japan_axis",
                    LocationLower = "iwo jima suribachi",
                    IsJungleOrAtollMap = true,
                    Atmosphere = BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai
                };
                AiCore.BattleTheaterGeneration++;
                var kuriIwo = VeteranAndTacticsPatches.GetFactionCommandProfile("Japan_axis");
                Check("Kuribayashi 1945 Iwo Jima disables Japan Gyokusai & boosts garrison/emplacement/ambush",
                    kuriIwo.NationSpecial == VeteranAndTacticsPatches.NationSpecialKind.JapanLastStandBanzai &&
                    !kuriIwo.AllowGyokusaiDesperation &&
                    kuriIwo.PreferAmbushWhenAlone &&
                    kuriIwo.GarrisonSquadRatio >= 0.30f &&
                    kuriIwo.EmplacementSearchMult >= 1.25f &&
                    kuriIwo.SurrenderSuppDelta >= 20f,
                    $"gyok={kuriIwo.AllowGyokusaiDesperation} gar={kuriIwo.GarrisonSquadRatio:F2} emp={kuriIwo.EmplacementSearchMult:F2} surfD={kuriIwo.SurrenderSuppDelta:F0}");

                AiCore.CurrentTheater = new AiCore.BattleTheaterSnapshot
                {
                    Year = 1944,
                    InvadersFactionId = "UnitedStates_allies",
                    DefendersFactionId = "Japan_axis",
                    LocationLower = "peleliu ridge",
                    IsJungleOrAtollMap = true,
                    Atmosphere = BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai
                };
                AiCore.BattleTheaterGeneration++;
                var pelJpn = VeteranAndTacticsPatches.GetFactionCommandProfile("Japan_axis");
                Check("Late-war 1944 Peleliu disables banzai charges on Japan defenders", !pelJpn.AllowGyokusaiDesperation);

                AiCore.CurrentTheater = new AiCore.BattleTheaterSnapshot
                {
                    Year = 1944,
                    InvadersFactionId = "UnitedStates_allies",
                    DefendersFactionId = "Japan_axis",
                    LocationLower = "kwajalein atoll",
                    IsJungleOrAtollMap = true,
                    Atmosphere = BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai
                };
                AiCore.BattleTheaterGeneration++;
                var kwajJpn = VeteranAndTacticsPatches.GetFactionCommandProfile("Japan_axis");
                Check("Early/Mid 1944 Kwajalein preserves Japan AllowGyokusaiDesperation", kwajJpn.AllowGyokusaiDesperation);

                AiCore.CurrentTheater = new AiCore.BattleTheaterSnapshot { Year = 1941, InvadersFactionId = "England_allies", DefendersFactionId = "Italy_axis" };
                AiCore.BattleTheaterGeneration++;
                var earlyIta = VeteranAndTacticsPatches.GetFactionCommandProfile("Italy_axis");
                var earlyFr = VeteranAndTacticsPatches.GetFactionCommandProfile("France_allies");
                var earlyPl = VeteranAndTacticsPatches.GetFactionCommandProfile("Poland_allies");
                var manch = VeteranAndTacticsPatches.GetFactionCommandProfile("Manchukuo_axis");
                var gerSpec = VeteranAndTacticsPatches.GetFactionCommandProfile("Germany_axis");
                var ukSpec = VeteranAndTacticsPatches.GetFactionCommandProfile("England_allies");
                var usSpec = VeteranAndTacticsPatches.GetFactionCommandProfile("UnitedStates_allies");
                var ussrSpec = VeteranAndTacticsPatches.GetFactionCommandProfile("Ussr_allies");
                var gurkSpec = VeteranAndTacticsPatches.GetFactionCommandProfile("Gurkha_allies");
                Check("NationSpecial assignments & morale deltas match v1.1.0 doctrine",
                    gerSpec.NationSpecial == VeteranAndTacticsPatches.NationSpecialKind.GermanyBlitzkrieg &&
                    usSpec.NationSpecial == VeteranAndTacticsPatches.NationSpecialKind.UsFireSupportPrep &&
                    ukSpec.NationSpecial == VeteranAndTacticsPatches.NationSpecialKind.UkWholeSquadPush &&
                    earlyIta.NationSpecial == VeteranAndTacticsPatches.NationSpecialKind.ItalySpecialistEmplacement &&
                    earlyIta.SurrenderSuppDelta < 0f &&
                    earlyFr.NationSpecial == VeteranAndTacticsPatches.NationSpecialKind.FranceFortifiedDefense &&
                    earlyFr.SurrenderSuppDelta == 5f &&
                    ussrSpec.NationSpecial == VeteranAndTacticsPatches.NationSpecialKind.UssrRelentlessSmg &&
                    gurkSpec.NationSpecial == VeteranAndTacticsPatches.NationSpecialKind.EliteCqbGurkhaNz &&
                    earlyPl.SurrenderSuppDelta == 6f && earlyPl.LeaderAuraMult >= 1.12f &&
                    manch.SurrenderSuppDelta == -4f);

                // US Fire Support Prep: hold behind active friendly prep barrage outside objective + HE boost in Tier 3
                var usHoldInp = new EmergentEngine.EmergentInput
                {
                    Now = 160f, InCover = true, HasObjectiveTask = true, ObjectiveDist = 55f, InsideObjectiveZone = false,
                    ObjectiveUrgency = 0.55f, HasLastKnownThreat = true, LastKnownThreatDist = 60f, SmoothedHarmNow = 0.12f,
                    NationSpecial = (byte)VeteranAndTacticsPatches.NationSpecialKind.UsFireSupportPrep,
                    FriendlyPrepBarrageActive = true
                };
                var wUs = EmergentEngine.ComputeWeights(in usSpec, VeteranAndTacticsPatches.SoldierPersonality.Rifleman_Regular, 0.5f, 777u);
                var decUsHold = EmergentEngine.EvaluateDeliberative(in usHoldInp, in wUs, default, 160f);
                Check("UsFireSupportPrep holds in cover while friendly HE barrage hits target zone",
                    decUsHold.Step0 == EmergentEngine.EmergentActionId.HoldAndFight,
                    $"{decUsHold.Step0} ({decUsHold.Reason})");

                var t3Us = EmergentEngine.EvaluateTier3Net(new EmergentEngine.Tier3NetInput { ActiveSquads = 4, LaneHarmHeat = 0.72f, ArtilleryAvailable = true, SmokeAvailable = true }, in usSpec);
                Check("UsFireSupportPrep Tier3 selects ArtilleryHE with US prep priority",
                    t3Us.PrimaryLever == EmergentEngine.Tier3NetLever.ArtilleryHE,
                    $"{t3Us.PrimaryLever} ({t3Us.Reason})");

                // [Group 25] Close-Range Under-Fire Ambush Fight-Back & Open-Field Cover Resistance (v1.1.1)
                var grp25Profile = VeteranAndTacticsPatches.GetFactionCommandProfile("Germany_axis");
                var w25 = EmergentEngine.ComputeWeights(in grp25Profile, VeteranAndTacticsPatches.SoldierPersonality.Rifleman_Regular, 0.5f, 2501u);

                // 25a. Close ambush (<=16m, no sidestep cover within 2.5m, armed, non-armor): MUST HoldAndFight (never turn back to flee)
                var ambushReflex = new EmergentEngine.EmergentInput
                {
                    Now = 200f, InCover = false, HasObjectiveTask = true, ObjectiveDist = 60f, ObjectiveUrgency = 0.55f,
                    UnderFireCloseAmbush = true, UnderFireDist = 6.0f, HasImmediateSidestepCover = false, NearestCoverDist = 14.0f,
                    CoverAvailable = true, AmmoEmpty = false, HasVisibleEnemy = false, SmoothedHarmNow = 0.45f, RawHarmNow = 0.45f,
                    CloseAcousticThreat = true
                };
                bool hasAmbushReflex = EmergentEngine.EvaluateFastReflex(in ambushReflex, in w25, 200f, out var decAmbushReflex);
                Check("25a. FastReflex suppresses CloseAcoustic/Penetrating flee inside <=16m close ambush (returns false or HoldAndFight so Deliberative HoldAndFight wins)",
                    !hasAmbushReflex || decAmbushReflex.Step0 == EmergentEngine.EmergentActionId.HoldAndFight,
                    $"{decAmbushReflex.Step0} ({decAmbushReflex.Reason})");

                var decAmbushDelib = EmergentEngine.EvaluateDeliberative(in ambushReflex, in w25, default, 200f);
                Check("25b. Deliberative selects HoldAndFight ('close_ambush_fight_back') instead of SeekCover inside <=16m ambush with no 2.5m sidestep cover",
                    decAmbushDelib.Step0 == EmergentEngine.EmergentActionId.HoldAndFight && decAmbushDelib.Reason == "close_ambush_fight_back",
                    $"{decAmbushDelib.Step0} ({decAmbushDelib.Reason})");

                // 25c. Same close ambush WITH 2.5m sidestep cover -> SeekCover is allowed!
                var ambushSidestep = ambushReflex;
                ambushSidestep.HasImmediateSidestepCover = true;
                ambushSidestep.NearestCoverDist = 1.9f;
                var decSidestep = EmergentEngine.EvaluateDeliberative(in ambushSidestep, in w25, default, 201f);
                Check("25c. Close ambush with immediate <=2.5m sidestep cover allows SeekCover",
                    decSidestep.Step0 == EmergentEngine.EmergentActionId.SeekCover,
                    $"{decSidestep.Step0} ({decSidestep.Reason})");

                // 25d. Same close ambush when AmmoEmpty=true (cannot shoot back) -> SeekCover is allowed!
                var ambushEmpty = ambushReflex;
                ambushEmpty.AmmoEmpty = true;
                var decEmpty = EmergentEngine.EvaluateDeliberative(in ambushEmpty, in w25, default, 202f);
                Check("25d. Close ambush when AmmoEmpty=true allows SeekCover escape",
                    decEmpty.Step0 == EmergentEngine.EmergentActionId.SeekCover,
                    $"{decEmpty.Step0} ({decEmpty.Reason})");

                // 25e. Mid-range open-field under-fire (16-30m, nearest cover >8m away) -> prefers HoldAndFight orient-engage over sprinting >8m with back turned
                var openMidInp = new EmergentEngine.EmergentInput
                {
                    Now = 205f, InCover = false, HasObjectiveTask = true, ObjectiveDist = 70f, ObjectiveUrgency = 0.50f,
                    UnderFireCloseAmbush = false, UnderFireDist = 22.0f, HasImmediateSidestepCover = false, NearestCoverDist = 18.0f,
                    CoverAvailable = true, AmmoEmpty = false, HasVisibleEnemy = false, SmoothedHarmNow = 0.25f, RawHarmNow = 0.25f,
                    HasLastKnownThreat = true, LastKnownThreatDist = 22.0f
                };
                var decOpenMid = EmergentEngine.EvaluateDeliberative(in openMidInp, in w25, default, 205f);
                Check("25e. 16-30m open-field under-fire with distant >8m cover chooses HoldAndFight ('under_fire_orient_engage') over sprinting away",
                    decOpenMid.Step0 == EmergentEngine.EmergentActionId.HoldAndFight && decOpenMid.Reason == "under_fire_orient_engage",
                    $"{decOpenMid.Step0} ({decOpenMid.Reason})");

                // [Group 26] #48 Tier 3 HQ Lever Hysteresis + Heat EMA Stress (180s @ 0.85s ticks)
                Console.WriteLine("[Group 26] #48 Tier 3 HQ Lever Hysteresis + Heat EMA Stress");
                var t3Prof = VeteranAndTacticsPatches.GetFactionCommandProfile("Germany_axis");
                float smoothedHeat26 = 0f;
                float t3Commit26 = 0f;
                EmergentEngine.Tier3NetLever prevLev26 = EmergentEngine.Tier3NetLever.None;
                int t3Flips26 = 0;
                for (int tick = 0; tick < 212; tick++)
                {
                    float now = 100f + tick * 0.85f;
                    bool hiPulse = ((int)((now - 100f) / 2.0f) % 2) == 1;
                    float rawHeat = hiPulse ? 0.72f : 0.15f;
                    smoothedHeat26 = smoothedHeat26 <= 0f ? rawHeat : UnityEngine.Mathf.Lerp(smoothedHeat26, rawHeat, 0.25f);
                    int miaPulse = (tick % 12 == 0) ? 1 : 0;
                    var t3Inp = new EmergentEngine.Tier3NetInput
                    {
                        Now = now,
                        ActiveSquads = 5,
                        BalkingSquads = hiPulse ? 1 : 0,
                        MiaSilentTimeouts = miaPulse,
                        LaneHarmHeat = smoothedHeat26,
                        EnemyRelief = 0.05f,
                        TicketRatio01 = 0.65f,
                        CriticalObjectiveThreat01 = 0.45f,
                        SmokeAvailable = true,
                        ArtilleryAvailable = true,
                        TanksAvailable = true,
                        CasAvailable = false,
                        AtAssetsAvailable = true,
                        AlternativeFlankOpen = true,
                        FreshSpawnNeedsStaging = smoothedHeat26 >= 0.45f
                    };
                    var dec = EmergentEngine.EvaluateTier3NetWithHysteresis(in t3Inp, in t3Prof, prevLev26, t3Commit26, now, out t3Commit26);
                    if (tick > 0 && dec.PrimaryLever != prevLev26)
                        t3Flips26++;
                    prevLev26 = dec.PrimaryLever;
                }
                double t3FlipsPerMin26 = t3Flips26 / 3.0;
                Check("26a. Tier 3 oscillating heat + MIA pulses yields <= 2.0 lever flips/min",
                    t3FlipsPerMin26 <= 2.0,
                    $"flips={t3Flips26} ({t3FlipsPerMin26:F2}/min)");

                var crisisCapInp = new EmergentEngine.Tier3NetInput
                {
                    Now = 300f, ActiveSquads = 5, LaneHarmHeat = 0.30f, TicketRatio01 = 0.50f,
                    HasCollapsingFriendlyCap = true, CriticalObjectiveThreat01 = 0.75f,
                    SmokeAvailable = true, ArtilleryAvailable = true, AlternativeFlankOpen = true
                };
                var decCrisisCap = EmergentEngine.EvaluateTier3NetWithHysteresis(
                    in crisisCapInp, in t3Prof, EmergentEngine.Tier3NetLever.MassAssault, 320f, 300f, out _);
                Check("26b. Tier 3 FireBrigade crisis preempts committed MassAssault in 1 tick",
                    decCrisisCap.PrimaryLever == EmergentEngine.Tier3NetLever.FireBrigade,
                    $"{decCrisisCap.PrimaryLever} ({decCrisisCap.Reason})");

                var crisisArmorInp = new EmergentEngine.Tier3NetInput
                {
                    Now = 301f, ActiveSquads = 5, LaneHarmHeat = 0.40f, TicketRatio01 = 0.60f,
                    InfantryBlockedByArmor = true, TanksAvailable = true, ArtilleryAvailable = true, AlternativeFlankOpen = true
                };
                var decCrisisArmor = EmergentEngine.EvaluateTier3NetWithHysteresis(
                    in crisisArmorInp, in t3Prof, EmergentEngine.Tier3NetLever.ArtilleryHE, 315f, 301f, out _);
                Check("26c. Tier 3 TankDispatch armor-blocker crisis preempts committed ArtilleryHE in 1 tick",
                    decCrisisArmor.PrimaryLever == EmergentEngine.Tier3NetLever.TankDispatch,
                    $"{decCrisisArmor.PrimaryLever} ({decCrisisArmor.Reason})");

                // [Group 27] #48 Tier 2 Squad Directive Hysteresis + Boundary-Harm Stress (120s @ 0.85s ticks)
                Console.WriteLine("[Group 27] #48 Tier 2 Squad Directive Hysteresis Stress");
                var t2Prof = VeteranAndTacticsPatches.GetFactionCommandProfile("Germany_axis");
                float t2PivotTol = UnityEngine.Mathf.Clamp(t2Prof.AttritionPivotThreshold / 7.5f, 0.75f, 1.45f);
                float t2BoundaryTol = UnityEngine.Mathf.Clamp(0.56f * t2PivotTol, 0.35f, 0.96f);
                EmergentEngine.Tier2SquadDirective prevDir27 = EmergentEngine.Tier2SquadDirective.AdvanceBound;
                float t2Commit27 = 0f;
                float lastT2FlipAt = -999f;
                int t2Flips27 = 0;
                int t2RapidNonCrisis27 = 0;
                for (int tick = 0; tick < 142; tick++)
                {
                    float now = 400f + tick * 0.85f;
                    bool flipFlag = (tick % 2) == 1;
                    float harmOsc = UnityEngine.Mathf.Clamp01(t2BoundaryTol + (flipFlag ? 0.04f : -0.04f));
                    var t2Inp = new EmergentEngine.Tier2SquadInput
                    {
                        Now = now,
                        AliveMembers = 5,
                        AvgSquadHarm = harmOsc,
                        ProjectedLaneHarm = harmOsc * 0.80f,
                        DecayedRecentDeaths = flipFlag ? 1.35f : 0.40f,
                        EnemyRelief = 0.05f,
                        ObjectiveDist = 55f,
                        ObjectiveUrgency = 0.55f,
                        HasActiveThreat = true,
                        ThreatDist = 65f,
                        SquadHasAT = true,
                        SquadHasSmoke = false,
                        AllySquadPinning = flipFlag,
                        FlankCoverAvailable = flipFlag,
                        HasIntactRadio = true
                    };
                    var cand = EmergentEngine.EvaluateTier2Squad(in t2Inp, in t2Prof);
                    var dec = EmergentEngine.ApplyTier2DirectiveHysteresis(
                        prevDir27, t2Commit27, true, in cand, in t2Inp, in t2Prof, now, out t2Commit27);
                    if (tick > 0 && dec.Directive != prevDir27)
                    {
                        t2Flips27++;
                        bool isCrisisNow = dec.Directive == EmergentEngine.Tier2SquadDirective.BalkNeedSupport ||
                                           dec.Directive == EmergentEngine.Tier2SquadDirective.LocalFallback;
                        if (!isCrisisNow && lastT2FlipAt > 0f && (now - lastT2FlipAt) <= 6.0f)
                            t2RapidNonCrisis27++;
                        lastT2FlipAt = now;
                    }
                    prevDir27 = dec.Directive;
                }
                double t2FlipsPerMin27 = t2Flips27 / 2.0;
                Check("27a. Tier 2 flicker + boundary harm yields <= 2.5 flips/sq-min and 0 rapid <=6s non-crisis ping-pongs",
                    t2FlipsPerMin27 <= 2.5 && t2RapidNonCrisis27 == 0,
                    $"flips={t2Flips27} ({t2FlipsPerMin27:F2}/min), rapidNonCrisis={t2RapidNonCrisis27}");

                var t2ArmorInp = new EmergentEngine.Tier2SquadInput
                {
                    Now = 600f, AliveMembers = 6, AvgSquadHarm = 0.35f, HasActiveThreat = true,
                    ThreatDist = 50f, ThreatIsArmor = true, SquadHasAT = false, FlankCoverAvailable = true, HasIntactRadio = true
                };
                var t2ArmorCand = EmergentEngine.EvaluateTier2Squad(in t2ArmorInp, in t2Prof);
                var t2ArmorHyst = EmergentEngine.ApplyTier2DirectiveHysteresis(
                    EmergentEngine.Tier2SquadDirective.HammerFlank, 610f, true, in t2ArmorCand, in t2ArmorInp, in t2Prof, 600f, out _);
                var t2AmmoInp = new EmergentEngine.Tier2SquadInput
                {
                    Now = 601f, AliveMembers = 6, AvgSquadHarm = 0.25f, HasActiveThreat = true,
                    ThreatDist = 40f, SquadOutOfAmmo = true, HasIntactRadio = true
                };
                var t2AmmoCand = EmergentEngine.EvaluateTier2Squad(in t2AmmoInp, in t2Prof);
                var t2AmmoHyst = EmergentEngine.ApplyTier2DirectiveHysteresis(
                    EmergentEngine.Tier2SquadDirective.AdvanceBound, 610f, true, in t2AmmoCand, in t2AmmoInp, in t2Prof, 601f, out _);
                var t2ArmorSevereInp = new EmergentEngine.Tier2SquadInput
                {
                    Now = 602f, AliveMembers = 6, AvgSquadHarm = 0.90f, HasActiveThreat = true,
                    ThreatDist = 40f, ThreatIsArmor = true, SquadHasAT = false, ObjectiveDist = 60f, HasIntactRadio = true
                };
                var t2ArmorSevereCand = EmergentEngine.EvaluateTier2Squad(in t2ArmorSevereInp, in t2Prof);
                Check("27b. Tier 2 BlockedByArmor and OutOfAmmo balk preempt offensive directives in 1 tick",
                    t2ArmorCand.Directive == EmergentEngine.Tier2SquadDirective.BalkNeedSupport &&
                    t2ArmorHyst.Directive == EmergentEngine.Tier2SquadDirective.BalkNeedSupport &&
                    t2ArmorHyst.BalkReason == EmergentEngine.Tier2BalkReason.BlockedByArmor &&
                    t2ArmorSevereCand.Directive == EmergentEngine.Tier2SquadDirective.LocalFallback &&
                    t2ArmorSevereCand.BalkReason == EmergentEngine.Tier2BalkReason.BlockedByArmor &&
                    t2AmmoHyst.Directive == EmergentEngine.Tier2SquadDirective.BalkNeedSupport &&
                    t2AmmoHyst.BalkReason == EmergentEngine.Tier2BalkReason.OutOfAmmo,
                    $"armorLow={t2ArmorHyst.Directive}/{t2ArmorHyst.BalkReason}, armorSev={t2ArmorSevereCand.Directive}/{t2ArmorSevereCand.BalkReason}, ammo={t2AmmoHyst.Directive}/{t2AmmoHyst.BalkReason}");

                // [Group 28] #48 Tier 1 Analysis-Paralysis, Reject-Backoff & CloseAcousticAlert Stress (60s @ 0.30s ticks)
                Console.WriteLine("[Group 28] #48 Tier 1 Analysis-Paralysis, Reject-Backoff & CloseAcousticAlert Stress");
                EmergentEngine.EmergentDecision prevT1 = default;
                int t1Flips28 = 0;
                int t1RapidFlips28 = 0;
                float lastT1FlipAt = -999f;
                for (int tick = 0; tick < 200; tick++)
                {
                    float now = 700f + tick * 0.30f;
                    bool hi = (tick % 2) == 1;
                    float harmOsc = hi ? 0.36f : 0.24f;
                    var t1Inp = new EmergentEngine.EmergentInput
                    {
                        Now = now,
                        InCover = false,
                        CoverAvailable = true,
                        HasObjectiveTask = true,
                        ObjectiveDist = 65f,
                        ObjectiveUrgency = 0.52f,
                        HasVisibleEnemy = false,
                        HasLastKnownThreat = true,
                        LastKnownThreatDist = 42f,
                        RawHarmNow = harmOsc,
                        SmoothedHarmNow = harmOsc,
                        ProjectedHarm = 0.08f,
                        CurrentStep0 = prevT1.Step0
                    };
                    var dec = EmergentEngine.EvaluateDeliberative(in t1Inp, in w25, in prevT1, now);
                    if (tick > 0 && dec.Step0 != prevT1.Step0)
                    {
                        t1Flips28++;
                        if (lastT1FlipAt > 0f && (now - lastT1FlipAt) <= 2.5f)
                            t1RapidFlips28++;
                        lastT1FlipAt = now;
                    }
                    prevT1 = dec;
                }
                Check("28a. Tier 1 mid-range harm oscillation yields <= 6.0 flips/bot-min and <= 2.0 rapid <=2.5s flips/bot-min",
                    t1Flips28 <= 6 && t1RapidFlips28 <= 2,
                    $"flips={t1Flips28}/min, rapid={t1RapidFlips28}/min");

                var rejInp = new EmergentEngine.EmergentInput
                {
                    Now = 800f,
                    InCover = false,
                    CoverAvailable = true,
                    HasObjectiveTask = false,
                    InsideObjectiveZone = true,
                    RawHarmNow = 0.42f,
                    SmoothedHarmNow = 0.42f,
                    ProjectedHarm = 0.15f,
                    RejectedAction = (byte)EmergentEngine.EmergentActionId.SeekCover,
                    RejectedActionUntil = 803.0f
                };
                bool anySeekDuringBackoff = false;
                for (int tick = 0; tick < 10; tick++)
                {
                    float now = 800f + tick * 0.30f;
                    rejInp.Now = now;
                    var dec = EmergentEngine.EvaluateDeliberative(in rejInp, in w25, default, now);
                    if (dec.Step0 == EmergentEngine.EmergentActionId.SeekCover)
                        anySeekDuringBackoff = true;
                }
                Check("28b. SeekCover rejection backoff prevents SeekCover reselection (including default_take_cover fallback) for 3.0s",
                    !anySeekDuringBackoff);

                int acFires = 0;
                float lastAcAt = -999f;
                float minAcGap = 999f;
                EmergentEngine.EmergentReflexKind lastRefKind = EmergentEngine.EmergentReflexKind.None;
                float lastRefAt = 0f;
                EmergentEngine.EmergentActionId curStepAc = EmergentEngine.EmergentActionId.AdvanceObjective;
                float acNextPlan = 0f;
                for (int tick = 0; tick < 200; tick++)
                {
                    float now = 900f + tick * 0.30f;
                    var acInp = new EmergentEngine.EmergentInput
                    {
                        Now = now,
                        CloseAcousticThreat = true,
                        HasVisibleEnemy = false,
                        AmmoEmpty = false,
                        RawHarmNow = 0.20f,
                        SmoothedHarmNow = 0.20f,
                        LastReflexKind = lastRefKind,
                        LastReflexTime = lastRefAt,
                        CurrentStep0 = curStepAc
                    };
                    if (EmergentEngine.EvaluateFastReflex(in acInp, in w25, now, out var acDec))
                    {
                        acFires++;
                        if (lastAcAt > 0f && (now - lastAcAt) < minAcGap)
                            minAcGap = now - lastAcAt;
                        lastAcAt = now;
                        lastRefKind = acDec.Reflex;
                        lastRefAt = now;
                        curStepAc = acDec.Step0;
                        acNextPlan = UnityEngine.Mathf.Max(acNextPlan, acDec.CommitUntil);
                    }
                    else if (now >= acNextPlan)
                    {
                        curStepAc = EmergentEngine.EmergentActionId.AdvanceObjective;
                        acNextPlan = now + 0.30f;
                    }
                }
                Check("28c. CloseAcousticAlert fires <= 1 per 5.5s under persistent acoustic threat",
                    acFires <= 11 && minAcGap >= 5.49f,
                    $"fires={acFires}/60s, minGap={minAcGap:F2}s");

                // 29. Defensive Medic Tier (#5 Workstream B): heavy fire holds cover, light exterior fire drags first, smoke/interior revives directly
                var medHoldHeavy = EmergentEngine.EvaluateDefensiveMedicTier(
                    injuredInOpen: true, smokeActive: false, hasVisibleCloseEnemy: true,
                    medicHarmNow: 0.74f, patientProjectedHarm: 0.78f, medicSuppression: 28f,
                    canDragCandidate: true, alreadyCarryingBody: false);
                var medDragExterior = EmergentEngine.EvaluateDefensiveMedicTier(
                    injuredInOpen: true, smokeActive: false, hasVisibleCloseEnemy: false,
                    medicHarmNow: 0.36f, patientProjectedHarm: 0.40f, medicSuppression: 8f,
                    canDragCandidate: true, alreadyCarryingBody: false);
                var medDirectSmoke = EmergentEngine.EvaluateDefensiveMedicTier(
                    injuredInOpen: true, smokeActive: true, hasVisibleCloseEnemy: false,
                    medicHarmNow: 0.25f, patientProjectedHarm: 0.30f, medicSuppression: 6f,
                    canDragCandidate: true, alreadyCarryingBody: false);
                var medDirectInterior = EmergentEngine.EvaluateDefensiveMedicTier(
                    injuredInOpen: false, smokeActive: false, hasVisibleCloseEnemy: false,
                    medicHarmNow: 0.15f, patientProjectedHarm: 0.12f, medicSuppression: 0f,
                    canDragCandidate: false, alreadyCarryingBody: false);
                var medCarrying = EmergentEngine.EvaluateDefensiveMedicTier(
                    injuredInOpen: true, smokeActive: false, hasVisibleCloseEnemy: false,
                    medicHarmNow: 0.36f, patientProjectedHarm: 0.40f, medicSuppression: 8f,
                    canDragCandidate: true, alreadyCarryingBody: true);
                Check("29. Defensive Medic 3-Tier triage (heavy fire holds cover, light open fire drags, smoke/interior revives directly, carried stays in drag chain)",
                    medHoldHeavy == EmergentEngine.DefensiveMedicTier.HoldCoverAbort &&
                    medDragExterior == EmergentEngine.DefensiveMedicTier.DragToCoverThenRevive &&
                    medDirectSmoke == EmergentEngine.DefensiveMedicTier.DirectReviveInPlace &&
                    medDirectInterior == EmergentEngine.DefensiveMedicTier.DirectReviveInPlace &&
                    medCarrying == EmergentEngine.DefensiveMedicTier.DragToCoverThenRevive,
                    $"heavy={medHoldHeavy}, ext={medDragExterior}, smoke={medDirectSmoke}, int={medDirectInterior}, carry={medCarrying}");

                // 30. Defender Smoke Discipline: blocks routine SquadSmokePush / generic pop_smoke on defense while keeping attacker push & defender bleed/armor smoke
                var t2DefSmokeInp = new EmergentEngine.Tier2SquadInput
                {
                    Now = 650f,
                    AliveMembers = 4,
                    AvgSquadHarm = 0.72f,
                    ProjectedLaneHarm = 0.68f,
                    DecayedRecentDeaths = 1.6f,
                    EnemyRelief = 0.05f,
                    ObjectiveDist = 20f,
                    ObjectiveUrgency = 0.55f,
                    HasActiveThreat = true,
                    ThreatDist = 55f,
                    SquadHasAT = true,
                    SquadHasSmoke = true,
                    HasIntactRadio = true,
                    IsDefendingObjective = true
                };
                var t2AtkSmokeInp = t2DefSmokeInp;
                t2AtkSmokeInp.IsDefendingObjective = false;
                var t2DefSmokeCand = EmergentEngine.EvaluateTier2Squad(in t2DefSmokeInp, in t2Prof);
                var t2AtkSmokeCand = EmergentEngine.EvaluateTier2Squad(in t2AtkSmokeInp, in t2Prof);

                var t1DefHoldSmokeInp = new EmergentEngine.EmergentInput
                {
                    Now = 651f,
                    IsHomeGroundDefender = true,
                    InsideObjectiveZone = true,
                    HasObjectiveTask = true,
                    ObjectiveDist = 12f,
                    InCover = false,
                    CoverAvailable = false,
                    HasSmokeGrenade = true,
                    RawHarmNow = 0.48f,
                    SmoothedHarmNow = 0.48f,
                    ProjectedHarm = 0.48f,
                    HasLastKnownThreat = true,
                    LastKnownThreatDist = 42f
                };
                var decDefHoldSmoke = EmergentEngine.EvaluateDeliberative(in t1DefHoldSmokeInp, in w25, default, 651f);
                var t1DefBleedInp = t1DefHoldSmokeInp;
                t1DefBleedInp.IsBleeding = true;
                t1DefBleedInp.HasBandage = true;
                var decDefBleed = EmergentEngine.EvaluateDeliberative(in t1DefBleedInp, in w25, default, 652f);
                var t1DefArmorInp = t1DefHoldSmokeInp;
                t1DefArmorInp.UncounterableArmorClose = true;
                t1DefArmorInp.HasVisibleEnemy = true;
                t1DefArmorInp.VisibleEnemyDist = 30f;
                var decDefArmor = EmergentEngine.EvaluateDeliberative(in t1DefArmorInp, in w25, default, 653f);

                Check("30. Defender smoke discipline blocks routine defender smoke while preserving attacker smoke, bleeding cover, and close-armor blinders",
                    t2DefSmokeCand.Directive != EmergentEngine.Tier2SquadDirective.SquadSmokePush &&
                    !t2DefSmokeCand.RequestSmoke &&
                    t2AtkSmokeCand.Directive == EmergentEngine.Tier2SquadDirective.SquadSmokePush &&
                    t2AtkSmokeCand.RequestSmoke &&
                    decDefHoldSmoke.Step0 != EmergentEngine.EmergentActionId.PopSmoke &&
                    decDefBleed.Step0 == EmergentEngine.EmergentActionId.PopSmoke &&
                    decDefBleed.Step1 == EmergentEngine.EmergentActionId.SelfBandage &&
                    (decDefArmor.Step0 == EmergentEngine.EmergentActionId.PopSmoke || decDefArmor.Step0 == EmergentEngine.EmergentActionId.FallbackRegroup),
                    $"t2Def={t2DefSmokeCand.Directive}(req={t2DefSmokeCand.RequestSmoke}), t2Atk={t2AtkSmokeCand.Directive}, t1Def={decDefHoldSmoke.Step0}({decDefHoldSmoke.Reason}), bleed={decDefBleed.Step0}->{decDefBleed.Step1}, armor={decDefArmor.Step0}({decDefArmor.Reason})");

                // 31. Individualism scale, situational FlankManeuver gating, and mid-route defender advance
                Console.WriteLine("[Group 31] Individualism Scale, Situational Flanking & Defender Mid-Route Advance");
                var wBal = EmergentEngine.ComputeWeights(in usProf, VeteranAndTacticsPatches.SoldierPersonality.Marksman_Stalker, 0.4f, 991u, individualismScale: 1.0f);
                var wDisc = EmergentEngine.ComputeWeights(in usProf, VeteranAndTacticsPatches.SoldierPersonality.Marksman_Stalker, 0.4f, 991u, individualismScale: 0.5f);
                var wOff = EmergentEngine.ComputeWeights(in usProf, VeteranAndTacticsPatches.SoldierPersonality.Marksman_Stalker, 0.4f, 991u, individualismScale: 0.0f);

                var calmFlankInp = new EmergentEngine.EmergentInput
                {
                    Now = 150f,
                    HasObjectiveTask = true,
                    ObjectiveDist = 80f,
                    FlankCoverAvailable = true,
                    HasLastKnownThreat = true,
                    LastKnownThreatDist = 65f,
                    SquadCohesionBonus = 0.85f,
                    SmoothedHarmNow = 0.08f,
                    SquadDirective = EmergentEngine.Tier2SquadDirective.AdvanceBound
                };
                var decCalmInd = EmergentEngine.EvaluateDeliberative(in calmFlankInp, in wBal, default, 150f);

                var reliefFlankInp = calmFlankInp;
                reliefFlankInp.EnemyRelief = 0.18f;
                var decReliefInd = EmergentEngine.EvaluateDeliberative(in reliefFlankInp, in wBal, default, 150f);

                var defMarchInp = new EmergentEngine.EmergentInput
                {
                    Now = 152f,
                    InCover = true,
                    CoverSettledHold = false,
                    HasObjectiveTask = true,
                    InsideObjectiveZone = false,
                    ObjectiveDist = 100f,
                    ObjectiveUrgency = 0.65f,
                    IsHomeGroundDefender = true,
                    HasLastKnownThreat = true,
                    LastKnownThreatDist = 55f,
                    EnemyRelief = 0.25f,
                    SmoothedHarmNow = 0.08f
                };
                var decDefMarch = EmergentEngine.EvaluateDeliberative(in defMarchInp, in wDefault, default, 152f);

                var defDigInp = defMarchInp;
                defDigInp.InsideObjectiveZone = true;
                defDigInp.ObjectiveDist = 18f;
                defDigInp.CoverSettledHold = true;
                var decDefDig = EmergentEngine.EvaluateDeliberative(in defDigInp, in wDefault, default, 152f);

                Check("31. Individualism scale clamps cleanly, solo FlankManeuver requires situational opening, and mid-route defender advances",
                    wOff.Individualism == 0.0f &&
                    wDisc.Individualism > 0.0f && wDisc.Individualism < wBal.Individualism &&
                    decCalmInd.Step0 != EmergentEngine.EmergentActionId.FlankManeuver &&
                    decReliefInd.Step0 == EmergentEngine.EmergentActionId.FlankManeuver &&
                    decDefMarch.Step0 == EmergentEngine.EmergentActionId.AdvanceObjective &&
                    decDefDig.Step0 == EmergentEngine.EmergentActionId.HoldAndFight,
                    $"ind={wOff.Individualism:F2}/{wDisc.Individualism:F2}/{wBal.Individualism:F2} calm={decCalmInd.Step0} relief={decReliefInd.Step0} march={decDefMarch.Step0} dig={decDefDig.Step0}");

                var defContestOuterInp = new EmergentEngine.EmergentInput
                {
                    Now = 154f,
                    InCover = true,
                    CoverSettledHold = false,
                    HasObjectiveTask = true,
                    InsideObjectiveZone = false,
                    ObjectiveDist = 34f,
                    ObjectiveUrgency = 0.75f,
                    ObjectiveTickingAgainstUs = true,
                    IsHomeGroundDefender = true,
                    HasLastKnownThreat = true,
                    LastKnownThreatDist = 45f,
                    SmoothedHarmNow = 0.10f
                };
                var decDefContestOuter = EmergentEngine.EvaluateDeliberative(in defContestOuterInp, in wDefault, default, 154f);
                Check("32. Outer-ring defender steps forward into cap when ObjectiveTickingAgainstUs is active",
                    decDefContestOuter.Step0 == EmergentEngine.EmergentActionId.AdvanceObjective,
                    $"step0={decDefContestOuter.Step0} ({decDefContestOuter.Reason})");

                var openStreetInp = new EmergentEngine.EmergentInput
                {
                    Now = 206f,
                    InCover = false,
                    HasObjectiveTask = true,
                    ObjectiveDist = 70f,
                    ObjectiveUrgency = 0.50f,
                    UnderFireCloseAmbush = false,
                    UnderFireDist = 22.0f,
                    HasImmediateSidestepCover = false,
                    NearestCoverDist = 11.0f,
                    CoverAvailable = true,
                    AmmoEmpty = false,
                    HasVisibleEnemy = false,
                    SmoothedHarmNow = 0.36f,
                    RawHarmNow = 0.36f,
                    HasLastKnownThreat = true,
                    LastKnownThreatDist = 22.0f
                };
                var decOpenStreet = EmergentEngine.EvaluateDeliberative(in openStreetInp, in wDefault, default, 206f);
                Check("33. Open-street under-fire with cover <= 14m picks SeekCover instead of under_fire_orient_engage",
                    decOpenStreet.Step0 == EmergentEngine.EmergentActionId.SeekCover,
                    $"{decOpenStreet.Step0} ({decOpenStreet.Reason})");

                var cautAttkInp = new EmergentEngine.EmergentInput
                {
                    Now = 208f,
                    InCover = true,
                    CoverSettledHold = true,
                    CoverAvailable = true,
                    IsHomeGroundDefender = false,
                    IsVantageOrOverwatchSpot = false,
                    IsMachineGunnerOrBipod = false,
                    HasObjectiveTask = true,
                    InsideObjectiveZone = false,
                    ObjectiveDist = 65f,
                    ObjectiveUrgency = 0.55f,
                    HasVisibleEnemy = false,
                    HasLastKnownThreat = true,
                    LastKnownThreatDist = 45f,
                    SmoothedHarmNow = 0.08f,
                    CoverDisciplineMult = 1.32f
                };
                var decCautAttk = EmergentEngine.EvaluateDeliberative(in cautAttkInp, in wDefault, default, 208f);
                Check("34. Cautious regular attacker in quiet rear cover advances on objective instead of holding overwatch",
                    decCautAttk.Step0 == EmergentEngine.EmergentActionId.AdvanceObjective,
                    $"{decCautAttk.Step0} ({decCautAttk.Reason})");

                // 35. Ruthless Tactical Intensity balance: cover-holding defenders & anchored fortified defenders stay steady on HoldAndFight
                var ruthlessDefInp = new EmergentEngine.EmergentInput
                {
                    Now = 212f,
                    InCover = true,
                    CoverSettledHold = true,
                    CoverAvailable = true,
                    IsHomeGroundDefender = true,
                    AnchoredOverlookingBeach = false,
                    HasObjectiveTask = false,
                    InsideObjectiveZone = false,
                    ObjectiveDist = 24f,
                    ObjectiveUrgency = 0.55f,
                    HasVisibleEnemy = true,
                    VisibleEnemyDist = 38f,
                    CanHarmTarget = 0.55f,
                    FlankCoverAvailable = true,
                    AllyPinningThreat = true,
                    SmoothedHarmNow = 0.14f,
                    RawHarmNow = 0.14f,
                    TacticalAggressionMult = 1.20f,
                    DefenderHoldMult = 1.32f
                };
                var decRuthlessDef = EmergentEngine.EvaluateDeliberative(in ruthlessDefInp, in wDefault, default, 212f);
                Check("35a. Ruthless cover-holding defender selects HoldAndFight instead of FlankManeuver",
                    decRuthlessDef.Step0 == EmergentEngine.EmergentActionId.HoldAndFight,
                    $"{decRuthlessDef.Step0} ({decRuthlessDef.Reason})");

                var ruthlessAnchoredInp = ruthlessDefInp;
                ruthlessAnchoredInp.HasObjectiveTask = true;
                ruthlessAnchoredInp.AnchoredOverlookingBeach = true;
                ruthlessAnchoredInp.ObjectiveTickingAgainstUs = true;
                ruthlessAnchoredInp.CanHarmTarget = 0.45f;
                ruthlessAnchoredInp.SquadDirective = EmergentEngine.Tier2SquadDirective.HammerFlank;
                var decRuthlessAnchored = EmergentEngine.EvaluateDeliberative(in ruthlessAnchoredInp, in wDefault, default, 214f);
                Check("35b. Ruthless anchored fortified/Iwo Jima defender holds position (never FlankManeuver or AdvanceObjective)",
                    decRuthlessAnchored.Step0 == EmergentEngine.EmergentActionId.HoldAndFight &&
                    decRuthlessAnchored.Step0 != EmergentEngine.EmergentActionId.FlankManeuver &&
                    decRuthlessAnchored.Step0 != EmergentEngine.EmergentActionId.AdvanceObjective,
                    $"{decRuthlessAnchored.Step0} ({decRuthlessAnchored.Reason})");

                var ruthlessAtkInp = new EmergentEngine.EmergentInput
                {
                    Now = 216f,
                    InCover = false,
                    CoverAvailable = true,
                    IsHomeGroundDefender = false,
                    HasObjectiveTask = true,
                    InsideObjectiveZone = false,
                    ObjectiveDist = 55f,
                    ObjectiveUrgency = 0.72f,
                    HasVisibleEnemy = true,
                    VisibleEnemyDist = 34f,
                    CanHarmTarget = 0.45f,
                    FlankCoverAvailable = true,
                    AllyPinningThreat = true,
                    SquadDirective = EmergentEngine.Tier2SquadDirective.HammerFlank,
                    SmoothedHarmNow = 0.12f,
                    RawHarmNow = 0.12f,
                    TacticalAggressionMult = 1.20f,
                    DefenderHoldMult = 1.32f
                };
                var decRuthlessAtk = EmergentEngine.EvaluateDeliberative(in ruthlessAtkInp, in wDefault, default, 216f);
                Check("35c. Ruthless attacker with HammerFlank + AllyPinningThreat still aggressively picks FlankManeuver",
                    decRuthlessAtk.Step0 == EmergentEngine.EmergentActionId.FlankManeuver,
                    $"{decRuthlessAtk.Step0} ({decRuthlessAtk.Reason})");

                var outerDefBase = new EmergentEngine.EmergentInput
                {
                    Now = 218f,
                    InCover = true,
                    CoverSettledHold = false,
                    CoverAvailable = true,
                    IsHomeGroundDefender = true,
                    AnchoredOverlookingBeach = false,
                    HasObjectiveTask = true,
                    InsideObjectiveZone = false,
                    ObjectiveDist = 42f,
                    ObjectiveUrgency = 0.45f,
                    ObjectiveTickingAgainstUs = false,
                    HasVisibleEnemy = false,
                    HasLastKnownThreat = true,
                    LastKnownThreatDist = 35f,
                    SmoothedHarmNow = 0.14f,
                    RawHarmNow = 0.14f,
                    TacticalAggressionMult = 1.0f,
                    DefenderHoldMult = 1.0f
                };
                var decOuterDefStd = EmergentEngine.EvaluateDeliberative(in outerDefBase, in wDefault, default, 218f);
                var outerDefRuth = outerDefBase;
                outerDefRuth.TacticalAggressionMult = 1.20f;
                outerDefRuth.DefenderHoldMult = 1.32f;
                var decOuterDefRth = EmergentEngine.EvaluateDeliberative(in outerDefRuth, in wDefault, default, 218f);
                Check("35d. Ruthless outer-ring (>26m) cover-holding defender gets boosted hold_angle_overwatch score and holds over AdvanceObjective",
                    decOuterDefRth.Step0 == EmergentEngine.EmergentActionId.HoldAndFight &&
                    decOuterDefRth.Reason == "hold_angle_overwatch" &&
                    (decOuterDefStd.Step0 != EmergentEngine.EmergentActionId.HoldAndFight || decOuterDefRth.Score > decOuterDefStd.Score),
                    $"std={decOuterDefStd.Step0}({decOuterDefStd.Reason},{decOuterDefStd.Score:F3}) rth={decOuterDefRth.Step0}({decOuterDefRth.Reason},{decOuterDefRth.Score:F3})");

                // [Group 36] SuppressTacticalRetreats Parity (Tier 1 FallbackRegroup & Tier 2 Infantry LocalFallback vs Tank Bailout)
                var supT1Base = new EmergentEngine.EmergentInput
                {
                    Now = 225f,
                    Overwhelmed = true,
                    OutnumberedWithoutSupport = true,
                    SquadDirective = EmergentEngine.Tier2SquadDirective.LocalFallback,
                    RawHarmNow = 0.72f,
                    SmoothedHarmNow = 0.72f,
                    InCover = false,
                    CoverAvailable = false,
                    HasObjectiveTask = false,
                    HasVisibleEnemy = false,
                    HasLastKnownThreat = true,
                    LastKnownThreatDist = 30f,
                    SuppressTacticalRetreats = false
                };
                var supT1On = EmergentEngine.EvaluateDeliberative(in supT1Base, in wDefault, default, 225f);
                var supT1OffInp = supT1Base;
                supT1OffInp.SuppressTacticalRetreats = true;
                var supT1Off = EmergentEngine.EvaluateDeliberative(in supT1OffInp, in wDefault, default, 225f);
                Check("36a. SuppressTacticalRetreats blocks Tier 1 FallbackRegroup even when overwhelmed without cover",
                    supT1On.Step0 == EmergentEngine.EmergentActionId.FallbackRegroup &&
                    supT1Off.Step0 != EmergentEngine.EmergentActionId.FallbackRegroup,
                    $"retreatsOn={supT1On.Step0}({supT1On.Reason}), suppressed={supT1Off.Step0}({supT1Off.Reason})");

                var supT2Prof = VeteranAndTacticsPatches.GetFactionCommandProfile("UnitedStates_allies");
                var supT2Inf = new EmergentEngine.Tier2SquadInput
                {
                    Now = 226f,
                    AliveMembers = 2,
                    DecayedRecentDeaths = 3.2f,
                    AvgSquadHarm = 0.78f,
                    ProjectedLaneHarm = 0.78f,
                    HasActiveThreat = true,
                    ThreatDist = 35f,
                    SquadHasSmoke = false,
                    IsVehicleCrew = false,
                    SuppressTacticalRetreats = false
                };
                var supT2InfOn = EmergentEngine.EvaluateTier2Squad(in supT2Inf, in supT2Prof);
                var supT2InfOffInp = supT2Inf;
                supT2InfOffInp.SuppressTacticalRetreats = true;
                var supT2InfOff = EmergentEngine.EvaluateTier2Squad(in supT2InfOffInp, in supT2Prof);
                var supT2CrewInp = new EmergentEngine.Tier2SquadInput
                {
                    Now = 227f,
                    AliveMembers = 2,
                    AvgSquadHarm = 0.90f,
                    ProjectedLaneHarm = 0.90f,
                    HasActiveThreat = true,
                    ThreatDist = 25f,
                    ThreatIsArmor = true,
                    IsVehicleCrew = true,
                    VehicleCanFight = false,
                    SuppressTacticalRetreats = true
                };
                var supT2Crew = EmergentEngine.EvaluateTier2Squad(in supT2CrewInp, in supT2Prof);
                Check("36b. SuppressTacticalRetreats downgrades infantry Tier 2 LocalFallback to BalkNeedSupport while preserving disabled vehicle crew bailout",
                    supT2InfOn.Directive == EmergentEngine.Tier2SquadDirective.LocalFallback &&
                    supT2InfOff.Directive == EmergentEngine.Tier2SquadDirective.BalkNeedSupport &&
                    supT2Crew.Directive == EmergentEngine.Tier2SquadDirective.LocalFallback,
                    $"infOn={supT2InfOn.Directive}, infOff={supT2InfOff.Directive}, crewOff={supT2Crew.Directive}");

                var noRepairVehInp = new EmergentEngine.EmergentInput
                {
                    Now = 365f,
                    IsVehicle = true,
                    IsHeavyArmor = true,
                    HasRadioLink = true,
                    HasVisibleEnemy = false,
                    HasObjectiveTask = true,
                    RawHarmNow = 0.25f,
                    SmoothedHarmNow = 0.25f,
                    ProjectedHarm = 0.05f,
                    HullBurningOrDoomed = false,
                    NeedsTrackOrEngineRepair = false,
                    CanHarmTarget = 0.45f
                };
                var noRepairVehDec = EmergentEngine.EvaluateDeliberative(in noRepairVehInp, in wDefault, default, 365f);
                var noRadioDriftInp = new EmergentEngine.EmergentInput
                {
                    Now = 366f,
                    IsRadioman = true,
                    RadioLinkDrifting = false,
                    HasObjectiveTask = true,
                    ObjectiveDist = 80f,
                    InCover = false,
                    HasVisibleEnemy = false,
                    SmoothedHarmNow = 0.05f,
                    ProjectedHarm = 0.02f
                };
                var noRadioDriftDec = EmergentEngine.EvaluateDeliberative(in noRadioDriftInp, in wDefault, default, 366f);
                Check("36c. Gated F6 flags (NeedsTrackOrEngineRepair=false / RadioLinkDrifting=false) never select VehicleFieldRepair or MaintainRadioLink",
                    noRepairVehDec.Step0 != EmergentEngine.EmergentActionId.VehicleFieldRepair &&
                    noRadioDriftDec.Step0 != EmergentEngine.EmergentActionId.MaintainRadioLink,
                    $"veh={noRepairVehDec.Step0}, rad={noRadioDriftDec.Step0}");

                var crewExitInp = new EmergentEngine.Tier2SquadInput
                {
                    Now = 370f,
                    AliveMembers = 4,
                    HasActiveThreat = true,
                    ThreatDist = 35f,
                    ThreatIsArmor = true,
                    AvgSquadHarm = 0.70f,
                    ProjectedLaneHarm = 0.70f,
                    IsVehicleCrew = true,
                    VehicleCanFight = true
                };
                var crewExitCand = EmergentEngine.EvaluateTier2Squad(in crewExitInp, in supT2Prof);
                var crewExitHyst = EmergentEngine.ApplyTier2DirectiveHysteresis(
                    EmergentEngine.Tier2SquadDirective.LocalFallback,
                    390f,
                    hadRecentThreat: true,
                    in crewExitCand,
                    in crewExitInp,
                    in supT2Prof,
                    370f,
                    out _);
                Check("36d. Fighting intact vehicle crew exits LocalFallback immediately despite active threat and hysteresis commit window",
                    crewExitCand.Directive == EmergentEngine.Tier2SquadDirective.AdvanceBound &&
                    crewExitHyst.Directive == EmergentEngine.Tier2SquadDirective.AdvanceBound,
                    $"cand={crewExitCand.Directive}, hyst={crewExitHyst.Directive}({crewExitHyst.Reason})");

                // 37. v1.3.14 Defender Integrity guards (armor-panic hold, in-cap sweep under BalkNeedSupport, Tier 2 objective defense)
                var defArmorCovInp = new EmergentEngine.EmergentInput
                {
                    Now = 400f,
                    InCover = true,
                    CoverSettledHold = true,
                    CoverAvailable = true,
                    IsHomeGroundDefender = true,
                    AnchoredOverlookingBeach = false,
                    HasObjectiveTask = true,
                    InsideObjectiveZone = true,
                    ObjectiveDist = 8f,
                    ObjectiveUrgency = 0.85f,
                    ObjectiveTickingAgainstUs = true,
                    HasVisibleEnemy = true,
                    VisibleEnemyDist = 28f,
                    CanHarmTarget = 0.65f,
                    UncounterableArmorClose = true,
                    IsAtCapable = false,
                    SmoothedHarmNow = 0.42f,
                    RawHarmNow = 0.42f
                };
                var decDefArmorCov = EmergentEngine.EvaluateDeliberative(in defArmorCovInp, in wDefault, default, 400f);
                Check("37a. Non-AT defender in cover inside bleeding objective engages infantry instead of FallbackRegroup when tank is close",
                    decDefArmorCov.Step0 == EmergentEngine.EmergentActionId.HoldAndFight,
                    $"{decDefArmorCov.Step0} ({decDefArmorCov.Reason})");

                var defSweepBalkInp = new EmergentEngine.EmergentInput
                {
                    Now = 402f,
                    InCover = true,
                    CoverSettledHold = false,
                    IsHomeGroundDefender = true,
                    AnchoredOverlookingBeach = false,
                    HasObjectiveTask = true,
                    InsideObjectiveZone = true,
                    ObjectiveDist = 10f,
                    ObjectiveUrgency = 0.90f,
                    ObjectiveTickingAgainstUs = true,
                    DefenderCapSweepAuthorized = true,
                    HasVisibleEnemy = false,
                    SquadDirective = EmergentEngine.Tier2SquadDirective.BalkNeedSupport,
                    SmoothedHarmNow = 0.25f,
                    RawHarmNow = 0.25f
                };
                var decDefSweep = EmergentEngine.EvaluateDeliberative(in defSweepBalkInp, in wDefault, default, 402f);
                Check("37b. Authorized in-cap defender sweeps hidden contesters even when Tier 2 sets BalkNeedSupport",
                    decDefSweep.Step0 == EmergentEngine.EmergentActionId.AdvanceObjective && decDefSweep.Reason == "sweep_cap_contesters",
                    $"{decDefSweep.Step0} ({decDefSweep.Reason})");

                var t2DefHoldInp = new EmergentEngine.Tier2SquadInput
                {
                    HasActiveThreat = true,
                    ThreatDist = 35f,
                    ThreatIsArmor = true,
                    SquadHasAT = false,
                    AvgSquadHarm = 0.72f,
                    AliveMembers = 2,
                    DecayedRecentDeaths = 3.0f,
                    IsDefendingObjective = true,
                    ObjectiveDist = 18f,
                    ObjectiveTickingAgainstUs = true,
                    ObjectiveUrgency = 0.85f
                };
                var t2DefHold = EmergentEngine.EvaluateTier2Squad(in t2DefHoldInp, in supT2Prof);
                Check("37c. Tier 2 defending squad on contested objective requests support (BalkNeedSupport) instead of LocalFallback",
                    t2DefHold.Directive == EmergentEngine.Tier2SquadDirective.BalkNeedSupport,
                    $"{t2DefHold.Directive} ({t2DefHold.Reason})");

                // 38. Defender Cover-Hold Integrity (bounded sweep, AnchoredInFortifiedPosition, blocked churn actions, IntentBoard cap)
                var defUnauthSweepInp = defSweepBalkInp;
                defUnauthSweepInp.DefenderCapSweepAuthorized = false;
                defUnauthSweepInp.CoverSettledHold = true;
                var decDefUnauthSweep = EmergentEngine.EvaluateDeliberative(in defUnauthSweepInp, in wDefault, default, 404f);
                Check("38a. Unauthorized in-cap defender in intact cover holds hold_angle_overwatch when ObjectiveTickingAgainstUs is true",
                    decDefUnauthSweep.Step0 == EmergentEngine.EmergentActionId.HoldAndFight &&
                    decDefUnauthSweep.Reason == "hold_angle_overwatch",
                    $"{decDefUnauthSweep.Step0} ({decDefUnauthSweep.Reason})");

                var defFortAnchorInp = new EmergentEngine.EmergentInput
                {
                    Now = 406f,
                    InCover = true,
                    CoverSettledHold = false,
                    IsHomeGroundDefender = true,
                    AnchoredOverlookingBeach = false,
                    AnchoredInFortifiedPosition = true,
                    HasObjectiveTask = true,
                    InsideObjectiveZone = false,
                    ObjectiveDist = 48f,
                    ObjectiveUrgency = 0.90f,
                    ObjectiveTickingAgainstUs = true,
                    HasVisibleEnemy = false,
                    FlankCoverAvailable = true,
                    AllyPinningThreat = true,
                    SquadDirective = EmergentEngine.Tier2SquadDirective.HammerFlank,
                    SmoothedHarmNow = 0.12f,
                    RawHarmNow = 0.12f
                };
                var decDefFortAnchor = EmergentEngine.EvaluateDeliberative(in defFortAnchorInp, in wDefault, default, 406f);
                Check("38b. AnchoredInFortifiedPosition defender holds intact cover overwatch instead of AdvanceObjective or FlankManeuver",
                    decDefFortAnchor.Step0 == EmergentEngine.EmergentActionId.HoldAndFight &&
                    decDefFortAnchor.Reason == "hold_angle_overwatch",
                    $"{decDefFortAnchor.Step0} ({decDefFortAnchor.Reason})");

                var defSettledChurnInp = new EmergentEngine.EmergentInput
                {
                    Now = 408f,
                    InCover = true,
                    CoverSettledHold = true,
                    IsHomeGroundDefender = true,
                    HasObjectiveTask = true,
                    InsideObjectiveZone = false,
                    ObjectiveDist = 36f,
                    ObjectiveUrgency = 0.72f,
                    ObjectiveTickingAgainstUs = false,
                    HasVisibleEnemy = false,
                    HasLastKnownThreat = true,
                    LastKnownThreatDist = 40f,
                    FlankCoverAvailable = true,
                    AllyPinningThreat = true,
                    NearbyAmmoSource = true,
                    NeedsPrimaryWeaponUpgrade = true,
                    NeedsAtWeaponScavenge = true,
                    AmmoEmpty = false,
                    UncounterableArmorClose = false,
                    SmoothedHarmNow = 0.04f,
                    RawHarmNow = 0.04f
                };
                bool heldAllQuietTicks = true;
                EmergentEngine.EmergentDecision lastQuietDef = default;
                for (int qTick = 0; qTick < 5; qTick++)
                {
                    defSettledChurnInp.Now = 408f + qTick * 10f;
                    lastQuietDef = EmergentEngine.EvaluateDeliberative(in defSettledChurnInp, in wDefault, lastQuietDef, defSettledChurnInp.Now);
                    if (lastQuietDef.Step0 != EmergentEngine.EmergentActionId.HoldAndFight)
                        heldAllQuietTicks = false;
                }
                Check("38c. Settled home-ground defender in intact cover blocks AdvanceObjective, FlankManeuver, and non-empty scavenge across multi-tick quiet defense",
                    heldAllQuietTicks,
                    $"last={lastQuietDef.Step0} ({lastQuietDef.Reason})");

                var capIntents = new EmergentEngine.IntentBoard();
                bool c1 = capIntents.TryClaimCapped(EmergentEngine.IntentKind.CanAidContestObjective, 777L, 101L, Vector3.zero, 2, 8.0f, 500f);
                bool c2 = capIntents.TryClaimCapped(EmergentEngine.IntentKind.CanAidContestObjective, 777L, 102L, Vector3.zero, 2, 8.0f, 500f);
                bool c3Can = capIntents.CanClaimCapped(EmergentEngine.IntentKind.CanAidContestObjective, 777L, 103L, 2, 501f);
                bool c3 = capIntents.TryClaimCapped(EmergentEngine.IntentKind.CanAidContestObjective, 777L, 103L, Vector3.zero, 2, 8.0f, 501f);
                bool c1Renew = capIntents.TryClaimCapped(EmergentEngine.IntentKind.CanAidContestObjective, 777L, 101L, Vector3.zero, 2, 8.0f, 502f);
                bool c3AfterExpire = capIntents.TryClaimCapped(EmergentEngine.IntentKind.CanAidContestObjective, 777L, 103L, Vector3.zero, 2, 8.0f, 512f);
                Check("38d. IntentBoard.TryClaimCapped bounds CanAidContestObjective to 2 defenders and frees on expiry",
                    c1 && c2 && !c3Can && !c3 && c1Renew && c3AfterExpire,
                    $"c1={c1} c2={c2} c3Can={c3Can} c3={c3} renew={c1Renew} exp={c3AfterExpire}");

                // 39. CQB 5-22m exposed empty-reload cover-seek / pullback (preserving <=4.8m melee & safe-in-cover defenders)
                var cqbReloadCovInp = new EmergentEngine.EmergentInput
                {
                    Now = 520f,
                    InCover = false,
                    CoverAvailable = true,
                    AmmoEmpty = true,
                    HasVisibleEnemy = true,
                    VisibleEnemyDist = 12.0f,
                    CanHarmTarget = 0.0f,
                    PointBlankThreat = false,
                    HasObjectiveTask = true,
                    ObjectiveDist = 35f,
                    ObjectiveUrgency = 0.85f,
                    FlankCoverAvailable = true,
                    AllyPinningThreat = true,
                    SmoothedHarmNow = 0.14f,
                    RawHarmNow = 0.14f
                };
                var decCqbReloadCov = EmergentEngine.EvaluateDeliberative(in cqbReloadCovInp, in wDefault, default, 520f);
                Check("39a. Exposed empty bot at 12m with cover picks SeekCover (cqb_reload_cover) instead of AdvanceObjective",
                    decCqbReloadCov.Step0 == EmergentEngine.EmergentActionId.SeekCover &&
                    decCqbReloadCov.Reason == "cqb_reload_cover",
                    $"{decCqbReloadCov.Step0} ({decCqbReloadCov.Reason})");

                var cqbReloadOpenInp = cqbReloadCovInp;
                cqbReloadOpenInp.CoverAvailable = false;
                var decCqbReloadOpen = EmergentEngine.EvaluateDeliberative(in cqbReloadOpenInp, in wDefault, default, 521f);
                Check("39b. Exposed empty bot at 12m without cover picks FallbackRegroup (cqb_reload_pullback) instead of AdvanceObjective",
                    decCqbReloadOpen.Step0 == EmergentEngine.EmergentActionId.FallbackRegroup &&
                    decCqbReloadOpen.Reason == "cqb_reload_pullback",
                    $"{decCqbReloadOpen.Step0} ({decCqbReloadOpen.Reason})");

                var cqbMeleeReloadInp = cqbReloadCovInp;
                cqbMeleeReloadInp.VisibleEnemyDist = 3.5f;
                cqbMeleeReloadInp.PointBlankThreat = true;
                cqbMeleeReloadInp.CanHarmTarget = 0.70f;
                var decCqbMeleeReload = EmergentEngine.EvaluateDeliberative(in cqbMeleeReloadInp, in wDefault, default, 522f);
                Check("39c. Empty bot at 3.5m with PointBlankThreat still commits to CloseBreach (cqb_melee_breach)",
                    decCqbMeleeReload.Step0 == EmergentEngine.EmergentActionId.CloseBreach &&
                    decCqbMeleeReload.Reason == "cqb_melee_breach",
                    $"{decCqbMeleeReload.Step0} ({decCqbMeleeReload.Reason})");

                var defCoverReloadInp = new EmergentEngine.EmergentInput
                {
                    Now = 523f,
                    InCover = true,
                    CoverSettledHold = true,
                    IsHomeGroundDefender = true,
                    AmmoEmpty = true,
                    HasVisibleEnemy = true,
                    VisibleEnemyDist = 12.0f,
                    PointBlankThreat = false,
                    HasObjectiveTask = true,
                    InsideObjectiveZone = true,
                    ObjectiveDist = 8f,
                    ObjectiveUrgency = 0.85f,
                    SmoothedHarmNow = 0.16f,
                    RawHarmNow = 0.16f
                };
                var decDefCoverReload = EmergentEngine.EvaluateDeliberative(in defCoverReloadInp, in wDefault, default, 523f);
                Check("39d. Safe-in-cover defender with AmmoEmpty stays put instead of fleeing via cqb_reload_pullback",
                    decDefCoverReload.Step0 != EmergentEngine.EmergentActionId.FallbackRegroup &&
                    decDefCoverReload.Reason != "cqb_reload_cover" &&
                    decDefCoverReload.Reason != "cqb_reload_pullback",
                    $"{decDefCoverReload.Step0} ({decDefCoverReload.Reason})");
            }
            finally
            {
                AiCore.CurrentTheater = savedTheater;
                AiCore.BattleTheaterGeneration = savedGen + 1;
            }

            Console.WriteLine("============================================================");
            Console.WriteLine($"VerifyEmergentEngine: {_passed} passed, {_failed} failed");
            return _failed == 0 ? 0 : 1;
        }
    }
}
"@

$tmpCs  = Join-Path $buildDir "VerifyEmergent_Runner.gen.cs"
$tmpDll = Join-Path $buildDir "VerifyEmergentEngine.dll"
Set-Content -Path $tmpCs -Value $harnessCs -Encoding UTF8

$sdkLine = (& dotnet --list-sdks | Sort-Object -Descending | Select-Object -First 1)
if ($sdkLine -match '^(\S+)\s+\[(.+)\]$') {
    $csc = Join-Path $Matches[2] "$($Matches[1])\Roslyn\bincore\csc.dll"
} else {
    $csc = Join-Path $workspace "tools\roslyn\extracted\tasks\netcore\bincore\csc.dll"
}
$cscRuntimeConfig = Join-Path (Split-Path $csc -Parent) "csc.runtimeconfig.json"

$bepRoot = Join-Path $workspace "tools\bepinex\extracted"
if (-not (Test-Path (Join-Path $bepRoot "dotnet"))) {
    foreach ($cand in @("D:\SteamLibrary\steamapps\common\Easy Red 2", "C:\Program Files (x86)\Steam\steamapps\common\Easy Red 2")) {
        if (Test-Path (Join-Path $cand "dotnet")) { $bepRoot = $cand; break }
    }
}
$dotnetDir = Join-Path $bepRoot "dotnet"

try {
    & dotnet $csc /nologo /target:exe /optimize+ /nostdlib `
        "/r:$dotnetDir\System.Private.CoreLib.dll" `
        "/r:$dotnetDir\System.Runtime.dll" `
        "/r:$dotnetDir\System.Console.dll" `
        "/r:$dotnetDir\System.Collections.dll" `
        "/r:$dotnetDir\netstandard.dll" `
        "/out:$tmpDll" `
        $tmpCs $emergentFile $logicFiles
    if ($LASTEXITCODE -ne 0) { throw "Failed to compile VerifyEmergentEngine.dll" }

    & dotnet exec --runtimeconfig $cscRuntimeConfig $tmpDll
    if ($LASTEXITCODE -ne 0) { throw "VerifyEmergentEngine failed with exit code $LASTEXITCODE" }
}
finally {
    Remove-Item $tmpCs, $tmpDll -Force -ErrorAction SilentlyContinue
}
