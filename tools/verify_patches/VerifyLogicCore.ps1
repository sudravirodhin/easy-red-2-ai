$ErrorActionPreference = "Stop"
$workspace = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$logicDir  = Join-Path $workspace "src\EasyRed2AI\Logic"
$buildDir  = Join-Path $workspace "build"
New-Item -ItemType Directory -Force -Path $buildDir | Out-Null

$logicFiles = Get-ChildItem -Path $logicDir -Filter "*.cs" -Recurse | Select-Object -ExpandProperty FullName
if (-not $logicFiles -or $logicFiles.Count -eq 0) {
    throw "No pure logic source files found under $logicDir"
}

$runnerCs = @"
using System;
using EasyRed2HumanAI.Logic;

internal static class VerifyLogicCoreProgram
{
    private static int _passed;
    private static int _failed;

    private static void Assert(string name, bool cond, string detail = "")
    {
        if (cond)
        {
            _passed++;
            Console.WriteLine("  [PASS] " + name);
        }
        else
        {
            _failed++;
            Console.Error.WriteLine("  [FAIL] " + name + (string.IsNullOrEmpty(detail) ? "" : " -> " + detail));
        }
    }

    public static int Main()
    {
        Console.WriteLine("=== EasyRed2AI Pure Logic Core Contract Suite ===");

        // 1. EvaluateDriverSeatContract
        Assert("1. Explicit isDriver=true wins on any seat index",
            VehicleCrewSeatPolicy.EvaluateDriverSeatContract(true, 2, false));
        Assert("2. Unflagged seat[0] resolves as driver on movable non-auto vehicles",
            VehicleCrewSeatPolicy.EvaluateDriverSeatContract(false, 0, true));
        Assert("3. Unflagged seat[0] stays non-driver on static/auto vehicles",
            !VehicleCrewSeatPolicy.EvaluateDriverSeatContract(false, 0, false));
        Assert("4. Unflagged seat[>0] is never treated as fallback driver",
            !VehicleCrewSeatPolicy.EvaluateDriverSeatContract(false, 1, true) &&
            !VehicleCrewSeatPolicy.EvaluateDriverSeatContract(false, 3, true));

        // 2. EvaluateVehicleSeatPriorityRank
        int rDrv = VehicleCrewSeatPolicy.EvaluateVehicleSeatPriorityRank(true, false, false, false);
        int rMain = VehicleCrewSeatPolicy.EvaluateVehicleSeatPriorityRank(false, true, false, false);
        int rSec = VehicleCrewSeatPolicy.EvaluateVehicleSeatPriorityRank(false, false, true, false);
        int rPeri = VehicleCrewSeatPolicy.EvaluateVehicleSeatPriorityRank(false, false, false, true);
        int rPass = VehicleCrewSeatPolicy.EvaluateVehicleSeatPriorityRank(false, false, false, false);
        int rPrecedence = VehicleCrewSeatPolicy.EvaluateVehicleSeatPriorityRank(true, true, true, true);
        Assert("5. Seat priority strict ordering (Driver=0 < Main=1 < Secondary=2 < Periscope=3 < Passenger=4)",
            rDrv == 0 && rMain == 1 && rSec == 2 && rPeri == 3 && rPass == 4 && rPrecedence == 0,
            $"ranks=({rDrv},{rMain},{rSec},{rPeri},{rPass}) prec={rPrecedence}");

        // 3. EvaluateTransportDismountPriorityScore
        int sl = VehicleCrewSeatPolicy.EvaluateTransportDismountPriorityScore(true, false, false, false, false, false, false, false, false, 0);
        int rad = VehicleCrewSeatPolicy.EvaluateTransportDismountPriorityScore(false, true, false, false, false, false, false, false, false, 0);
        int med = VehicleCrewSeatPolicy.EvaluateTransportDismountPriorityScore(false, false, true, false, false, false, false, false, false, 0);
        int at = VehicleCrewSeatPolicy.EvaluateTransportDismountPriorityScore(false, false, false, true, false, false, false, false, false, 0);
        int flm = VehicleCrewSeatPolicy.EvaluateTransportDismountPriorityScore(false, false, false, false, true, false, false, false, false, 0);
        int mg = VehicleCrewSeatPolicy.EvaluateTransportDismountPriorityScore(false, false, false, false, false, true, false, false, false, 0);
        int sap = VehicleCrewSeatPolicy.EvaluateTransportDismountPriorityScore(false, false, false, false, false, false, true, false, false, 0);
        int mrk = VehicleCrewSeatPolicy.EvaluateTransportDismountPriorityScore(false, false, false, false, false, false, false, true, false, 0);
        int amo = VehicleCrewSeatPolicy.EvaluateTransportDismountPriorityScore(false, false, false, false, false, false, false, false, true, 0);
        int rfl = VehicleCrewSeatPolicy.EvaluateTransportDismountPriorityScore(false, false, false, false, false, false, false, false, false, 0);
        Assert("6. Transport dismount role ordering (SL > Radio > Medic > AT > Flame > MG > Sapper > Marksman > Ammo > Rifleman)",
            sl > rad && rad > med && med > at && at > flm && flm > mg && mg > sap && sap > mrk && mrk > amo && amo > rfl,
            $"scores=({sl},{rad},{med},{at},{flm},{mg},{sap},{mrk},{amo},{rfl})");

        int rflLow = VehicleCrewSeatPolicy.EvaluateTransportDismountPriorityScore(false, false, false, false, false, false, false, false, false, 1);
        int rflNco = VehicleCrewSeatPolicy.EvaluateTransportDismountPriorityScore(false, false, false, false, false, false, false, false, false, 5);
        int rflNeg = VehicleCrewSeatPolicy.EvaluateTransportDismountPriorityScore(false, false, false, false, false, false, false, false, false, -7);
        int rflMax = VehicleCrewSeatPolicy.EvaluateTransportDismountPriorityScore(false, false, false, false, false, false, false, false, false, 999);
        Assert("7. Same-role rank tie-breaker & [0..20] rank clamping",
            rflNco > rflLow && rflNeg == 0 && rflMax == 20 && rad > rflMax,
            $"low={rflLow}, nco={rflNco}, neg={rflNeg}, max={rflMax}");

        // 4. ShouldSwapTransportCrewSeat
        Assert("8. Swaps SL/Radioman out of driver/gunner seat for eligible junior rifleman",
            VehicleCrewSeatPolicy.ShouldSwapTransportCrewSeat(sl, rflLow, false, false, true) &&
            VehicleCrewSeatPolicy.ShouldSwapTransportCrewSeat(rad, rfl, false, false, true));
        Assert("9. Blocks swap when crew seat or passenger seat is human/locked",
            !VehicleCrewSeatPolicy.ShouldSwapTransportCrewSeat(sl, rfl, true, false, true) &&
            !VehicleCrewSeatPolicy.ShouldSwapTransportCrewSeat(sl, rfl, false, true, true));
        Assert("10. Blocks swap when passenger cannot leave vehicle (neverLeaveVehicle/dontLeaveVehicle)",
            !VehicleCrewSeatPolicy.ShouldSwapTransportCrewSeat(sl, rfl, false, false, false));
        Assert("11. Blocks equal or upward priority swaps (no same-score thrashing or AT/MG-over-rifleman swap)",
            !VehicleCrewSeatPolicy.ShouldSwapTransportCrewSeat(rfl, rfl, false, false, true) &&
            !VehicleCrewSeatPolicy.ShouldSwapTransportCrewSeat(rfl, mg, false, false, true) &&
            !VehicleCrewSeatPolicy.ShouldSwapTransportCrewSeat(mg, sl, false, false, true));

        // 5. ArmorFacingAndBailoutPolicy
        Assert("12. ArmorFacing tracks valid tank & rejects non-tank/reversing/unstuck/repair",
            ArmorFacingAndBailoutPolicy.EvaluateTrackedTankHullFacing(true, false, false, false, false, true, true, out int yTol) &&
            yTol == 24 &&
            !ArmorFacingAndBailoutPolicy.EvaluateTrackedTankHullFacing(false, false, false, false, false, true, true, out _) &&
            !ArmorFacingAndBailoutPolicy.EvaluateTrackedTankHullFacing(true, false, true, false, false, true, true, out _));
        Assert("13. Casemate yaw clamp stays within [4, 14] deg and honors ±4° deadband",
            ArmorFacingAndBailoutPolicy.EvaluateCasemateYawLimit(25f) == 14 &&
            ArmorFacingAndBailoutPolicy.EvaluateCasemateYawLimit(10f) == 10 &&
            ArmorFacingAndBailoutPolicy.EvaluateCasemateYawLimit(1f) == 4 &&
            ArmorFacingAndBailoutPolicy.ShouldHoldCasemateHeadingInDeadband(3.9f) &&
            !ArmorFacingAndBailoutPolicy.ShouldHoldCasemateHeadingInDeadband(5.1f));
        Assert("14. Pivot timeout watchdog & exposed flank advance pause",
            !ArmorFacingAndBailoutPolicy.ShouldTimeoutHullPivot(10f, 16.5f) &&
            ArmorFacingAndBailoutPolicy.ShouldTimeoutHullPivot(10f, 17.1f) &&
            ArmorFacingAndBailoutPolicy.ShouldPauseAdvanceToFaceArmorThreat(true, false, true, 42f, 20f, 0f) &&
            !ArmorFacingAndBailoutPolicy.ShouldPauseAdvanceToFaceArmorThreat(true, false, true, 20f, 20f, 0f) &&
            ArmorFacingAndBailoutPolicy.ShouldPauseAdvanceToFaceArmorThreat(true, false, true, 10f, 20f, 22f));
        Assert("15. Pillbox doctrine: keep fighting immobilized tank with gun+ammo or toolbox, bail only when doomed or helpless",
            !ArmorFacingAndBailoutPolicy.ShouldAbandonImmobilizedVehicle(false, true, true, true, false, true) &&
            !ArmorFacingAndBailoutPolicy.ShouldAbandonImmobilizedVehicle(false, false, true, true, false, true) &&
            ArmorFacingAndBailoutPolicy.ShouldAbandonImmobilizedVehicle(true, true, true, true, true, true) &&
            ArmorFacingAndBailoutPolicy.ShouldAbandonImmobilizedVehicle(false, false, true, false, false, true));

        // 6. GrenadeAvoidancePolicy
        float gRookie = GrenadeAvoidancePolicy.EvaluateGrenadeReflexReactionDelay(0f, 4f);
        float gVet = GrenadeAvoidancePolicy.EvaluateGrenadeReflexReactionDelay(1f, 4f);
        float gClose = GrenadeAvoidancePolicy.EvaluateGrenadeReflexReactionDelay(1f, 2f);
        Assert("16. Grenade reaction delay scales smoothly with veterancy & halves inside 2.5m",
            Math.Abs(gRookie - 0.38f) < 0.01f && Math.Abs(gVet - 0.16f) < 0.01f && Math.Abs(gClose - 0.08f) < 0.01f);
        Assert("17. Non-omniscient grenade alert gating (FOV+LOS / <=9.5m clink / <=13m ally shout)",
            GrenadeAvoidancePolicy.EvaluateGrenadePerceivedAlert(true, 18f, false, -1f) &&
            GrenadeAvoidancePolicy.EvaluateGrenadePerceivedAlert(false, 9.0f, true, -1f) &&
            !GrenadeAvoidancePolicy.EvaluateGrenadePerceivedAlert(false, 10.5f, true, -1f) &&
            GrenadeAvoidancePolicy.EvaluateGrenadePerceivedAlert(false, 11f, false, 12.5f) &&
            !GrenadeAvoidancePolicy.EvaluateGrenadePerceivedAlert(false, 11f, false, 15f));
        Assert("18. Blast-LOS gating, kick/prone/cover/flee triage & phosphorus lethality",
            GrenadeAvoidancePolicy.EvaluateGrenadeAvoidanceAction(5f, 6f, 2f, false, false, true, true, false) == GrenadeAvoidanceAction.None &&
            GrenadeAvoidancePolicy.EvaluateGrenadeAvoidanceAction(2f, 6f, 1.5f, true, true, true, true, false) == GrenadeAvoidanceAction.Kick &&
            GrenadeAvoidancePolicy.EvaluateGrenadeAvoidanceAction(5f, 6f, 0.4f, true, false, true, true, false) == GrenadeAvoidanceAction.DiveProne &&
            GrenadeAvoidancePolicy.EvaluateGrenadeAvoidanceAction(5f, 6f, 2.0f, true, false, true, true, false) == GrenadeAvoidanceAction.TakeCover &&
            GrenadeAvoidancePolicy.EvaluateGrenadeAvoidanceAction(10f, 6f, 2.0f, true, false, false, true, true) == GrenadeAvoidanceAction.Flee);
        Assert("19. Cower cancel speed ramp stays within [0.55, 1.0] (never > 1.0x)",
            GrenadeAvoidancePolicy.EvaluateCowerCancelSpeedScale(0f) <= 0.56f &&
            GrenadeAvoidancePolicy.EvaluateCowerCancelSpeedScale(0.175f) > 0.70f &&
            GrenadeAvoidancePolicy.EvaluateCowerCancelSpeedScale(0.175f) < 0.90f &&
            Math.Abs(GrenadeAvoidancePolicy.EvaluateCowerCancelSpeedScale(0.35f) - 1.0f) < 0.001f);

        // 7. AircraftAttackPolicy
        float biplaneAlign = AircraftAttackPolicy.ComputeScaledDiveAlignDistance(260f, true);
        float fighterAlign = AircraftAttackPolicy.ComputeScaledDiveAlignDistance(550f, true);
        Assert("20. Aircraft dive align distance scales for slower biplanes and preserves 1200m for fast fighters",
            biplaneAlign >= 540f && biplaneAlign <= 800f && Math.Abs(fighterAlign - 1200f) < 0.1f);
        Assert("21. Stuck dive-prep commits at 14s when aligned & aborts at 22s",
            !AircraftAttackPolicy.ShouldAbortStuckDivePrep(15f, true, out bool commit) && commit);
        bool abortedAt22 = AircraftAttackPolicy.ShouldAbortStuckDivePrep(22.5f, false, out bool commit22);
        Assert("22. Stuck dive-prep abort threshold (22s) overrides commit",
            abortedAt22 && !commit22);
        float strafeFloor = AircraftAttackPolicy.ComputePullUpSafetyFloor(20f, 15f, false, out float sMin, out float sMax);
        float bombFloor = AircraftAttackPolicy.ComputePullUpSafetyFloor(20f, 15f, true, out float bMin, out float bMax);
        Assert("23. Shallow MG strafe pull-up floor is lower than steep bomb pull-up floor",
            strafeFloor < bombFloor && sMin == 45f && bMin == 65f && sMax == 115f && bMax == 135f);

        // 8. FieldStabilizationPolicy
        Assert("24. Field stabilization allows living injured same-side once within 3.2m & blocks repeat/dead/enemy",
            FieldStabilizationPolicy.CanStabilizeCasualty(true, true, false, true, true, false, 2.5f) &&
            !FieldStabilizationPolicy.CanStabilizeCasualty(true, true, true, true, true, false, 2.5f) &&
            !FieldStabilizationPolicy.CanStabilizeCasualty(true, true, false, false, true, false, 2.5f) &&
            !FieldStabilizationPolicy.CanStabilizeCasualty(true, true, false, true, true, false, 4.5f));
        Assert("25. Casualty-own bandage pouch is consumed before helper bandage",
            FieldStabilizationPolicy.SelectBandageSource(true, true) == BandageSourceKind.CasualtyInventory &&
            FieldStabilizationPolicy.SelectBandageSource(false, true) == BandageSourceKind.HelperInventory &&
            FieldStabilizationPolicy.SelectBandageSource(false, false) == BandageSourceKind.None);
        Assert("26. Bleed-out deadline extends max(currentDeathTime, now) + 45s",
            Math.Abs(FieldStabilizationPolicy.ComputeExtendedBleedOutDeadline(50f, 60f) - 105f) < 0.01f &&
            Math.Abs(FieldStabilizationPolicy.ComputeExtendedBleedOutDeadline(80f, 60f) - 125f) < 0.01f);

        // 9. AntiClipPolicy
        Assert("27. Anti-clip tighter 0.12m lateral / [+0.30, -0.45] vertical thresholds & 1.5s cover/cooldown gate",
            !AntiClipPolicy.ShouldRejectAntiClipPop(0.05f, 0.20f, 0.05f) &&
            AntiClipPolicy.ShouldRejectAntiClipPop(0.15f, 0.0f, 0.0f) &&
            AntiClipPolicy.ShouldRejectAntiClipPop(0.0f, 0.35f, 0.0f) &&
            !AntiClipPolicy.ShouldAllowAntiClipRecovery(10f, 9f, false) &&
            !AntiClipPolicy.ShouldAllowAntiClipRecovery(10f, 0f, true) &&
            AntiClipPolicy.ShouldAllowAntiClipRecovery(10f, 8f, false) &&
            AntiClipPolicy.ScoreAntiClipProbeDirection(0.8f, 1.5f) > AntiClipPolicy.ScoreAntiClipProbeDirection(-0.8f, 1.5f));

        // 10. DeathScreenAndHotkeyPolicy & GrenadeAvoidancePolicy (v1.1.13)
        Assert("28. Lights-Out emergency release never fires on respawn/selectingSquad, only living takeover or >15s stuck",
            !DeathScreenAndHotkeyPolicy.ShouldForceReleaseLightsOut(true, false, 3.5f) &&
            DeathScreenAndHotkeyPolicy.ShouldForceReleaseLightsOut(true, true, 1.0f) &&
            DeathScreenAndHotkeyPolicy.ShouldForceReleaseLightsOut(true, false, 15.5f) &&
            !DeathScreenAndHotkeyPolicy.ShouldForceReleaseLightsOut(false, true, 20.0f));
        Assert("29. Instant DeathPanel holds Lights-Out blackout and waits for RespawnAfter on standalone squad selection",
            !DeathScreenAndHotkeyPolicy.ShouldDismissInstantDeathPanel(true, true, true, true, false) &&
            DeathScreenAndHotkeyPolicy.ShouldDismissInstantDeathPanel(true, false, false, false, true) &&
            !DeathScreenAndHotkeyPolicy.ShouldDismissInstantDeathPanel(false, false, true, false, false) &&
            DeathScreenAndHotkeyPolicy.ShouldDismissInstantDeathPanel(false, false, true, true, false) &&
            DeathScreenAndHotkeyPolicy.ShouldDismissInstantDeathPanel(false, true, false, false, false));
        Assert("30. DeathScreenMaxSeconds skips clamping whenever Lights-Out is installed & enabled (even pre-ShowDeath)",
            !DeathScreenAndHotkeyPolicy.ShouldClampDeathScreenDuration(3.0f, true, false) &&
            !DeathScreenAndHotkeyPolicy.ShouldClampDeathScreenDuration(3.0f, false, true) &&
            !DeathScreenAndHotkeyPolicy.ShouldClampDeathScreenDuration(0f, false, false) &&
            DeathScreenAndHotkeyPolicy.ShouldClampDeathScreenDuration(3.0f, false, false));
        Assert("31. Colliding debug hotkeys require Ctrl while non-colliding/non-debug keys behave normally",
            !DeathScreenAndHotkeyPolicy.ShouldExecuteDebugHotkey(true, true, true, false) &&
            DeathScreenAndHotkeyPolicy.ShouldExecuteDebugHotkey(true, true, true, true) &&
            DeathScreenAndHotkeyPolicy.ShouldExecuteDebugHotkey(true, true, false, false) &&
            !DeathScreenAndHotkeyPolicy.ShouldExecuteDebugHotkey(true, false, false, true) &&
            DeathScreenAndHotkeyPolicy.ShouldExecuteDebugHotkey(false, false, true, false));
        Assert("32. Welcome Field Guide revision check triggers once when saved revision lags current",
            DeathScreenAndHotkeyPolicy.ShouldAutoReopenFieldGuide(0, 2) &&
            DeathScreenAndHotkeyPolicy.ShouldAutoReopenFieldGuide(1, 2) &&
            !DeathScreenAndHotkeyPolicy.ShouldAutoReopenFieldGuide(2, 2));
        Assert("33. Committed grenade escape spot stays locked unless invalidated by bounce/roll or <0.65s short-fuse dive",
            GrenadeAvoidancePolicy.ShouldRetainCommittedEscapeDestination(true, true, 9.0f, 5.0f, false, 1.5f, 4.0f) &&
            !GrenadeAvoidancePolicy.ShouldRetainCommittedEscapeDestination(true, false, 9.0f, 5.0f, false, 1.5f, 4.0f) &&
            !GrenadeAvoidancePolicy.ShouldRetainCommittedEscapeDestination(true, true, 5.0f, 5.0f, false, 1.5f, 4.0f) &&
            !GrenadeAvoidancePolicy.ShouldRetainCommittedEscapeDestination(true, true, 9.0f, 5.0f, false, 0.5f, 3.0f) &&
            GrenadeAvoidancePolicy.ShouldRetainCommittedEscapeDestination(true, true, 9.0f, 5.0f, false, 0.5f, 1.4f));
        Assert("34. Grenade escape drops sprint during >55 deg pivot and inside 1.25m arrival",
            GrenadeAvoidancePolicy.ShouldSprintDuringGrenadeEscape(25f, 4.0f) &&
            !GrenadeAvoidancePolicy.ShouldSprintDuringGrenadeEscape(95f, 4.0f) &&
            !GrenadeAvoidancePolicy.ShouldSprintDuringGrenadeEscape(10f, 1.0f));

        // 8. MissionEntitlementPolicy
        Assert("35. Catalog hides unowned hidden_if_not_owned campaigns while allowing owned or visible campaigns",
            MissionEntitlementPolicy.ShouldIncludeCampaignInCatalog(true, true) &&
            MissionEntitlementPolicy.ShouldIncludeCampaignInCatalog(true, false) &&
            !MissionEntitlementPolicy.ShouldIncludeCampaignInCatalog(false, true) &&
            MissionEntitlementPolicy.ShouldIncludeCampaignInCatalog(false, false));

        Assert("36. EvaluateDlcRequirementOwned allows DLC.None and fails closed on unowned, branch-unavailable, or query exception",
            MissionEntitlementPolicy.EvaluateDlcRequirementOwned(0, false, false, true) &&
            MissionEntitlementPolicy.EvaluateDlcRequirementOwned(2, true, true, false) &&
            !MissionEntitlementPolicy.EvaluateDlcRequirementOwned(2, false, true, false) &&
            !MissionEntitlementPolicy.EvaluateDlcRequirementOwned(999, true, false, false) &&
            !MissionEntitlementPolicy.EvaluateDlcRequirementOwned(2, true, true, true));

        Assert("37. EvaluateBattleEntitlement requires campaign, loaded BattleData, battle/campaign/map DLCs, and zero query exceptions",
            MissionEntitlementPolicy.EvaluateBattleEntitlement(true, true, true, true, true, false) &&
            !MissionEntitlementPolicy.EvaluateBattleEntitlement(false, true, true, true, true, false) &&
            !MissionEntitlementPolicy.EvaluateBattleEntitlement(true, false, true, true, true, false) &&
            !MissionEntitlementPolicy.EvaluateBattleEntitlement(true, true, false, true, true, false) &&
            !MissionEntitlementPolicy.EvaluateBattleEntitlement(true, true, true, false, true, false) &&
            !MissionEntitlementPolicy.EvaluateBattleEntitlement(true, true, true, true, false, false) &&
            !MissionEntitlementPolicy.EvaluateBattleEntitlement(true, true, true, true, true, true));

        Assert("38. CanSelectOrQueueBattle requires both battle ref and owned DLCs",
            MissionEntitlementPolicy.CanSelectOrQueueBattle(true, true) &&
            !MissionEntitlementPolicy.CanSelectOrQueueBattle(false, true) &&
            !MissionEntitlementPolicy.CanSelectOrQueueBattle(true, false));

        Assert("39. CanLaunchSingleOrCampaignFromHere blocks non-owned missions and non-host clients",
            MissionEntitlementPolicy.CanLaunchSingleOrCampaignFromHere(true, true, true) &&
            !MissionEntitlementPolicy.CanLaunchSingleOrCampaignFromHere(true, false, true) &&
            !MissionEntitlementPolicy.CanLaunchSingleOrCampaignFromHere(false, true, true) &&
            !MissionEntitlementPolicy.CanLaunchSingleOrCampaignFromHere(true, true, false));

        Assert("40. ShouldSkipBackgroundPreload skips asset preload on unowned DLC campaigns",
            MissionEntitlementPolicy.ShouldSkipBackgroundPreload(false) &&
            !MissionEntitlementPolicy.ShouldSkipBackgroundPreload(true));

        Assert("41. FormatDlcDisplayName formats Steam DLC labels consistently",
            MissionEntitlementPolicy.FormatDlcDisplayName("ShanghaiNanking") == "Shanghai-Nanking" &&
            MissionEntitlementPolicy.FormatDlcDisplayName("PrivateTestingWIP") == "Private Testing" &&
            MissionEntitlementPolicy.FormatDlcDisplayName("PrivateTesting") == "Private Testing" &&
            MissionEntitlementPolicy.FormatDlcDisplayName("Stalingrad") == "Stalingrad" &&
            MissionEntitlementPolicy.FormatDlcDisplayName("None") == "Required DLC" &&
            MissionEntitlementPolicy.FormatDlcDisplayName("") == "Required DLC");

        // 9. NativeDetourPolicy
        Assert("42. ShouldAutoYieldNativeDetoursForTier yields HeavyOverhaul (2) & UnknownThirdParty (3), preserves Clean (0) & Gameplay (1)",
            !NativeDetourPolicy.ShouldAutoYieldNativeDetoursForTier(0) &&
            !NativeDetourPolicy.ShouldAutoYieldNativeDetoursForTier(1) &&
            NativeDetourPolicy.ShouldAutoYieldNativeDetoursForTier(2) &&
            NativeDetourPolicy.ShouldAutoYieldNativeDetoursForTier(3) &&
            !NativeDetourPolicy.ShouldAutoYieldNativeDetoursForTier(-1));

        Assert("43. ShouldAllowNativeDetours blocks legacy BepInEx unconditionally and honors config/auto-compat yields",
            NativeDetourPolicy.ShouldAllowNativeDetours(true, false, false) &&
            !NativeDetourPolicy.ShouldAllowNativeDetours(false, false, false) &&
            !NativeDetourPolicy.ShouldAllowNativeDetours(true, true, false) &&
            !NativeDetourPolicy.ShouldAllowNativeDetours(true, false, true) &&
            !NativeDetourPolicy.ShouldAllowNativeDetours(true, true, true));

        Assert("44. FormatLoaderVersionLabel strips +commitHash, marks [legacy] when flagged, and handles empty safely",
            NativeDetourPolicy.FormatLoaderVersionLabel("6.0.0-be.791+b782da4ac54", false) == "6.0.0-be.791" &&
            NativeDetourPolicy.FormatLoaderVersionLabel("6.0.0-be.755+abc", true) == "6.0.0-be.755 [legacy]" &&
            NativeDetourPolicy.FormatLoaderVersionLabel("6.0.0-be.755 [legacy]", true) == "6.0.0-be.755 [legacy]" &&
            NativeDetourPolicy.FormatLoaderVersionLabel(null, false) == "unknown" &&
            NativeDetourPolicy.FormatLoaderVersionLabel("   ", true) == "unknown [legacy]");

        Assert("45. FormatNativeDetourStatus formats legacy, compat yield reason, and ON/OFF states cleanly",
            NativeDetourPolicy.FormatNativeDetourStatus(false, true, true, "Legacy BepInEx") == "disabled [Legacy BepInEx]" &&
            NativeDetourPolicy.FormatNativeDetourStatus(false, true, true, " ") == "disabled [legacy]" &&
            NativeDetourPolicy.FormatNativeDetourStatus(false, true, false, "ACM") == "auto-yielded [ACM]" &&
            NativeDetourPolicy.FormatNativeDetourStatus(false, true, false, " ") == "auto-yielded" &&
            NativeDetourPolicy.FormatNativeDetourStatus(true, false, false, null) == "ON" &&
            NativeDetourPolicy.FormatNativeDetourStatus(false, false, false, null) == "OFF");

        Assert("46. FormatCompactOwnerList keeps 1-2 owners intact and compacts 3+ owners cleanly",
            NativeDetourPolicy.FormatCompactOwnerList(null) == string.Empty &&
            NativeDetourPolicy.FormatCompactOwnerList("   ") == string.Empty &&
            NativeDetourPolicy.FormatCompactOwnerList("ACM") == "ACM" &&
            NativeDetourPolicy.FormatCompactOwnerList("ACM + ER-V") == "ACM + ER-V" &&
            NativeDetourPolicy.FormatCompactOwnerList("ER2 Enhanced AI + ER2 Vehicle Realism + magfix + FSR3") == "ER2 Enhanced AI + ER2 Vehicle Realism (+2 more)" &&
            NativeDetourPolicy.FormatCompactOwnerList("A + B + C", 1) == "A (+2 more)");

        Console.WriteLine($"VerifyLogicCore: {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }
}
"@

$tmpCs  = Join-Path $buildDir "VerifyLogicCore_Runner.gen.cs"
$tmpDll = Join-Path $buildDir "VerifyLogicCore.dll"
Set-Content -Path $tmpCs -Value $runnerCs -Encoding UTF8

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
    $cscArgs = @(
        $csc,
        "/nologo",
        "/target:exe",
        "/optimize+",
        "/nostdlib",
        "/r:$dotnetDir\System.Private.CoreLib.dll",
        "/r:$dotnetDir\System.Runtime.dll",
        "/r:$dotnetDir\System.Console.dll",
        "/r:$dotnetDir\System.Collections.dll",
        "/r:$dotnetDir\netstandard.dll",
        "/out:$tmpDll",
        $tmpCs
    ) + $logicFiles

    & dotnet $cscArgs
    if ($LASTEXITCODE -ne 0) { throw "Failed to compile VerifyLogicCore.dll" }

    & dotnet exec --runtimeconfig $cscRuntimeConfig $tmpDll
    if ($LASTEXITCODE -ne 0) { throw "VerifyLogicCore failed with exit code $LASTEXITCODE" }
}
finally {
    Remove-Item $tmpCs, $tmpDll -Force -ErrorAction SilentlyContinue
}
