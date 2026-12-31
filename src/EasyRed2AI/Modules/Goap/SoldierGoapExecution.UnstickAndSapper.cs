using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    public static partial class VeteranAndTacticsPatches
    {
        private static readonly float[] _playerUnstickCosTable = { 0.0f, 0.0f, 0.7071f, 0.7071f, -0.7071f, -0.7071f, -1.0f, 1.0f };
        private static readonly float[] _playerUnstickSinTable = { 1.0f, -1.0f, 1.0f, -1.0f, 1.0f, -1.0f, 0.0f, 0.0f };
        // Wide lateral contour angles for uphill cliff escape: +/-85, +/-105, +/-60, +/-125 deg
        private static readonly float[] _hillContourCosTable = { 0.0872f, 0.0872f, -0.2588f, -0.2588f, 0.5000f, 0.5000f, -0.5736f, -0.5736f };
        private static readonly float[] _hillContourSinTable = { 0.9962f, -0.9962f, 0.9659f, -0.9659f, 0.8660f, -0.8660f, 0.8192f, -0.8192f };

        private static bool TryRecoverChronicallyStuckFootBot(
            SoldierAI ai,
            Soldier soldier,
            IntPtr ptr,
            ref SquadBlackboard board,
            Vector3 myPos,
            float suppression,
            bool isOnBridge,
            float targetDist,
            Vector3 objPos,
            bool hasObjTask,
            float now)
        {
            AiCore.SoldierFastHandles stuckH = AiCore.GetOrCreateSoldierHandles(soldier);
            FootStuckState st = stuckH != null ? stuckH.Goap.FootStuck : default;
            bool onVehicleHull = !soldier.IsOnVehicle() && AiCore.IsFootBotStandingOnVehicleHull(myPos);

            if (now < st.UnstickOverrideUntil)
            {
                if (st.UnstickIsPathDetour)
                {
                    if (CoverAndStancePolicy.ShouldEndUnstickPathDetour(
                            AiCore.VecDistSq(in st.UnstickDest, in myPos),
                            now - st.AnchorTime,
                            ai.IsMoving(),
                            AiCore.HasPathRequestFast(ai)))
                    {
                        st.UnstickOverrideUntil = 0f;
                        st.UnstickIsPathDetour = false;
                        st.CliffStepOffUntil = 0f;
                        st.AnchorPos = myPos;
                        st.AnchorTime = now;
                        if (stuckH != null)
                        {
                            stuckH.Goap.FootStuck = st;
                            AiCore.ClearBotMoveOverride(stuckH, AiCore.BotMoveOverrideKind.UnstickSidestep);
                        }
                        if (ai.moveDirectlyToward_end > now)
                            ai.moveDirectlyToward_end = 0f;
                        AiCore.ResetBotPathLockout(ai);
                        ai.UpdatePath();
                        return false;
                    }

                    if (!ai.HasEnemyAndCanFireAtHim || targetDist <= 6.2f)
                        SetBotPose(ai, soldier, suppression >= 35f ? SoldierPose.Crouch : SoldierPose.Idle, soldier.m_pose == SoldierPose.Prone, priority: SoldierStancePriority.MovementOverrideOrVault);
                    return true;
                }

                bool isCliffStepOff = now < st.CliffStepOffUntil;
                bool allowStepDown = onVehicleHull ||
                                     isCliffStepOff ||
                                     st.ConsecutiveUnsticks >= 2 ||
                                     (myPos.y - st.UnstickDest.y >= 0.85f);
                if (AiCore.VecDistSq(in st.UnstickDest, in myPos) <= 1.2f * 1.2f ||
                    !AiCore.TryValidateAndSnapDirectMicroStep(
                        myPos,
                        st.UnstickDest,
                        out Vector3 contSnapped,
                        out _,
                        onVehicleHull ? 5.0f : (allowStepDown ? 4.8f : 2.8f),
                        onVehicleHull ? 2.85f : (st.ConsecutiveUnsticks >= 2 ? 1.35f : 0.75f),
                        isCliffStepOff ? 6.2f : (onVehicleHull ? 4.2f : (allowStepDown ? 2.90f : 0.75f))))
                {
                    st.UnstickOverrideUntil = 0f;
                    st.UnstickIsPathDetour = false;
                    st.CliffStepOffUntil = 0f;
                    st.AnchorPos = myPos;
                    st.AnchorTime = now;
                    if (stuckH != null)
                    {
                        stuckH.Goap.FootStuck = st;
                        AiCore.ClearBotMoveOverride(stuckH, AiCore.BotMoveOverrideKind.UnstickSidestep);
                    }
                    if (ai.moveDirectlyToward_end > now)
                        ai.moveDirectlyToward_end = 0f;
                    AiCore.ResetBotPathLockout(ai);
                    ai.UpdatePath();
                    return false;
                }

                if (!ai.HasEnemyAndCanFireAtHim || targetDist <= 6.2f)
                    SetBotPose(ai, soldier, suppression >= 35f ? SoldierPose.Crouch : SoldierPose.Idle, soldier.m_pose == SoldierPose.Prone, priority: SoldierStancePriority.MovementOverrideOrVault);
                ai.MoveDirectlyToward(contSnapped, 0.85f);
                return true;
            }

            Vector3 desiredEnd = GetActualMoveEndpoint(ai, soldier);
            float toEndX = desiredEnd.x - myPos.x;
            float toEndZ = desiredEnd.z - myPos.z;
            float toEndFlatSq = toEndX * toEndX + toEndZ * toEndZ;
            Vector3 rawMoveDest = ai.MoveDestination;
            float toMoveDestX = rawMoveDest.x - myPos.x;
            float toMoveDestZ = rawMoveDest.z - myPos.z;
            float toMoveDestFlatSq = toMoveDestX * toMoveDestX + toMoveDestZ * toMoveDestZ;
            Squad mySq = soldier.joinedSquad;
            Soldier sqLeader = (!ReferenceEquals(mySq, null) && mySq.Pointer != IntPtr.Zero) ? mySq.Leader : null;
            Transform ldrTr = null;
            if (AiCore.IsUnityAlive(sqLeader) && sqLeader.IsAlive)
            {
                AiCore.SoldierFastHandles ldrH = AiCore.GetOrCreateSoldierHandles(sqLeader);
                ldrTr = (ldrH != null && AiCore.IsUnityAlive(ldrH.Tr)) ? ldrH.Tr : sqLeader.transform;
            }
            bool hasLdrTr = AiCore.IsUnityAlive(ldrTr);
            Vector3 ldrPos = hasLdrTr ? AiCore.FastGetPosition(ldrTr) : AiCore.VecZero;
            bool isSl = soldier.IsSquadLeader();
            bool laggingBehindLeader = !isSl &&
                                       !soldier.IsOnCover() &&
                                       hasLdrTr &&
                                       AiCore.VecDistSq(in ldrPos, in myPos) > 28.0f * 28.0f;
            float rawMoveDestSq = AiCore.VecSqrMag(in rawMoveDest);
            float minEndSq = isSl ? (4.0f * 4.0f) : (2.5f * 2.5f);
            float minRawSq = isSl ? (4.0f * 4.0f) : (3.5f * 3.5f);
            bool tryingToMove = onVehicleHull ||
                                toEndFlatSq > minEndSq ||
                                (ai.IsMoving() && rawMoveDestSq > 0.01f && toMoveDestFlatSq > minRawSq) ||
                                laggingBehindLeader;

            bool farFromSquadOrGoal = toEndFlatSq > 28.0f * 28.0f ||
                                      laggingBehindLeader ||
                                      (hasObjTask && AiCore.VecDistSq(in objPos, in myPos) > 28.0f * 28.0f);

            float stationarySeconds = (st.AnchorTime > 0f && now >= st.AnchorTime) ? (now - st.AnchorTime) : 0f;
            bool hasPathOrRequest = AiCore.HasPathFast(ai) || AiCore.HasPathRequestFast(ai);
            bool firingHaltedOnSpot = CoverAndStancePolicy.EvaluateVisibleTargetStationaryState(
                AiCore.GetRawVisibleTargetPtr(ai) != IntPtr.Zero,
                AiCore.HasEnemyAndCanFireAtHimFast(ai),
                IsInCommittedFiringHalt(ptr, now),
                ai.IsMoving(),
                farFromSquadOrGoal,
                hasPathOrRequest,
                stationarySeconds,
                out bool deferUnstickWithoutAnchorReset);

            bool intentionallyStationary =
                !onVehicleHull &&
                (soldier.IsOnCover() ||
                 soldier.UsingBipod() ||
                 firingHaltedOnSpot ||
                 soldier.isInHandsAnimation ||
                 soldier.isInBodyAnimation ||
                 soldier.IsCarryingBody());

            float trapHorizSq = (myPos.x - st.RoomTrapAnchorPos.x) * (myPos.x - st.RoomTrapAnchorPos.x) +
                                (myPos.z - st.RoomTrapAnchorPos.z) * (myPos.z - st.RoomTrapAnchorPos.z);
            float trapDeltaY = AiCore.Abs(myPos.y - st.RoomTrapAnchorPos.y);
            bool escapedTrapAnchor = trapHorizSq > 6.5f * 6.5f || trapDeltaY >= 2.0f;
            bool eligibleTrapTracking = !intentionallyStationary && tryingToMove && toEndFlatSq > 18.0f * 18.0f;
            if (!eligibleTrapTracking || st.RoomTrapSince <= 0f || now < st.RoomTrapSince || escapedTrapAnchor)
            {
                st.RoomTrapAnchorPos = myPos;
                st.RoomTrapSince = eligibleTrapTracking ? now : 0f;
            }

            float roomTrapAge = (eligibleTrapTracking && st.RoomTrapSince > 0f && now >= st.RoomTrapSince)
                ? (now - st.RoomTrapSince)
                : 0f;
            bool roomTrapped = roomTrapAge >= 8.0f && !isOnBridge;

            float desiredDeltaY = desiredEnd.y - myPos.y;
            bool eligibleHillTracking = !onVehicleHull && !isOnBridge && !intentionallyStationary && tryingToMove && desiredDeltaY >= 8.0f;
            if (!eligibleHillTracking)
            {
                st.HillStallSince = 0f;
            }
            else if (st.HillStallSince <= 0f ||
                     now < st.HillStallSince ||
                     (myPos.y - st.HillStallStartY) >= 3.0f ||
                     (AiCore.Sqrt(st.HillStallStartFlatDistSq) - AiCore.Sqrt(toEndFlatSq)) >= 7.0f)
            {
                st.HillStallSince = now;
                st.HillStallStartY = myPos.y;
                st.HillStallStartFlatDistSq = toEndFlatSq;
            }

            bool hillClimbStalled = eligibleHillTracking &&
                                    st.HillStallSince > 0f &&
                                    CoverAndStancePolicy.ShouldTriggerHillsideClimbStall(
                                        desiredDeltaY,
                                        now - st.HillStallSince,
                                        st.HillStallStartY,
                                        myPos.y,
                                        st.HillStallStartFlatDistSq,
                                        toEndFlatSq);

            float movedSq = AiCore.VecDistSq(in myPos, in st.AnchorPos);
            bool microAnchorReset = !onVehicleHull && (st.AnchorTime <= 0f || movedSq > 0.65f * 0.65f);
            if (intentionallyStationary || !tryingToMove || (!roomTrapped && !hillClimbStalled && microAnchorReset))
            {
                st.AnchorPos = myPos;
                st.AnchorTime = now;
                if (intentionallyStationary || !tryingToMove || (roomTrapAge < 6.0f && movedSq > 2.0f * 2.0f))
                    st.ConsecutiveUnsticks = 0;
                if (stuckH != null)
                    stuckH.Goap.FootStuck = st;
                return false;
            }

            if (!onVehicleHull && !hillClimbStalled && deferUnstickWithoutAnchorReset)
            {
                if (stuckH != null)
                    stuckH.Goap.FootStuck = st;
                return false;
            }

            float unstickDelay = CoverAndStancePolicy.ComputeFootUnstickDelaySeconds(isSl, onVehicleHull);
            if (roomTrapped || hillClimbStalled)
            {
                if (now < st.NextUnstickTime)
                {
                    if (stuckH != null)
                        stuckH.Goap.FootStuck = st;
                    return false;
                }
            }
            else if ((!onVehicleHull && now - st.AnchorTime < unstickDelay) || now < st.NextUnstickTime)
            {
                return false;
            }

            st.ConsecutiveUnsticks++;
            st.AnchorPos = myPos;
            st.AnchorTime = now;
            st.NextUnstickTime = now + (onVehicleHull ? 0.65f : 2.2f);
            if (stuckH != null)
                stuckH.Goap.FootStuck = st;

            Transform solTr = (stuckH != null && AiCore.IsUnityAlive(stuckH.Tr)) ? stuckH.Tr : soldier.transform;

            if (!onVehicleHull &&
                VisionConfig.EnableWallVaulting.Value &&
                soldier.m_pose != SoldierPose.Prone &&
                !soldier.IsJumping())
            {
                if (AiCore.FastUnscaledDeltaTime > 0.055f)
                {
                    st.NextUnstickTime = now + 0.25f;
                    if (stuckH != null)
                    {
                        stuckH.Goap.FootStuck = st;
                        stuckH.Combat.NextVaultCheckTime = now + 0.25f;
                    }
                    return false;
                }

                if (TryCanVaultForBot(ai, soldier, solTr, out Vector3 vaultPos, out bool stoodUpFromCrouch) &&
                    IsValidVaultObstacle(ai, soldier, ptr, solTr, ref vaultPos, now, out string vaultReason) &&
                    AiCore.TryConsumeBotRpcBudget(0.35f))
                {
                    if (myPos.y - vaultPos.y >= 2.0f)
                    {
                        st.RoomTrapSince = now;
                        st.RoomTrapAnchorPos = vaultPos;
                    }
                    if (stuckH != null)
                        stuckH.Goap.FootStuck = st;
                    if (stoodUpFromCrouch)
                        SetBotPose(ai, soldier, SoldierPose.Idle, forceImmediate: true, priority: SoldierStancePriority.MovementOverrideOrVault);
                    soldier.Vault(vaultPos);
                    WallsVaulted++;
                    FootBotUnsticksCount++;
                    BotActionTrace.RecordEvent(soldier, BotTraceEventKind.Vault, vaultReason);
                    return true;
                }
            }

            // Player-style Step B ("Go Around"): Drop unreachable cover, sidestep 2.2m clear, and refresh A* path
            ai.moveDirectlyToward_end = 0f;
            ClearStaleCoverForUnstick(soldier, ptr, ref board);

            Vector3 fwd = rawMoveDestSq > 0.01f && toMoveDestFlatSq > 0.25f
                ? AiCore.Vec3(toMoveDestX, 0f, toMoveDestZ)
                : AiCore.Vec3(toEndX, 0f, toEndZ);
            if (AiCore.VecSqrMag(in fwd) < 0.04f && hasLdrTr)
            {
                fwd = AiCore.Vec3(ldrPos.x - myPos.x, 0f, ldrPos.z - myPos.z);
            }
            if (AiCore.VecSqrMag(in fwd) < 0.04f && hasObjTask)
            {
                fwd = AiCore.Vec3(objPos.x - myPos.x, 0f, objPos.z - myPos.z);
            }
            if (AiCore.VecSqrMag(in fwd) < 0.04f && AiCore.IsUnityAlive(solTr))
            {
                Vector3 trFwd = AiCore.FastGetForward(solTr);
                fwd = AiCore.Vec3(trFwd.x, 0f, trFwd.z);
            }
            fwd = AiCore.VecSqrMag(in fwd) > 0.001f ? AiCore.VecNorm(in fwd) : AiCore.VecForward;

            Vector3 right = AiCore.Vec3(fwd.z, 0f, -fwd.x);
            int sideSign = ((AiCore.GetDeterministicHash(ptr, st.ConsecutiveUnsticks) & 1) == 0) ? 1 : -1;
            bool hasWater = AiCore.TryGetActiveWaterLevel(out float waterLevel);
            bool alreadyInShallowWater = hasWater && myPos.y <= waterLevel + 0.25f;
            float minAllowedWaterY = alreadyInShallowWater
                ? AiCore.Max(waterLevel - 1.35f, myPos.y - 0.15f)
                : (onVehicleHull ? (waterLevel - 0.65f) : (waterLevel + 0.15f));
            Vector3 waistOrigin = AiCore.VecAddScaled(in myPos, in AiCore.VecUp, 0.55f);
            float stepDist = onVehicleHull ? 2.8f : 2.2f;
            float desiredEndSq = AiCore.VecSqrMag(in desiredEnd);
            bool destSignificantlyBelow = (desiredEndSq > 0.01f && myPos.y - desiredEnd.y >= 1.15f) ||
                                          (rawMoveDestSq > 0.01f && myPos.y - rawMoveDest.y >= 1.15f);
            bool destSignificantlyAbove = roomTrapped && desiredEndSq > 0.01f && desiredEnd.y - myPos.y >= 0.55f;
            bool isGroundLevelTunnel = !onVehicleHull && !isOnBridge && AiCore.IsInsideGroundLevelTunnelOrEnclosed(myPos);
            bool suppressCliffEscape = CoverAndStancePolicy.ShouldSuppressUpperFloorCliffEscape(isGroundLevelTunnel, onVehicleHull);
            float safeCliffDropMax = suppressCliffEscape ? 1.85f : (soldier.isBleeding ? 3.2f : 6.2f);
            bool elevatedOrChronicTrap = onVehicleHull || roomTrapped || st.ConsecutiveUnsticks >= 2 || destSignificantlyBelow;
            float maxMicroFlatDist = onVehicleHull ? 5.0f : (elevatedOrChronicTrap ? 4.8f : 2.5f);
            float maxMicroUpY = onVehicleHull ? 2.85f : (destSignificantlyAbove ? 1.35f : 0.72f);
            float maxMicroDownY = suppressCliffEscape ? 1.85f : (roomTrapped ? safeCliffDropMax : (onVehicleHull ? 4.2f : (elevatedOrChronicTrap ? 2.85f : 0.72f)));

            int tableLen = _playerUnstickCosTable.Length;
            int rotStart = st.ConsecutiveUnsticks % tableLen;

            // Uphill hillside contour pass: when a bot has paced/stalled beneath a cliff-top objective without climbing
            // >= 3m or closing >= 7m horizontally (or has repeated unsticks with dest >= 6m above), probe wide lateral
            // contour waypoints (24-36m at +/-85, +/-105, +/-60, +/-125 deg) to swing around to a walkable ramp.
            if ((hillClimbStalled || (st.ConsecutiveUnsticks >= 2 && desiredDeltaY >= 6.0f)) &&
                !onVehicleHull &&
                !isOnBridge &&
                toEndFlatSq > 10.0f * 10.0f)
            {
                Vector3 cFwd = AiCore.VecNorm(AiCore.Vec3(toEndX, 0f, toEndZ));
                Vector3 cRight = AiCore.Vec3(cFwd.z, 0f, -cFwd.x);
                bool foundContour = false;
                float bestContourScore = float.MinValue;
                Vector3 bestContourPos = default;
                int moveMask = AiCore.GetMovementObstacleMask();
                Vector3 chestOrig = AiCore.VecAddScaled(in myPos, in AiCore.VecUp, 1.1f);

                for (int aIdx = 0; aIdx < _hillContourCosTable.Length; aIdx++)
                {
                    float cCos = _hillContourCosTable[aIdx];
                    float cSin = _hillContourSinTable[aIdx] * sideSign;
                    Vector3 cDir = AiCore.Vec3(cFwd.x * cCos + cRight.x * cSin, 0f, cFwd.z * cCos + cRight.z * cSin);
                    if (Physics.Raycast(chestOrig, cDir, 10.0f, moveMask, QueryTriggerInteraction.Ignore))
                        continue;

                    for (int dPass = 0; dPass < 2; dPass++)
                    {
                        float cDist = dPass == 0 ? 36.0f : 24.0f;
                        if (!AiCore.TrySnapWalkableGroundProbe(
                                myPos,
                                AiCore.VecAddScaled(in myPos, in cDir, cDist),
                                12.0f,
                                24.0f,
                                0.58f,
                                2.4f,
                                hasWater && !alreadyInShallowWater,
                                waterLevel,
                                out Vector3 hopPos,
                                3.0f))
                        {
                            continue;
                        }

                        if (hasWater && hopPos.y <= minAllowedWaterY)
                            continue;
                        if (AiCore.IsPositionUnderground(hopPos, 0.5f) || !AiCore.IsWalkableHillsideClimb(myPos, hopPos))
                            continue;
                        if (AiCore.TryGetNearbyKnownMine(hopPos, 4.0f, false, out _))
                            continue;

                        float cDy = hopPos.y - myPos.y;
                        float cScore = cDy >= 1.0f ? (2000.0f + cDy) : (cDy >= -1.5f ? 500.0f : 0.0f);
                        if (!foundContour || cScore > bestContourScore)
                        {
                            foundContour = true;
                            bestContourScore = cScore;
                            bestContourPos = hopPos;
                        }
                        if (cDy >= 1.0f)
                            break;
                    }
                    if (foundContour && bestContourScore >= 2000.0f)
                        break;
                }

                if (foundContour)
                {
                    st.UnstickDest = bestContourPos;
                    st.UnstickOverrideUntil = now + 9.5f;
                    st.UnstickIsPathDetour = true;
                    st.NextUnstickTime = now + 9.8f;
                    st.HillStallSince = now;
                    st.HillStallStartY = myPos.y;
                    st.HillStallStartFlatDistSq = toEndFlatSq;
                    if (stuckH != null)
                    {
                        stuckH.Goap.FootStuck = st;
                        AiCore.SetBotMoveOverride(stuckH, AiCore.BotMoveOverrideKind.UnstickSidestep, bestContourPos, now + 9.5f);
                    }
                    AiCore.SetBotMoveDestinationAndRefreshPath(ai, bestContourPos, 0.25f);
                    FootBotUnsticksCount++;
                    if (VisionConfig.DebugLogging.Value)
                    {
                        AiCore.LogDebug("HillsideContour", $"{soldier.faction} bot routing wide lateral contour around cliff (dy={desiredDeltaY:F1}m, hopDy={bestContourPos.y - myPos.y:F1}m).", 4.0f);
                    }
                    return true;
                }
            }

            // Pass 1: Level/gentle-slope micro-step (or up to 4.4m / 6.2m cliff step-off when trapped on an upper building
            // floor with destroyed stairs, or +1.35m climb-out when trapped inside a trench/crater).
            bool hasLevelFallback = false;
            Vector3 levelFallbackCand = default;
            for (int k = 0; k < tableLen; k++)
            {
                int a = (rotStart + k) % tableLen;
                float cosA = _playerUnstickCosTable[a];
                float sinA = _playerUnstickSinTable[a] * sideSign;
                Vector3 dir = AiCore.Vec3(fwd.x * cosA + right.x * sinA, fwd.y * cosA + right.y * sinA, fwd.z * cosA + right.z * sinA);
                Vector3 rawProbe = AiCore.VecAddScaled(in myPos, in dir, stepDist);
                bool valid = AiCore.TryValidateAndSnapDirectMicroStep(
                    myPos,
                    rawProbe,
                    out Vector3 candPos,
                    out _,
                    maxMicroFlatDist,
                    maxMicroUpY,
                    maxMicroDownY);

                // If bot is perched on a wider ledge/porch/wreck/tank (>2.2m to the edge), also probe at 3.25m-3.6m and 4.4m-4.6m for ground/drop-off.
                if (elevatedOrChronicTrap && (!valid || (!onVehicleHull && candPos.y > myPos.y - 0.55f)))
                {
                    float wideDist = onVehicleHull ? 3.6f : 3.25f;
                    Vector3 wideProbe = AiCore.VecAddScaled(in myPos, in dir, wideDist);
                    if (AiCore.TryValidateAndSnapDirectMicroStep(
                            myPos,
                            wideProbe,
                            out Vector3 wideCand,
                            out _,
                            maxMicroFlatDist,
                            maxMicroUpY,
                            maxMicroDownY) &&
                        (onVehicleHull || wideCand.y <= myPos.y - 0.55f))
                    {
                        candPos = wideCand;
                        rawProbe = wideProbe;
                        valid = true;
                    }
                    else if (roomTrapped || onVehicleHull)
                    {
                        float cliffDist = onVehicleHull ? 4.6f : 4.4f;
                        Vector3 cliffProbe = AiCore.VecAddScaled(in myPos, in dir, cliffDist);
                        if (AiCore.TryValidateAndSnapDirectMicroStep(
                                myPos,
                                cliffProbe,
                                out Vector3 cliffCand,
                                out _,
                                maxMicroFlatDist,
                                maxMicroUpY,
                                maxMicroDownY) &&
                            (onVehicleHull || cliffCand.y <= myPos.y - 0.85f || (destSignificantlyAbove && cliffCand.y >= myPos.y + 0.45f)))
                        {
                            candPos = cliffCand;
                            rawProbe = cliffProbe;
                            valid = true;
                        }
                    }
                }

                if (!valid)
                    continue;

                if (hasWater && candPos.y <= minAllowedWaterY)
                    continue;

                if (isOnBridge)
                {
                    if (!AiCore.IsSafeBridgeDeckStep(myPos, rawProbe, out Vector3 deckPos))
                        continue;
                    candPos = deckPos;
                }
                if (AiCore.TryGetNearbyKnownMine(candPos, 4.0f, false, out _))
                    continue;

                bool isVerticalEscape = candPos.y <= myPos.y - 0.55f ||
                                        (destSignificantlyAbove && candPos.y >= myPos.y + 0.45f);
                if (!onVehicleHull && elevatedOrChronicTrap && !suppressCliffEscape && !isVerticalEscape)
                {
                    if (!hasLevelFallback)
                    {
                        hasLevelFallback = true;
                        levelFallbackCand = candPos;
                    }
                    continue;
                }

                bool steepCliffDrop = myPos.y - candPos.y > 2.65f;
                float stepDuration = steepCliffDrop ? 2.4f : 1.35f;
                st.CliffStepOffUntil = steepCliffDrop ? (now + stepDuration) : 0f;
                st.UnstickDest = candPos;
                st.UnstickOverrideUntil = now + stepDuration;
                st.UnstickIsPathDetour = false;
                st.NextUnstickTime = now + stepDuration + 0.5f;
                if (stuckH != null)
                {
                    stuckH.Goap.FootStuck = st;
                    AiCore.SetBotMoveOverride(stuckH, AiCore.BotMoveOverrideKind.UnstickSidestep, candPos, st.UnstickOverrideUntil);
                }

                if (!ai.HasEnemyAndCanFireAtHim || targetDist <= 6.2f)
                    SetBotPose(ai, soldier, suppression >= 35f ? SoldierPose.Crouch : SoldierPose.Idle, soldier.m_pose == SoldierPose.Prone, priority: SoldierStancePriority.MovementOverrideOrVault);
                ai.MoveDirectlyToward(candPos, stepDuration);
                FootBotUnsticksCount++;
                return true;
            }

            if (hasLevelFallback && (!roomTrapped || suppressCliffEscape))
            {
                st.CliffStepOffUntil = 0f;
                st.UnstickDest = levelFallbackCand;
                st.UnstickOverrideUntil = now + 1.35f;
                st.UnstickIsPathDetour = false;
                if (stuckH != null)
                {
                    stuckH.Goap.FootStuck = st;
                    AiCore.SetBotMoveOverride(stuckH, AiCore.BotMoveOverrideKind.UnstickSidestep, levelFallbackCand, now + 1.35f);
                }

                if (!ai.HasEnemyAndCanFireAtHim || targetDist <= 6.2f)
                    SetBotPose(ai, soldier, suppression >= 35f ? SoldierPose.Crouch : SoldierPose.Idle, soldier.m_pose == SoldierPose.Prone, priority: SoldierStancePriority.MovementOverrideOrVault);
                ai.MoveDirectlyToward(levelFallbackCand, 1.35f);
                FootBotUnsticksCount++;
                return true;
            }

            // Pass 1b: Intermediate 18-24m detour hop for chronically stalled bots ("rubble-zombie") whose long vanilla
            // A* path repeatedly failed to route across dense ruins/rubble toward a distant (>25m) destination.
            if (!onVehicleHull &&
                !isOnBridge &&
                !ai.IsMoving() &&
                roomTrapAge < 30.0f &&
                st.ConsecutiveUnsticks >= 2 &&
                toEndFlatSq > 25.0f * 25.0f)
            {
                Vector3 hopFwd = AiCore.VecNorm(AiCore.Vec3(toEndX, 0f, toEndZ));
                Vector3 hopRight = AiCore.Vec3(hopFwd.z, 0f, -hopFwd.x);
                float hopDist = AiCore.Clamp(AiCore.Sqrt(toEndFlatSq) * 0.45f, 18.0f, 24.0f);

                for (int hIdx = 0; hIdx < 5; hIdx++)
                {
                    float cosA;
                    float sinA;
                    switch (hIdx)
                    {
                        case 0: cosA = 1.0f; sinA = 0.0f; break;
                        case 1: cosA = 0.848048f; sinA = 0.529919f * sideSign; break;
                        case 2: cosA = 0.848048f; sinA = -0.529919f * sideSign; break;
                        case 3: cosA = 0.529919f; sinA = 0.848048f * sideSign; break;
                        default: cosA = 0.529919f; sinA = -0.848048f * sideSign; break;
                    }

                    Vector3 candDir = AiCore.Vec3(hopFwd.x * cosA + hopRight.x * sinA, hopFwd.y * cosA + hopRight.y * sinA, hopFwd.z * cosA + hopRight.z * sinA);
                    if (!AiCore.TrySnapWalkableGroundProbe(
                            myPos,
                            AiCore.VecAddScaled(in myPos, in candDir, hopDist),
                            6.0f,
                            12.0f,
                            0.55f,
                            2.2f,
                            hasWater && !alreadyInShallowWater,
                            waterLevel,
                            out Vector3 hopPos,
                            2.4f))
                    {
                        continue;
                    }

                    if (hasWater && hopPos.y <= minAllowedWaterY)
                        continue;

                    if (AiCore.TryGetNearbyKnownMine(hopPos, 4.0f, false, out _))
                        continue;

                    st.UnstickDest = hopPos;
                    st.UnstickOverrideUntil = now + 4.5f;
                    st.UnstickIsPathDetour = true;
                    st.NextUnstickTime = now + 4.8f;
                    if (stuckH != null)
                    {
                        stuckH.Goap.FootStuck = st;
                        AiCore.SetBotMoveOverride(stuckH, AiCore.BotMoveOverrideKind.UnstickSidestep, hopPos, now + 4.5f);
                    }
                    AiCore.SetBotMoveDestinationAndRefreshPath(ai, hopPos, 0.25f);
                    FootBotUnsticksCount++;
                    return true;
                }
            }

            // Pass 2: Steep > 18.8 deg hillside or +0.34m curb fallback — route a 4.5m radial contour step through CPathFinding
            // (and if CPathFinding cannot bridge a >= 0.85m ledge drop or elevated cliff step-off, allow direct drop-off override).
            if (!isOnBridge)
            {
                const float slopeStepDist = 4.5f;
                float maxNonTerrainDrop = roomTrapped ? safeCliffDropMax : (onVehicleHull ? 4.2f : (elevatedOrChronicTrap ? 2.85f : 2.0f));
                float slopeUpDelta = destSignificantlyAbove ? 2.2f : 2.0f;
                for (int k = 0; k < tableLen; k++)
                {
                    int a = (rotStart + k) % tableLen;
                    float cosA = _playerUnstickCosTable[a];
                    float sinA = _playerUnstickSinTable[a] * sideSign;
                    Vector3 dir = AiCore.Vec3(fwd.x * cosA + right.x * sinA, fwd.y * cosA + right.y * sinA, fwd.z * cosA + right.z * sinA);
                    if (!elevatedOrChronicTrap && AiCore.IsMovementBlockedByObstacle(waistOrigin, dir, 1.75f))
                        continue;

                    Vector3 probe = AiCore.VecAddScaled(in myPos, in dir, slopeStepDist);
                    // +/-8.0m vertical window covers full 60 deg (normal.y >= 0.50, 4.5 * tan(60) = 7.79m) TerrainCollider
                    // climbs/descents while capping non-terrain rooftops upward at slopeUpDelta and downward drops at maxNonTerrainDrop.
                    if (!AiCore.TrySnapWalkableGroundProbe(myPos, probe, 8.0f, 16.0f, 0.50f, slopeUpDelta, hasWater && !alreadyInShallowWater, waterLevel, out Vector3 candPos, maxNonTerrainDrop))
                        continue;

                    if (hasWater && candPos.y <= minAllowedWaterY)
                        continue;

                    if (AiCore.TryGetNearbyKnownMine(candPos, 4.0f, false, out _))
                        continue;

                    if (elevatedOrChronicTrap &&
                        (!ai.HasPath || myPos.y - candPos.y >= 0.85f || (destSignificantlyAbove && candPos.y >= myPos.y + 0.45f)) &&
                        AiCore.TryValidateAndSnapDirectMicroStep(
                            myPos,
                            candPos,
                            out Vector3 snappedDropDest,
                            out _,
                            onVehicleHull ? 5.0f : 4.8f,
                            onVehicleHull ? 2.85f : (destSignificantlyAbove ? 1.35f : 0.75f),
                            roomTrapped ? safeCliffDropMax : (onVehicleHull ? 4.2f : 2.90f)))
                    {
                        bool steepCliffDrop = myPos.y - snappedDropDest.y > 2.65f;
                        int cappedStuck = st.ConsecutiveUnsticks < 4 ? st.ConsecutiveUnsticks : 4;
                        float duration = steepCliffDrop ? 2.4f : (1.35f + cappedStuck * 0.25f);
                        st.CliffStepOffUntil = steepCliffDrop ? (now + duration) : 0f;
                        st.UnstickDest = snappedDropDest;
                        st.UnstickOverrideUntil = now + duration;
                        st.UnstickIsPathDetour = false;
                        st.NextUnstickTime = now + duration + 0.6f;
                        if (stuckH != null)
                        {
                            stuckH.Goap.FootStuck = st;
                            AiCore.SetBotMoveOverride(stuckH, AiCore.BotMoveOverrideKind.UnstickSidestep, snappedDropDest, st.UnstickOverrideUntil);
                        }

                        if (!ai.HasEnemyAndCanFireAtHim || targetDist <= 6.2f)
                            SetBotPose(ai, soldier, suppression >= 35f ? SoldierPose.Crouch : SoldierPose.Idle, soldier.m_pose == SoldierPose.Prone, priority: SoldierStancePriority.MovementOverrideOrVault);
                        ai.MoveDirectlyToward(snappedDropDest, duration);
                        FootBotUnsticksCount++;
                        return true;
                    }

                    // If trapped >45s, don't spin endlessly on a level A* retry inside the same enclosed shell.
                    if (roomTrapAge >= 45.0f && !suppressCliffEscape && st.ConsecutiveUnsticks >= 4 && AiCore.Abs(candPos.y - myPos.y) < 0.85f)
                        continue;

                    st.CliffStepOffUntil = 0f;
                    st.UnstickOverrideUntil = 0f;
                    st.UnstickIsPathDetour = false;
                    st.NextUnstickTime = now + 2.6f;
                    if (stuckH != null)
                    {
                        stuckH.Goap.FootStuck = st;
                        AiCore.SetBotMoveOverride(stuckH, AiCore.BotMoveOverrideKind.UnstickSidestep, candPos, now + 2.5f);
                    }

                    if (!onVehicleHull && (!ai.HasEnemyAndCanFireAtHim || targetDist <= 6.2f))
                        SetBotPose(ai, soldier, suppression >= 35f ? SoldierPose.Crouch : SoldierPose.Idle, soldier.m_pose == SoldierPose.Prone, priority: SoldierStancePriority.MovementOverrideOrVault);
                    AiCore.ResetBotPathLockout(ai);
                    ai.MoveDestination = candPos;
                    ai.UpdatePath();
                    FootBotUnsticksCount++;
                    return true;
                }
            }

            // Pass 3 (Last Resort): Irrecoverably entombed bot (>45s outdoors/upper-floor, or >90s alone inside
            // a ground-level tunnel/bunker) surrenders cleanly rather than stranding a squad leader / rifleman.
            bool hasNearbyActiveFriendly = false;
            if (isGroundLevelTunnel &&
                roomTrapAge >= 90.0f &&
                st.ConsecutiveUnsticks >= 6 &&
                toEndFlatSq > 25.0f * 25.0f)
            {
                AiCore.EnsureWorldSnapshot();
                string myFac = stuckH != null ? AiCore.GetCachedFaction(stuckH, now) : soldier.faction;
                int wCount = AiCore.WorldSoldierCount;
                for (int i = 0; i < wCount; i++)
                {
                    ref AiCore.SoldierSnapshot ws = ref AiCore.WorldSoldiers[i];
                    if (ws.Ptr == IntPtr.Zero || ws.Ptr == ptr || ws.HasSurrendered || ws.IsInjured ||
                        ReferenceEquals(ws.Ref, null) || !AiCore.AreSameSideFactions(myFac, ws.Faction))
                    {
                        continue;
                    }
                    if (AiCore.Abs(ws.Pos.y - myPos.y) > 4.0f)
                        continue;
                    float dx = ws.Pos.x - myPos.x;
                    float dz = ws.Pos.z - myPos.z;
                    if (dx * dx + dz * dz <= 15.0f * 15.0f)
                    {
                        hasNearbyActiveFriendly = true;
                        break;
                    }
                }
            }

            if (CoverAndStancePolicy.ShouldTriggerStuckTrappedSurrender(
                    roomTrapAge,
                    st.ConsecutiveUnsticks,
                    toEndFlatSq,
                    isGroundLevelTunnel,
                    hasNearbyActiveFriendly) &&
                !onVehicleHull &&
                !isOnBridge &&
                !AiCore.IsAnyHumanPlayerSoldier(soldier) &&
                !(isSl && mySq != null && AiCore.HasAnyHumanPlayerInSquad(mySq)) &&
                !soldier.HasSurrended() &&
                !AiCore.IsSoldierInVehicleOrTransition(soldier) &&
                !ai.HasEnemyAndCanFireAtHim &&
                AiCore.GetRawVisibleTargetPtr(ai) == IntPtr.Zero &&
                AiCore.TryConsumeBotRpcBudget(0.60f))
            {
                st.SurrenderedFromTrap = true;
                if (stuckH != null)
                    stuckH.Goap.FootStuck = st;

                soldier.SetGunTriggerPressed(false);
                VeteranAndTacticsPatches.InvokeInternalBypassSurrender(soldier);
                StuckSurrendersCount++;
                float toEndDist = AiCore.Sqrt(toEndFlatSq);
                BotActionTrace.RecordEvent(soldier, BotTraceEventKind.Surrender, "stuck_trapped", toEndDist, roomTrapAge);
                if (VisionConfig.DebugLogging.Value)
                {
                    AiCore.LogDebug(
                        "StuckSurrender",
                        $"{soldier.faction} bot surrendered after {roomTrapAge:F0}s trapped ({toEndDist:F0}m from dest).");
                }
                return true;
            }

            if (hasLevelFallback)
            {
                st.CliffStepOffUntil = 0f;
                st.UnstickDest = levelFallbackCand;
                st.UnstickOverrideUntil = now + 1.35f;
                st.UnstickIsPathDetour = false;
                if (stuckH != null)
                {
                    stuckH.Goap.FootStuck = st;
                    AiCore.SetBotMoveOverride(stuckH, AiCore.BotMoveOverrideKind.UnstickSidestep, levelFallbackCand, now + 1.35f);
                }

                if (!ai.HasEnemyAndCanFireAtHim || targetDist <= 6.2f)
                    SetBotPose(ai, soldier, suppression >= 35f ? SoldierPose.Crouch : SoldierPose.Idle, soldier.m_pose == SoldierPose.Prone, priority: SoldierStancePriority.MovementOverrideOrVault);
                ai.MoveDirectlyToward(levelFallbackCand, 1.35f);
                FootBotUnsticksCount++;
                return true;
            }

            if (onVehicleHull)
                st.NextUnstickTime = now + 1.4f;
            if (stuckH != null)
                stuckH.Goap.FootStuck = st;
            AiCore.ResetBotPathLockout(ai);
            ai.UpdatePath();
            FootBotUnsticksCount++;
            return false;
        }

        private static void ClearStaleCoverForUnstick(Soldier soldier, IntPtr ptr, ref SquadBlackboard board)
        {
            if (AiCore.TryGetSoldierHandles(ptr, out var staleH))
            {
                staleH.Stance.LocalCoverProtectedUntil = 0f;
                staleH.Goap.Plan = default;
                AiCore.ClearBotMoveOverride(staleH, AiCore.BotMoveOverrideKind.GoapAction);
            }
            AiDestination curDest = soldier.HasDestinationAssigned ? soldier.targetDestination : null;
            if (curDest != null && soldier.nonReachableCovers != null)
                soldier.nonReachableCovers.Add(curDest);

            if (board.FlankerLeftPtr == ptr ||
                (curDest != null && board.FlankLeftCover != null && board.FlankLeftCover.Pointer == curDest.Pointer))
            {
                board.FlankerLeftPtr = IntPtr.Zero;
                board.FlankLeftCover = null;
            }
            if (board.FlankerRightPtr == ptr ||
                (curDest != null && board.FlankRightCover != null && board.FlankRightCover.Pointer == curDest.Pointer))
            {
                board.FlankerRightPtr = IntPtr.Zero;
                board.FlankRightCover = null;
            }

            soldier.CoverPosition(null);
            AiCore.InvalidateTargetDestinationCache(soldier);
        }

        private static bool IsMinePlacementEnvironmentSafe(Soldier sapper, Vector3 myPos, Squad sq, ref SquadBlackboard board)
        {
            if (sapper == null || string.IsNullOrEmpty(sapper.faction))
                return false;

            if (board.HasActiveObjectiveTask && sq != null && sq.currentTask != null)
            {
                if (sq.currentTask.IsInsideTaskArea(myPos, 0.55f) ||
                    (myPos - board.ObjectivePosition).sqrMagnitude < 14.0f * 14.0f)
                {
                    return false;
                }
            }

            if (AiCore.TryGetNearbyKnownMine(myPos, 9.0f, false, out _))
                return false;

            string myFaction = AiCore.GetCachedFaction(sapper);
            if (AiCore.TryGetNearestFriendlySpawnPosition(myFaction, myPos, out Vector3 friendlySpawn) &&
                (myPos - friendlySpawn).sqrMagnitude < 45.0f * 45.0f)
            {
                return false;
            }

            AiCore.EnsureWorldSnapshot();
            var soldiers = AiCore.WorldSoldiers;
            int sCount = AiCore.WorldSoldierCount;
            IntPtr sapperPtr = sapper.Pointer;

            for (int i = 0; i < sCount; i++)
            {
                ref AiCore.SoldierSnapshot sSnap = ref soldiers[i];
                if (sSnap.Ptr == sapperPtr || sSnap.HasSurrendered || sSnap.IsInjured)
                    continue;

                float dSq = (sSnap.Pos - myPos).sqrMagnitude;
                if (AiCore.AreSameSideFactions(myFaction, sSnap.Faction))
                {
                    if (dSq <= 12.0f * 12.0f)
                        return false;
                }
                else if (AiCore.AreEnemyFactions(myFaction, sSnap.Faction))
                {
                    if (dSq <= 22.0f * 22.0f)
                        return false;
                }
            }

            try
            {
                var allVeh = Vehicle.allVehicles;
                if (allVeh != null)
                {
                    int vCount = allVeh.Count;
                    for (int i = 0; i < vCount; i++)
                    {
                        Vehicle v = allVeh[i];
                        if (v == null || v.Pointer == IntPtr.Zero || v.transform == null || v.IsAirVehicle() || v.IsCoverDestroyed())
                            continue;

                        if ((v.transform.position - myPos).sqrMagnitude <= 22.0f * 22.0f)
                            return false;
                    }
                }
            }
            catch { }

            return true;
        }

        private static bool HasRecipeIngredientsInInventory(
            Il2CppSystem.Collections.Generic.List<VirtualItem> items,
            DeployableVehicleRecipy recipe,
            VirtualDeployableVehicle mainItem)
        {
            if (items == null || recipe == null)
                return false;

            var ings = recipe.ingredients;
            if (ings == null || ings.Length == 0)
                return true;

            int ingLen = ings.Length;
            int itemCount = items.Count;
            string mainId = mainItem != null ? mainItem.item_id : null;
            for (int i = 0; i < ingLen; i++)
            {
                string needed = ings[i];
                if (string.IsNullOrEmpty(needed))
                    continue;
                if (!string.IsNullOrEmpty(mainId) && string.Equals(needed, mainId, StringComparison.OrdinalIgnoreCase))
                    continue;

                bool found = false;
                for (int k = 0; k < itemCount; k++)
                {
                    VirtualItem vi = items[k];
                    if (vi != null && !string.IsNullOrEmpty(vi.item_id) &&
                        string.Equals(vi.item_id, needed, StringComparison.OrdinalIgnoreCase))
                    {
                        found = true;
                        break;
                    }
                }
                if (!found)
                    return false;
            }
            return true;
        }

        private static bool TryExecuteSpecialMunitionsAndTripods(
            SoldierAI ai,
            Soldier soldier,
            IntPtr ptr,
            Squad sq,
            ref SquadBlackboard board,
            Vector3 myPos,
            float suppression,
            float dist,
            bool isOnBridge,
            float now)
        {
            if (soldier.inventory == null || soldier.inventory.inventory == null || soldier.inventory.inventory.items == null)
                return false;

            if (soldier.isInHandsAnimation || soldier.isInBodyAnimation || soldier.IsReloading)
                return false;

            AiCore.SoldierFastHandles specH = AiCore.GetOrCreateSoldierHandles(soldier);
            if (specH != null && now < specH.Goap.NextSpecialMunitionTime)
                return false;

            var items = soldier.inventory.inventory.items;
            int itemCount = items.Count;
            if (itemCount <= 0)
                return false;

            bool syncOnline = Photon.Pun.PhotonNetwork.InRoom;

            // 1. Heavy Satchels / Demolition Charges vs bunkers, static emplacements, or enemy armor within throw range
            Spottable demoTarget = ai.visibleTarget != null ? ai.visibleTarget : board.PrimaryTarget;
            if (demoTarget != null && demoTarget.Pointer != IntPtr.Zero && now > soldier.throw_end_time + 5.0f)
            {
                Vehicle targetVeh = demoTarget.TryCast<Vehicle>();
                AiCore.VehicleFastHandles vh = targetVeh != null ? AiCore.GetOrCreateVehicleHandles(targetVeh) : null;
                string myFac = specH != null ? AiCore.GetCachedFaction(specH, now) : soldier.faction;
                bool isHeavyFortifiedOrArmor = targetVeh != null &&
                                               CanInfantryAttackVehicleWithThrowable(targetVeh, myFac) &&
                                               vh != null &&
                                               (vh.IsStaticEmplacement || vh.IsTank || vh.IsWheeledOrTank);
                if (isHeavyFortifiedOrArmor && AiCore.TryGetSpottableCenter(demoTarget, out Vector3 targetPos))
                {
                    float dTarget = Vector3.Distance(myPos, targetPos);
                    for (int i = 0; i < itemCount; i++)
                    {
                        VirtualItem vi = items[i];
                        if (vi == null || !AiCore.TryGetThrowablePrefabInfo(vi, out AiCore.ThrowablePrefabInfo tInfo) || !tInfo.IsSatchelOrHeavyDemo)
                            continue;

                        float maxRange = Mathf.Min(23.0f, soldier.GetGrenadeThrowRange(vi));
                        bool isImpact = tInfo.IsValid && tInfo.Fuse == FuseType.ExplodeOnImpact;
                        bool isPhos = tInfo.IsValid && tInfo.Type == GrenadeType.phosporusGrenade;
                        CombatAndSupportPolicy.ResolveLethalThrowSafetyThresholds(
                            targetIsVehicle: true,
                            isDedicatedAtOrDemo: true,
                            isImpactFuse: isImpact,
                            isPhosphorus: isPhos,
                            explosionRadius: tInfo.IsValid ? tInfo.ExplosionRadius : 0f,
                            out float minSelfDist,
                            out float safeRadius,
                            out float playerSafeRadius);
                        if (dTarget < minSelfDist || dTarget > maxRange)
                            continue;

                        if (!IsSafeToThrowGrenadeAt(soldier, targetPos, dTarget, safeRadius, minSelfDist, playerSafeRadius, ignoreVehicles: true))
                            continue;

                        if (syncOnline && !AiCore.TryConsumeBotRpcBudget(0.45f))
                        {
                            if (specH != null)
                                specH.Goap.NextSpecialMunitionTime = now + 2.5f;
                            return false;
                        }

                        soldier.SetGunTriggerPressed(false);
                        soldier.Throw(vi, demoTarget);
                        AiCore.InvalidateSoldierInventoryCache(specH);
                        if (specH != null)
                            specH.Goap.NextSpecialMunitionTime = now + 12.0f;
                        AiCore.SpecialMunitionsUsedCount++;
                        GoapPlansExecutedCount++;
                        TrySayTacticalVoice(soldier, sq, VoiceManager.VoiceClip.granade, 0.05f);

                        Vector3 away = myPos - targetPos;
                        away.y = 0f;
                        Vector3 awayDir = away.sqrMagnitude > 0.04f ? away.normalized : -soldier.transform.forward;
                        Vector3 sapDest = myPos + awayDir * 9.0f;
                        AiCore.SetBotMoveOverride(specH, AiCore.BotMoveOverrideKind.SapperStepBack, sapDest, now + 3.5f);
                        AiCore.MoveBotTowardPosition(ai, soldier, sapDest, 1.0f, 3.5f);
                        return true;
                    }
                }
            }

            // 2. Wheel-Triggered AT Pressure Mines (FuseType.VehiclePressionFuse == 2) along vehicle approaches!
            //    (Skip unimplemented vanilla InfantryPressionFuse == 1 duds, and only deploy AT mines when enemy ground vehicles exist!)
            if (!isOnBridge &&
                suppression < 5.0f &&
                ai.visibleTarget == null &&
                !ai.HasEnemyAndCanFireAtHim &&
                now > soldier.throw_end_time + 5.0f &&
                (board.ThreatIsArmor || ((board.IsDefendingObjective || (sq != null && sq.order == Order.defend)) && !ai.IsMoving())) &&
                AiCore.AnyEnemyGroundVehiclesPresent(soldier.faction))
            {
                VirtualItem mineItem = null;
                for (int i = 0; i < itemCount; i++)
                {
                    VirtualItem vi = items[i];
                    if (vi == null || !AiCore.IsPressureMineItem(vi, out bool atFlag) || !atFlag)
                        continue;

                    mineItem = vi;
                    break;
                }

                if (mineItem != null && IsMinePlacementEnvironmentSafe(soldier, myPos, sq, ref board))
                {
                    Vector3 fwd = soldier.transform != null ? soldier.transform.forward : Vector3.forward;
                    fwd.y = 0f;
                    fwd = fwd.sqrMagnitude > 0.01f ? fwd.normalized : Vector3.forward;
                    Vector3 tossLandingProbe = myPos + fwd * 3.5f;
                    bool hasMineWl = AiCore.TryGetActiveWaterLevel(out float mineWl);
                    if (Physics.Raycast(tossLandingProbe + Vector3.up * 2.0f, Vector3.down, out RaycastHit mGround, 4.5f, AiCore.GetSolidEnvironmentMask(), QueryTriggerInteraction.Ignore) &&
                        mGround.normal.y >= 0.72f &&
                        (!hasMineWl || mGround.point.y > mineWl + 0.15f))
                    {
                        if (syncOnline && !AiCore.TryConsumeBotRpcBudget(0.45f))
                        {
                            if (specH != null)
                                specH.Goap.NextSpecialMunitionTime = now + 2.5f;
                            return false;
                        }

                        soldier.SetGunTriggerPressed(false);
                        soldier.Throw(mineItem, null);
                        AiCore.InvalidateSoldierInventoryCache(specH);
                        // RefreshActiveLandMinesIfDue tracks the real landed ItemGrenade transform automatically
                        // (no fake 1.15m assumption or janky 6.5m backward SapperStepBack sprint needed!).
                        if (specH != null)
                            specH.Goap.NextSpecialMunitionTime = now + 18.0f;
                        AiCore.SpecialMunitionsUsedCount++;
                        GoapPlansExecutedCount++;
                        return true;
                    }
                }
            }

            // 3. Deployable Tripods / Crew Weapons (VirtualDeployableVehicle -> Soldier.BuildVehicle)
            if (!isOnBridge &&
                !ai.IsMoving() &&
                suppression < 5.0f &&
                ai.visibleTarget == null &&
                !AiCore.HasLowCeilingOverhead(myPos, 2.2f))
            {
                bool hasAxis = false;
                Vector3 axisTarget = Vector3.zero;
                if (board.HasActiveThreat)
                {
                    axisTarget = board.ThreatPosition;
                    hasAxis = true;
                }
                else if (board.HasActiveObjectiveTask)
                {
                    axisTarget = board.ObjectivePosition;
                    hasAxis = true;
                }

                if (hasAxis)
                {
                    float axisDistSq = (axisTarget - myPos).sqrMagnitude;
                    if (axisDistSq >= 30.0f * 30.0f && axisDistSq <= 220.0f * 220.0f)
                    {
                        Vector3 toAxis = axisTarget - myPos;
                        toAxis.y = 0f;
                        Vector3 fwd = soldier.transform.forward;
                        fwd.y = 0f;
                        if (toAxis.sqrMagnitude > 1.0f && fwd.sqrMagnitude > 0.01f &&
                            Vector3.Dot(fwd.normalized, toAxis.normalized) >= 0.25f)
                        {
                            for (int i = 0; i < itemCount; i++)
                            {
                                VirtualItem vi = items[i];
                                if (vi == null)
                                    continue;

                                VirtualDeployableVehicle deployVi = vi.TryCast<VirtualDeployableVehicle>();
                                if (deployVi == null)
                                    continue;

                                ItemObject prefab = null;
                                try { prefab = vi.GetItemPrefab(); } catch { }
                                ItemObjectDeployableVehicle deployObj = prefab != null ? prefab.TryCast<ItemObjectDeployableVehicle>() : null;
                                if (deployObj == null || deployObj.recipies == null || deployObj.recipies.Length == 0)
                                    continue;

                                DeployableVehicleRecipy matched = null;
                                int rLen = deployObj.recipies.Length;
                                for (int r = 0; r < rLen; r++)
                                {
                                    DeployableVehicleRecipy rec = deployObj.recipies[r];
                                    if (rec != null && HasRecipeIngredientsInInventory(items, rec, deployVi))
                                    {
                                        matched = rec;
                                        break;
                                    }
                                }
                                if (matched == null)
                                    continue;

                                if (!soldier.CanBuildVehicle(out Vector3 buildNormal))
                                    continue;

                                if (syncOnline && !AiCore.TryConsumeBotRpcBudget(0.50f))
                                {
                                    if (specH != null)
                                        specH.Goap.NextSpecialMunitionTime = now + 2.5f;
                                    return false;
                                }

                                soldier.SetGunTriggerPressed(false);
                                if (soldier.BuildVehicle(deployVi, matched, deployObj.deploy_animation, buildNormal))
                                {
                                    if (specH != null)
                                        specH.Goap.NextSpecialMunitionTime = now + 18.0f;
                                    AiCore.SpecialMunitionsUsedCount++;
                                    GoapPlansExecutedCount++;
                                    return true;
                                }
                            }
                        }
                    }
                }
            }

            if (specH != null)
                specH.Goap.NextSpecialMunitionTime = now + 2.5f;
            return false;
        }

    }
}
