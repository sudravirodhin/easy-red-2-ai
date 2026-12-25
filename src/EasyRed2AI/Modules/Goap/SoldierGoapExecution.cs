using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    public static partial class VeteranAndTacticsPatches
    {
        // =====================================================================
        // Tier 1: Individual Bot 32-Bit WorldState & Bounded 2-Step GOAP Planner
        // =====================================================================
        internal static bool HasActiveGoapCoverLock(IntPtr soldierPtr, float now)
        {
            return AiCore.TryGetSoldierHandles(soldierPtr, out AiCore.SoldierFastHandles h) &&
                   h.Goap.Plan.LockUnitCoverChange &&
                   now < h.Goap.Plan.PlanExpireTime;
        }

        internal static bool IsInIndividualOrGoapFallback(IntPtr soldierPtr, float now)
        {
            if (!AiCore.TryGetSoldierHandles(soldierPtr, out AiCore.SoldierFastHandles h))
                return false;

            if (h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.EmergencyFallback &&
                now < h.MoveOverride.ExpireTime)
            {
                return true;
            }

            if (now < h.Goap.Plan.PlanExpireTime && h.Goap.Plan.IsEvacuatingBailedCrew)
                return true;

            if (h.Emergent.HasDecision &&
                (h.Emergent.CurrentDecision.Step0 == EmergentEngine.EmergentActionId.FallbackRegroup ||
                 (h.Emergent.CurrentDecision.Step0 == EmergentEngine.EmergentActionId.PopSmoke &&
                  h.Emergent.CurrentDecision.Step1 == EmergentEngine.EmergentActionId.FallbackRegroup)))
            {
                return true;
            }

            return false;
        }

        internal static bool TryGetProtectedBotMoveOverride(IntPtr soldierPtr, float now, out Vector3 overrideDest)
        {
            overrideDest = Vector3.zero;
            if (!AiCore.TryGetSoldierHandles(soldierPtr, out AiCore.SoldierFastHandles h))
                return false;

            if (h.MoveOverride.Kind != AiCore.BotMoveOverrideKind.None && now < h.MoveOverride.ExpireTime)
            {
                if (h.MoveOverride.Kind != AiCore.BotMoveOverrideKind.CasualtyDrag ||
                    (now < h.Goap.CasualtyDrag.DragEndTime &&
                     h.Goap.CasualtyDrag.Patient != null &&
                     !h.Goap.CasualtyDrag.Patient.IsDead))
                {
                    overrideDest = h.MoveOverride.Dest;
                    return true;
                }
            }

            if (h.Goap.Plan.HasMoveOverride && now < h.Goap.Plan.PlanExpireTime)
            {
                overrideDest = h.Goap.Plan.MoveOverrideDest;
                return true;
            }

            return false;
        }

        private static void ExecuteGoapSeekEmergencyCover(SoldierAI ai, Soldier soldier, Squad sq, AiCore.SoldierFastHandles shGoap, ref SquadBlackboard board, ref BotGoapPlan plan, bool onNarrowBridge, bool bandageUnsafeUnderFire, bool armorThreatClose, float suppression, Vector3 myPos, float now)
        {
            if (AiCore.ShouldBotYieldCoverForVehicleRepairOrReboard(shGoap, soldier, now))
                return;

            bool inMultiSidedOrIndoors = IsPositionInMultiSidedOrIndoorShelter(myPos, out bool isIndoorRoofed, out _);
            bool underShelling = TryGetActiveEnemyShellingPocket(soldier.faction, myPos, now, out _, out _);
            if (TrySeekNearbyCover(ai, soldier))
            {
                plan.LockUnitCoverChange = true;
                if (soldier.IsOnCover())
                {
                    bool dropProneCov = !onNarrowBridge &&
                                        ((!ai.HasEnemyAndCanFireAtHim && (isIndoorRoofed || inMultiSidedOrIndoors || underShelling || suppression >= 58f)) ||
                                         ShouldBotChooseOrStayProneForSafety(
                                             ai, soldier, shGoap,
                                             inCoverOrShelteredWall: true,
                                             hasClearProneLof: !ai.HasEnemyAndCanFireAtHim,
                                             hasVisibleEnemy: ai.HasEnemyAndCanFireAtHim,
                                             enemyDist: ai.distFromTarget,
                                             suppression: suppression,
                                             enemyPlaneOverhead: false,
                                             wantsToMoveOrWinPush: false,
                                             now: now));
                    SoldierPose coverPose = dropProneCov ? SoldierPose.Prone : SoldierPose.Crouch;
                    SetBotPose(ai, soldier, coverPose, priority: SoldierStancePriority.ArmorOrSuppressionDuck);
                }
                else
                {
                    Vector3 covPos = (soldier.HasDestinationAssigned && soldier.targetDestination != null)
                        ? soldier.targetDestination.GetCoverPosition()
                        : GetActualMoveEndpoint(ai, soldier);
                    float covDistSq = (covPos - myPos).sqrMagnitude;
                    float covDist = Mathf.Sqrt(covDistSq);
                    bool holdPin = shGoap != null &&
                                   CoverAndStancePolicy.ShouldHoldPinnedProneSuppression(
                                       soldier.m_pose == SoldierPose.Prone,
                                       soldier.IsOnCover(),
                                       onNarrowBridge,
                                       soldier.isBleeding,
                                       armorThreatClose,
                                       suppression,
                                       covDist,
                                       now,
                                       shGoap.Stance.PinnedProneUntil);
                    if (holdPin)
                    {
                        plan.HasMoveOverride = false;
                        if (AiCore.CanBotMoveAutonomously(soldier))
                            ai.Stop(false);
                        SetBotPose(ai, soldier, SoldierPose.Prone, priority: SoldierStancePriority.ArmorOrSuppressionDuck);
                    }
                    else
                    {
                        plan.HasMoveOverride = covDistSq > 1.8f * 1.8f;
                        plan.MoveOverrideDest = covPos;
                        if (shGoap != null && covDistSq > 1.8f * 1.8f)
                        {
                            bool hasIntactCov = AiCore.ResolveTargetDestination(shGoap) == AiCore.CachedDestKind.CombatCover;
                            float noProneDur = CoverAndStancePolicy.ComputeCoverDashNoProneSeconds(covDist, hasIntactCov);
                            if (noProneDur > 0f)
                                shGoap.Stance.NoProneUntil = AiCore.Max(shGoap.Stance.NoProneUntil, now + noProneDur);
                        }
                        if (soldier.m_pose == SoldierPose.Prone && covDistSq > 1.8f * 1.8f)
                            SetBotPose(ai, soldier, SoldierPose.Crouch, true, priority: SoldierStancePriority.ArmorOrSuppressionDuck);
                        ApplyDesiredMovingPose(ai, soldier, covDistSq, suppression);
                    }
                }
            }
            else
            {
                bool alreadyMovingToShelter = HasActiveEscapeOrMoveIntent(ai, soldier, shGoap, now);
                // Open-field / indoor / trench fallback so SeekEmergencyCover is never a no-op!
                if (soldier.isBleeding && !bandageUnsafeUnderFire && !alreadyMovingToShelter)
                {
                    if (AiCore.CanBotMoveAutonomously(soldier))
                        ai.Stop(true);
                    SetBotPose(ai, soldier, onNarrowBridge ? SoldierPose.Crouch : GetPreferredBandagePose(soldier, shGoap, now), true, priority: SoldierStancePriority.BandagingOrStabilize);
                }
                else if (inMultiSidedOrIndoors && !onNarrowBridge)
                {
                    // Already inside a building or multi-sided trench/crater: stay sheltered inside and drop low!
                    if (ai.IsMoving())
                    {
                        if ((GetActualMoveEndpoint(ai, soldier) - myPos).sqrMagnitude <= 2.0f * 2.0f &&
                            AiCore.CanBotMoveAutonomously(soldier))
                        {
                            ai.Stop(false);
                        }
                    }
                    if (shGoap != null)
                        shGoap.Stance.LocalCoverProtectedUntil = now + 4.5f;
                    plan.LockUnitCoverChange = true;
                    bool dropProneShelter = !alreadyMovingToShelter &&
                                            ((!ai.HasEnemyAndCanFireAtHim && (underShelling || suppression >= 62f)) ||
                                             ShouldBotChooseOrStayProneForSafety(
                                                 ai, soldier, shGoap,
                                                 inCoverOrShelteredWall: true,
                                                 hasClearProneLof: !ai.HasEnemyAndCanFireAtHim,
                                                 hasVisibleEnemy: ai.HasEnemyAndCanFireAtHim,
                                                 enemyDist: ai.distFromTarget,
                                                 suppression: suppression,
                                                 enemyPlaneOverhead: false,
                                                 wantsToMoveOrWinPush: false,
                                                 now: now)) &&
                                            (shGoap == null || now >= shGoap.Stance.NoProneUntil);
                    SoldierPose shelterPose = dropProneShelter ? SoldierPose.Prone : SoldierPose.Crouch;
                    SetBotPose(ai, soldier, shelterPose, soldier.m_pose == SoldierPose.Idle && (suppression >= 25f || underShelling || soldier.isBleeding), priority: SoldierStancePriority.ArmorOrSuppressionDuck);
                    plan.PlanExpireTime = Mathf.Min(plan.PlanExpireTime, now + 2.4f);
                }
                else
                {
                    Vector3 openThreatDir = GetEffectiveThreatDirection(soldier, sq, myPos, board.ThreatDirection);
                    bool scatterOffCooldown = shGoap == null || now >= shGoap.Goap.NextOpenScatterTime;
                    bool tooFarBehindSquad = false;
                    if (!soldier.IsSquadLeader() && sq != null)
                    {
                        if (sq.Leader != null && sq.Leader.IsAlive && sq.Leader.transform != null)
                            tooFarBehindSquad = (myPos - sq.Leader.transform.position).sqrMagnitude > 22.0f * 22.0f;
                        else if (board.AliveMemberCount >= 2)
                            tooFarBehindSquad = (myPos - board.SquadCenter).sqrMagnitude > 26.0f * 26.0f;
                    }
                    bool immediatePersonalDanger =
                        soldier.isBleeding ||
                        suppression >= 18.0f ||
                        armorThreatClose ||
                        (ai.HasEnemyAndCanFireAtHim && ai.distFromTarget <= 35.0f);

                    string openFac = AiCore.GetCachedFaction(soldier);
                    bool openRetreatsOn = ModCompat.IsEnabled(VisionConfig.EnableTacticalRetreatsAndRegroup, CompatYieldFlags.TacticalRetreatsAndRegroup);
                    bool openAmphibInv = AiCore.IsAmphibiousBeachheadInvader(openFac, myPos);
                    bool useLateralScatter = CoverAndStancePolicy.ShouldSuppressRearwardFallback(openRetreatsOn, openAmphibInv, armorThreatClose);
                    Vector3 openScatterPos = myPos;
                    CombatCover openScatterCover = null;
                    if (AiCore.CanBotMoveAutonomously(soldier) &&
                        !onNarrowBridge &&
                        scatterOffCooldown &&
                        (!tooFarBehindSquad || immediatePersonalDanger) &&
                        (useLateralScatter
                            ? TryComputeLateralAdvanceScatterPosition(soldier, sq, myPos, openThreatDir, 4.5f, 8.5f, out openScatterPos, out openScatterCover)
                            : TryComputeTacticalFallbackPosition(soldier, sq, myPos, myPos + openThreatDir * 20.0f, 6.0f, 10.5f, out openScatterPos, out openScatterCover)))
                    {
                        bool assignedScatter = openScatterCover != null &&
                                               AiCore.AssignBotCoverOrDestination(ai, soldier, openScatterCover.Cast<AiDestination>());
                        if (!assignedScatter)
                        {
                            DestinationWithoutCover openDest = new DestinationWithoutCover(openScatterPos, SoldierPose.Crouch);
                            assignedScatter = AiCore.AssignBotCoverOrDestination(ai, soldier, openDest.Cast<AiDestination>());
                        }
                        if (assignedScatter)
                        {
                            Vector3 finalScatterPos = openScatterCover != null ? openScatterCover.GetCoverPosition() : openScatterPos;
                            if (shGoap != null)
                            {
                                shGoap.Stance.LocalCoverProtectedUntil = now + 4.2f;
                                shGoap.Goap.NextOpenScatterTime = now + 16.0f;
                            }
                            plan.LockUnitCoverChange = true;
                            plan.HasMoveOverride = true;
                            plan.MoveOverrideDest = finalScatterPos;
                            float scatterSq = (finalScatterPos - myPos).sqrMagnitude;
                            float scatterDist = Mathf.Sqrt(scatterSq);
                            bool holdPinScatter = shGoap != null &&
                                                  CoverAndStancePolicy.ShouldHoldPinnedProneSuppression(
                                                      soldier.m_pose == SoldierPose.Prone,
                                                      soldier.IsOnCover(),
                                                      onNarrowBridge,
                                                      soldier.isBleeding,
                                                      armorThreatClose,
                                                      suppression,
                                                      scatterDist,
                                                      now,
                                                      shGoap.Stance.PinnedProneUntil);
                            if (holdPinScatter)
                            {
                                plan.HasMoveOverride = false;
                                if (AiCore.CanBotMoveAutonomously(soldier))
                                    ai.Stop(false);
                                SetBotPose(ai, soldier, SoldierPose.Prone, priority: SoldierStancePriority.ArmorOrSuppressionDuck);
                            }
                            else
                            {
                                if (soldier.m_pose == SoldierPose.Prone && scatterSq > 1.8f * 1.8f)
                                    SetBotPose(ai, soldier, SoldierPose.Crouch, true, priority: SoldierStancePriority.ArmorOrSuppressionDuck);
                                ApplyDesiredMovingPose(ai, soldier, scatterSq, suppression);
                                GoapPlansExecutedCount++;
                            }
                        }
                    }
                    else if (alreadyMovingToShelter)
                    {
                        Vector3 activeEnd = GetActualMoveEndpoint(ai, soldier);
                        float activeDistSq = (activeEnd - myPos).sqrMagnitude;
                        bool holdPinActive = shGoap != null &&
                                             CoverAndStancePolicy.ShouldHoldPinnedProneSuppression(
                                                 soldier.m_pose == SoldierPose.Prone,
                                                 soldier.IsOnCover(),
                                                 onNarrowBridge,
                                                 soldier.isBleeding,
                                                 armorThreatClose,
                                                 suppression,
                                                 Mathf.Sqrt(activeDistSq),
                                                 now,
                                                 shGoap.Stance.PinnedProneUntil);
                        if (holdPinActive)
                        {
                            if (AiCore.CanBotMoveAutonomously(soldier))
                                ai.Stop(false);
                            SetBotPose(ai, soldier, SoldierPose.Prone, priority: SoldierStancePriority.ArmorOrSuppressionDuck);
                        }
                        else
                        {
                            if (soldier.m_pose == SoldierPose.Prone && activeDistSq > 1.8f * 1.8f)
                                SetBotPose(ai, soldier, SoldierPose.Crouch, true, priority: SoldierStancePriority.ArmorOrSuppressionDuck);
                            ApplyDesiredMovingPose(ai, soldier, activeDistSq, suppression);
                        }
                    }
                    else
                    {
                        bool dropProneOpen = !onNarrowBridge &&
                                             (((underShelling || suppression >= 62f) && (!ai.HasEnemyAndCanFireAtHim || suppression >= 72f)) ||
                                              ShouldBotChooseOrStayProneForSafety(
                                                  ai, soldier, shGoap,
                                                  inCoverOrShelteredWall: false,
                                                  hasClearProneLof: !ai.HasEnemyAndCanFireAtHim,
                                                  hasVisibleEnemy: ai.HasEnemyAndCanFireAtHim,
                                                  enemyDist: ai.distFromTarget,
                                                  suppression: suppression,
                                                  enemyPlaneOverhead: false,
                                                  wantsToMoveOrWinPush: false,
                                                  now: now)) &&
                                             (shGoap == null || now >= shGoap.Stance.NoProneUntil);
                        SoldierPose dropPose = dropProneOpen ? SoldierPose.Prone : SoldierPose.Crouch;
                        if (dropPose == SoldierPose.Prone && shGoap != null && !onNarrowBridge && suppression >= 42.0f)
                        {
                            float pinCovDist = shGoap.Stance.CachedUnderFireCoverDist > 0f ? shGoap.Stance.CachedUnderFireCoverDist : 99f;
                            float pinDur = CoverAndStancePolicy.ComputePinnedProneHoldSeconds(suppression, pinCovDist);
                            if (pinDur > 0f)
                                shGoap.Stance.PinnedProneUntil = AiCore.Max(shGoap.Stance.PinnedProneUntil, now + pinDur);
                        }
                        SetBotPose(ai, soldier, dropPose, soldier.m_pose == SoldierPose.Idle && (suppression >= 25f || underShelling || soldier.isBleeding), priority: SoldierStancePriority.ArmorOrSuppressionDuck);
                        plan.PlanExpireTime = Mathf.Min(plan.PlanExpireTime, now + 1.8f);
                    }
                }
            }
        }

        private static void ExecuteGoapThrowSmokeScreen(SoldierAI ai, Soldier soldier, Squad sq, IntPtr ptr, AiCore.SoldierFastHandles shGoap, ref SquadBlackboard board, ref BotGoapPlan plan, float suppression, float dist, Vector3 myPos, float now, bool isEmergencyScreen = false)
        {
            bool smokeThrown = false;
            float nextSmkThrow = shGoap != null ? shGoap.Goap.NextSmokeGrenadeTime : 0f;
            Vector3 smokeTargetPos = Vector3.zero;
            Spottable smokePrimaryTarget = null;
            bool hasGroundSmokeThreat = false;
            if (board.HasActiveThreat &&
                (board.PrimaryTarget == null || !board.PrimaryTarget.IsAirVehicle()))
            {
                smokeTargetPos = board.ThreatPosition;
                smokePrimaryTarget = board.PrimaryTarget;
                hasGroundSmokeThreat = true;
            }
            else if (ai != null &&
                     ai.visibleTarget != null &&
                     !ai.visibleTarget.IsAirVehicle() &&
                     AiCore.TryGetSpottableCenter(ai.visibleTarget, out Vector3 visSmokePos))
            {
                smokeTargetPos = visSmokePos;
                smokePrimaryTarget = ai.visibleTarget;
                hasGroundSmokeThreat = true;
            }

            if (soldier.inventory != null &&
                !soldier.isInHandsAnimation &&
                !soldier.isInBodyAnimation &&
                now > soldier.throw_end_time + 5.0f &&
                hasGroundSmokeThreat &&
                (now >= nextSmkThrow || nextSmkThrow - now > 60.0f) &&
                (now >= board.SmokeActiveUntil || board.SmokeActiveUntil - now > 60.0f || (smokeTargetPos - board.LastSmokeTargetPos).sqrMagnitude > 18f * 18f))
            {
                VirtualItem smokeItem = AiCore.FindNonLethalSmokeInInventory(soldier.inventory);
                if (smokeItem != null)
                {
                    float dToThreat = Vector3.Distance(myPos, smokeTargetPos);
                    float maxSmokeThreatDist = CombatAndSupportPolicy.GetMaxTacticalSmokeThreatDist(board.IsDefendingObjective, soldier.IsOnCover());
                    if (dToThreat >= 12f && dToThreat <= maxSmokeThreatDist)
                    {
                        bool isDefendingPos = IsSoldierDefendingPosition(soldier, shGoap, myPos, now, out _, out _, out _);
                        string fac = shGoap != null ? AiCore.GetCachedFaction(shGoap, now) : soldier.faction;
                        bool isRetreating = IsInIndividualOrGoapFallback(ptr, now) || (sq != null && sq.Pointer != IntPtr.Zero && IsSquadActivelyRetreating(sq.Pointer, now));
                        bool isBleedingExposed = soldier.isBleeding && !soldier.IsOnCover();
                        bool isScreeningCasualty = isEmergencyScreen || HasFriendlyInjuredInOpenNear(fac, myPos, 18.0f);
                        bool isUncounterableArmor = smokePrimaryTarget != null && smokePrimaryTarget.IsWheeledVehicleOrTank() && dToThreat <= 45.0f && !HasUsableAntiTankCapability(soldier);
                        bool isEmergencyOrRescue = isEmergencyScreen || isRetreating || isBleedingExposed || isScreeningCasualty;

                        if (CombatAndSupportPolicy.ShouldAllowDefenderTacticalSmoke(
                                isDefendingPosition: isDefendingPos,
                                isRetreatingOrFallback: isRetreating,
                                isBleedingExposedNoCover: isBleedingExposed,
                                isScreeningCasualtyOrMedic: isScreeningCasualty,
                                isUncounterableCloseArmor: isUncounterableArmor,
                                isCoveringOpenCrossingToObjective: !isDefendingPos && !soldier.IsOnCover()) &&
                            TryThrowTacticalSmokeToward(soldier, smokeItem, smokeTargetPos, smokePrimaryTarget, isDefensive: isEmergencyOrRescue, now, isEmergencyRescueOrRetreat: isEmergencyOrRescue))
                        {
                            if (shGoap != null)
                                shGoap.Goap.NextSmokeGrenadeTime = now + 32.0f;
                            board.SmokeActiveUntil = now + 22.0f;
                            board.LastSmokeTargetPos = smokeTargetPos;
                            board.Suppressor0Ptr = ptr;
                            board.SuppressHoldUntil = now + 6.5f;
                            GoapSmokeScreensCount++;
                            GoapPlansExecutedCount++;
                            smokeThrown = true;
                            TrySayTacticalVoice(soldier, sq, VoiceManager.VoiceClip.keepYourHeadDown, 0.1f);
                            if (VisionConfig.DebugLogging.Value)
                            {
                                AiCore.LogDebug(
                                    "GoapSmoke",
                                    $"{soldier.faction} {GetPersonality(soldier)} threw smoke screen (def={isDefendingPos}, emerg={isEmergencyOrRescue}, {dToThreat:F0}m).",
                                    3.0f);
                            }
                        }
                    }
                }
            }

            if (!smokeThrown)
            {
                plan.PlanExpireTime = 0f;
                if (shGoap != null && shGoap.Goap.NextSmokeGrenadeTime < now + 4.0f)
                    shGoap.Goap.NextSmokeGrenadeTime = now + 4.0f;
            }
        }

        private static void ExecuteGoapHoldOverwatchOrSuppress(SoldierAI ai, Soldier soldier, Squad sq, IntPtr ptr, AiCore.SoldierFastHandles shGoap, ref SquadBlackboard board, ref BotGoapPlan plan, float dist, Vector3 myPos, float now)
        {
            bool hasRealPinningFire = board.HasActiveThreat && CanDeliverSuppressiveFireTowardPoint(ai, soldier, board.ThreatPosition, board.PrimaryTarget, now);

            if (hasRealPinningFire)
            {
                if (board.Suppressor0Ptr == IntPtr.Zero || board.Suppressor0Ptr == ptr)
                    board.Suppressor0Ptr = ptr;
                else if (board.Suppressor1Ptr == IntPtr.Zero || board.Suppressor1Ptr == ptr)
                    board.Suppressor1Ptr = ptr;

                board.SuppressHoldUntil = Mathf.Max(board.SuppressHoldUntil, now + 3.2f);
            }
            else
            {
                // Prevent "phantom pinning": never broadcast AllyPinningThreat from behind a blind wall!
                if (board.Suppressor0Ptr == ptr)
                    board.Suppressor0Ptr = IntPtr.Zero;
                if (board.Suppressor1Ptr == ptr)
                    board.Suppressor1Ptr = IntPtr.Zero;
                plan.PlanExpireTime = Mathf.Min(plan.PlanExpireTime, now + 0.85f);
                return;
            }

            if (!ai.IsMoving() && shGoap != null)
            {
                if (soldier.m_pose == SoldierPose.Idle &&
                    !soldier.UsingBipod() &&
                    HasClearLineOfFireFromCrouch(soldier, board.ThreatPosition + Vector3.up * 0.45f, Vector3.Distance(myPos, board.ThreatPosition)))
                {
                    SetBotPose(ai, soldier, SoldierPose.Crouch, priority: SoldierStancePriority.TacticalCoverOrCombat);
                }
                if (now >= shGoap.Combat.NextBoundingHoldCountTime)
                {
                    shGoap.Combat.NextBoundingHoldCountTime = now + 5.0f;
                    GoapPlansExecutedCount++;
                    TrySayTacticalVoice(soldier, sq, VoiceManager.VoiceClip.coveringFire, 0.15f);
                }
            }
        }

        internal static bool HasClaimableFlankCover(Soldier soldier, IntPtr ptr, in SquadBlackboard board, out CombatCover chosenCover, out bool isLeft)
        {
            chosenCover = null;
            isLeft = false;
            if (soldier == null)
                return false;

            string myFac = AiCore.GetCachedFaction(soldier);
            float now = AiCore.FastTime;
            var unreachable = soldier.nonReachableCovers;
            if (board.FlankLeftCover != null &&
                AiCore.IsCombatCoverIntact(board.FlankLeftCover) &&
                !board.FlankLeftCover.IsCoverOccupied(myFac) &&
                !CoverAndStancePolicy.CoverReservations.IsReservedByOther(board.FlankLeftCover.Pointer, ptr, now) &&
                (board.FlankerLeftPtr == IntPtr.Zero || board.FlankerLeftPtr == ptr) &&
                (unreachable == null || !unreachable.Contains(board.FlankLeftCover.Cast<AiDestination>())))
            {
                chosenCover = board.FlankLeftCover;
                isLeft = true;
                return true;
            }
            if (board.FlankRightCover != null &&
                AiCore.IsCombatCoverIntact(board.FlankRightCover) &&
                !board.FlankRightCover.IsCoverOccupied(myFac) &&
                !CoverAndStancePolicy.CoverReservations.IsReservedByOther(board.FlankRightCover.Pointer, ptr, now) &&
                (board.FlankerRightPtr == IntPtr.Zero || board.FlankerRightPtr == ptr) &&
                (unreachable == null || !unreachable.Contains(board.FlankRightCover.Cast<AiDestination>())))
            {
                chosenCover = board.FlankRightCover;
                isLeft = false;
                return true;
            }
            return false;
        }

        internal static bool HasClaimableFlankCover(Soldier soldier, IntPtr ptr, in SquadBlackboard board)
            => HasClaimableFlankCover(soldier, ptr, in board, out _, out _);

        private static void ExecuteGoapMoveToFlankCover(SoldierAI ai, Soldier soldier, Squad sq, IntPtr ptr, AiCore.SoldierFastHandles shGoap, ref SquadBlackboard board, ref BotGoapPlan plan, float suppression, Vector3 myPos, float now)
        {
            if (HasClaimableFlankCover(soldier, ptr, in board, out CombatCover chosenCover, out bool claimedLeft))
            {
                if (claimedLeft)
                    board.FlankerLeftPtr = ptr;
                else
                    board.FlankerRightPtr = ptr;
            }

            if (chosenCover != null)
            {
                Vector3 chosenPos = chosenCover.GetCoverPosition();
                if (AiCore.IsBlindSmokePathHighRisk(shGoap, myPos, chosenPos, now, false, false, 0f, out _))
                {
                    plan.PlanExpireTime = 0f;
                    return;
                }
                float flankDistSq = (chosenPos - myPos).sqrMagnitude;
                bool stealthFlank = !soldier.IsSpotted &&
                                    suppression < 15f &&
                                    !VisionPatches.HasFiredRecently(soldier, 4.0f) &&
                                    (shGoap == null || now >= shGoap.Vision.UnderFireUntil) &&
                                    (sq == null || !sq.IsEnemyAwareOfThisSquad);
                if (stealthFlank)
                {
                    bool nightDark = VisionConfig.EnableRealisticNightDarkness != null &&
                                     VisionConfig.EnableRealisticNightDarkness.Value &&
                                     AiCore.NightDarkness01 >= 0.35f;
                    SoldierPersonality fp = GetPersonality(soldier);
                    stealthFlank =
                        (nightDark && flankDistSq <= 42f * 42f) ||
                        (flankDistSq <= 24f * 24f && board.HasActiveThreat && (board.ThreatPosition - myPos).sqrMagnitude <= 38f * 38f) ||
                        ((fp == SoldierPersonality.Marksman_Stalker || fp == SoldierPersonality.AT_Ambusher) &&
                         (sq == null || !sq.IsEnemyAwareOfThisSquad) &&
                         flankDistSq <= 30f * 30f);
                }
                if (stealthFlank && shGoap != null)
                    shGoap.Stance.StealthCrouchUntil = Mathf.Max(shGoap.Stance.StealthCrouchUntil, now + 4.5f);

                board.FlankUntil = Mathf.Max(board.FlankUntil, now + 6.5f);
                plan.LockUnitCoverChange = true;
                plan.PlanExpireTime = now + 6.5f;
                if (shGoap != null)
                    shGoap.Stance.LocalCoverProtectedUntil = now + 6.5f;

                if (soldier.targetDestination == null || soldier.targetDestination.Pointer != chosenCover.Pointer)
                {
                    if (shGoap == null || now >= shGoap.Goap.NextFlankCoverAssignTime)
                    {
                        if (shGoap != null)
                            shGoap.Goap.NextFlankCoverAssignTime = now + 5.5f;
                        if (!AiCore.AssignBotCoverOrDestination(ai, soldier, chosenCover.Cast<AiDestination>()))
                        {
                            if (claimedLeft)
                            {
                                if (board.FlankerLeftPtr == ptr)
                                    board.FlankerLeftPtr = IntPtr.Zero;
                                board.FlankLeftCover = null;
                            }
                            else
                            {
                                if (board.FlankerRightPtr == ptr)
                                    board.FlankerRightPtr = IntPtr.Zero;
                                board.FlankRightCover = null;
                            }
                            plan.LockUnitCoverChange = false;
                            if (shGoap != null)
                                shGoap.Stance.LocalCoverProtectedUntil = 0f;
                            plan.PlanExpireTime = 0f;
                            return;
                        }
                        plan.HasMoveOverride = flankDistSq > 1.8f * 1.8f;
                        plan.MoveOverrideDest = chosenPos;
                        if (soldier.m_pose == SoldierPose.Prone && flankDistSq > 1.8f * 1.8f)
                            SetBotPose(ai, soldier, SoldierPose.Crouch, true, priority: SoldierStancePriority.TacticalCoverOrCombat);
                        ApplyDesiredMovingPose(ai, soldier, flankDistSq, suppression, stealthFlank);
                        if (shGoap != null)
                            shGoap.Emergent.NextPlanTime = Mathf.Max(shGoap.Emergent.NextPlanTime, now + 4.5f);
                        GoapPinAndFlankCount++;
                        GoapPlansExecutedCount++;
                        TrySayTacticalVoice(soldier, sq, VoiceManager.VoiceClip.imMoving, 0.25f);
                        if (VisionConfig.DebugLogging.Value)
                        {
                            AiCore.LogDebug("GoapPinFlank", $"{soldier.faction} {GetPersonality(soldier)} flanking pinned enemy to lateral cover.", 3.0f);
                        }
                    }
                    else
                    {
                        plan.PlanExpireTime = 0f;
                    }
                }
                else if (soldier.IsOnCover())
                {
                    plan.PlanExpireTime = Mathf.Min(plan.PlanExpireTime, now + 0.35f);
                }
                else
                {
                    plan.HasMoveOverride = flankDistSq > 1.8f * 1.8f;
                    plan.MoveOverrideDest = chosenPos;
                    if (soldier.m_pose == SoldierPose.Prone && flankDistSq > 1.8f * 1.8f)
                        SetBotPose(ai, soldier, SoldierPose.Crouch, true, priority: SoldierStancePriority.TacticalCoverOrCombat);
                    ApplyDesiredMovingPose(ai, soldier, flankDistSq, suppression, stealthFlank);
                    if (!ai.IsMoving() && !ai.HasPath && !ai.HasPathRequest)
                    {
                        AiCore.ResetBotPathLockout(ai);
                        ai.MoveDestination = chosenPos;
                        ai.UpdatePath();
                    }
                }
            }
            else
            {
                plan.PlanExpireTime = 0f;
            }
        }

        private static void ExecuteGoapFlushThreatWithFrag(SoldierAI ai, Soldier soldier, IntPtr ptr, AiCore.SoldierFastHandles shGoap, ref SquadBlackboard board, ref BotGoapPlan plan, Vector3 myPos, float now)
        {
            bool threwFrag = false;
            SoldierPersonality fragPers = GetPersonality(soldier);
            bool isCombatGrenadier = fragPers == SoldierPersonality.Assaulter_Breacher ||
                                     fragPers == SoldierPersonality.Rifleman_Grenadier ||
                                     fragPers == SoldierPersonality.AT_Demolitionist;
            if (VisionConfig.EnableLastKnownSuppression.Value ||
                isCombatGrenadier ||
                (ai.visibleTarget != null && !ai.visibleTarget.IsWheeledVehicleOrTank()))
            {
                if (VisionConfig.EnableLastKnownSuppression.Value &&
                    TryFlushLastKnownEnemyWithGrenade(ai, soldier, allowWhileMoving: true))
                {
                    threwFrag = true;
                    GoapPlansExecutedCount++;
                }
                else if (shGoap != null &&
                         now > soldier.throw_end_time + 6.0f &&
                         now >= shGoap.Vision.NextSuppressiveGrenadeTime)
                {
                    Spottable fragTarget = (ai.visibleTarget != null && !ai.visibleTarget.IsWheeledVehicleOrTank())
                        ? ai.visibleTarget
                        : ((VisionConfig.EnableLastKnownSuppression.Value &&
                            !ai.HasEnemyAndCanFireAtHim &&
                            board.HasActiveThreat)
                            ? board.PrimaryTarget
                            : null);
                    if (fragTarget != null && fragTarget.Pointer != IntPtr.Zero)
                    {
                        Soldier targetSol = fragTarget.TryCast<Soldier>();
                        if (targetSol != null && targetSol.IsAlive && !AiCore.AreSameSideFactions(targetSol.faction, soldier.faction))
                        {
                            Vector3 tPos = targetSol.GetCenterOfUnit();
                            float dFrag = Vector3.Distance(myPos, tPos);
                            if (TryThrowTacticalFragGrenade(
                                    soldier,
                                    fragTarget,
                                    tPos,
                                    dFrag,
                                    soldier.IsOnCover() ? 6.5f : 8.5f,
                                    isCombatGrenadier ? 34.0f : 31.0f,
                                    isCombatGrenadier ? 8.5f : 9.5f,
                                    now,
                                    sayVoice: true,
                                    cooldownSeconds: isCombatGrenadier ? 9.0f : 12.0f))
                            {
                                threwFrag = true;
                                GoapPlansExecutedCount++;
                                if (VisionConfig.DebugLogging.Value)
                                {
                                    AiCore.LogDebug(
                                        "GoapFrag",
                                        $"{soldier.faction} {fragPers} lobbed GOAP frag grenade ({dFrag:F0}m).",
                                        3.0f);
                                }
                            }
                        }
                    }
                }
            }

            if (threwFrag)
            {
                board.BreacherPtr = ptr;
                board.BreachUntil = now + 4.0f;
                plan.PlanExpireTime = Mathf.Min(plan.PlanExpireTime, now + 0.85f);
            }
            else
            {
                if (board.BreacherPtr == ptr)
                    board.BreacherPtr = IntPtr.Zero;
                plan.PlanExpireTime = 0f;
            }
        }

        private static void ExecuteGoapLoneWolfLinkUpOrAmbush(SoldierAI ai, Soldier soldier, Squad sq, IntPtr ptr, AiCore.SoldierFastHandles shGoap, ref SquadBlackboard board, ref BotGoapPlan plan, bool isOnBridge, float suppression, float dist, Vector3 myPos, float now)
        {
            // Bailed-out Pilots & Tank/Vehicle Crews follow a 3-step hierarchy:
            // 1. Remount a nearby operable friendly crew vehicle with a free seat (e.g., just repaired tank!)
            // 2. If unarmed/pistol-only or squad on retreat, fall back to friendly rear spawn
            // 3. Otherwise, if armed with a primary firearm, link up and join the nearest friendly infantry squad!
            SoldierPersonality lonePers = GetPersonality(soldier);
            bool isBailedCrewOrPilot = AiCore.IsConfirmedPlaneCrewSquad(sq) ||
                                       AiCore.IsTrueVehicleCrewSquad(sq) ||
                                       IsPilotOrVehicleCrewPersonality(lonePers);
            if (isBailedCrewOrPilot)
            {
                if (shGoap != null &&
                    now < shGoap.Goap.RevivedReturnUntil &&
                    TryDirectRevivedCrewBackToVehicle(soldier, shGoap, now))
                {
                    plan.LockUnitCoverChange = true;
                    ApplyDesiredMovingPose(ai, soldier, (GetActualMoveEndpoint(ai, soldier) - myPos).sqrMagnitude, suppression);
                    return;
                }

                if (TryRemountNearbyOperableCrewVehicle(ai, soldier, sq, myPos, 28f))
                {
                    plan.LockUnitCoverChange = true;
                    ApplyDesiredMovingPose(ai, soldier, (GetActualMoveEndpoint(ai, soldier) - myPos).sqrMagnitude, suppression);
                    return;
                }

                if (shGoap != null && now < shGoap.Goap.BailoutShockUntil)
                {
                    if (AiCore.IsSoldierInVehicleOrTransition(soldier))
                        return;

                    SetBotPose(ai, soldier, suppression >= 45f ? SoldierPose.Prone : SoldierPose.Crouch, true, priority: SoldierStancePriority.ArmorOrSuppressionDuck);
                    Vector3 toWreck = myPos - shGoap.Goap.BailoutWreckPos;
                    toWreck.y = 0f;
                    if (toWreck.sqrMagnitude < 6.5f * 6.5f && !ai.IsMoving())
                    {
                        Vector3 awayDir;
                        if (toWreck.sqrMagnitude > 0.25f)
                        {
                            awayDir = toWreck.normalized;
                        }
                        else
                        {
                            Vector3 fallbackAway = board.HasActiveThreat ? (myPos - board.ThreatPosition) : soldier.transform.forward;
                            fallbackAway.y = 0f;
                            awayDir = fallbackAway.sqrMagnitude > 0.04f ? fallbackAway.normalized : soldier.transform.forward;
                        }
                        float jitterDeg = ((AiCore.GetDeterministicHash(ptr, 53) & 15) - 7) * 6.0f;
                        Vector3 lat = Quaternion.Euler(0f, jitterDeg, 0f) * awayDir;
                        Vector3 scramblePos = shGoap.Goap.BailoutWreckPos + lat * 6.5f;
                        float terrY = ResourcesManager.GetTerrainAltitude(scramblePos, myPos.y);
                        scramblePos.y = Mathf.Abs(terrY - myPos.y) <= 4.0f ? terrY : myPos.y;
                        AiCore.SetBotMoveDestinationAndRefreshPath(ai, scramblePos, 0.25f);
                        plan.HasMoveOverride = true;
                        plan.MoveOverrideDest = scramblePos;
                    }
                    plan.LockUnitCoverChange = true;
                    plan.IsEvacuatingBailedCrew = true;
                    return;
                }

                if (ShouldBailedCrewRetreatOverJoinSquad(soldier, sq, myPos))
                {
                    if (TryRetreatBailedCrewTowardFriendlySpawn(ai, soldier, sq, myPos, out Vector3 spawnOverride, out bool hasSpawnOverride))
                    {
                        plan.LockUnitCoverChange = true;
                        plan.HasMoveOverride = hasSpawnOverride;
                        plan.MoveOverrideDest = spawnOverride;
                        plan.IsEvacuatingBailedCrew = hasSpawnOverride;
                        if (ai.HasEnemyAndCanFireAtHim && dist > 6.2f && !ai.IsMoving())
                            SetBotPose(ai, soldier, SoldierPose.Crouch, priority: SoldierStancePriority.TacticalCoverOrCombat);
                        else
                            ApplyDesiredMovingPose(ai, soldier, (spawnOverride - myPos).sqrMagnitude, suppression);
                        return;
                    }
                }

                if (TryLinkUpOrJoinFriendlySquad(ai, soldier, myPos, 140f, out Vector3 linkDest1))
                {
                    DetachStaleFootCoverForEvacuation(soldier);
                    plan.LockUnitCoverChange = true;
                    plan.HasMoveOverride = true;
                    plan.MoveOverrideDest = linkDest1;
                    plan.IsEvacuatingBailedCrew = true;
                    if (ai.HasEnemyAndCanFireAtHim && dist > 6.2f && !ai.IsMoving())
                        SetBotPose(ai, soldier, SoldierPose.Crouch, priority: SoldierStancePriority.TacticalCoverOrCombat);
                    else
                        ApplyDesiredMovingPose(ai, soldier, (linkDest1 - myPos).sqrMagnitude, suppression);
                    return;
                }

                if (TryRetreatBailedCrewTowardFriendlySpawn(ai, soldier, sq, myPos, out Vector3 fallbackSpawnOverride, out bool hasFallbackSpawn))
                {
                    plan.LockUnitCoverChange = true;
                    plan.HasMoveOverride = hasFallbackSpawn;
                    plan.MoveOverrideDest = fallbackSpawnOverride;
                    plan.IsEvacuatingBailedCrew = hasFallbackSpawn;
                    if (ai.HasEnemyAndCanFireAtHim && dist > 6.2f && !ai.IsMoving())
                        SetBotPose(ai, soldier, SoldierPose.Crouch, priority: SoldierStancePriority.TacticalCoverOrCombat);
                    else
                        ApplyDesiredMovingPose(ai, soldier, (fallbackSpawnOverride - myPos).sqrMagnitude, suppression);
                    return;
                }
            }

            bool preferAmbush = !isBailedCrewOrPilot &&
                                !isOnBridge &&
                                GetFactionCommandProfile(soldier.faction).PreferAmbushWhenAlone;
            if (preferAmbush)
            {
                if (!soldier.IsOnCover() && TrySeekNearbyCover(ai, soldier))
                {
                    plan.LockUnitCoverChange = true;
                    ApplyDesiredMovingPose(ai, soldier, (GetActualMoveEndpoint(ai, soldier) - myPos).sqrMagnitude, suppression);
                }
                else if (soldier.IsOnCover())
                {
                    SetBotPose(ai, soldier, SoldierPose.Crouch, priority: SoldierStancePriority.TacticalCoverOrCombat);
                }
                else if (TryLinkUpOrJoinFriendlySquad(ai, soldier, myPos, 55f, out Vector3 linkDest2))
                {
                    DetachStaleFootCoverForEvacuation(soldier);
                    plan.LockUnitCoverChange = true;
                    plan.HasMoveOverride = true;
                    plan.MoveOverrideDest = linkDest2;
                    ApplyDesiredMovingPose(ai, soldier, (linkDest2 - myPos).sqrMagnitude, suppression);
                }
            }
            else
            {
                if (TryLinkUpOrJoinFriendlySquad(ai, soldier, myPos, 75f, out Vector3 linkDest3))
                {
                    DetachStaleFootCoverForEvacuation(soldier);
                    plan.LockUnitCoverChange = true;
                    plan.HasMoveOverride = true;
                    plan.MoveOverrideDest = linkDest3;
                    ApplyDesiredMovingPose(ai, soldier, (linkDest3 - myPos).sqrMagnitude, suppression);
                }
                else if (!soldier.IsOnCover() && TrySeekNearbyCover(ai, soldier))
                {
                    plan.LockUnitCoverChange = true;
                    ApplyDesiredMovingPose(ai, soldier, (GetActualMoveEndpoint(ai, soldier) - myPos).sqrMagnitude, suppression);
                }
            }
        }

        private static void ExecuteGoapTacticalFallbackRetreat(SoldierAI ai, Soldier soldier, Squad sq, AiCore.SoldierFastHandles shGoap, ref SquadBlackboard board, ref BotGoapPlan plan, float dist, Vector3 myPos, float now)
        {
            bool hasActiveDest = shGoap != null &&
                                 shGoap.MoveOverride.Kind == AiCore.BotMoveOverrideKind.EmergencyFallback &&
                                 now < shGoap.MoveOverride.ExpireTime;
            float fbEnd = hasActiveDest ? shGoap.MoveOverride.ExpireTime : 0f;
            Vector3 fbDest = hasActiveDest ? shGoap.MoveOverride.Dest : Vector3.zero;
            bool armorEvadeUrgent = shGoap != null &&
                                    now < shGoap.Combat.LastSeenEnemyArmorUntil &&
                                    !HasUsableAntiTankCapability(soldier);
            bool tacticalRetreatsOn = ModCompat.IsEnabled(VisionConfig.EnableTacticalRetreatsAndRegroup, CompatYieldFlags.TacticalRetreatsAndRegroup);
            bool isAmphibBeachInv = AiCore.IsAmphibiousBeachheadInvader(AiCore.GetCachedFaction(soldier), myPos);
            if (CoverAndStancePolicy.ShouldSuppressRearwardFallback(tacticalRetreatsOn, isAmphibBeachInv, armorEvadeUrgent))
            {
                AiCore.ClearBotMoveOverride(shGoap, AiCore.BotMoveOverrideKind.EmergencyFallback);
                plan.PlanExpireTime = 0f;
                if (shGoap != null)
                    shGoap.Emergent.NextPlanTime = now;
                return;
            }

            if (!hasActiveDest)
            {
                if (shGoap != null &&
                    now < shGoap.Goap.NextIndividualFallbackTime &&
                    !(armorEvadeUrgent && now >= shGoap.Goap.NextIndividualFallbackTime - 28.0f))
                {
                    AiCore.ClearBotMoveOverride(shGoap, AiCore.BotMoveOverrideKind.EmergencyFallback);
                    plan.PlanExpireTime = 0f;
                    shGoap.Emergent.NextPlanTime = now;
                    return;
                }

                Vector3 threatRef = board.HasActiveThreat
                    ? board.ThreatPosition
                    : (armorEvadeUrgent
                        ? shGoap.Combat.LastSeenEnemyArmorPos
                        : (myPos + (soldier.transform != null ? soldier.transform.forward * 16.0f : Vector3.forward * 16.0f)));
                if (ai.visibleTarget != null && AiCore.TryGetSpottableCenter(ai.visibleTarget, out Vector3 visThreat))
                    threatRef = visThreat;

                bool alreadyTrailingLeader =
                    !soldier.IsSquadLeader() &&
                    sq != null &&
                    sq.Leader != null &&
                    sq.Leader.IsAlive &&
                    sq.Leader.transform != null &&
                    (myPos - sq.Leader.transform.position).sqrMagnitude > 26.0f * 26.0f &&
                    soldier.GetSuppressionValue() < 30.0f;
                float minFbDist = alreadyTrailingLeader ? 12.0f : 22.0f;
                float maxFbDist = alreadyTrailingLeader ? 18.0f : 36.0f;
                bool foundFb = false;
                if (isAmphibBeachInv && armorEvadeUrgent)
                {
                    Vector3 threatDirFlat = threatRef - myPos;
                    threatDirFlat.y = 0f;
                    Vector3 latFwd = threatDirFlat.sqrMagnitude > 0.01f ? threatDirFlat.normalized : Vector3.forward;
                    foundFb = TryComputeLateralAdvanceScatterPosition(soldier, sq, myPos, latFwd, 12.0f, 20.0f, out fbDest, out _);
                }
                if (!foundFb && !TryComputeTacticalFallbackPosition(soldier, sq, myPos, threatRef, minFbDist, maxFbDist, out fbDest))
                {
                    if (shGoap != null)
                    {
                        shGoap.Goap.NextIndividualFallbackTime = now + (armorEvadeUrgent ? 5.0f : 18.0f);
                        shGoap.Emergent.NextPlanTime = now;
                    }
                    plan.PlanExpireTime = 0f;
                    return;
                }

                fbEnd = now + 8.5f;
                if (shGoap != null)
                {
                    AiCore.SetBotMoveOverride(shGoap, AiCore.BotMoveOverrideKind.EmergencyFallback, fbDest, fbEnd);
                    shGoap.Goap.NextIndividualFallbackTime = now + (armorEvadeUrgent ? 10.0f : 38.0f);
                }
                TacticalRetreatsCount++;
                GoapPlansExecutedCount++;
                TrySayTacticalVoice(soldier, sq, VoiceManager.VoiceClip.timeToRetreat, 0.08f);
                BotActionTrace.RecordEvent(soldier, BotTraceEventKind.FallbackRetreat, "goap_break_contact", dist);

                if (VisionConfig.DebugLogging.Value)
                {
                    AiCore.LogDebug(
                        "IndivFallback",
                        $"{soldier.faction} {GetPersonality(soldier)} executing break-contact fallback ({Vector3.Distance(myPos, fbDest):F0}m rearward).",
                        3.0f);
                }
            }

            float remSq = (fbDest - myPos).sqrMagnitude;
            if (remSq <= 3.2f * 3.2f)
            {
                AiCore.ClearBotMoveOverride(shGoap, AiCore.BotMoveOverrideKind.EmergencyFallback);
                SetBotPose(ai, soldier, SoldierPose.Crouch, priority: SoldierStancePriority.TacticalCoverOrCombat);
                plan.PlanExpireTime = 0f;
                if (shGoap != null)
                    shGoap.Emergent.NextPlanTime = now;
            }
            else
            {
                plan.LockUnitCoverChange = true;
                plan.PlanExpireTime = Mathf.Min(fbEnd, Mathf.Max(plan.PlanExpireTime, now + 4.5f));
                if (shGoap != null)
                {
                    shGoap.Stance.LocalCoverProtectedUntil = now + 4.5f;
                    shGoap.Stance.NoProneUntil = Mathf.Max(shGoap.Stance.NoProneUntil, now + 5.0f);
                }
                plan.HasMoveOverride = true;
                plan.MoveOverrideDest = fbDest;
                SetBotPose(ai, soldier, remSq <= 5.0f * 5.0f ? SoldierPose.Crouch : SoldierPose.Idle, soldier.m_pose == SoldierPose.Prone || remSq > 8.0f * 8.0f, priority: SoldierStancePriority.MovementOverrideOrVault);
                AiCore.MoveBotTowardPosition(ai, soldier, fbDest, 2.2f, 3.0f);
            }
        }

    }
}
