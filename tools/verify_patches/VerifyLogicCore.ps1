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
        Assert("17. Non-omniscient grenade alert gating (FOV+LOS / <=11.5m clink / <=16m ally shout)",
            GrenadeAvoidancePolicy.EvaluateGrenadePerceivedAlert(true, 18f, false, -1f) &&
            GrenadeAvoidancePolicy.EvaluateGrenadePerceivedAlert(false, 11.0f, true, -1f) &&
            !GrenadeAvoidancePolicy.EvaluateGrenadePerceivedAlert(false, 12.5f, true, -1f) &&
            GrenadeAvoidancePolicy.EvaluateGrenadePerceivedAlert(false, 14f, false, 15.5f) &&
            !GrenadeAvoidancePolicy.EvaluateGrenadePerceivedAlert(false, 14f, false, 17.5f));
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
        Assert("33. Committed grenade escape spot stays locked outside 0.95x blast (or solid cover) unless <0.50s short-fuse dive",
            GrenadeAvoidancePolicy.ShouldRetainCommittedEscapeDestination(true, true, 10.0f, 5.0f, false, 1.5f, 4.0f) &&
            !GrenadeAvoidancePolicy.ShouldRetainCommittedEscapeDestination(true, false, 10.0f, 5.0f, false, 1.5f, 4.0f) &&
            !GrenadeAvoidancePolicy.ShouldRetainCommittedEscapeDestination(true, true, 7.5f, 5.0f, false, 1.5f, 4.0f) &&
            GrenadeAvoidancePolicy.ShouldRetainCommittedEscapeDestination(true, true, 7.5f, 5.0f, false, 1.5f, 4.0f, destShieldedFromBlast: true) &&
            !GrenadeAvoidancePolicy.ShouldRetainCommittedEscapeDestination(true, true, 10.0f, 5.0f, false, 0.4f, 3.0f) &&
            GrenadeAvoidancePolicy.ShouldRetainCommittedEscapeDestination(true, true, 10.0f, 5.0f, false, 0.4f, 1.4f));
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

        // 10. SurrenderPolicy (Faction Normalization, Theater Matrix, Dynamic & Sector-Overrun Last Stand)
        Assert("47. NormalizeSurrenderFaction maps sub-factions cleanly and handles null/unknown",
            SurrenderPolicy.NormalizeSurrenderFaction("Japan_IJA") == "Japan" &&
            SurrenderPolicy.NormalizeSurrenderFaction("Germany_Wehrmacht") == "Germany" &&
            SurrenderPolicy.NormalizeSurrenderFaction("Ussr_Guards") == "Ussr" &&
            SurrenderPolicy.NormalizeSurrenderFaction("UnitedStates_USMC") == "UnitedStates" &&
            SurrenderPolicy.NormalizeSurrenderFaction("USA_Airborne") == "UnitedStates" &&
            SurrenderPolicy.NormalizeSurrenderFaction("UK_Para") == "England" &&
            SurrenderPolicy.NormalizeSurrenderFaction("China_NRA") == "China" &&
            SurrenderPolicy.NormalizeSurrenderFaction("Italy_Folgore") == "Italy" &&
            SurrenderPolicy.NormalizeSurrenderFaction(null) == string.Empty &&
            SurrenderPolicy.NormalizeSurrenderFaction("CustomModFaction") == "CustomModFaction");

        Assert("48. ClassifySurrenderMatchup resolves Honor/Fanatic, Eastern Front, Sino-Japanese, and Standard Western",
            SurrenderPolicy.ClassifySurrenderMatchup("Japan_IJA", "UnitedStates_USMC") == SurrenderMatchupTier.FanaticHomelandOrHonor &&
            SurrenderPolicy.ClassifySurrenderMatchup("Japan", "China") == SurrenderMatchupTier.FanaticHomelandOrHonor &&
            SurrenderPolicy.ClassifySurrenderMatchup("Japan", "Ussr") == SurrenderMatchupTier.FanaticHomelandOrHonor &&
            SurrenderPolicy.ClassifySurrenderMatchup("Gurkha", "Germany") == SurrenderMatchupTier.FanaticHomelandOrHonor &&
            SurrenderPolicy.ClassifySurrenderMatchup("Finland", "Ussr") == SurrenderMatchupTier.FanaticHomelandOrHonor &&
            SurrenderPolicy.ClassifySurrenderMatchup("Germany_Wehrmacht", "Ussr_Guards") == SurrenderMatchupTier.EasternFront &&
            SurrenderPolicy.ClassifySurrenderMatchup("Hungary", "Ussr") == SurrenderMatchupTier.EasternFront &&
            SurrenderPolicy.ClassifySurrenderMatchup("Ussr", "Germany") == SurrenderMatchupTier.EasternFront &&
            SurrenderPolicy.ClassifySurrenderMatchup("Ussr", "Romania") == SurrenderMatchupTier.EasternFront &&
            SurrenderPolicy.ClassifySurrenderMatchup("China", "Japan") == SurrenderMatchupTier.SinoJapanese &&
            SurrenderPolicy.ClassifySurrenderMatchup("China", "Manchukuo") == SurrenderMatchupTier.SinoJapanese &&
            SurrenderPolicy.ClassifySurrenderMatchup("Germany", "UnitedStates") == SurrenderMatchupTier.Standard &&
            SurrenderPolicy.ClassifySurrenderMatchup("Italy", "England") == SurrenderMatchupTier.Standard &&
            SurrenderPolicy.ClassifySurrenderMatchup("France", "Germany") == SurrenderMatchupTier.Standard);

        float efHealthy = SurrenderPolicy.ComputeMatchupSurrenderSuppDelta("Germany", "Ussr", false, false, false);
        float efDry = SurrenderPolicy.ComputeMatchupSurrenderSuppDelta("Germany", "Ussr", false, true, false);
        float efKesselDry = SurrenderPolicy.ComputeMatchupSurrenderSuppDelta("Germany", "Ussr", false, true, true);
        float wfDelta = SurrenderPolicy.ComputeMatchupSurrenderSuppDelta("Germany", "UnitedStates", false, false, false);
        float jpnDelta = SurrenderPolicy.ComputeMatchupSurrenderSuppDelta("Japan", "UnitedStates", false, false, false);
        Assert("49. ComputeMatchupSurrenderSuppDelta scales Eastern Front > Kessel dry > Western baseline and Japan highest",
            efHealthy == 22.0f && efDry == 14.0f && efKesselDry == 6.0f && wfDelta == 0.0f && jpnDelta == 26.0f,
            $"efH={efHealthy}, efD={efDry}, efK={efKesselDry}, wf={wfDelta}, jpn={jpnDelta}");

        Assert("50. ShouldAllowDynamicJapanSurrender blocks healthy/armed Japan and allows rare bleeding+dry roll only",
            !SurrenderPolicy.ShouldAllowDynamicJapanSurrender("Japan_IJA", false, false, 0.01f) &&
            !SurrenderPolicy.ShouldAllowDynamicJapanSurrender("Japan_IJA", true, false, 0.01f) &&
            !SurrenderPolicy.ShouldAllowDynamicJapanSurrender("Japan_IJA", false, true, 0.01f) &&
            !SurrenderPolicy.ShouldAllowDynamicJapanSurrender("Japan_IJA", true, true, 0.20f) &&
            SurrenderPolicy.ShouldAllowDynamicJapanSurrender("Japan_IJA", true, true, 0.05f) &&
            SurrenderPolicy.ShouldAllowDynamicJapanSurrender("Germany", false, false, 0.99f));

        float pWest = SurrenderPolicy.ComputeSectorOverrunSurrenderProbability("Germany", "UnitedStates", false, false, false, 0.5f, false);
        float pIta = SurrenderPolicy.ComputeSectorOverrunSurrenderProbability("Italy", "England", false, false, false, 0.2f, false);
        float pEfHealthy = SurrenderPolicy.ComputeSectorOverrunSurrenderProbability("Germany", "Ussr", false, false, false, 0.2f, false);
        float pEfKesselBleedDry = SurrenderPolicy.ComputeSectorOverrunSurrenderProbability("Germany", "Ussr", true, true, false, 0.2f, true);
        float pJpnHealthy = SurrenderPolicy.ComputeSectorOverrunSurrenderProbability("Japan", "UnitedStates", false, false, false, 0.2f, false);
        Assert("51. Sector-overrun probabilities preserve Western vanilla (1.0), Eastern Front monotonic Kessel rise, and rare Japan",
            pWest == 1.0f && pIta == 1.0f && pEfHealthy < pEfKesselBleedDry && pEfHealthy < 0.35f && pEfKesselBleedDry > 0.75f && pJpnHealthy <= 0.05f,
            $"west={pWest}, ita={pIta}, efH={pEfHealthy:F2}, efKD={pEfKesselBleedDry:F2}, jpn={pJpnHealthy:F2}");

        Assert("52. EvaluateSectorOverrunSurrender enforces Western vanilla, pre-1945 Gyokusai vs Kuribayashi hold, and Eastern hold",
            SurrenderPolicy.EvaluateSectorOverrunSurrender("Germany", "UnitedStates", false, false, true, false, 0.4f, false, false, 20f, 0.99f, false) == SectorOverrunSurrenderDecision.AllowSurrender &&
            SurrenderPolicy.EvaluateSectorOverrunSurrender("Japan", "UnitedStates", false, false, true, false, 0.4f, true, false, 18f, 0.50f, false) == SectorOverrunSurrenderDecision.LastStandCountercharge &&
            SurrenderPolicy.EvaluateSectorOverrunSurrender("Japan", "UnitedStates", false, false, true, false, 0.4f, true, false, 18f, 0.02f, false) == SectorOverrunSurrenderDecision.AllowSurrender &&
            SurrenderPolicy.EvaluateSectorOverrunSurrender("Japan", "UnitedStates", false, false, true, false, 0.4f, false, false, 18f, 0.50f, false) == SectorOverrunSurrenderDecision.LastStandHoldAndFight &&
            SurrenderPolicy.EvaluateSectorOverrunSurrender("Japan", "UnitedStates", false, false, true, false, 0.4f, true, false, 50f, 0.50f, false) == SectorOverrunSurrenderDecision.LastStandHoldAndFight &&
            SurrenderPolicy.EvaluateSectorOverrunSurrender("Germany", "Ussr", false, false, true, false, 0.2f, false, false, 35f, 0.50f, false) == SectorOverrunSurrenderDecision.LastStandHoldAndFight);

        Assert("53. Sector-overrun spawn-cap safeguards allow surrender when already used, disarmed, or > 75m from enemies",
            SurrenderPolicy.EvaluateSectorOverrunSurrender("Japan", "UnitedStates", false, false, true, false, 0.4f, true, false, 18f, 0.50f, true) == SectorOverrunSurrenderDecision.AllowSurrender &&
            SurrenderPolicy.EvaluateSectorOverrunSurrender("Japan", "UnitedStates", false, true, false, false, 0.4f, true, false, 18f, 0.50f, false) == SectorOverrunSurrenderDecision.AllowSurrender &&
            SurrenderPolicy.EvaluateSectorOverrunSurrender("Japan", "UnitedStates", false, false, true, false, 0.4f, true, false, 120f, 0.50f, false) == SectorOverrunSurrenderDecision.AllowSurrender &&
            SurrenderPolicy.EvaluateSectorOverrunSurrender("Japan", "UnitedStates", false, false, true, false, 0.4f, true, false, -1f, 0.50f, false) == SectorOverrunSurrenderDecision.AllowSurrender);

        Assert("54. ShouldExpireSectorLastStand keeps active firefight alive and expires cleanly when stranded",
            !SurrenderPolicy.ShouldExpireSectorLastStand(20f, 30f, 60f, false) &&
            !SurrenderPolicy.ShouldExpireSectorLastStand(35f, 30f, 60f, true) &&
            !SurrenderPolicy.ShouldExpireSectorLastStand(35f, 30f, 30f, false) &&
            SurrenderPolicy.ShouldExpireSectorLastStand(31f, 30f, 55f, false) &&
            SurrenderPolicy.ShouldExpireSectorLastStand(31f, 30f, -1f, false) &&
            SurrenderPolicy.ShouldExpireSectorLastStand(61f, 30f, 20f, false));

        Assert("54b. ComputePostUnSurrenderNextCheckTime applies 20s shell-shock grace and preserves longer existing cooldowns",
            SurrenderPolicy.PostUnSurrenderShellShockGraceSeconds == 20.0f &&
            SurrenderPolicy.ComputePostUnSurrenderNextCheckTime(100.0f, 0.0f) == 120.0f &&
            SurrenderPolicy.ComputePostUnSurrenderNextCheckTime(100.0f, 105.0f) == 120.0f &&
            SurrenderPolicy.ComputePostUnSurrenderNextCheckTime(100.0f, 145.0f) == 145.0f);

        // --- Stage 2 Extracted Policies (#55-#80) ---

        Assert("55. DeathScreenAndHotkeyPolicy suppresses Lights-Out Hide on transient dead null SetPlayer & checks Guide revision",
            DeathScreenAndHotkeyPolicy.ShouldSuppressLightsOutHideOnSetPlayer(false, false, false) &&
            !DeathScreenAndHotkeyPolicy.ShouldSuppressLightsOutHideOnSetPlayer(true, false, false) &&
            !DeathScreenAndHotkeyPolicy.ShouldSuppressLightsOutHideOnSetPlayer(false, true, false) &&
            !DeathScreenAndHotkeyPolicy.ShouldSuppressLightsOutHideOnSetPlayer(false, false, true) &&
            DeathScreenAndHotkeyPolicy.ShouldAutoReopenFieldGuide(4, 5) &&
            !DeathScreenAndHotkeyPolicy.ShouldAutoReopenFieldGuide(5, 5));

        Assert("56. DeathScreenAndHotkeyPolicy releases instant-alpha DeathPanel hold on Lights-Out end or respawn transition",
            !DeathScreenAndHotkeyPolicy.ShouldDismissDeathPanelForLightsOutEnd(true, false, 1.0f, false, false, false) &&
            DeathScreenAndHotkeyPolicy.ShouldDismissDeathPanelForLightsOutEnd(true, false, 2.8f, false, false, false) &&
            DeathScreenAndHotkeyPolicy.ShouldDismissDeathPanelForLightsOutEnd(true, false, 0.5f, true, false, false) &&
            !DeathScreenAndHotkeyPolicy.ShouldDismissDeathPanelForLightsOutEnd(true, true, 5.0f, true, false, false));

        {
            bool hasFlank = ArmorFacingAndBailoutPolicy.ComputeBroadsideFlankHeading(0f, 1f, 1f, 0f, out float flankX, out float flankZ);
            bool zeroThreat = ArmorFacingAndBailoutPolicy.ComputeBroadsideFlankHeading(0f, 0f, 1f, 0f, out _, out _);
            Assert("57. ArmorFacingAndBailoutPolicy ComputeBroadsideFlankHeading picks nearest perpendicular heading",
                hasFlank && !zeroThreat && LogicMath.Abs(flankX - 1f) < 1e-4f && LogicMath.Abs(flankZ) < 1e-4f);
        }

        {
            bool holdBroadside = ArmorFacingAndBailoutPolicy.EvaluateBroadsideFlankHullFacing(true, false, false, false, false, true, true, out int yaw28);
            bool revRelease = ArmorFacingAndBailoutPolicy.EvaluateBroadsideFlankHullFacing(true, false, true, false, false, true, true, out int yaw90);
            Assert("58. ArmorFacingAndBailoutPolicy EvaluateBroadsideFlankHullFacing holds 28 deg flank & releases on reverse",
                holdBroadside && yaw28 == 28 && !revRelease && yaw90 == 90);
        }

        Assert("59. CommandAndHqPolicy evaluates pinned alerts and radio-gated HQ map link modes",
            CommandAndHqPolicy.EvaluateSquadPinnedAlert(55f, 0.8f, true, false) &&
            !CommandAndHqPolicy.EvaluateSquadPinnedAlert(20f, 0.4f, false, false) &&
            CommandAndHqPolicy.EvaluatePlayerHqMapLinkMode(true, false, false, true, false, false) == PlayerHqMapLinkMode.Spectator &&
            CommandAndHqPolicy.EvaluatePlayerHqMapLinkMode(true, true, false, true, false, false) == PlayerHqMapLinkMode.Linked &&
            CommandAndHqPolicy.EvaluatePlayerHqMapLinkMode(true, true, true, false, false, false) == PlayerHqMapLinkMode.RunnerNet &&
            CommandAndHqPolicy.EvaluatePlayerHqMapLinkMode(true, true, false, false, false, true) == PlayerHqMapLinkMode.Relayed &&
            CommandAndHqPolicy.EvaluatePlayerHqMapLinkMode(true, true, false, false, false, false) == PlayerHqMapLinkMode.NoSignal);

        Assert("60. CommandAndHqPolicy gates HQ squad snapshot inclusion & anchors squad header Y",
            CommandAndHqPolicy.ShouldIncludeSquadInHqMapSnapshot(true, false, false, true) &&
            !CommandAndHqPolicy.ShouldIncludeSquadInHqMapSnapshot(true, false, false, false) &&
            CommandAndHqPolicy.ShouldIncludeSquadInHqMapSnapshot(true, false, true, false) &&
            LogicMath.Abs(CommandAndHqPolicy.ComputeSquadHeaderAnchoredY(2, 24f, 10f, true, 100f) - 124f) < 1e-3f);

        Assert("61. CommandAndHqPolicy filters Instant Action vanilla battles and avoids active candidate wrap",
            CommandAndHqPolicy.IsEligibleInstantActionCampaign(true, true, "normandy_1944", "Normandy") &&
            !CommandAndHqPolicy.IsEligibleInstantActionCampaign(false, true, "mod_1", "Mod Campaign") &&
            !CommandAndHqPolicy.IsEligibleInstantActionCampaign(true, true, "aberdeen_training", "Aberdeen Training") &&
            CommandAndHqPolicy.IsEligibleInstantActionBattle("OmahaBeach", true) &&
            !CommandAndHqPolicy.IsEligibleInstantActionBattle("VirtualTraining_01", true) &&
            CommandAndHqPolicy.SelectInstantActionCandidate(3, 1, 1) != 1);

        Assert("62. CommandAndHqPolicy detects barrage advance intersection and splash retention",
            CommandAndHqPolicy.ShouldRetainFriendlyBarrageZone(55f, 50f, false, 8.0f) &&
            !CommandAndHqPolicy.ShouldRetainFriendlyBarrageZone(59f, 50f, false, 8.0f) &&
            CommandAndHqPolicy.DoesAdvanceSegmentIntersectBarrage(0f, 0f, 0f, 0f, 100f, 15f, 0f, 40f, 52f, 65f) &&
            !CommandAndHqPolicy.DoesAdvanceSegmentIntersectBarrage(0f, 0f, 0f, 0f, -60f, 0f, 0f, 80f, 52f, 65f));

        {
            var fPts = new[] { new PointXZ(-40f, -100f), new PointXZ(40f, -100f) };
            var ePts = new[] { new PointXZ(0f, 100f) };
            float x0 = 50f, y0 = 200f, x1 = 550f, y1 = 200f;
            bool seamOk = CommandAndHqPolicy.TryComputeFrontLineSeam(fPts, 2, ePts, 1, out _, out _, out _, out _, out _, out float fdz);
            bool clipOk = CommandAndHqPolicy.ClipSegmentToRect(ref x0, ref y0, ref x1, ref y1, 100f, 50f, 500f, 350f);
            Assert("63. CommandAndHqPolicy computes frontline seam & Cohen-Sutherland rect clip",
                seamOk && LogicMath.Abs(fdz - 1f) < 0.08f && clipOk && LogicMath.Abs(x0 - 100f) < 1e-3f && LogicMath.Abs(x1 - 500f) < 1e-3f);
        }

        {
            var snap = new HqMapNetSnapshot
            {
                HasData = true,
                SideIdx = 1,
                ActiveLeverCode = 2,
                SquadCount = 1,
                Squads = new[] { new HqMapNetSquadEntry { Callsign = "Alpha,1|A", Role = HqMapNetRoleCode.Building, X = 123.4f, Z = -456.6f, TargetX = 210f, TargetZ = -300f } }
            };
            string wire = CommandAndHqPolicy.SerializeHqSnapshotPayload(in snap);
            bool parsedOk = CommandAndHqPolicy.TryParseHqSnapshotPayload(wire, out var parsed);
            string status = CommandAndHqPolicy.FormatArtilleryStatusLine(1, 1, false, true, false, out _, out float gCol, out _, out _);
            Assert("64. CommandAndHqPolicy formats artillery HQ status, callsigns & round-trips network payload",
                CommandAndHqPolicy.CleanHqCallsign("Alpha Squad") == "Alpha" &&
                CommandAndHqPolicy.CleanHqCallsign(null) == "SQ" &&
                status.Contains("READY") && gCol > 0.9f &&
                parsedOk && parsed.SideIdx == 1 && parsed.ActiveLeverCode == 2 && parsed.Squads[0].Callsign == "Alpha 1 A");
        }

        Assert("65. VisionAcousticsPolicy EvaluateHumanSquintHalfFov narrows monotonically from close omni to long range",
            LogicMath.Abs(VisionAcousticsPolicy.EvaluateHumanSquintHalfFov(6f, 10f, 65f, 70f, 35f) - 180f) < 1e-3f &&
            VisionAcousticsPolicy.EvaluateHumanSquintHalfFov(22f, 10f, 65f, 70f, 35f) > VisionAcousticsPolicy.EvaluateHumanSquintHalfFov(90f, 10f, 65f, 70f, 35f) &&
            VisionAcousticsPolicy.EvaluateHumanSquintHalfFov(90f, 10f, 65f, 70f, 35f) > VisionAcousticsPolicy.EvaluateHumanSquintHalfFov(220f, 10f, 65f, 70f, 35f));

        {
            VisionAcousticsPolicy.EvaluateDisguiseStateStep(true, true, false, false, 10f, -1f, false, out bool blown1, out _, out _);
            VisionAcousticsPolicy.EvaluateDisguiseStateStep(true, false, false, false, 100f, 79f, true, out bool blown2, out _, out _);
            Assert("66. VisionAcousticsPolicy blows disguise on harm and restores cover after 20s unseen",
                blown1 && !blown2);
        }

        {
            float rStand = VisionAcousticsPolicy.ComputeEffectiveSoldierSightRange(InfantryPose.Standing, false, true, 165f, 110f, 55f, 1.0f, 0f, 1.0f, 5f, 0f, 1f, 1f);
            float rNightProne = VisionAcousticsPolicy.ComputeEffectiveSoldierSightRange(InfantryPose.Prone, false, true, 165f, 110f, 55f, 1.0f, 1.0f, 0.4f, 5f, 0f, 1f, 1f);
            Assert("67. VisionAcousticsPolicy scales footsteps and sight range cleanly across pose & night",
                VisionAcousticsPolicy.ComputeFootstepAudibleRadius(InfantryPose.Prone, true) == 0f &&
                VisionAcousticsPolicy.ComputeFootstepAudibleRadius(InfantryPose.Standing, true) > VisionAcousticsPolicy.ComputeFootstepAudibleRadius(InfantryPose.Crouch, true) &&
                rStand > rNightProne * 2f);
        }

        Assert("68. VisionAcousticsPolicy reduces blast suppression behind solid cover and gates proximity wake on crouch stealth",
            VisionAcousticsPolicy.ComputeBlastSuppressionAmount(40, 1.5f, 6f, true) == 40 &&
            VisionAcousticsPolicy.ComputeBlastSuppressionAmount(40, 4.5f, 6f, true) < VisionAcousticsPolicy.ComputeBlastSuppressionAmount(40, 4.5f, 6f, false) &&
            VisionAcousticsPolicy.ShouldTriggerCloseProximityWake(0f, 0f, 0f, 0f, 1f, 0f, 0f, 20f, InfantryPose.Prone, false) &&
            !VisionAcousticsPolicy.ShouldTriggerCloseProximityWake(0f, 0f, 0f, 0f, 1f, 0f, 0f, -5f, InfantryPose.Crouch, false));

        {
            CoverAndStancePolicy.CoverReservations.Clear();
            IntPtr b1 = new IntPtr(101), b2 = new IntPtr(102), c1 = new IntPtr(1001), c2 = new IntPtr(1002);
            CoverAndStancePolicy.CoverReservations.Register(b1, c1, 10f, 0f, 10f, "US", true, 100f);
            CoverAndStancePolicy.CoverReservations.Register(b2, c2, 20f, 0f, 10f, "US", true, 100f);
            CoverAndStancePolicy.CoverReservations.EvaluateSpot(c2, 10.7f, 0f, 10f, "US", b2, 101f, (x, y) => x == y, out _, out bool hard, out _);
            CoverAndStancePolicy.CoverReservations.ReleaseForSoldier(b1);
            bool b1Free = !CoverAndStancePolicy.CoverReservations.IsReservedByOther(c1, b2, 102f);
            bool b2Kept = CoverAndStancePolicy.CoverReservations.IsReservedByOther(c2, b1, 102f);
            CoverAndStancePolicy.CoverReservations.Clear();
            Assert("69. CoverAndStancePolicy CoverReservationStore tracks exclusivity, hard spacing & swap-with-last release",
                hard && b1Free && b2Kept && CoverAndStancePolicy.CoverReservations.Count == 0);
        }

        {
            CoverAndStancePolicy.SmokeThrows.Clear();
            CoverAndStancePolicy.SmokeThrows.RecordThrow(50f, 0f, 50f, 0, 100f);
            bool deduped = CoverAndStancePolicy.SmokeThrows.HasPendingSmokeNear(54f, 0f, 52f, 0, 105f);
            bool diffSide = !CoverAndStancePolicy.SmokeThrows.HasPendingSmokeNear(54f, 0f, 52f, 1, 105f);
            bool expired = !CoverAndStancePolicy.SmokeThrows.HasPendingSmokeNear(54f, 0f, 52f, 0, 125f);
            CoverAndStancePolicy.SmokeThrows.Clear();
            Assert("70. CoverAndStancePolicy SmokeThrowDedupeRing dedupes same-side active smoke and exposes pose barrel heights",
                deduped && diffSide && expired &&
                CoverAndStancePolicy.GetBarrelHeightForPose(InfantryPose.Standing) > CoverAndStancePolicy.GetBarrelHeightForPose(InfantryPose.Crouch) &&
                CoverAndStancePolicy.GetBarrelHeightForPose(InfantryPose.Crouch) > CoverAndStancePolicy.GetBarrelHeightForPose(InfantryPose.Prone));
        }

        Assert("71. CoverAndStancePolicy handles stealth crouch, pose-lock bypass & theater medic targeting rules",
            CoverAndStancePolicy.EvaluateTacticalStealthCrouch(false, true, false, false, false, false, false, false) &&
            CoverAndStancePolicy.ShouldBypassPoseLockForTransition(false, false, InfantryPose.Prone, InfantryPose.Standing, true, 0f, false) &&
            !CoverAndStancePolicy.DoesFactionTargetUnarmedMedics("UnitedStates_allies", BattleAtmosphereArchetype.None) &&
            CoverAndStancePolicy.DoesFactionTargetUnarmedMedics("Japan_axis", BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai));

        Assert("72. CoverAndStancePolicy EvaluateProneSafetyVsWin drops prone under shelling at standoff & refuses in close CQB",
            CoverAndStancePolicy.EvaluateProneSafetyVsWin(false, false, true, true, 65f, 70f, 0.7f, 0.7f, true, true, false, false, 0.7f, 0.3f, 0.2f, 0.3f, false, false) &&
            !CoverAndStancePolicy.EvaluateProneSafetyVsWin(false, false, true, true, 9f, 70f, 0.7f, 0.7f, true, true, false, false, 0.7f, 0.3f, 0.2f, 0.3f, false, false));

        Assert("73. CombatAndSupportPolicy EvaluateSituationalBayonetState mounts for CQB/charge, stows mod-mounted when calm & preserves pre-mounted",
            CombatAndSupportPolicy.EvaluateSituationalBayonetState(true, true, 30f, false, false, false, false, 10f, 0f) == SituationalBayonetAction.Mount &&
            CombatAndSupportPolicy.EvaluateSituationalBayonetState(false, true, 10f, false, false, false, false, 10f, 0f) == SituationalBayonetAction.Mount &&
            CombatAndSupportPolicy.EvaluateSituationalBayonetState(false, true, 35f, false, false, false, true, 20f, 15f) == SituationalBayonetAction.Stow &&
            CombatAndSupportPolicy.EvaluateSituationalBayonetState(false, true, 35f, false, false, false, true, 12f, 15f) == SituationalBayonetAction.None &&
            CombatAndSupportPolicy.EvaluateSituationalBayonetState(false, true, 35f, false, false, false, true, 20f, 15f, mountedByMod: false) == SituationalBayonetAction.None &&
            CombatAndSupportPolicy.EvaluateSituationalBayonetState(false, false, 0f, false, false, false, true, 20f, 15f, mountedByMod: false) == SituationalBayonetAction.None);

        Assert("74. CombatAndSupportPolicy EvaluateKneeMortarFollowUpSafety enforces self and friendly danger zones",
            CombatAndSupportPolicy.EvaluateKneeMortarFollowUpSafety(20f, 40f) == KneeMortarFireSafety.TooCloseSelf &&
            CombatAndSupportPolicy.EvaluateKneeMortarFollowUpSafety(35f, 12f) == KneeMortarFireSafety.TooCloseFriendly &&
            CombatAndSupportPolicy.EvaluateKneeMortarFollowUpSafety(45f, 25f) == KneeMortarFireSafety.Safe);

        Assert("75. CombatAndSupportPolicy protects human players around grenades, clamps clip reload & shifts A* around water",
            !CombatAndSupportPolicy.EvaluateGrenadeFriendlyClearance(0f, 0f, 0f, 0f, 0f, 25f, 25f, 13.5f, 0f, 25f, true, false, 11.5f, 15.0f) &&
            CombatAndSupportPolicy.EvaluateGrenadeFriendlyClearance(0f, 0f, 0f, 0f, 0f, 25f, 25f, 20f, 0f, 10f, false, false, 11.5f, 15.0f) &&
            CombatAndSupportPolicy.ClampOverrideReloadAmmo(10, 10, 5) == 5 &&
            CombatAndSupportPolicy.ShouldYieldBoundToAStarDetour(true, 10f));

        {
            bool overPenHeavy = CombatAndSupportPolicy.TryComputeHumanOverPenetration(850f, 650, 12.7f, 24, true, false, false, 0.35f, out float exitSpd, out _);
            bool noPenPistol = CombatAndSupportPolicy.TryComputeHumanOverPenetration(350f, 115, 9.0f, 1, false, false, false, 0.30f, out _, out _);
            Assert("76. CombatAndSupportPolicy shifts exposed squads from repeated shelling & filters heavy over-penetration",
                CombatAndSupportPolicy.ShouldDefendingSquadShiftFromShelling(true, false, 2, true) &&
                !CombatAndSupportPolicy.ShouldDefendingSquadShiftFromShelling(true, true, 3, true) &&
                overPenHeavy && exitSpd > 180f && !noPenPistol);
        }

        {
            var closeInfSwap = VehicleAndTurretPolicy.DecideAtWeaponSelection(true, true, 70f, true, true, 120f, -1, 0f, 2, 100f, true, 10f);
            var pullAt = VehicleAndTurretPolicy.DecideAtWeaponSelection(true, true, 45f, false, true, 150f, 1, 90f, -1, 0f);
            Assert("77. VehicleAndTurretPolicy DecideAtWeaponSelection swaps off AT for close infantry and pulls stowed AT vs armor",
                closeInfSwap.Action == AtWeaponSwitchAction.SwitchToSlotAndFinalize && closeInfSwap.TargetSlot == 2 &&
                pullAt.Action == AtWeaponSwitchAction.SwitchToSlotAndFinalize && pullAt.TargetSlot == 1);
        }

        Assert("78. VehicleAndTurretPolicy enforces nation escort & catchup tank speed doctrine caps",
            VehicleAndTurretPolicy.ComputeInfantryEscortTankSpeedCapKmh(2, true, EscortDoctrineKind.Standard) > 6.5f &&
            VehicleAndTurretPolicy.ComputeInfantryEscortTankSpeedCapKmh(2, true, EscortDoctrineKind.GermanyBlitzkrieg) == 0f &&
            VehicleAndTurretPolicy.ComputeInfantryEscortTankSpeedCapKmh(3, true, EscortDoctrineKind.JapanLastStandBanzai) == 0f &&
            VehicleAndTurretPolicy.ComputeCombinedArmsCatchupTankSpeedCapKmh(0, 3, false, true, EscortDoctrineKind.GermanyBlitzkrieg) >
            VehicleAndTurretPolicy.ComputeCombinedArmsCatchupTankSpeedCapKmh(0, 3, false, true, EscortDoctrineKind.Standard));

        Assert("79. VehicleAndTurretPolicy ranks armor shells above HE/MG & weights heavy enemy tanks highest",
            VehicleAndTurretPolicy.ScoreTurretShellAgainstArmor(ArmorShellKind.APHE, 110f, 75f, false, 76.5f) >
            VehicleAndTurretPolicy.ScoreTurretShellAgainstArmor(ArmorShellKind.AP, 110f, 75f, false, 76.5f) &&
            VehicleAndTurretPolicy.ComputeTurretTargetPriorityScore(60f, true, true, true, false, false, true, false, false, false, true) >
            VehicleAndTurretPolicy.ComputeTurretTargetPriorityScore(60f, true, false, false, false, false, false, false, false, false, false));

        Assert("80. VehicleAndTurretPolicy holds amphibious dismount in water & delays open-field AI repair under fire",
            VehicleAndTurretPolicy.ShouldHoldAmphibiousDismountInWater(false, false, true, false) &&
            !VehicleAndTurretPolicy.ShouldHoldAmphibiousDismountInWater(false, true, true, false) &&
            VehicleAndTurretPolicy.ShouldDelayAiArmorFieldRepair(false, false, 10f, true, true) &&
            VehicleAndTurretPolicy.ShouldDelayAiArmorFieldRepair(false, false, 2.0f, false, false) &&
            !VehicleAndTurretPolicy.ShouldDelayAiArmorFieldRepair(false, false, 8.0f, false, true));

        Assert("81. CoverAndStancePolicy prefers hard cover under fire while keeping foliage viable when unseen",
            CoverAndStancePolicy.ClassifyImpactMaterial(true, false, false) == CoverAndStancePolicy.MaterialHard &&
            CoverAndStancePolicy.ClassifyImpactMaterial(false, false, true) == CoverAndStancePolicy.MaterialConcealment &&
            CoverAndStancePolicy.ComputeCoverMaterialScoreMultiplier(CoverAndStancePolicy.MaterialHard, 20f, true, true) <
            CoverAndStancePolicy.ComputeCoverMaterialScoreMultiplier(CoverAndStancePolicy.MaterialConcealment, 20f, true, true) &&
            CoverAndStancePolicy.ComputeCoverMaterialScoreMultiplier(CoverAndStancePolicy.MaterialConcealment, 0f, false, false) < 1.0f);

        {
            bool depOk = CoverAndStancePolicy.EvaluateTerrainMicroDepression(10.0f, 9.2f, 10.0f, 0.90f, 5.2f, true, out float depScore);
            bool depNonTerrain = CoverAndStancePolicy.EvaluateTerrainMicroDepression(10.0f, 9.2f, 10.0f, 0.90f, 5.2f, false, out _);
            bool depShallow = CoverAndStancePolicy.EvaluateTerrainMicroDepression(10.0f, 9.8f, 10.0f, 0.90f, 5.2f, true, out _);
            Assert("82. CoverAndStancePolicy accepts sheltered terrain depressions and rejects non-terrain or shallow spots",
                depOk && depScore > 0f && !depNonTerrain && !depShallow);
        }

        Assert("83. CoverAndStancePolicy breaks cover on >95deg flankers & upgrades cover during quiet lulls",
            CoverAndStancePolicy.HasLocalDirectionalCoverBreakThreat(false, false, -1f, 1.0f, 32f, -0.25f) &&
            !CoverAndStancePolicy.HasLocalDirectionalCoverBreakThreat(false, false, -1f, 1.0f, 32f, 0.85f) &&
            CoverAndStancePolicy.ShouldUpgradeCoverDuringLull(false, false, false, 3f, false, false) &&
            CoverAndStancePolicy.ShouldUpgradeCoverDuringLull(true, true, true, 5f, false, false) &&
            !CoverAndStancePolicy.ShouldUpgradeCoverDuringLull(true, true, false, 20f, false, false));

        Assert("84. CoverAndStancePolicy probes side-entrance doorways only for wall-blocked outdoor->indoor cover moves",
            CoverAndStancePolicy.ShouldProbeSideEntranceDoorway(false, true, 8.0f, true) &&
            !CoverAndStancePolicy.ShouldProbeSideEntranceDoorway(true, true, 8.0f, true) &&
            !CoverAndStancePolicy.ShouldProbeSideEntranceDoorway(false, true, 8.0f, false) &&
            !CoverAndStancePolicy.ShouldProbeSideEntranceDoorway(false, false, 8.0f, true));

        Assert("85. CoverAndStancePolicy defers firing halt <=2.5m into cover vs distant enemies while fighting point-blank threats",
            CoverAndStancePolicy.ShouldDeferFiringHaltToFinishCoverStep(true, false, 1.8f, 35.0f, 0.4f) &&
            !CoverAndStancePolicy.ShouldDeferFiringHaltToFinishCoverStep(true, false, 1.8f, 10.0f, 0.4f) &&
            !CoverAndStancePolicy.ShouldDeferFiringHaltToFinishCoverStep(true, false, 1.8f, 35.0f, 1.1f) &&
            !CoverAndStancePolicy.ShouldDeferFiringHaltToFinishCoverStep(true, true, 1.8f, 35.0f, 0.4f));

        {
            float dwell = CoverAndStancePolicy.ComputePostDuckCrouchDwellSeconds(25f, 0.5f);
            Assert("86. CoverAndStancePolicy enforces 2.2-3.2s post-duck crouch dwell against window peek yo-yo",
                dwell >= 2.2f && dwell <= 3.2f &&
                !CoverAndStancePolicy.CanResumeWindowPeekAfterDuck(11.0f, 12.5f, 10.5f, 5f, 25f) &&
                CoverAndStancePolicy.CanResumeWindowPeekAfterDuck(13.0f, 12.5f, 10.5f, 5f, 25f));
        }

        Assert("87. CoverAndStancePolicy finishes <=2.5m cover hops before bandaging unless critically bleeding >6m out",
            CoverAndStancePolicy.ShouldFinishShortCoverHopBeforeBandageOrReload(false, true, 2.0f, true) &&
            !CoverAndStancePolicy.ShouldFinishShortCoverHopBeforeBandageOrReload(false, true, 7.5f, true) &&
            !CoverAndStancePolicy.ShouldFinishShortCoverHopBeforeBandageOrReload(true, true, 1.0f, false));

        Assert("88. CoverAndStancePolicy exempts <=8m ambush encounters from suppression lock by weapon class",
            CoverAndStancePolicy.EvaluateCloseAmbushSuppressionExemption(6.5f, true, false, false) == CloseAmbushSuppressionResponse.SmgReturnFireMoving &&
            CoverAndStancePolicy.EvaluateCloseAmbushSuppressionExemption(6.5f, false, false, false) == CloseAmbushSuppressionResponse.RiflePauseSnapshot &&
            CoverAndStancePolicy.EvaluateCloseAmbushSuppressionExemption(10.0f, true, false, false) == CloseAmbushSuppressionResponse.None &&
            CoverAndStancePolicy.EvaluateCloseAmbushSuppressionExemption(5.0f, true, false, true) == CloseAmbushSuppressionResponse.None);

        Assert("89. CommandAndHqPolicy assigns advancing strongpoint alternating overwatch and bounding leapfrog roles",
            CommandAndHqPolicy.EvaluateStrongpointLeapfrogRole(true, false, false, false, false, 6, 40f, true, true, false) == StrongpointLeapfrogRole.HoldStrongpointOverwatch &&
            CommandAndHqPolicy.EvaluateStrongpointLeapfrogRole(true, false, false, false, false, 6, 40f, false, true, false) == StrongpointLeapfrogRole.BoundToNextCrossing &&
            CommandAndHqPolicy.EvaluateStrongpointLeapfrogRole(true, false, false, false, false, 6, 40f, false, true, true) == StrongpointLeapfrogRole.HoldStrongpointOverwatch &&
            CommandAndHqPolicy.EvaluateStrongpointLeapfrogRole(true, true, false, false, false, 6, 40f, true, true, false) == StrongpointLeapfrogRole.None &&
            CommandAndHqPolicy.EvaluateStrongpointLeapfrogRole(true, false, true, false, false, 6, 40f, true, true, false) == StrongpointLeapfrogRole.None);

        {
            bool blockedByMg = CombatAndSupportPolicy.ComputeCrossingSmokeIntercept(
                0f, 0f, 0f, 12f, 0f, 0f, 45f, 0f, 0f, 28f, false, true, out _, out _, out _);
            bool okCross = CombatAndSupportPolicy.ComputeCrossingSmokeIntercept(
                0f, 0f, 0f, 12f, 0f, 0f, 45f, 0f, 0f, 28f, false, false, out float lx, out _, out _);
            var ring = new SmokeThrowDedupeRing();
            ring.RecordThrow(lx, 0f, 0f, 0, 100f);
            Assert("90. CombatAndSupportPolicy computes crossing smoke intercepts, skips clear MG lanes, and dedupes within 32m/14s",
                !blockedByMg && okCross && lx > 14f && lx < 26f &&
                ring.HasRecentSmokeWithinWindow(lx + 18f, 0f, 0f, 0, 108f, 32.0f, 14.0f) &&
                !ring.HasRecentSmokeWithinWindow(lx + 18f, 0f, 0f, 0, 118f, 32.0f, 14.0f));
        }

        {
            CombatAndSupportPolicy.ComputeBlindFragDispersionOffset(0x7F3A, out float ox, out float oz);
            Assert("91. CombatAndSupportPolicy gates restrained <=18m blind-room frags with deterministic +-0.6m dispersion",
                CombatAndSupportPolicy.EvaluateBlindRoomFragEligibility(1.8f, 12f, true, true, 50f, 30f, 10) &&
                !CombatAndSupportPolicy.EvaluateBlindRoomFragEligibility(1.8f, 22f, true, true, 50f, 30f, 10) &&
                !CombatAndSupportPolicy.EvaluateBlindRoomFragEligibility(1.8f, 12f, true, true, 50f, 30f, 25) &&
                !CombatAndSupportPolicy.EvaluateBlindRoomFragEligibility(1.8f, 12f, true, true, 50f, 60f, 10) &&
                Math.Abs(ox) <= 0.6001f && Math.Abs(oz) <= 0.6001f);
        }

        Assert("92. CommandAndHqPolicy differentiates exposed vs unseen sheltered squadmates on witnessed casualty",
            CommandAndHqPolicy.EvaluateWitnessedCasualtyReaction(true, 18f, true, true, false) == WitnessedCasualtyReaction.HesitateAndSeekAlternateRoute &&
            CommandAndHqPolicy.EvaluateWitnessedCasualtyReaction(true, 18f, false, false, true) == WitnessedCasualtyReaction.HoldOrders &&
            CommandAndHqPolicy.EvaluateWitnessedCasualtyReaction(true, 10f, false, false, true) == WitnessedCasualtyReaction.FlinchAndReplan &&
            CommandAndHqPolicy.EvaluateWitnessedCasualtyReaction(false, 20f, true, true, false) == WitnessedCasualtyReaction.HoldOrders);

        Assert("93. CombatAndSupportPolicy applies 0.35s surrender recognition before breaking off bursts/melee",
            !CombatAndSupportPolicy.ShouldCancelAttackOnSurrenderingEnemy(false, 20f, 19f, 0.35f) &&
            !CombatAndSupportPolicy.ShouldCancelAttackOnSurrenderingEnemy(true, 20.15f, 20.0f, 0.35f) &&
            CombatAndSupportPolicy.ShouldCancelAttackOnSurrenderingEnemy(true, 20.40f, 20.0f, 0.35f) &&
            CombatAndSupportPolicy.ShouldCancelAttackOnSurrenderingEnemy(true, 20.0f, 0f, 0.35f));

        {
            float baseBonus = VisionAcousticsPolicy.ComputeFiringRevealVisibilityBonus(30f, 3f, 0.5f, false, false, false);
            float foliageBonus = VisionAcousticsPolicy.ComputeFiringRevealVisibilityBonus(30f, 3f, 0.5f, false, false, false, true, false, true);
            float hardCoverBonus = VisionAcousticsPolicy.ComputeFiringRevealVisibilityBonus(30f, 3f, 0.5f, false, false, false, true, true, true);
            Assert("94. VisionAcousticsPolicy grants foliage firing assist within 35deg cone and clears it behind hard cover",
                foliageBonus > baseBonus + 10.0f &&
                Math.Abs(hardCoverBonus - baseBonus) < 0.01f);
        }

        Assert("95. CommandAndHqPolicy deduplicates vehicle contact callouts unless new, >=25m relocated, or 30s elapsed",
            CommandAndHqPolicy.ShouldEmitVehicleContactCallout(50f, 0f, 0f) &&
            !CommandAndHqPolicy.ShouldEmitVehicleContactCallout(55f, 50f, 100f) &&
            CommandAndHqPolicy.ShouldEmitVehicleContactCallout(55f, 50f, 700f) &&
            CommandAndHqPolicy.ShouldEmitVehicleContactCallout(82f, 50f, 10f));

        {
            bool ducked = VehicleAndTurretPolicy.EvaluateOpenMountGunnerDuckPose(
                true, false, true, false, 60f, false, 10f, 0f, 0.5f, out bool wantStand, out float dwell);
            bool blockedDriver = VehicleAndTurretPolicy.EvaluateOpenMountGunnerDuckPose(
                true, true, true, false, 80f, true, 10f, 0f, 0.5f, out _, out _);
            bool stayDownInDwell = VehicleAndTurretPolicy.EvaluateOpenMountGunnerDuckPose(
                true, false, true, true, 10f, false, 12f, 14f, 0.5f, out _, out _);
            bool standUpAfterDwell = VehicleAndTurretPolicy.EvaluateOpenMountGunnerDuckPose(
                true, false, true, true, 20f, false, 15f, 14f, 0.5f, out bool standAfter, out _);
            Assert("96. VehicleAndTurretPolicy enforces open-mount ducking with 3.5-5.0s dwell & driver exclusion",
                ducked && !wantStand && dwell >= 3.5f && dwell <= 5.0f &&
                !blockedDriver && !stayDownInDwell && standUpAfterDwell && standAfter);
        }

        Assert("97. VehicleAndTurretPolicy prioritizes AT guns with AP vs armor and prefers MGs when AT dry or inf-only",
            VehicleAndTurretPolicy.ComputeEmplacementThreatScoreMultiplier(true, true, true, false, false) < 0.7f &&
            VehicleAndTurretPolicy.ComputeEmplacementThreatScoreMultiplier(true, false, true, false, true) > 1.5f &&
            VehicleAndTurretPolicy.ComputeEmplacementThreatScoreMultiplier(false, false, false, true, true) < 0.85f);

        Assert("98. VehicleAndTurretPolicy reserves <=3 AT AP rounds and selects HE or coax MG for soft infantry",
            VehicleAndTurretPolicy.ShouldReserveAtGunApAmmoForArmor(true, false, false, 3) &&
            !VehicleAndTurretPolicy.ShouldReserveAtGunApAmmoForArmor(true, false, false, 4) &&
            !VehicleAndTurretPolicy.ShouldReserveAtGunApAmmoForArmor(true, true, false, 2) &&
            VehicleAndTurretPolicy.SelectAtCrewAntiInfantrySlotMode(true, true, true) == 1 &&
            VehicleAndTurretPolicy.SelectAtCrewAntiInfantrySlotMode(false, true, true) == 2 &&
            VehicleAndTurretPolicy.SelectAtCrewAntiInfantrySlotMode(false, false, true) == 3);

        Assert("99. VehicleAndTurretPolicy resumes interrupted emplacements only when empty, reachable, calm & <=42m",
            VehicleAndTurretPolicy.ShouldResumePendingEmplacement(true, 20f, 30f, true, true, true, 24f) &&
            !VehicleAndTurretPolicy.ShouldResumePendingEmplacement(true, 32f, 30f, true, true, true, 24f) &&
            !VehicleAndTurretPolicy.ShouldResumePendingEmplacement(true, 20f, 30f, false, true, true, 24f) &&
            !VehicleAndTurretPolicy.ShouldResumePendingEmplacement(true, 20f, 30f, true, true, true, 50f));

        Assert("100. VehicleAndTurretPolicy holds tank standoff 2.5-3.5s while enemy ducks behind cover",
            VehicleAndTurretPolicy.ShouldHoldStandoffForDuckingTarget(true, 52.8f, 50f, 3.5f) &&
            !VehicleAndTurretPolicy.ShouldHoldStandoffForDuckingTarget(true, 54.0f, 50f, 3.5f) &&
            !VehicleAndTurretPolicy.ShouldHoldStandoffForDuckingTarget(false, 51.0f, 50f, 3.5f));

        Assert("101. VehicleAndTurretPolicy aborts stalled standoff reverse (<0.6m over 2.5s) without masking unstuck",
            VehicleAndTurretPolicy.ShouldAbortStalledStandoffReverse(true, false, 23.0f, 20.0f, 0.4f) &&
            !VehicleAndTurretPolicy.ShouldAbortStalledStandoffReverse(true, false, 21.5f, 20.0f, 0.4f) &&
            !VehicleAndTurretPolicy.ShouldAbortStalledStandoffReverse(true, false, 23.0f, 20.0f, 1.5f) &&
            !VehicleAndTurretPolicy.ShouldAbortStalledStandoffReverse(true, true, 23.0f, 20.0f, 0.1f));

        Assert("102. VehicleAndTurretPolicy blocks vanilla vehicle stand-up during crouch dwell or suppression >=28%",
            VehicleAndTurretPolicy.ShouldBlockVanillaVehicleStandUp(true, false, true, 10f, 12.0f, 14.0f) &&
            VehicleAndTurretPolicy.ShouldBlockVanillaVehicleStandUp(true, false, true, 30f, 16.0f, 14.0f) &&
            !VehicleAndTurretPolicy.ShouldBlockVanillaVehicleStandUp(true, false, true, 20f, 16.0f, 14.0f) &&
            !VehicleAndTurretPolicy.ShouldBlockVanillaVehicleStandUp(true, true, true, 80f, 12.0f, 14.0f) &&
            !VehicleAndTurretPolicy.ShouldBlockVanillaVehicleStandUp(false, false, true, 80f, 12.0f, 14.0f) &&
            !VehicleAndTurretPolicy.ShouldBlockVanillaVehicleStandUp(true, false, false, 80f, 12.0f, 14.0f));

        Assert("103. CoverAndStancePolicy.ComputeEffectiveCrouchStandLockUntil picks maximum across pose, combat crouch, and post-duck floor locks",
            Math.Abs(CoverAndStancePolicy.ComputeEffectiveCrouchStandLockUntil(12.0f, 14.0f, 13.0f) - 14.0f) < 0.001f &&
            Math.Abs(CoverAndStancePolicy.ComputeEffectiveCrouchStandLockUntil(15.0f, 12.0f, 13.0f) - 15.0f) < 0.001f &&
            Math.Abs(CoverAndStancePolicy.ComputeEffectiveCrouchStandLockUntil(10.0f, 12.0f, 16.5f) - 16.5f) < 0.001f);

        Assert("104. CoverAndStancePolicy.ShouldHoldCrouchWhileMoving enforces dwell lock, 6.0m deadband, and 16..24 suppression hysteresis",
            CoverAndStancePolicy.ShouldHoldCrouchWhileMoving(InfantryPose.Crouch, 20f * 20f, 0f, false, true) &&
            CoverAndStancePolicy.ShouldHoldCrouchWhileMoving(InfantryPose.Crouch, 5.5f * 5.5f, 0f, false, false) &&
            CoverAndStancePolicy.ShouldHoldCrouchWhileMoving(InfantryPose.Crouch, 12f * 12f, 18f, false, false) &&
            !CoverAndStancePolicy.ShouldHoldCrouchWhileMoving(InfantryPose.Crouch, 12f * 12f, 14f, false, false) &&
            !CoverAndStancePolicy.ShouldHoldCrouchWhileMoving(InfantryPose.Standing, 12f * 12f, 20f, false, false) &&
            CoverAndStancePolicy.ShouldHoldCrouchWhileMoving(InfantryPose.Standing, 12f * 12f, 25f, false, false) &&
            !CoverAndStancePolicy.ShouldHoldCrouchWhileMoving(InfantryPose.Prone, 20f * 20f, 10f, false, true));

        Assert("105. CombatAndSupportPolicy.EvaluateVeteranBonusXpCap enforces 25% cap and positive burst/kill constants",
            Math.Abs(CombatAndSupportPolicy.VeteranFireBurstXpSeconds - 2.0f) < 0.001f &&
            Math.Abs(CombatAndSupportPolicy.VeteranFireBurstCooldownSeconds - 4.0f) < 0.001f &&
            Math.Abs(CombatAndSupportPolicy.VeteranKillXpSeconds - 20.0f) < 0.001f &&
            Math.Abs(CombatAndSupportPolicy.EvaluateVeteranBonusXpCap(210f, 20f, 900f) - 225f) < 0.001f &&
            Math.Abs(CombatAndSupportPolicy.EvaluateVeteranBonusXpCap(10f, 20f, 900f) - 30f) < 0.001f &&
            Math.Abs(CombatAndSupportPolicy.EvaluateVeteranBonusXpCap(50f, 30f, 30f) - 15f) < 0.001f);

        Assert("106. CoverAndStancePolicy.ShouldCancelSpacingScatterForWaterOrDrop allows shoreline wading and blocks dry drop-offs",
            !CoverAndStancePolicy.ShouldCancelSpacingScatterForWaterOrDrop(true, 1.0f, 1.15f, 2.5f, 1.02f) &&
            CoverAndStancePolicy.ShouldCancelSpacingScatterForWaterOrDrop(true, 1.0f, 1.8f, 3.0f, 0.55f) &&
            CoverAndStancePolicy.ShouldCancelSpacingScatterForWaterOrDrop(true, 1.0f, 2.5f, 4.0f, 1.05f) &&
            CoverAndStancePolicy.ShouldCancelSpacingScatterForWaterOrDrop(false, 0.0f, 10.0f, 11.0f, 7.0f) &&
            !CoverAndStancePolicy.ShouldCancelSpacingScatterForWaterOrDrop(true, 1.0f, 2.0f, 3.0f, 1.8f));

        CoverAndStancePolicy.ComputeLandingCraftFanOutSlot(0, out float lFwd0, out float lLat0);
        CoverAndStancePolicy.ComputeLandingCraftFanOutSlot(1, out float lFwd1, out float lLat1);
        CoverAndStancePolicy.ComputeLandingCraftFanOutSlot(6, out float lFwd6, out float lLat6);
        CoverAndStancePolicy.ComputeLandingCraftFanOutSlot(9, out float lFwd9, out float lLat9);
        Assert("107. CoverAndStancePolicy.ComputeLandingCraftFanOutSlot alternates diagonal ramp exit lanes cleanly",
            lFwd0 >= 10f && lFwd0 <= 18f && Math.Abs(lLat0 - 2.5f) < 0.001f &&
            lFwd1 >= 10f && lFwd1 <= 18f && Math.Abs(lLat1 + 2.5f) < 0.001f &&
            Math.Abs(lLat6 - 11.5f) < 0.001f &&
            lFwd9 > lFwd1 && Math.Abs(lLat9 - (-3.5f)) < 0.001f);

        Assert("108. CoverAndStancePolicy.ComputeLaneReservationLateralOffset escalates alternating lateral bands",
            Math.Abs(CoverAndStancePolicy.ComputeLaneReservationLateralOffset(0, 1, 4.5f) - 4.5f) < 0.001f &&
            Math.Abs(CoverAndStancePolicy.ComputeLaneReservationLateralOffset(1, 1, 4.5f) + 4.5f) < 0.001f &&
            Math.Abs(CoverAndStancePolicy.ComputeLaneReservationLateralOffset(2, 1, 4.5f) - 9.0f) < 0.001f &&
            Math.Abs(CoverAndStancePolicy.ComputeLaneReservationLateralOffset(0, -1, 4.5f) + 4.5f) < 0.001f &&
            Math.Abs(CoverAndStancePolicy.ComputeLaneReservationLateralOffset(3, -1, 4.5f) - 9.0f) < 0.001f);

        float slDelay = CoverAndStancePolicy.ComputeSquadOrderReactionDelaySeconds(true, 0f, 0.5f, false);
        float vetDelay = CoverAndStancePolicy.ComputeSquadOrderReactionDelaySeconds(false, 1f, 0.5f, false);
        float rookieDelay = CoverAndStancePolicy.ComputeSquadOrderReactionDelaySeconds(false, 0f, 0.5f, false);
        Assert("109. CoverAndStancePolicy.ComputeSquadOrderReactionDelaySeconds bypasses emergencies and staggers SL/vets ahead of rookies",
            Math.Abs(CoverAndStancePolicy.ComputeSquadOrderReactionDelaySeconds(false, 0f, 0.8f, true)) < 0.001f &&
            slDelay >= 0.05f && slDelay <= 0.20f &&
            vetDelay >= 0.12f && vetDelay <= 0.35f &&
            rookieDelay >= 0.35f && rookieDelay <= 0.95f &&
            slDelay < vetDelay && vetDelay < rookieDelay);

        float shortDash = CoverAndStancePolicy.ComputeLandingCraftDashDurationSeconds(8.0f, 0.0f);
        float longDash = CoverAndStancePolicy.ComputeLandingCraftDashDurationSeconds(18.0f, 1.0f);
        Assert("110. CoverAndStancePolicy.ComputeLandingCraftDashDurationSeconds scales by slot distance plus bounded per-bot jitter",
            shortDash >= 1.80f && shortDash < 3.0f &&
            longDash > shortDash && longDash <= 4.10f);

        Assert("111. CoverAndStancePolicy.ComputeEmergentCommitStaggerSeconds skips urgent actions and staggers non-urgent commit windows",
            Math.Abs(CoverAndStancePolicy.ComputeEmergentCommitStaggerSeconds(1.0f, true)) < 0.001f &&
            Math.Abs(CoverAndStancePolicy.ComputeEmergentCommitStaggerSeconds(0.0f, false)) < 0.001f &&
            Math.Abs(CoverAndStancePolicy.ComputeEmergentCommitStaggerSeconds(1.0f, false) - 1.35f) < 0.001f);

        {
            int centeredCount = 0;
            bool outOfRange = false;
            bool badOpenLpf = false;
            bool sawWarm = false, sawNeutral = false, sawCrisp = false;
            for (uint i = 0; i < 256u; i++)
            {
                uint idHash = (i + 1u) * 2654435761u;
                idHash ^= idHash >> 16;
                idHash *= 0x85ebca6bu;
                idHash ^= idHash >> 13;
                var p = VisionAcousticsPolicy.ComputeVoicePersonaProfile(idHash, 1916 + (int)(i % 10u), 0.035f);
                if (p.BasePitch < 0.9649f || p.BasePitch > 1.0351f) outOfRange = true;
                if (p.LowPassCutoffHz < 21000f) badOpenLpf = true;
                if (p.BasePitch >= 0.980f && p.BasePitch <= 1.020f) centeredCount++;
                if (p.TimbreClass == VisionAcousticsPolicy.VoiceTimbreClass.Warm) sawWarm = true;
                else if (p.TimbreClass == VisionAcousticsPolicy.VoiceTimbreClass.Neutral) sawNeutral = true;
                else if (p.TimbreClass == VisionAcousticsPolicy.VoiceTimbreClass.Crisp) sawCrisp = true;
            }
            var flatP = VisionAcousticsPolicy.ComputeVoicePersonaProfile(0x1234ABCDu, 1915, 0.0f);
            Assert("112. VisionAcousticsPolicy.ComputeVoicePersonaProfile produces bell-curved +-3.5% pitch, 0% bypass, no open-air LPF & all timbre classes",
                !outOfRange && !badOpenLpf && centeredCount > 170 && sawWarm && sawNeutral && sawCrisp &&
                Math.Abs(flatP.BasePitch - 1.0f) < 0.0001f && flatP.LowPassCutoffHz >= 21000f);
        }

        {
            var warmP = new VisionAcousticsPolicy.VoicePersonaProfile(1.02f, VisionAcousticsPolicy.VoiceTimbreClass.Warm, 22000f, 10f, 1.05f, 3);
            VisionAcousticsPolicy.ComputeEffectiveVoiceCalloutParams(in warmP, 0.035f, 1.0f, true, 90f, false, false, false,
                out float pAi, out float lpfAi, out float hpfAi, out float distAi, out float volAi);
            VisionAcousticsPolicy.ComputeEffectiveVoiceCalloutParams(in warmP, 0.0f, 1.0f, false, 0f, false, true, false,
                out float pFps, out float lpfFps, out float hpfFps, out float distFps, out float volFps);
            VisionAcousticsPolicy.ComputeEffectiveVoiceCalloutParams(in warmP, 0.035f, 0f, false, 0f, false, false, true,
                out _, out _, out _, out _, out float volStealth);
            Assert("113. VisionAcousticsPolicy.ComputeEffectiveVoiceCalloutParams keeps open-air voices unmuffled, gentle AI grit & hushes stealth",
                pAi >= 0.960f && pAi <= 1.040f && lpfAi >= 21000f && hpfAi >= 185f && hpfAi <= 215f && distAi >= 0.05f && distAi <= 0.095f && volAi >= 1.04f &&
                Math.Abs(pFps - 1.0f) < 0.0001f && lpfFps >= 21000f && hpfFps <= 20f && distFps < 0.001f && Math.Abs(volFps - 1.0f) < 0.001f &&
                volStealth <= 0.95f);
        }

        {
            var neutralP = new VisionAcousticsPolicy.VoicePersonaProfile(0.99f, VisionAcousticsPolicy.VoiceTimbreClass.Neutral, 22000f, 10f, 1.0f, 2);
            VisionAcousticsPolicy.ComputeEffectiveVoiceCalloutParams(in neutralP, 0.035f, 0f, false, 15f, true, false, false,
                out _, out float lpfTankAi, out float hpfTankAi, out float distTankAi, out _);
            VisionAcousticsPolicy.ComputeEffectiveVoiceCalloutParams(in neutralP, 0.035f, 0f, false, 15f, true, true, false,
                out _, out float lpfTankFps, out float hpfTankFps, out float distTankFps, out _);
            Assert("114. VisionAcousticsPolicy.ComputeEffectiveVoiceCalloutParams applies clean intelligible hull/intercom bandpass in enclosed armor",
                lpfTankAi >= 4200f && lpfTankAi <= 5400f && hpfTankAi >= 260f && distTankAi >= 0.06f && distTankAi <= 0.11f &&
                lpfTankFps >= 5200f && lpfTankFps <= 6400f && hpfTankFps >= 195f && distTankFps >= 0.04f && distTankFps <= 0.08f && lpfTankFps > lpfTankAi);
        }

        {
            int takeOne = VisionAcousticsPolicy.SelectConsistentVoiceTakeIndex(1, 7, 5u);
            int takeTwoA = VisionAcousticsPolicy.SelectConsistentVoiceTakeIndex(2, 5, 0u);
            int takeTwoB = VisionAcousticsPolicy.SelectConsistentVoiceTakeIndex(2, 5, 1u);
            int takeSix0 = VisionAcousticsPolicy.SelectConsistentVoiceTakeIndex(6, 8, 0u);
            int takeSix1 = VisionAcousticsPolicy.SelectConsistentVoiceTakeIndex(6, 8, 1u);
            int takeSix2 = VisionAcousticsPolicy.SelectConsistentVoiceTakeIndex(6, 8, 2u);
            Assert("115. VisionAcousticsPolicy.SelectConsistentVoiceTakeIndex locks 2-clip & alternates 2 coherent personal takes for >=3 clips",
                takeOne == 0 && takeTwoA == 1 && takeTwoB == 1 &&
                takeSix0 == 2 && takeSix1 == 3 && takeSix2 == 2 &&
                takeSix0 >= 0 && takeSix0 < 6 && takeSix1 >= 0 && takeSix1 < 6);
        }

        Assert("116. VehicleAndTurretPolicy enforces AT SwitchTo async lock & 18m close-infantry commit threshold",
            VehicleAndTurretPolicy.ShouldHoldPendingWeaponSwitch(10f, 11.8f, false, true) &&
            !VehicleAndTurretPolicy.ShouldHoldPendingWeaponSwitch(10f, 11.8f, true, true) &&
            !VehicleAndTurretPolicy.ShouldHoldPendingWeaponSwitch(12f, 11.8f, false, true) &&
            VehicleAndTurretPolicy.ShouldHoldAtCommitWindow(10f, 14.5f, true, true, false, 42f) &&
            !VehicleAndTurretPolicy.ShouldHoldAtCommitWindow(10f, 14.5f, true, true, true, 12f) &&
            !VehicleAndTurretPolicy.ShouldHoldAtCommitWindow(10f, 14.5f, true, false, false, 999f));

        {
            RadioBannerPolicy.FormatBanner(
                "HQ Radio: DANGER CLOSE — Friendly artillery inbound (42m), clear area!",
                true, out string kDanger, out string hDanger, out _, out RadioBannerCategory cDanger, out RadioBannerImportance iDanger);
            RadioBannerPolicy.FormatBanner(
                "Squad Radio: Radioman down — squad cut off from Command Net! (Loot a radio or stay near friendly squads)",
                false, out string kLost, out string hLost, out string pLost, out RadioBannerCategory cLost, out RadioBannerImportance iLost);
            RadioBannerPolicy.FormatBanner(
                "Squad Order: Retreat to friendly lines — 120m SW",
                false, out string kRet, out string hRet, out _, out RadioBannerCategory cRet, out RadioBannerImportance iRet);
            RadioBannerPolicy.FormatBanner(
                "HQ Radio: Order available — Flank Overrun (140m NE) — Shift Axis [Radial]",
                false, out string kFlk, out string hFlk, out string pFlk, out RadioBannerCategory cFlk, out RadioBannerImportance iFlk);
            RadioBannerPolicy.FormatBanner(
                "Squad Radio: Attack Point B — 180m N",
                false, out string kAtk, out string hAtk, out _, out RadioBannerCategory cAtk, out RadioBannerImportance iAtk);
            RadioBannerPolicy.FormatBanner(
                "Squad Radio: Defend Point A — 40m S",
                false, out string kDef, out string hDef, out _, out RadioBannerCategory cDef, out RadioBannerImportance iDef);
            RadioBannerPolicy.FormatBanner(
                "Chain of Command: You are now Acting Squad Leader!",
                false, out string kSq, out string hSq, out _, out RadioBannerCategory cSq, out RadioBannerImportance iSq);
            RadioBannerPolicy.FormatBanner(
                "Straggler linked up — reinforced Baker",
                false, out _, out _, out _, out _, out RadioBannerImportance iAmb);

            Assert("117. RadioBannerPolicy formats saturated large headlines + subtle kickers + 3-tier filtering",
                cDanger == RadioBannerCategory.Danger && iDanger == RadioBannerImportance.Urgent && hDanger.IndexOf("#FF2E2E", StringComparison.Ordinal) >= 0 && kDanger.IndexOf("#FFD6D6", StringComparison.Ordinal) >= 0 &&
                cLost == RadioBannerCategory.RadioLost && iLost == RadioBannerImportance.Urgent && hLost.IndexOf("#FF9500", StringComparison.Ordinal) >= 0 && pLost.IndexOf("LOOT", StringComparison.OrdinalIgnoreCase) < 0 &&
                cRet == RadioBannerCategory.Retreat && iRet == RadioBannerImportance.Urgent && hRet.IndexOf("#FF4D4D", StringComparison.Ordinal) >= 0 &&
                cFlk == RadioBannerCategory.Flank && iFlk == RadioBannerImportance.Tactical && hFlk.IndexOf("#22D3FF", StringComparison.Ordinal) >= 0 && pFlk.IndexOf("[RADIAL]", StringComparison.OrdinalIgnoreCase) < 0 &&
                cAtk == RadioBannerCategory.Attack && iAtk == RadioBannerImportance.Tactical && hAtk.IndexOf("#2EE86C", StringComparison.Ordinal) >= 0 &&
                cDef == RadioBannerCategory.Defend && iDef == RadioBannerImportance.Tactical && hDef.IndexOf("#FFC400", StringComparison.Ordinal) >= 0 &&
                cSq == RadioBannerCategory.Squad && iSq == RadioBannerImportance.Urgent && hSq.IndexOf("#8CE99A", StringComparison.Ordinal) >= 0 && kSq.IndexOf("#CBD5E1", StringComparison.Ordinal) >= 0 &&
                iAmb == RadioBannerImportance.Ambient &&
                RadioBannerPolicy.ShouldShowBanner(RadioBannerImportance.Tactical, 0) &&
                !RadioBannerPolicy.ShouldShowBanner(RadioBannerImportance.Ambient, 0) &&
                RadioBannerPolicy.ShouldShowBanner(RadioBannerImportance.Urgent, 1) &&
                !RadioBannerPolicy.ShouldShowBanner(RadioBannerImportance.Tactical, 1) &&
                RadioBannerPolicy.ShouldShowBanner(RadioBannerImportance.Ambient, 2));
        }

        // 118. AT Weapon Selection holds loaded primary vs distant/soft targets & enforces swap cooldown cleanly
        {
            var holdFarArmorRifle = VehicleAndTurretPolicy.DecideAtWeaponSelection(
                hasTarget: true, targetIsArmoredVehicle: true, dist: 250f,
                g0IsAt: false, g0HasAmmo: true, g0DamageRange: 300f,
                stowedAtSlot: 1, stowedAtDamageRange: 150f, stowedNonAtSlot: -1, stowedNonAtDamageRange: 0f);
            var holdSoftVehRifle = VehicleAndTurretPolicy.DecideAtWeaponSelection(
                hasTarget: true, targetIsArmoredVehicle: false, dist: 150f,
                g0IsAt: false, g0HasAmmo: true, g0DamageRange: 300f,
                stowedAtSlot: 1, stowedAtDamageRange: 150f, stowedNonAtSlot: -1, stowedNonAtDamageRange: 0f);
            var coolHoldRifle = VehicleAndTurretPolicy.DecideAtWeaponSelection(
                hasTarget: true, targetIsArmoredVehicle: true, dist: 50f,
                g0IsAt: false, g0HasAmmo: true, g0DamageRange: 300f,
                stowedAtSlot: 1, stowedAtDamageRange: 150f, stowedNonAtSlot: -1, stowedNonAtDamageRange: 0f,
                swapCooldownActive: true);
            var coolHoldAt = VehicleAndTurretPolicy.DecideAtWeaponSelection(
                hasTarget: true, targetIsArmoredVehicle: false, dist: 90f,
                g0IsAt: true, g0HasAmmo: true, g0DamageRange: 150f,
                stowedAtSlot: -1, stowedAtDamageRange: 0f, stowedNonAtSlot: 1, stowedNonAtDamageRange: 300f,
                hasCloseInfantryThreat: false, closeInfantryDist: 90f, swapCooldownActive: true);
            var coolRushCqb = VehicleAndTurretPolicy.DecideAtWeaponSelection(
                hasTarget: true, targetIsArmoredVehicle: false, dist: 12f,
                g0IsAt: true, g0HasAmmo: true, g0DamageRange: 150f,
                stowedAtSlot: -1, stowedAtDamageRange: 0f, stowedNonAtSlot: 1, stowedNonAtDamageRange: 300f,
                hasCloseInfantryThreat: true, closeInfantryDist: 12f, swapCooldownActive: true);
            var coolDryAt = VehicleAndTurretPolicy.DecideAtWeaponSelection(
                hasTarget: true, targetIsArmoredVehicle: false, dist: 90f,
                g0IsAt: true, g0HasAmmo: false, g0DamageRange: 150f,
                stowedAtSlot: -1, stowedAtDamageRange: 0f, stowedNonAtSlot: 1, stowedNonAtDamageRange: 300f,
                swapCooldownActive: true);

            Assert("118. VehicleAndTurretPolicy prevents distant/soft AT swaps and respects swap cooldown w/ CQB & dry-ammo bypass",
                holdFarArmorRifle.Action == AtWeaponSwitchAction.HoldSlot0AndFinalize && holdFarArmorRifle.TargetSlot == 0 &&
                holdSoftVehRifle.Action == AtWeaponSwitchAction.HoldSlot0AndFinalize && holdSoftVehRifle.TargetSlot == 0 &&
                coolHoldRifle.Action == AtWeaponSwitchAction.HoldSlot0AndFinalize &&
                coolHoldAt.Action == AtWeaponSwitchAction.HoldSlot0AndFinalize &&
                coolRushCqb.Action == AtWeaponSwitchAction.SwitchToSlotAndFinalize && coolRushCqb.TargetSlot == 1 &&
                coolDryAt.Action == AtWeaponSwitchAction.SwitchToSlotAndFinalize && coolDryAt.TargetSlot == 1 &&
                VehicleAndTurretPolicy.ShouldBlockAtSwapLoop(10f, 13.8f, false, true, true, false) &&
                !VehicleAndTurretPolicy.ShouldBlockAtSwapLoop(10f, 13.8f, false, true, false, false) &&
                !VehicleAndTurretPolicy.ShouldBlockAtSwapLoop(10f, 13.8f, false, true, true, true) &&
                !VehicleAndTurretPolicy.ShouldBlockAtSwapLoop(14f, 13.8f, false, true, true, false));
        }

        // 119. Turret danger-close blast radius exempts smoke & tightens AI direct-fire HE without weakening player safety
        Assert("119. VehicleAndTurretPolicy ComputeTurretDangerCloseBlastRadius exempts smoke and preserves player safety margins",
            VehicleAndTurretPolicy.ComputeTurretDangerCloseBlastRadius(true, true, true, 81f, 8f, false) == 0f &&
            VehicleAndTurretPolicy.ComputeTurretDangerCloseBlastRadius(true, true, true, 81f, 8f, true) == 0f &&
            VehicleAndTurretPolicy.ComputeTurretDangerCloseBlastRadius(true, true, false, 81f, 8f, false) == 26f &&
            VehicleAndTurretPolicy.ComputeTurretDangerCloseBlastRadius(true, true, false, 81f, 8f, true) == 32f &&
            Math.Abs(VehicleAndTurretPolicy.ComputeTurretDangerCloseBlastRadius(false, true, false, 75f, 6f, false) - 6.9f) < 0.05f &&
            Math.Abs(VehicleAndTurretPolicy.ComputeTurretDangerCloseBlastRadius(false, true, false, 75f, 6f, true) - 11.9f) < 0.05f &&
            VehicleAndTurretPolicy.ComputeTurretDangerCloseBlastRadius(false, true, false, 37f, 0f, false) == 5.0f &&
            VehicleAndTurretPolicy.ComputeTurretDangerCloseBlastRadius(false, true, false, 20f, 0f, false) == 3.2f);

        // 120. Direct-fire turret corridor clears overhead trench clearance & tightens precision AP lanes while keeping player safe
        Assert("120. VehicleAndTurretPolicy IsTurretDirectFireCorridorBlocked clears overhead trenches and narrows AI precision AP lanes",
            !VehicleAndTurretPolicy.IsTurretDirectFireCorridorBlocked(false, true, false, 45f, 150f, 0.02f, 3.0f, 0f, 1.25f, 1.75f, 0.1f, 1.0f, 4f) &&
            VehicleAndTurretPolicy.IsTurretDirectFireCorridorBlocked(false, true, false, 45f, 150f, 0.0f, 1.0f, 0f, 1.78f, 0.4f, 0.4f, 0.5f, 4f) &&
            !VehicleAndTurretPolicy.IsTurretDirectFireCorridorBlocked(false, false, true, 140f, 220f, 0.0f, 1.0f, 0f, 1.78f, 0.4f, 0.4f, 0.5f, 4f) &&
            !VehicleAndTurretPolicy.IsTurretDirectFireCorridorBlocked(false, false, true, 80f, 220f, 0.0f, 1.0f, 0f, 1.78f, 1.0f, 1.0f, 3.0f, 4f) &&
            VehicleAndTurretPolicy.IsTurretDirectFireCorridorBlocked(false, false, true, 80f, 220f, 0.0f, 1.0f, 0f, 1.78f, 0.45f, 0.45f, 0.5f, 4f) &&
            VehicleAndTurretPolicy.IsTurretDirectFireCorridorBlocked(true, false, true, 140f, 220f, 0.0f, 1.0f, 0f, 1.78f, 0.9f, 0.9f, 0.5f, 4f));

        Assert("121. VehicleAndTurretPolicy ComputeVehicleHullDamageTaken and ComputeVehicleHullDamage01 convert remaining life into damage taken",
            VehicleAndTurretPolicy.ComputeVehicleHullDamageTaken(100, 100, 100) == 0 &&
            VehicleAndTurretPolicy.ComputeVehicleHullDamage01(100, 100, 100) == 0f &&
            VehicleAndTurretPolicy.ComputeVehicleHullDamageTaken(700, 700) == 0 &&
            VehicleAndTurretPolicy.ComputeVehicleHullDamage01(700, 700) == 0f &&
            VehicleAndTurretPolicy.ComputeVehicleHullDamageTaken(65, 100) == 35 &&
            Math.Abs(VehicleAndTurretPolicy.ComputeVehicleHullDamage01(65, 100) - 0.35f) < 0.001f &&
            VehicleAndTurretPolicy.ComputeVehicleHullDamageTaken(0, 700) == 700 &&
            Math.Abs(VehicleAndTurretPolicy.ComputeVehicleHullDamage01(0, 700) - 1.0f) < 0.001f &&
            VehicleAndTurretPolicy.ComputeVehicleHullDamageTaken(-5, 700) == 700 &&
            VehicleAndTurretPolicy.ComputeVehicleHullDamageTaken(150, 100) == 0 &&
            VehicleAndTurretPolicy.ComputeVehicleHullDamage01(150, 100) == 0f &&
            VehicleAndTurretPolicy.ComputeVehicleHullDamageTaken(120, 0, 200) == 80 &&
            Math.Abs(VehicleAndTurretPolicy.ComputeVehicleHullDamage01(120, 0, 200) - 0.40f) < 0.001f &&
            VehicleAndTurretPolicy.ComputeVehicleHullDamageTaken(50, 0, 0) == 0 &&
            VehicleAndTurretPolicy.ComputeVehicleHullDamage01(50, 0, 0) == 0f);

        Assert("122. VehicleAndTurretPolicy IsVehicleHullDoomed and ShouldTransportEarlyUnloadForArmor keep undamaged transports embarked",
            !VehicleAndTurretPolicy.IsVehicleHullDoomed(false, 100, 100, 100, 1.0f) &&
            !VehicleAndTurretPolicy.ShouldTransportEarlyUnloadForArmor(true, true, false, false, false, 999f, VehicleAndTurretPolicy.ComputeVehicleHullDamageTaken(100, 100, 100)) &&
            VehicleAndTurretPolicy.ShouldTransportEarlyUnloadForArmor(true, true, false, false, false, 999f, VehicleAndTurretPolicy.ComputeVehicleHullDamageTaken(75, 100, 100)) &&
            !VehicleAndTurretPolicy.IsVehicleHullDoomed(false, 700, 700) &&
            !VehicleAndTurretPolicy.IsVehicleHullDoomed(false, 80, 700) &&
            VehicleAndTurretPolicy.IsVehicleHullDoomed(false, 70, 700) &&
            VehicleAndTurretPolicy.IsVehicleHullDoomed(false, 0, 700) &&
            VehicleAndTurretPolicy.IsVehicleHullDoomed(true, 700, 700) &&
            VehicleAndTurretPolicy.IsVehicleHullDoomed(false, 700, 700, 0, 0.04f));

        Assert("123. CombatAndSupportPolicy ShouldAllowDefenderTacticalSmoke blocks routine defender smoke and permits tactical exceptions",
            CombatAndSupportPolicy.ShouldAllowDefenderTacticalSmoke(false, false, false, false, false, false) &&
            !CombatAndSupportPolicy.ShouldAllowDefenderTacticalSmoke(true, false, false, false, false, false) &&
            CombatAndSupportPolicy.ShouldAllowDefenderTacticalSmoke(true, true, false, false, false, false) &&
            CombatAndSupportPolicy.ShouldAllowDefenderTacticalSmoke(true, false, true, false, false, false) &&
            CombatAndSupportPolicy.ShouldAllowDefenderTacticalSmoke(true, false, false, true, false, false) &&
            CombatAndSupportPolicy.ShouldAllowDefenderTacticalSmoke(true, false, false, false, true, false) &&
            CombatAndSupportPolicy.ShouldAllowDefenderTacticalSmoke(true, false, false, false, false, true));

        {
            bool closeScreenOk = CombatAndSupportPolicy.ComputeCrossingSmokeIntercept(
                0f, 0f, 0f, 0f, 0f, 0f, 40f, 0f, 0f, 28f, isDefensive: true, friendlyMgFireLaneClear: false, out float defLx, out _, out _);
            bool offScreenOk = CombatAndSupportPolicy.ComputeCrossingSmokeIntercept(
                0f, 0f, 0f, 0f, 0f, 0f, 40f, 0f, 0f, 28f, isDefensive: false, friendlyMgFireLaneClear: false, out float offLx, out _, out _);
            Assert("124. CombatAndSupportPolicy WouldSmokePointBlindFriendlyPosition protects emplacements/fire lanes and scales offensive vs close-screen distances",
                CombatAndSupportPolicy.WouldSmokePointBlindFriendlyPosition(0f, 0f, 0f, 1f, 0f, true, 8f, 0f, 0f, 60f, 0f, 16f, 26f, 10.5f) &&
                CombatAndSupportPolicy.WouldSmokePointBlindFriendlyPosition(0f, 0f, 0f, 1f, 0f, true, 22f, 0f, 3f, 60f, 0f, 16f, 26f, 10.5f) &&
                !CombatAndSupportPolicy.WouldSmokePointBlindFriendlyPosition(0f, 0f, 0f, 1f, 0f, true, 38f, 0f, 0f, 60f, 0f, 16f, 26f, 10.5f) &&
                !CombatAndSupportPolicy.WouldSmokePointBlindFriendlyPosition(0f, 0f, 0f, 1f, 0f, true, 20f, 0f, 16f, 60f, 0f, 16f, 26f, 10.5f) &&
                !CombatAndSupportPolicy.WouldSmokePointBlindFriendlyPosition(0f, 0f, 0f, 1f, 0f, true, 8f, 9f, 0f, 60f, 0f, 16f, 26f, 10.5f) &&
                closeScreenOk && defLx >= 5.0f && defLx <= 14.01f &&
                offScreenOk && offLx >= 18.0f && offLx <= 24.7f);
        }

        Assert("125. DeathScreenAndHotkeyPolicy ShouldKeepModOverlayLockActive yields mouse-look back if an overlay fails to draw",
            !DeathScreenAndHotkeyPolicy.ShouldKeepModOverlayLockActive(false, 100, 100, 100) &&
            DeathScreenAndHotkeyPolicy.ShouldKeepModOverlayLockActive(true, 100, 100, -1) &&
            DeathScreenAndHotkeyPolicy.ShouldKeepModOverlayLockActive(true, 112, 100, -1) &&
            DeathScreenAndHotkeyPolicy.ShouldKeepModOverlayLockActive(true, 140, 100, 138) &&
            !DeathScreenAndHotkeyPolicy.ShouldKeepModOverlayLockActive(true, 115, 100, -1) &&
            !DeathScreenAndHotkeyPolicy.ShouldKeepModOverlayLockActive(true, 140, 100, 120) &&
            !DeathScreenAndHotkeyPolicy.ShouldKeepModOverlayLockActive(true, 145, 130, 125));

        Assert("126. CommandAndHqPolicy ClassifyConquerAreaObjective keeps secured Operation flags as invader garrison posts and allows defender retake",
            CommandAndHqPolicy.ClassifyConquerAreaObjective(true, true, 1.0f, out bool opInvHeld, out bool opInvAttr, out float opInvProg) &&
            opInvHeld && !opInvAttr && opInvProg == 0f &&
            CommandAndHqPolicy.ClassifyConquerAreaObjective(true, false, 1.0f, out bool opDefRetakeHeld, out bool opDefRetakeAttr, out float opDefRetakeProg) &&
            !opDefRetakeHeld && opDefRetakeAttr && opDefRetakeProg == 0f &&
            !CommandAndHqPolicy.ClassifyConquerAreaObjective(true, false, 1.0f, out bool opDefHeld, out bool opDefAttr, out float opDefProg, allowDefenderRetakeWhenSecured: false) &&
            !opDefHeld && !opDefAttr && opDefProg == 0f &&
            CommandAndHqPolicy.ClassifyConquerAreaObjective(false, true, 0.35f, out bool opAtkHeld, out bool opAtkAttr, out float opAtkProg) &&
            !opAtkHeld && opAtkAttr && LogicMath.Abs(opAtkProg - 0.35f) < 1e-4f &&
            CommandAndHqPolicy.ClassifyConquerAreaObjective(false, false, 0.35f, out bool opHoldHeld, out bool opHoldAttr, out float opHoldProg) &&
            opHoldHeld && opHoldAttr && LogicMath.Abs(opHoldProg - 0.35f) < 1e-4f);

        Assert("127. CommandAndHqPolicy ComputeConquerAreaSquadTaskProgress inverts held Operation percentage into contest threat",
            LogicMath.Abs(CommandAndHqPolicy.ComputeConquerAreaSquadTaskProgress(true, true, 1.0f) - 0.0f) < 1e-4f &&
            LogicMath.Abs(CommandAndHqPolicy.ComputeConquerAreaSquadTaskProgress(true, true, 0.75f) - 0.25f) < 1e-4f &&
            LogicMath.Abs(CommandAndHqPolicy.ComputeConquerAreaSquadTaskProgress(false, true, 0.75f) - 0.75f) < 1e-4f &&
            LogicMath.Abs(CommandAndHqPolicy.ComputeConquerAreaSquadTaskProgress(true, false, 0.40f) - 0.40f) < 1e-4f);

        Assert("128. CommandAndHqPolicy CanCandidateBeSelectedForGarrison honors on-flag presence and strict vs fallback passes",
            CommandAndHqPolicy.CanCandidateBeSelectedForGarrison(false, true, true, true, false, false) &&
            !CommandAndHqPolicy.CanCandidateBeSelectedForGarrison(false, false, true, false, false, false) &&
            CommandAndHqPolicy.CanCandidateBeSelectedForGarrison(false, false, true, false, true, false) &&
            !CommandAndHqPolicy.CanCandidateBeSelectedForGarrison(false, false, true, false, true, true) &&
            !CommandAndHqPolicy.CanCandidateBeSelectedForGarrison(false, false, false, true, true, false));

        Assert("129. SurrenderPolicy EvaluateSectorOverrunSurrender forces surrender at match end for every fanatic/Eastern faction",
            SurrenderPolicy.EvaluateSectorOverrunSurrender("Japan", "UnitedStates", false, false, true, true, 1.0f, true, false, 10f, 0.50f, false, isBattleEnded: true) == SectorOverrunSurrenderDecision.AllowSurrender &&
            SurrenderPolicy.EvaluateSectorOverrunSurrender("Gurkha", "Germany", false, false, true, true, 1.0f, false, false, 10f, 0.50f, false, isBattleEnded: true) == SectorOverrunSurrenderDecision.AllowSurrender &&
            SurrenderPolicy.EvaluateSectorOverrunSurrender("Finland", "Ussr", false, false, true, true, 1.0f, false, false, 10f, 0.50f, false, isBattleEnded: true) == SectorOverrunSurrenderDecision.AllowSurrender &&
            SurrenderPolicy.EvaluateSectorOverrunSurrender("Germany", "Ussr", false, false, true, true, 1.0f, false, false, 10f, 0.50f, false, isBattleEnded: true) == SectorOverrunSurrenderDecision.AllowSurrender &&
            SurrenderPolicy.EvaluateSectorOverrunSurrender("Ussr", "Germany", false, false, true, true, 1.0f, false, false, 10f, 0.50f, false, isBattleEnded: true) == SectorOverrunSurrenderDecision.AllowSurrender);

        Assert("130. SurrenderPolicy ShouldAllowMatchEndVehicleCrewSurrender and ShouldBlockAiCombatAfterBattleEnd guard match-end ceasefire",
            !SurrenderPolicy.ShouldAllowMatchEndVehicleCrewSurrender(false, false, false, true) &&
            SurrenderPolicy.ShouldAllowMatchEndVehicleCrewSurrender(true, false, false, true) &&
            !SurrenderPolicy.ShouldAllowMatchEndVehicleCrewSurrender(true, false, true, true) &&
            !SurrenderPolicy.ShouldAllowMatchEndVehicleCrewSurrender(true, true, false, true) &&
            SurrenderPolicy.ShouldAllowMatchEndVehicleCrewSurrender(false, false, false, false) &&
            SurrenderPolicy.ShouldBlockAiCombatAfterBattleEnd(true, true, false) &&
            !SurrenderPolicy.ShouldBlockAiCombatAfterBattleEnd(true, true, true) &&
            !SurrenderPolicy.ShouldBlockAiCombatAfterBattleEnd(true, false, false) &&
            !SurrenderPolicy.ShouldBlockAiCombatAfterBattleEnd(false, true, false));

        Assert("131. GrenadeAvoidancePolicy ShouldIgnoreFriendlyGrenade waits out fast un-bounced airborne friendly throws while keeping enemy/landed/short-fuse throws reactive",
            !GrenadeAvoidancePolicy.ShouldIgnoreFriendlyGrenade(false, false, 9.0f, 7.5f, 0.2f, 20.0f, false, hasImpacted: false, fuseRemainingSec: 3.0f) &&
            GrenadeAvoidancePolicy.ShouldIgnoreFriendlyGrenade(true, false, 8.0f, 7.5f, 0.2f, 20.0f, true, hasImpacted: false, fuseRemainingSec: 3.0f) &&
            !GrenadeAvoidancePolicy.ShouldIgnoreFriendlyGrenade(true, false, 8.0f, 7.5f, 0.2f, 20.0f, true, hasImpacted: false, fuseRemainingSec: 1.0f) &&
            GrenadeAvoidancePolicy.ShouldIgnoreFriendlyGrenade(true, false, 8.0f, 7.5f, 0.2f, 20.0f, false, hasImpacted: true, fuseRemainingSec: 2.0f) &&
            !GrenadeAvoidancePolicy.ShouldIgnoreFriendlyGrenade(true, false, 8.0f, 7.5f, 0.2f, 20.0f, true, hasImpacted: true, fuseRemainingSec: 2.0f) &&
            !GrenadeAvoidancePolicy.ShouldIgnoreFriendlyGrenade(true, false, 8.0f, 7.5f, 0.8f, 1.0f, false, hasImpacted: true, fuseRemainingSec: 2.0f) &&
            !GrenadeAvoidancePolicy.ShouldIgnoreFriendlyGrenade(true, true, 8.0f, 7.5f, 0.2f, 20.0f, false, hasImpacted: false, fuseRemainingSec: 3.0f));

        {
            float escFragNear = GrenadeAvoidancePolicy.ComputeGrenadeEscapeDistance(2.0f, 7.5f, false);
            float escFragMid = GrenadeAvoidancePolicy.ComputeGrenadeEscapeDistance(6.0f, 7.5f, false);
            float escWpSmall = GrenadeAvoidancePolicy.ComputeGrenadeEscapeDistance(2.0f, 3.0f, true);
            Assert("132. GrenadeAvoidancePolicy ComputeGrenadeEscapeDistance clears 2.0x fragments without inflating small WP/incendiary blasts",
                escFragNear >= 15.0f && escFragNear <= 18.0f &&
                (2.0f + escFragNear) >= (Math.Max(GrenadeAvoidancePolicy.MinTrackedBlastRadiusMeters, 7.5f) * GrenadeAvoidancePolicy.FragmentsRadiusMult + 2.5f - 0.01f) &&
                escFragMid >= 11.0f &&
                (2.0f + escWpSmall) <= 8.5f &&
                escWpSmall >= 4.5f);
        }

        Assert("133. GrenadeAvoidancePolicy ShouldBraceProneAtEscapeDestination avoids premature prone while able to flee, bracing at <=0.50s or when pinned",
            !GrenadeAvoidancePolicy.ShouldBraceProneAtEscapeDestination(11.0f, 7.5f, 1.5f, true, false, false, true, canContinueFleeing: true) &&
            GrenadeAvoidancePolicy.ShouldBraceProneAtEscapeDestination(11.0f, 7.5f, 1.5f, true, false, false, true, canContinueFleeing: false) &&
            GrenadeAvoidancePolicy.ShouldBraceProneAtEscapeDestination(8.0f, 7.5f, 0.45f, true, false, false, false, canContinueFleeing: true) &&
            !GrenadeAvoidancePolicy.ShouldBraceProneAtEscapeDestination(8.0f, 7.5f, 1.5f, true, false, false, false, canContinueFleeing: true) &&
            !GrenadeAvoidancePolicy.ShouldBraceProneAtEscapeDestination(8.0f, 7.5f, 0.45f, true, true, false, true, canContinueFleeing: false) &&
            !GrenadeAvoidancePolicy.ShouldBraceProneAtEscapeDestination(8.0f, 7.5f, 0.45f, true, false, true, true, canContinueFleeing: false) &&
            !GrenadeAvoidancePolicy.ShouldBraceProneAtEscapeDestination(8.0f, 7.5f, 0.45f, false, false, false, true, canContinueFleeing: false) &&
            !GrenadeAvoidancePolicy.ShouldBraceProneAtEscapeDestination(18.0f, 7.5f, 0.45f, true, false, false, true, canContinueFleeing: false));

        Assert("134. CommandAndHqPolicy ComputeTargetGarrisonCount enforces hold-first defender garrisons and honors invader F6 garrison modes",
            CommandAndHqPolicy.ComputeTargetGarrisonCount(true, 2, 1, 0, 1, true, 0.22f, -1f, -1) == 1 &&
            CommandAndHqPolicy.ComputeTargetGarrisonCount(true, 3, 1, 0, 1, true, 0.22f, -1f, -1) == 2 &&
            CommandAndHqPolicy.ComputeTargetGarrisonCount(true, 3, 1, 1, 2, true, 0.22f, -1f, -1) == 3 &&
            CommandAndHqPolicy.ComputeTargetGarrisonCount(true, 4, 1, 0, 1, true, 0.22f, -1f, -1) == 3 &&
            CommandAndHqPolicy.ComputeTargetGarrisonCount(true, 4, 1, 1, 2, true, 0.22f, -1f, -1) == 4 &&
            CommandAndHqPolicy.ComputeTargetGarrisonCount(true, 6, 1, 1, 2, true, 0.22f, -1f, -1) == 6 &&
            CommandAndHqPolicy.ComputeTargetGarrisonCount(false, 4, 1, 0, 2, true, 0.22f, -1f, 0) == 0 &&
            CommandAndHqPolicy.ComputeTargetGarrisonCount(false, 4, 1, 0, 2, true, 0.22f, -1f, 1) == 1 &&
            CommandAndHqPolicy.ComputeTargetGarrisonCount(false, 4, 1, 0, 2, true, 0.22f, -1f, 2) == 2 &&
            CommandAndHqPolicy.ComputeTargetGarrisonCount(false, 4, 1, 0, 2, true, 0.22f, 0.0f, -1) == 0 &&
            CommandAndHqPolicy.ComputeTargetGarrisonCount(false, 4, 1, 0, 2, true, 0.22f, -1f, -1) == 1 &&
            CommandAndHqPolicy.ComputeTargetGarrisonCount(false, 6, 1, 1, 2, true, 0.22f, -1f, -1) == 2);

        Assert("135. CommandAndHqPolicy freshly lost objective skips staging and caps non-fresh stage duration to 8s",
            CommandAndHqPolicy.EvaluateCoordinatedCounterattackStaging(true, true, 90f, 60f, false, 100f, 0f, false, freshlyLostObjective: true) == CoordinatedCounterattackAction.DirectPush &&
            CommandAndHqPolicy.EvaluateCoordinatedCounterattackStaging(true, true, 90f, 110f, false, 100f, 0f, false, freshlyLostObjective: false) == CoordinatedCounterattackAction.StageForReinforcements &&
            LogicMath.Abs(CommandAndHqPolicy.ComputeCounterattackStageDurationSeconds(true) - 0.0f) < 1e-4f &&
            LogicMath.Abs(CommandAndHqPolicy.ComputeCounterattackStageDurationSeconds(false) - 8.0f) < 1e-4f);

        {
            CoverAndStancePolicy.ComputeSquadTetherCoverPenalty(100f, 80f, 0.5f, out float multClose, out float addClose);
            CoverAndStancePolicy.ComputeSquadTetherCoverPenalty(900f, 256f, 0.0f, out float multOff, out float addOff);
            CoverAndStancePolicy.ComputeSquadTetherCoverPenalty(900f, 256f, 0.5f, out float multDisc, out float addDisc);
            CoverAndStancePolicy.ComputeSquadTetherCoverPenalty(900f, 256f, 1.0f, out float multBal, out float addBal);
            Assert("136. CoverAndStancePolicy ComputeSquadTetherCoverPenalty softly pulls cover search back toward squad leader",
                multClose == 1.0f && addClose == 0.0f &&
                multOff > multDisc && multDisc > multBal && multBal > 1.0f &&
                addOff > addDisc && addDisc > addBal && addBal > 0.0f);
        }

        Assert("137. VehicleAndTurretPolicy EvaluateTankUnstickDirection falls back to reverse nudge and repath when nose-blocked",
            VehicleAndTurretPolicy.EvaluateTankUnstickDirection(false, false, 1.3f, true) == TankUnstickAction.None &&
            VehicleAndTurretPolicy.EvaluateTankUnstickDirection(false, false, 2.0f, true) == TankUnstickAction.ForwardAssist &&
            VehicleAndTurretPolicy.EvaluateTankUnstickDirection(true, false, 2.5f, true) == TankUnstickAction.None &&
            VehicleAndTurretPolicy.EvaluateTankUnstickDirection(true, false, 3.2f, true) == TankUnstickAction.ReverseNudgeAndRepath &&
            VehicleAndTurretPolicy.EvaluateTankUnstickDirection(true, true, 4.0f, true) == TankUnstickAction.None);

        {
            var clusters = new VoiceEngagementCluster[16];
            bool firstContact = VisionAcousticsPolicy.EvaluateAndRecordSpottingCallout(clusters, 10.0f, 0f, 0f, VoiceCalloutClass.SpotInfantry, false);
            bool sameClusterRepeat = VisionAcousticsPolicy.EvaluateAndRecordSpottingCallout(clusters, 15.0f, 30f, 0f, VoiceCalloutClass.SpotInfantry, false);
            bool newFlankContact = VisionAcousticsPolicy.EvaluateAndRecordSpottingCallout(clusters, 16.0f, 65f, 0f, VoiceCalloutClass.SpotInfantry, false);
            Assert("138. VisionAcousticsPolicy engagement cluster fires SpotInfantry once per 45m cluster across squads and allows new flanks >45m",
                firstContact && !sameClusterRepeat && newFlankContact);

            VisionAcousticsPolicy.TouchEngagementClusterCombat(clusters, 20.0f, 5f, 0f);
            bool stillCoolingDown = VisionAcousticsPolicy.EvaluateAndRecordSpottingCallout(clusters, 23.0f, 10f, 0f, VoiceCalloutClass.SpotInfantry, false);
            VisionAcousticsPolicy.TouchEngagementClusterCombat(clusters, 24.0f, 5f, 0f);
            bool rearmedDuringCombat = VisionAcousticsPolicy.EvaluateAndRecordSpottingCallout(clusters, 26.0f, 10f, 0f, VoiceCalloutClass.SpotInfantry, false);
            Assert("139. VisionAcousticsPolicy combat touches no longer permanently silence SpotInfantry; re-arms after >=15s cooldown",
                !stillCoolingDown && rearmedDuringCombat);
        }

        {
            var clusters2 = new VoiceEngagementCluster[16];
            bool firstUnderEmergent = VisionAcousticsPolicy.EvaluateAndRecordSpottingCallout(clusters2, 10.0f, 0f, 0f, VoiceCalloutClass.SpotInfantry, true);
            bool repeatUnderEmergent = VisionAcousticsPolicy.EvaluateAndRecordSpottingCallout(clusters2, 24.0f, 10f, 0f, VoiceCalloutClass.SpotInfantry, true);
            bool rearmedUnderEmergent = VisionAcousticsPolicy.EvaluateAndRecordSpottingCallout(clusters2, 29.0f, 10f, 0f, VoiceCalloutClass.SpotInfantry, true);
            bool firstArmorEscalation = VisionAcousticsPolicy.EvaluateAndRecordSpottingCallout(clusters2, 12.0f, 12f, 0f, VoiceCalloutClass.SpotArmor, true);
            bool repeatArmorSuppressed = VisionAcousticsPolicy.EvaluateAndRecordSpottingCallout(clusters2, 28.0f, 20f, 0f, VoiceCalloutClass.SpotArmor, true);
            bool rearmedArmor = VisionAcousticsPolicy.EvaluateAndRecordSpottingCallout(clusters2, 33.0f, 18f, 0f, VoiceCalloutClass.SpotArmor, true);
            bool firstArtyEscalation = VisionAcousticsPolicy.EvaluateAndRecordSpottingCallout(clusters2, 18.0f, 15f, 0f, VoiceCalloutClass.SpotArtillery, true);
            bool repeatArtySuppressed = VisionAcousticsPolicy.EvaluateAndRecordSpottingCallout(clusters2, 35.0f, 18f, 0f, VoiceCalloutClass.SpotArtillery, true);
            bool rearmedArty = VisionAcousticsPolicy.EvaluateAndRecordSpottingCallout(clusters2, 39.0f, 15f, 0f, VoiceCalloutClass.SpotArtillery, true);
            Assert("140. VisionAcousticsPolicy active Emergent combat allows SpotInfantry (18s cd) and SpotArmor/SpotArtillery (20s cd) independently",
                firstUnderEmergent && !repeatUnderEmergent && rearmedUnderEmergent &&
                firstArmorEscalation && !repeatArmorSuppressed && rearmedArmor &&
                firstArtyEscalation && !repeatArtySuppressed && rearmedArty);

            bool bark1 = VisionAcousticsPolicy.TryConsumeSpatialNonUrgentBark(clusters2, 30.0f, 0f, 0f);
            bool bark2TooClose = VisionAcousticsPolicy.TryConsumeSpatialNonUrgentBark(clusters2, 31.5f, 20f, 0f);
            bool bark3Distant = VisionAcousticsPolicy.TryConsumeSpatialNonUrgentBark(clusters2, 31.6f, 45f, 0f);
            bool bark4AfterCooldown = VisionAcousticsPolicy.TryConsumeSpatialNonUrgentBark(clusters2, 33.0f, 10f, 0f);
            Assert("141. VisionAcousticsPolicy spaces non-urgent barks within 32m / 2.75s while allowing distant >32m squads",
                bark1 && !bark2TooClose && bark3Distant && bark4AfterCooldown);
        }

        Assert("142. CoverAndStancePolicy ShouldEndUnstickPathDetour keeps 18-24m A* detours active while moving or requesting a path",
            !CoverAndStancePolicy.ShouldEndUnstickPathDetour(100.0f, 0.5f, false, false) &&
            !CoverAndStancePolicy.ShouldEndUnstickPathDetour(100.0f, 2.0f, true, false) &&
            !CoverAndStancePolicy.ShouldEndUnstickPathDetour(100.0f, 2.0f, false, true) &&
            CoverAndStancePolicy.ShouldEndUnstickPathDetour(4.0f, 0.5f, true, false) &&
            CoverAndStancePolicy.ShouldEndUnstickPathDetour(100.0f, 1.5f, false, false));

        Assert("143. CoverAndStancePolicy ShouldAllowTrenchStepOffCheck enables pathCreationFails > 0 step-off when stalled outside cover",
            CoverAndStancePolicy.ShouldAllowTrenchStepOffCheck(true, 0, false, false) &&
            CoverAndStancePolicy.ShouldAllowTrenchStepOffCheck(false, 2, false, false) &&
            !CoverAndStancePolicy.ShouldAllowTrenchStepOffCheck(false, 0, false, false) &&
            !CoverAndStancePolicy.ShouldAllowTrenchStepOffCheck(false, 2, true, false) &&
            !CoverAndStancePolicy.ShouldAllowTrenchStepOffCheck(false, 2, false, true));

        Assert("144. GrenadeAvoidancePolicy ShouldTrackLiveGrenade excludes pure smoke and zero-damage non-incendiaries while tracking lethal, phosphorus, and incendiary grenades",
            !GrenadeAvoidancePolicy.ShouldTrackLiveGrenade(true, false, 0f, false) &&
            !GrenadeAvoidancePolicy.ShouldTrackLiveGrenade(true, true, 50f, true) &&
            GrenadeAvoidancePolicy.ShouldTrackLiveGrenade(false, true, 50f, false) &&
            !GrenadeAvoidancePolicy.ShouldTrackLiveGrenade(false, false, 0f, false) &&
            GrenadeAvoidancePolicy.ShouldTrackLiveGrenade(false, false, 120f, false) &&
            GrenadeAvoidancePolicy.ShouldTrackLiveGrenade(false, false, 0f, true));

        {
            float step0 = GrenadeAvoidancePolicy.ComputeDirectionalEscapeStepDistance(3.0f, 0f, 1.0f, 0f, 7.5f, false);
            float step60 = GrenadeAvoidancePolicy.ComputeDirectionalEscapeStepDistance(3.0f, 0f, 0.5f, 0.8660254f, 7.5f, false);
            double endX = 3.0 + step60 * 0.5;
            double endZ = step60 * 0.8660254;
            double endDist = Math.Sqrt(endX * endX + endZ * endZ);
            Assert("145. GrenadeAvoidancePolicy ComputeDirectionalEscapeStepDistance compensates angled escape bearings via law of cosines to clear targetSafeDist from grenade",
                step60 > step0 &&
                endDist >= GrenadeAvoidancePolicy.ComputeTargetSafeDistance(7.5f, false) - 0.05);
        }

        {
            float sFullClear = GrenadeAvoidancePolicy.ScoreGrenadeEscapeCandidateV2(true, false, 16.0f, 7.5f, 15.0f, 0, false);
            float sExposedClose = GrenadeAvoidancePolicy.ScoreGrenadeEscapeCandidateV2(true, false, 7.0f, 7.5f, 15.0f, 0, false);
            float sSolidShield = GrenadeAvoidancePolicy.ScoreGrenadeEscapeCandidateV2(false, true, 6.0f, 7.5f, 15.0f, 1, false);
            float sPointBlankShield = GrenadeAvoidancePolicy.ScoreGrenadeEscapeCandidateV2(true, true, 2.0f, 7.5f, 15.0f, 0, false);
            Assert("146. GrenadeAvoidancePolicy ScoreGrenadeEscapeCandidateV2 ranks safe full-clearance and solidly shielded spots above exposed or point-blank spots",
                sFullClear > sExposedClose &&
                sSolidShield > sExposedClose &&
                sFullClear > sPointBlankShield);
        }

        {
            float reach18 = GrenadeAvoidancePolicy.EstimateHumanSprintReachMeters(1.8f);
            float sReachableCover = GrenadeAvoidancePolicy.ScoreGrenadeEscapeCandidateV2(false, true, 6.0f, 7.5f, 15.0f, 1, false, botStepDistMeters: 5.0f, reachableSprintMeters: reach18);
            float sUnreachableOpen = GrenadeAvoidancePolicy.ScoreGrenadeEscapeCandidateV2(true, false, 16.0f, 7.5f, 15.0f, 0, false, botStepDistMeters: 14.0f, reachableSprintMeters: reach18);
            Assert("147. GrenadeAvoidancePolicy prefers reachable hard cover over unreachable open sprints at honest 1.0x human speed",
                reach18 > 7.0f && reach18 < 8.5f &&
                sReachableCover > sUnreachableOpen);
        }

        {
            float softStandoff = VehicleAndTurretPolicy.ComputeTransportObjectiveDismountStandoff(30.0f, isSoftSkinnedUnarmed: true);
            float apcStandoff = VehicleAndTurretPolicy.ComputeTransportObjectiveDismountStandoff(30.0f, isSoftSkinnedUnarmed: false);
            Assert("148. VehicleAndTurretPolicy enforces tiered objective dismount standoffs, outer +35m defilade unload, and quiet-flag / water holds",
                softStandoff >= 85.0f && softStandoff <= 120.0f &&
                apcStandoff >= 55.0f && apcStandoff <= 80.0f &&
                softStandoff > apcStandoff &&
                VehicleAndTurretPolicy.ShouldTransportDismountForObjectiveApproach(true, true, false, true, true, 90.0f, 30.0f, true, false) &&
                !VehicleAndTurretPolicy.ShouldTransportDismountForObjectiveApproach(true, true, false, true, true, 90.0f, 30.0f, false, false) &&
                !VehicleAndTurretPolicy.ShouldTransportDismountForObjectiveApproach(true, true, false, true, true, 120.0f, 30.0f, true, false) &&
                VehicleAndTurretPolicy.ShouldTransportDismountForObjectiveApproach(true, true, false, true, true, 120.0f, 30.0f, true, inDefiladeFromObjective: true) &&
                !VehicleAndTurretPolicy.ShouldTransportDismountForObjectiveApproach(true, true, false, true, objectiveIsHostileOrHot: false, 40.0f, 30.0f, true, true) &&
                !VehicleAndTurretPolicy.ShouldTransportDismountForObjectiveApproach(true, true, inWaterOrAfloat: true, true, true, 40.0f, 30.0f, true, true));
        }

        Assert("149. VehicleAndTurretPolicy triggers non-omniscient transport dismount on direct sight, gunfire, radio intel, or close LOS while ignoring hidden non-LOS ambushes",
            VehicleAndTurretPolicy.ShouldTransportDismountForNonOmniscientContact(true, true, false, true, true, 100.0f, false, -1f, false, 999f, false, 999f) &&
            !VehicleAndTurretPolicy.ShouldTransportDismountForNonOmniscientContact(true, true, false, false, true, 100.0f, false, -1f, false, 999f, false, 999f) &&
            VehicleAndTurretPolicy.ShouldTransportDismountForNonOmniscientContact(true, true, false, true, false, 999f, true, 85.0f, false, 999f, false, 999f) &&
            !VehicleAndTurretPolicy.ShouldTransportDismountForNonOmniscientContact(true, true, false, false, false, 999f, true, 85.0f, false, 999f, false, 999f) &&
            VehicleAndTurretPolicy.ShouldTransportDismountForNonOmniscientContact(true, true, false, false, false, 999f, true, 55.0f, false, 999f, false, 999f) &&
            VehicleAndTurretPolicy.ShouldTransportDismountForNonOmniscientContact(true, true, false, true, false, 999f, false, -1f, true, 95.0f, false, 999f) &&
            !VehicleAndTurretPolicy.ShouldTransportDismountForNonOmniscientContact(true, true, false, false, false, 999f, false, -1f, true, 95.0f, false, 999f) &&
            VehicleAndTurretPolicy.ShouldTransportDismountForNonOmniscientContact(true, true, false, false, false, 999f, false, -1f, false, 999f, true, 40.0f) &&
            !VehicleAndTurretPolicy.ShouldTransportDismountForNonOmniscientContact(true, true, false, true, false, 999f, false, -1f, false, 999f, false, 999f));

        Assert("150. VehicleAndTurretPolicy limits full-squad OrderLeaveVehicle to unarmed or doomed transports so armed halftracks keep crew",
            VehicleAndTurretPolicy.ShouldIssueSquadOrderLeaveVehicleAfterDismount(true, false) &&
            VehicleAndTurretPolicy.ShouldIssueSquadOrderLeaveVehicleAfterDismount(false, true) &&
            !VehicleAndTurretPolicy.ShouldIssueSquadOrderLeaveVehicleAfterDismount(false, false));

        {
            float softClose = VehicleAndTurretPolicy.ComputeTransportObjectiveDismountStandoff(30.0f, true, 0.75f);
            float softBal = VehicleAndTurretPolicy.ComputeTransportObjectiveDismountStandoff(30.0f, true, 1.0f);
            float softCaut = VehicleAndTurretPolicy.ComputeTransportObjectiveDismountStandoff(30.0f, true, 1.3f);
            Assert("151. VehicleAndTurretPolicy TransportDismountDistanceScale clamps [0.50, 1.80] and scales objective standoff & outer defilade band cleanly across Close/Balanced/Cautious",
                Math.Abs(VehicleAndTurretPolicy.ClampTransportDismountDistanceScale(0.10f) - 0.50f) < 0.001f &&
                Math.Abs(VehicleAndTurretPolicy.ClampTransportDismountDistanceScale(3.00f) - 1.80f) < 0.001f &&
                Math.Abs(VehicleAndTurretPolicy.ClampTransportDismountDistanceScale(float.NaN) - 1.00f) < 0.001f &&
                softClose < softBal && softBal < softCaut &&
                VehicleAndTurretPolicy.ComputeTransportDefiladeOuterBand(1.3f) > VehicleAndTurretPolicy.ComputeTransportDefiladeOuterBand(1.0f) &&
                !VehicleAndTurretPolicy.ShouldTransportDismountForObjectiveApproach(true, true, false, true, true, 85.0f, 30.0f, true, false, distanceScale: 0.75f) &&
                VehicleAndTurretPolicy.ShouldTransportDismountForObjectiveApproach(true, true, false, true, true, 120.0f, 30.0f, true, false, distanceScale: 1.3f) &&
                VehicleAndTurretPolicy.ShouldTransportDismountForObjectiveApproach(true, true, false, true, true, 160.0f, 30.0f, true, inDefiladeFromObjective: true, distanceScale: 1.3f));
        }

        Assert("152. CommandAndHqPolicy.ShouldUseAllLostRallyFocus disables all-lost rally for Classic Operation invaders while preserving defender & Dynamic Conquest rallies",
            !CommandAndHqPolicy.ShouldUseAllLostRallyFocus(0, 2, 3, true, isDefenderFaction: false, hasAnyScriptedObjective: false, allUnheldScriptedNeutral: true) &&
            !CommandAndHqPolicy.ShouldUseAllLostRallyFocus(0, 2, 3, true, isDefenderFaction: false, hasAnyScriptedObjective: false, allUnheldScriptedNeutral: false) &&
            CommandAndHqPolicy.ShouldUseAllLostRallyFocus(0, 2, 3, true, isDefenderFaction: true, hasAnyScriptedObjective: false, allUnheldScriptedNeutral: false) &&
            !CommandAndHqPolicy.ShouldUseAllLostRallyFocus(0, 2, 3, true, isDefenderFaction: false, hasAnyScriptedObjective: true, allUnheldScriptedNeutral: true) &&
            CommandAndHqPolicy.ShouldUseAllLostRallyFocus(0, 2, 3, true, isDefenderFaction: false, hasAnyScriptedObjective: true, allUnheldScriptedNeutral: false));

        Assert("153. GrenadeAvoidancePolicy ShouldIgnoreHeldGrenade ignores live held grenades only while thrower is alive/active and fuse > 1.2s",
            GrenadeAvoidancePolicy.ShouldIgnoreHeldGrenade(true, true, 3.0f) &&
            !GrenadeAvoidancePolicy.ShouldIgnoreHeldGrenade(false, true, 3.0f) &&
            !GrenadeAvoidancePolicy.ShouldIgnoreHeldGrenade(true, false, 3.0f) &&
            !GrenadeAvoidancePolicy.ShouldIgnoreHeldGrenade(true, true, 1.2f) &&
            !GrenadeAvoidancePolicy.ShouldIgnoreHeldGrenade(true, true, 0.8f));

        Assert("154. GrenadeAvoidancePolicy ShouldIgnoreFriendlyGrenade ignores slow high-arc un-impacted friendly lobs until first bounce while keeping enemy throws reactive",
            GrenadeAvoidancePolicy.ShouldIgnoreFriendlyGrenade(true, false, 4.0f, 7.5f, 0.5f, 2.0f, true, hasImpacted: false, fuseRemainingSec: 2.8f) &&
            !GrenadeAvoidancePolicy.ShouldIgnoreFriendlyGrenade(true, false, 3.0f, 7.5f, 0.1f, 2.0f, true, hasImpacted: true, fuseRemainingSec: 2.8f) &&
            !GrenadeAvoidancePolicy.ShouldIgnoreFriendlyGrenade(true, false, 3.0f, 7.5f, 0.1f, 12.0f, true, hasImpacted: true, fuseRemainingSec: 2.8f) &&
            !GrenadeAvoidancePolicy.ShouldIgnoreFriendlyGrenade(false, false, 8.0f, 7.5f, 0.2f, 2.0f, true, hasImpacted: false, fuseRemainingSec: 2.8f) &&
            !GrenadeAvoidancePolicy.ShouldIgnoreFriendlyGrenade(false, false, 8.0f, 7.5f, 0.2f, 20.0f, true, hasImpacted: false, fuseRemainingSec: 2.8f));

        Assert("155. GrenadeAvoidancePolicy ShouldInferGrenadeImpactFallback skips held grenades, already-impacted throws, and parabolic arc apexes while catching settled grenades",
            !GrenadeAvoidancePolicy.ShouldInferGrenadeImpactFallback(isHeldInHand: true, hasImpacted: false, elapsedSinceReleasedSec: 1.0f, speedSq: 0.0f) &&
            !GrenadeAvoidancePolicy.ShouldInferGrenadeImpactFallback(isHeldInHand: false, hasImpacted: true, elapsedSinceReleasedSec: 1.0f, speedSq: 0.0f) &&
            !GrenadeAvoidancePolicy.ShouldInferGrenadeImpactFallback(isHeldInHand: false, hasImpacted: false, elapsedSinceReleasedSec: 0.80f, speedSq: 6.0f) &&
            !GrenadeAvoidancePolicy.ShouldInferGrenadeImpactFallback(isHeldInHand: false, hasImpacted: false, elapsedSinceReleasedSec: 0.40f, speedSq: 0.5f) &&
            GrenadeAvoidancePolicy.ShouldInferGrenadeImpactFallback(isHeldInHand: false, hasImpacted: false, elapsedSinceReleasedSec: 0.65f, speedSq: 2.25f) &&
            GrenadeAvoidancePolicy.ShouldInferGrenadeImpactFallback(isHeldInHand: false, hasImpacted: false, elapsedSinceReleasedSec: 0.90f, speedSq: 0.2f));

        Assert("156. CommandAndHqPolicy ResolveHqOverlaySideIndex blocks cross-side leaks for known teams while keeping pure spectator fallbacks",
            CommandAndHqPolicy.ResolveHqOverlaySideIndex(knownPlayerSide: 0, hasSide0Data: false, hasSide1Data: true) == -1 &&
            CommandAndHqPolicy.ResolveHqOverlaySideIndex(knownPlayerSide: 1, hasSide0Data: true, hasSide1Data: false) == -1 &&
            CommandAndHqPolicy.ResolveHqOverlaySideIndex(knownPlayerSide: 0, hasSide0Data: true, hasSide1Data: true) == 0 &&
            CommandAndHqPolicy.ResolveHqOverlaySideIndex(knownPlayerSide: 1, hasSide0Data: true, hasSide1Data: true) == 1 &&
            CommandAndHqPolicy.ResolveHqOverlaySideIndex(knownPlayerSide: -1, hasSide0Data: true, hasSide1Data: true) == 0 &&
            CommandAndHqPolicy.ResolveHqOverlaySideIndex(knownPlayerSide: -1, hasSide0Data: false, hasSide1Data: true) == 1 &&
            CommandAndHqPolicy.ResolveHqOverlaySideIndex(knownPlayerSide: -1, hasSide0Data: false, hasSide1Data: false) == -1);

        Assert("157. CoverAndStancePolicy ShouldSidestepFriendlyFireBlock waits longer for moving runners, triggers sooner for anchored/player blockers, and respects cooldown/locks",
            !CoverAndStancePolicy.ShouldSidestepFriendlyFireBlock(true, 10.70f, 10.00f, 0f, false, false, false, false, false, blockingFriendAnchoredOrPlayer: false) &&
            CoverAndStancePolicy.ShouldSidestepFriendlyFireBlock(true, 11.00f, 10.00f, 0f, false, false, false, false, false, blockingFriendAnchoredOrPlayer: false) &&
            !CoverAndStancePolicy.ShouldSidestepFriendlyFireBlock(true, 10.40f, 10.00f, 0f, false, false, false, false, false, blockingFriendAnchoredOrPlayer: true) &&
            CoverAndStancePolicy.ShouldSidestepFriendlyFireBlock(true, 10.60f, 10.00f, 0f, false, false, false, false, false, blockingFriendAnchoredOrPlayer: true) &&
            !CoverAndStancePolicy.ShouldSidestepFriendlyFireBlock(false, 11.00f, 10.00f, 0f, false, false, false, false, false, true) &&
            !CoverAndStancePolicy.ShouldSidestepFriendlyFireBlock(true, 11.00f, 10.00f, 0f, isMoving: true, false, false, false, false, true) &&
            !CoverAndStancePolicy.ShouldSidestepFriendlyFireBlock(true, 11.00f, 10.00f, 0f, false, isProne: true, false, false, false, true) &&
            !CoverAndStancePolicy.ShouldSidestepFriendlyFireBlock(true, 11.00f, 10.00f, 0f, false, false, usingBipod: true, false, false, true) &&
            !CoverAndStancePolicy.ShouldSidestepFriendlyFireBlock(true, 11.00f, 10.00f, 0f, false, false, false, onBridge: true, false, true) &&
            !CoverAndStancePolicy.ShouldSidestepFriendlyFireBlock(true, 11.00f, 10.00f, 0f, false, false, false, false, inPointBlankMelee: true, true) &&
            !CoverAndStancePolicy.ShouldSidestepFriendlyFireBlock(true, 11.00f, 10.00f, nextSidestepTime: 12.00f, false, false, false, false, false, true));

        Assert("158. CoverAndStancePolicy ShouldDropBlockedStandingPoseUnderFire drops blocked standing bots only under fire or suppression",
            CoverAndStancePolicy.ShouldDropBlockedStandingPoseUnderFire(ffBlocked: true, wallBlocked: false, underFireActive: true, suppression: 0f) &&
            CoverAndStancePolicy.ShouldDropBlockedStandingPoseUnderFire(ffBlocked: false, wallBlocked: true, underFireActive: false, suppression: 15.0f) &&
            !CoverAndStancePolicy.ShouldDropBlockedStandingPoseUnderFire(ffBlocked: false, wallBlocked: false, underFireActive: true, suppression: 30.0f) &&
            !CoverAndStancePolicy.ShouldDropBlockedStandingPoseUnderFire(ffBlocked: true, wallBlocked: true, underFireActive: false, suppression: 14.9f));

        Assert("159. VisionAcousticsPolicy wakes fire-blocked or closely flanked targets on incoming fire and unlocks under-fire turns",
            VisionAcousticsPolicy.ShouldEnqueueUnderFireWake(hasVisibleTarget: false, alreadyTargetingAttacker: false, isFireBlocked: false, directHit: false, 60f, 999f, 20f, 0f) &&
            VisionAcousticsPolicy.ShouldEnqueueUnderFireWake(hasVisibleTarget: true, alreadyTargetingAttacker: false, isFireBlocked: true, directHit: false, 15f, 35f, 20f, 0f) &&
            !VisionAcousticsPolicy.ShouldEnqueueUnderFireWake(hasVisibleTarget: true, alreadyTargetingAttacker: false, isFireBlocked: true, directHit: false, 15f, 35f, 20.3f, 20.0f) &&
            !VisionAcousticsPolicy.ShouldEnqueueUnderFireWake(hasVisibleTarget: true, alreadyTargetingAttacker: true, isFireBlocked: true, directHit: true, 15f, 15f, 20f, 0f) &&
            VisionAcousticsPolicy.ShouldEnqueueUnderFireWake(hasVisibleTarget: true, alreadyTargetingAttacker: false, isFireBlocked: false, directHit: false, 18f, 30f, 20f, 0f) &&
            VisionAcousticsPolicy.ShouldEnqueueUnderFireWake(hasVisibleTarget: true, alreadyTargetingAttacker: false, isFireBlocked: false, directHit: true, 45f, 30f, 20f, 0f) &&
            !VisionAcousticsPolicy.ShouldEnqueueUnderFireWake(hasVisibleTarget: true, alreadyTargetingAttacker: false, isFireBlocked: false, directHit: false, 45f, 18f, 20f, 0f) &&
            VisionAcousticsPolicy.ShouldAllowUnderFireTurnWhileFireBlocked(hasFireableEnemy: true, underFireActive: true, ffBlocked: true, wallBlocked: false, alreadyTargetingAttacker: false) &&
            VisionAcousticsPolicy.ShouldAllowUnderFireTurnWhileFireBlocked(hasFireableEnemy: true, underFireActive: true, ffBlocked: false, wallBlocked: true, alreadyTargetingAttacker: false) &&
            !VisionAcousticsPolicy.ShouldAllowUnderFireTurnWhileFireBlocked(hasFireableEnemy: true, underFireActive: true, ffBlocked: true, wallBlocked: false, alreadyTargetingAttacker: true) &&
            !VisionAcousticsPolicy.ShouldAllowUnderFireTurnWhileFireBlocked(hasFireableEnemy: true, underFireActive: false, ffBlocked: true, wallBlocked: true, alreadyTargetingAttacker: false));

        Assert("160. VisionAcousticsPolicy ShouldEnqueuePostTurnUnderFireWake triggers once turned onto incoming fire and throttles cleanly",
            !VisionAcousticsPolicy.ShouldEnqueuePostTurnUnderFireWake(underFireActive: false, hasVisibleTarget: false, blockedUnderFireOverride: false, 10f, true, 20f, 19.5f, 0f, 0f) &&
            !VisionAcousticsPolicy.ShouldEnqueuePostTurnUnderFireWake(underFireActive: true, hasVisibleTarget: false, blockedUnderFireOverride: false, 35f, true, 20f, 19.5f, 0f, 0f) &&
            !VisionAcousticsPolicy.ShouldEnqueuePostTurnUnderFireWake(underFireActive: true, hasVisibleTarget: false, blockedUnderFireOverride: false, 10f, wasTurningToWatch: false, 20.2f, 20.0f, 0f, 0f) &&
            !VisionAcousticsPolicy.ShouldEnqueuePostTurnUnderFireWake(underFireActive: true, hasVisibleTarget: true, blockedUnderFireOverride: false, 10f, true, 20.5f, 20.0f, 0f, 0f) &&
            VisionAcousticsPolicy.ShouldEnqueuePostTurnUnderFireWake(underFireActive: true, hasVisibleTarget: false, blockedUnderFireOverride: false, 18f, wasTurningToWatch: true, 20.5f, 20.0f, 0f, 0f) &&
            !VisionAcousticsPolicy.ShouldEnqueuePostTurnUnderFireWake(underFireActive: true, hasVisibleTarget: false, blockedUnderFireOverride: false, 18f, true, 21.0f, 20.0f, 20.0f, 20.5f) &&
            !VisionAcousticsPolicy.ShouldEnqueuePostTurnUnderFireWake(underFireActive: true, hasVisibleTarget: false, blockedUnderFireOverride: false, 18f, true, 21.4f, 20.0f, 20.0f, 20.5f) &&
            VisionAcousticsPolicy.ShouldEnqueuePostTurnUnderFireWake(underFireActive: true, hasVisibleTarget: false, blockedUnderFireOverride: false, 18f, true, 21.4f, 21.2f, 20.0f, 20.5f) &&
            VisionAcousticsPolicy.ShouldEnqueuePostTurnUnderFireWake(underFireActive: true, hasVisibleTarget: false, blockedUnderFireOverride: false, 18f, true, 21.8f, 20.0f, 20.0f, 20.5f) &&
            VisionAcousticsPolicy.ShouldEnqueuePostTurnUnderFireWake(underFireActive: true, hasVisibleTarget: true, blockedUnderFireOverride: true, 12f, true, 20.5f, 20.0f, 0f, 0f));

        Assert("161. CoverAndStancePolicy ShouldUseCqbMovingFireStrafe enforces narrow forward cones and disables strafing while seeking cover or falling back",
            CoverAndStancePolicy.ShouldUseCqbMovingFireStrafe(35f, 100f, isCloseAssaultWeapon: false, isCharging: false, isSeekingCoverOrFallback: false) &&
            !CoverAndStancePolicy.ShouldUseCqbMovingFireStrafe(45f, 100f, isCloseAssaultWeapon: false, isCharging: false, isSeekingCoverOrFallback: false) &&
            CoverAndStancePolicy.ShouldUseCqbMovingFireStrafe(48f, 100f, isCloseAssaultWeapon: true, isCharging: false, isSeekingCoverOrFallback: false) &&
            !CoverAndStancePolicy.ShouldUseCqbMovingFireStrafe(78f, 100f, isCloseAssaultWeapon: true, isCharging: true, isSeekingCoverOrFallback: false) &&
            !CoverAndStancePolicy.ShouldUseCqbMovingFireStrafe(20f, 100f, isCloseAssaultWeapon: true, isCharging: false, isSeekingCoverOrFallback: true) &&
            CoverAndStancePolicy.ShouldUseCqbMovingFireStrafe(48f, 15.5f * 15.5f, isCloseAssaultWeapon: false, isCharging: true, isSeekingCoverOrFallback: true));

        Assert("162. CoverAndStancePolicy ShouldAllowCoveredBotSidestep anchors outdoor cover unless sheltered and blocks upward trench climb-outs",
            !CoverAndStancePolicy.ShouldAllowCoveredBotSidestep(isOnCover: true, isInRecessedTrench: false, startIndoors: false, stepStaysIndoors: false, stepHasFrontCover: false, stepDeltaY: 0.1f) &&
            CoverAndStancePolicy.ShouldAllowCoveredBotSidestep(isOnCover: true, isInRecessedTrench: false, startIndoors: false, stepStaysIndoors: false, stepHasFrontCover: true, stepDeltaY: 0.1f) &&
            CoverAndStancePolicy.ShouldAllowCoveredBotSidestep(isOnCover: true, isInRecessedTrench: false, startIndoors: true, stepStaysIndoors: true, stepHasFrontCover: false, stepDeltaY: 0.1f) &&
            !CoverAndStancePolicy.ShouldAllowCoveredBotSidestep(isOnCover: true, isInRecessedTrench: false, startIndoors: true, stepStaysIndoors: false, stepHasFrontCover: true, stepDeltaY: 0.1f) &&
            !CoverAndStancePolicy.ShouldAllowCoveredBotSidestep(isOnCover: false, isInRecessedTrench: true, startIndoors: false, stepStaysIndoors: false, stepHasFrontCover: true, stepDeltaY: 0.65f) &&
            !CoverAndStancePolicy.ShouldAllowCoveredBotSidestep(isOnCover: true, isInRecessedTrench: false, startIndoors: false, stepStaysIndoors: false, stepHasFrontCover: true, stepDeltaY: 0.50f) &&
            CoverAndStancePolicy.ShouldAllowCoveredBotSidestep(isOnCover: false, isInRecessedTrench: false, startIndoors: false, stepStaysIndoors: false, stepHasFrontCover: false, stepDeltaY: 0.60f));

        Assert("163. CoverAndStancePolicy ShouldAllowCloseAcousticInvestigateFromCover keeps defenders and engaged squads anchored on CombatCover",
            CoverAndStancePolicy.ShouldAllowCloseAcousticInvestigateFromCover(isOnCover: false, isDefenderRole: true, isSquadEnemyAware: true, hasActiveBoardThreat: true) &&
            CoverAndStancePolicy.ShouldAllowCloseAcousticInvestigateFromCover(isOnCover: true, isDefenderRole: false, isSquadEnemyAware: false, hasActiveBoardThreat: false) &&
            !CoverAndStancePolicy.ShouldAllowCloseAcousticInvestigateFromCover(isOnCover: true, isDefenderRole: true, isSquadEnemyAware: false, hasActiveBoardThreat: false) &&
            !CoverAndStancePolicy.ShouldAllowCloseAcousticInvestigateFromCover(isOnCover: true, isDefenderRole: false, isSquadEnemyAware: true, hasActiveBoardThreat: false) &&
            !CoverAndStancePolicy.ShouldAllowCloseAcousticInvestigateFromCover(isOnCover: true, isDefenderRole: false, isSquadEnemyAware: false, hasActiveBoardThreat: true));

        Assert("164. CoverAndStancePolicy ShouldHoldShortForPlayerFireLane pauses crossing bots during live fire and releases cleanly at the 2.5s timeout",
            CoverAndStancePolicy.ShouldHoldShortForPlayerFireLane(laneIsActivelyFiringOrMounted: true, crossFwd: 12.0f, maxHoldDist: 16.0f, passBehindSucceeded: false, now: 20.0f, holdStartedAt: 0f, holdCooldownUntil: 0f) &&
            CoverAndStancePolicy.ShouldHoldShortForPlayerFireLane(laneIsActivelyFiringOrMounted: true, crossFwd: 12.0f, maxHoldDist: 16.0f, passBehindSucceeded: false, now: 22.0f, holdStartedAt: 20.0f, holdCooldownUntil: 0f) &&
            !CoverAndStancePolicy.ShouldHoldShortForPlayerFireLane(laneIsActivelyFiringOrMounted: true, crossFwd: 12.0f, maxHoldDist: 16.0f, passBehindSucceeded: false, now: 22.6f, holdStartedAt: 20.0f, holdCooldownUntil: 0f) &&
            !CoverAndStancePolicy.ShouldHoldShortForPlayerFireLane(laneIsActivelyFiringOrMounted: true, crossFwd: 12.0f, maxHoldDist: 16.0f, passBehindSucceeded: false, now: 24.0f, holdStartedAt: 0f, holdCooldownUntil: 25.0f) &&
            !CoverAndStancePolicy.ShouldHoldShortForPlayerFireLane(laneIsActivelyFiringOrMounted: false, crossFwd: 12.0f, maxHoldDist: 16.0f, passBehindSucceeded: false, now: 20.0f, holdStartedAt: 0f, holdCooldownUntil: 0f) &&
            !CoverAndStancePolicy.ShouldHoldShortForPlayerFireLane(laneIsActivelyFiringOrMounted: true, crossFwd: 3.0f, maxHoldDist: 16.0f, passBehindSucceeded: true, now: 20.0f, holdStartedAt: 0f, holdCooldownUntil: 0f));

        Assert("165. CoverAndStancePolicy ShouldRiseFromCrouchOnMoveStart lifts crouched movers above 6.2m unless committed to non-charging moving fire",
            CoverAndStancePolicy.ShouldRiseFromCrouchOnMoveStart(7.0f * 7.0f, isMovingFireActive: false, isCharging: false) &&
            !CoverAndStancePolicy.ShouldRiseFromCrouchOnMoveStart(6.0f * 6.0f, isMovingFireActive: false, isCharging: false) &&
            !CoverAndStancePolicy.ShouldRiseFromCrouchOnMoveStart(10.0f * 10.0f, isMovingFireActive: true, isCharging: false) &&
            CoverAndStancePolicy.ShouldRiseFromCrouchOnMoveStart(10.0f * 10.0f, isMovingFireActive: true, isCharging: true));

        Assert("166. CoverAndStancePolicy IsActivelyDefendingHeldPosition separates counterattacking defenders from held-flag garrisons",
            !CoverAndStancePolicy.IsActivelyDefendingHeldPosition(true, true, false, true, false) &&
            CoverAndStancePolicy.IsActivelyDefendingHeldPosition(true, true, true, true, false) &&
            CoverAndStancePolicy.IsActivelyDefendingHeldPosition(true, false, false, true, true) &&
            CoverAndStancePolicy.IsActivelyDefendingHeldPosition(true, false, false, false, false) &&
            !CoverAndStancePolicy.IsActivelyDefendingHeldPosition(false, true, false, true, false) &&
            CoverAndStancePolicy.IsActivelyDefendingHeldPosition(false, true, false, false, false));

        Assert("167. CoverAndStancePolicy ShouldReleaseDefenderCoverLockToContest releases counterattackers, en-route reinforcements, and outer defenders when ticking",
            CoverAndStancePolicy.ShouldReleaseDefenderCoverLockToContest(false, false, false, false, false, false, false) &&
            !CoverAndStancePolicy.ShouldReleaseDefenderCoverLockToContest(false, true, false, false, false, false, false) &&
            CoverAndStancePolicy.ShouldReleaseDefenderCoverLockToContest(true, true, false, true, false, false, false) &&
            !CoverAndStancePolicy.ShouldReleaseDefenderCoverLockToContest(true, true, true, true, false, false, false) &&
            !CoverAndStancePolicy.ShouldReleaseDefenderCoverLockToContest(true, true, false, false, false, false, false) &&
            CoverAndStancePolicy.ShouldReleaseDefenderCoverLockToContest(true, false, false, false, false, false, false) &&
            !CoverAndStancePolicy.ShouldReleaseDefenderCoverLockToContest(true, false, false, true, false, true, false) &&
            !CoverAndStancePolicy.ShouldReleaseDefenderCoverLockToContest(true, false, false, true, false, false, true));

        Assert("168. CommandAndHqPolicy ShouldTreatConquerAreaAsDefenderRetake preserves retake status while draining a lost flag",
            CommandAndHqPolicy.ShouldTreatConquerAreaAsDefenderRetake(false, false, 1.0f, false) &&
            CommandAndHqPolicy.ShouldTreatConquerAreaAsDefenderRetake(false, false, 0.999f, false) &&
            CommandAndHqPolicy.ShouldTreatConquerAreaAsDefenderRetake(false, false, 0.72f, true) &&
            !CommandAndHqPolicy.ShouldTreatConquerAreaAsDefenderRetake(false, false, 0.30f, true) &&
            !CommandAndHqPolicy.ShouldTreatConquerAreaAsDefenderRetake(false, false, 0.72f, false) &&
            !CommandAndHqPolicy.ShouldTreatConquerAreaAsDefenderRetake(false, true, 1.0f, true) &&
            !CommandAndHqPolicy.ShouldTreatConquerAreaAsDefenderRetake(true, false, 1.0f, true));

        Assert("169. CommandAndHqPolicy IsHeldObjectiveActivelyPressedForGarrison requires close threat or capture tick",
            CommandAndHqPolicy.IsHeldObjectiveActivelyPressedForGarrison(70f * 70f, 0f) &&
            CommandAndHqPolicy.IsHeldObjectiveActivelyPressedForGarrison(120f * 120f, 0.10f) &&
            !CommandAndHqPolicy.IsHeldObjectiveActivelyPressedForGarrison(120f * 120f, 0.02f));

        Assert("170. CommandAndHqPolicy ShouldKeepClassicOpConquerTaskInLeaderRoutine preserves captured A retakes for AI leaders only",
            CommandAndHqPolicy.ShouldKeepClassicOpConquerTaskInLeaderRoutine(false, true, true, 1.0f, true, false) &&
            !CommandAndHqPolicy.ShouldKeepClassicOpConquerTaskInLeaderRoutine(false, true, true, 1.0f, false, false) &&
            !CommandAndHqPolicy.ShouldKeepClassicOpConquerTaskInLeaderRoutine(false, true, true, 1.0f, true, true) &&
            !CommandAndHqPolicy.ShouldKeepClassicOpConquerTaskInLeaderRoutine(true, true, true, 1.0f, true, false) &&
            !CommandAndHqPolicy.ShouldKeepClassicOpConquerTaskInLeaderRoutine(false, true, false, 1.0f, true, false) &&
            !CommandAndHqPolicy.ShouldKeepClassicOpConquerTaskInLeaderRoutine(false, true, true, 0.90f, true, false));

        Assert("171. VisionAcousticsPolicy IsRepeatableOrderVoiceClip and ShouldThrottleRepeatedSoldierOrderBark block AI order bark loops",
            VisionAcousticsPolicy.IsRepeatableOrderVoiceClip(21) &&
            VisionAcousticsPolicy.IsRepeatableOrderVoiceClip(20) &&
            VisionAcousticsPolicy.IsRepeatableOrderVoiceClip(22) &&
            !VisionAcousticsPolicy.IsRepeatableOrderVoiceClip(9) &&
            !VisionAcousticsPolicy.ShouldThrottleRepeatedSoldierOrderBark(true, 21, -1, 0f, 100f, false) &&
            VisionAcousticsPolicy.ShouldThrottleRepeatedSoldierOrderBark(true, 21, 21, 100f, 106f, false) &&
            !VisionAcousticsPolicy.ShouldThrottleRepeatedSoldierOrderBark(true, 21, 21, 100f, 113f, false) &&
            VisionAcousticsPolicy.ShouldThrottleRepeatedSoldierOrderBark(true, 25, 21, 100f, 102f, false) &&
            !VisionAcousticsPolicy.ShouldThrottleRepeatedSoldierOrderBark(true, 25, 21, 100f, 104f, false) &&
            !VisionAcousticsPolicy.ShouldThrottleRepeatedSoldierOrderBark(true, 21, 21, 100f, 102f, true) &&
            !VisionAcousticsPolicy.ShouldThrottleRepeatedSoldierOrderBark(false, 9, 21, 100f, 101f, false));

        Assert("172. VehicleAndTurretPolicy ShouldRetainShelteredRepairSide holds committed hull side across multi-angle fire",
            VehicleAndTurretPolicy.ShouldRetainShelteredRepairSide(true, false, 102f, 105f, 49f, -0.9f) &&
            VehicleAndTurretPolicy.ShouldRetainShelteredRepairSide(true, false, 110f, 105f, 2.0f * 2.0f, -0.9f) &&
            VehicleAndTurretPolicy.ShouldRetainShelteredRepairSide(true, false, 110f, 105f, 36f, 0.70f) &&
            !VehicleAndTurretPolicy.ShouldRetainShelteredRepairSide(true, true, 102f, 105f, 2.0f * 2.0f, 1.0f) &&
            !VehicleAndTurretPolicy.ShouldRetainShelteredRepairSide(true, false, 110f, 105f, 36f, 0.20f) &&
            !VehicleAndTurretPolicy.ShouldRetainShelteredRepairSide(false, false, 102f, 105f, 1.0f, 1.0f));

        Assert("173. VehicleAndTurretPolicy ShouldYieldCoverSeekForVehicleReboard protects active repairs and operational vehicle reboards",
            VehicleAndTurretPolicy.ShouldYieldCoverSeekForVehicleReboard(false, true, false, false) &&
            VehicleAndTurretPolicy.ShouldYieldCoverSeekForVehicleReboard(false, false, true, false) &&
            !VehicleAndTurretPolicy.ShouldYieldCoverSeekForVehicleReboard(true, true, true, false) &&
            !VehicleAndTurretPolicy.ShouldYieldCoverSeekForVehicleReboard(false, true, false, true) &&
            !VehicleAndTurretPolicy.ShouldYieldCoverSeekForVehicleReboard(false, false, false, false));

        Assert("174. CoverAndStancePolicy HasCommittedOrSettledCoverDestination lets under-fire bots break bare-ground bounds",
            !CoverAndStancePolicy.HasCommittedOrSettledCoverDestination(false, true, false, true, 9.0f, true, isBareGroundOpenBound: true, underFireOrSuppressed: true) &&
            CoverAndStancePolicy.HasCommittedOrSettledCoverDestination(false, true, false, true, 9.0f, true, isBareGroundOpenBound: false, underFireOrSuppressed: true) &&
            CoverAndStancePolicy.HasCommittedOrSettledCoverDestination(false, true, false, true, 9.0f, true, isBareGroundOpenBound: true, underFireOrSuppressed: false));

        {
            float cautAttk = CoverAndStancePolicy.ComputeCoverSettleDuration(false, false, false, false, 1.35f);
            float balAttk = CoverAndStancePolicy.ComputeCoverSettleDuration(false, false, false, false, 1.00f);
            float cautDef = CoverAndStancePolicy.ComputeCoverSettleDuration(false, true, false, false, 1.35f);
            Assert("175. CoverAndStancePolicy ComputeCoverSettleDuration dampens Cautious quiet dwell for regular attackers without changing defenders",
                cautAttk < 28.0f && Math.Abs(balAttk - 25.0f) < 0.01f && cautDef > 40.0f);
        }

        Assert("176. CommandAndHqPolicy ShouldAllowDefenderRetakeOnSecuredConquerArea blocks Kuribayashi and beachhead staging/killzone retakes while preserving inland counterattacks",
            !CommandAndHqPolicy.ShouldAllowDefenderRetakeOnSecuredConquerArea(true, true, true, CommandAndHqPolicy.IsLateWarPacificAttritionBattle("iwo jima blackest sands", 1945, false, "Japan_axis"), BattleAtmosphereArchetype.AmphibiousBeachhead, true, "p2_obj1", "Suribachi Trenchline") &&
            !CommandAndHqPolicy.ShouldAllowDefenderRetakeOnSecuredConquerArea(true, true, true, CommandAndHqPolicy.IsLateWarPacificAttritionBattle("motoyama killing grounds", 1945, false, "Japan_axis"), BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai, false, "p2_obj2", "") &&
            !CommandAndHqPolicy.ShouldAllowDefenderRetakeOnSecuredConquerArea(true, true, true, CommandAndHqPolicy.IsLateWarPacificAttritionBattle("peleliu ridge", 1944, true, "Japan_axis"), BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai, false, "p1_obj1", "Bunker") &&
            !CommandAndHqPolicy.ShouldAllowDefenderRetakeOnSecuredConquerArea(true, true, true, CommandAndHqPolicy.IsLateWarPacificAttritionBattle("okinawa shuri", 1945, true, "Japan_axis"), BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai, false, "p1_obj1", "Shuri Castle") &&
            !CommandAndHqPolicy.ShouldAllowDefenderRetakeOnSecuredConquerArea(true, true, true, CommandAndHqPolicy.IsLateWarPacificAttritionBattle("unknown pacific island", 1945, false, "Japan_axis"), BattleAtmosphereArchetype.None, false, "p1_obj1", "Unknown Localized Name") &&
            CommandAndHqPolicy.ShouldAllowDefenderRetakeOnSecuredConquerArea(true, true, false, CommandAndHqPolicy.IsLateWarPacificAttritionBattle("desperate hook to suribachi", 1945, false, "UnitedStates_allies"), BattleAtmosphereArchetype.MountainRidgeGrind, false, "p2_obj1", "Motoyama Outskirt Trench") &&
            !CommandAndHqPolicy.ShouldAllowDefenderRetakeOnSecuredConquerArea(false, true, false, false, BattleAtmosphereArchetype.UrbanFortress, false, "p1_obj1", "Church Square") &&
            !CommandAndHqPolicy.ShouldAllowDefenderRetakeOnSecuredConquerArea(true, true, false, false, BattleAtmosphereArchetype.AmphibiousBeachhead, true, "p2_obj4", "Killzone") &&
            !CommandAndHqPolicy.ShouldAllowDefenderRetakeOnSecuredConquerArea(true, true, false, false, BattleAtmosphereArchetype.AmphibiousBeachhead, true, "p1_obj1", "Staging Area") &&
            !CommandAndHqPolicy.ShouldAllowDefenderRetakeOnSecuredConquerArea(true, true, false, false, BattleAtmosphereArchetype.AmphibiousBeachhead, true, "beach_sector", "") &&
            !CommandAndHqPolicy.ShouldAllowDefenderRetakeOnSecuredConquerArea(true, true, false, false, BattleAtmosphereArchetype.AmphibiousBeachhead, true, "p1_obj1", "Landing Zone") &&
            !CommandAndHqPolicy.ShouldAllowDefenderRetakeOnSecuredConquerArea(true, true, false, false, BattleAtmosphereArchetype.AmphibiousBeachhead, true, "p1_obj1", "Shoreline") &&
            !CommandAndHqPolicy.ShouldAllowDefenderRetakeOnSecuredConquerArea(true, true, false, false, BattleAtmosphereArchetype.AmphibiousBeachhead, true, "p1_obj1", "West Buffer") &&
            !CommandAndHqPolicy.ShouldAllowDefenderRetakeOnSecuredConquerArea(true, true, false, false, BattleAtmosphereArchetype.AmphibiousBeachhead, true, "p1_obj1", "Seawall") &&
            CommandAndHqPolicy.ShouldAllowDefenderRetakeOnSecuredConquerArea(true, true, false, false, BattleAtmosphereArchetype.AmphibiousBeachhead, true, "p3_obj1", "Village") &&
            CommandAndHqPolicy.ShouldAllowDefenderRetakeOnSecuredConquerArea(true, true, false, false, BattleAtmosphereArchetype.AmphibiousBeachhead, true, "p4_obj2", "Suribachi Road") &&
            CommandAndHqPolicy.ShouldAllowDefenderRetakeOnSecuredConquerArea(true, true, false, false, BattleAtmosphereArchetype.UrbanFortress, false, "p2_obj1", "Church Square"));

        Assert("177. CommandAndHqPolicy ComputeTargetGarrisonCount enforces hold-first multi-flag defender floor and caps counterattack reserve",
            CommandAndHqPolicy.ComputeTargetGarrisonCount(true, 6, 3, 0, 1, true, 0.22f, -1f, -1) == 4 &&
            CommandAndHqPolicy.ComputeTargetGarrisonCount(true, 4, 3, 0, 1, true, 0.22f, -1f, -1) == 3 &&
            CommandAndHqPolicy.ComputeTargetGarrisonCount(true, 3, 3, 0, 1, true, 0.22f, -1f, -1) == 3 &&
            CommandAndHqPolicy.ComputeTargetGarrisonCount(true, 8, 2, 0, 1, true, 0.22f, -1f, -1) == 6 &&
            CommandAndHqPolicy.ComputeTargetGarrisonCount(true, 8, 2, 1, 1, true, 0.22f, -1f, -1) == 7);

        Assert("178. CommandAndHqPolicy ShouldDefenderSquadCommitToRetake redirects 1-2 man stragglers back to held flags unless already inside unheld flag",
            !CommandAndHqPolicy.ShouldDefenderSquadCommitToRetake(0, false) &&
            !CommandAndHqPolicy.ShouldDefenderSquadCommitToRetake(1, false) &&
            !CommandAndHqPolicy.ShouldDefenderSquadCommitToRetake(2, false) &&
            CommandAndHqPolicy.ShouldDefenderSquadCommitToRetake(3, false) &&
            CommandAndHqPolicy.ShouldDefenderSquadCommitToRetake(6, false) &&
            CommandAndHqPolicy.ShouldDefenderSquadCommitToRetake(1, true) &&
            CommandAndHqPolicy.ShouldDefenderSquadCommitToRetake(2, true));

        Assert("179. CombatAndSupportPolicy IsSoldierDefendingPositionForSmoke never misclassifies attacking HoldArea Order.defend squads as defenders while guarding held-flag garrisons",
            !CombatAndSupportPolicy.IsSoldierDefendingPositionForSmoke(false, true, false, false, true, true, false, 100f) &&
            !CombatAndSupportPolicy.IsSoldierDefendingPositionForSmoke(false, true, false, false, false, false, false, 0f) &&
            CombatAndSupportPolicy.IsSoldierDefendingPositionForSmoke(false, true, true, false, false, false, false, 0f) &&
            CombatAndSupportPolicy.IsSoldierDefendingPositionForSmoke(false, true, false, true, true, true, true, 400f) &&
            !CombatAndSupportPolicy.IsSoldierDefendingPositionForSmoke(false, true, false, true, true, true, true, 4000f) &&
            CombatAndSupportPolicy.IsSoldierDefendingPositionForSmoke(true, true, false, false, true, true, true, 400f) &&
            !CombatAndSupportPolicy.IsSoldierDefendingPositionForSmoke(true, true, false, false, true, true, true, 4000f) &&
            !CombatAndSupportPolicy.IsSoldierDefendingPositionForSmoke(true, true, false, false, true, true, false, 100f));

        Assert("180. CombatAndSupportPolicy GetMaxTacticalSmokeThreatDist extends open-ground attacker screening to 220m while keeping defenders and covered bots at 95m",
            CombatAndSupportPolicy.GetMaxTacticalSmokeThreatDist(false, false) == 220.0f &&
            CombatAndSupportPolicy.GetMaxTacticalSmokeThreatDist(false, true) == 95.0f &&
            CombatAndSupportPolicy.GetMaxTacticalSmokeThreatDist(true, false) == 95.0f &&
            CombatAndSupportPolicy.GetMaxTacticalSmokeThreatDist(true, true) == 95.0f);

        Assert("181. VehicleAndTurretPolicy IsTrueIndirectFireWeapon separates mortars, SPAs, and radio barrages from direct-fire tanks and field guns",
            !VehicleAndTurretPolicy.IsTrueIndirectFireWeapon(false, false, false) &&
            VehicleAndTurretPolicy.IsTrueIndirectFireWeapon(true, false, false) &&
            VehicleAndTurretPolicy.IsTrueIndirectFireWeapon(false, true, false) &&
            VehicleAndTurretPolicy.IsTrueIndirectFireWeapon(false, false, true));

        Assert("182. VehicleAndTurretPolicy IsTurretGunOutOfAmmoForResupply respects MG/light belts in loaded, stored, and vehicle inventory ammo",
            !VehicleAndTurretPolicy.IsTurretGunOutOfAmmoForResupply(true, true, true, false) &&
            !VehicleAndTurretPolicy.IsTurretGunOutOfAmmoForResupply(true, true, false, true) &&
            !VehicleAndTurretPolicy.IsTurretGunOutOfAmmoForResupply(false, true, false, false) &&
            !VehicleAndTurretPolicy.IsTurretGunOutOfAmmoForResupply(true, false, false, false) &&
            VehicleAndTurretPolicy.IsTurretGunOutOfAmmoForResupply(true, true, false, false));

        Assert("183. CommandAndHqPolicy CanIncludeSquadInMacroDirector rejects stale WorldSnapshot entries whose live squad or leader died",
            CommandAndHqPolicy.CanIncludeSquadInMacroDirector(true, true, true) &&
            !CommandAndHqPolicy.CanIncludeSquadInMacroDirector(false, true, true) &&
            !CommandAndHqPolicy.CanIncludeSquadInMacroDirector(true, false, true) &&
            !CommandAndHqPolicy.CanIncludeSquadInMacroDirector(true, true, false));

        Assert("184. CombatAndSupportPolicy ClassifyBotDeathCause & GetBotDeathCauseName distinguish artillery, grenade, tank HE/coax, fire, MG, and small arms",
            CombatAndSupportPolicy.ClassifyBotDeathCause(true, true, "Artillery Barrage", false, false, false, 0f, false) == (byte)BotDeathCauseKind.Artillery &&
            CombatAndSupportPolicy.ClassifyBotDeathCause(true, false, "Frag Grenade", false, false, false, 0f, false) == (byte)BotDeathCauseKind.Grenade &&
            CombatAndSupportPolicy.ClassifyBotDeathCause(true, false, "Panzer IV (HE Shell)", true, false, false, 0f, false) == (byte)BotDeathCauseKind.TankHe &&
            CombatAndSupportPolicy.ClassifyBotDeathCause(false, false, "", true, false, false, 7.92f, true) == (byte)BotDeathCauseKind.TankCoax &&
            CombatAndSupportPolicy.ClassifyBotDeathCause(false, false, "", false, true, false, 0f, false) == (byte)BotDeathCauseKind.FireWp &&
            CombatAndSupportPolicy.ClassifyBotDeathCause(false, false, "", false, false, false, 7.92f, true) == (byte)BotDeathCauseKind.Mg &&
            CombatAndSupportPolicy.ClassifyBotDeathCause(false, false, "", false, false, false, 7.62f, false) == (byte)BotDeathCauseKind.SmallArms &&
            CombatAndSupportPolicy.GetBotDeathCauseName((byte)BotDeathCauseKind.Artillery) == "artillery" &&
            CombatAndSupportPolicy.GetBotDeathCauseName((byte)BotDeathCauseKind.TankCoax) == "tank_coax" &&
            CombatAndSupportPolicy.GetBotDeathCauseName((byte)BotDeathCauseKind.Bleedout) == "bleedout" &&
            CombatAndSupportPolicy.GetBotDeathCauseName((byte)BotDeathCauseKind.Roadkill) == "roadkill");

        Assert("185. CommandAndHqPolicy IsGeometricShorelineObjective & ShouldAllowDefenderRetakeOnSecuredConquerArea block Overlord blank-name beach retakes while allowing inland flags",
            CommandAndHqPolicy.IsGeometricShorelineObjective(true, BattleAtmosphereArchetype.AmphibiousBeachhead, true, 0f, 3.0f) &&
            !CommandAndHqPolicy.IsGeometricShorelineObjective(true, BattleAtmosphereArchetype.AmphibiousBeachhead, true, 0f, 9.0f) &&
            !CommandAndHqPolicy.IsGeometricShorelineObjective(false, BattleAtmosphereArchetype.None, true, 0f, 1.0f) &&
            !CommandAndHqPolicy.ShouldAllowDefenderRetakeOnSecuredConquerArea(true, true, false, false, BattleAtmosphereArchetype.AmphibiousBeachhead, true, "", "", true) &&
            CommandAndHqPolicy.ShouldAllowDefenderRetakeOnSecuredConquerArea(true, true, false, false, BattleAtmosphereArchetype.AmphibiousBeachhead, true, "", "", false));

        Assert("186. CoverAndStancePolicy IsDefenderAnchoredOverlookingActiveBeachhead & ShouldReleaseDefenderCoverLockToContest anchor bluffs and fortified seawalls without freezing flat towns",
            CoverAndStancePolicy.IsDefenderAnchoredOverlookingActiveBeachhead(true, true, BattleAtmosphereArchetype.AmphibiousBeachhead, true, 0f, 2.0f, 8.5f, 95f, true, false) &&
            CoverAndStancePolicy.IsDefenderAnchoredOverlookingActiveBeachhead(true, true, BattleAtmosphereArchetype.AmphibiousBeachhead, true, 0f, 2.0f, 2.5f, 45f, true, true) &&
            !CoverAndStancePolicy.IsDefenderAnchoredOverlookingActiveBeachhead(true, true, BattleAtmosphereArchetype.AmphibiousBeachhead, true, 0f, 2.0f, 2.5f, 45f, true, false) &&
            !CoverAndStancePolicy.IsDefenderAnchoredOverlookingActiveBeachhead(true, true, BattleAtmosphereArchetype.AmphibiousBeachhead, true, 0f, 2.0f, 8.5f, 95f, false, true) &&
            !CoverAndStancePolicy.ShouldReleaseDefenderCoverLockToContest(true, true, false, true, false, false, false, true) &&
            CoverAndStancePolicy.ShouldReleaseDefenderCoverLockToContest(true, true, false, true, false, false, false, false));

        Assert("187. VisionAcousticsPolicy ApplyDefenderAndNightFovAdjustments preserves point-blank 180 and near 136 arcs for defenders and dawn muzzle-flare shooters",
            VisionAcousticsPolicy.ApplyDefenderAndNightFovAdjustments(180f, 4f, 10f, true, 0.8f, true) == 180f &&
            VisionAcousticsPolicy.ApplyDefenderAndNightFovAdjustments(136f, 14f, 10f, true, 0.8f, true) == 136f &&
            VisionAcousticsPolicy.ApplyDefenderAndNightFovAdjustments(80f, 60f, 10f, true, 0f, false) == 88f &&
            VisionAcousticsPolicy.ApplyDefenderAndNightFovAdjustments(80f, 60f, 10f, false, 1.0f, true) == 88f &&
            VisionAcousticsPolicy.ApplyDefenderAndNightFovAdjustments(100f, 60f, 10f, false, 1.0f, false) < 76f);

        Assert("188. CommandAndHqPolicy ComputeDesiredSeqUpdateHz keeps mid-FPS adaptive ticks (41-57 FPS) for SP & Co-op while backing off on spikes",
            CommandAndHqPolicy.ComputeDesiredSeqUpdateHz(120, 1, 0.021f, 0.020f, 0) > 0f &&
            CommandAndHqPolicy.ComputeDesiredSeqUpdateHz(120, 2, 0.021f, 0.020f, 0) > 0f &&
            CommandAndHqPolicy.ComputeDesiredSeqUpdateHz(120, 1, 0.028f, 0.020f, 0) == 0f &&
            CommandAndHqPolicy.ComputeDesiredSeqUpdateHz(120, 1, 0.023f, 0.017f, 0) == 0f);

        CoverAndStancePolicy.ComputeCoverSeekSearchParams(14f, out float p14, out float b14, out float m14);
        CoverAndStancePolicy.ComputeCoverSeekSearchParams(20f, out float p20, out float b20, out float m20);
        CoverAndStancePolicy.ComputeCoverSeekSearchParams(26f, out float p26, out float b26, out float m26);
        Assert("189. CoverAndStancePolicy ComputeCoverSeekSearchParams & ShouldTriggerStreetHazardCoverDiversion wire 14/20/26m radii and active street hazards",
            p14 == 14f && b14 == 14f && m14 == 22f &&
            p20 == 20f && b20 == 18f && m20 == 28f &&
            p26 == 26f && b26 == 23f && m26 == 34f &&
            CoverAndStancePolicy.ShouldTriggerStreetHazardCoverDiversion(false, 0.20f, 0f, false, 999f, -1f) &&
            CoverAndStancePolicy.ShouldTriggerStreetHazardCoverDiversion(false, 0f, 0f, true, 60f, -1f) &&
            CoverAndStancePolicy.ShouldTriggerStreetHazardCoverDiversion(false, 0f, 0f, false, 999f, 55f) &&
            !CoverAndStancePolicy.ShouldTriggerStreetHazardCoverDiversion(false, 0.05f, 0.05f, false, 999f, 90f));

        Assert("190. CommandAndHqPolicy BugReport duration helpers cycle and normalize 30s -> 60s -> 90s -> 5m -> 30s",
            CommandAndHqPolicy.NormalizeBugReportDurationSeconds(10) == 30 &&
            CommandAndHqPolicy.NormalizeBugReportDurationSeconds(60) == 60 &&
            CommandAndHqPolicy.NormalizeBugReportDurationSeconds(90) == 90 &&
            CommandAndHqPolicy.NormalizeBugReportDurationSeconds(999) == 300 &&
            CommandAndHqPolicy.NextBugReportDurationSeconds(30) == 60 &&
            CommandAndHqPolicy.NextBugReportDurationSeconds(60) == 90 &&
            CommandAndHqPolicy.NextBugReportDurationSeconds(90) == 300 &&
            CommandAndHqPolicy.NextBugReportDurationSeconds(300) == 30 &&
            CommandAndHqPolicy.FormatBugReportDurationLabel(30) == "30s" &&
            CommandAndHqPolicy.FormatBugReportDurationLabel(300) == "5m");

        string scrubbed = CommandAndHqPolicy.SanitizeBugReportText(@"Path=C:\Users\Greg\AppData /Users/eric/game /home/bob/er2 IP=192.168.0.143 Ver=1.2.8.0");
        Assert("191. CommandAndHqPolicy SanitizeBugReportText & SanitizeFileSlug scrub user paths and IPv4s without corrupting version strings",
            !scrubbed.Contains("Greg") && !scrubbed.Contains("eric") && !scrubbed.Contains("bob") &&
            !scrubbed.Contains("192.168.0.143") &&
            scrubbed.Contains("<USER_DIR>") && scrubbed.Contains("<IP>") &&
            CommandAndHqPolicy.SanitizeBugReportText("v1.2.8") == "v1.2.8" &&
            CommandAndHqPolicy.SanitizeFileSlug("Shores East of Nettuno!", 24) == "Shores_East_of_Nettuno" &&
            CommandAndHqPolicy.SanitizeFileSlug("", 24) == "unknown");

        Assert("192. NativeDetourPolicy HasExternalNativeJumpPrologue & IsRealismOverhaulPluginFileName detect raw x64 jumps and RO DLL names",
            NativeDetourPolicy.HasExternalNativeJumpPrologue(0xE9, 0x00, 0x00, 0x00, 0x00) &&
            NativeDetourPolicy.HasExternalNativeJumpPrologue(0xFF, 0x25, 0x00, 0x00, 0x00) &&
            NativeDetourPolicy.HasExternalNativeJumpPrologue(0x48, 0xB8, 0xFF, 0xE0, 0x00) &&
            NativeDetourPolicy.HasExternalNativeJumpPrologue(0x49, 0xBA, 0x41, 0xFF, 0xE2) &&
            NativeDetourPolicy.HasExternalNativeJumpPrologue(0x49, 0xBB, 0x41, 0xFF, 0xE3) &&
            !NativeDetourPolicy.HasExternalNativeJumpPrologue(0x40, 0x53, 0x48, 0x83, 0xEC) &&
            !NativeDetourPolicy.HasExternalNativeJumpPrologue(0x48, 0x89, 0x5C, 0x24, 0x08) &&
            !NativeDetourPolicy.HasExternalNativeJumpPrologue(0x48, 0xB8, 0x00, 0x00, 0x00) &&
            NativeDetourPolicy.IsRealismOverhaulPluginFileName("realismoverhaul.dll") &&
            NativeDetourPolicy.IsRealismOverhaulPluginFileName("ER2RealismFixesNOverhaul-1.33.34.dll") &&
            !NativeDetourPolicy.IsRealismOverhaulPluginFileName("realismoverhaul.cfg") &&
            !NativeDetourPolicy.IsRealismOverhaulPluginFileName("EasyRed2HumanAI.dll") &&
            !NativeDetourPolicy.IsRealismOverhaulPluginFileName(""));

        Assert("193. GrenadeAvoidancePolicy ShouldStayBracedAtEscapeDest applies horizontal+vertical slope hysteresis",
            GrenadeAvoidancePolicy.ShouldStayBracedAtEscapeDest(1.0f * 1.0f, 0.8f, false) &&
            GrenadeAvoidancePolicy.ShouldStayBracedAtEscapeDest(1.35f * 1.35f, 2.5f, false) &&
            !GrenadeAvoidancePolicy.ShouldStayBracedAtEscapeDest(1.40f * 1.40f, 0.2f, false) &&
            !GrenadeAvoidancePolicy.ShouldStayBracedAtEscapeDest(0.5f * 0.5f, 2.8f, false) &&
            GrenadeAvoidancePolicy.ShouldStayBracedAtEscapeDest(2.15f * 2.15f, 2.9f, true) &&
            !GrenadeAvoidancePolicy.ShouldStayBracedAtEscapeDest(2.30f * 2.30f, 0.5f, true) &&
            !GrenadeAvoidancePolicy.ShouldStayBracedAtEscapeDest(1.0f * 1.0f, 3.3f, true));

        Assert("194. CoverAndStancePolicy ShouldSuppressImmediateSprintStand respects fire-lane, armor blind crouch, and short bleeding steps",
            CoverAndStancePolicy.ShouldSuppressImmediateSprintStand(true, false, false, false, 100f) &&
            CoverAndStancePolicy.ShouldSuppressImmediateSprintStand(false, true, false, false, 100f) &&
            CoverAndStancePolicy.ShouldSuppressImmediateSprintStand(false, false, true, false, 64f) &&
            !CoverAndStancePolicy.ShouldSuppressImmediateSprintStand(false, false, true, false, 81f) &&
            !CoverAndStancePolicy.ShouldSuppressImmediateSprintStand(false, false, true, true, 16f) &&
            !CoverAndStancePolicy.ShouldSuppressImmediateSprintStand(false, false, false, false, 16f));

        Assert("195. CoverAndStancePolicy ShouldBlockRapidImmediatePoseReversal blocks Idle<->Crouch ping-pong within 0.95s only",
            CoverAndStancePolicy.ShouldBlockRapidImmediatePoseReversal(true, InfantryPose.Crouch, InfantryPose.Standing, InfantryPose.Standing, 0.40f, false) &&
            CoverAndStancePolicy.ShouldBlockRapidImmediatePoseReversal(true, InfantryPose.Standing, InfantryPose.Crouch, InfantryPose.Crouch, 0.90f, false) &&
            !CoverAndStancePolicy.ShouldBlockRapidImmediatePoseReversal(true, InfantryPose.Crouch, InfantryPose.Standing, InfantryPose.Standing, 0.96f, false) &&
            !CoverAndStancePolicy.ShouldBlockRapidImmediatePoseReversal(true, InfantryPose.Crouch, InfantryPose.Standing, InfantryPose.Standing, 0.40f, true) &&
            !CoverAndStancePolicy.ShouldBlockRapidImmediatePoseReversal(true, InfantryPose.Prone, InfantryPose.Standing, InfantryPose.Standing, 0.20f, false) &&
            !CoverAndStancePolicy.ShouldBlockRapidImmediatePoseReversal(false, InfantryPose.Crouch, InfantryPose.Standing, InfantryPose.Standing, 0.20f, false) &&
            !CoverAndStancePolicy.ShouldBlockRapidImmediatePoseReversal(true, InfantryPose.Crouch, InfantryPose.Standing, InfantryPose.Crouch, 0.20f, false));

        Assert("196. CombatAndSupportPolicy IsRearChestFlamethrowerHit requires chest hit strictly in rear torso hemisphere",
            CombatAndSupportPolicy.IsRearChestFlamethrowerHit(true, 0f, -0.25f, 0f, 1f) &&
            CombatAndSupportPolicy.IsRearChestFlamethrowerHit(true, -0.15f, -0.20f, 0f, 1f) &&
            !CombatAndSupportPolicy.IsRearChestFlamethrowerHit(true, 0f, 0.25f, 0f, 1f) &&
            !CombatAndSupportPolicy.IsRearChestFlamethrowerHit(true, 0.25f, 0f, 0f, 1f) &&
            !CombatAndSupportPolicy.IsRearChestFlamethrowerHit(true, 0f, 0f, 0f, 1f) &&
            !CombatAndSupportPolicy.IsRearChestFlamethrowerHit(false, 0f, -0.25f, 0f, 1f));

        Assert("197. CombatAndSupportPolicy ComputeFlamethrowerTankIgnitionChance & ShouldIgniteFlamethrowerTank enforce WWII weights and guards",
            Math.Abs(CombatAndSupportPolicy.ComputeFlamethrowerTankIgnitionChance(false, false, false, 7.62f) - 0.12f) < 0.001f &&
            Math.Abs(CombatAndSupportPolicy.ComputeFlamethrowerTankIgnitionChance(false, false, true, 7.62f) - 0.65f) < 0.001f &&
            Math.Abs(CombatAndSupportPolicy.ComputeFlamethrowerTankIgnitionChance(false, false, false, 12.7f) - 0.65f) < 0.001f &&
            Math.Abs(CombatAndSupportPolicy.ComputeFlamethrowerTankIgnitionChance(false, false, true, 12.7f) - 0.75f) < 0.001f &&
            Math.Abs(CombatAndSupportPolicy.ComputeFlamethrowerTankIgnitionChance(true, false, false, 7.62f) - 0.90f) < 0.001f &&
            Math.Abs(CombatAndSupportPolicy.ComputeFlamethrowerTankIgnitionChance(false, true, false, 7.62f) - 0.90f) < 0.001f &&
            CombatAndSupportPolicy.ShouldIgniteFlamethrowerTank(true, false, true, false, true, false, false, false, 7.62f, 0.11f) &&
            !CombatAndSupportPolicy.ShouldIgniteFlamethrowerTank(true, false, true, false, true, false, false, false, 7.62f, 0.15f) &&
            !CombatAndSupportPolicy.ShouldIgniteFlamethrowerTank(false, false, true, false, true, true, true, true, 20f, 0.01f) &&
            !CombatAndSupportPolicy.ShouldIgniteFlamethrowerTank(true, true, true, false, true, true, true, true, 20f, 0.01f) &&
            !CombatAndSupportPolicy.ShouldIgniteFlamethrowerTank(true, false, false, false, true, true, true, true, 20f, 0.01f) &&
            !CombatAndSupportPolicy.ShouldIgniteFlamethrowerTank(true, false, true, true, true, true, true, true, 20f, 0.01f) &&
            !CombatAndSupportPolicy.ShouldIgniteFlamethrowerTank(true, false, true, false, false, true, true, true, 20f, 0.01f));

        Assert("198. CoverAndStancePolicy ShouldRecordWitnessedKiller & ComputeWitnessedKillerPriorityBonus stay non-omniscient and scale/decay cleanly",
            CoverAndStancePolicy.ShouldRecordWitnessedKiller(true, true, true, 24.0f, true, true) &&
            !CoverAndStancePolicy.ShouldRecordWitnessedKiller(true, true, true, 26.0f, true, true) &&
            CoverAndStancePolicy.ShouldRecordWitnessedKiller(true, true, true, 12.0f, false, true) &&
            !CoverAndStancePolicy.ShouldRecordWitnessedKiller(true, true, true, 18.0f, false, true) &&
            CoverAndStancePolicy.ShouldRecordWitnessedKiller(true, true, false, 13.0f, true, true) &&
            !CoverAndStancePolicy.ShouldRecordWitnessedKiller(true, true, false, 13.0f, false, true) &&
            !CoverAndStancePolicy.ShouldRecordWitnessedKiller(true, true, false, 15.0f, true, true) &&
            !CoverAndStancePolicy.ShouldRecordWitnessedKiller(false, true, true, 5.0f, true, true) &&
            !CoverAndStancePolicy.ShouldRecordWitnessedKiller(true, false, true, 5.0f, true, true) &&
            !CoverAndStancePolicy.ShouldRecordWitnessedKiller(true, true, true, 5.0f, true, false) &&
            Math.Abs(CoverAndStancePolicy.ComputeWitnessedKillerPriorityBonus(true, true, 1, 18.0f) - 24.0f) < 0.001f &&
            Math.Abs(CoverAndStancePolicy.ComputeWitnessedKillerPriorityBonus(true, true, 2, 18.0f) - 40.0f) < 0.001f &&
            Math.Abs(CoverAndStancePolicy.ComputeWitnessedKillerPriorityBonus(true, true, 1, 9.0f) - 16.8f) < 0.05f &&
            Math.Abs(CoverAndStancePolicy.ComputeWitnessedKillerPriorityBonus(true, true, 2, 0.1f) - 16.13f) < 0.25f &&
            CoverAndStancePolicy.ComputeWitnessedKillerPriorityBonus(true, true, 2, 0.0f) == 0f &&
            CoverAndStancePolicy.ComputeWitnessedKillerPriorityBonus(true, false, 2, 18.0f) == 0f &&
            CoverAndStancePolicy.ComputeWitnessedKillerPriorityBonus(false, true, 2, 18.0f) == 0f);

        Assert("198b. CoverAndStancePolicy stance lease arbitration & VisionAcousticsPolicy target vehicle LOS helper",
            CoverAndStancePolicy.EvaluateStanceLeaseDecision(0, 0f, 1, 10f, false) &&
            CoverAndStancePolicy.EvaluateStanceLeaseDecision(3, 15f, 3, 10f, false) &&
            CoverAndStancePolicy.EvaluateStanceLeaseDecision(3, 15f, 4, 10f, false) &&
            !CoverAndStancePolicy.EvaluateStanceLeaseDecision(4, 15f, 2, 10f, false) &&
            CoverAndStancePolicy.EvaluateStanceLeaseDecision(4, 9f, 2, 10f, false) &&
            CoverAndStancePolicy.EvaluateStanceLeaseDecision(5, 15f, 6, 10f, true) &&
            !CoverAndStancePolicy.EvaluateStanceLeaseDecision(5, 15f, 3, 10f, true) &&
            Math.Abs(CoverAndStancePolicy.ComputeMergedStanceLeaseExpire(12f, 10f, 4f) - 14f) < 0.001f &&
            Math.Abs(CoverAndStancePolicy.ComputeMergedStanceLeaseExpire(16f, 10f, 4f) - 16f) < 0.001f &&
            Math.Abs(CoverAndStancePolicy.ComputeMergedStanceLeaseExpire(0f, 10f, 0.01f) - 10.05f) < 0.001f &&
            VisionAcousticsPolicy.ShouldTreatInfantryTargetAsVehicleMountedForLos(true, false) &&
            VisionAcousticsPolicy.ShouldTreatInfantryTargetAsVehicleMountedForLos(false, true) &&
            !VisionAcousticsPolicy.ShouldTreatInfantryTargetAsVehicleMountedForLos(false, false));

        float confirmNext = 0f;
        bool rstC1 = DeathScreenAndHotkeyPolicy.EvaluateTwoClickConfirm(0f, 100f, 5f, out confirmNext);
        bool rstC2 = DeathScreenAndHotkeyPolicy.EvaluateTwoClickConfirm(confirmNext, 103.5f, 5f, out float confirmAfter);
        bool rstC3 = DeathScreenAndHotkeyPolicy.EvaluateTwoClickConfirm(105f, 105.1f, 5f, out float confirmRearm);
        Assert("198c. DeathScreenAndHotkeyPolicy EvaluateTwoClickConfirm arms, confirms inside window, and expires cleanly",
            !rstC1 && Math.Abs(confirmNext - 105f) < 0.001f &&
            rstC2 && confirmAfter == 0f &&
            !rstC3 && Math.Abs(confirmRearm - 110.1f) < 0.001f);

        Assert("199. CommandAndHqPolicy ResolveEffectiveTacticalIntensityTier handles presets, Elite Enemy, PvP, and no-single-human fallback",
            CommandAndHqPolicy.ResolveEffectiveTacticalIntensityTier(-1, false, true, true) == 0 &&
            CommandAndHqPolicy.ResolveEffectiveTacticalIntensityTier(0, false, true, false) == 0 &&
            CommandAndHqPolicy.ResolveEffectiveTacticalIntensityTier(1, false, true, true) == 1 &&
            CommandAndHqPolicy.ResolveEffectiveTacticalIntensityTier(1, true, false, false) == 1 &&
            CommandAndHqPolicy.ResolveEffectiveTacticalIntensityTier(2, false, true, true) == 2 &&
            CommandAndHqPolicy.ResolveEffectiveTacticalIntensityTier(2, true, false, false) == 2 &&
            CommandAndHqPolicy.ResolveEffectiveTacticalIntensityTier(3, false, true, true) == 0 &&
            CommandAndHqPolicy.ResolveEffectiveTacticalIntensityTier(3, false, true, false) == 2 &&
            CommandAndHqPolicy.ResolveEffectiveTacticalIntensityTier(3, false, false, true) == 2 &&
            CommandAndHqPolicy.ResolveEffectiveTacticalIntensityTier(3, false, false, false) == 2 &&
            CommandAndHqPolicy.ResolveEffectiveTacticalIntensityTier(3, true, true, false) == 0 &&
            CommandAndHqPolicy.ResolveEffectiveTacticalIntensityTier(3, true, false, false) == 0);

        var tiStd = CommandAndHqPolicy.GetTacticalIntensityModifiers(0);
        var tiHrd = CommandAndHqPolicy.GetTacticalIntensityModifiers(1);
        var tiRth = CommandAndHqPolicy.GetTacticalIntensityModifiers(2);
        var tiDef = CommandAndHqPolicy.GetTacticalIntensityModifiers(99);
        Assert("200. CommandAndHqPolicy GetTacticalIntensityModifiers returns exact Standard/Hardened/Ruthless multipliers",
            Math.Abs(tiStd.ReactionDelayMult - 1.0f) < 0.001f &&
            Math.Abs(tiStd.MinVeterancyFloor - 0.0f) < 0.001f &&
            Math.Abs(tiStd.TacticalAggressionMult - 1.0f) < 0.001f &&
            Math.Abs(tiStd.DefenderHoldMult - 1.0f) < 0.001f &&
            Math.Abs(tiStd.WitnessedKillerBonusMult - 1.0f) < 0.001f &&
            Math.Abs(tiStd.WitnessedKillerWindowMult - 1.0f) < 0.001f &&
            Math.Abs(tiStd.HvtScanIntervalMult - 1.0f) < 0.001f &&
            Math.Abs(tiStd.ArtilleryCooldownMult - 1.0f) < 0.001f &&
            Math.Abs(tiHrd.ReactionDelayMult - 0.82f) < 0.001f &&
            Math.Abs(tiHrd.MinVeterancyFloor - 0.30f) < 0.001f &&
            Math.Abs(tiHrd.TacticalAggressionMult - 1.12f) < 0.001f &&
            Math.Abs(tiHrd.DefenderHoldMult - 1.18f) < 0.001f &&
            Math.Abs(tiHrd.WitnessedKillerBonusMult - 1.25f) < 0.001f &&
            Math.Abs(tiHrd.WitnessedKillerWindowMult - 1.22f) < 0.001f &&
            Math.Abs(tiHrd.HvtScanIntervalMult - 0.82f) < 0.001f &&
            Math.Abs(tiHrd.ArtilleryCooldownMult - 0.96f) < 0.001f &&
            Math.Abs(tiRth.ReactionDelayMult - 0.68f) < 0.001f &&
            Math.Abs(tiRth.MinVeterancyFloor - 0.60f) < 0.001f &&
            Math.Abs(tiRth.TacticalAggressionMult - 1.20f) < 0.001f &&
            Math.Abs(tiRth.DefenderHoldMult - 1.32f) < 0.001f &&
            Math.Abs(tiRth.WitnessedKillerBonusMult - 1.50f) < 0.001f &&
            Math.Abs(tiRth.WitnessedKillerWindowMult - 1.44f) < 0.001f &&
            Math.Abs(tiRth.HvtScanIntervalMult - 0.65f) < 0.001f &&
            Math.Abs(tiRth.ArtilleryCooldownMult - 0.92f) < 0.001f &&
            Math.Abs(tiDef.ReactionDelayMult - 1.0f) < 0.001f &&
            Math.Abs(tiDef.DefenderHoldMult - 1.0f) < 0.001f &&
            Math.Abs(tiDef.ArtilleryCooldownMult - 1.0f) < 0.001f);

        Assert("201. CoverAndStancePolicy IsFortifiedCoverName matches bunkers, trenches, caves, dugouts, blockhouses, spiderholes, revetments and rejects foliage/roads",
            CoverAndStancePolicy.IsFortifiedCoverName("Iwo_Cave_Entrance_01") &&
            CoverAndStancePolicy.IsFortifiedCoverName("TunnelExit") &&
            CoverAndStancePolicy.IsFortifiedCoverName("Log_Dugout") &&
            CoverAndStancePolicy.IsFortifiedCoverName("Concrete_Blockhouse") &&
            CoverAndStancePolicy.IsFortifiedCoverName("Spiderhole_A") &&
            CoverAndStancePolicy.IsFortifiedCoverName("Gun_Revetment") &&
            CoverAndStancePolicy.IsFortifiedCoverName("Bunker_MG") &&
            CoverAndStancePolicy.IsFortifiedCoverName("Pillbox_North") &&
            CoverAndStancePolicy.IsFortifiedCoverName("Trench_Wall") &&
            !CoverAndStancePolicy.IsFortifiedCoverName("PineTree_04") &&
            !CoverAndStancePolicy.IsFortifiedCoverName("Bush_Green") &&
            !CoverAndStancePolicy.IsFortifiedCoverName("DirtRoad_Main") &&
            !CoverAndStancePolicy.IsFortifiedCoverName("TallGrass_Patch") &&
            !CoverAndStancePolicy.IsFortifiedCoverName(""));

        Assert("202. CoverAndStancePolicy IsDefenderAnchoredInFortifiedPosition generalizes beyond beachheads",
            CoverAndStancePolicy.IsDefenderAnchoredInFortifiedPosition(true, false, BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai, true, false, 0f, 50f, 50f, 110f, true, true) &&
            CoverAndStancePolicy.IsDefenderAnchoredInFortifiedPosition(true, false, BattleAtmosphereArchetype.UrbanFortress, false, false, 0f, 10f, 10f, 75f, true, true) &&
            CoverAndStancePolicy.IsDefenderAnchoredInFortifiedPosition(true, false, BattleAtmosphereArchetype.MountainRidgeGrind, false, false, 0f, 20f, 26f, 95f, true, false) &&
            !CoverAndStancePolicy.IsDefenderAnchoredInFortifiedPosition(false, false, BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai, true, false, 0f, 50f, 50f, 50f, true, true) &&
            !CoverAndStancePolicy.IsDefenderAnchoredInFortifiedPosition(true, false, BattleAtmosphereArchetype.UrbanFortress, false, false, 0f, 10f, 10f, 60f, true, false) &&
            !CoverAndStancePolicy.IsDefenderAnchoredInFortifiedPosition(true, false, BattleAtmosphereArchetype.UrbanFortress, false, false, 0f, 10f, 10f, 95f, true, true) &&
            !CoverAndStancePolicy.IsDefenderAnchoredInFortifiedPosition(true, false, BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai, true, false, 0f, 50f, 50f, 140f, true, true));

        Assert("203. CoverAndStancePolicy ShouldReleaseDefenderCoverLockToContest releases inland fortified defenders on critical contests even under fire",
            !CoverAndStancePolicy.ShouldReleaseDefenderCoverLockToContest(true, false, false, false, false, false, false, false, true, false) &&
            !CoverAndStancePolicy.ShouldReleaseDefenderCoverLockToContest(true, true, false, true, false, false, false, false, true, false) &&
            CoverAndStancePolicy.ShouldReleaseDefenderCoverLockToContest(true, true, false, true, true, false, false, false, true, true) &&
            CoverAndStancePolicy.ShouldReleaseDefenderCoverLockToContest(true, true, false, true, false, false, false, false, true, true));

        Assert("204. CommandAndHqPolicy ShouldDeploySurplusDefenseScreen blocks Kuribayashi/Pacific defenders and allows European defenders",
            !CommandAndHqPolicy.ShouldDeploySurplusDefenseScreen(true, true, BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai) &&
            !CommandAndHqPolicy.ShouldDeploySurplusDefenseScreen(true, true, BattleAtmosphereArchetype.AmphibiousBeachhead) &&
            !CommandAndHqPolicy.ShouldDeploySurplusDefenseScreen(true, false, BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai) &&
            CommandAndHqPolicy.ShouldDeploySurplusDefenseScreen(false, true, BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai) &&
            CommandAndHqPolicy.ShouldDeploySurplusDefenseScreen(true, false, BattleAtmosphereArchetype.UrbanFortress));

        float vCalmNorm = VisionAcousticsPolicy.ComputeVoiceAudibleRadius(false, 0f, 0f);
        float vCalmUrg = VisionAcousticsPolicy.ComputeVoiceAudibleRadius(true, 0f, 0f);
        float vRainNorm = VisionAcousticsPolicy.ComputeVoiceAudibleRadius(false, 1.0f, 0f);
        float vBlastNorm = VisionAcousticsPolicy.ComputeVoiceAudibleRadius(false, 0f, 0.85f);
        float vStormBlast = VisionAcousticsPolicy.ComputeVoiceAudibleRadius(false, 1.0f, 0.85f);
        Assert("205. VisionAcousticsPolicy ComputeVoiceAudibleRadius scales calm 16m/19m and damps sharply in rain/deafening",
            Math.Abs(vCalmNorm - 16.0f) < 0.01f &&
            Math.Abs(vCalmUrg - 19.0f) < 0.01f &&
            Math.Abs(vRainNorm - 8.8f) < 0.05f &&
            vBlastNorm < 6.5f &&
            vStormBlast < 4.0f);

        Assert("206. CompatYieldFlags.FlamethrowerTankRupture is unique bit 27",
            CompatYieldFlags.FlamethrowerTankRupture == (CompatYieldFlags)(1u << 27) &&
            (CompatYieldFlags.FlamethrowerTankRupture & CompatYieldFlags.AutoPeekOverCover) == CompatYieldFlags.None &&
            (CompatYieldFlags.FlamethrowerTankRupture & CompatYieldFlags.RealisticVehicleArmor) == CompatYieldFlags.None);

        float gs15Vet = CombatAndSupportPolicy.ComputeLethalGrenadeScatterRadius(15f, 0.65f, 0f);
        float gs15Rookie = CombatAndSupportPolicy.ComputeLethalGrenadeScatterRadius(15f, 1.0f, 0f);
        float gs25Supp = CombatAndSupportPolicy.ComputeLethalGrenadeScatterRadius(25f, 1.0f, 80f);
        Assert("207. CombatAndSupportPolicy ComputeLethalGrenadeScatterRadius widens realistic scatter within [0.90, 4.20]",
            gs15Rookie > gs15Vet &&
            gs15Rookie >= 1.95f &&
            gs15Vet >= 1.25f &&
            gs25Supp > gs15Rookie &&
            gs25Supp <= 4.20f &&
            CombatAndSupportPolicy.ComputeLethalGrenadeScatterRadius(2f, 0.1f, 0f) == 0.90f &&
            CombatAndSupportPolicy.ComputeLethalGrenadeScatterRadius(80f, 1.0f, 100f) == 4.20f);

        Assert("208. CombatAndSupportPolicy ShouldTrackLiveGrenadeTargetAtRelease blocks blind/no-LOS/vehicle tracking",
            CombatAndSupportPolicy.ShouldTrackLiveGrenadeTargetAtRelease(false, false, true) &&
            !CombatAndSupportPolicy.ShouldTrackLiveGrenadeTargetAtRelease(true, false, true) &&
            !CombatAndSupportPolicy.ShouldTrackLiveGrenadeTargetAtRelease(false, true, true) &&
            !CombatAndSupportPolicy.ShouldTrackLiveGrenadeTargetAtRelease(false, false, false));

        Assert("209. VisionAcousticsPolicy ApplyQuietFlankerCloseFovCap narrows rear bubble past 2.5m for quiet crouch/prone flankers",
            VisionAcousticsPolicy.ApplyQuietFlankerCloseFovCap(180f, 2.0f, true, false) == 180f &&
            VisionAcousticsPolicy.ApplyQuietFlankerCloseFovCap(180f, 6.0f, true, false) == 105f &&
            VisionAcousticsPolicy.ApplyQuietFlankerCloseFovCap(90f, 18.0f, true, false) == 90f &&
            VisionAcousticsPolicy.ApplyQuietFlankerCloseFovCap(180f, 6.0f, false, false) == 180f &&
            VisionAcousticsPolicy.ApplyQuietFlankerCloseFovCap(180f, 6.0f, true, true) == 180f);

        float twistClamped = CoverAndStancePolicy.ClampTorsoTwistStep(0f, 35f, 0.005f, 140f);
        float twistNeg = CoverAndStancePolicy.ClampTorsoTwistStep(10f, -25f, 0.01f, 140f);
        Assert("210. CoverAndStancePolicy ComputeCombatTurnRateCapDegPerSec & ClampTorsoTwistStep bound snap-turns cleanly",
            CoverAndStancePolicy.ComputeCombatTurnRateCapDegPerSec(InfantryPose.Standing, false) == 300f &&
            CoverAndStancePolicy.ComputeCombatTurnRateCapDegPerSec(InfantryPose.Crouch, false) == 260f &&
            CoverAndStancePolicy.ComputeCombatTurnRateCapDegPerSec(InfantryPose.Prone, false) == 185f &&
            CoverAndStancePolicy.ComputeCombatTurnRateCapDegPerSec(InfantryPose.Standing, true) == 170f &&
            Math.Abs(twistClamped - 0.7f) < 0.01f &&
            Math.Abs(twistNeg - 8.6f) < 0.01f &&
            Math.Abs(CoverAndStancePolicy.ClampTorsoTwistStep(5f, 6f, 0.02f, 140f) - 6f) < 0.001f);

        Assert("211. CoverAndStancePolicy ShouldBlockRapidPoseReversal blocks symmetric Idle<->Crouch flips < 2.10s while allowing heavy-fire ducks >= 0.85s (sup>=60) and emergencies",
            CoverAndStancePolicy.ShouldBlockRapidPoseReversal(InfantryPose.Crouch, InfantryPose.Standing, InfantryPose.Standing, 0.40f, false, 0f, false) &&
            CoverAndStancePolicy.ShouldBlockRapidPoseReversal(InfantryPose.Crouch, InfantryPose.Standing, InfantryPose.Standing, 1.95f, false, 15f, true) &&
            CoverAndStancePolicy.ShouldBlockRapidPoseReversal(InfantryPose.Standing, InfantryPose.Crouch, InfantryPose.Crouch, 1.85f, false, 45f, false) &&
            CoverAndStancePolicy.ShouldBlockRapidPoseReversal(InfantryPose.Standing, InfantryPose.Crouch, InfantryPose.Crouch, 0.70f, false, 65f, false) &&
            CoverAndStancePolicy.ShouldBlockRapidPoseReversal(InfantryPose.Standing, InfantryPose.Crouch, InfantryPose.Crouch, 0.90f, false, 65f, true) &&
            !CoverAndStancePolicy.ShouldBlockRapidPoseReversal(InfantryPose.Standing, InfantryPose.Crouch, InfantryPose.Crouch, 0.90f, false, 65f, false) &&
            !CoverAndStancePolicy.ShouldBlockRapidPoseReversal(InfantryPose.Crouch, InfantryPose.Standing, InfantryPose.Standing, 2.12f, false, 0f, false) &&
            !CoverAndStancePolicy.ShouldBlockRapidPoseReversal(InfantryPose.Standing, InfantryPose.Crouch, InfantryPose.Crouch, 0.10f, true, 0f, false) &&
            !CoverAndStancePolicy.ShouldBlockRapidPoseReversal(InfantryPose.Prone, InfantryPose.Standing, InfantryPose.Standing, 0.10f, false, 0f, true) &&
            !CoverAndStancePolicy.ShouldBlockRapidPoseReversal(InfantryPose.Crouch, InfantryPose.Standing, InfantryPose.Crouch, 0.10f, false, 0f, false));

        Assert("212. CommandAndHqPolicy softened ComputeDesiredSeqUpdateHz & ShouldPauseBackgroundExtraSeqTicks throttle slow single-core CPUs cleanly",
            CommandAndHqPolicy.ComputeDesiredSeqUpdateHz(120, 1, 0.010f, 0.010f, 0) == 135f &&
            CommandAndHqPolicy.ComputeDesiredSeqUpdateHz(120, 1, 0.016f, 0.016f, 0) == 95f &&
            CommandAndHqPolicy.ComputeDesiredSeqUpdateHz(120, 1, 0.021f, 0.020f, 0) == 68f &&
            CommandAndHqPolicy.ComputeDesiredSeqUpdateHz(120, 2, 0.016f, 0.016f, 0) == 85f &&
            CommandAndHqPolicy.ComputeDesiredSeqUpdateHz(120, 2, 0.021f, 0.020f, 0) == 60f &&
            CommandAndHqPolicy.ShouldPauseBackgroundExtraSeqTicks(0.016f, 0.25f, 0) &&
            !CommandAndHqPolicy.ShouldPauseBackgroundExtraSeqTicks(0.016f, 0.12f, 0) &&
            CommandAndHqPolicy.ShouldPauseBackgroundExtraSeqTicks(0.013f, 0.32f, 0) &&
            !CommandAndHqPolicy.ShouldPauseBackgroundExtraSeqTicks(0.013f, 0.25f, 0) &&
            !CommandAndHqPolicy.ShouldPauseBackgroundExtraSeqTicks(0.033f, 0.30f, 30) &&
            CommandAndHqPolicy.ShouldPauseBackgroundExtraSeqTicks(0.033f, 0.50f, 30));

        Assert("213. CoverAndStancePolicy ComputeWallCheckInterval scales cleanly by range and frame time",
            Math.Abs(CoverAndStancePolicy.ComputeWallCheckInterval(8f, 0.008f) - 0.16f) < 0.001f &&
            Math.Abs(CoverAndStancePolicy.ComputeWallCheckInterval(8f, 0.016f) - 0.20f) < 0.001f &&
            Math.Abs(CoverAndStancePolicy.ComputeWallCheckInterval(25f, 0.008f) - 0.22f) < 0.001f &&
            Math.Abs(CoverAndStancePolicy.ComputeWallCheckInterval(25f, 0.016f) - 0.26f) < 0.001f);

        {
            float afterSpike = CommandAndHqPolicy.UpdateRollingSeqTickMs(0.10f, 5.0f);
            float afterSlow = CommandAndHqPolicy.UpdateRollingSeqTickMs(0.35f, 0.35f);
            float decayed = 0.35f;
            for (int i = 0; i < 240; i++)
                decayed = CommandAndHqPolicy.DecayRollingSeqTickMsWhilePaused(decayed, 0.0167f);
            float floorDecayed = CommandAndHqPolicy.DecayRollingSeqTickMsWhilePaused(0.001f, 0.10f);
            Assert("214. CommandAndHqPolicy UpdateRollingSeqTickMs clamps outlier spikes and DecayRollingSeqTickMsWhilePaused prevents permanent latch",
                afterSpike < 0.22f &&
                Math.Abs(afterSpike - 0.208f) < 0.001f &&
                Math.Abs(afterSlow - 0.35f) < 0.001f &&
                CommandAndHqPolicy.UpdateRollingSeqTickMs(0f, 5.0f) == 1.0f &&
                CommandAndHqPolicy.UpdateRollingSeqTickMs(0.20f, -1.0f) < 0.20f &&
                decayed < 0.22f &&
                decayed >= 0f &&
                floorDecayed == 0f);
        }

        {
            int marineHint = VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint("marine_fireteam");
            int infHint = VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint("infantry_section");
            int engHint = VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint("engineer_fireteam");
            int engTypoHint = VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint("enineer_fireteam");
            int tankHint = VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint("tank_crew");
            int tankMkrHint = VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint("mkr_tank");
            int pilotHint = VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint("pilot_crew");
            int planeMkrHint = VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint("mkr_plane");
            int defaultMkrHint = VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint("mkr_infantry");

            Assert("215. VehicleCrewSeatPolicy classifies squadCode hints and prevents infantry/Co-op/engineer crew regressions while preserving tank & bomber crews",
                marineHint == -1 &&
                infHint == -1 &&
                engHint == -1 &&
                engTypoHint == -1 &&
                tankHint == 1 &&
                tankMkrHint == 1 &&
                pilotHint == 2 &&
                planeMkrHint == 2 &&
                defaultMkrHint == 0 &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(marineHint, false, false, 4, false, false, false, true, true, false, true) == SquadCrewClassification.Infantry &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(infHint, false, false, 4, false, false, false, true, true, false, false) == SquadCrewClassification.Infantry &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(engHint, false, false, 3, false, false, false, true, true, false, true) == SquadCrewClassification.Infantry &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(engTypoHint, false, false, 3, false, false, false, true, true, false, true) == SquadCrewClassification.Infantry &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(defaultMkrHint, false, false, 8, false, false, false, false, true, false, true) == SquadCrewClassification.Infantry &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(defaultMkrHint, false, false, 4, true, false, false, true, true, false, true) == SquadCrewClassification.Infantry &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(defaultMkrHint, false, false, 4, false, false, false, false, false, false, true) == SquadCrewClassification.Infantry &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(defaultMkrHint, false, false, 4, false, false, false, false, false, false, false) == SquadCrewClassification.PendingUndetermined &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(tankHint, false, false, 4, false, false, false, false, false, false, true) == SquadCrewClassification.GroundVehicleCrew &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(tankMkrHint, false, false, 3, false, false, false, false, false, false, true) == SquadCrewClassification.GroundVehicleCrew &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(defaultMkrHint, false, false, 4, false, false, false, true, false, false, false) == SquadCrewClassification.GroundVehicleCrew &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(defaultMkrHint, false, false, 3, false, false, false, false, true, false, true) == SquadCrewClassification.GroundVehicleCrew &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(pilotHint, false, false, 2, false, false, false, false, false, false, true) == SquadCrewClassification.AirCrew &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(planeMkrHint, false, false, 1, false, false, false, false, false, false, true) == SquadCrewClassification.AirCrew &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(defaultMkrHint, false, false, 8, false, false, true, false, false, false, true) == SquadCrewClassification.AirCrew &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(defaultMkrHint, false, false, 8, false, true, true, false, false, false, true) == SquadCrewClassification.Infantry);
        }

        Assert("216. CommandAndHqPolicy friendly artillery grace tail & warning enforce confirmation, live battery, altitude, and radio link",
            !CommandAndHqPolicy.ShouldRetainFriendlyBarrageGraceTail(10f, false, true, 18f) &&
            !CommandAndHqPolicy.ShouldRetainFriendlyBarrageGraceTail(10f, true, false, 18f) &&
            CommandAndHqPolicy.ShouldRetainFriendlyBarrageGraceTail(17.9f, true, true, 18f) &&
            !CommandAndHqPolicy.ShouldRetainFriendlyBarrageGraceTail(18.0f, true, true, 18f) &&
            !CommandAndHqPolicy.ShouldWarnPlayerOfFriendlyArtillery(true, false, true, true, 0f, true, true, true) &&
            !CommandAndHqPolicy.ShouldWarnPlayerOfFriendlyArtillery(true, true, false, true, 0f, true, true, true) &&
            !CommandAndHqPolicy.ShouldWarnPlayerOfFriendlyArtillery(true, true, true, true, 0f, true, false, false) &&
            CommandAndHqPolicy.ShouldWarnPlayerOfFriendlyArtillery(true, true, true, true, 0f, true, true, false) &&
            CommandAndHqPolicy.ShouldWarnPlayerOfFriendlyArtillery(true, true, true, true, 0f, true, false, true) &&
            CommandAndHqPolicy.ShouldWarnPlayerOfFriendlyArtillery(true, true, true, true, 0f, false, false, false) &&
            !CommandAndHqPolicy.ShouldWarnPlayerOfFriendlyArtillery(true, true, true, true, 80f, false, true, true) &&
            !CommandAndHqPolicy.ShouldWarnPlayerOfFriendlyArtillery(true, true, true, false, 0f, false, true, true) &&
            !CommandAndHqPolicy.ShouldWarnPlayerOfFriendlyArtillery(false, true, true, true, 0f, false, true, true));

        {
            long ck2 = CoverAndStancePolicy.ComputeCeilingCacheKey(10, 5, -12, 2.0f);
            long ck3 = CoverAndStancePolicy.ComputeCeilingCacheKey(10, 5, -12, 3.0f);
            long ck55 = CoverAndStancePolicy.ComputeCeilingCacheKey(10, 5, -12, 5.5f);
            long ck85 = CoverAndStancePolicy.ComputeCeilingCacheKey(10, 5, -12, 8.5f);
            long ck55b = CoverAndStancePolicy.ComputeCeilingCacheKey(10, 5, -12, 5.5f);
            Assert("217. CoverAndStancePolicy tunnel helpers bucket ceiling heights, guard scatter/cliffs, and relax tunnel surrender",
                ck2 != ck3 && ck2 != ck55 && ck2 != ck85 && ck3 != ck55 && ck3 != ck85 && ck55 != ck85 && ck55 == ck55b &&
                !CoverAndStancePolicy.ShouldCancelEnclosedSpacingScatter(false, 25f, 40f, true) &&
                !CoverAndStancePolicy.ShouldCancelEnclosedSpacingScatter(true, 25f, 26.5f, false) &&
                CoverAndStancePolicy.ShouldCancelEnclosedSpacingScatter(true, 25f, 28.0f, false) &&
                CoverAndStancePolicy.ShouldCancelEnclosedSpacingScatter(true, 25f, 25.5f, true) &&
                CoverAndStancePolicy.ShouldSuppressUpperFloorCliffEscape(true, false) &&
                !CoverAndStancePolicy.ShouldSuppressUpperFloorCliffEscape(false, false) &&
                !CoverAndStancePolicy.ShouldSuppressUpperFloorCliffEscape(true, true) &&
                CoverAndStancePolicy.ShouldTriggerStuckTrappedSurrender(45f, 4, 30f * 30f, false, true) &&
                !CoverAndStancePolicy.ShouldTriggerStuckTrappedSurrender(45f, 4, 30f * 30f, true, false) &&
                !CoverAndStancePolicy.ShouldTriggerStuckTrappedSurrender(89f, 6, 30f * 30f, true, false) &&
                !CoverAndStancePolicy.ShouldTriggerStuckTrappedSurrender(95f, 6, 30f * 30f, true, true) &&
                CoverAndStancePolicy.ShouldTriggerStuckTrappedSurrender(90f, 6, 30f * 30f, true, false) &&
                !CoverAndStancePolicy.ShouldTriggerStuckTrappedSurrender(120f, 8, 20f * 20f, true, false));
        }

        Assert("218. VehicleCrewSeatPolicy.IsCrewPersonalityClassMismatch distinguishes vehicle/air commanders from infantry SLs & merged crewmen",
            !VehicleCrewSeatPolicy.IsCrewPersonalityClassMismatch(true, "Squad Leader", "tank_crew", true, true) &&
            !VehicleCrewSeatPolicy.IsCrewPersonalityClassMismatch(true, "Squad Leader", "pilot_crew", true, true) &&
            !VehicleCrewSeatPolicy.IsCrewPersonalityClassMismatch(true, "Squad Leader", "", true, true) &&
            !VehicleCrewSeatPolicy.IsCrewPersonalityClassMismatch(true, "Squad Leader", "mkr_infantry", true, true) &&
            VehicleCrewSeatPolicy.IsCrewPersonalityClassMismatch(true, "Squad Leader", "rifle_fireteam", true, false) &&
            VehicleCrewSeatPolicy.IsCrewPersonalityClassMismatch(true, "Squad Leader", "", true, false) &&
            VehicleCrewSeatPolicy.IsCrewPersonalityClassMismatch(true, "Squad Leader", "", false, false) &&
            VehicleCrewSeatPolicy.IsCrewPersonalityClassMismatch(true, "Crewman", "MG_fireteam", true, false) &&
            !VehicleCrewSeatPolicy.IsCrewPersonalityClassMismatch(true, "Crewman", "tank_crew", true, true) &&
            VehicleCrewSeatPolicy.IsCrewPersonalityClassMismatch(true, "Rifleman", "", true, true) &&
            VehicleCrewSeatPolicy.IsCrewPersonalityClassMismatch(true, "Medic", "", true, true) &&
            VehicleCrewSeatPolicy.IsCrewPersonalityClassMismatch(true, "Machine Gunner", "", true, true) &&
            VehicleCrewSeatPolicy.IsCrewPersonalityClassMismatch(true, "Flamethrower", "", true, true) &&
            !VehicleCrewSeatPolicy.IsCrewPersonalityClassMismatch(false, "Squad Leader", "rifle_fireteam", true, false) &&
            !VehicleCrewSeatPolicy.IsCrewPersonalityClassMismatch(false, "Rifleman", "MG_fireteam", true, false));

        Assert("219. CoverAndStancePolicy.ComputeFootUnstickDelaySeconds applies 3.5s leader patience, 1.8s regular, and 0s hull",
            MathF.Abs(CoverAndStancePolicy.ComputeFootUnstickDelaySeconds(false, false) - 1.8f) < 1e-4f &&
            MathF.Abs(CoverAndStancePolicy.ComputeFootUnstickDelaySeconds(true, false) - 3.5f) < 1e-4f &&
            MathF.Abs(CoverAndStancePolicy.ComputeFootUnstickDelaySeconds(true, true)) < 1e-4f &&
            MathF.Abs(CoverAndStancePolicy.ComputeFootUnstickDelaySeconds(false, true)) < 1e-4f);

        {
            float highSpread = VisionAcousticsPolicy.ClampVoicePitchSpread(0.80f);
            float negSpread = VisionAcousticsPolicy.ClampVoicePitchSpread(-0.10f);
            var hiPersona = VisionAcousticsPolicy.ComputeVoicePersonaProfile(0xFFFFFFFFu, 1928, 0.50f);
            var loPersona = VisionAcousticsPolicy.ComputeVoicePersonaProfile(0u, 1895, 0.50f);
            VisionAcousticsPolicy.ComputeEffectiveVoiceCalloutParams(in hiPersona, 0.50f, 1.0f, true, 90f, false, false, false,
                out float hiPitch, out _, out _, out _, out _);
            VisionAcousticsPolicy.ComputeEffectiveVoiceCalloutParams(in loPersona, 0.50f, -1.0f, false, 0f, false, false, false,
                out float loPitch, out _, out _, out _, out _);
            Assert("220. VisionAcousticsPolicy allows manual VoicePitchSpread up to 0.50 clamped cleanly inside [0.45, 1.55]",
                MathF.Abs(highSpread - 0.50f) < 1e-4f &&
                MathF.Abs(negSpread) < 1e-4f &&
                hiPitch <= 1.55f && hiPitch >= 1.25f &&
                loPitch >= 0.45f && loPitch <= 0.75f);
        }

        {
            CombatAndSupportPolicy.ResolveLethalThrowSafetyThresholds(true, true, false, false, 6.5f,
                out float atTimedSelf, out float atTimedAi, out float atTimedPl);
            CombatAndSupportPolicy.ResolveLethalThrowSafetyThresholds(true, true, true, false, 5.0f,
                out float atImpSelf, out float atImpAi, out float atImpPl);
            CombatAndSupportPolicy.ResolveLethalThrowSafetyThresholds(false, false, false, false, 4.5f,
                out float fragSelf, out float fragAi, out float fragPl);
            CombatAndSupportPolicy.ResolveLethalThrowSafetyThresholds(false, true, false, false, 7.0f,
                out float demoSelf, out float demoAi, out float demoPl);
            Assert("221. CombatAndSupportPolicy.ResolveLethalThrowSafetyThresholds unblocks close timed/sticky AT vs vehicles while guarding impact AT & frags",
                MathF.Abs(atTimedSelf - 2.5f) < 1e-4f && MathF.Abs(atTimedAi - 6.0f) < 1e-4f && MathF.Abs(atTimedPl - 9.0f) < 1e-4f &&
                MathF.Abs(atImpSelf - 8.5f) < 1e-4f && atImpAi >= 8.5f && atImpPl >= 13.0f &&
                MathF.Abs(fragSelf - 8.5f) < 1e-4f && fragAi >= 11.5f && fragPl >= 15.0f &&
                MathF.Abs(demoSelf - 8.5f) < 1e-4f && demoAi >= 16.0f && demoPl >= 19.0f);
        }

        {
            CoverAndStancePolicy.EvaluateProneBipodRetryCooldown(false, 1, out float busyCd, out float busyNoProne, out byte busyFails);
            CoverAndStancePolicy.EvaluateProneBipodRetryCooldown(true, 0, out float fail1Cd, out float fail1NoProne, out byte fail1Fails);
            CoverAndStancePolicy.EvaluateProneBipodRetryCooldown(true, 1, out float fail2Cd, out float fail2NoProne, out byte fail2Fails);
            Assert("222. CoverAndStancePolicy aligns gunner open-ground prone (>=12m) and avoids 12s NoProneUntil ban on transient bipod states",
                CoverAndStancePolicy.ShouldOpenGroundGunnerUseProne(true, false, 12.0f) &&
                !CoverAndStancePolicy.ShouldOpenGroundGunnerUseProne(true, false, 11.9f) &&
                !CoverAndStancePolicy.ShouldOpenGroundGunnerUseProne(true, true, 40.0f) &&
                !CoverAndStancePolicy.ShouldOpenGroundGunnerUseProne(false, false, 40.0f) &&
                busyNoProne <= 0f && busyFails == 1 && busyCd < 1.0f &&
                fail1NoProne <= 0f && fail1Fails == 1 && fail1Cd < 1.0f &&
                MathF.Abs(fail2NoProne - 6.0f) < 1e-4f && fail2Fails == 0 && fail2Cd >= 1.5f);
        }

        Assert("223. VehicleCrewSeatPolicy.ShouldAllowCrossOriginInfantrySquadMerge supports foot<->transport & solo players while excluding fighting crews & open-open",
            VehicleCrewSeatPolicy.ShouldAllowCrossOriginInfantrySquadMerge(false, false, true, false, 1, 5, true, false, true, false) &&
            VehicleCrewSeatPolicy.ShouldAllowCrossOriginInfantrySquadMerge(false, false, false, true, 1, 5, false, false, true, false) &&
            VehicleCrewSeatPolicy.ShouldAllowCrossOriginInfantrySquadMerge(false, false, false, false, 1, 6, false, false, true, false) &&
            !VehicleCrewSeatPolicy.ShouldAllowCrossOriginInfantrySquadMerge(false, false, true, true, 1, 5, true, false, true, false) &&
            !VehicleCrewSeatPolicy.ShouldAllowCrossOriginInfantrySquadMerge(true, false, false, true, 1, 5, false, false, true, false) &&
            !VehicleCrewSeatPolicy.ShouldAllowCrossOriginInfantrySquadMerge(false, true, true, false, 1, 5, false, false, true, false) &&
            !VehicleCrewSeatPolicy.ShouldAllowCrossOriginInfantrySquadMerge(false, false, true, false, 1, 5, true, false, true, true) &&
            !VehicleCrewSeatPolicy.ShouldAllowCrossOriginInfantrySquadMerge(false, false, true, false, 1, 5, true, false, false, false) &&
            !VehicleCrewSeatPolicy.ShouldAllowCrossOriginInfantrySquadMerge(false, false, true, false, 2, 5, true, false, true, false) &&
            !VehicleCrewSeatPolicy.ShouldAllowCrossOriginInfantrySquadMerge(false, false, true, false, 1, 8, false, true, true, false) &&
            VehicleCrewSeatPolicy.ShouldAllowCrossOriginInfantrySquadMerge(false, false, true, false, 1, 8, true, true, true, false) &&
            !VehicleCrewSeatPolicy.ShouldAllowCrossOriginInfantrySquadMerge(false, false, true, false, 1, 10, true, false, true, false));

        {
            var dClose = CommandAndHqPolicy.EvaluateDefenderTankSupportPlacement(
                false, true, true, true, 0f, 0f, 30f, 50f, 0f, out float cx1, out float cz1);
            var dMed = CommandAndHqPolicy.EvaluateDefenderTankSupportPlacement(
                false, true, true, true, 0f, 0f, 30f, 120f, 0f, out float cx2, out float cz2);
            var dEdgeMax = CommandAndHqPolicy.EvaluateDefenderTankSupportPlacement(
                false, true, true, true, 0f, 0f, 30f, 0f, 150f, out float cx3, out float cz3);
            var dFar = CommandAndHqPolicy.EvaluateDefenderTankSupportPlacement(
                false, true, true, true, 0f, 0f, 30f, 151f, 0f, out _, out _);
            var dCounter = CommandAndHqPolicy.EvaluateDefenderTankSupportPlacement(
                false, true, true, false, 0f, 0f, 30f, 220f, 0f, out float cx4, out float cz4);
            var dNoTaskClamp = CommandAndHqPolicy.EvaluateDefenderTankSupportPlacement(
                false, true, false, false, 0f, 0f, 25f, 100f, 0f, out float cx5, out float cz5);
            var dNoTaskFar = CommandAndHqPolicy.EvaluateDefenderTankSupportPlacement(
                false, true, false, false, 0f, 0f, 25f, 175f, 0f, out _, out _);
            var dInvader = CommandAndHqPolicy.EvaluateDefenderTankSupportPlacement(
                false, false, true, true, 0f, 0f, 30f, 220f, 0f, out _, out _);
            var dHuman = CommandAndHqPolicy.EvaluateDefenderTankSupportPlacement(
                true, true, true, true, 0f, 0f, 30f, 220f, 0f, out _, out _);

            Assert("224. CommandAndHqPolicy.EvaluateDefenderTankSupportPlacement clamps medium defender calls, rejects >150m, and exempts counterattacks/invaders/humans",
                dClose == CommandAndHqPolicy.DefenderTankSupportDecision.AllowUnchanged &&
                MathF.Abs(cx1 - 50f) < 1e-4f && MathF.Abs(cz1) < 1e-4f &&
                dMed == CommandAndHqPolicy.DefenderTankSupportDecision.ClampToDefensiveLine &&
                MathF.Abs(cx2 - 40f) < 1e-4f && MathF.Abs(cz2) < 1e-4f &&
                dEdgeMax == CommandAndHqPolicy.DefenderTankSupportDecision.ClampToDefensiveLine &&
                MathF.Abs(cx3) < 1e-4f && MathF.Abs(cz3 - 40f) < 1e-4f &&
                dFar == CommandAndHqPolicy.DefenderTankSupportDecision.RejectTooFar &&
                dCounter == CommandAndHqPolicy.DefenderTankSupportDecision.AllowUnchanged &&
                MathF.Abs(cx4 - 220f) < 1e-4f && MathF.Abs(cz4) < 1e-4f &&
                dNoTaskClamp == CommandAndHqPolicy.DefenderTankSupportDecision.ClampToDefensiveLine &&
                MathF.Abs(cx5 - 35f) < 1e-4f && MathF.Abs(cz5) < 1e-4f &&
                dNoTaskFar == CommandAndHqPolicy.DefenderTankSupportDecision.RejectTooFar &&
                dInvader == CommandAndHqPolicy.DefenderTankSupportDecision.AllowUnchanged &&
                dHuman == CommandAndHqPolicy.DefenderTankSupportDecision.AllowUnchanged);
        }

        // 225. Pinned-prone dwell and short intact-cover dash no-prone guard
        {
            float pinLow = CoverAndStancePolicy.ComputePinnedProneHoldSeconds(41.9f, 20f);
            float pinNearCov = CoverAndStancePolicy.ComputePinnedProneHoldSeconds(70f, 5.0f);
            float pinMid = CoverAndStancePolicy.ComputePinnedProneHoldSeconds(42.0f, 12f);
            float pinHigh = CoverAndStancePolicy.ComputePinnedProneHoldSeconds(120f, 12f);

            bool holdYes = CoverAndStancePolicy.ShouldHoldPinnedProneSuppression(true, false, false, false, false, 30f, 12f, 10f, 13.5f);
            bool holdLowSupp = CoverAndStancePolicy.ShouldHoldPinnedProneSuppression(true, false, false, false, false, 27.9f, 12f, 10f, 13.5f);
            bool holdNearCov = CoverAndStancePolicy.ShouldHoldPinnedProneSuppression(true, false, false, false, false, 50f, 5.0f, 10f, 13.5f);
            bool holdExpired = CoverAndStancePolicy.ShouldHoldPinnedProneSuppression(true, false, false, false, false, 50f, 12f, 14f, 13.5f);
            bool holdInCov = CoverAndStancePolicy.ShouldHoldPinnedProneSuppression(true, true, false, false, false, 50f, 12f, 10f, 13.5f);
            bool holdEmerg = CoverAndStancePolicy.ShouldHoldPinnedProneSuppression(true, false, false, false, true, 50f, 12f, 10f, 13.5f);

            float dashNoCov = CoverAndStancePolicy.ComputeCoverDashNoProneSeconds(8f, false);
            float dashShort = CoverAndStancePolicy.ComputeCoverDashNoProneSeconds(1.8f, true);
            float dashFar = CoverAndStancePolicy.ComputeCoverDashNoProneSeconds(16.1f, true);
            float dashMid = CoverAndStancePolicy.ComputeCoverDashNoProneSeconds(8.4f, true);
            float dashClamped = CoverAndStancePolicy.ComputeCoverDashNoProneSeconds(16.0f, true);

            Assert("225. CoverAndStancePolicy pinned-prone dwell & intact-cover dash no-prone guard",
                pinLow == 0f &&
                pinNearCov == 0f &&
                MathF.Abs(pinMid - 3.5f) < 1e-4f &&
                MathF.Abs(pinHigh - 5.5f) < 1e-4f &&
                holdYes && !holdLowSupp && !holdNearCov && !holdExpired && !holdInCov && !holdEmerg &&
                dashNoCov == 0f && dashShort == 0f && dashFar == 0f &&
                MathF.Abs(dashMid - 2.6f) < 1e-4f &&
                MathF.Abs(dashClamped - 3.4f) < 1e-4f);
        }

        // 226. Muzzle spine obstruction check distance bounds (prone / clear gun ray / stand-crouch)
        {
            float dProne = CoverAndStancePolicy.ComputeMuzzleSpineObstructionCheckDist(InfantryPose.Prone, 2.2f, 80f, false);
            float dClearGun = CoverAndStancePolicy.ComputeMuzzleSpineObstructionCheckDist(InfantryPose.Crouch, 2.2f, 80f, true);
            float dCrouchFar = CoverAndStancePolicy.ComputeMuzzleSpineObstructionCheckDist(InfantryPose.Crouch, 2.2f, 80f, false);
            float dStandMid = CoverAndStancePolicy.ComputeMuzzleSpineObstructionCheckDist(InfantryPose.Standing, 2.2f, 12f, false);
            float dTooClose = CoverAndStancePolicy.ComputeMuzzleSpineObstructionCheckDist(InfantryPose.Crouch, 2.2f, 0.55f, false);

            Assert("226. CoverAndStancePolicy.ComputeMuzzleSpineObstructionCheckDist tightens prone/clear-gun rays and caps mid-range spine check at 7.5m",
                MathF.Abs(dProne - 2.85f) < 1e-4f &&
                MathF.Abs(dClearGun - 2.85f) < 1e-4f &&
                MathF.Abs(dCrouchFar - 7.5f) < 1e-4f &&
                MathF.Abs(dStandMid - 4.56f) < 1e-4f &&
                dTooClose == 0f);
        }

        // 227. Revived knocked-out vehicle crew return policy (no teleport)
        {
            bool yes = VehicleCrewSeatPolicy.ShouldRevivedCrewReturnToVehicle(true, true, false, true, 32f, true, true, false, false, false);
            bool deadVeh = VehicleCrewSeatPolicy.ShouldRevivedCrewReturnToVehicle(false, true, false, true, 12f, true, true, false, false, false);
            bool transport = VehicleCrewSeatPolicy.ShouldRevivedCrewReturnToVehicle(true, false, false, true, 12f, true, true, false, false, false);
            bool retreated = VehicleCrewSeatPolicy.ShouldRevivedCrewReturnToVehicle(true, true, true, true, 12f, true, true, false, false, false);
            bool noSeat = VehicleCrewSeatPolicy.ShouldRevivedCrewReturnToVehicle(true, true, false, false, 12f, true, true, false, false, false);
            bool tooFar = VehicleCrewSeatPolicy.ShouldRevivedCrewReturnToVehicle(true, true, false, true, 90f, true, true, false, false, false);
            bool diffSq = VehicleCrewSeatPolicy.ShouldRevivedCrewReturnToVehicle(true, true, false, true, 12f, false, true, false, false, false);
            bool enemyVeh = VehicleCrewSeatPolicy.ShouldRevivedCrewReturnToVehicle(true, true, false, true, 12f, true, false, false, false, false);
            bool otherHuman = VehicleCrewSeatPolicy.ShouldRevivedCrewReturnToVehicle(true, true, false, true, 12f, true, true, true, false, false);
            bool samePlayerSq = VehicleCrewSeatPolicy.ShouldRevivedCrewReturnToVehicle(true, true, false, true, 12f, true, true, true, true, false);
            bool pilot = VehicleCrewSeatPolicy.ShouldRevivedCrewReturnToVehicle(true, true, false, true, 12f, true, true, false, false, true);

            Assert("227. VehicleCrewSeatPolicy.ShouldRevivedCrewReturnToVehicle gates operable friendly combat vehicles within 85m",
                yes && !deadVeh && !transport && !retreated && !noSeat && !tooFar &&
                !diffSq && !enemyVeh && !otherHuman && samePlayerSq && !pilot);
        }

        // 228. Optional BailedCrewScavengeAndFight toggle (default OFF preserves retreat behavior)
        {
            bool defNoInf = VehicleCrewSeatPolicy.ShouldGroundedTankCrewStayAndFight(false, false, false, false, false, false);
            bool defPistolPassive = VehicleCrewSeatPolicy.ShouldGroundedTankCrewStayAndFight(false, false, false, true, false, false);
            bool defArmed = VehicleCrewSeatPolicy.ShouldGroundedTankCrewStayAndFight(false, false, false, true, true, false);
            bool defBrawler = VehicleCrewSeatPolicy.ShouldGroundedTankCrewStayAndFight(false, false, false, true, false, true);
            bool optInNoInf = VehicleCrewSeatPolicy.ShouldGroundedTankCrewStayAndFight(true, false, false, false, false, false);
            bool optInAir = VehicleCrewSeatPolicy.ShouldGroundedTankCrewStayAndFight(true, true, false, true, true, true);
            bool optInRetreat = VehicleCrewSeatPolicy.ShouldGroundedTankCrewStayAndFight(true, false, true, true, true, true);

            Assert("228. VehicleCrewSeatPolicy.ShouldGroundedTankCrewStayAndFight preserves default retreat and honors opt-in scavenge/fight",
                !defNoInf && !defPistolPassive && defArmed && defBrawler &&
                optInNoInf && !optInAir && !optInRetreat);
        }

        Assert("229. GrenadeAvoidancePolicy.CanIssueMovementRoutineTranslation requires both valid 3D path and active moving state",
            GrenadeAvoidancePolicy.CanIssueMovementRoutineTranslation(hasValidPath: true, isMovingNow: true) &&
            !GrenadeAvoidancePolicy.CanIssueMovementRoutineTranslation(hasValidPath: false, isMovingNow: true) &&
            !GrenadeAvoidancePolicy.CanIssueMovementRoutineTranslation(hasValidPath: true, isMovingNow: false) &&
            !GrenadeAvoidancePolicy.CanIssueMovementRoutineTranslation(hasValidPath: false, isMovingNow: false));

        Assert("230. NativeDetourPolicy.IsUserTrustedCompanionGuid matches exact trimmed GUIDs across separators without partial false positives",
            NativeDetourPolicy.IsUserTrustedCompanionGuid("com.example.localmod", "com.example.localmod") &&
            NativeDetourPolicy.IsUserTrustedCompanionGuid(" org.local.audio , COM.EXAMPLE.LOCALMOD ; net.test.fx ", "com.example.localmod") &&
            NativeDetourPolicy.IsUserTrustedCompanionGuid("org.local.audio\ncom.example.localmod", "ORG.LOCAL.AUDIO") &&
            !NativeDetourPolicy.IsUserTrustedCompanionGuid("com.example.localmod.extra", "com.example.localmod") &&
            !NativeDetourPolicy.IsUserTrustedCompanionGuid("com.example.localmod", "com.example") &&
            !NativeDetourPolicy.IsUserTrustedCompanionGuid("", "com.example.localmod") &&
            !NativeDetourPolicy.IsUserTrustedCompanionGuid(null, "com.example.localmod") &&
            !NativeDetourPolicy.IsUserTrustedCompanionGuid("com.example.localmod", ""));

        {
            var kzRing = new CommandAndHqPolicy.KillzoneClusterRing();
            kzRing.RecordCasualty(50f, 0f, 0f, 90f, 0f, 25f, true, true, 10f);
            kzRing.RecordCasualty(54f, 0f, 2f, 92f, 0f, 24f, true, true, 14f);
            bool activeAt2 = kzRing.TryFindBlockingApproachKillzone(0f, 0f, 0f, 120f, 0f, true, 90f, 15f, out _, out _);
            kzRing.RecordCasualty(52f, 0f, -3f, 91f, 0f, 26f, true, true, 18f);
            bool activeAt3 = kzRing.TryFindBlockingApproachKillzone(0f, 0f, 0f, 120f, 0f, true, 90f, 25f, out var kzFound, out bool radioNeedsLos);

            bool cutOffTooFar = kzRing.TryFindBlockingApproachKillzone(0f, 0f, 0f, 120f, 0f, false, 90f, 25f, out _, out _);
            bool cutOffMidNeedsLos = kzRing.TryFindBlockingApproachKillzone(20f, 0f, 0f, 120f, 0f, false, 90f, 25f, out _, out bool midNeedsLos);
            bool cutOffCloseNoLos = kzRing.TryFindBlockingApproachKillzone(36f, 0f, 0f, 120f, 0f, false, 90f, 25f, out _, out bool closeNeedsLos);
            bool expiredAfter55 = kzRing.TryFindBlockingApproachKillzone(0f, 0f, 0f, 120f, 0f, true, 90f, 75f, out _, out _);

            Assert("231. KillzoneClusterRing activates strictly at >= 3 deaths within 18m and expires after 55s",
                !activeAt2 && activeAt3 && kzFound.DeathCount == 3 && !radioNeedsLos && !expiredAfter55);

            Assert("232. KillzoneClusterRing enforces non-omniscient radio (<=135m) vs visual sight (22-42m LOS, <=22m direct)",
                !cutOffTooFar && cutOffMidNeedsLos && midNeedsLos && cutOffCloseNoLos && !closeNeedsLos);

            var kzRightShooter = new CommandAndHqPolicy.KillzoneCluster { CenterX = 52f, CenterZ = 0f, HasShooter = true, ShooterX = 90f, ShooterZ = -25f, DeathCount = 3, Active = true };
            int signAwayRightShooter = CommandAndHqPolicy.ComputeKillzoneAvoidanceFlankSign(0f, 0f, 120f, 0f, in kzRightShooter, 0);
            int signAwayLeftShooter = CommandAndHqPolicy.ComputeKillzoneAvoidanceFlankSign(0f, 0f, 120f, 0f, in kzFound, 0);
            var kzHeadOn = new CommandAndHqPolicy.KillzoneCluster { CenterX = 52f, CenterZ = 0f, HasShooter = true, ShooterX = 100f, ShooterZ = 0f, DeathCount = 3, Active = true };
            int signFallbackEven = CommandAndHqPolicy.ComputeKillzoneAvoidanceFlankSign(0f, 0f, 120f, 0f, in kzHeadOn, 2);
            int signFallbackOdd = CommandAndHqPolicy.ComputeKillzoneAvoidanceFlankSign(0f, 0f, 120f, 0f, in kzHeadOn, 3);

            Assert("233. ComputeKillzoneAvoidanceFlankSign steers away from angled MG shooter and tie-breaks head-on lanes deterministically",
                signAwayRightShooter == -1 && signAwayLeftShooter == 1 && signFallbackEven == 1 && signFallbackOdd == -1);

            Assert("234. IsCoverExposedToKillzone rejects open/flanked cover while preserving directional frontal cover facing the MG shooter",
                CommandAndHqPolicy.IsCoverExposedToKillzone(50f, 0f, 1f, 0f, 180f, true, 100f, 0f) &&
                CommandAndHqPolicy.IsCoverExposedToKillzone(50f, 0f, 0f, 1f, 90f, true, 100f, 0f) &&
                CommandAndHqPolicy.IsCoverExposedToKillzone(50f, 0f, 1f, 0f, 90f, false, 0f, 0f) &&
                !CommandAndHqPolicy.IsCoverExposedToKillzone(50f, 0f, 1f, 0f, 90f, true, 100f, 0f));

            Assert("235. EvaluateKillzoneAvoidanceEligibility restricts avoidance strictly to eligible attacking AI foot squads",
                CommandAndHqPolicy.EvaluateKillzoneAvoidanceEligibility(false, false, false, false, false, false, false, true, 60f, false, false, 30f, 20f) &&
                !CommandAndHqPolicy.EvaluateKillzoneAvoidanceEligibility(true, false, false, false, false, false, false, true, 60f, false, false, 30f, 20f) &&
                !CommandAndHqPolicy.EvaluateKillzoneAvoidanceEligibility(false, false, true, false, false, false, false, true, 60f, false, false, 30f, 20f) &&
                !CommandAndHqPolicy.EvaluateKillzoneAvoidanceEligibility(false, false, false, false, false, true, false, true, 60f, false, false, 30f, 20f) &&
                !CommandAndHqPolicy.EvaluateKillzoneAvoidanceEligibility(false, false, false, false, false, false, true, true, 60f, false, false, 30f, 20f) &&
                !CommandAndHqPolicy.EvaluateKillzoneAvoidanceEligibility(false, false, false, false, false, false, false, true, 60f, true, false, 30f, 20f) &&
                !CommandAndHqPolicy.EvaluateKillzoneAvoidanceEligibility(false, false, false, false, false, false, false, true, 60f, false, false, 15f, 20f));

            Assert("236. EvaluateStaticEmplacementDismount retains mission-bound crews under fire/blasts and steps off temporarily only for close overrun/flank/bleeding",
                VehicleAndTurretPolicy.EvaluateStaticEmplacementDismount(true, false, true, false, false, false, true, false, true, 90f, false, false, false, false, false, true) == StaticEmplacementDismountAction.Stay &&
                VehicleAndTurretPolicy.EvaluateStaticEmplacementDismount(true, true, true, true, true, true, true, false, true, 95f, false, true, true, false, false, true) == StaticEmplacementDismountAction.Stay &&
                VehicleAndTurretPolicy.EvaluateStaticEmplacementDismount(true, false, false, true, true, true, true, false, true, 95f, false, true, true, false, false, true) == StaticEmplacementDismountAction.Stay &&
                VehicleAndTurretPolicy.EvaluateStaticEmplacementDismount(true, false, true, false, false, false, false, false, true, 10f, false, false, true, false, true, false) == StaticEmplacementDismountAction.TemporaryStepOff &&
                VehicleAndTurretPolicy.EvaluateStaticEmplacementDismount(true, false, true, false, false, false, false, false, true, 10f, false, true, false, false, true, false) == StaticEmplacementDismountAction.TemporaryStepOff &&
                VehicleAndTurretPolicy.EvaluateStaticEmplacementDismount(true, false, true, false, false, true, false, false, true, 10f, false, false, false, false, true, false) == StaticEmplacementDismountAction.TemporaryStepOff &&
                VehicleAndTurretPolicy.EvaluateStaticEmplacementDismount(true, false, true, true, false, false, false, false, true, 0f, false, false, false, false, true, false) == StaticEmplacementDismountAction.PermanentRelease &&
                VehicleAndTurretPolicy.EvaluateStaticEmplacementDismount(true, false, true, false, true, false, false, false, true, 0f, false, false, false, false, true, false) == StaticEmplacementDismountAction.PermanentRelease);

            Assert("237. EvaluateStaticEmplacementDismount preserves volunteer infantry self-preservation and front-moved-on dismount logic",
                VehicleAndTurretPolicy.EvaluateStaticEmplacementDismount(false, false, true, false, false, false, false, false, true, 46f, false, false, false, true, true, false) == StaticEmplacementDismountAction.PermanentRelease &&
                VehicleAndTurretPolicy.EvaluateStaticEmplacementDismount(false, false, true, false, false, false, false, false, true, 46f, true, false, false, true, true, false) == StaticEmplacementDismountAction.Stay &&
                VehicleAndTurretPolicy.EvaluateStaticEmplacementDismount(false, false, true, false, false, false, true, false, true, 0f, true, false, false, true, true, false) == StaticEmplacementDismountAction.PermanentRelease &&
                VehicleAndTurretPolicy.EvaluateStaticEmplacementDismount(false, false, true, false, false, false, false, false, true, 0f, false, false, false, false, true, false) == StaticEmplacementDismountAction.Stay &&
                VehicleAndTurretPolicy.EvaluateStaticEmplacementDismount(false, false, true, false, false, false, false, false, true, 0f, false, false, false, false, true, true) == StaticEmplacementDismountAction.PermanentRelease &&
                VehicleAndTurretPolicy.EvaluateStaticEmplacementDismount(false, false, true, false, false, false, false, false, true, 0f, false, false, false, false, false, false) == StaticEmplacementDismountAction.PermanentRelease);

            Assert("238. EvaluateMissionStaticEmplacementReboard keeps binding during cooldown/bleed/human takeover and releases only when inoperable/locked/dry",
                VehicleAndTurretPolicy.EvaluateMissionStaticEmplacementReboard(true, false, false, false, true, false, true, false) == StaticEmplacementReboardAction.PermanentRelease &&
                VehicleAndTurretPolicy.EvaluateMissionStaticEmplacementReboard(false, true, false, false, true, false, true, false) == StaticEmplacementReboardAction.PermanentRelease &&
                VehicleAndTurretPolicy.EvaluateMissionStaticEmplacementReboard(false, false, false, true, true, false, true, false) == StaticEmplacementReboardAction.PermanentRelease &&
                VehicleAndTurretPolicy.EvaluateMissionStaticEmplacementReboard(false, false, true, false, true, false, true, false) == StaticEmplacementReboardAction.WaitKeepingBinding &&
                VehicleAndTurretPolicy.EvaluateMissionStaticEmplacementReboard(false, false, false, false, false, false, true, false) == StaticEmplacementReboardAction.WaitKeepingBinding &&
                VehicleAndTurretPolicy.EvaluateMissionStaticEmplacementReboard(false, false, false, false, true, true, true, false) == StaticEmplacementReboardAction.WaitKeepingBinding &&
                VehicleAndTurretPolicy.EvaluateMissionStaticEmplacementReboard(false, false, false, false, true, false, false, false) == StaticEmplacementReboardAction.WaitKeepingBinding &&
                VehicleAndTurretPolicy.EvaluateMissionStaticEmplacementReboard(false, false, false, false, true, false, true, true) == StaticEmplacementReboardAction.WaitKeepingBinding &&
                VehicleAndTurretPolicy.EvaluateMissionStaticEmplacementReboard(false, false, false, false, true, false, true, false) == StaticEmplacementReboardAction.BoardNow);

            float segSqHit = VisionAcousticsPolicy.ComputePointToSegmentDistanceSq(20f, 1f, 3f, 0f, 1f, 0f, 60f, 1f, 0f, out float segTHit);
            float segSqBehind = VisionAcousticsPolicy.ComputePointToSegmentDistanceSq(-5f, 1f, 1f, 0f, 1f, 0f, 60f, 1f, 0f, out float segTBehind);
            Assert("239. Bullet whiz-by segment distance detects near-misses past bots while rejecting short travel or behind-shooter points",
                segTHit > 0.30f && segTHit < 0.36f &&
                System.Math.Abs(segSqHit - 9.0f) < 0.01f &&
                VisionAcousticsPolicy.ShouldTriggerBulletNearMissOrWhizBy(1600f, 90.25f, segSqHit, segTHit, 4.5f, 3600f) &&
                VisionAcousticsPolicy.ShouldTriggerBulletNearMissOrWhizBy(25f, 90.25f, 400f, 0.5f, 4.5f, 9f) &&
                !VisionAcousticsPolicy.ShouldTriggerBulletNearMissOrWhizBy(1600f, 90.25f, segSqBehind, segTBehind, 4.5f, 3600f) &&
                !VisionAcousticsPolicy.ShouldTriggerBulletNearMissOrWhizBy(1600f, 90.25f, segSqHit, segTHit, 4.5f, 9f));

            Assert("240. ShouldCommittedBoundSuppressCombat interrupts sprinting on close threats and active incoming side fire",
                CoverAndStancePolicy.ShouldCommittedBoundSuppressCombat(false, 5f, false, false) &&
                !CoverAndStancePolicy.ShouldCommittedBoundSuppressCombat(true, 18f, false, false) &&
                CoverAndStancePolicy.ShouldCommittedBoundSuppressCombat(true, 19f, false, false) &&
                !CoverAndStancePolicy.ShouldCommittedBoundSuppressCombat(true, 28f, true, true) &&
                CoverAndStancePolicy.ShouldCommittedBoundSuppressCombat(true, 30f, true, true) &&
                !CoverAndStancePolicy.ShouldCommittedBoundSuppressCombat(true, 8.5f, true, false) &&
                CoverAndStancePolicy.ShouldCommittedBoundSuppressCombat(true, 12f, true, false));

            Assert("241. EvaluatePersistentWallBlockEscape degrades Emergent harm at 1.4s and breaks target lock on stalled walls",
                CoverAndStancePolicy.EvaluatePersistentWallBlockEscape(false, 10f, 15f, true) == PersistentWallBlockAction.None &&
                CoverAndStancePolicy.EvaluatePersistentWallBlockEscape(true, 10f, 11.2f, true) == PersistentWallBlockAction.None &&
                CoverAndStancePolicy.EvaluatePersistentWallBlockEscape(true, 10f, 11.5f, false) == PersistentWallBlockAction.DegradeEmergentHarm &&
                CoverAndStancePolicy.EvaluatePersistentWallBlockEscape(true, 10f, 11.7f, true) == PersistentWallBlockAction.BreakTargetLock &&
                CoverAndStancePolicy.EvaluatePersistentWallBlockEscape(true, 10f, 12.9f, false) == PersistentWallBlockAction.BreakTargetLock);

            Assert("242. ShouldAbortStalledMeleeEngagement escapes height-gate stalls after 1.8s only with a loaded firearm",
                !CombatAndSupportPolicy.ShouldAbortStalledMeleeEngagement(10f, 0f, 11.5f, true) &&
                CombatAndSupportPolicy.ShouldAbortStalledMeleeEngagement(10f, 0f, 11.85f, true) &&
                !CombatAndSupportPolicy.ShouldAbortStalledMeleeEngagement(10f, 0f, 12.5f, false) &&
                !CombatAndSupportPolicy.ShouldAbortStalledMeleeEngagement(10f, 11.0f, 12.5f, true) &&
                CombatAndSupportPolicy.ShouldAbortStalledMeleeEngagement(10f, 10.5f, 12.4f, true));

            Assert("243. AT scavenge permits small SL-only squads without AT and bypasses synthetic 0.65 armor harm floor",
                !CombatAndSupportPolicy.ShouldAllowUrgentAtScavenge(false, true, true, 6, false, false, false, false, false, 0f) &&
                CombatAndSupportPolicy.ShouldAllowUrgentAtScavenge(false, true, true, 3, false, false, false, false, false, 10f) &&
                !CombatAndSupportPolicy.ShouldAllowUrgentAtScavenge(false, true, true, 2, true, false, false, false, false, 0f) &&
                !CombatAndSupportPolicy.ShouldAllowUrgentAtScavenge(false, true, false, 4, false, true, false, false, false, 0f) &&
                !CombatAndSupportPolicy.ShouldAllowUrgentAtScavenge(false, true, false, 4, false, false, false, false, false, 24f) &&
                System.Math.Abs(CombatAndSupportPolicy.ComputeScavengeExposureHarm(0f, 0.65f, true) - 0f) < 0.001f &&
                CombatAndSupportPolicy.ComputeScavengeExposureHarm(34f, 0.65f, true) > 0.45f &&
                System.Math.Abs(CombatAndSupportPolicy.ComputeScavengeExposureHarm(0f, 0.65f, false) - 0.65f) < 0.001f);

            Assert("244. ShouldPrioritizeAtLauncherEngagement commits ranged AT against armor unless pinned, bleeding, or rushed",
                VehicleAndTurretPolicy.ShouldPrioritizeAtLauncherEngagement(true, true, 60f, false, 20f, false, false, false) &&
                VehicleAndTurretPolicy.ShouldPrioritizeAtLauncherEngagement(true, false, 85f, true, 40f, false, false, false) &&
                !VehicleAndTurretPolicy.ShouldPrioritizeAtLauncherEngagement(true, true, 120f, true, 10f, false, false, false) &&
                !VehicleAndTurretPolicy.ShouldPrioritizeAtLauncherEngagement(true, true, 50f, false, 55f, false, false, false) &&
                !VehicleAndTurretPolicy.ShouldPrioritizeAtLauncherEngagement(true, true, 50f, false, 10f, false, true, false) &&
                !VehicleAndTurretPolicy.ShouldPrioritizeAtLauncherEngagement(true, true, 50f, false, 10f, false, false, true));

            Assert("245. ShouldTurretEngageAirTarget keeps low-elevation tank main guns off aircraft while preserving AA, flak, and plane gunners",
                VehicleAndTurretPolicy.ShouldTurretEngageAirTarget(true, false, false, false, 20f, 70f, false) &&
                VehicleAndTurretPolicy.ShouldTurretEngageAirTarget(false, false, true, true, 20f, 50f, true) &&
                !VehicleAndTurretPolicy.ShouldTurretEngageAirTarget(false, false, false, true, 20f, 40f, true) &&
                !VehicleAndTurretPolicy.ShouldTurretEngageAirTarget(false, true, false, true, 25f, 40f, true) &&
                VehicleAndTurretPolicy.ShouldTurretEngageAirTarget(false, true, false, false, 80f, 65f, true) &&
                !VehicleAndTurretPolicy.ShouldTurretEngageAirTarget(false, true, false, false, 50f, 65f, true));

            Assert("246. ShouldVehicleCrewTier2Bail prevents intact fighting tanks from falsely withdrawing on missing infantry AT",
                !VehicleAndTurretPolicy.ShouldVehicleCrewTier2Bail(3, true, 0.95f, 0.50f, true) &&
                VehicleAndTurretPolicy.ShouldVehicleCrewTier2Bail(3, false, 0.95f, 0.50f, true) &&
                !VehicleAndTurretPolicy.ShouldVehicleCrewTier2Bail(3, false, 0.40f, 0.50f, true) &&
                VehicleAndTurretPolicy.ShouldVehicleCrewTier2Bail(0, true, 0f, 0.50f, false));

            CommandAndHqPolicy.ComputeMinimapSquadLetterOffset(24f, 24f, out float sqLetX, out float sqLetY);
            float[] placedXs = { 100f };
            float[] placedYs = { 100f };
            float[] placedWs = { 50f };
            float shiftedY = CommandAndHqPolicy.ResolveNonOverlappingBadgeY(104f, 102f, 50f, 16.5f, 20f, 200f, placedXs, placedYs, placedWs, 1);
            Assert("247. Map label right-alignment, crowded PUSH suppression, and badge collision separation",
                sqLetX >= 20f && sqLetX <= 24f && System.Math.Abs(sqLetY) < 0.001f &&
                CommandAndHqPolicy.ShouldShowZoomedHqSquadBadge(HqMapNetRoleCode.Advance, false, 1) &&
                !CommandAndHqPolicy.ShouldShowZoomedHqSquadBadge(HqMapNetRoleCode.Advance, false, 2) &&
                CommandAndHqPolicy.ShouldShowZoomedHqSquadBadge(HqMapNetRoleCode.Advance, true, 4) &&
                CommandAndHqPolicy.ShouldShowZoomedHqSquadBadge(HqMapNetRoleCode.Flank, false, 4) &&
                CommandAndHqPolicy.ShouldShowZoomedHqSquadBadge(HqMapNetRoleCode.Withdraw, false, 4) &&
                System.Math.Abs(shiftedY - 100f) >= 18.0f);

            Assert("248. ResolveKneeMortarPredictedRange prefers clamped targetDistance over minRange fallback",
                System.Math.Abs(CombatAndSupportPolicy.ResolveKneeMortarPredictedRange(77.3f, 40f, -1f, 40f, 190f) - 77.3f) < 0.01f &&
                System.Math.Abs(CombatAndSupportPolicy.ResolveKneeMortarPredictedRange(25f, 40f, -1f, 40f, 190f) - 40f) < 0.01f &&
                System.Math.Abs(CombatAndSupportPolicy.ResolveKneeMortarPredictedRange(250f, 40f, -1f, 40f, 190f) - 190f) < 0.01f &&
                System.Math.Abs(CombatAndSupportPolicy.ResolveKneeMortarPredictedRange(-1f, 40f, 72.6f, 40f, 190f) - 72.6f) < 0.01f &&
                System.Math.Abs(CombatAndSupportPolicy.ResolveKneeMortarPredictedRange(9999f, 65f, -1f, 40f, 190f) - 65f) < 0.01f &&
                System.Math.Abs(CombatAndSupportPolicy.ResolveKneeMortarPredictedRange(-1f, -1f, -1f, 40f, 190f) - 40f) < 0.01f &&
                System.Math.Abs(CombatAndSupportPolicy.ResolveKneeMortarPredictedRange(-1f, -1f, -1f, 0f, 0f) - 20f) < 0.01f);

            Assert("249. ComputeEmplacementHazardCooldownSeconds differentiates flank, blast, and bunker suppression",
                System.Math.Abs(VehicleAndTurretPolicy.ComputeEmplacementHazardCooldownSeconds(true, false, true) - 20.0f) < 0.01f &&
                System.Math.Abs(VehicleAndTurretPolicy.ComputeEmplacementHazardCooldownSeconds(true, true, false) - 20.0f) < 0.01f &&
                System.Math.Abs(VehicleAndTurretPolicy.ComputeEmplacementHazardCooldownSeconds(false, true, true) - 6.0f) < 0.01f &&
                System.Math.Abs(VehicleAndTurretPolicy.ComputeEmplacementHazardCooldownSeconds(false, true, false) - 10.0f) < 0.01f &&
                System.Math.Abs(VehicleAndTurretPolicy.ComputeEmplacementHazardCooldownSeconds(false, false, true) - 0.0f) < 0.01f &&
                System.Math.Abs(VehicleAndTurretPolicy.ComputeEmplacementHazardCooldownSeconds(false, false, false) - 8.0f) < 0.01f);

            Assert("250. ComputeEmplacementBoardSuppressionCeiling relaxes bunker, AT-reach, and defender ceilings",
                System.Math.Abs(VehicleAndTurretPolicy.ComputeEmplacementBoardSuppressionCeiling(true, false, false) - 65.0f) < 0.01f &&
                System.Math.Abs(VehicleAndTurretPolicy.ComputeEmplacementBoardSuppressionCeiling(true, true, true) - 65.0f) < 0.01f &&
                System.Math.Abs(VehicleAndTurretPolicy.ComputeEmplacementBoardSuppressionCeiling(false, false, true) - 45.0f) < 0.01f &&
                System.Math.Abs(VehicleAndTurretPolicy.ComputeEmplacementBoardSuppressionCeiling(false, true, false) - 42.0f) < 0.01f &&
                System.Math.Abs(VehicleAndTurretPolicy.ComputeEmplacementBoardSuppressionCeiling(false, false, false) - 30.0f) < 0.01f);

            Assert("251. Concrete bunker blast retention and limited-arc static emplacement acceptance",
                VehicleAndTurretPolicy.EvaluateStaticEmplacementDismount(false, false, true, false, false, false, true, true, false, 20f, false, false, false, true, true, false) == StaticEmplacementDismountAction.Stay &&
                VehicleAndTurretPolicy.EvaluateStaticEmplacementDismount(false, false, true, false, false, true, true, true, false, 20f, false, false, false, true, true, false) == StaticEmplacementDismountAction.PermanentRelease &&
                VehicleAndTurretPolicy.EvaluateStaticEmplacementDismount(false, false, true, false, false, false, true, true, false, 20f, false, true, false, false, true, false) == StaticEmplacementDismountAction.PermanentRelease &&
                VehicleAndTurretPolicy.ShouldAcceptLimitedArcStaticEmplacement(true, 0.2f, false, false) &&
                VehicleAndTurretPolicy.ShouldAcceptLimitedArcStaticEmplacement(true, -0.25f, false, false) &&
                !VehicleAndTurretPolicy.ShouldAcceptLimitedArcStaticEmplacement(true, -0.5f, true, true) &&
                VehicleAndTurretPolicy.ShouldAcceptLimitedArcStaticEmplacement(false, -0.5f, true, false) &&
                VehicleAndTurretPolicy.ShouldAcceptLimitedArcStaticEmplacement(false, -0.5f, false, true) &&
                !VehicleAndTurretPolicy.ShouldAcceptLimitedArcStaticEmplacement(false, 0.5f, false, false));

            Assert("252. ShouldSuppressRearwardFallback gates F6 retreats toggle and amphibious beachhead invaders",
                CoverAndStancePolicy.ShouldSuppressRearwardFallback(false, false, false) &&
                CoverAndStancePolicy.ShouldSuppressRearwardFallback(false, false, true) &&
                CoverAndStancePolicy.ShouldSuppressRearwardFallback(true, true, false) &&
                !CoverAndStancePolicy.ShouldSuppressRearwardFallback(true, true, true) &&
                !CoverAndStancePolicy.ShouldSuppressRearwardFallback(true, false, false));

            CoverAndStancePolicy.ComputeAttackerCoverDirectionPenalty(false, true, false, -0.95f, 10f, out bool defRej, out float defMult, out float defAdd);
            CoverAndStancePolicy.ComputeAttackerCoverDirectionPenalty(true, true, false, -0.95f, 1.5f, out bool microRej, out float microMult, out float microAdd);
            CoverAndStancePolicy.ComputeAttackerCoverDirectionPenalty(true, true, false, 0.85f, 7f, out bool fwdRej, out float fwdMult, out float fwdAdd);
            CoverAndStancePolicy.ComputeAttackerCoverDirectionPenalty(true, true, false, 0.0f, 5f, out bool latRej, out float latMult, out float latAdd);
            CoverAndStancePolicy.ComputeAttackerCoverDirectionPenalty(true, true, true, -0.80f, 6f, out bool beachUrgRej, out float beachUrgMult, out float beachUrgAdd);
            CoverAndStancePolicy.ComputeAttackerCoverDirectionPenalty(true, false, false, -0.80f, 8f, out bool inlDeepRej, out float inlDeepMult, out float inlDeepAdd);
            CoverAndStancePolicy.ComputeAttackerCoverDirectionPenalty(true, false, true, -0.80f, 3.5f, out bool inlUrgRej, out float inlUrgMult, out float inlUrgAdd);
            Assert("253. ComputeAttackerCoverDirectionPenalty rewards forward/lateral cover and rejects beachhead backtracking",
                !defRej && System.Math.Abs(defMult - 1.0f) < 0.001f && System.Math.Abs(defAdd) < 0.001f &&
                !microRej && System.Math.Abs(microMult - 1.0f) < 0.001f && System.Math.Abs(microAdd) < 0.001f &&
                !fwdRej && fwdMult < 0.6f && System.Math.Abs(fwdAdd) < 0.001f &&
                !latRej && latMult < 1.0f && System.Math.Abs(latAdd) < 0.001f &&
                beachUrgRej &&
                inlDeepRej &&
                !inlUrgRej && inlUrgMult > 2.0f && inlUrgAdd > 0f);

            bool visCantFire = CoverAndStancePolicy.EvaluateVisibleTargetStationaryState(true, false, false, false, true, false, 1.0f, out bool defCantFire);
            bool visFarDefer = CoverAndStancePolicy.EvaluateVisibleTargetStationaryState(true, true, false, false, true, true, 2.0f, out bool defFar2s);
            bool visFarExpired = CoverAndStancePolicy.EvaluateVisibleTargetStationaryState(true, true, false, false, true, true, 5.1f, out bool defFar5s);
            bool visFarNoPath = CoverAndStancePolicy.EvaluateVisibleTargetStationaryState(true, true, false, false, true, false, 2.0f, out bool defFarNoPath);
            bool visCommit = CoverAndStancePolicy.EvaluateVisibleTargetStationaryState(true, false, true, false, true, false, 9.0f, out bool defCommit);
            bool visNearFire = CoverAndStancePolicy.EvaluateVisibleTargetStationaryState(true, true, false, false, false, false, 9.0f, out bool defNearFire);
            Assert("254. EvaluateVisibleTargetStationaryState prevents 193m non-firing zombie freeze and lets 5s far-firing window expire without anchor reset",
                !visCantFire && !defCantFire &&
                !visFarDefer && defFar2s &&
                !visFarExpired && !defFar5s &&
                !visFarNoPath && !defFarNoPath &&
                visCommit && !defCommit &&
                visNearFire && !defNearFire);

            Assert("255. EvaluateZombieStallRecovery immediately clears stale destination on >=15s no-path stall while preserving RepathCurrentDest for <15s or no-dest",
                CombatAndSupportPolicy.EvaluateZombieStallRecovery(false, false, false, 0, true, 15.5f) == ZombieRecoveryAction.ClearTargetAndRepathTask &&
                CombatAndSupportPolicy.EvaluateZombieStallRecovery(false, false, false, 0, true, 10.0f) == ZombieRecoveryAction.RepathCurrentDest &&
                CombatAndSupportPolicy.EvaluateZombieStallRecovery(false, false, false, 0, false, 18.0f) == ZombieRecoveryAction.RepathCurrentDest &&
                CombatAndSupportPolicy.EvaluateZombieStallRecovery(false, true, false, 0, true, 18.0f) == ZombieRecoveryAction.None);

            bool rearAmphib = CoverAndStancePolicy.IsCommittedCoverRearwardForAttacker(true, true, -0.85f, 12.4f);
            bool fwdAmphib = CoverAndStancePolicy.IsCommittedCoverRearwardForAttacker(true, true, 0.70f, 12.4f);
            bool rearDef = CoverAndStancePolicy.IsCommittedCoverRearwardForAttacker(false, true, -0.85f, 12.4f);
            Assert("256. IsCommittedCoverRearwardForAttacker & HasCommittedOrSettledCoverDestination drop stale rearward attacker cover while keeping forward/defender/settled cover",
                rearAmphib && !fwdAmphib && !rearDef &&
                !CoverAndStancePolicy.HasCommittedOrSettledCoverDestination(false, false, true, true, 12.4f * 12.4f, true, isRearwardAttackerCover: rearAmphib) &&
                CoverAndStancePolicy.HasCommittedOrSettledCoverDestination(false, false, true, true, 12.4f * 12.4f, true, isRearwardAttackerCover: fwdAmphib) &&
                CoverAndStancePolicy.HasCommittedOrSettledCoverDestination(false, false, true, true, 12.4f * 12.4f, true, isRearwardAttackerCover: rearDef) &&
                CoverAndStancePolicy.HasCommittedOrSettledCoverDestination(true, false, true, true, 12.4f * 12.4f, true, isRearwardAttackerCover: rearAmphib));

            int gerSsTankHint = VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint("ger_ss_tankCrew_1945_spr");
            int rusTankHint = VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint("rus_tankCrew_1945_win");
            int gerAirHint = VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint("ger_airplaneCrew");
            int rusAirHint = VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint("rus_airplaneCrew_1945");
            int gerLuftwHint = VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint("ger_luftw_crew_win");
            int rusArtyHint = VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint("rus_artilleryCrew_1945_win");
            int gerMortarHint = VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint("ger_mortarCrew");
            int japMgHint = VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint("jap_MGCrew");
            Assert("257. ClassifySquadCodeCrewHint & EvaluateSquadVehicleCrewClassification handle camelCase ER2 tank/air crew codes",
                gerSsTankHint == 1 &&
                rusTankHint == 1 &&
                VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint("ger_spgCrew") == 1 &&
                VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint("hun_spg_tankcrew_1945") == 1 &&
                VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint("mgl_cav_tankcrew_1939") == 1 &&
                VehicleCrewSeatPolicy.ClassifySquadCodeCrewHint("jap_tankCrew_snlf") == 1 &&
                gerAirHint == 2 && rusAirHint == 2 && gerLuftwHint == 2 &&
                rusArtyHint == -1 && gerMortarHint == -1 && japMgHint == -1 &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(gerSsTankHint, true, false, 5, false, false, false, false, false, false, true) == SquadCrewClassification.GroundVehicleCrew &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(rusTankHint, true, false, 6, false, false, false, false, false, false, true) == SquadCrewClassification.GroundVehicleCrew &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(gerAirHint, true, false, 2, false, false, false, false, false, false, true) == SquadCrewClassification.AirCrew &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(rusAirHint, true, false, 4, false, false, false, false, false, false, true) == SquadCrewClassification.AirCrew &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(gerLuftwHint, true, false, 3, false, false, false, false, false, false, true) == SquadCrewClassification.AirCrew &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(rusArtyHint, false, false, 4, false, false, false, false, false, false, true) == SquadCrewClassification.Infantry &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(gerMortarHint, false, false, 3, false, false, false, false, false, false, true) == SquadCrewClassification.Infantry &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(japMgHint, false, false, 3, false, false, false, false, false, false, true) == SquadCrewClassification.Infantry);

            Assert("258. ShouldReleaseBlindArmorStandoff releases blind or timed-out attacking armor while preserving artillery and active overwatch",
                VehicleAndTurretPolicy.ShouldReleaseBlindArmorStandoff(false, false, true, false, true, 100f, 0f, 105f) &&
                VehicleAndTurretPolicy.ShouldReleaseBlindArmorStandoff(false, false, true, true, true, 100f, 0f, 116.5f) &&
                !VehicleAndTurretPolicy.ShouldReleaseBlindArmorStandoff(false, false, true, true, true, 100f, 105f, 110f) &&
                !VehicleAndTurretPolicy.ShouldReleaseBlindArmorStandoff(true, false, false, false, true, 100f, 0f, 150f) &&
                !VehicleAndTurretPolicy.ShouldReleaseBlindArmorStandoff(false, true, true, true, true, 100f, 0f, 150f));

            Assert("259. Explicit tank_crew tolerates onboard MG/radio specialist flags and Easy Red 2 folder path never triggers AmphibiousBeachhead",
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(1, false, false, 5, true, false, false, true, false, false, true) == SquadCrewClassification.GroundVehicleCrew &&
                VehicleCrewSeatPolicy.EvaluateSquadVehicleCrewClassification(0, false, false, 5, true, false, false, true, false, false, true) == SquadCrewClassification.Infantry &&
                CommandAndHqPolicy.ResolveBattleAtmosphere("balaton", "the vienna offensive easy red 2 me_balaton_102r1k64", "Ussr_allies", "Germany_axis", "", "", 1945, false, false, false, false, false) == BattleAtmosphereArchetype.None &&
                CommandAndHqPolicy.ResolveBattleAtmosphere("balaton", "operation spring awakening", "Germany_axis", "Ussr_allies", "", "", 1945, false, false, false, false, false) == BattleAtmosphereArchetype.BlitzkriegSchwerpunkt &&
                CommandAndHqPolicy.ResolveBattleAtmosphere("kwajalein", "hitting red 1", "UnitedStates_allies", "Japan_axis", "", "", 1944, false, true, false, true, false) == BattleAtmosphereArchetype.AmphibiousBeachhead);

            Assert("260. Retired/disabled Classic Op MissionTasks are rejected in CanStillAttract and LeaderRoutine while active tasks and retreats stay valid",
                !CommandAndHqPolicy.ShouldKeepClassicOpConquerTaskInLeaderRoutine(false, true, true, 1.0f, true, false, isTaskEnabled: false, isTaskInActivePhase: true) &&
                !CommandAndHqPolicy.ShouldKeepClassicOpConquerTaskInLeaderRoutine(false, true, true, 1.0f, true, false, isTaskEnabled: true, isTaskInActivePhase: false) &&
                CommandAndHqPolicy.ShouldKeepClassicOpConquerTaskInLeaderRoutine(false, true, true, 1.0f, true, false, isTaskEnabled: true, isTaskInActivePhase: true) &&
                CommandAndHqPolicy.ShouldRejectRetiredMissionTaskInCanStillAttract(true, false, false, false, false) &&
                CommandAndHqPolicy.ShouldRejectRetiredMissionTaskInCanStillAttract(true, true, true, true, false) &&
                !CommandAndHqPolicy.ShouldRejectRetiredMissionTaskInCanStillAttract(true, true, true, true, true) &&
                !CommandAndHqPolicy.ShouldRejectRetiredMissionTaskInCanStillAttract(true, true, true, false, false) &&
                !CommandAndHqPolicy.ShouldRejectRetiredMissionTaskInCanStillAttract(false, false, false, false, false));

            Assert("261. ShouldAllowRelayCohesionLeash blocks connected squads and backward rear relays for both attackers and defenders",
                !CommandAndHqPolicy.ShouldAllowRelayCohesionLeash(true, false, false, true, 100f * 100f, 90f * 90f, 95f, 80f) &&
                !CommandAndHqPolicy.ShouldAllowRelayCohesionLeash(false, false, false, true, 100f * 100f, 130f * 130f, 95f, 80f) &&
                CommandAndHqPolicy.ShouldAllowRelayCohesionLeash(false, false, false, true, 150f * 150f, 90f * 90f, 95f, 80f) &&
                !CommandAndHqPolicy.ShouldAllowRelayCohesionLeash(true, true, false, true, 50f * 50f, 90f * 90f, 95f, 80f) &&
                !CommandAndHqPolicy.ShouldAllowRelayCohesionLeash(false, true, false, true, 50f * 50f, 90f * 90f, 95f, 80f) &&
                CommandAndHqPolicy.ShouldAllowRelayCohesionLeash(false, true, false, true, 150f * 150f, 90f * 90f, 95f, 80f) &&
                !CommandAndHqPolicy.ShouldAllowRelayCohesionLeash(false, true, false, true, 50f * 50f, 90f * 90f, 60f, 80f));

            Assert("262. EvaluateCutoffAttackerFailsafe orders LinkUp > MarchToGunfire > AdvanceToObjective and guards ineligible states",
                CommandAndHqPolicy.EvaluateCutoffAttackerFailsafe(false, false, false, false, false, false, true, 120f, true, 90f, true, 180f) == CommandAndHqPolicy.CutoffAttackerAction.LinkUpForwardFriendly &&
                CommandAndHqPolicy.EvaluateCutoffAttackerFailsafe(false, false, false, false, false, false, true, 120f, false, 0f, true, 180f) == CommandAndHqPolicy.CutoffAttackerAction.MarchToGunfire &&
                CommandAndHqPolicy.EvaluateCutoffAttackerFailsafe(false, false, false, false, false, false, true, 120f, false, 0f, false, 0f) == CommandAndHqPolicy.CutoffAttackerAction.AdvanceToObjective &&
                CommandAndHqPolicy.EvaluateCutoffAttackerFailsafe(true, false, false, false, false, false, true, 120f, true, 90f, true, 180f) == CommandAndHqPolicy.CutoffAttackerAction.None &&
                CommandAndHqPolicy.EvaluateCutoffAttackerFailsafe(false, true, false, false, false, false, true, 120f, true, 90f, true, 180f) == CommandAndHqPolicy.CutoffAttackerAction.None &&
                CommandAndHqPolicy.EvaluateCutoffAttackerFailsafe(false, false, true, false, false, false, true, 120f, true, 90f, true, 180f) == CommandAndHqPolicy.CutoffAttackerAction.None &&
                CommandAndHqPolicy.EvaluateCutoffAttackerFailsafe(false, false, false, true, false, false, true, 120f, true, 90f, true, 180f) == CommandAndHqPolicy.CutoffAttackerAction.None &&
                CommandAndHqPolicy.EvaluateCutoffAttackerFailsafe(false, false, false, false, true, false, true, 120f, true, 90f, true, 180f) == CommandAndHqPolicy.CutoffAttackerAction.None &&
                CommandAndHqPolicy.EvaluateCutoffAttackerFailsafe(false, false, false, false, false, false, true, 25f, true, 90f, true, 180f) == CommandAndHqPolicy.CutoffAttackerAction.None);

            Assert("263. ShouldHideVanillaMiniMapOrderIcon hides only radio-linked non-SL local player squad icons",
                CommandAndHqPolicy.ShouldHideVanillaMiniMapOrderIcon(true, true, true, true, false, PlayerHqMapLinkMode.Linked) &&
                CommandAndHqPolicy.ShouldHideVanillaMiniMapOrderIcon(true, true, true, true, false, PlayerHqMapLinkMode.Relayed) &&
                !CommandAndHqPolicy.ShouldHideVanillaMiniMapOrderIcon(true, true, true, true, false, PlayerHqMapLinkMode.NoSignal) &&
                !CommandAndHqPolicy.ShouldHideVanillaMiniMapOrderIcon(true, true, true, true, true, PlayerHqMapLinkMode.Linked) &&
                !CommandAndHqPolicy.ShouldHideVanillaMiniMapOrderIcon(true, true, false, true, false, PlayerHqMapLinkMode.Linked) &&
                !CommandAndHqPolicy.ShouldHideVanillaMiniMapOrderIcon(true, true, true, false, false, PlayerHqMapLinkMode.Linked));

            string minLineOk = CommandAndHqPolicy.FormatMinimalPlayerSquadOrderLine("Able", HqMapNetRoleCode.Flank, "Objective B", true);
            string minLineFallback = CommandAndHqPolicy.FormatMinimalPlayerSquadOrderLine("Able", HqMapNetRoleCode.Advance, "", false);
            Assert("264. FormatMinimalPlayerSquadOrderLine formats active role/target and awaiting fallback",
                minLineOk == "YOUR SQUAD (Able): FLANK -> Objective B" &&
                minLineFallback == "YOUR SQUAD (Able): Awaiting HQ Task",
                $"ok='{minLineOk}' fb='{minLineFallback}'");

            Assert("265. ShouldAllowAiCovertHoldFire blocks cut-off link-up marches, gates daylight attackers to <=65m, and scopes doctrine ambush to defenders",
                !CommandAndHqPolicy.ShouldAllowAiCovertHoldFire(false, false, true, true, true, true, true, 50f) &&
                !CommandAndHqPolicy.ShouldAllowAiCovertHoldFire(false, false, false, false, false, true, true, 50f) &&
                CommandAndHqPolicy.ShouldAllowAiCovertHoldFire(false, true, false, false, false, true, false, 120f) &&
                !CommandAndHqPolicy.ShouldAllowAiCovertHoldFire(true, true, false, false, false, true, false, 120f) &&
                CommandAndHqPolicy.ShouldAllowAiCovertHoldFire(false, false, false, true, false, false, false, 60f) &&
                !CommandAndHqPolicy.ShouldAllowAiCovertHoldFire(false, false, false, true, false, false, false, 70f) &&
                CommandAndHqPolicy.ShouldAllowAiCovertHoldFire(false, false, false, true, false, false, true, 110f) &&
                CommandAndHqPolicy.ShouldAllowAiCovertHoldFire(true, false, false, false, true, false, false, 65f) &&
                !CommandAndHqPolicy.ShouldAllowAiCovertHoldFire(true, false, false, false, true, false, false, 80f) &&
                CommandAndHqPolicy.ShouldAllowAiCovertHoldFire(true, false, false, false, true, false, true, 120f));

            Assert("266. ShouldReleaseCoverForHumanFollowLeader pulls followers >22m unless AFK, bleeding, reloading, or pinned",
                CoverAndStancePolicy.ShouldReleaseCoverForHumanFollowLeader(true, false, 23f * 23f, false, false, 15f) &&
                !CoverAndStancePolicy.ShouldReleaseCoverForHumanFollowLeader(true, false, 22f * 22f, false, false, 15f) &&
                !CoverAndStancePolicy.ShouldReleaseCoverForHumanFollowLeader(false, false, 40f * 40f, false, false, 0f) &&
                !CoverAndStancePolicy.ShouldReleaseCoverForHumanFollowLeader(true, true, 40f * 40f, false, false, 0f) &&
                !CoverAndStancePolicy.ShouldReleaseCoverForHumanFollowLeader(true, false, 40f * 40f, true, false, 0f) &&
                !CoverAndStancePolicy.ShouldReleaseCoverForHumanFollowLeader(true, false, 40f * 40f, false, true, 0f) &&
                !CoverAndStancePolicy.ShouldReleaseCoverForHumanFollowLeader(true, false, 40f * 40f, false, false, 42f));

            {
                bool duck46 = VehicleAndTurretPolicy.EvaluateOpenMountGunnerDuckPose(
                    true, false, true, false, 46f, false, 10f, 0f, 0.5f, out bool wantStand46, out _);
                bool noDuck45 = !VehicleAndTurretPolicy.EvaluateOpenMountGunnerDuckPose(
                    true, false, true, false, 45f, false, 10f, 0f, 0.5f, out _, out _);
                bool duck36UnderFire = VehicleAndTurretPolicy.EvaluateOpenMountGunnerDuckPose(
                    true, false, true, false, 36f, true, 10f, 0f, 0.5f, out bool wantStand36, out _);
                bool noDuck35UnderFire = !VehicleAndTurretPolicy.EvaluateOpenMountGunnerDuckPose(
                    true, false, true, false, 35f, true, 10f, 0f, 0.5f, out _, out _);

                bool hesStart = VehicleAndTurretPolicy.EvaluateExposedVehicleGunnerSuppressionHesitation(
                    true, true, false, false, 46f, false, 10f, 0f, 0f, 0.5f,
                    out bool pStart, out float holdEnd, out float nextOk);
                bool hesHold = !VehicleAndTurretPolicy.EvaluateExposedVehicleGunnerSuppressionHesitation(
                    true, true, false, false, 10f, false, holdEnd - 0.1f, holdEnd, nextOk, 0.5f,
                    out bool pHold, out _, out _);
                bool hesCooldown = !VehicleAndTurretPolicy.EvaluateExposedVehicleGunnerSuppressionHesitation(
                    true, true, false, false, 60f, true, nextOk - 0.5f, holdEnd, nextOk, 0.5f,
                    out bool pCooldown, out _, out _);
                bool hesUnderFire32 = VehicleAndTurretPolicy.EvaluateExposedVehicleGunnerSuppressionHesitation(
                    true, true, false, false, 32f, true, nextOk + 0.1f, holdEnd, nextOk, 0.0f,
                    out bool pUf32, out float ufHold, out float ufNext);
                bool exclStatic = !VehicleAndTurretPolicy.EvaluateExposedVehicleGunnerSuppressionHesitation(
                    false, true, false, false, 80f, true, 50f, 0f, 0f, 0.5f, out bool pStatic, out _, out _);
                bool exclEnclosed = !VehicleAndTurretPolicy.EvaluateExposedVehicleGunnerSuppressionHesitation(
                    true, true, true, false, 80f, true, 50f, 0f, 0f, 0.5f, out bool pEnc, out _, out _);
                bool exclCrouched = !VehicleAndTurretPolicy.EvaluateExposedVehicleGunnerSuppressionHesitation(
                    true, true, false, true, 80f, true, 50f, 0f, 0f, 0.5f, out bool pCr, out _, out _);

                Assert("267. VehicleAndTurretPolicy lowers open-mount ducking to 46/36 and pauses exposed mobile gunners only",
                    duck46 && !wantStand46 && noDuck45 && duck36UnderFire && !wantStand36 && noDuck35UnderFire &&
                    hesStart && pStart && holdEnd >= 10.40f && holdEnd <= 10.90f && nextOk >= holdEnd + 3.0f && nextOk <= holdEnd + 4.5f &&
                    hesHold && pHold &&
                    hesCooldown && !pCooldown &&
                    hesUnderFire32 && pUf32 && ufHold >= nextOk + 0.49f && ufNext >= ufHold + 2.99f &&
                    exclStatic && !pStatic && exclEnclosed && !pEnc && exclCrouched && !pCr);
            }

            Assert("268. ShouldReleaseDefenderCoverLockToContest keeps beach overlooks anchored while releasing inland fortified defenders under fire",
                !CoverAndStancePolicy.ShouldReleaseDefenderCoverLockToContest(true, true, false, true, true, false, false, true, true, true) &&
                CoverAndStancePolicy.ShouldReleaseDefenderCoverLockToContest(true, true, false, true, true, false, false, false, true, true) &&
                !CoverAndStancePolicy.ShouldReleaseDefenderCoverLockToContest(true, true, false, true, true, false, true, false, true, true));

            Assert("269. ShouldReleaseBlindArmorStandoff releases defending tanks blind >=22s only when objective is contested",
                !VehicleAndTurretPolicy.ShouldReleaseBlindArmorStandoff(false, true, true, true, true, 100f, 0f, 150f, false) &&
                !VehicleAndTurretPolicy.ShouldReleaseBlindArmorStandoff(false, true, true, true, true, 100f, 0f, 121.5f, true) &&
                VehicleAndTurretPolicy.ShouldReleaseBlindArmorStandoff(false, true, true, true, true, 100f, 0f, 122.5f, true) &&
                !VehicleAndTurretPolicy.ShouldReleaseBlindArmorStandoff(false, true, true, true, true, 100f, 110f, 125f, true));

            Assert("270. ShouldDefendingSquadShiftFromShelling holds open-trench defenders on actively contested objectives",
                CombatAndSupportPolicy.ShouldDefendingSquadShiftFromShelling(true, false, 2, true, false) &&
                !CombatAndSupportPolicy.ShouldDefendingSquadShiftFromShelling(true, false, 3, true, true) &&
                !CombatAndSupportPolicy.ShouldDefendingSquadShiftFromShelling(true, true, 3, true, false));

            Assert("271. ShouldReleaseAiCovertHoldFire cancels daylight attackers at <=95m visual threat while preserving night/defender stealth",
                CommandAndHqPolicy.ShouldReleaseAiCovertHoldFire(false, false, 0f, false, 95f, 120f, false, false, 0f, false, true) &&
                !CommandAndHqPolicy.ShouldReleaseAiCovertHoldFire(false, false, 0f, false, 105f, 120f, false, false, 0f, false, true) &&
                !CommandAndHqPolicy.ShouldReleaseAiCovertHoldFire(false, false, 0f, false, 60f, 120f, false, false, 0f, true, true) &&
                CommandAndHqPolicy.ShouldReleaseAiCovertHoldFire(false, false, 0f, false, 36f, 120f, false, false, 0f, true, true) &&
                !CommandAndHqPolicy.ShouldReleaseAiCovertHoldFire(false, false, 0f, false, 60f, 120f, false, true, 0.1f, false, true) &&
                CommandAndHqPolicy.ShouldReleaseAiCovertHoldFire(false, false, 0f, false, 60f, 120f, false, true, 0.35f, false, true) &&
                CommandAndHqPolicy.ShouldReleaseAiCovertHoldFire(true, false, 0f, false, 150f, 150f, false, true, 0f, true, false) &&
                CommandAndHqPolicy.ShouldReleaseAiCovertHoldFire(false, false, 8f, false, 150f, 150f, false, true, 0f, true, false) &&
                CommandAndHqPolicy.ShouldReleaseAiCovertHoldFire(false, false, 0f, true, 150f, 150f, false, true, 0f, true, false) &&
                CommandAndHqPolicy.ShouldReleaseAiCovertHoldFire(false, true, 0f, false, 150f, 150f, false, true, 0f, true, false) &&
                CommandAndHqPolicy.ShouldReleaseAiCovertHoldFire(false, false, 0f, false, 150f, 150f, true, true, 0f, true, false));

            Assert("272. EvaluatePostRepairReboardAction boards immediately near hull OBB, moves if far, and releases if retreated/full",
                VehicleAndTurretPolicy.EvaluatePostRepairReboardAction(true, false, true) == PostRepairReboardAction.BoardImmediately &&
                VehicleAndTurretPolicy.EvaluatePostRepairReboardAction(true, false, false) == PostRepairReboardAction.MoveToReboard &&
                VehicleAndTurretPolicy.EvaluatePostRepairReboardAction(false, false, true) == PostRepairReboardAction.Release &&
                VehicleAndTurretPolicy.EvaluatePostRepairReboardAction(true, true, true) == PostRepairReboardAction.Release);

            Assert("273. ShouldBlockVehicleBoardOnHazardCooldown exempts vehicle crew on non-retreated movable vehicles and explicit orders",
                VehicleAndTurretPolicy.ShouldBlockVehicleBoardOnHazardCooldown(false, false, true, true, false) &&
                VehicleAndTurretPolicy.ShouldBlockVehicleBoardOnHazardCooldown(false, true, false, true, false) &&
                VehicleAndTurretPolicy.ShouldBlockVehicleBoardOnHazardCooldown(false, true, true, true, true) &&
                !VehicleAndTurretPolicy.ShouldBlockVehicleBoardOnHazardCooldown(false, true, true, true, false) &&
                !VehicleAndTurretPolicy.ShouldBlockVehicleBoardOnHazardCooldown(true, false, true, true, false) &&
                !VehicleAndTurretPolicy.ShouldBlockVehicleBoardOnHazardCooldown(false, false, true, false, false));

            Assert("274. ShouldCrewRemountDamagedVehicle keeps crews remounting minor damage or armed hulls after spending last toolbox",
                VehicleAndTurretPolicy.ShouldCrewRemountDamagedVehicle(true, false, false, false, false) &&
                VehicleAndTurretPolicy.ShouldCrewRemountDamagedVehicle(true, false, false, true, true) &&
                !VehicleAndTurretPolicy.ShouldCrewRemountDamagedVehicle(true, false, false, true, false) &&
                !VehicleAndTurretPolicy.ShouldCrewRemountDamagedVehicle(true, true, true, false, true) &&
                VehicleAndTurretPolicy.ShouldCrewRemountDamagedVehicle(false, false, false, true, false) &&
                VehicleAndTurretPolicy.ShouldCrewRemountDamagedVehicle(true, true, false, true, false));

            Assert("275. ShouldSuppressCrewPrimaryScavengeForOperableVehicle blocks rifle scrambling while operable squad tank is present",
                VehicleCrewSeatPolicy.ShouldSuppressCrewPrimaryScavengeForOperableVehicle(true, false) &&
                !VehicleCrewSeatPolicy.ShouldSuppressCrewPrimaryScavengeForOperableVehicle(true, true) &&
                !VehicleCrewSeatPolicy.ShouldSuppressCrewPrimaryScavengeForOperableVehicle(false, false));

            Assert("276. ShouldReleasePlayerFlankWaypointRallyHold releases for non-player, dead player, arrived/distant player, past-waypoint push, and cap",
                CoverAndStancePolicy.ShouldReleasePlayerFlankWaypointRallyHold(false, true, 30f, 90f, 80f, 2f, 9f) &&
                CoverAndStancePolicy.ShouldReleasePlayerFlankWaypointRallyHold(true, false, 30f, 90f, 80f, 2f, 9f) &&
                CoverAndStancePolicy.ShouldReleasePlayerFlankWaypointRallyHold(true, true, 18f, 90f, 80f, 2f, 9f) &&
                CoverAndStancePolicy.ShouldReleasePlayerFlankWaypointRallyHold(true, true, 65f, 90f, 80f, 2f, 9f) &&
                CoverAndStancePolicy.ShouldReleasePlayerFlankWaypointRallyHold(true, true, 30f, 70f, 80f, 2f, 9f) &&
                CoverAndStancePolicy.ShouldReleasePlayerFlankWaypointRallyHold(true, true, 30f, 90f, 80f, 9f, 9f) &&
                !CoverAndStancePolicy.ShouldReleasePlayerFlankWaypointRallyHold(true, true, 30f, 90f, 80f, 5f, 9f));

            Assert("277. ShouldStallFlankWaypointEnRouteForCombat stalls for bleeding, high suppression, close enemy, or short <4.5s bound only",
                CoverAndStancePolicy.ShouldStallFlankWaypointEnRouteForCombat(true, 0f, 100f, 6f) &&
                CoverAndStancePolicy.ShouldStallFlankWaypointEnRouteForCombat(false, 25f, 100f, 6f) &&
                CoverAndStancePolicy.ShouldStallFlankWaypointEnRouteForCombat(false, 0f, 34f, 6f) &&
                CoverAndStancePolicy.ShouldStallFlankWaypointEnRouteForCombat(false, 0f, 100f, 4.0f) &&
                !CoverAndStancePolicy.ShouldStallFlankWaypointEnRouteForCombat(false, 20f, 50f, 4.6f));

            Assert("278. IsDistinctFlankWaypointPosition distinguishes waypoints >= minDeltaMeters horizontally",
                CoverAndStancePolicy.IsDistinctFlankWaypointPosition(0f, 0f, 8f, 0f, 8f) &&
                CoverAndStancePolicy.IsDistinctFlankWaypointPosition(10f, 10f, 16f, 16f, 8f) &&
                !CoverAndStancePolicy.IsDistinctFlankWaypointPosition(0f, 0f, 5f, 5f, 8f));

            var wpSquads = new[]
            {
                new HqMapNetSquadEntry { Callsign = "A", Role = HqMapNetRoleCode.Flank, X = 10f, Z = 10f, TargetX = 200f, TargetZ = 200f, HasWaypoint = true, WaypointX = 100f, WaypointZ = 20f },
                new HqMapNetSquadEntry { Callsign = "B", Role = HqMapNetRoleCode.Flank, X = 20f, Z = 10f, TargetX = 210f, TargetZ = 200f, HasWaypoint = true, WaypointX = 110f, WaypointZ = 30f },
                new HqMapNetSquadEntry { Callsign = "C", Role = HqMapNetRoleCode.Flank, X = 15f, Z = 10f, TargetX = 205f, TargetZ = 200f, HasWaypoint = false, WaypointX = 0f, WaypointZ = 0f },
                new HqMapNetSquadEntry { Callsign = "D", Role = HqMapNetRoleCode.Flank, X = 15f, Z = 10f, TargetX = 205f, TargetZ = 200f, HasWaypoint = true, WaypointX = 100f, WaypointZ = 180f }
            };
            var wpClusters = new HqMacroCluster[8];
            int wpClusterCount = CommandAndHqPolicy.BuildMacroCommanderClusters(wpSquads, wpSquads.Length, wpClusters);
            Assert("279. BuildMacroCommanderClusters averages matching waypoints and never merges waypoint vs non-waypoint or divergent waypoints",
                wpClusterCount == 3 &&
                wpClusters[0].HasWaypoint && wpClusters[0].MemberCount == 2 &&
                Math.Abs(wpClusters[0].AvgWaypointX - 105f) < 0.01f &&
                Math.Abs(wpClusters[0].AvgWaypointZ - 25f) < 0.01f &&
                !wpClusters[1].HasWaypoint && wpClusters[1].MemberCount == 1 &&
                wpClusters[2].HasWaypoint && wpClusters[2].MemberCount == 1 &&
                Math.Abs(wpClusters[2].AvgWaypointZ - 180f) < 0.01f);

            Assert("280. ShouldSkipVanillaVehicleMoveDestinationUpdate suppresses only locally owned AI on enabled task with repair/support/matching standoff",
                VehicleAndTurretPolicy.ShouldSkipVanillaVehicleMoveDestinationUpdate(true, false, true, true, true, false, false, false, false) &&
                VehicleAndTurretPolicy.ShouldSkipVanillaVehicleMoveDestinationUpdate(true, false, true, true, false, true, false, false, false) &&
                VehicleAndTurretPolicy.ShouldSkipVanillaVehicleMoveDestinationUpdate(true, false, true, true, false, false, true, true, true) &&
                !VehicleAndTurretPolicy.ShouldSkipVanillaVehicleMoveDestinationUpdate(false, false, true, true, true, false, false, false, false) &&
                !VehicleAndTurretPolicy.ShouldSkipVanillaVehicleMoveDestinationUpdate(true, true, true, true, true, false, false, false, false) &&
                !VehicleAndTurretPolicy.ShouldSkipVanillaVehicleMoveDestinationUpdate(true, false, false, false, true, false, false, false, false) &&
                !VehicleAndTurretPolicy.ShouldSkipVanillaVehicleMoveDestinationUpdate(true, false, true, false, true, false, true, true, true) &&
                !VehicleAndTurretPolicy.ShouldSkipVanillaVehicleMoveDestinationUpdate(true, false, true, true, false, false, true, false, true) &&
                !VehicleAndTurretPolicy.ShouldSkipVanillaVehicleMoveDestinationUpdate(true, false, true, true, false, false, true, true, false) &&
                !VehicleAndTurretPolicy.ShouldSkipVanillaVehicleMoveDestinationUpdate(true, false, true, true, false, false, false, false, false));

            Assert("281. EvaluateAttackingArmorStandoffTransition holds unsupported attacking tank within 185m and passes through deep-spawn >185m",
                VehicleAndTurretPolicy.EvaluateAttackingArmorStandoffTransition(
                    isIndirectArty: false, isDefendingObj: false, isDespOvertime: false,
                    hasEnemyNearCap: true, hasApproachingFriendlyInfantry: true,
                    friendlyInfantryNearObj: 0, friendlyInfantryNearTank: 1,
                    attackerCapProgress: 0f, vehDistToObj: 120f, minStandoff: 55f,
                    standoffActive: false, closeSupportCommittedSameTask: false, closeSupportCommitWindowActive: false,
                    anyCandidateHasClearLos: true, blindTimeoutReached: false, now: 100f, lastEngagedTargetSeenTime: 0f) == AttackingArmorStandoffDecision.HoldStandoff &&
                VehicleAndTurretPolicy.EvaluateAttackingArmorStandoffTransition(
                    isIndirectArty: false, isDefendingObj: false, isDespOvertime: false,
                    hasEnemyNearCap: true, hasApproachingFriendlyInfantry: true,
                    friendlyInfantryNearObj: 0, friendlyInfantryNearTank: 0,
                    attackerCapProgress: 0f, vehDistToObj: 210f, minStandoff: 55f,
                    standoffActive: false, closeSupportCommittedSameTask: false, closeSupportCommitWindowActive: false,
                    anyCandidateHasClearLos: true, blindTimeoutReached: false, now: 100f, lastEngagedTargetSeenTime: 0f) == AttackingArmorStandoffDecision.StayReleased);

            Assert("282. EvaluateAttackingArmorStandoffTransition honors 6s firing grace then releases when infantry push cap",
                VehicleAndTurretPolicy.EvaluateAttackingArmorStandoffTransition(
                    isIndirectArty: false, isDefendingObj: false, isDespOvertime: false,
                    hasEnemyNearCap: true, hasApproachingFriendlyInfantry: true,
                    friendlyInfantryNearObj: 4, friendlyInfantryNearTank: 0,
                    attackerCapProgress: 0.10f, vehDistToObj: 90f, minStandoff: 55f,
                    standoffActive: true, closeSupportCommittedSameTask: false, closeSupportCommitWindowActive: false,
                    anyCandidateHasClearLos: true, blindTimeoutReached: false, now: 105f, lastEngagedTargetSeenTime: 101f) == AttackingArmorStandoffDecision.HoldStandoff &&
                VehicleAndTurretPolicy.EvaluateAttackingArmorStandoffTransition(
                    isIndirectArty: false, isDefendingObj: false, isDespOvertime: false,
                    hasEnemyNearCap: true, hasApproachingFriendlyInfantry: true,
                    friendlyInfantryNearObj: 4, friendlyInfantryNearTank: 0,
                    attackerCapProgress: 0.10f, vehDistToObj: 90f, minStandoff: 55f,
                    standoffActive: true, closeSupportCommittedSameTask: false, closeSupportCommitWindowActive: false,
                    anyCandidateHasClearLos: true, blindTimeoutReached: false, now: 108f, lastEngagedTargetSeenTime: 101f) == AttackingArmorStandoffDecision.ReleaseToCloseSupport);

            Assert("283. EvaluateAttackingArmorStandoffTransition enforces one-way 4->3 close-support hysteresis and resets on new task",
                VehicleAndTurretPolicy.EvaluateAttackingArmorStandoffTransition(
                    isIndirectArty: false, isDefendingObj: false, isDespOvertime: false,
                    hasEnemyNearCap: true, hasApproachingFriendlyInfantry: true,
                    friendlyInfantryNearObj: 3, friendlyInfantryNearTank: 0,
                    attackerCapProgress: 0f, vehDistToObj: 90f, minStandoff: 55f,
                    standoffActive: false, closeSupportCommittedSameTask: true, closeSupportCommitWindowActive: true,
                    anyCandidateHasClearLos: true, blindTimeoutReached: false, now: 120f, lastEngagedTargetSeenTime: 0f) == AttackingArmorStandoffDecision.StayReleased &&
                VehicleAndTurretPolicy.EvaluateAttackingArmorStandoffTransition(
                    isIndirectArty: false, isDefendingObj: false, isDespOvertime: false,
                    hasEnemyNearCap: true, hasApproachingFriendlyInfantry: true,
                    friendlyInfantryNearObj: 1, friendlyInfantryNearTank: 0,
                    attackerCapProgress: 0f, vehDistToObj: 50f, minStandoff: 55f,
                    standoffActive: false, closeSupportCommittedSameTask: true, closeSupportCommitWindowActive: false,
                    anyCandidateHasClearLos: true, blindTimeoutReached: false, now: 180f, lastEngagedTargetSeenTime: 0f) == AttackingArmorStandoffDecision.StayReleased &&
                VehicleAndTurretPolicy.EvaluateAttackingArmorStandoffTransition(
                    isIndirectArty: false, isDefendingObj: false, isDespOvertime: false,
                    hasEnemyNearCap: true, hasApproachingFriendlyInfantry: true,
                    friendlyInfantryNearObj: 0, friendlyInfantryNearTank: 0,
                    attackerCapProgress: 0f, vehDistToObj: 110f, minStandoff: 55f,
                    standoffActive: false, closeSupportCommittedSameTask: false, closeSupportCommitWindowActive: false,
                    anyCandidateHasClearLos: true, blindTimeoutReached: false, now: 180f, lastEngagedTargetSeenTime: 0f) == AttackingArmorStandoffDecision.HoldStandoff);

            Assert("284. EvaluateAttackingArmorStandoffTransition releases blind/no-LOS/overtime attackers while preserving indirect artillery and defending standoff",
                VehicleAndTurretPolicy.EvaluateAttackingArmorStandoffTransition(
                    isIndirectArty: false, isDefendingObj: false, isDespOvertime: false,
                    hasEnemyNearCap: true, hasApproachingFriendlyInfantry: true,
                    friendlyInfantryNearObj: 0, friendlyInfantryNearTank: 0,
                    attackerCapProgress: 0f, vehDistToObj: 95f, minStandoff: 55f,
                    standoffActive: true, closeSupportCommittedSameTask: false, closeSupportCommitWindowActive: false,
                    anyCandidateHasClearLos: true, blindTimeoutReached: true, now: 120f, lastEngagedTargetSeenTime: 0f) == AttackingArmorStandoffDecision.ReleaseToCloseSupport &&
                VehicleAndTurretPolicy.EvaluateAttackingArmorStandoffTransition(
                    isIndirectArty: false, isDefendingObj: false, isDespOvertime: true,
                    hasEnemyNearCap: true, hasApproachingFriendlyInfantry: true,
                    friendlyInfantryNearObj: 0, friendlyInfantryNearTank: 0,
                    attackerCapProgress: 0f, vehDistToObj: 95f, minStandoff: 55f,
                    standoffActive: true, closeSupportCommittedSameTask: false, closeSupportCommitWindowActive: false,
                    anyCandidateHasClearLos: true, blindTimeoutReached: false, now: 120f, lastEngagedTargetSeenTime: 119f) == AttackingArmorStandoffDecision.ReleaseToCloseSupport &&
                VehicleAndTurretPolicy.EvaluateAttackingArmorStandoffTransition(
                    isIndirectArty: true, isDefendingObj: false, isDespOvertime: true,
                    hasEnemyNearCap: false, hasApproachingFriendlyInfantry: false,
                    friendlyInfantryNearObj: 8, friendlyInfantryNearTank: 8,
                    attackerCapProgress: 0.9f, vehDistToObj: 250f, minStandoff: 120f,
                    standoffActive: true, closeSupportCommittedSameTask: true, closeSupportCommitWindowActive: true,
                    anyCandidateHasClearLos: false, blindTimeoutReached: true, now: 120f, lastEngagedTargetSeenTime: 0f) == AttackingArmorStandoffDecision.HoldStandoff &&
                VehicleAndTurretPolicy.EvaluateAttackingArmorStandoffTransition(
                    isIndirectArty: false, isDefendingObj: true, isDespOvertime: false,
                    hasEnemyNearCap: true, hasApproachingFriendlyInfantry: false,
                    friendlyInfantryNearObj: 5, friendlyInfantryNearTank: 2,
                    attackerCapProgress: 0.25f, vehDistToObj: 80f, minStandoff: 55f,
                    standoffActive: true, closeSupportCommittedSameTask: false, closeSupportCommitWindowActive: false,
                    anyCandidateHasClearLos: true, blindTimeoutReached: false, now: 120f, lastEngagedTargetSeenTime: 0f) == AttackingArmorStandoffDecision.HoldStandoff);

            Assert("285. EvaluateTankSupportIntercept enforces objective-first gate while allowing explicit infantry tankSupport SOS",
                VehicleAndTurretPolicy.EvaluateTankSupportIntercept(
                    isIndirectArty: false, isExplicitTankSupportRadio: false, hasValidFocusTarget: true,
                    focusDistFromObjective: 140f, objectiveInterceptThreshold: 40f,
                    objectiveStandoffActive: true, closeSupportCommittedSameTask: false,
                    higherPriorityMotionLeaseActive: false, alreadyAnswering: false, sameTargetAsLocked: false,
                    candidateScore: 80f, lockedTargetScore: -999f, anchorDeltaMeters: 120f,
                    now: 50f, tankSupportHoldUntil: 0f) == TankSupportSteerDecision.YieldToObjective &&
                VehicleAndTurretPolicy.EvaluateTankSupportIntercept(
                    isIndirectArty: false, isExplicitTankSupportRadio: false, hasValidFocusTarget: true,
                    focusDistFromObjective: 140f, objectiveInterceptThreshold: 40f,
                    objectiveStandoffActive: false, closeSupportCommittedSameTask: true,
                    higherPriorityMotionLeaseActive: false, alreadyAnswering: false, sameTargetAsLocked: false,
                    candidateScore: 80f, lockedTargetScore: -999f, anchorDeltaMeters: 120f,
                    now: 50f, tankSupportHoldUntil: 0f) == TankSupportSteerDecision.YieldToObjective &&
                VehicleAndTurretPolicy.EvaluateTankSupportIntercept(
                    isIndirectArty: false, isExplicitTankSupportRadio: false, hasValidFocusTarget: true,
                    focusDistFromObjective: 30f, objectiveInterceptThreshold: 40f,
                    objectiveStandoffActive: false, closeSupportCommittedSameTask: false,
                    higherPriorityMotionLeaseActive: false, alreadyAnswering: false, sameTargetAsLocked: false,
                    candidateScore: 80f, lockedTargetScore: -999f, anchorDeltaMeters: 80f,
                    now: 50f, tankSupportHoldUntil: 0f) == TankSupportSteerDecision.YieldToObjective &&
                VehicleAndTurretPolicy.EvaluateTankSupportIntercept(
                    isIndirectArty: false, isExplicitTankSupportRadio: true, hasValidFocusTarget: true,
                    focusDistFromObjective: 140f, objectiveInterceptThreshold: 40f,
                    objectiveStandoffActive: true, closeSupportCommittedSameTask: true,
                    higherPriorityMotionLeaseActive: false, alreadyAnswering: false, sameTargetAsLocked: false,
                    candidateScore: 80f, lockedTargetScore: -999f, anchorDeltaMeters: 120f,
                    now: 50f, tankSupportHoldUntil: 0f) == TankSupportSteerDecision.SetNewInterceptAnchor);

            Assert("286. EvaluateTankSupportIntercept applies 12s hold, 45m/67.5m deadband, and +22 target-switch hysteresis",
                VehicleAndTurretPolicy.EvaluateTankSupportIntercept(
                    isIndirectArty: false, isExplicitTankSupportRadio: false, hasValidFocusTarget: true,
                    focusDistFromObjective: 120f, objectiveInterceptThreshold: 40f,
                    objectiveStandoffActive: false, closeSupportCommittedSameTask: false,
                    higherPriorityMotionLeaseActive: false, alreadyAnswering: true, sameTargetAsLocked: true,
                    candidateScore: 70f, lockedTargetScore: 70f, anchorDeltaMeters: 60f,
                    now: 55f, tankSupportHoldUntil: 62f) == TankSupportSteerDecision.KeepCurrentIntercept &&
                VehicleAndTurretPolicy.EvaluateTankSupportIntercept(
                    isIndirectArty: false, isExplicitTankSupportRadio: false, hasValidFocusTarget: true,
                    focusDistFromObjective: 120f, objectiveInterceptThreshold: 40f,
                    objectiveStandoffActive: false, closeSupportCommittedSameTask: false,
                    higherPriorityMotionLeaseActive: false, alreadyAnswering: true, sameTargetAsLocked: true,
                    candidateScore: 70f, lockedTargetScore: 70f, anchorDeltaMeters: 72f,
                    now: 55f, tankSupportHoldUntil: 62f) == TankSupportSteerDecision.SetNewInterceptAnchor &&
                VehicleAndTurretPolicy.EvaluateTankSupportIntercept(
                    isIndirectArty: false, isExplicitTankSupportRadio: false, hasValidFocusTarget: true,
                    focusDistFromObjective: 120f, objectiveInterceptThreshold: 40f,
                    objectiveStandoffActive: false, closeSupportCommittedSameTask: false,
                    higherPriorityMotionLeaseActive: false, alreadyAnswering: true, sameTargetAsLocked: false,
                    candidateScore: 85f, lockedTargetScore: 70f, anchorDeltaMeters: 60f,
                    now: 55f, tankSupportHoldUntil: 62f) == TankSupportSteerDecision.KeepCurrentIntercept &&
                VehicleAndTurretPolicy.EvaluateTankSupportIntercept(
                    isIndirectArty: false, isExplicitTankSupportRadio: false, hasValidFocusTarget: true,
                    focusDistFromObjective: 120f, objectiveInterceptThreshold: 40f,
                    objectiveStandoffActive: false, closeSupportCommittedSameTask: false,
                    higherPriorityMotionLeaseActive: false, alreadyAnswering: true, sameTargetAsLocked: false,
                    candidateScore: 95f, lockedTargetScore: 70f, anchorDeltaMeters: 60f,
                    now: 55f, tankSupportHoldUntil: 62f) == TankSupportSteerDecision.SetNewInterceptAnchor &&
                VehicleAndTurretPolicy.EvaluateTankSupportIntercept(
                    isIndirectArty: false, isExplicitTankSupportRadio: false, hasValidFocusTarget: true,
                    focusDistFromObjective: 120f, objectiveInterceptThreshold: 40f,
                    objectiveStandoffActive: false, closeSupportCommittedSameTask: false,
                    higherPriorityMotionLeaseActive: false, alreadyAnswering: true, sameTargetAsLocked: true,
                    candidateScore: 70f, lockedTargetScore: 70f, anchorDeltaMeters: 50f,
                    now: 63f, tankSupportHoldUntil: 62f) == TankSupportSteerDecision.SetNewInterceptAnchor &&
                VehicleAndTurretPolicy.EvaluateTankSupportIntercept(
                    isIndirectArty: false, isExplicitTankSupportRadio: false, hasValidFocusTarget: true,
                    focusDistFromObjective: 120f, objectiveInterceptThreshold: 40f,
                    objectiveStandoffActive: false, closeSupportCommittedSameTask: false,
                    higherPriorityMotionLeaseActive: false, alreadyAnswering: true, sameTargetAsLocked: true,
                    candidateScore: 70f, lockedTargetScore: 70f, anchorDeltaMeters: 40f,
                    now: 63f, tankSupportHoldUntil: 62f) == TankSupportSteerDecision.KeepCurrentIntercept);

            Assert("287. EvaluateTankSupportIntercept respects higher-priority motion leases and always yields indirect artillery",
                VehicleAndTurretPolicy.EvaluateTankSupportIntercept(
                    isIndirectArty: false, isExplicitTankSupportRadio: true, hasValidFocusTarget: true,
                    focusDistFromObjective: 140f, objectiveInterceptThreshold: 40f,
                    objectiveStandoffActive: false, closeSupportCommittedSameTask: false,
                    higherPriorityMotionLeaseActive: true, alreadyAnswering: false, sameTargetAsLocked: false,
                    candidateScore: 90f, lockedTargetScore: -999f, anchorDeltaMeters: 120f,
                    now: 50f, tankSupportHoldUntil: 0f) == TankSupportSteerDecision.YieldToObjective &&
                VehicleAndTurretPolicy.EvaluateTankSupportIntercept(
                    isIndirectArty: false, isExplicitTankSupportRadio: true, hasValidFocusTarget: true,
                    focusDistFromObjective: 140f, objectiveInterceptThreshold: 40f,
                    objectiveStandoffActive: false, closeSupportCommittedSameTask: false,
                    higherPriorityMotionLeaseActive: true, alreadyAnswering: true, sameTargetAsLocked: true,
                    candidateScore: 90f, lockedTargetScore: 90f, anchorDeltaMeters: 120f,
                    now: 50f, tankSupportHoldUntil: 62f) == TankSupportSteerDecision.KeepCurrentIntercept &&
                VehicleAndTurretPolicy.EvaluateTankSupportIntercept(
                    isIndirectArty: true, isExplicitTankSupportRadio: true, hasValidFocusTarget: true,
                    focusDistFromObjective: 140f, objectiveInterceptThreshold: 40f,
                    objectiveStandoffActive: false, closeSupportCommittedSameTask: false,
                    higherPriorityMotionLeaseActive: false, alreadyAnswering: false, sameTargetAsLocked: false,
                    candidateScore: 90f, lockedTargetScore: -999f, anchorDeltaMeters: 120f,
                    now: 50f, tankSupportHoldUntil: 0f) == TankSupportSteerDecision.YieldToObjective);

            VehicleAndTurretPolicy.ComputeFriendlyVehicleBrakeCorridor(
                halfWidth: 1.5f, halfLength: 3.0f, speedMs: 8.0f,
                out float pMaxFwd, out float aMaxFwd,
                out float pHalfW, out float aHalfW, out float maxAiYield);
            VehicleAndTurretPolicy.ComputeFriendlyVehicleBrakeCorridor(
                halfWidth: 1.5f, halfLength: 0.2f, speedMs: 0.0f,
                out float pMinFwd, out float aMinFwd,
                out _, out _, out _);
            VehicleAndTurretPolicy.ComputeFriendlyVehicleBrakeCorridor(
                halfWidth: 1.5f, halfLength: 5.0f, speedMs: 20.0f,
                out float pCapFwd, out float aCapFwd,
                out _, out _, out _);
            Assert("288. ComputeFriendlyVehicleBrakeCorridor keeps full human player yield while tightening AI brake corridor to bumper range",
                Math.Abs(pMaxFwd - 13.2f) < 0.01f &&
                Math.Abs(aMaxFwd - 6.2f) < 0.01f &&
                Math.Abs(pMinFwd - 4.8f) < 0.01f &&
                Math.Abs(aMinFwd - 3.0f) < 0.01f &&
                Math.Abs(pCapFwd - 14.0f) < 0.01f &&
                Math.Abs(aCapFwd - 6.2f) < 0.01f &&
                Math.Abs(pHalfW - 2.35f) < 0.01f &&
                Math.Abs(aHalfW - 1.95f) < 0.01f &&
                Math.Abs(maxAiYield - 1.8f) < 0.01f);

            Assert("289. ShouldKeepActiveStandoffAnchor retains in-band standoff anchors and rejects inactive or out-of-band anchors",
                VehicleAndTurretPolicy.ShouldKeepActiveStandoffAnchor(true, 90f, 55f, 110f) &&
                VehicleAndTurretPolicy.ShouldKeepActiveStandoffAnchor(true, 45f, 55f, 110f) &&
                VehicleAndTurretPolicy.ShouldKeepActiveStandoffAnchor(true, 125f, 55f, 110f) &&
                !VehicleAndTurretPolicy.ShouldKeepActiveStandoffAnchor(false, 90f, 55f, 110f) &&
                !VehicleAndTurretPolicy.ShouldKeepActiveStandoffAnchor(true, 44.5f, 55f, 110f) &&
                !VehicleAndTurretPolicy.ShouldKeepActiveStandoffAnchor(true, 125.5f, 55f, 110f));

            // 290. EvaluateDefenderCoverChurnRedFlag (permanent defender cover-churn detector)
            bool earlySilent = CoverAndStancePolicy.EvaluateDefenderCoverChurnRedFlag(
                pulseCount: 5, defInfSamples: 100, defInfInCoverSamples: 5, defInfMovingOutSamples: 80,
                defCoverBreaks: 90, elapsedSec: 30f, out _, out _, out _);
            bool highBreaksRed = CoverAndStancePolicy.EvaluateDefenderCoverChurnRedFlag(
                pulseCount: 18, defInfSamples: 360, defInfInCoverSamples: 180, defInfMovingOutSamples: 60,
                defCoverBreaks: 72, elapsedSec: 90f, out float hbCov, out _, out float hbRate);
            bool lowCovMovOutRed = CoverAndStancePolicy.EvaluateDefenderCoverChurnRedFlag(
                pulseCount: 18, defInfSamples: 360, defInfInCoverSamples: 72, defInfMovingOutSamples: 108,
                defCoverBreaks: 30, elapsedSec: 90f, out float lcCov, out float lcMov, out _);
            bool healthyHoldGreen = CoverAndStancePolicy.EvaluateDefenderCoverChurnRedFlag(
                pulseCount: 18, defInfSamples: 360, defInfInCoverSamples: 216, defInfMovingOutSamples: 36,
                defCoverBreaks: 24, elapsedSec: 90f, out float okCov, out float okMov, out float okRate);
            Assert("290. EvaluateDefenderCoverChurnRedFlag gates early samples, flags high breaks or low-cover+moving-out, and passes steady defense",
                !earlySilent &&
                highBreaksRed && Math.Abs(hbCov - 50f) < 0.1f && Math.Abs(hbRate - 2.4f) < 0.05f &&
                lowCovMovOutRed && Math.Abs(lcCov - 20f) < 0.1f && Math.Abs(lcMov - 30f) < 0.1f &&
                !healthyHoldGreen && Math.Abs(okCov - 60f) < 0.1f && Math.Abs(okMov - 10f) < 0.1f && Math.Abs(okRate - 0.8f) < 0.05f,
                $"early={earlySilent} hb={highBreaksRed}({hbRate:F2}) lc={lowCovMovOutRed}({lcCov:F1}%/{lcMov:F1}%) ok={healthyHoldGreen}({okCov:F1}%/{okRate:F2})");

            // 291-296. Map Picker Side-Balance & Unit-Count Base Resolution (MissionEntitlementPolicy)
            Assert("291. ShouldMarkUnitCountsResolved only marks resolved when both Allies and Axis counts are positive",
                MissionEntitlementPolicy.ShouldMarkUnitCountsResolved(70, 70) &&
                MissionEntitlementPolicy.ShouldMarkUnitCountsResolved(50, 70) &&
                !MissionEntitlementPolicy.ShouldMarkUnitCountsResolved(0, 70) &&
                !MissionEntitlementPolicy.ShouldMarkUnitCountsResolved(70, 0) &&
                !MissionEntitlementPolicy.ShouldMarkUnitCountsResolved(0, 0) &&
                !MissionEntitlementPolicy.ShouldMarkUnitCountsResolved(-1, 32));

            MissionEntitlementPolicy.ResolveBaseUnitCounts(50, 70, 40, 40, out int rb1A, out int rb1X);
            MissionEntitlementPolicy.ResolveBaseUnitCounts(0, 0, 70, 70, out int rb2A, out int rb2X);
            MissionEntitlementPolicy.ResolveBaseUnitCounts(0, 0, 0, 0, out int rb3A, out int rb3X);
            Assert("292. ResolveBaseUnitCounts prioritizes BattleData defaults -> proportionalRef -> 32 and never uses biased maxAllies/maxAxis",
                rb1A == 50 && rb1X == 70 &&
                rb2A == 70 && rb2X == 70 &&
                rb3A == 32 && rb3X == 32,
                $"bd=({rb1A},{rb1X}) prop=({rb2A},{rb2X}) fb=({rb3A},{rb3X})");

            // Bias -> Queue -> Reset Default (0%) -> Next-Mission round-trip
            MissionEntitlementPolicy.ComputeScaledUnitCounts(70, 70, 1.0f, -0.20f, 500, out short biasedA, out short biasedX);
            float inferredBias = MissionEntitlementPolicy.InferSideBiasFromCaps(biasedA, biasedX, 70, 70);
            // Reset to 0% on queued mission using unbiased proportional refs (70/70) restores 70/70
            MissionEntitlementPolicy.ResolveBaseUnitCounts(0, 0, 70, 70, out int resetBaseA, out int resetBaseX);
            MissionEntitlementPolicy.ComputeScaledUnitCounts(resetBaseA, resetBaseX, 1.0f, 0.0f, 500, out short resetA, out short resetX);
            // Asymmetric mission default (50/70) at 0% bias preserves 50/70 and infers 0% bias
            MissionEntitlementPolicy.ComputeScaledUnitCounts(50, 70, 1.0f, 0.0f, 500, out short asymA, out short asymX);
            float inferredAsym = MissionEntitlementPolicy.InferSideBiasFromCaps(asymA, asymX, 50, 70);
            Assert("293. Side-balance bias -> queue -> Reset Default (0%) round-trip restores 70/70 and preserves asymmetric mission defaults (50/70)",
                biasedA == 56 && biasedX == 84 &&
                Math.Abs(inferredBias - (-0.20f)) < 0.01f &&
                resetA == 70 && resetX == 70 &&
                asymA == 50 && asymX == 70 &&
                Math.Abs(inferredAsym) < 0.001f,
                $"biased=({biasedA},{biasedX}) inf={inferredBias:F2} reset=({resetA},{resetX}) asym=({asymA},{asymX}) infAsym={inferredAsym:F2}");

            // MP cap clamping vs SP scaling
            MissionEntitlementPolicy.ComputeScaledUnitCounts(70, 70, 1.5f, 0.20f, 70, out short mpA, out short mpX);
            MissionEntitlementPolicy.ComputeScaledUnitCounts(70, 70, 1.5f, 0.20f, 500, out short spA, out short spX);
            MissionEntitlementPolicy.ComputeScaledUnitCounts(70, 70, 10.0f, 2.0f, 500, out short clampA, out short clampX);
            Assert("294. ComputeScaledUnitCounts enforces MP per-side cap (70) while allowing SP scaling and clamping extreme scale/bias",
                mpA == 70 && mpX == 70 &&
                spA == 126 && spX == 84 &&
                clampA == 294 && clampX == 126,
                $"mp=({mpA},{mpX}) sp=({spA},{spX}) clamp=({clampA},{clampX})");

            // Fresh-session reset from Main Menu vs mid-playlist & MP room-switch preservation
            bool s1 = MissionEntitlementPolicy.ShouldResetSessionBalanceState(
                inBattle: false, onMainMenu: true, isMpSwitching: false, hasBattleLoader: false,
                currentMatchDataPtr: 0, lastMatchDataPtr: 1001, sawMainMenuSinceLastBattle: false, out bool saw1);
            bool s2 = MissionEntitlementPolicy.ShouldResetSessionBalanceState(
                inBattle: true, onMainMenu: false, isMpSwitching: false, hasBattleLoader: false,
                currentMatchDataPtr: 1001, lastMatchDataPtr: 1001, sawMainMenuSinceLastBattle: saw1, out bool saw2);
            // Mid-playlist same MatchData, no Main Menu visit -> preserve
            bool s3 = MissionEntitlementPolicy.ShouldResetSessionBalanceState(
                inBattle: true, onMainMenu: false, isMpSwitching: false, hasBattleLoader: false,
                currentMatchDataPtr: 1001, lastMatchDataPtr: 1001, sawMainMenuSinceLastBattle: saw2, out bool saw3);
            // MP room switch with new MatchData -> preserve while switching
            bool s4 = MissionEntitlementPolicy.ShouldResetSessionBalanceState(
                inBattle: true, onMainMenu: false, isMpSwitching: true, hasBattleLoader: false,
                currentMatchDataPtr: 2002, lastMatchDataPtr: 1001, sawMainMenuSinceLastBattle: false, out bool saw4);
            // Brand-new MatchData instance without MP switch -> reset
            bool s5 = MissionEntitlementPolicy.ShouldResetSessionBalanceState(
                inBattle: true, onMainMenu: false, isMpSwitching: false, hasBattleLoader: false,
                currentMatchDataPtr: 3003, lastMatchDataPtr: 1001, sawMainMenuSinceLastBattle: false, out bool saw5);
            Assert("295. ShouldResetSessionBalanceState resets on Main Menu / fresh MatchData session and preserves mid-playlist & MP room switches",
                !s1 && saw1 &&
                s2 && !saw2 &&
                !s3 && !saw3 &&
                !s4 && !saw4 &&
                s5 && !saw5,
                $"s1={s1}/saw1={saw1} s2={s2}/saw2={saw2} s3={s3} s4={s4} s5={s5}");

            Assert("296. FormatSideBalanceLabel & FormatActiveBiasIndicator use Mission Default (0%) and surface non-zero bias on Tab 1",
                MissionEntitlementPolicy.FormatSideBalanceLabel(0f) == "Mission Default (0%)" &&
                MissionEntitlementPolicy.FormatSideBalanceLabel(0.15f) == "Allies +15%" &&
                MissionEntitlementPolicy.FormatSideBalanceLabel(-0.20f) == "Axis +20%" &&
                MissionEntitlementPolicy.FormatActiveBiasIndicator(0f) == string.Empty &&
                MissionEntitlementPolicy.FormatActiveBiasIndicator(0.15f) == "Side Bias: Allies +15% (Tab 2)" &&
                MissionEntitlementPolicy.FormatActiveBiasIndicator(-0.20f) == "Side Bias: Axis +20% (Tab 2)");

            // 297-299. Phase 3 Defender Cover-Hold Integrity pure policies
            Assert("297. ShouldEjectIntactCoverForMissingShelter prevents false-ejects on intact fortified/quiet/defender cover while preserving destroyed & wall-exposed safety net",
                CoverAndStancePolicy.ShouldEjectIntactCoverForMissingShelter(true, true, true, 0, false, false) &&
                !CoverAndStancePolicy.ShouldEjectIntactCoverForMissingShelter(false, true, false, 5, true, true) &&
                !CoverAndStancePolicy.ShouldEjectIntactCoverForMissingShelter(false, false, false, 5, false, false) &&
                !CoverAndStancePolicy.ShouldEjectIntactCoverForMissingShelter(false, false, true, 5, true, false) &&
                !CoverAndStancePolicy.ShouldEjectIntactCoverForMissingShelter(false, false, false, 1, true, false) &&
                CoverAndStancePolicy.ShouldEjectIntactCoverForMissingShelter(false, false, false, 2, true, false) &&
                CoverAndStancePolicy.ShouldEjectIntactCoverForMissingShelter(false, false, false, 2, false, true) &&
                !CoverAndStancePolicy.ShouldEjectIntactCoverForMissingShelter(false, false, false, 5, true, false, true) &&
                !CoverAndStancePolicy.ShouldEjectIntactCoverForMissingShelter(false, false, false, 2, true, true, true) &&
                CoverAndStancePolicy.ShouldEjectIntactCoverForMissingShelter(false, false, false, 3, true, true, true));

            // Multi-tick 90s quiet defense simulation: deadlines stay active continuously without shifting every tick
            float simSettleUntil = 32.0f;
            float simLocalUntil = 16.0f;
            int renewCount = 0;
            bool everExpired = false;
            for (int t = 2; t <= 90; t += 2)
            {
                float nowT = t;
                if (CoverAndStancePolicy.ShouldRenewQuietDefenderCoverSettle(true, true, false, true, false, nowT, simSettleUntil, simLocalUntil))
                {
                    renewCount++;
                    float dur = CoverAndStancePolicy.ComputeCoverSettleDuration(false, true, false, false, 1.0f);
                    simSettleUntil = Math.Max(simSettleUntil, nowT + dur);
                    simLocalUntil = Math.Max(simLocalUntil, nowT + Math.Min(16.0f, dur * 0.50f));
                }
                if (simSettleUntil <= nowT || simLocalUntil <= nowT)
                    everExpired = true;
            }
            Assert("298. ShouldRenewQuietDefenderCoverSettle maintains continuous 90s quiet defense lock without per-tick shifting, and stops on retreat/exposure/attacker",
                !everExpired &&
                renewCount >= 5 && renewCount <= 12 &&
                !CoverAndStancePolicy.ShouldRenewQuietDefenderCoverSettle(false, true, false, true, false, 30f, 31f, 15f) &&
                !CoverAndStancePolicy.ShouldRenewQuietDefenderCoverSettle(true, true, true, true, false, 30f, 31f, 15f) &&
                !CoverAndStancePolicy.ShouldRenewQuietDefenderCoverSettle(true, true, false, true, true, 30f, 31f, 15f) &&
                !CoverAndStancePolicy.ShouldRenewQuietDefenderCoverSettle(true, false, false, true, false, 30f, 31f, 15f),
                $"everExpired={everExpired} renewCount={renewCount}");

            Assert("299. ShouldSquadReorientSendUnitsToCovers blocks reshuffling settled squads (>=25% in cover) and allows uncovered squads",
                !CoverAndStancePolicy.ShouldSquadReorientSendUnitsToCovers(6, 3, false) &&
                !CoverAndStancePolicy.ShouldSquadReorientSendUnitsToCovers(6, 2, true) &&
                CoverAndStancePolicy.ShouldSquadReorientSendUnitsToCovers(6, 1, false) &&
                CoverAndStancePolicy.ShouldSquadReorientSendUnitsToCovers(6, 0, true) &&
                !CoverAndStancePolicy.ShouldSquadReorientSendUnitsToCovers(0, 0, true));

            Assert("300. EvaluateAiSmokeArtilleryGate enforces AI cooldown, active smoke block, Tier-3 HE priority, and human/non-smoke bypass",
                CommandAndHqPolicy.EvaluateAiSmokeArtilleryGate(true, true, 100f, 95f, 60f, true, true, true) &&
                CommandAndHqPolicy.EvaluateAiSmokeArtilleryGate(false, false, 100f, 95f, 60f, true, true, true) &&
                !CommandAndHqPolicy.EvaluateAiSmokeArtilleryGate(false, true, 100f, 0f, 60f, false, false, true) &&
                !CommandAndHqPolicy.EvaluateAiSmokeArtilleryGate(false, true, 100f, 60f, 60f, false, false, false) &&
                CommandAndHqPolicy.EvaluateAiSmokeArtilleryGate(false, true, 125f, 60f, 60f, false, false, false) &&
                !CommandAndHqPolicy.EvaluateAiSmokeArtilleryGate(false, true, 125f, 60f, 60f, true, true, false) &&
                CommandAndHqPolicy.EvaluateAiSmokeArtilleryGate(false, true, 125f, 60f, 60f, true, false, false));

            Assert("301. HQ card doctrine/theater labels separate faction doctrine from theater atmosphere and rename Pacific Defense -> Island Garrison",
                CommandAndHqPolicy.GetBattleAtmosphereTheaterLabel(BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai) == "Island Garrison" &&
                CommandAndHqPolicy.GetBattleAtmosphereTheaterLabel(BattleAtmosphereArchetype.BlitzkriegSchwerpunkt) == "Armored Spearhead" &&
                CommandAndHqPolicy.GetFactionDoctrineShortLabel("UnitedStates_allies", false) == "US Firepower" &&
                CommandAndHqPolicy.GetFactionDoctrineShortLabel("Ussr_allies", false) == "Red Army Deep Battle" &&
                CommandAndHqPolicy.GetFactionDoctrineShortLabel("Japan_axis", true) == "IJA Defense-in-Depth" &&
                CommandAndHqPolicy.GetFactionDoctrineShortLabel("Japan_axis", false) == "IJA Infiltration" &&
                CommandAndHqPolicy.FormatHqCardHeaderLine("LINKED (How Squad)", "US Firepower", BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai).Contains("US Firepower | Theater: Island Garrison") &&
                !CommandAndHqPolicy.FormatHqCardHeaderLine("LINKED (How Squad)", "US Firepower", BattleAtmosphereArchetype.PacificBunkerAndNightGyokusai).Contains("Pacific Defense") &&
                CommandAndHqPolicy.FormatHqCardHeaderLine("SPECTATOR NET", "", BattleAtmosphereArchetype.UrbanFortress).Contains("Theater: Urban Fortress") &&
                CommandAndHqPolicy.FormatHqCardHeaderLine("LINKED (Alpha)", "Red Army Deep Battle", BattleAtmosphereArchetype.None).EndsWith("Red Army Deep Battle"));

            Assert("302. ShouldTreatFactionsAsEnemies blocks neutral factions on either side even when native IsEnemyFaction returns true",
                !VehicleAndTurretPolicy.ShouldTreatFactionsAsEnemies(true, false, false, true) &&
                !VehicleAndTurretPolicy.ShouldTreatFactionsAsEnemies(false, true, false, true) &&
                !VehicleAndTurretPolicy.ShouldTreatFactionsAsEnemies(true, true, false, true) &&
                !VehicleAndTurretPolicy.ShouldTreatFactionsAsEnemies(false, false, true, true) &&
                !VehicleAndTurretPolicy.ShouldTreatFactionsAsEnemies(false, false, false, false) &&
                VehicleAndTurretPolicy.ShouldTreatFactionsAsEnemies(false, false, false, true));

            Assert("303. ShouldInfantryAttackVehicleWithThrowable rejects neutral, empty, disabled, destroyed, or invulnerable vehicles and allows manned enemy vehicles",
                !VehicleAndTurretPolicy.ShouldInfantryAttackVehicleWithThrowable(false, false, false, true, false, true, true) &&
                !VehicleAndTurretPolicy.ShouldInfantryAttackVehicleWithThrowable(true, true, false, true, false, true, true) &&
                !VehicleAndTurretPolicy.ShouldInfantryAttackVehicleWithThrowable(true, false, true, true, false, true, true) &&
                !VehicleAndTurretPolicy.ShouldInfantryAttackVehicleWithThrowable(true, false, false, false, false, true, true) &&
                !VehicleAndTurretPolicy.ShouldInfantryAttackVehicleWithThrowable(true, false, false, true, true, true, true) &&
                !VehicleAndTurretPolicy.ShouldInfantryAttackVehicleWithThrowable(true, false, false, true, false, false, true) &&
                !VehicleAndTurretPolicy.ShouldInfantryAttackVehicleWithThrowable(true, false, false, true, false, true, false) &&
                VehicleAndTurretPolicy.ShouldInfantryAttackVehicleWithThrowable(true, false, false, true, false, true, true));

            Assert("304. ShouldBlockAiVehicleCoverOrBoarding blocks AI from locked/disabled/destroyed props while exempting operational AutoTransportVehicle/LandingCraft and human players",
                VehicleAndTurretPolicy.ShouldBlockAiVehicleCoverOrBoarding(true, true, false, false, false) &&
                !VehicleAndTurretPolicy.ShouldBlockAiVehicleCoverOrBoarding(true, true, false, false, true) &&
                VehicleAndTurretPolicy.ShouldBlockAiVehicleCoverOrBoarding(true, true, true, false, true) &&
                VehicleAndTurretPolicy.ShouldBlockAiVehicleCoverOrBoarding(true, true, false, true, true) &&
                VehicleAndTurretPolicy.ShouldBlockAiVehicleCoverOrBoarding(true, false, true, false, false) &&
                VehicleAndTurretPolicy.ShouldBlockAiVehicleCoverOrBoarding(true, false, false, true, false) &&
                !VehicleAndTurretPolicy.ShouldBlockAiVehicleCoverOrBoarding(true, false, false, false, false) &&
                !VehicleAndTurretPolicy.ShouldBlockAiVehicleCoverOrBoarding(false, true, true, true, false));

            Assert("305. FormatBugReportRuntimeLine formats modern and legacy/null-fallback runtime diagnostics accurately",
                CommandAndHqPolicy.FormatBugReportRuntimeLine("2.0.1", "2022.3.50f1", "BepInEx", "6.0.0-be.791", false, 233, 0, 23) ==
                    "Runtime: ER2=2.0.1 | Unity=2022.3.50f1 | BepInEx=6.0.0-be.791 | LegacyBepInEx=False | Patches=233/233 (0 fail) | NativeDetours=23" &&
                CommandAndHqPolicy.FormatBugReportRuntimeLine(null, "  ", "BepInEx", "", true, 220, 3, -1) ==
                    "Runtime: ER2=unknown | Unity=unknown | BepInEx=unknown | LegacyBepInEx=True | Patches=220/223 (3 fail) | NativeDetours=0");

            Assert("306. FormatUnauditedModsLine omits blank input and trims non-empty unaudited plugin CSV",
                CommandAndHqPolicy.FormatUnauditedModsLine(null) == string.Empty &&
                CommandAndHqPolicy.FormatUnauditedModsLine("   ") == string.Empty &&
                CommandAndHqPolicy.FormatUnauditedModsLine("  FooMod v1.0.0 [foo.bar], Baz v2.0 [baz.mod]  ") ==
                    "UnauditedMods: FooMod v1.0.0 [foo.bar], Baz v2.0 [baz.mod]");

            Assert("307. ShouldBypassOrDropFlankWaypoint drops arrived, bypassed, behind-unit, and human alternate-route waypoints while preserving forward flanks",
                CoverAndStancePolicy.ShouldBypassOrDropFlankWaypoint(10f, 0f, 0f, 0f, 0f, 100f, true, true) &&
                !CoverAndStancePolicy.ShouldBypassOrDropFlankWaypoint(10f, 0f, 0f, 0f, 0f, 100f, true, false) &&
                CoverAndStancePolicy.ShouldBypassOrDropFlankWaypoint(0f, 0f, 5f, 0f, 0f, 100f, true, false) &&
                CoverAndStancePolicy.ShouldBypassOrDropFlankWaypoint(0f, 50f, 40f, 20f, 0f, 100f, true, true) &&
                CoverAndStancePolicy.ShouldBypassOrDropFlankWaypoint(0f, 20f, 0f, -5f, 0f, 100f, true, false) &&
                CoverAndStancePolicy.ShouldBypassOrDropFlankWaypoint(65f, 20f, 0f, 20f, 0f, 120f, true, true) &&
                !CoverAndStancePolicy.ShouldBypassOrDropFlankWaypoint(65f, 20f, 0f, 20f, 0f, 120f, true, false) &&
                !CoverAndStancePolicy.ShouldBypassOrDropFlankWaypoint(0f, 0f, 35f, 45f, 0f, 100f, true, true));

            CommandAndHqPolicy.ResolveHqMapSquadRoleAndTargetSource(
                false, false, false, false, true, 1, true, true, true, true, true,
                out HqMapNetRoleCode rStd, out HqMapTargetSource sStd);
            CommandAndHqPolicy.ResolveHqMapSquadRoleAndTargetSource(
                true, true, true, false, true, 3, true, true, true, true, true,
                out HqMapNetRoleCode rRet, out HqMapTargetSource sRet);
            CommandAndHqPolicy.ResolveHqMapSquadRoleAndTargetSource(
                false, false, false, true, false, 0, false, false, false, true, true,
                out HqMapNetRoleCode rVeh, out HqMapTargetSource sVeh);
            CommandAndHqPolicy.ResolveHqMapSquadRoleAndTargetSource(
                false, false, false, false, true, 3, true, false, false, false, false,
                out HqMapNetRoleCode rHam, out HqMapTargetSource sHam);
            CommandAndHqPolicy.ResolveHqMapSquadRoleAndTargetSource(
                false, true, true, false, false, 0, false, false, false, false, false,
                out HqMapNetRoleCode rWp, out HqMapTargetSource sWp);
            Assert("308. ResolveHqMapSquadRoleAndTargetSource keeps role and target source aligned across retreat, flank, standard directive, and mounted vehicles",
                rStd == HqMapNetRoleCode.Advance && sStd == HqMapTargetSource.CurrentTask &&
                rRet == HqMapNetRoleCode.Withdraw && sRet == HqMapTargetSource.CurrentTask &&
                rVeh == HqMapNetRoleCode.Advance && sVeh == HqMapTargetSource.CurrentTask &&
                rHam == HqMapNetRoleCode.Flank && sHam == HqMapTargetSource.NetDirectiveTarget &&
                rWp == HqMapNetRoleCode.Flank && sWp == HqMapTargetSource.FlankWaypointFinal);

            Assert("309. ShouldTreatHqMapTaskAsStale catches disabled, retired-phase, completed clear-area, and expired clear-area tasks",
                CommandAndHqPolicy.ShouldTreatHqMapTaskAsStale(true, false, true, true, true, false, false, false) &&
                CommandAndHqPolicy.ShouldTreatHqMapTaskAsStale(true, true, true, true, false, false, false, false) &&
                CommandAndHqPolicy.ShouldTreatHqMapTaskAsStale(false, true, false, false, true, true, true, false) &&
                CommandAndHqPolicy.ShouldTreatHqMapTaskAsStale(false, true, false, false, true, true, false, true) &&
                !CommandAndHqPolicy.ShouldTreatHqMapTaskAsStale(true, true, true, true, true, false, false, false) &&
                !CommandAndHqPolicy.ShouldTreatHqMapTaskAsStale(false, true, false, false, true, true, false, false));

            Assert("310. Landing craft LVT disembark policy helpers handle dash exemption, elevated deck fan-out, hull surf depth, and stranded sweep",
                CoverAndStancePolicy.ShouldBypassDirectMoveGuardForLandingDash(true, false, 10f, 0f) &&
                CoverAndStancePolicy.ShouldBypassDirectMoveGuardForLandingDash(false, true, 10f, 12f) &&
                !CoverAndStancePolicy.ShouldBypassDirectMoveGuardForLandingDash(false, true, 12f, 12f) &&
                CoverAndStancePolicy.EvaluateLandingCraftFanOutCandidate(2.0f, 0.4f, 0.9f, true, 0.0f, 16f, true) &&
                !CoverAndStancePolicy.EvaluateLandingCraftFanOutCandidate(2.0f, 0.4f, 0.9f, true, 0.0f, 16f, false) &&
                !CoverAndStancePolicy.EvaluateLandingCraftFanOutCandidate(2.0f, -0.7f, 0.9f, true, 0.0f, 16f, true) &&
                CoverAndStancePolicy.ShouldAllowVehicleHullStepOffWaterDepth(true, -0.50f, 0.0f) &&
                !CoverAndStancePolicy.ShouldAllowVehicleHullStepOffWaterDepth(true, -0.90f, 0.0f) &&
                !CoverAndStancePolicy.ShouldAllowVehicleHullStepOffWaterDepth(false, 0.10f, 0.0f) &&
                CoverAndStancePolicy.ShouldAllowVehicleHullStepOffWaterDepth(false, 0.20f, 0.0f) &&
                CoverAndStancePolicy.ShouldForceRecoverStrandedLandingCraftBot(true, 5.5f, true, false, 20f, false) &&
                CoverAndStancePolicy.ShouldForceRecoverStrandedLandingCraftBot(true, 5.5f, false, true, 6.0f, false) &&
                !CoverAndStancePolicy.ShouldForceRecoverStrandedLandingCraftBot(true, 5.5f, false, true, 6.0f, true) &&
                !CoverAndStancePolicy.ShouldForceRecoverStrandedLandingCraftBot(true, 4.0f, true, true, 2.0f, false) &&
                !CoverAndStancePolicy.ShouldForceRecoverStrandedLandingCraftBot(false, 10.0f, true, true, 2.0f, false));
        }

        // 311. ShouldRunMeleeDamageImpactHook (Steam Public d__492 vs 12/31 publicbeta d__523)
        Assert("311. ShouldRunMeleeDamageImpactHook handles stable state 1, beta unlocked states 1/2, and beta locked-on windup gate",
            !CombatAndSupportPolicy.ShouldRunMeleeDamageImpactHook(0, false, false, 10f, 0f) &&
            CombatAndSupportPolicy.ShouldRunMeleeDamageImpactHook(1, false, false, 10f, 0f) &&
            !CombatAndSupportPolicy.ShouldRunMeleeDamageImpactHook(2, false, false, 10f, 0f) &&
            !CombatAndSupportPolicy.ShouldRunMeleeDamageImpactHook(3, false, false, 10f, 0f) &&
            !CombatAndSupportPolicy.ShouldRunMeleeDamageImpactHook(0, true, false, 10f, 0f) &&
            CombatAndSupportPolicy.ShouldRunMeleeDamageImpactHook(1, true, false, 10f, 0f) &&
            CombatAndSupportPolicy.ShouldRunMeleeDamageImpactHook(2, true, false, 10f, 0f) &&
            !CombatAndSupportPolicy.ShouldRunMeleeDamageImpactHook(3, true, false, 10f, 0f) &&
            !CombatAndSupportPolicy.ShouldRunMeleeDamageImpactHook(4, true, false, 10f, 0f) &&
            !CombatAndSupportPolicy.ShouldRunMeleeDamageImpactHook(0, true, true, 10f, 10.2f) &&
            !CombatAndSupportPolicy.ShouldRunMeleeDamageImpactHook(1, true, true, 10f, 10.2f) &&
            CombatAndSupportPolicy.ShouldRunMeleeDamageImpactHook(1, true, true, 10.2f, 10.2f) &&
            CombatAndSupportPolicy.ShouldRunMeleeDamageImpactHook(1, true, true, 10.35f, 10.2f) &&
            CombatAndSupportPolicy.ShouldRunMeleeDamageImpactHook(2, true, true, 10f, 10.2f) &&
            !CombatAndSupportPolicy.ShouldRunMeleeDamageImpactHook(3, true, true, 10.5f, 10.2f) &&
            !CombatAndSupportPolicy.ShouldRunMeleeDamageImpactHook(4, true, true, 10.5f, 10.2f));

        // 312. EvaluateSpacingScatterTerrainHazard
        bool hWalkDown = CoverAndStancePolicy.EvaluateSpacingScatterTerrainHazard(false, 0f, 80f, 82f, 76.5f, 15f, false, out bool wD1, out bool cU1);
        bool hSteepDrop = CoverAndStancePolicy.EvaluateSpacingScatterTerrainHazard(false, 0f, 80f, 82f, 74f, 18f, false, out bool wD2, out bool cU2);
        bool hSteepRatio = CoverAndStancePolicy.EvaluateSpacingScatterTerrainHazard(false, 0f, 80f, 82f, 77f, 5f, false, out _, out _);
        bool hWaterDrop = CoverAndStancePolicy.EvaluateSpacingScatterTerrainHazard(true, 1.0f, 2.5f, 4.0f, 0.9f, 6f, false, out bool wD4, out bool cU4);
        bool hShoreWade = CoverAndStancePolicy.EvaluateSpacingScatterTerrainHazard(true, 1.0f, 1.15f, 2.5f, 1.02f, 4f, false, out _, out _);
        bool hCliffUp = CoverAndStancePolicy.EvaluateSpacingScatterTerrainHazard(false, 0f, 82f, 82f, 92f, 5f, false, out bool wD6, out bool cU6);
        bool hGentleUp = CoverAndStancePolicy.EvaluateSpacingScatterTerrainHazard(false, 0f, 82f, 82f, 92f, 15f, false, out _, out _);
        bool hUnderUp = CoverAndStancePolicy.EvaluateSpacingScatterTerrainHazard(false, 0f, 85f, 85f, 89f, 12f, true, out bool wD8, out bool cU8);
        Assert("312. CoverAndStancePolicy.EvaluateSpacingScatterTerrainHazard distinguishes walkable slopes from cliffs, ravines, roofs, and water drops",
            !hWalkDown && !wD1 && !cU1 &&
            hSteepDrop && !wD2 && !cU2 &&
            hSteepRatio &&
            hWaterDrop && wD4 && !cU4 &&
            !hShoreWade &&
            hCliffUp && !wD6 && cU6 &&
            !hGentleUp &&
            hUnderUp && !wD8 && cU8);

        // 313. IsNaturalRockOrCliffName
        Assert("313. CoverAndStancePolicy.IsNaturalRockOrCliffName matches volcanic rock/cliff names without blocking stone bridges",
            CoverAndStancePolicy.IsNaturalRockOrCliffName("iwo_rock_03") &&
            CoverAndStancePolicy.IsNaturalRockOrCliffName("cliff_face") &&
            CoverAndStancePolicy.IsNaturalRockOrCliffName("lava_boulder") &&
            CoverAndStancePolicy.IsNaturalRockOrCliffName("cave_arch") &&
            CoverAndStancePolicy.IsNaturalRockOrCliffName("crater_rim") &&
            CoverAndStancePolicy.IsNaturalRockOrCliffName("volcanic_ridge") &&
            CoverAndStancePolicy.IsNaturalRockOrCliffName("hill_slope") &&
            CoverAndStancePolicy.IsNaturalRockOrCliffName("mountain_wall") &&
            CoverAndStancePolicy.IsNaturalRockOrCliffName("ridge_01") &&
            !CoverAndStancePolicy.IsNaturalRockOrCliffName("stone_bridge") &&
            !CoverAndStancePolicy.IsNaturalRockOrCliffName("footbridge") &&
            !CoverAndStancePolicy.IsNaturalRockOrCliffName("concrete_arch") &&
            !CoverAndStancePolicy.IsNaturalRockOrCliffName("") &&
            !CoverAndStancePolicy.IsNaturalRockOrCliffName(null));

        // 314. IsWalkableHillsideBoundChord
        Assert("314. CoverAndStancePolicy.IsWalkableHillsideBoundChord allows moderate slopes and rejects sheer cliffs and midpoint steps",
            CoverAndStancePolicy.IsWalkableHillsideBoundChord(8f, 0f, false, 0f, 0f) &&
            CoverAndStancePolicy.IsWalkableHillsideBoundChord(10f, 5f, true, 0.80f, 2.5f) &&
            !CoverAndStancePolicy.IsWalkableHillsideBoundChord(0.4f, 0.1f, false, 0f, 0f) &&
            !CoverAndStancePolicy.IsWalkableHillsideBoundChord(10f, 19f, true, 0.90f, 9.5f) &&
            !CoverAndStancePolicy.IsWalkableHillsideBoundChord(10f, 5f, false, 0f, 0f) &&
            !CoverAndStancePolicy.IsWalkableHillsideBoundChord(10f, 5f, true, 0.45f, 2.5f) &&
            !CoverAndStancePolicy.IsWalkableHillsideBoundChord(10f, 5f, true, 0.80f, 4.8f));

        // 315. ShouldTriggerHillsideClimbStall
        Assert("315. CoverAndStancePolicy.ShouldTriggerHillsideClimbStall detects prolonged cliff-base pacing without false positives",
            CoverAndStancePolicy.ShouldTriggerHillsideClimbStall(15f, 14f, 82f, 83.5f, 40f * 40f, 37f * 37f) &&
            !CoverAndStancePolicy.ShouldTriggerHillsideClimbStall(7f, 20f, 82f, 82f, 40f * 40f, 40f * 40f) &&
            !CoverAndStancePolicy.ShouldTriggerHillsideClimbStall(15f, 12f, 82f, 82f, 40f * 40f, 40f * 40f) &&
            !CoverAndStancePolicy.ShouldTriggerHillsideClimbStall(15f, 20f, 82f, 85.2f, 40f * 40f, 40f * 40f) &&
            !CoverAndStancePolicy.ShouldTriggerHillsideClimbStall(15f, 20f, 82f, 83f, 40f * 40f, 32f * 32f));

        // 316. ShouldYieldBoundToAStarDetour (4-arg overload)
        Assert("316. CombatAndSupportPolicy.ShouldYieldBoundToAStarDetour yields earlier at 28 deg when A* climbs >=6m uphill",
            CombatAndSupportPolicy.ShouldYieldBoundToAStarDetour(true, 5f, 0f, false) &&
            CombatAndSupportPolicy.ShouldYieldBoundToAStarDetour(false, 32f, 8f, true) &&
            !CombatAndSupportPolicy.ShouldYieldBoundToAStarDetour(false, 25f, 8f, true) &&
            !CombatAndSupportPolicy.ShouldYieldBoundToAStarDetour(false, 32f, 8f, false) &&
            !CombatAndSupportPolicy.ShouldYieldBoundToAStarDetour(false, 32f, 2f, true) &&
            CombatAndSupportPolicy.ShouldYieldBoundToAStarDetour(false, 52f, 2f, true));

        // 317. ShouldRejectHillsideWideFlankWaypoint & ShouldEvaluateSquadHillsideStall
        Assert("317. CommandAndHqPolicy hillside flank and B4 stall helpers guard ramp pullbacks and cliff-base objectives",
            CommandAndHqPolicy.ShouldRejectHillsideWideFlankWaypoint(85f, 85f, 80f, 84f, 60f, true) &&
            CommandAndHqPolicy.ShouldRejectHillsideWideFlankWaypoint(92f, 108f, 60f, 87f, 55f, false) &&
            CommandAndHqPolicy.ShouldRejectHillsideWideFlankWaypoint(84f, 108f, 90f, 90f, 40f, false) &&
            CommandAndHqPolicy.ShouldRejectHillsideWideFlankWaypoint(85f, 108f, 70f, 85.5f, 55f, false) &&
            !CommandAndHqPolicy.ShouldRejectHillsideWideFlankWaypoint(85f, 85f, 80f, 83f, 55f, false) &&
            !CommandAndHqPolicy.ShouldRejectHillsideWideFlankWaypoint(85f, 108f, 70f, 98f, 55f, false) &&
            CommandAndHqPolicy.ShouldEvaluateSquadHillsideStall(35f, 0f) &&
            !CommandAndHqPolicy.ShouldEvaluateSquadHillsideStall(25f, 0f) &&
            CommandAndHqPolicy.ShouldEvaluateSquadHillsideStall(20f, 24f) &&
            !CommandAndHqPolicy.ShouldEvaluateSquadHillsideStall(9f, 24f));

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
