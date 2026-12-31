using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    public static partial class VeteranAndTacticsPatches
    {
        internal static bool IsMedicConfidentlySafeToHealEnemy(
            SoldierAI ai,
            Soldier medic,
            AiCore.SoldierFastHandles medH,
            Soldier enemyPatient,
            float now,
            bool knownHasWoundedFriendlyNearby = false)
        {
            if (ReferenceEquals(medic, null) || medic == null || medic.Pointer == IntPtr.Zero)
                return false;

            if (medH == null)
                medH = AiCore.GetOrCreateSoldierHandles(medic);
            if (medH == null || medH.Tr == null)
                return false;

            bool medicAliveAndStanding = medic.IsAlive &&
                                         !medic.IsDead &&
                                         !medic.IsInjured &&
                                         !medic.HasSurrended() &&
                                         !medic.IsCharging();
            bool medicBleeding = medic.isBleeding;
            bool medicInVehOrCarry = AiCore.IsSoldierInVehicleOrTransition(medic) || medic.IsCarryingBody();
            if (!medicAliveAndStanding || medicBleeding || medicInVehOrCarry || knownHasWoundedFriendlyNearby)
                return false;

            float suppression = medic.GetSuppressionValue();
            bool underFireRecently = now < medH.Vision.UnderFireUntil ||
                                     (medH.Vision.UnderFireStartedAt > 0f && (now - medH.Vision.UnderFireStartedAt) < 8.0f);
            SoldierAI effAi = !ReferenceEquals(ai, null) && ai != null ? ai : medH.Ai;
            bool hasVisibleEnemy = !ReferenceEquals(effAi, null) &&
                                   effAi != null &&
                                   (effAi.HasEnemyAndCanFireAtHim || AiCore.GetRawVisibleTargetPtr(effAi) != IntPtr.Zero);
            float medicHarm = medH.Emergent.HasDecision
                ? Mathf.Max(medH.Emergent.SmoothedHarmNow, medH.Emergent.CurrentDecision.TotalHarm)
                : 0f;

            // Fast O(1) rejection before touching world snapshots or spatial checks
            if (suppression >= 6.0f || underFireRecently || hasVisibleEnemy || medicHarm >= 0.16f)
                return false;

            string myFaction = AiCore.GetCachedFaction(medH, now);
            if (string.IsNullOrEmpty(myFaction))
                return false;

            Vector3 medicPos = medH.Tr.position;
            Vector3 patPos = (!ReferenceEquals(enemyPatient, null) && enemyPatient != null && enemyPatient.transform != null)
                ? enemyPatient.transform.position
                : medicPos;

            float patientSpotHarm = 0f;
            Squad sq = AiCore.GetCachedSquad(medH, now);
            if (!ReferenceEquals(sq, null) &&
                sq.Pointer != IntPtr.Zero &&
                _squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard b) &&
                b.HasActiveThreat &&
                (b.ThreatPosition - medicPos).sqrMagnitude <= 55.0f * 55.0f)
            {
                patientSpotHarm = 0.35f;
            }

            bool underShelling = TryGetActiveEnemyShellingPocket(myFaction, medicPos, now, out _, out _);
            bool enemyPlaneOverhead = AiCore.IsEnemyAircraftOverhead(medicPos, myFaction, 130.0f, 12.0f, 170.0f) &&
                                      !AiCore.HasLowCeilingOverhead(medicPos, 4.5f);
            if (patientSpotHarm >= 0.20f || underShelling || enemyPlaneOverhead)
                return false;

            AiCore.EnsureWorldSnapshot();

            bool hasWoundedFriendlyNearby = false;
            var injured = AiCore.WorldInjuredSoldiers;
            int injCount = AiCore.WorldInjuredSoldierCount;
            for (int i = 0; i < injCount; i++)
            {
                ref AiCore.SoldierSnapshot iSnap = ref injured[i];
                if (!iSnap.IsInjured || iSnap.Ptr == medH.Ptr || iSnap.IsOnVehicle || iSnap.Ref == null)
                    continue;
                if (!AiCore.AreSameSideFactions(myFaction, iSnap.Faction))
                    continue;
                if ((iSnap.Pos - medicPos).sqrMagnitude > 45.0f * 45.0f)
                    continue;
                Soldier fPat = iSnap.Ref;
                if (!fPat.IsDead && fPat.IsInjured && !fPat.IsCarried() && !fPat.IsOnVehicle() && !fPat.HasSurrended())
                {
                    hasWoundedFriendlyNearby = true;
                    break;
                }
            }

            bool hasActiveCombatEnemyNearby = false;
            if (!hasWoundedFriendlyNearby)
            {
                var soldiers = AiCore.WorldSoldiers;
                int solCount = AiCore.WorldSoldierCount;
                for (int i = 0; i < solCount; i++)
                {
                    ref AiCore.SoldierSnapshot sSnap = ref soldiers[i];
                    if (sSnap.Ptr == IntPtr.Zero ||
                        sSnap.Ptr == medH.Ptr ||
                        sSnap.HasSurrendered ||
                        sSnap.IsInjured ||
                        !AiCore.AreEnemyFactions(myFaction, sSnap.Faction))
                    {
                        continue;
                    }

                    if (sSnap.IsOnVehicle)
                    {
                        // Skip high-altitude aircraft (covered by IsEnemyAircraftOverhead); treat crewed ground vehicles/turrets within 60m/50m as active threats.
                        if ((sSnap.Pos.y - medicPos.y) <= 15.0f &&
                            ((sSnap.Pos - medicPos).sqrMagnitude <= 60.0f * 60.0f ||
                             (sSnap.Pos - patPos).sqrMagnitude <= 50.0f * 50.0f))
                        {
                            hasActiveCombatEnemyNearby = true;
                            break;
                        }
                    }
                    else
                    {
                        if ((sSnap.Pos - medicPos).sqrMagnitude <= 36.0f * 36.0f ||
                            (sSnap.Pos - patPos).sqrMagnitude <= 28.0f * 28.0f)
                        {
                            hasActiveCombatEnemyNearby = true;
                            break;
                        }
                    }
                }
            }

            return CombatAndSupportPolicy.EvaluateMedicConfidentlySafeForEnemyHeal(
                medicAliveAndStanding,
                medicBleeding,
                medicInVehOrCarry,
                suppression,
                underFireRecently,
                hasVisibleEnemy,
                hasActiveCombatEnemyNearby,
                medicHarm,
                patientSpotHarm,
                underShelling,
                enemyPlaneOverhead,
                hasWoundedFriendlyNearby);
        }

        private static void ClearMedicHealDestinationState(Soldier medic, AiCore.SoldierFastHandles medH, SoldierAI ai)
        {
            if (medH != null)
            {
                medH.Goap.MedicHealStartTime = 0f;
                medH.Goap.MedicHealTargetPtr = IntPtr.Zero;
                medH.Goap.MedicCloseApproachSince = 0f;
            }
            if (medic != null && medic.Pointer != IntPtr.Zero)
            {
                medic.CoverPosition(null);
                AiCore.InvalidateTargetDestinationCache(medic);
            }
            if (ai != null && ai.Pointer != IntPtr.Zero)
            {
                ai.moveDirectlyToward_end = 0f;
                ai.Stop(true);
            }
        }

        internal static bool IsActivelyHealingTeammate(Soldier soldier, out MedicHealingDestination healDest)
        {
            healDest = null;
            if (soldier == null || soldier.Pointer == IntPtr.Zero)
                return false;

            float now = Time.time;
            AiCore.SoldierFastHandles medH = AiCore.GetOrCreateSoldierHandles(soldier);
            if (medH != null &&
                now < medH.Goap.ActiveSyringeHealUntil &&
                (soldier.isInBodyAnimation || soldier.isInHandsAnimation))
            {
                return true;
            }

            IntPtr rawDestPtr = AiCore.GetRawTargetDestinationPtr(soldier);
            if (rawDestPtr == IntPtr.Zero)
                return false;

            if (medH != null)
            {
                if (rawDestPtr != medH.CachedDestPtr)
                    medH.NextDestCheckTime = 0f;
                if (AiCore.ResolveTargetDestination(medH) != AiCore.CachedDestKind.MedicHeal)
                    return false;
                healDest = medH.CachedHealDest;
            }
            else
            {
                healDest = soldier.targetDestination.TryCast<MedicHealingDestination>();
            }
            if (healDest == null)
                return false;

            bool isLocalBot = medH != null && AiCore.IsLocallyOwnedBot(medH);
            Soldier patient = healDest.soldierToHealUp;
            if (patient == null ||
                patient.Pointer == IntPtr.Zero ||
                patient.IsDead ||
                patient.IsOnVehicle() ||
                patient.IsCarried() ||
                patient.HasSurrended() ||
                healDest.coverReached ||
                !patient.IsInjured ||
                (isLocalBot && !AiCore.HasUsableSyringe(soldier)))
            {
                if (patient != null && patient.Pointer != IntPtr.Zero)
                    ReleaseMedicClaimForSoldier(soldier.Pointer, patient.Pointer);
                ClearMedicHealDestinationState(soldier, medH, medH != null ? medH.Ai : null);
                healDest = null;
                return false;
            }

            if (isLocalBot)
            {
                string medFac = AiCore.GetCachedFaction(medH, now);
                string patFac = AiCore.GetCachedFaction(patient);
                if (AiCore.AreEnemyFactions(medFac, patFac) &&
                    !IsMedicConfidentlySafeToHealEnemy(medH.Ai, soldier, medH, patient, now))
                {
                    ReleaseMedicClaimForSoldier(soldier.Pointer, patient.Pointer);
                    ClearMedicHealDestinationState(soldier, medH, medH.Ai);
                    healDest = null;
                    return false;
                }
            }

            if (soldier.transform != null && patient.transform != null)
            {
                Vector3 myPos = soldier.transform.position;
                Vector3 patPos = patient.transform.position;
                float vertDelta = Mathf.Abs(patPos.y - myPos.y);
                Vector2 flatDelta = new Vector2(patPos.x - myPos.x, patPos.z - myPos.z);
                float flatDistSq = flatDelta.sqrMagnitude;
                if (vertDelta > 4.5f && flatDistSq < 12f * 12f)
                {
                    if (medH != null)
                    {
                        medH.Goap.MedicUnreachablePatientPtr = patient.Pointer;
                        medH.Goap.MedicUnreachableUntil = now + 12.0f;
                    }
                    ReleaseMedicClaimForSoldier(soldier.Pointer, patient.Pointer);
                    ClearMedicHealDestinationState(soldier, medH, medH != null ? medH.Ai : null);
                    healDest = null;
                    return false;
                }

                // Abort unreachable or close-obstacle-stalled heal attempts cleanly instead of hovering forever
                if (medH != null)
                {
                    if (medH.Goap.MedicHealTargetPtr != patient.Pointer || medH.Goap.MedicHealStartTime <= 0f)
                    {
                        medH.Goap.MedicHealTargetPtr = patient.Pointer;
                        medH.Goap.MedicHealStartTime = now;
                        medH.Goap.MedicCloseApproachSince = 0f;
                    }
                    else
                    {
                        if (flatDistSq <= 36.0f)
                        {
                            if (medH.Goap.MedicCloseApproachSince <= 0f)
                                medH.Goap.MedicCloseApproachSince = now;
                        }
                        else if (flatDistSq > 49.0f)
                        {
                            medH.Goap.MedicCloseApproachSince = 0f;
                        }

                        float closeElapsed = medH.Goap.MedicCloseApproachSince > 0f
                            ? (now - medH.Goap.MedicCloseApproachSince)
                            : 0f;
                        if (CombatAndSupportPolicy.ShouldAbortStalledMedicApproach(
                                isActivelySyringing: false,
                                now - medH.Goap.MedicHealStartTime,
                                closeElapsed,
                                flatDistSq))
                        {
                            medH.Goap.MedicUnreachablePatientPtr = patient.Pointer;
                            medH.Goap.MedicUnreachableUntil = now + 12.0f;
                            ReleaseMedicClaimForSoldier(soldier.Pointer, patient.Pointer);
                            ClearMedicHealDestinationState(soldier, medH, medH.Ai);
                            healDest = null;
                            return false;
                        }
                    }
                }
            }

            return true;
        }

        internal static void DriveMedicHealingApproach(
            SoldierAI ai,
            Soldier medic,
            AiCore.SoldierFastHandles medH,
            MedicHealingDestination healDest,
            float now)
        {
            if (ai == null ||
                medic == null ||
                healDest == null ||
                healDest.coverReached ||
                medic.isInBodyAnimation ||
                (medH != null && now < medH.Goap.ActiveSyringeHealUntil))
            {
                return;
            }

            Soldier patient = healDest.soldierToHealUp;
            if (patient == null ||
                patient.Pointer == IntPtr.Zero ||
                patient.IsDead ||
                !patient.IsInjured ||
                patient.IsCarried() ||
                patient.IsOnVehicle() ||
                patient.HasSurrended())
            {
                if (patient != null && patient.Pointer != IntPtr.Zero)
                    ReleaseMedicClaimForSoldier(medic.Pointer, patient.Pointer);
                ClearMedicHealDestinationState(medic, medH, ai);
                return;
            }

            if (medH != null && AiCore.IsLocallyOwnedBot(medH))
            {
                string medFac = AiCore.GetCachedFaction(medH, now);
                string patFac = AiCore.GetCachedFaction(patient);
                if (AiCore.AreEnemyFactions(medFac, patFac) &&
                    !IsMedicConfidentlySafeToHealEnemy(ai, medic, medH, patient, now))
                {
                    ReleaseMedicClaimForSoldier(medic.Pointer, patient.Pointer);
                    ClearMedicHealDestinationState(medic, medH, ai);
                    return;
                }
            }

            Transform medTr = medH != null && medH.Tr != null ? medH.Tr : medic.transform;
            Transform patTr = patient.transform;
            if (medTr == null || patTr == null)
                return;

            if (medH != null && medH.MoveOverride.Kind != AiCore.BotMoveOverrideKind.None)
            {
                medH.MoveOverride = default;
            }

            Vector3 medicPos = medTr.position;
            Vector3 patPos = patTr.position;

            Vector3 moveDiff = ai.MoveDestination - patPos;
            if (moveDiff.sqrMagnitude > 0.25f * 0.25f)
            {
                ai.MoveDestination = patPos;
            }

            float dx = patPos.x - medicPos.x;
            float dy = patPos.y - medicPos.y;
            float dz = patPos.z - medicPos.z;
            float flatDistSq = dx * dx + dz * dz;
            float dist3DSq = flatDistSq + dy * dy;
            float vertDelta = Mathf.Abs(dy);

            float totalElapsed = 0f;
            float closeElapsed = 0f;
            if (medH != null)
            {
                if (medH.Goap.MedicHealTargetPtr != patient.Pointer || medH.Goap.MedicHealStartTime <= 0f)
                {
                    medH.Goap.MedicHealTargetPtr = patient.Pointer;
                    medH.Goap.MedicHealStartTime = now;
                    medH.Goap.MedicCloseApproachSince = 0f;
                }
                else
                {
                    totalElapsed = now - medH.Goap.MedicHealStartTime;
                }

                if (flatDistSq <= 36.0f && vertDelta <= 2.4f)
                {
                    if (medH.Goap.MedicCloseApproachSince <= 0f)
                        medH.Goap.MedicCloseApproachSince = now;
                    closeElapsed = now - medH.Goap.MedicCloseApproachSince;
                }
                else if (flatDistSq > 49.0f)
                {
                    medH.Goap.MedicCloseApproachSince = 0f;
                }
            }

            bool hasUsableSyringe = AiCore.HasUsableSyringe(medic);
            bool solidBlocked = false;
            if (flatDistSq <= 3.6f * 3.6f &&
                vertDelta <= 2.4f &&
                Physics.Linecast(
                    medicPos + Vector3.up * 0.85f,
                    patPos + Vector3.up * 0.55f,
                    out RaycastHit blockHit,
                    AiCore.GetMovementObstacleMask(),
                    QueryTriggerInteraction.Ignore))
            {
                solidBlocked = !AiCore.IsTerrainCollider(blockHit.collider) || Mathf.Abs(blockHit.normal.y) < 0.62f;
            }

            MedicApproachDecision decision = CombatAndSupportPolicy.EvaluateMedicApproachDecision(
                hasUsableSyringe,
                flatDistSq,
                dist3DSq,
                vertDelta,
                closeElapsed,
                totalElapsed,
                solidBlocked,
                medic.IsReloading);

            switch (decision)
            {
                case MedicApproachDecision.AbortStalledOrNoSyringe:
                    if (medH != null && hasUsableSyringe)
                    {
                        medH.Goap.MedicUnreachablePatientPtr = patient.Pointer;
                        medH.Goap.MedicUnreachableUntil = now + 12.0f;
                    }
                    ReleaseMedicClaimForSoldier(medic.Pointer, patient.Pointer);
                    ClearMedicHealDestinationState(medic, medH, ai);
                    return;

                case MedicApproachDecision.WaitForReload:
                    ai.moveDirectlyToward_end = 0f;
                    ai.Stop(true);
                    return;

                case MedicApproachDecision.TriggerSyringe:
                    if (medic.IsReloading && closeElapsed >= 3.0f)
                        medic.IsReloading = false;
                    if (medic.stopHandsAnim_end >= now)
                        medic.stopHandsAnim_end = now - 0.01f;
                    if (medic.stopBodyAnim_end >= now && (medH == null || now >= medH.Goap.ActiveSyringeHealUntil))
                        medic.stopBodyAnim_end = now - 0.01f;

                    ai.moveDirectlyToward_end = 0f;
                    ai.Stop(true);
                    healDest.OnCoverReached(medic);

                    if (!medic.isInBodyAnimation && (medH == null || now >= medH.Goap.ActiveSyringeHealUntil))
                    {
                        if (medH != null)
                        {
                            medH.Goap.MedicUnreachablePatientPtr = patient.Pointer;
                            medH.Goap.MedicUnreachableUntil = now + 6.0f;
                        }
                        ReleaseMedicClaimForSoldier(medic.Pointer, patient.Pointer);
                        ClearMedicHealDestinationState(medic, medH, ai);
                    }
                    return;

                case MedicApproachDecision.DirectMicroStep:
                    if (!ai.IsMoving() || closeElapsed >= 0.35f)
                        ai.MoveDirectlyToward(patPos, 0.55f);
                    return;

                case MedicApproachDecision.PathfindApproach:
                default:
                    if (ai.moveDirectlyToward_end > now)
                        ai.moveDirectlyToward_end = 0f;
                    if (!ai.IsMoving() && !ai.HasPathRequest && AiCore.CanBotMoveAutonomously(medic))
                    {
                        ai.moveDirectlyToward_end = 0f;
                        ai.UpdatePath();
                    }
                    return;
            }
        }

        // =====================================================================
        // Audible Native Faction Voice Callouts (F.E.A.R.-Style Plan Telegraphing)
        // =====================================================================
        internal static void TrySayTacticalVoice(Soldier soldier, Squad squad, VoiceManager.VoiceClip clip, float delay = 0.1f)
        {
            if (!VisionConfig.EnableTacticalVoiceCallouts.Value ||
                soldier == null ||
                !soldier.IsAlive ||
                AiCore.IsAnyHumanPlayerSoldier(soldier) ||
                soldier.HasSurrended() ||
                soldier.IsVoiceLocked ||
                soldier.IsTalking())
            {
                return;
            }

            float now = Time.time;
            if (now < soldier.skip_say_time || now < soldier.sayDelayedEnd)
                return;

            AiCore.SoldierFastHandles voiceH = AiCore.GetOrCreateSoldierHandles(soldier);
            if (voiceH != null && now < voiceH.Goap.NextSoldierVoiceTime)
                return;

            if (ClassifyVoiceClip(clip) == Logic.VoiceCalloutClass.TacticalNonUrgent &&
                !TryConsumeCrossSquadNonUrgentVoice(soldier, clip))
            {
                return;
            }

            if (squad != null && squad.Pointer != IntPtr.Zero)
            {
                IntPtr sqPtr = squad.Pointer;
                if (_nextSquadVoiceTime.TryGetValue(sqPtr, out float nextSqVoice) && now < nextSqVoice)
                    return;
                _nextSquadVoiceTime[sqPtr] = now + 5.5f;
            }

            if (voiceH != null)
            {
                voiceH.Goap.NextSoldierVoiceTime = now + 9.0f;
            }

            try
            {
                clip = AiCore.ResolveSafeVoiceClip(soldier, clip, allowYesVariation: true);

                // Local 3D spatialized audio: native Soldier.Say (0x18076144C) automatically checks Creature.IsLodded2()
                // against the active rendering camera—so first-person, vehicle, and Free/Spectator Camera (F) all hear
                // nearby bots naturally anywhere on the map with zero RPC cost!
                soldier.Say(clip, delay, -1, null);

                // In Multiplayer Co-op, only spend a Photon SyncSay packet when a remote human player's soldier is within earshot (<= 75m)!
                if (Photon.Pun.PhotonNetwork.InRoom &&
                    soldier.transform != null &&
                    AiCore.IsNearAnyRemotePlayer(soldier.transform.position, 75.0f) &&
                    AiCore.TryConsumeBotRpcBudget(0.50f, AiCore.BotRpcPriority.Low))
                {
                    soldier.SyncSay(clip, -1);
                }
            }
            catch { }
        }

        // =====================================================================
        // Tier 3: Radioman-Gated Team Intel & Multi-Squad Net GOAP Planner
        // =====================================================================
        internal static bool IsMountedOnGroundVehicle(Soldier s)
        {
            if (s == null || !s.IsOnVehicle())
                return false;

            Vehicle veh = s.GetCurrentVehicle();
            AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(veh);
            return vh != null && !vh.IsParachute && !vh.IsStaticEmplacement && vh.IsWheeledOrTank;
        }

        internal static bool HasLiveRadioOrRelayLink(Squad sq)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero)
                return false;

            if (!VisionConfig.EnableRadiomanIntelNet.Value)
                return true;

            // O(1) lookup from AiCore's flat 0.35s WorldSnapshot (eliminates nested O(N^2)/O(N^3) Squad.AllSquads scans!)
            if (AiCore.TryGetSquadSnapshot(sq.Pointer, out AiCore.SquadSnapshot snap))
                return snap.HasRadioOrRelay;

            bool isPlayerSq = AiCore.HasAnyHumanPlayerInSquad(sq);
            Soldier leader = sq.Leader;
            bool leaderAlive = leader != null && leader.IsAlive && leader.transform != null;

            if (leaderAlive && leader.IsOnVehicle())
            {
                AiCore.VehicleFastHandles lvh = AiCore.GetOrCreateVehicleHandles(leader.GetCurrentVehicle());
                if (lvh != null && !lvh.IsParachute && !lvh.IsStaticEmplacement && (lvh.IsWheeledOrTank || lvh.IsAir))
                    return true;
            }

            Soldier rad = sq.GetRadioman();
            if (rad == null || !rad.IsAlive || rad.HasSurrended() || rad.transform == null)
                return false;

            if (!leaderAlive)
                return true;

            float maxDistSq = isPlayerSq ? (95f * 95f) : (60f * 60f);
            return (rad.transform.position - leader.transform.position).sqrMagnitude <= maxDistSq;
        }

        internal static bool IsNoRadiomanMissionFallbackActiveForFaction(string faction)
        {
            if (!AiCore.ActiveMissionOverrides.AllowRadioCommandNet)
                return true;
            if (!AiCore.ActiveMissionOverrides.NoRadiomanHqFallback || string.IsNullOrEmpty(faction))
                return false;
            int sideIdx = EmergentRuntimeBridge.ResolveSideIndex(faction);
            return !AiCore.SideEverObservedRadioAsset[sideIdx];
        }

        internal static bool IsSquadConnectedToRadioNet(Squad sq)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero)
                return false;

            if (HasLiveRadioOrRelayLink(sq))
                return true;

            string sqFac = null;
            if (AiCore.TryGetSquadSnapshot(sq.Pointer, out AiCore.SquadSnapshot snap) && !string.IsNullOrEmpty(snap.Faction))
                sqFac = snap.Faction;
            else if (sq.Leader != null && !string.IsNullOrEmpty(sq.Leader.faction))
                sqFac = sq.Leader.faction;

            if (!string.IsNullOrEmpty(sqFac) && IsNoRadiomanMissionFallbackActiveForFaction(sqFac))
                return true;

            // Newly spawned squads without a Radioman (e.g. AT squads, Sniper/Mortar/Engineer teams)
            // receive ONE initial command from the Team Net on spawn before going off-grid until they
            // physically link up within 45m of a Radio-Connected squad or friendly vehicle!
            return !_initialHqSpawnBriefingConsumed.Contains(sq.Pointer);
        }

        internal static void ConsumeInitialHqSpawnBriefingIfNoRadio(Squad sq)
        {
            if (sq != null && sq.Pointer != IntPtr.Zero && !HasLiveRadioOrRelayLink(sq))
            {
                _initialHqSpawnBriefingConsumed.Add(sq.Pointer);
            }
        }

        internal static bool CanBroadcastEnemyContactToTeamNet(Squad enemySquad, Vector3 enemyPos, string enemyFaction, bool isEnemyVehicle = false)
        {
            if (!VisionConfig.EnableRadiomanIntelNet.Value)
                return true;

            if (enemySquad != null && (enemySquad.isMarked || enemySquad.isMarkedPinPoint || enemySquad.isHalfMarked))
                return true;

            // Aerial Recon Broadcast: Friendly aircraft flying overhead have cockpit radios and can report
            // spotted enemy tanks/vehicles across the map to the Team Net!
            if (isEnemyVehicle && _airborneAircraft.Count > 0)
            {
                for (int a = 0; a < _airborneAircraft.Count; a++)
                {
                    AirborneAircraftInfo planeInfo = _airborneAircraft[a];
                    if (planeInfo.Faction != enemyFaction &&
                        planeInfo.Plane != null &&
                        planeInfo.Plane.Pointer != IntPtr.Zero &&
                        !planeInfo.Plane.isGrounded &&
                        planeInfo.Plane.CanFight() &&
                        (planeInfo.Position - enemyPos).sqrMagnitude <= 650f * 650f)
                    {
                        return true;
                    }
                }
            }

            AiCore.EnsureWorldSnapshot();
            int sqCount = AiCore.WorldSquadCount;
            if (sqCount == 0)
                return true;

            var squads = AiCore.WorldSquads;
            for (int i = 0; i < sqCount; i++)
            {
                ref AiCore.SquadSnapshot fSnap = ref squads[i];
                if (!fSnap.LeaderIsAlive || string.IsNullOrEmpty(fSnap.Faction) || fSnap.Faction == enemyFaction)
                    continue;

                if ((fSnap.RefPos - enemyPos).sqrMagnitude > 190f * 190f)
                    continue;

                if (fSnap.HasRadioOrRelay || IsNoRadiomanMissionFallbackActiveForFaction(fSnap.Faction))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Tier 3 Team Net GOAP Planner: Treats each Faction's Radio Net as a strategic commander playing
        /// the match with whatever Infantry Squads and Combat Vehicles can hear it:
        ///   1. Multi-Squad / Combined-Arms "Anvil & Hammer": An engaged Infantry Squad OR Tank/Vehicle Anvil
        ///      pins the enemy + calls radio support while a nearby Radio-Connected Infantry Squad flanks wide (`AttackFromSide`).
        ///   2. Single-Squad "Pin & Envelop": When a connected squad's own MG gunners pin the threat and no neighbor
        ///      squad is nearby, the Squad Leader orders a local flank toward covered terrain.
        ///   3. Multi-Squad Objective Pincers: When 2+ connected squads advance on the same objective, additional
        ///      squads swing left/right (`AttackFromSide`) rather than funneling down the same center line.
        /// Disconnected squads (no Radioman and >45m from friendly forces) cannot hear the Team Net and fight on their own.
        /// </summary>
        internal struct ActiveBarragePocket
        {
            public Vector3 Position;
            public float Radius;
            public string Faction;
            public float ExpireTime;
            public bool IsFriendlyRadioStrike;
            public int HitCount;
            public bool IsPendingRequest;
            public IntPtr SourceSquadPtr;
            public bool IsConfirmed;
            public bool HasActiveBattery;
            public float GraceExpiresAt;
        }

        private static ActiveBarragePocket[] _friendlyArtilleryZones = new ActiveBarragePocket[16];
        private static int _friendlyArtilleryZoneCount;
        private static float _nextFriendlyArtilleryRefreshTime;
        private static readonly float[] _lastAiExplosiveArtilleryTime = new float[2];
        private static readonly float[] _lastAiSmokeArtilleryTime = new float[2];
        private static readonly ActiveBarragePocket[] _activeShellingPockets = new ActiveBarragePocket[16];
        private static int _shellingPocketRingHead;
        private static float _nextLocalArtyWarnToastTime;
        private static float _nextCoopArtyWarnChatTime;
        private static float _nextArtyZoneAnomalyLogTime;
        private static Vector3 _lastCoopArtyWarnPos;
        private static readonly HashSet<IntPtr> _reusableActiveArtySquadPtrs = new HashSet<IntPtr>(16);
        private static readonly HashSet<IntPtr> _reusableCountedArtyVehPtrs = new HashSet<IntPtr>(16);
        private static readonly bool[] _reusableSideHasReadyHeArty = new bool[2];
        private static readonly bool[] _reusableSideHasHumanHeArty = new bool[2];

        internal static ActiveBarragePocket[] FriendlyArtilleryZones => _friendlyArtilleryZones;
        internal static int FriendlyArtilleryZoneCount => _friendlyArtilleryZoneCount;
        internal static ActiveBarragePocket[] ActiveShellingPockets => _activeShellingPockets;

        internal static void ClearBarrageCoordinationCaches()
        {
            _friendlyArtilleryZoneCount = 0;
            _nextFriendlyArtilleryRefreshTime = 0f;
            _lastAiExplosiveArtilleryTime[0] = 0f;
            _lastAiExplosiveArtilleryTime[1] = 0f;
            _lastAiSmokeArtilleryTime[0] = 0f;
            _lastAiSmokeArtilleryTime[1] = 0f;
            _shellingPocketRingHead = 0;
            _nextLocalArtyWarnToastTime = 0f;
            _nextCoopArtyWarnChatTime = 0f;
            _nextArtyZoneAnomalyLogTime = 0f;
            _lastCoopArtyWarnPos = Vector3.zero;
            _reusableActiveArtySquadPtrs.Clear();
            _reusableCountedArtyVehPtrs.Clear();
            _reusableSideHasReadyHeArty[0] = false;
            _reusableSideHasReadyHeArty[1] = false;
            _reusableSideHasHumanHeArty[0] = false;
            _reusableSideHasHumanHeArty[1] = false;
            Array.Clear(_friendlyArtilleryZones, 0, _friendlyArtilleryZones.Length);
            Array.Clear(_activeShellingPockets, 0, _activeShellingPockets.Length);
        }

        internal static void AuditFriendlyArtilleryZonesForWatchdog(float now)
        {
            if (_friendlyArtilleryZoneCount <= 0)
                return;

            int keepCount = 0;
            for (int i = 0; i < _friendlyArtilleryZoneCount; i++)
            {
                ActiveBarragePocket z = _friendlyArtilleryZones[i];
                bool invalid = !z.IsConfirmed || !z.HasActiveBattery;
                if (!invalid && (now > z.GraceExpiresAt + 2.5f || now > z.ExpireTime + 2.5f))
                    invalid = true;

                Soldier sqLeader = null;
                if (z.SourceSquadPtr != IntPtr.Zero &&
                    AiCore.TryGetSquadSnapshot(z.SourceSquadPtr, out AiCore.SquadSnapshot sqSnap))
                {
                    sqLeader = sqSnap.Leader;
                    if (!invalid &&
                        !z.IsPendingRequest &&
                        now > _nextFriendlyArtilleryRefreshTime + 2.5f)
                    {
                        try
                        {
                            if (sqSnap.Ref == null ||
                                !sqSnap.Ref.RadioRequestActiveAndConfirmed() ||
                                !sqSnap.Ref.RadioRequestIsExplosiveArtillery)
                            {
                                invalid = true;
                            }
                        }
                        catch
                        {
                            invalid = true;
                        }
                    }
                }
                else if (!invalid &&
                         !z.IsPendingRequest &&
                         z.SourceSquadPtr != IntPtr.Zero &&
                         now > _nextFriendlyArtilleryRefreshTime + 2.5f)
                {
                    invalid = true;
                }

                if (!invalid)
                {
                    _friendlyArtilleryZones[keepCount++] = z;
                    continue;
                }

                AiCore.AnomalyArtyZoneCount++;
                Soldier anchor = sqLeader;
                if (anchor == null && PlayerController.currentController != null)
                    anchor = PlayerController.currentController.ControlledCharacter;
                if (anchor == null && AiCore.WorldSoldierCount > 0)
                    anchor = AiCore.WorldSoldiers[0].Ref;
                if (anchor != null)
                    BotActionTrace.RecordEvent(anchor, BotTraceEventKind.AnomalyAlert, "phantom_arty_zone", z.Radius, now - z.GraceExpiresAt);

                if (now >= _nextArtyZoneAnomalyLogTime || now + 5.0f < _nextArtyZoneAnomalyLogTime)
                {
                    _nextArtyZoneAnomalyLogTime = now + 5.0f;
                    AiCore.EnqueueAsyncLog(true, $"[Watchdog:ArtyZone] Evicted phantom/stale friendly barrage pocket (confirmed={z.IsConfirmed}, battery={z.HasActiveBattery}, pending={z.IsPendingRequest}, pastGrace={(now - z.GraceExpiresAt):F1}s, fac='{z.Faction}', total={AiCore.AnomalyArtyZoneCount}).");
                }
            }
            _friendlyArtilleryZoneCount = keepCount;
        }

        private static void RefreshLiveFriendlyArtilleryBatteries(bool isHostOrSp)
        {
            _reusableActiveArtySquadPtrs.Clear();
            _reusableCountedArtyVehPtrs.Clear();
            _reusableSideHasReadyHeArty[0] = false;
            _reusableSideHasReadyHeArty[1] = false;
            _reusableSideHasHumanHeArty[0] = false;
            _reusableSideHasHumanHeArty[1] = false;

            int solCount = AiCore.WorldSoldierCount;
            var soldiers = AiCore.WorldSoldiers;
            for (int i = 0; i < solCount; i++)
            {
                ref AiCore.SoldierSnapshot sSnap = ref soldiers[i];
                if (!sSnap.IsOnVehicle || sSnap.Ref == null || string.IsNullOrEmpty(sSnap.Faction))
                    continue;

                Vehicle veh = sSnap.Ref.GetCurrentVehicle();
                if (veh == null || veh.Pointer == IntPtr.Zero || veh.IsDisabled())
                    continue;

                Seats seat = sSnap.Ref.GetCurrentVehicleSeat();
                Turret turret = (seat != null && seat.connectedTurret != null)
                    ? seat.connectedTurret
                    : veh.GetMainTurret(true);
                bool isArtyVeh = veh.IsArtillery();
                bool turretHasHe = false;
                if (turret != null && turret.Pointer != IntPtr.Zero)
                {
                    turret.CheckBullets(out bool hasHe, out bool hasAp, out _, out _);
                    turretHasHe = hasHe || (isArtyVeh && hasAp);
                    if (turretHasHe)
                    {
                        TurretGun tg = turret.TryCast<TurretGun>();
                        if (tg != null && tg.Pointer != IntPtr.Zero && !tg.HasAnyAmmo())
                            turretHasHe = false;
                    }
                }

                int sideIdx = EmergentRuntimeBridge.ResolveSideIndex(sSnap.Faction);
                if (isHostOrSp)
                {
                    if (turret != null && turretHasHe)
                    {
                        TurretAI tai = turret.autoPilot;
                        if (tai != null &&
                            tai.Pointer != IntPtr.Zero &&
                            tai.HasRadioSupportRequest &&
                            tai.supportedSquad != null &&
                            tai.supportedSquad.Pointer != IntPtr.Zero)
                        {
                            _reusableActiveArtySquadPtrs.Add(tai.supportedSquad.Pointer);
                        }
                    }

                    if (isArtyVeh &&
                        turretHasHe &&
                        AiCore.IsAnyHumanPlayerSoldier(sSnap.Ref) &&
                        RadioManager.IsNearRadio(sSnap.Pos))
                    {
                        _reusableSideHasHumanHeArty[sideIdx] = true;
                    }
                }
                else
                {
                    if (isArtyVeh &&
                        turretHasHe &&
                        _reusableCountedArtyVehPtrs.Add(veh.Pointer) &&
                        RadioManager.IsNearRadio(sSnap.Pos))
                    {
                        _reusableSideHasReadyHeArty[sideIdx] = true;
                    }
                }
            }
        }

        internal static void RefreshFriendlyArtilleryZones(float now)
        {
            if (now < _nextFriendlyArtilleryRefreshTime && (now + 5.0f) >= _nextFriendlyArtilleryRefreshTime)
                return;

            _nextFriendlyArtilleryRefreshTime = now + 1.0f;

            // Retain only previously confirmed, battery-backed barrages for a bounded <=8s splash-down
            // tail after they stop refreshing (never retaining unconfirmed requests or old_radioRequestEnd).
            int keepCount = 0;
            for (int i = 0; i < _friendlyArtilleryZoneCount; i++)
            {
                ActiveBarragePocket existing = _friendlyArtilleryZones[i];
                if (CommandAndHqPolicy.ShouldRetainFriendlyBarrageGraceTail(now, existing.IsConfirmed, existing.HasActiveBattery, existing.GraceExpiresAt))
                {
                    existing.IsPendingRequest = true;
                    _friendlyArtilleryZones[keepCount++] = existing;
                }
            }
            _friendlyArtilleryZoneCount = keepCount;

            int sqCount = AiCore.WorldSquadCount;
            var squads = AiCore.WorldSquads;
            bool anyConfirmedExplosive = false;
            for (int s = 0; s < sqCount; s++)
            {
                Squad sq = squads[s].Ref;
                if (sq == null || sq.Pointer == IntPtr.Zero || string.IsNullOrEmpty(squads[s].Faction))
                    continue;
                try
                {
                    if (sq.RadioRequestActiveAndConfirmed() && sq.RadioRequestIsExplosiveArtillery)
                    {
                        anyConfirmedExplosive = true;
                        break;
                    }
                }
                catch { }
            }

            bool isHostOrSp = !AiCore.IsInMultiplayerRoom() || Photon.Pun.PhotonNetwork.IsMasterClient;
            if (anyConfirmedExplosive)
            {
                try { RefreshLiveFriendlyArtilleryBatteries(isHostOrSp); } catch { }

                for (int s = 0; s < sqCount; s++)
                {
                    ref AiCore.SquadSnapshot sqSnap = ref squads[s];
                    Squad sq = sqSnap.Ref;
                    if (sq == null || sq.Pointer == IntPtr.Zero || string.IsNullOrEmpty(sqSnap.Faction))
                        continue;

                    try
                    {
                        if (!sq.RadioRequestActiveAndConfirmed() || !sq.RadioRequestIsExplosiveArtillery)
                            continue;

                        int sideIdx = EmergentRuntimeBridge.ResolveSideIndex(sqSnap.Faction);
                        bool hasBattery = isHostOrSp
                            ? (_reusableActiveArtySquadPtrs.Contains(sq.Pointer) || _reusableSideHasHumanHeArty[sideIdx])
                            : _reusableSideHasReadyHeArty[sideIdx];
                        if (!hasBattery)
                            continue;

                        float reqEnd = sq.radioRequestEnd > now ? sq.radioRequestEnd : (now + 2.0f);
                        float exp = reqEnd + 8.0f;
                        float graceExp = now + 8.0f;
                        Vector3 reqPos = sq.radioRequestPosition;
                        bool updated = false;
                        for (int i = 0; i < _friendlyArtilleryZoneCount; i++)
                        {
                            ref ActiveBarragePocket z = ref _friendlyArtilleryZones[i];
                            bool sameSquad = z.SourceSquadPtr != IntPtr.Zero && z.SourceSquadPtr == sq.Pointer;
                            bool sameLegacyPos = z.SourceSquadPtr == IntPtr.Zero &&
                                                 (z.Position - reqPos).sqrMagnitude <= 6.0f * 6.0f &&
                                                 AiCore.AreSameSideFactions(z.Faction, sqSnap.Faction);
                            if (sameSquad || sameLegacyPos)
                            {
                                z.Position = reqPos;
                                z.Radius = 52.0f;
                                z.Faction = sqSnap.Faction;
                                z.ExpireTime = exp;
                                z.GraceExpiresAt = graceExp;
                                z.IsFriendlyRadioStrike = true;
                                z.IsPendingRequest = false;
                                z.SourceSquadPtr = sq.Pointer;
                                z.IsConfirmed = true;
                                z.HasActiveBattery = true;
                                updated = true;
                                break;
                            }
                        }

                        if (!updated && AiCore.TryEnsureArrayCapacity(ref _friendlyArtilleryZones, _friendlyArtilleryZoneCount + 1, 64))
                        {
                            _friendlyArtilleryZones[_friendlyArtilleryZoneCount++] = new ActiveBarragePocket
                            {
                                Position = reqPos,
                                Radius = 52.0f,
                                Faction = sqSnap.Faction,
                                ExpireTime = exp,
                                GraceExpiresAt = graceExp,
                                IsFriendlyRadioStrike = true,
                                IsPendingRequest = false,
                                SourceSquadPtr = sq.Pointer,
                                IsConfirmed = true,
                                HasActiveBattery = true
                            };
                        }
                    }
                    catch { }
                }
            }

            if (VisionConfig.EnableMod.Value && VisionConfig.EnableFriendlyBlastWarnings.Value && _friendlyArtilleryZoneCount > 0)
            {
                NotifyPlayersInFriendlyArtilleryZones(now);
            }
        }

        private static void NotifyPlayersInFriendlyArtilleryZones(float now)
        {
            bool radioNetEnabled = VisionConfig.EnableRadiomanIntelNet.Value;
            Soldier localPlayer = PlayerController.currentController != null ? PlayerController.currentController.ControlledCharacter : null;
            if (localPlayer != null && localPlayer.IsAlive && localPlayer.transform != null)
            {
                Vector3 pPos = localPlayer.transform.position;
                string pFac = AiCore.GetCachedFaction(localPlayer);
                Squad localSq = localPlayer.joinedSquad;
                IntPtr localSqPtr = localSq != null ? localSq.Pointer : IntPtr.Zero;
                PlayerHqMapLinkMode linkMode = ResolveLocalPlayerHqMapLinkMode(localPlayer, localSq, pFac, out _);
                bool hasRadioLink = linkMode != PlayerHqMapLinkMode.NoSignal;

                for (int i = 0; i < _friendlyArtilleryZoneCount; i++)
                {
                    ref ActiveBarragePocket z = ref _friendlyArtilleryZones[i];
                    if (now >= z.GraceExpiresAt || now >= z.ExpireTime || !AiCore.AreSameSideFactions(pFac, z.Faction))
                        continue;

                    float dx = pPos.x - z.Position.x;
                    float dy = pPos.y - z.Position.y;
                    float dz = pPos.z - z.Position.z;
                    float warnR = z.Radius + 6.0f;
                    float dSq = dx * dx + dz * dz;
                    bool inHoriz = dSq <= warnR * warnR;
                    bool isOwnSqStrike = localSqPtr != IntPtr.Zero && z.SourceSquadPtr == localSqPtr;

                    if (CommandAndHqPolicy.ShouldWarnPlayerOfFriendlyArtillery(
                            warningsEnabled: true,
                            isConfirmed: z.IsConfirmed,
                            hasLiveBattery: z.HasActiveBattery,
                            isWithinHorizontalRadius: inHoriz,
                            verticalDeltaMeters: dy,
                            radioNetEnabled: radioNetEnabled,
                            playerHasRadioOrRelayLink: hasRadioLink,
                            isOwnSquadStrike: isOwnSqStrike) &&
                        now >= _nextLocalArtyWarnToastTime)
                    {
                        _nextLocalArtyWarnToastTime = now + 10.0f;
                        AiCore.ShowPlayerOrderOrRadioNotification(
                            $"HQ Radio: DANGER CLOSE \u2014 Friendly artillery inbound ({Mathf.RoundToInt(Mathf.Sqrt(dSq))}m), clear area!",
                            isUrgentDanger: true);
                        break;
                    }
                }
            }

            if (!AiCore.IsInMultiplayerRoom() || !Photon.Pun.PhotonNetwork.IsMasterClient)
                return;

            AiCore.EnsureWorldSnapshot();
            int solCount = AiCore.WorldSoldierCount;
            var soldiers = AiCore.WorldSoldiers;
            for (int i = 0; i < _friendlyArtilleryZoneCount; i++)
            {
                ref ActiveBarragePocket z = ref _friendlyArtilleryZones[i];
                if (!z.IsConfirmed || !z.HasActiveBattery || now >= z.GraceExpiresAt || now >= z.ExpireTime || string.IsNullOrEmpty(z.Faction))
                    continue;

                float warnR = z.Radius + 6.0f;
                float warnRSq = warnR * warnR;
                Soldier threatenedHuman = null;
                for (int s = 0; s < solCount; s++)
                {
                    Soldier sol = soldiers[s].Ref;
                    if (sol == null || !sol.IsAlive || !AiCore.IsAnyHumanPlayerSoldier(sol))
                        continue;
                    if (!AiCore.AreSameSideFactions(soldiers[s].Faction, z.Faction))
                        continue;

                    Vector3 sp = soldiers[s].Pos;
                    if (Mathf.Abs(sp.y - z.Position.y) > 35.0f)
                        continue;
                    float dx = sp.x - z.Position.x;
                    float dz = sp.z - z.Position.z;
                    if (dx * dx + dz * dz <= warnRSq)
                    {
                        threatenedHuman = sol;
                        break;
                    }
                }

                if (threatenedHuman == null)
                    continue;

                if (now >= _nextCoopArtyWarnChatTime || (z.Position - _lastCoopArtyWarnPos).sqrMagnitude > 25f * 25f)
                {
                    _nextCoopArtyWarnChatTime = now + 14.0f;
                    _lastCoopArtyWarnPos = z.Position;

                    Vector3 hp = threatenedHuman.transform.position;
                    for (int s = 0; s < solCount; s++)
                    {
                        Soldier ally = soldiers[s].Ref;
                        if (ally == null || !ally.IsAlive || !ally.IsAI() || AiCore.IsAnyHumanPlayerSoldier(ally))
                            continue;
                        if (!AiCore.AreSameSideFactions(soldiers[s].Faction, z.Faction))
                            continue;
                        if ((soldiers[s].Pos - hp).sqrMagnitude <= 22f * 22f)
                        {
                            Squad allySq = ally.joinedSquad;
                            bool allyHasRadio = !radioNetEnabled ||
                                                IsNoRadiomanMissionFallbackActiveForFaction(z.Faction) ||
                                                HasLiveRadioOrRelayLink(allySq) ||
                                                (allySq != null && allySq.Pointer == z.SourceSquadPtr);
                            if (!allyHasRadio)
                                continue;

                            TrySayTacticalVoice(ally, allySq, VoiceManager.VoiceClip.keepYourHeadDown, 0.15f);
                            break;
                        }
                    }
                }
                break;
            }
        }

        internal static void RecordHeavyArtilleryShellingImpact(Vector3 impactPos, float explosionRadius, string sourceFaction, bool isMortar = false)
        {
            float now = Time.time;
            float pocketRadius = isMortar ? Mathf.Clamp(explosionRadius * 3.4f, 14.0f, 20.0f) : Mathf.Clamp(explosionRadius * 3.8f, 24.0f, 34.0f);
            float mergeDistSq = isMortar ? (14.0f * 14.0f) : (24.0f * 24.0f);
            float expire = now + (isMortar ? 11.0f : 14.0f);

            for (int i = 0; i < _activeShellingPockets.Length; i++)
            {
                ref ActiveBarragePocket existing = ref _activeShellingPockets[i];
                if (now >= existing.ExpireTime)
                    continue;

                if ((existing.Position - impactPos).sqrMagnitude <= mergeDistSq)
                {
                    existing.Position = Vector3.Lerp(existing.Position, impactPos, 0.35f);
                    existing.Radius = Mathf.Max(existing.Radius, pocketRadius);
                    existing.ExpireTime = expire;
                    existing.HitCount++;
                    if (!string.IsNullOrEmpty(sourceFaction))
                        existing.Faction = sourceFaction;
                    return;
                }
            }

            _activeShellingPockets[_shellingPocketRingHead] = new ActiveBarragePocket
            {
                Position = impactPos,
                Radius = pocketRadius,
                Faction = sourceFaction,
                ExpireTime = expire,
                IsFriendlyRadioStrike = false,
                HitCount = isMortar ? 1 : 2
            };
            _shellingPocketRingHead = (_shellingPocketRingHead + 1) % _activeShellingPockets.Length;
        }

        internal static bool TryGetFriendlyBarrageHoldZone(
            string myFaction,
            Vector3 checkPos,
            float now,
            out Vector3 barrageCenter,
            out float safeRadius)
        {
            barrageCenter = Vector3.zero;
            safeRadius = 42.0f;
            if (string.IsNullOrEmpty(myFaction) || _friendlyArtilleryZoneCount <= 0)
                return false;

            for (int i = 0; i < _friendlyArtilleryZoneCount; i++)
            {
                ref ActiveBarragePocket z = ref _friendlyArtilleryZones[i];
                if (!z.IsConfirmed || !z.HasActiveBattery || now >= z.GraceExpiresAt || now >= z.ExpireTime || string.IsNullOrEmpty(z.Faction))
                    continue;

                if (!AiCore.AreSameSideFactions(myFaction, z.Faction))
                    continue;

                float dx = checkPos.x - z.Position.x;
                float dy = checkPos.y - z.Position.y;
                float dz = checkPos.z - z.Position.z;
                if (dx * dx + dz * dz <= z.Radius * z.Radius && Mathf.Abs(dy) <= 35.0f)
                {
                    barrageCenter = z.Position;
                    safeRadius = z.Radius;
                    return true;
                }
            }

            return false;
        }

        internal static bool TryGetActiveEnemyShellingPocket(
            string myFaction,
            Vector3 checkPos,
            float now,
            out Vector3 pocketCenter,
            out float pocketRadius,
            out int hitCount,
            int minHits = 2)
        {
            pocketCenter = Vector3.zero;
            pocketRadius = 28.0f;
            hitCount = 0;

            for (int i = 0; i < _activeShellingPockets.Length; i++)
            {
                ref ActiveBarragePocket p = ref _activeShellingPockets[i];
                if (now >= p.ExpireTime || p.HitCount < minHits)
                    continue;

                if (!string.IsNullOrEmpty(myFaction) &&
                    !string.IsNullOrEmpty(p.Faction) &&
                    AiCore.AreSameSideFactions(myFaction, p.Faction))
                {
                    continue;
                }

                float dx = checkPos.x - p.Position.x;
                float dy = checkPos.y - p.Position.y;
                float dz = checkPos.z - p.Position.z;
                float checkR = p.Radius > 0f ? p.Radius : 28.0f;
                if (dx * dx + dz * dz <= checkR * checkR && Mathf.Abs(dy) <= 22.0f)
                {
                    pocketCenter = p.Position;
                    pocketRadius = checkR;
                    hitCount = p.HitCount;
                    return true;
                }
            }

            return false;
        }

        internal static bool TryGetActiveEnemyShellingPocket(
            string myFaction,
            Vector3 checkPos,
            float now,
            out Vector3 pocketCenter,
            out float pocketRadius)
        {
            return TryGetActiveEnemyShellingPocket(myFaction, checkPos, now, out pocketCenter, out pocketRadius, out _, minHits: 2);
        }

        internal static void RunTeamNetGoapCoordinator(float now)
        {
            if (VisionConfig.EnableEmergentDecisionEngine.Value)
                EmergentRuntimeBridge.RunEmergentCommandNetTick(now);
        }

        internal static bool IsTrueCoordinatedGyokusaiOrBanzaiCondition(
            in FactionCommandProfile profile,
            Squad sq,
            in SquadBlackboard board)
        {
            if (ModCompat.IsEnabled(VisionConfig.EnableCoordinatedChargeDiscipline, CompatYieldFlags.TacticalRetreatsAndRegroup))
            {
                Soldier ldr = sq != null ? sq.Leader : null;
                if (!HasCoordinatedChargeMassAndCohesion(sq, ldr, in board))
                    return false;
            }

            return IsTrueGyokusaiOrBanzaiCondition(in profile, sq, in board);
        }

        private static bool HasCoordinatedChargeMassAndCohesion(
            Squad sq,
            Soldier leader,
            in SquadBlackboard board)
        {
            bool leaderAlive = !ReferenceEquals(leader, null) && leader != null && AiCore.IsAliveFast(leader);
            if (!leaderAlive || leader.transform == null)
                return false;

            Vector3 leaderPos = leader.transform.position;
            float distToObj = board.HasActiveObjectiveTask ? Vector3.Distance(leaderPos, board.ObjectivePosition) : 999f;
            bool isVanillaCharge = sq != null && sq.isChargeSquad;
            if (!HasCoordinatedChargeWaveMass(board.AliveMemberCount, board.NearbyFriendlyCount25m, leaderAlive, isVanillaCharge, distToObj))
                return false;

            return AreMajorityOfSquadFollowersNearLeader(sq, leader, leaderPos, 22.0f);
        }

        internal static void CheckAndAbortSuicidalAiCharge(Squad sq, Soldier leader, ref SquadBlackboard board, float now)
        {
            if (sq == null || leader == null)
                return;

            if (!AiCore.IsSquadActivelyChargingFast(sq, now))
            {
                board.IsAiChargeOrdered = false;
                return;
            }

            if (AiCore.HasAnyHumanPlayerInSquad(sq))
                return;

            if (AiCore.IsSoldierInVehicleOrTransition(leader))
                return;

            bool chargeDiscipline = ModCompat.IsEnabled(VisionConfig.EnableCoordinatedChargeDiscipline, CompatYieldFlags.TacticalRetreatsAndRegroup);
            if (sq.isChargeSquad)
            {
                if (!chargeDiscipline || HasCoordinatedChargeMassAndCohesion(sq, leader, in board))
                    return;

                if (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.45f))
                {
                    board.IsAiChargeOrdered = false;
                    board.NextAiSquadChargeTime = Mathf.Max(board.NextAiSquadChargeTime, now + 35.0f);
                    sq.timed_order_end = 0f;
                    try { sq.Leader_OrderAttackCurrentTask(leader); } catch { }
                    SoloBanzaisPreventedCount++;
                    BotActionTrace.RecordEvent(leader, BotTraceEventKind.LeaderBalk, "abort_solo_banzai", board.AliveMemberCount);
                }
                return;
            }

            FactionCommandProfile profile = GetFactionCommandProfile(leader.faction);
            if (IsTrueCoordinatedGyokusaiOrBanzaiCondition(in profile, sq, in board))
                return;

            bool soloRemnantCharge = chargeDiscipline &&
                                     board.IsAiChargeOrdered &&
                                     !HasCoordinatedChargeMassAndCohesion(sq, leader, in board);
            bool orderedChargeCas = board.IsAiChargeOrdered &&
                                    board.DecayedRecentDeaths >= board.AiChargeBaselineDeaths + 1.65f;
            bool recentHeavyDeaths = board.LastCasualtyTime > 0f && (now - board.LastCasualtyTime) <= 8.0f && board.DecayedRecentDeaths >= 1.65f;
            float leaderSupp = leader.GetSuppressionValue();
            Vector3 leaderPos = leader.transform != null ? leader.transform.position : board.SquadCenter;
            float distObj = board.HasActiveObjectiveTask ? Vector3.Distance(leaderPos, board.ObjectivePosition) : 999f;
            float distThreat = board.HasActiveThreat ? Vector3.Distance(leaderPos, board.ThreatPosition) : 999f;
            bool pinnedFar = leaderSupp >= 68.0f && distObj > 20.0f && distThreat > 20.0f;

            if ((soloRemnantCharge || orderedChargeCas || recentHeavyDeaths || pinnedFar) && (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.45f)))
            {
                board.IsAiChargeOrdered = false;
                board.NextAiSquadChargeTime = Mathf.Max(board.NextAiSquadChargeTime, now + 40.0f);
                sq.timed_order_end = 0f;
                try { sq.Leader_OrderAttackCurrentTask(leader); } catch { }
                TrySayTacticalVoice(leader, sq, VoiceManager.VoiceClip.keepYourHeadDown, 0.08f);
                SquadLeaderBalksCount++;
                if (soloRemnantCharge)
                    SoloBanzaisPreventedCount++;
                BotActionTrace.RecordEvent(leader, BotTraceEventKind.LeaderBalk, soloRemnantCharge ? "abort_solo_banzai" : "abort_charge_casualties", distThreat);
            }
        }

        internal static bool HasUsableAntiTankCapability(Soldier u)
        {
            if (u == null || !u.IsAlive)
                return false;

            float now = Time.time;
            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(u);
            if (h != null && now < h.Combat.NextAtCapCheckTime && (now + 10.0f) >= h.Combat.NextAtCapCheckTime)
                return h.Combat.CachedHasUsableAt;

            bool hasAt = false;
            try
            {
                for (int slot = 0; slot <= 2; slot++)
                {
                    GenericGun g = u.GetHeldGun(slot);
                    if (g != null && g.IsAtWeapon() && (g.GetCurrentAmmoCount() > 0 || !u.IsOutOfAmmosFor(g)))
                    {
                        hasAt = true;
                        break;
                    }
                }

                if (!hasAt && AiCore.FindThrowableGrenadeInInventory(u, findAtGrenade: true, findFragGrenade: false) != null)
                    hasAt = true;
            }
            catch { }

            if (h != null)
            {
                h.Combat.CachedHasUsableAt = hasAt;
                h.Combat.NextAtCapCheckTime = now + 4.5f + (AiCore.GetDeterministicHash(h.Ptr, 73) & 15) * 0.10f;
            }

            return hasAt;
        }

        internal static bool TryResolveBotSmokeThreatPosition(
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            Vector3 myPos,
            float now,
            Spottable explicitTarget,
            out Vector3 threatPos,
            out Spottable resolvedTarget)
        {
            threatPos = Vector3.zero;
            resolvedTarget = null;
            if (soldier == null || soldier.Pointer == IntPtr.Zero)
                return false;

            if (explicitTarget != null &&
                AiCore.TryGetSpottableCenter(explicitTarget, out Vector3 expPos) &&
                !explicitTarget.IsAirVehicle() &&
                (expPos - myPos).sqrMagnitude >= 4.0f)
            {
                threatPos = expPos;
                resolvedTarget = explicitTarget;
                return true;
            }

            SoldierAI ai = (h != null && h.Ai != null) ? h.Ai : soldier.aiController;
            if (ai != null &&
                ai.visibleTarget != null &&
                AiCore.TryGetSpottableCenter(ai.visibleTarget, out Vector3 visPos) &&
                !ai.visibleTarget.IsAirVehicle() &&
                (visPos - myPos).sqrMagnitude >= 4.0f)
            {
                threatPos = visPos;
                resolvedTarget = ai.visibleTarget;
                return true;
            }

            Squad sq = soldier.joinedSquad;
            if (sq != null &&
                _squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard smkBoard) &&
                smkBoard.HasActiveThreat &&
                (smkBoard.ThreatPosition - myPos).sqrMagnitude <= 220.0f * 220.0f &&
                (smkBoard.ThreatPosition - myPos).sqrMagnitude >= 4.0f &&
                (smkBoard.PrimaryTarget == null || !smkBoard.PrimaryTarget.IsAirVehicle()))
            {
                threatPos = smkBoard.ThreatPosition;
                if (smkBoard.PrimaryTarget != null && AiCore.IsValidAliveSpottable(smkBoard.PrimaryTarget))
                    resolvedTarget = smkBoard.PrimaryTarget;
                return true;
            }

            if (h != null &&
                h.Vision.LastKnownTarget.LastSeenTime > 0f &&
                (now - h.Vision.LastKnownTarget.LastSeenTime) <= 12.0f &&
                (h.Vision.LastKnownTarget.LastSeenPos - myPos).sqrMagnitude <= 220.0f * 220.0f &&
                (h.Vision.LastKnownTarget.LastSeenPos - myPos).sqrMagnitude >= 4.0f &&
                (h.Vision.LastKnownTarget.Target == null || !h.Vision.LastKnownTarget.Target.IsAirVehicle()))
            {
                threatPos = h.Vision.LastKnownTarget.LastSeenPos;
                if (h.Vision.LastKnownTarget.Target != null && AiCore.IsValidAliveSpottable(h.Vision.LastKnownTarget.Target))
                    resolvedTarget = h.Vision.LastKnownTarget.Target;
                return true;
            }

            string fac = h != null ? AiCore.GetCachedFaction(h, now) : soldier.faction;
            if (VisionPatches.TryGetDominantEnemyGunfireDirection(myPos, fac, 200.0f, 4.0f, out Vector3 gunDir, out float gunDist, out _) &&
                gunDir.sqrMagnitude > 0.01f)
            {
                threatPos = myPos + gunDir.normalized * Mathf.Clamp(gunDist, 12.0f, 35.0f);
                return true;
            }

            if (VisionConfig.EnableThreatSectorConcentration.Value &&
                TryGetKnownThreatSectorDirection(soldier, out Vector3 secDir, out bool secActive) &&
                secActive &&
                secDir.sqrMagnitude > 0.01f)
            {
                threatPos = myPos + secDir.normalized * 24.0f;
                return true;
            }

            if (AiCore.TryGetEnemySpawnDirection(fac, myPos, out Vector3 spawnDir) && spawnDir.sqrMagnitude > 0.01f)
            {
                threatPos = myPos + spawnDir.normalized * 24.0f;
                return true;
            }

            return false;
        }

        internal static bool IsSoldierDefendingPosition(
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            Vector3 myPos,
            float now,
            out Squad sq,
            out bool hasBoard,
            out SquadBlackboard smkBoard)
        {
            sq = h != null ? AiCore.GetCachedSquad(h, now) : (soldier != null ? soldier.joinedSquad : null);
            hasBoard = false;
            smkBoard = default;

            bool isOrderDefend = false;
            bool isHumanInSq = false;
            bool isGarrisonAssigned = false;
            float distSqToObj = 0f;

            if (sq != null && sq.Pointer != IntPtr.Zero)
            {
                isOrderDefend = sq.order == Order.defend;
                isHumanInSq = AiCore.HasAnyHumanPlayerInSquad(sq);
                hasBoard = _squadBlackboards.TryGetValue(sq.Pointer, out smkBoard);
                isGarrisonAssigned = _garrisonAssignedObjectiveBySquad.TryGetValue(sq.Pointer, out IntPtr garPtr) &&
                                     AiCore.GetRawSquadCurrentTaskPtr(sq) == garPtr;
                if (hasBoard && smkBoard.HasActiveObjectiveTask)
                    distSqToObj = (smkBoard.ObjectivePosition - myPos).sqrMagnitude;
            }

            string myFac = h != null ? AiCore.GetCachedFaction(h, now) : (soldier != null ? soldier.faction : null);
            bool isAsymDef = !string.IsNullOrEmpty(myFac) && AiCore.IsAsymmetricDefender(myFac);

            return CombatAndSupportPolicy.IsSoldierDefendingPositionForSmoke(
                isAsymmetricDefender: isAsymDef,
                isOrderDefend: isOrderDefend,
                isHumanPlayerInSquad: isHumanInSq,
                isGarrisonAssigned: isGarrisonAssigned,
                hasBoard: hasBoard,
                hasActiveObjectiveTask: hasBoard && smkBoard.HasActiveObjectiveTask,
                isDefendingObjective: hasBoard && smkBoard.IsDefendingObjective,
                distSqToObjective: distSqToObj,
                defendedRadiusMeters: 48.0f);
        }

        internal static bool HasFriendlyInjuredInOpenNear(string myFaction, Vector3 myPos, float radius)
        {
            if (string.IsNullOrEmpty(myFaction) || radius <= 0f)
                return false;

            AiCore.EnsureWorldSnapshot();
            int injCount = AiCore.WorldInjuredSoldierCount;
            if (injCount <= 0)
                return false;

            var injured = AiCore.WorldInjuredSoldiers;
            float rSq = radius * radius;
            for (int i = 0; i < injCount; i++)
            {
                ref AiCore.SoldierSnapshot ss = ref injured[i];
                if (ss.Ptr == IntPtr.Zero || ss.IsOnVehicle || !AiCore.IsUnityAlive(ss.Ref) ||
                    ss.Ref.IsOnCover() || string.IsNullOrEmpty(ss.Faction) ||
                    !AiCore.AreSameSideFactions(myFaction, ss.Faction))
                {
                    continue;
                }

                float dx = ss.Pos.x - myPos.x;
                float dz = ss.Pos.z - myPos.z;
                if (dx * dx + dz * dz <= rSq && AiCore.Abs(ss.Pos.y - myPos.y) <= 5.0f)
                    return true;
            }
            return false;
        }

        private static bool WouldSmokeBlindFriendlyFirePosition(
            Soldier thrower,
            AiCore.SoldierFastHandles throwerH,
            Vector3 myPos,
            Vector3 landingPos,
            Vector3 threatPos,
            bool isThrowerDefending,
            bool isEmergencyRescueOrRetreat,
            float now)
        {
            if (isEmergencyRescueOrRetreat || thrower == null || thrower.Pointer == IntPtr.Zero)
                return false;

            string myFac = throwerH != null ? AiCore.GetCachedFaction(throwerH, now) : thrower.faction;
            if (string.IsNullOrEmpty(myFac))
                return false;

            var allVehicles = Vehicle.allVehicles;
            if (allVehicles != null)
            {
                int vCount = allVehicles.Count;
                for (int i = 0; i < vCount; i++)
                {
                    Vehicle veh = allVehicles[i];
                    if (!AiCore.IsUnityAlive(veh) || veh.peopleInside <= 0 || veh.IsDisabled() || veh.IsAirVehicle())
                        continue;

                    AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(veh);
                    bool isStatic = vh != null ? vh.IsStaticEmplacement : veh.TryCast<MovableVehicle>() == null;
                    if (!isStatic && veh.IsTransportVehicle() && !veh.CanFight())
                        continue;

                    string vFac = veh.GetVehicleFaction();
                    if (string.IsNullOrEmpty(vFac) || !AiCore.AreSameSideFactions(myFac, vFac))
                        continue;

                    Transform vTr = (vh != null && AiCore.IsUnityAlive(vh.Tr)) ? vh.Tr : veh.transform;
                    if (!AiCore.IsUnityAlive(vTr))
                        continue;

                    Vector3 vPos = vTr.position;
                    Turret mt = veh.GetMainTurret(true);
                    if (!AiCore.IsUnityAlive(mt))
                        mt = veh.GetMainTurret(false);
                    Vector3 vFwd = (AiCore.IsUnityAlive(mt) && AiCore.IsUnityAlive(mt.transform)) ? mt.transform.forward : vTr.forward;

                    if (CombatAndSupportPolicy.WouldSmokePointBlindFriendlyPosition(
                            vPos.x, vPos.y, vPos.z,
                            vFwd.x, vFwd.z,
                            hasDirectionalCone: true,
                            landingPos.x, landingPos.y, landingPos.z,
                            threatPos.x, threatPos.z,
                            directBlanketRadius: isStatic ? 16.0f : 14.0f,
                            forwardLaneMaxDist: isStatic ? 26.0f : 22.0f,
                            forwardLaneHalfWidth: 10.5f))
                    {
                        if (VisionConfig.DebugLogging.Value)
                            AiCore.LogDebug("SmokeBlocked", $"Blocked smoke near friendly crewed {(isStatic ? "emplacement" : "vehicle")} '{veh.name}'.", 4.0f);
                        return true;
                    }
                }
            }

            AiCore.EnsureWorldSnapshot();
            int wsCount = AiCore.WorldSoldierCount;
            var soldiers = AiCore.WorldSoldiers;
            IntPtr throwerPtr = thrower.Pointer;
            for (int i = 0; i < wsCount; i++)
            {
                ref AiCore.SoldierSnapshot ss = ref soldiers[i];
                if (ss.Ptr == IntPtr.Zero || ss.Ptr == throwerPtr || ss.HasSurrendered || ss.IsInjured ||
                    ss.IsOnVehicle || string.IsNullOrEmpty(ss.Faction) || !AiCore.AreSameSideFactions(myFac, ss.Faction))
                {
                    continue;
                }

                bool hasSolTr = AiCore.IsUnityAlive(ss.Ref) && AiCore.IsUnityAlive(ss.Ref.transform);
                Vector3 fFwd = hasSolTr ? ss.Ref.transform.forward : Vector3.zero;
                bool hasCone = fFwd.x * fFwd.x + fFwd.z * fFwd.z > 0.01f;

                if (ss.IsPlayer)
                {
                    if (CombatAndSupportPolicy.WouldSmokePointBlindFriendlyPosition(
                            ss.Pos.x, ss.Pos.y, ss.Pos.z,
                            fFwd.x, fFwd.z,
                            hasDirectionalCone: isThrowerDefending && hasCone,
                            landingPos.x, landingPos.y, landingPos.z,
                            threatPos.x, threatPos.z,
                            directBlanketRadius: isThrowerDefending ? 15.0f : 10.0f,
                            forwardLaneMaxDist: isThrowerDefending ? 24.0f : 0f,
                            forwardLaneHalfWidth: 10.0f))
                    {
                        if (VisionConfig.DebugLogging.Value)
                            AiCore.LogDebug("SmokeBlocked", "Blocked smoke near friendly human player firing position.", 4.0f);
                        return true;
                    }
                    continue;
                }

                bool isFireSupport = ss.IsMachineGunner || ss.IsUsingBipod || ss.IsSniper;
                if (isFireSupport &&
                    (ss.IsUsingBipod || (AiCore.IsUnityAlive(ss.Ref) && (ss.Ref.pressTriggerRequest || VisionPatches.HasFiredRecently(ss.Ref, 3.5f) || (isThrowerDefending && ss.Ref.IsOnCover())))))
                {
                    if (CombatAndSupportPolicy.WouldSmokePointBlindFriendlyPosition(
                            ss.Pos.x, ss.Pos.y, ss.Pos.z,
                            fFwd.x, fFwd.z,
                            hasDirectionalCone: hasCone,
                            landingPos.x, landingPos.y, landingPos.z,
                            threatPos.x, threatPos.z,
                            directBlanketRadius: 13.5f,
                            forwardLaneMaxDist: 22.0f,
                            forwardLaneHalfWidth: 10.0f))
                    {
                        if (VisionConfig.DebugLogging.Value)
                            AiCore.LogDebug("SmokeBlocked", "Blocked smoke across friendly MG/sniper fire lane.", 4.0f);
                        return true;
                    }
                    continue;
                }

                if (isThrowerDefending && AiCore.IsUnityAlive(ss.Ref) && ss.Ref.IsOnCover() &&
                    (ss.Ref.pressTriggerRequest || VisionPatches.HasFiredRecently(ss.Ref, 3.5f)))
                {
                    if (CombatAndSupportPolicy.WouldSmokePointBlindFriendlyPosition(
                            ss.Pos.x, ss.Pos.y, ss.Pos.z,
                            fFwd.x, fFwd.z,
                            hasDirectionalCone: hasCone,
                            landingPos.x, landingPos.y, landingPos.z,
                            threatPos.x, threatPos.z,
                            directBlanketRadius: 12.0f,
                            forwardLaneMaxDist: 18.0f,
                            forwardLaneHalfWidth: 9.0f))
                    {
                        if (VisionConfig.DebugLogging.Value)
                            AiCore.LogDebug("SmokeBlocked", "Blocked smoke over entrenched friendly defender.", 4.0f);
                        return true;
                    }
                }
            }

            return false;
        }

        internal static bool TryPrepareBotSmokeThrowAim(
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            VirtualItem smokeItem,
            Vector3 threatPos,
            bool isDefensive,
            float now,
            bool checkRpcBudget,
            bool isEmergencyRescueOrRetreat = false)
        {
            if (soldier == null || soldier.Pointer == IntPtr.Zero || smokeItem == null ||
                h == null || h.Tr == null || !AiCore.IsLocallyOwnedBot(h) ||
                !AiCore.IsNonLethalSmokeItem(smokeItem))
            {
                return false;
            }

            Vector3 myPos = h.Tr.position;
            if (AiCore.HasLowCeilingOverhead(myPos, 3.2f))
                return false;

            float maxRange = Mathf.Clamp(soldier.GetGrenadeThrowRange(smokeItem), 10.0f, 32.0f);
            Vector3 crossingMid = myPos;
            bool isDefendingPos = IsSoldierDefendingPosition(soldier, h, myPos, now, out _, out bool hasBoard, out SquadBlackboard smkBoard);
            if (hasBoard && smkBoard.HasActiveObjectiveTask && !smkBoard.IsDefendingObjective)
            {
                float objSq = (smkBoard.ObjectivePosition - myPos).sqrMagnitude;
                if (objSq >= 12.0f * 12.0f && objSq <= 95.0f * 95.0f)
                    crossingMid = Vector3.Lerp(myPos, smkBoard.ObjectivePosition, 0.35f);
            }

            if (!CombatAndSupportPolicy.ComputeCrossingSmokeIntercept(
                    myPos.x, myPos.y, myPos.z,
                    crossingMid.x, crossingMid.y, crossingMid.z,
                    threatPos.x, threatPos.y, threatPos.z,
                    maxRange,
                    isDefensive,
                    friendlyMgFireLaneClear: false,
                    out float landX, out float landY, out float landZ))
            {
                return false;
            }

            Vector3 landingPos = new Vector3(landX, landY, landZ);
            if (WouldSmokeBlindFriendlyFirePosition(soldier, h, myPos, landingPos, threatPos, isDefendingPos, isEmergencyRescueOrRetreat, now))
                return false;

            if (checkRpcBudget && !AiCore.TryConsumeBotRpcBudget(0.45f))
                return false;

            int sideIdx = EmergentRuntimeBridge.ResolveSideIndex(soldier.faction);
            bool emergencyBleedingBypass = !soldier.IsOnCover() && soldier.isBleeding && !AiCore.IsPointInsideSmoke(myPos);
            if (!emergencyBleedingBypass && AiCore.HasActiveOrRecentSmokeNear(myPos, landingPos, sideIdx, now, 32.0f, 14.0f))
                return false;

            if (!AiCore.IsThrowableArcClearOfObstacles(myPos, landingPos, soldier.transform != null ? soldier.transform.root : null, isLethal: false, out _))
                return false;

            h.Combat.PendingSmokeAimPoint = landingPos;
            h.Combat.PendingSmokeAimUntil = now + 2.6f;
            ItemObject prefabItem = smokeItem.GetItemPrefab();
            h.Combat.PendingSmokePrefabPtr = (prefabItem != null && prefabItem.gameObject != null)
                ? prefabItem.gameObject.Pointer
                : IntPtr.Zero;
            return true;
        }

        internal static bool TryThrowTacticalSmokeToward(
            Soldier soldier,
            VirtualItem smokeItem,
            Vector3 threatPos,
            Spottable preferredTarget,
            bool isDefensive,
            float now,
            bool isEmergencyRescueOrRetreat = false)
        {
            if (soldier == null || soldier.Pointer == IntPtr.Zero || smokeItem == null)
                return false;

            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(soldier);
            if (!TryPrepareBotSmokeThrowAim(soldier, h, smokeItem, threatPos, isDefensive, now, checkRpcBudget: true, isEmergencyRescueOrRetreat))
                return false;

            Spottable safeTarget = (preferredTarget != null &&
                                    AiCore.IsValidAliveSpottable(preferredTarget) &&
                                    !preferredTarget.IsAirVehicle())
                ? preferredTarget
                : soldier.Cast<Spottable>();
            soldier.Throw(smokeItem, safeTarget);
            CoverAndStancePolicy.SmokeThrows.RecordThrow(
                h.Combat.PendingSmokeAimPoint.x,
                h.Combat.PendingSmokeAimPoint.y,
                h.Combat.PendingSmokeAimPoint.z,
                EmergentRuntimeBridge.ResolveSideIndex(soldier.faction),
                now);
            AiCore.InvalidateSoldierInventoryCache(h);
            return true;
        }

        private static void TryPopSquadRetreatSmoke(Squad sq, Soldier leader, ref SquadBlackboard board, float now)
        {
            if (!board.HasActiveThreat || now < board.SmokeActiveUntil)
                return;
            if (board.PrimaryTarget != null && board.PrimaryTarget.IsAirVehicle())
                return;

            var units = sq.units;
            int count = units != null ? units.Count : 0;
            for (int i = -1; i < count; i++)
            {
                Soldier cand = (i < 0) ? leader : units[i];
                if (cand == null || !cand.IsAlive || AiCore.IsAnyHumanPlayerSoldier(cand) || cand.HasSurrended() ||
                    AiCore.IsSoldierInVehicleOrTransition(cand) || cand.inventory == null || cand.transform == null)
                {
                    continue;
                }
                if (cand.isInHandsAnimation || cand.isInBodyAnimation || now <= cand.throw_end_time + 4.0f)
                    continue;

                VirtualItem smoke = AiCore.FindNonLethalSmokeInInventory(cand.inventory);
                if (smoke == null)
                    continue;

                Vector3 cPos = cand.transform.position;
                float d = Vector3.Distance(cPos, board.ThreatPosition);
                if (d >= 8.0f && d <= 95.0f &&
                    TryThrowTacticalSmokeToward(cand, smoke, board.ThreatPosition, board.PrimaryTarget, isDefensive: true, now, isEmergencyRescueOrRetreat: true))
                {
                    AiCore.SoldierFastHandles candH = AiCore.GetOrCreateSoldierHandles(cand);
                    if (candH != null)
                        candH.Goap.NextSmokeGrenadeTime = now + 32.0f;
                    board.SmokeActiveUntil = now + 22.0f;
                    board.LastSmokeTargetPos = board.ThreatPosition;
                    GoapSmokeScreensCount++;
                    return;
                }
            }
        }

        private static bool TryComputeTacticalFallbackPosition(
            Soldier soldier,
            Squad excludeSquad,
            Vector3 fromPos,
            Vector3 threatPos,
            float minDist,
            float maxDist,
            out Vector3 fallbackPos)
            => TryComputeTacticalFallbackPosition(soldier, excludeSquad, fromPos, threatPos, minDist, maxDist, out fallbackPos, out _);

        private static bool TryComputeTacticalFallbackPosition(
            Soldier soldier,
            Squad excludeSquad,
            Vector3 fromPos,
            Vector3 threatPos,
            float minDist,
            float maxDist,
            out Vector3 fallbackPos,
            out CombatCover fallbackCover)
        {
            fallbackPos = fromPos;
            fallbackCover = null;
            if (soldier == null || string.IsNullOrEmpty(soldier.faction))
                return false;

            Vector3 awayDir = fromPos - threatPos;
            awayDir.y = 0f;
            if (awayDir.sqrMagnitude < 0.05f)
            {
                awayDir = soldier.transform != null ? -soldier.transform.forward : Vector3.back;
                awayDir.y = 0f;
            }
            awayDir = awayDir.sqrMagnitude > 0.001f ? awayDir.normalized : Vector3.back;
            Vector3 threatDir = -awayDir;
            string myFac = AiCore.GetCachedFaction(soldier);
            bool isAmphibBeachInvader = AiCore.IsAmphibiousBeachheadInvader(myFac, fromPos);

            if (isAmphibBeachInvader &&
                TryComputeLateralAdvanceScatterPosition(soldier, excludeSquad, fromPos, threatDir, minDist, maxDist, out fallbackPos, out fallbackCover))
            {
                return true;
            }

            // 1. Prefer rallying onto a nearby intact friendly squad or friendly ground vehicle in the rear hemisphere!
            //    Skip rear rally pulls for amphibious beachhead invaders so seawall squads never retreat onto open surf.
            bool foundAllyRally = false;
            Vector3 bestAllyRally = Vector3.zero;
            if (!isAmphibBeachInvader)
            {
                AiCore.EnsureWorldSnapshot();
                var squads = AiCore.WorldSquads;
                int sqCount = AiCore.WorldSquadCount;
                IntPtr exclPtr = excludeSquad != null ? excludeSquad.Pointer : IntPtr.Zero;
                float bestAllyScore = float.MaxValue;

                for (int i = 0; i < sqCount; i++)
                {
                    ref AiCore.SquadSnapshot fSnap = ref squads[i];
                    if (fSnap.Ptr == exclPtr || fSnap.UnitCount < 2 || fSnap.RefOnPlane || string.IsNullOrEmpty(fSnap.Faction))
                        continue;

                    if (!AiCore.AreSameSideFactions(myFac, fSnap.Faction))
                        continue;

                    Vector3 toAlly = fSnap.RefPos - fromPos;
                    float d = new Vector2(toAlly.x, toAlly.z).magnitude;
                    if (d < minDist * 0.80f || d > 90.0f || Mathf.Abs(toAlly.y) > 12.0f)
                        continue;

                    Vector3 toAllyDir = new Vector3(toAlly.x, 0f, toAlly.z) / d;
                    if (Vector3.Dot(toAllyDir, awayDir) < 0.15f)
                        continue;

                    float score = d - (fSnap.LeaderOnVehicle ? 14.0f : 0f) - Mathf.Min(fSnap.UnitCount, 8) * 1.5f;
                    if (score < bestAllyScore)
                    {
                        bestAllyScore = score;
                        bestAllyRally = fSnap.RefPos + awayDir * 4.0f;
                        foundAllyRally = true;
                    }
                }
            }

            Vector3 searchAnchor = foundAllyRally
                ? Vector3.Lerp(fromPos, bestAllyRally, Mathf.Clamp01(maxDist / Mathf.Max(1f, Vector3.Distance(fromPos, bestAllyRally))))
                : (fromPos + awayDir * Mathf.Lerp(minDist, maxDist, 0.65f));

            // 2. Check CoverManager.staticCovers around the fallback anchor for sheltered rear cover
            bool hasFbWater = AiCore.TryGetActiveWaterLevel(out float fbWaterLevel);
            bool nearWaterline = hasFbWater && fromPos.y <= fbWaterLevel + 4.5f;
            bool onDryAboveWater = hasFbWater && fromPos.y > fbWaterLevel + 0.55f;

            var octree = CoverManager.staticCovers;
            if (octree != null)
            {
                var nearby = AiCore.GetNearbyCoversNonAlloc(octree, searchAnchor, 14.0f);
                if (nearby != null && nearby.Count > 0)
                {
                    float bestCovDistSq = float.MaxValue;
                    CombatCover bestFbCover = null;
                    float nowFb = AiCore.FastTime;
                    IntPtr prevFbQuery = AiCore.BeginCoverQueryForSoldier(soldier.Pointer);
                    try
                    {
                        int nearbyCount = nearby.Count;
                        int fbStride = AiCore.GetCoverScanParams(nearbyCount, 40, soldier.Pointer, out int fbStart);
                        IntPtr coverCls = AiCore.CombatCoverClassPtr;
                        for (int i = fbStart; i < nearbyCount; i += fbStride)
                        {
                            AiDestination d = nearby[i];
                            if (d == null || d.Pointer == IntPtr.Zero)
                                continue;

                            IntPtr dPtr = d.Pointer;
                            if (TryGetCachedStaticCoverMeta(dPtr, out StaticCoverMeta preFb))
                            {
                                if (Mathf.Abs(preFb.Pos.y - fromPos.y) > 6.5f)
                                    continue;
                                Vector3 preStep = preFb.Pos - fromPos;
                                preStep.y = 0f;
                                if (preStep.sqrMagnitude < (minDist * 0.65f) * (minDist * 0.65f) || Vector3.Dot(preStep.normalized, awayDir) < 0.15f)
                                    continue;
                            }
                            else if (!AiCore.IsNativePtrAssignableTo(dPtr, coverCls))
                            {
                                continue;
                            }

                            CombatCover cc = d.TryCast<CombatCover>();
                            if (!AiCore.IsCombatCoverIntact(cc))
                                continue;

                            StaticCoverMeta fbMeta = GetOrCacheStaticCoverMeta(cc, dPtr);
                            Vector3 cPos = fbMeta.Pos;
                            if (Mathf.Abs(cPos.y - fromPos.y) > 6.5f)
                                continue;

                            Vector3 stepVec = cPos - fromPos;
                            stepVec.y = 0f;
                            if (stepVec.sqrMagnitude < (minDist * 0.65f) * (minDist * 0.65f) || Vector3.Dot(stepVec.normalized, awayDir) < 0.15f)
                                continue;

                            if (!cc.IsCoverAvailable(threatDir, myFac))
                                continue;

                            AiCore.EvaluateCoverSpotCrowding(
                                dPtr,
                                cPos,
                                myFac,
                                soldier.Pointer,
                                nowFb,
                                checkLiveSoldiers: true,
                                out bool exactResv,
                                out bool hardOverlap,
                                out float nearestFriendlySq);
                            if (exactResv || hardOverlap)
                            {
                                if (exactResv)
                                    AiCore.CoverReservationsBlockedCount++;
                                continue;
                            }

                            CoverAndStancePolicy.ComputeCoverCrowdingPenalty(false, nearestFriendlySq, out float fbCrowdMult, out float fbCrowdAdd);
                            float covScore = (cPos - searchAnchor).sqrMagnitude * fbCrowdMult + fbCrowdAdd;
                            if (hasFbWater)
                            {
                                if (cPos.y <= fbWaterLevel + 0.35f)
                                    covScore += onDryAboveWater ? 2500.0f : 900.0f;
                                else if (nearWaterline)
                                {
                                    if (cPos.y > fromPos.y + 0.35f)
                                        covScore *= 0.65f;
                                    else if (cPos.y < fromPos.y - 0.35f)
                                        covScore += 400.0f;
                                }
                            }

                            if (covScore < bestCovDistSq)
                            {
                                bestCovDistSq = covScore;
                                fallbackPos = cPos;
                                bestFbCover = cc;
                            }
                        }
                    }
                    finally
                    {
                        AiCore.EndCoverQueryForSoldier(prevFbQuery);
                    }
                    if (bestCovDistSq < float.MaxValue)
                    {
                        fallbackCover = bestFbCover;
                        return true;
                    }
                }
            }

            // 3. Snap fallback anchor onto walkable dry ground (discouraging seaward retreats by preferring dry
            //    lateral-shore arcs first, and only falling back to shallow surf when a wading soldier has no dry ground).
            float anchorFlatDist = new Vector2(searchAnchor.x - fromPos.x, searchAnchor.z - fromPos.z).magnitude;
            float fbLiftY = Mathf.Max(8.0f, anchorFlatDist * 1.50f);
            float maxNonTerrainDy = Mathf.Clamp(anchorFlatDist * 0.08f, 2.0f, 2.4f);
            if (AiCore.TrySnapWalkableGroundProbe(fromPos, searchAnchor, fbLiftY, fbLiftY * 2.05f, 0.55f, maxNonTerrainDy, hasFbWater, fbWaterLevel, out Vector3 snappedFb) &&
                !(isAmphibBeachInvader && nearWaterline && snappedFb.y < fromPos.y - 0.55f))
            {
                AiCore.EvaluateCoverSpotCrowding(IntPtr.Zero, snappedFb, myFac, soldier.Pointer, AiCore.FastTime, checkLiveSoldiers: true, out _, out bool snapHardOverlap, out _);
                if (snapHardOverlap)
                {
                    Vector3 rightLat = new Vector3(awayDir.z, 0f, -awayDir.x);
                    float latSignFb = ((AiCore.GetDeterministicHash(soldier.Pointer, 23) & 1) == 0) ? 1f : -1f;
                    for (int k = 0; k < 2; k++)
                    {
                        float sFb = (k == 0 ? latSignFb : -latSignFb) * 2.2f;
                        if (AiCore.TrySnapWalkableGroundProbe(fromPos, searchAnchor + rightLat * sFb, fbLiftY, fbLiftY * 2.05f, 0.55f, maxNonTerrainDy, hasFbWater, fbWaterLevel, out Vector3 latFb))
                        {
                            AiCore.EvaluateCoverSpotCrowding(IntPtr.Zero, latFb, myFac, soldier.Pointer, AiCore.FastTime, checkLiveSoldiers: true, out _, out bool latOverlap, out _);
                            if (!latOverlap)
                            {
                                snappedFb = latFb;
                                break;
                            }
                        }
                    }
                }
                fallbackPos = snappedFb;
                return true;
            }

            if (hasFbWater)
            {
                Vector3 right = new Vector3(awayDir.z, 0f, -awayDir.x);
                float sideFirst = ((AiCore.GetDeterministicHash(soldier.Pointer, 19) & 1) == 0) ? 1f : -1f;
                float latDist = Mathf.Lerp(minDist, maxDist, 0.55f);
                const float cos65 = 0.4226f;
                const float sin65 = 0.9063f;
                for (int k = 0; k < 2; k++)
                {
                    float sSign = k == 0 ? sideFirst : -sideFirst;
                    Vector3 latProbe = fromPos + (awayDir * cos65 + right * (sSign * sin65)) * latDist;
                    if (AiCore.TrySnapWalkableGroundProbe(fromPos, latProbe, fbLiftY, fbLiftY * 2.05f, 0.55f, maxNonTerrainDy, true, fbWaterLevel, out Vector3 latSnapped))
                    {
                        fallbackPos = latSnapped;
                        return true;
                    }
                }

                // Last resort for soldiers already wading: allow shallow surf fallback instead of stranding them.
                if (!onDryAboveWater &&
                    AiCore.TrySnapWalkableGroundProbe(fromPos, searchAnchor, fbLiftY, fbLiftY * 2.05f, 0.55f, maxNonTerrainDy, false, fbWaterLevel, out Vector3 wetSnapped) &&
                    wetSnapped.y >= fbWaterLevel - 0.55f)
                {
                    fallbackPos = wetSnapped;
                    return true;
                }
            }

            return false;
        }

        private static bool TryComputeLateralAdvanceScatterPosition(
            Soldier soldier,
            Squad excludeSquad,
            Vector3 fromPos,
            Vector3 threatDir,
            float minDist,
            float maxDist,
            out Vector3 scatterPos,
            out CombatCover scatterCover)
        {
            scatterPos = fromPos;
            scatterCover = null;
            if (soldier == null || string.IsNullOrEmpty(soldier.faction))
                return false;

            Vector3 fwdDir = threatDir;
            fwdDir.y = 0f;
            if (fwdDir.sqrMagnitude < 0.05f)
            {
                fwdDir = soldier.transform != null ? soldier.transform.forward : Vector3.forward;
                fwdDir.y = 0f;
            }
            fwdDir = fwdDir.sqrMagnitude > 0.001f ? fwdDir.normalized : Vector3.forward;
            Vector3 rightDir = new Vector3(fwdDir.z, 0f, -fwdDir.x);

            float sideFirst = ((AiCore.GetDeterministicHash(soldier.Pointer, 37) & 1) == 0) ? 1f : -1f;
            float probeDist = Mathf.Lerp(minDist, maxDist, 0.55f);
            bool hasWater = AiCore.TryGetActiveWaterLevel(out float waterY);
            bool nearWater = hasWater && fromPos.y <= waterY + 4.5f;
            string myFac = AiCore.GetCachedFaction(soldier);
            float nowLat = AiCore.FastTime;

            // 4 lateral / forward-lateral probe directions along seawall or flank
            float[] cosVals = { 0.20f, 0.20f, 0.0f, 0.0f };
            float[] sinVals = { 0.98f * sideFirst, -0.98f * sideFirst, 1.0f * sideFirst, -1.0f * sideFirst };

            var octree = CoverManager.staticCovers;
            if (octree != null)
            {
                float bestCovScore = float.MaxValue;
                CombatCover bestCov = null;
                Vector3 bestCovPos = fromPos;
                IntPtr prevQuery = AiCore.BeginCoverQueryForSoldier(soldier.Pointer);
                try
                {
                    IntPtr coverCls = AiCore.CombatCoverClassPtr;
                    for (int p = 0; p < 4; p++)
                    {
                        Vector3 probeAnchor = fromPos + (fwdDir * cosVals[p] + rightDir * sinVals[p]) * probeDist;
                        var nearby = AiCore.GetNearbyCoversNonAlloc(octree, probeAnchor, 4.0f);
                        if (nearby == null || nearby.Count == 0)
                            continue;
                        int nearbyCount = nearby.Count;
                        int stride = AiCore.GetCoverScanParams(nearbyCount, 24, soldier.Pointer, out int startOff);
                        for (int i = startOff; i < nearbyCount; i += stride)
                        {
                            AiDestination d = nearby[i];
                            if (d == null || d.Pointer == IntPtr.Zero)
                                continue;
                            IntPtr dPtr = d.Pointer;
                            if (TryGetCachedStaticCoverMeta(dPtr, out StaticCoverMeta preMeta))
                            {
                                if (Mathf.Abs(preMeta.Pos.y - fromPos.y) > 3.5f)
                                    continue;
                                if (nearWater && (preMeta.Pos.y < fromPos.y - 0.45f || preMeta.Pos.y <= waterY + 0.55f))
                                    continue;
                                Vector3 preStep = preMeta.Pos - fromPos;
                                preStep.y = 0f;
                                float preLen = preStep.magnitude;
                                if (preLen < minDist * 0.5f || Vector3.Dot(preStep / preLen, fwdDir) < -0.15f)
                                    continue;
                            }
                            else if (!AiCore.IsNativePtrAssignableTo(dPtr, coverCls))
                            {
                                continue;
                            }

                            CombatCover cc = d.TryCast<CombatCover>();
                            if (!AiCore.IsCombatCoverIntact(cc))
                                continue;

                            StaticCoverMeta meta = GetOrCacheStaticCoverMeta(cc, dPtr);
                            Vector3 cPos = meta.Pos;
                            if (Mathf.Abs(cPos.y - fromPos.y) > 3.5f)
                                continue;
                            if (nearWater && (cPos.y < fromPos.y - 0.45f || cPos.y <= waterY + 0.55f))
                                continue;
                            Vector3 step = cPos - fromPos;
                            step.y = 0f;
                            float stepLen = step.magnitude;
                            if (stepLen < minDist * 0.5f || Vector3.Dot(step / stepLen, fwdDir) < -0.15f)
                                continue;
                            if (!cc.IsCoverAvailable(fwdDir, myFac))
                                continue;

                            AiCore.EvaluateCoverSpotCrowding(
                                dPtr,
                                cPos,
                                myFac,
                                soldier.Pointer,
                                nowLat,
                                checkLiveSoldiers: true,
                                out bool exactResv,
                                out bool hardOverlap,
                                out float nearestFriendlySq);
                            if (exactResv || hardOverlap)
                                continue;

                            CoverAndStancePolicy.ComputeCoverCrowdingPenalty(false, nearestFriendlySq, out float crowdMult, out float crowdAdd);
                            float score = (cPos - probeAnchor).sqrMagnitude * crowdMult + crowdAdd + p * 6.0f;
                            if (score < bestCovScore)
                            {
                                bestCovScore = score;
                                bestCov = cc;
                                bestCovPos = cPos;
                            }
                        }
                    }
                }
                finally
                {
                    AiCore.EndCoverQueryForSoldier(prevQuery);
                }

                if (bestCov != null)
                {
                    scatterPos = bestCovPos;
                    scatterCover = bestCov;
                    return true;
                }
            }

            float liftY = Mathf.Max(6.0f, probeDist * 1.40f);
            float maxNonTerrainDy = Mathf.Clamp(probeDist * 0.12f, 2.0f, 2.4f);
            for (int p = 0; p < 4; p++)
            {
                Vector3 probe = fromPos + (fwdDir * cosVals[p] + rightDir * sinVals[p]) * probeDist;
                if (!AiCore.TrySnapWalkableGroundProbe(fromPos, probe, liftY, liftY * 2.05f, 0.55f, maxNonTerrainDy, hasWater, waterY, out Vector3 snapped))
                    continue;
                if (nearWater && snapped.y < fromPos.y - 0.50f)
                    continue;
                AiCore.EvaluateCoverSpotCrowding(IntPtr.Zero, snapped, myFac, soldier.Pointer, nowLat, checkLiveSoldiers: true, out _, out bool hardOverlap, out _);
                if (hardOverlap)
                    continue;
                scatterPos = snapped;
                return true;
            }

            return false;
        }

        internal static bool TryTriggerImmediateIndividualFallback(Soldier soldier, Vector3 myPos)
        {
            if (soldier == null || soldier.Pointer == IntPtr.Zero || soldier.aiController == null || !AiCore.CanBotMoveAutonomously(soldier))
                return false;

            if (AiCore.IsOnBridgeOrNarrowCrossing(myPos))
                return false;

            bool retreatsEnabled = ModCompat.IsEnabled(VisionConfig.EnableTacticalRetreatsAndRegroup, CompatYieldFlags.TacticalRetreatsAndRegroup);
            if (CoverAndStancePolicy.ShouldSuppressRearwardFallback(
                    retreatsEnabled,
                    AiCore.IsAmphibiousBeachheadInvader(AiCore.GetCachedFaction(soldier), myPos),
                    uncounterableArmorClose: false))
            {
                return false;
            }

            AiCore.SoldierFastHandles fbHandles = AiCore.GetOrCreateSoldierHandles(soldier);
            float now = Time.time;
            if (fbHandles != null && now < fbHandles.Goap.NextIndividualFallbackTime)
                return false;

            Squad sq = soldier.joinedSquad;
            Vector3 threatPos = myPos + (soldier.transform != null ? soldier.transform.forward * 15.0f : Vector3.forward * 15.0f);
            Spottable smokeTarget = null;
            bool hasGenuineThreat = TryResolveBotSmokeThreatPosition(soldier, fbHandles, myPos, now, null, out Vector3 resolvedThreatPos, out Spottable resolvedSpottable);
            if (hasGenuineThreat)
            {
                threatPos = resolvedThreatPos;
                smokeTarget = resolvedSpottable;
            }

            if (!TryComputeTacticalFallbackPosition(soldier, sq, myPos, threatPos, 20.0f, 34.0f, out Vector3 fbDest))
                return false;

            // Pop personal smoke grenade toward the genuine threat before sprinting back — obeying cooldown & nearby active smoke!
            SquadBlackboard fbBoard = default;
            bool hasFbBoard = sq != null && sq.Pointer != IntPtr.Zero && _squadBlackboards.TryGetValue(sq.Pointer, out fbBoard);
            if (hasGenuineThreat &&
                soldier.inventory != null &&
                !soldier.isInHandsAnimation &&
                !soldier.isInBodyAnimation &&
                now > soldier.throw_end_time + 4.0f &&
                (fbHandles == null || now >= fbHandles.Goap.NextSmokeGrenadeTime) &&
                (!hasFbBoard || now >= fbBoard.SmokeActiveUntil))
            {
                VirtualItem smoke = AiCore.FindNonLethalSmokeInInventory(soldier.inventory);
                if (smoke != null &&
                    TryThrowTacticalSmokeToward(soldier, smoke, threatPos, smokeTarget, isDefensive: true, now, isEmergencyRescueOrRetreat: true))
                {
                    if (fbHandles != null)
                        fbHandles.Goap.NextSmokeGrenadeTime = now + 32.0f;
                    if (hasFbBoard)
                    {
                        fbBoard.SmokeActiveUntil = now + 22.0f;
                        fbBoard.LastSmokeTargetPos = threatPos;
                        _squadBlackboards[sq.Pointer] = fbBoard;
                    }
                    GoapSmokeScreensCount++;
                }
            }

            if (fbHandles != null)
            {
                AiCore.SetBotMoveOverride(fbHandles, AiCore.BotMoveOverrideKind.EmergencyFallback, fbDest, now + 8.5f);
                fbHandles.Goap.NextIndividualFallbackTime = now + 36.0f;
                fbHandles.Stance.LocalCoverProtectedUntil = now + 8.5f;
            }

            SetBotPose(soldier.aiController, soldier, SoldierPose.Idle, true, priority: SoldierStancePriority.MovementOverrideOrVault);
            AiCore.MoveBotTowardPosition(soldier.aiController, soldier, fbDest, 2.2f, 3.0f);
            TrySayTacticalVoice(soldier, sq, VoiceManager.VoiceClip.timeToRetreat, 0.05f);
            TacticalRetreatsCount++;
            GoapPlansExecutedCount++;
            BotActionTrace.RecordEvent(soldier, BotTraceEventKind.FallbackRetreat, "immediate_fallback");
            return true;
        }

        private static bool HasHighValueArtilleryTargetNear(string myFaction, Vector3 strikePos)
        {
            AiCore.EnsureWorldSnapshot();
            var soldiers = AiCore.WorldSoldiers;
            int sCount = AiCore.WorldSoldierCount;
            int enemyInfantryNear = 0;
            const float infRadSq = 20.0f * 20.0f;
            for (int i = 0; i < sCount; i++)
            {
                ref AiCore.SoldierSnapshot ss = ref soldiers[i];
                if (ss.Ptr == IntPtr.Zero || ss.HasSurrendered || ss.IsInjured || string.IsNullOrEmpty(ss.Faction) || AiCore.AreSameSideFactions(myFaction, ss.Faction))
                    continue;
                if ((ss.Pos - strikePos).sqrMagnitude <= infRadSq)
                {
                    if (ss.IsExposedStaticGunner)
                        return true;
                    if (ss.IsOnVehicle && AiCore.TryGetSoldierHandles(ss.Ptr, out AiCore.SoldierFastHandles sh))
                    {
                        AiCore.VehicleFastHandles vh = AiCore.GetCachedCurrentVehicleHandles(sh, Time.time);
                        if (vh != null && vh.IsStaticEmplacement && !vh.IsAir)
                            return true;
                    }
                    enemyInfantryNear++;
                    if (enemyInfantryNear >= 2)
                        return true;
                }
            }

            const float vehRadSq = 24.0f * 24.0f;
            for (int c = 0; c < _knownEnemyClusters.Count; c++)
            {
                KnownEnemyCluster cl = _knownEnemyClusters[c];
                if (cl.VehicleTarget != null &&
                    cl.VehicleTarget.Pointer != IntPtr.Zero &&
                    !string.IsNullOrEmpty(cl.Faction) &&
                    AiCore.AreEnemyFactions(myFaction, cl.Faction) &&
                    (cl.Position - strikePos).sqrMagnitude <= vehRadSq)
                {
                    return true;
                }
            }

            try
            {
                BattleManager bm = BattleManager.instance;
                BattlePhase phase = (bm != null && bm.phases != null && bm.currentPhaseNum >= 0 && bm.currentPhaseNum < bm.phases.Length)
                    ? bm.phases[bm.currentPhaseNum]
                    : null;
                if (phase != null)
                {
                    BattleData bd = bm.battleData;
                    _reusableMoveOrderObjectives.Clear();
                    AiCore.CollectActiveMissionObjectives(phase, _reusableMoveOrderObjectives);
                    for (int o = 0; o < _reusableMoveOrderObjectives.Count; o++)
                    {
                        MissionObjective obj = _reusableMoveOrderObjectives[o];
                        if (obj == null || obj.transform == null)
                            continue;
                        if ((obj.transform.position - strikePos).sqrMagnitude > 30.0f * 30.0f)
                            continue;
                        if (AiCore.ClassifyMissionObjectiveForFaction(obj, myFaction, bd, out bool isHeld, out _, out float contest) &&
                            (!isHeld || contest > 0.05f))
                        {
                            _reusableMoveOrderObjectives.Clear();
                            return true;
                        }
                    }
                    _reusableMoveOrderObjectives.Clear();
                }
            }
            catch { }
            return false;
        }

        private static void TryTriggerSquadRadioSupport(Squad sq, Soldier leader)
        {
            if (sq != null &&
                leader != null &&
                (leader.Params == null || leader.Params.canUseRadio) &&
                sq.HasRadioman() &&
                !sq.RadioRequestActive() &&
                sq.SomeTimePassedSinceLastRadioRequest() &&
                leader.aiController != null)
            {
                try
                {
                    if (leader.aiController.visibleTarget != null &&
                        leader.transform != null &&
                        AiCore.TryGetSpottableCenter(leader.aiController.visibleTarget, out Vector3 visEnemyPos))
                    {
                        Vector3 lp = leader.transform.position;
                        CommandAndHqPolicy.ComputeProjectedArtilleryTarget(lp.x, lp.y, lp.z, visEnemyPos.x, visEnemyPos.y, visEnemyPos.z, out _, out _, out _);
                    }
                    sq.TryAssignRadioOrder(leader.aiController, leader);
                }
                catch { }
            }
        }

        internal static void NotifySquadMemberKilled(Soldier victim)
        {
            NotifyFriendlyHitOrCasualty(victim, Vector3.zero, false, isFatalOrDown: true);
        }

        internal static void NotifyFriendlyHitOrCasualty(
            Soldier victim,
            Vector3 shooterOrOrigin,
            bool hasShooterOrigin,
            bool isFatalOrDown,
            Soldier killer = null)
        {
            if (victim == null || victim.Pointer == IntPtr.Zero)
                return;

            Transform vTr = victim.transform;
            if (vTr == null)
                return;

            IntPtr victimPtr = victim.Pointer;
            Vector3 hitPos = vTr.position;
            string victimFac = AiCore.GetCachedFaction(victim);
            if (string.IsNullOrEmpty(victimFac))
                return;

            float now = Time.time;
            if (VisionConfig.EnableEmergentDecisionEngine.Value)
            {
                EmergentRuntimeBridge.NotifyFriendlyHit(victim, shooterOrOrigin, hasShooterOrigin, isFatalOrDown);
            }
            Squad victimSq = victim.joinedSquad;
            IntPtr victimSqPtr = (victimSq != null && victimSq.Pointer != IntPtr.Zero) ? victimSq.Pointer : IntPtr.Zero;

            if (isFatalOrDown && victimSqPtr != IntPtr.Zero && !AiCore.IsTrueVehicleCrewSquad(victimSq))
            {
                _squadBlackboards.TryGetValue(victimSqPtr, out SquadBlackboard board);
                float dt = board.LastDeathDecayUpdateTime > 0f ? Mathf.Max(0f, now - board.LastDeathDecayUpdateTime) : 0f;
                board.DecayedRecentDeaths = board.DecayedRecentDeaths * Mathf.Exp(-dt * 0.05f) + 1.0f;
                board.LastDeathDecayUpdateTime = now;
                board.LastCasualtyPos = hitPos;
                board.LastCasualtyTime = now;
                _squadBlackboards[victimSqPtr] = board;
            }

            if (!isFatalOrDown &&
                victim.IsAlive &&
                AiCore.IsLocallyOwnedBot(victim) &&
                VisionConfig.EnableTacticalVoiceCallouts.Value &&
                (AiCore.GetDeterministicHash(victimPtr, Mathf.RoundToInt(now * 10f)) & 15) < 7)
            {
                VoiceManager.VoiceClip hitClip = victim.isBleeding
                    ? VoiceManager.VoiceClip.iVeBeenHit
                    : VoiceManager.VoiceClip.imUnderFire;
                TrySayTacticalVoice(victim, victimSq, hitClip, 0.06f);
            }

            // Cross-squad witness reaction (#23): up to 25m LOS / 14m close shout in same squad (14m adjacent).
            // Exposed wingmen who see a squadmate go down hesitate and reroute instead of sprinting into the killzone;
            // unseen squadmates already sheltered behind cover hold orders without panic suppression.
            AiCore.EnsureWorldSnapshot();
            int wCount = AiCore.WorldSoldierCount;
            var soldiers = AiCore.WorldSoldiers;
            int addCapBase = isFatalOrDown ? 28 : 22;
            bool isSpike = AiCore.IsFrameSpike(0.030f);
            int losChecksLeft = 4;
            bool hasValidEnemyKiller = isFatalOrDown &&
                                       AiCore.IsUnityAlive(killer) &&
                                       AiCore.IsAliveFast(killer) &&
                                       !AiCore.HasSurrendedFast(killer) &&
                                       !AiCore.IsOnVehicleFast(killer) &&
                                       AiCore.AreEnemyFactions(victimFac, AiCore.GetCachedFaction(killer));
            Vector3 killerPos = hasShooterOrigin
                ? shooterOrOrigin
                : (hasValidEnemyKiller && AiCore.IsUnityAlive(killer.transform) ? AiCore.FastGetPosition(killer.transform) : Vector3.zero);
            bool hasKillerOriginOrCue = hasValidEnemyKiller && (hasShooterOrigin || AiCore.IsUnityAlive(killer.transform));
            bool wkEnabled = VisionConfig.EnableWitnessedKillerPriority != null && VisionConfig.EnableWitnessedKillerPriority.Value;
            float wkWindowMult = wkEnabled ? AiCore.GetTacticalIntensityModifiersForFaction(victimFac).WitnessedKillerWindowMult : 1.0f;

            for (int i = 0; i < wCount; i++)
            {
                ref AiCore.SoldierSnapshot s = ref soldiers[i];
                if (s.IsPlayer ||
                    s.Ref == null ||
                    s.Ptr == victimPtr ||
                    s.IsOnVehicle ||
                    s.IsInjured ||
                    s.HasSurrendered)
                {
                    continue;
                }

                if (!AiCore.AreSameSideFactions(victimFac, s.Faction))
                    continue;

                bool sameSquad = victimSqPtr != IntPtr.Zero && s.SquadPtr == victimSqPtr;
                float maxR = sameSquad ? 25.0f : 14.0f;
                float distSq = (s.Pos - hitPos).sqrMagnitude;
                if (distSq > maxR * maxR)
                    continue;

                AiCore.SoldierFastHandles ah = s.Handles ?? AiCore.GetOrCreateSoldierHandles(s.Ref);
                if (ah == null || !AiCore.IsLocallyOwnedBot(ah))
                    continue;

                float dist = Mathf.Sqrt(distSq);
                bool isShelteredInCover = AiCore.IsOnCoverFast(ah) || now < ah.Stance.LocalCoverProtectedUntil;
                bool isMovingOrExposed = !isShelteredInCover || (ah.Ai != null && AiCore.IsMovingFast(ah, ah.Ai, now));
                bool needLosForWk = wkEnabled && hasKillerOriginOrCue && (dist > 14.0f || !sameSquad);
                bool hasVisualLos = false;
                if (losChecksLeft > 0 && !isSpike && (dist > 12.0f || isMovingOrExposed || needLosForWk))
                {
                    losChecksLeft--;
                    Transform obsRoot = ah.RootTr ?? (ah.Tr != null ? ah.Tr.root : null);
                    hasVisualLos = !AiCore.LinecastEnvironment(
                        s.Pos + Vector3.up * 1.45f,
                        hitPos + Vector3.up * 1.0f,
                        obsRoot,
                        out _,
                        ignoreVehicles: true);
                }

                // Witnessed Killer Target Priority (strictly non-omniscient, symmetric for AI & human killers).
                // Runs even if a sheltered witness holds orders instead of panicking out of cover.
                if (CoverAndStancePolicy.ShouldRecordWitnessedKiller(
                        wkEnabled,
                        isFatalOrDown,
                        sameSquad,
                        dist,
                        hasVisualLos,
                        hasKillerOriginOrCue))
                {
                    if (ah.Combat.WitnessedKillerPtr == killer.Pointer && now < ah.Combat.WitnessedKillerUntil)
                        ah.Combat.WitnessedKillerKills = (byte)Mathf.Min(3, ah.Combat.WitnessedKillerKills + 1);
                    else
                    {
                        ah.Combat.WitnessedKillerPtr = killer.Pointer;
                        ah.Combat.WitnessedKillerKills = 1;
                    }
                    ah.Combat.WitnessedKillerUntil = now + CoverAndStancePolicy.WitnessedKillerWindowSeconds * wkWindowMult;
                    ah.Combat.WitnessedKillerPos = killerPos;
                    ah.Combat.NextHvtPriorityScanTime = Mathf.Min(ah.Combat.NextHvtPriorityScanTime, now + 0.15f);

                    Vector3 toKiller = killerPos - s.Pos;
                    toKiller.y = 0f;
                    if (toKiller.sqrMagnitude > 0.25f)
                    {
                        Vector3 killerDir = toKiller.normalized;
                        ah.Vision.ThreatSector = new ThreatSectorCache
                        {
                            ExpireTime = Mathf.Max(ah.Vision.ThreatSector.ExpireTime, now + 4.5f),
                            WatchDir = killerDir,
                            HasActiveContact = true
                        };
                        ah.Vision.WatchDirHoldUntil = Mathf.Max(ah.Vision.WatchDirHoldUntil, now + 2.2f);
                    }
                }

                if (now < ah.NextWitnessReactTime)
                    continue;

                WitnessedCasualtyReaction react = CommandAndHqPolicy.EvaluateWitnessedCasualtyReaction(
                    sameSquad, dist, hasVisualLos, isMovingOrExposed, isShelteredInCover);
                if (react == WitnessedCasualtyReaction.HoldOrders)
                    continue;

                ah.NextWitnessReactTime = now + 3.5f;

                int addSupp = Mathf.Min(addCapBase, Mathf.Max(0, 58 - Mathf.RoundToInt(s.Ref.GetSuppressionValue())));
                if (addSupp > 0)
                {
                    float savedSuppressEnd = s.Ref.suppress_time_end;
                    s.Ref.suppress_time_end = now + 10.0f;
                    s.Ref.Suppress(addSupp, null);
                    s.Ref.suppress_time_end = savedSuppressEnd;
                }

                ah.Emergent.NextPlanTime = Mathf.Min(ah.Emergent.NextPlanTime, now + 0.08f + (i % 5) * 0.05f);
                if (ah.Combat.FireAndMovement.InFiringHalt)
                {
                    ah.Combat.FireAndMovement.InFiringHalt = false;
                }

                if (react == WitnessedCasualtyReaction.HesitateAndSeekAlternateRoute)
                {
                    float hesitateDur = 0.90f + ((AiCore.GetDeterministicHash(s.Ptr, 47) & 15) * (0.60f / 15f));
                    ah.Combat.WitnessHesitateUntil = Mathf.Max(ah.Combat.WitnessHesitateUntil, now + hesitateDur);
                    ah.Stance.NextLocalCoverSeekTime = Mathf.Min(ah.Stance.NextLocalCoverSeekTime, now + 0.15f);
                }

                if (hasShooterOrigin &&
                    s.SquadPtr != IntPtr.Zero &&
                    _squadBlackboards.TryGetValue(s.SquadPtr, out SquadBlackboard wBoard) &&
                    (!wBoard.HasActiveThreat || now - wBoard.LastKnownThreatTime > 2.0f))
                {
                    wBoard.LastKnownThreatPos = shooterOrOrigin;
                    wBoard.LastKnownThreatTime = now;
                    Vector3 d = shooterOrOrigin - s.Pos;
                    d.y = 0f;
                    if (d.sqrMagnitude > 0.01f)
                        wBoard.ThreatDirection = d.normalized;
                    _squadBlackboards[s.SquadPtr] = wBoard;
                }
            }
        }

        internal static void TriggerSquadLeaderLossShock(Squad sq, ref SquadBlackboard board, IntPtr fallenLeaderPtr, float now)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero)
                return;

            float peak = 0.13f;
            if (fallenLeaderPtr != IntPtr.Zero &&
                AiCore.TryGetSoldierHandles(fallenLeaderPtr, out AiCore.SoldierFastHandles oldH) &&
                oldH.Veterancy.Record.Initialized)
            {
                if (IsLeaderPersonality(oldH.Veterancy.Record.Personality))
                    peak += 0.03f;
                if (GetVeteranTierByPtr(fallenLeaderPtr) >= 2)
                    peak += 0.02f;
            }

            peak = Mathf.Clamp(peak, 0.12f, 0.18f);
            board.LeaderShockPeak = Mathf.Max(board.LeaderShockPeak, peak);
            board.LeaderShockUntil = Mathf.Max(board.LeaderShockUntil, now + 20.0f);
        }

        internal static void NotifySquadLeaderLost(Soldier victim, float now)
        {
            if (ReferenceEquals(victim, null) || victim == null || victim.Pointer == IntPtr.Zero)
                return;

            Squad sq = victim.joinedSquad;
            if (ReferenceEquals(sq, null) || sq == null || sq.Pointer == IntPtr.Zero)
                return;

            if (_squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard board) &&
                (victim.IsSquadLeader() || board.LastAliveLeaderPtr == victim.Pointer))
            {
                TriggerSquadLeaderLossShock(sq, ref board, victim.Pointer, now);
                board.LastAliveLeaderPtr = IntPtr.Zero;
                board.LeaderBraveryAura = 0f;
                board.LeaderRoseToOccasion = false;
                board.PendingLeaderSuccession = true;
                _squadBlackboards[sq.Pointer] = board;
            }
        }

        internal static SquadBlackboard GetSquadBlackboardBudgeted(Squad sq, Soldier fallbackSoldier, float now, ref int refreshBudget)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero)
                return default;

            if (_squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard cached))
            {
                if (now < cached.NextRefreshTime || refreshBudget <= 0)
                    return cached;

                refreshBudget--;
                return GetOrUpdateSquadBlackboard(sq, fallbackSoldier, allowRefresh: true);
            }

            if (refreshBudget <= 0)
                return default;

            refreshBudget--;
            return GetOrUpdateSquadBlackboard(sq, fallbackSoldier, allowRefresh: true);
        }

        internal static SquadBlackboard GetOrUpdateSquadBlackboard(Squad sq, Soldier fallbackSoldier, bool allowRefresh = true)
        {
            if (ReferenceEquals(sq, null) || sq.Pointer == IntPtr.Zero)
            {
                return default;
            }

            IntPtr sqPtr = sq.Pointer;
            float now = AiCore.FastTime;
            if (_squadBlackboards.TryGetValue(sqPtr, out SquadBlackboard board) &&
                (now < board.NextRefreshTime || !allowRefresh))
            {
                return board;
            }

            long profBoardStart = HitchProfiler.Begin();
            try
            {
            board.NextRefreshTime = now + 0.60f + (AiCore.GetDeterministicHash(sqPtr, 19) & 15) * 0.03f;
            if (board.LastDeathDecayUpdateTime > 0f)
            {
                float deathDt = AiCore.Max(0f, now - board.LastDeathDecayUpdateTime);
                board.DecayedRecentDeaths *= MathF.Exp(-deathDt * 0.05f);
                if (board.DecayedRecentDeaths < 0.05f)
                    board.DecayedRecentDeaths = 0f;
            }
            board.LastDeathDecayUpdateTime = now;

            Soldier actualLeader = sq.Leader;
            bool actualLeaderHealthy = AiCore.IsUnityAlive(actualLeader) && actualLeader.IsAlive && !actualLeader.IsInjured && !actualLeader.HasSurrended();
            if (board.LastAliveLeaderPtr != IntPtr.Zero &&
                (!actualLeaderHealthy || actualLeader.Pointer != board.LastAliveLeaderPtr))
            {
                bool prevDownOrLost = !AiCore.TryGetSoldierHandles(board.LastAliveLeaderPtr, out AiCore.SoldierFastHandles prevH) ||
                                      prevH == null ||
                                      !AiCore.IsUnityAlive(prevH.Ref) ||
                                      !prevH.Ref.IsAlive ||
                                      prevH.Ref.IsInjured ||
                                      prevH.Ref.HasSurrended();
                if (prevDownOrLost)
                {
                    TriggerSquadLeaderLossShock(sq, ref board, board.LastAliveLeaderPtr, now);
                    board.PendingLeaderSuccession = true;
                }
            }

            if (actualLeaderHealthy)
            {
                board.LastAliveLeaderPtr = actualLeader.Pointer;
                if (board.PendingLeaderSuccession)
                {
                    TryEvaluateRiseToTheOccasion(actualLeader, sq, ref board, now, hasBoard: true);
                    board.PendingLeaderSuccession = false;
                }
                board.LeaderBraveryAura = ComputeLeaderBraveryAura(actualLeader);
                board.LeaderRoseToOccasion = HasSoldierRisenToOccasion(actualLeader);
            }
            else
            {
                board.LeaderBraveryAura = 0f;
                board.LeaderRoseToOccasion = false;
            }

            Soldier leader = (AiCore.IsUnityAlive(actualLeader) && actualLeader.IsAlive) ? actualLeader : fallbackSoldier;
            if (!AiCore.IsUnityAlive(leader))
            {
                _squadBlackboards[sqPtr] = board;
                return board;
            }
            AiCore.SoldierFastHandles ldrH = AiCore.GetOrCreateSoldierHandles(leader);
            Transform ldrTr = (ldrH != null && AiCore.IsUnityAlive(ldrH.Tr)) ? ldrH.Tr : leader.transform;
            if (!AiCore.IsUnityAlive(ldrTr))
            {
                _squadBlackboards[sqPtr] = board;
                return board;
            }

            ldrTr.GetPositionAndRotation(out Vector3 sqCenter, out Quaternion ldrRot);
            Vector3 ldrFwd = AiCore.QuaternionForward(in ldrRot);
            board.SquadCenter = sqCenter;
            string leaderFac = AiCore.GetCachedFaction(leader);

            if (board.FirstSeenTime <= 0f || now < board.FirstSeenTime)
                board.FirstSeenTime = now;
            bool inSpawnGrace = (now - board.FirstSeenTime) < 6.0f;

            bool playerInSquadNow = sq.IsPlayerInSquad();
            bool playerJustJoined = playerInSquadNow && !board.PlayerWasInSquad;
            if (playerJustJoined)
            {
                board.PlayerWasInSquad = true;
                board.PlayerJoinedSquadTime = now;
                board.EverNotifiedRadioCutoff = false;
            }
            else if (!playerInSquadNow)
            {
                board.PlayerWasInSquad = false;
                board.EverNotifiedRadioCutoff = false;
            }
            bool inPlayerJoinGrace = playerInSquadNow && (board.PlayerJoinedSquadTime <= 0f || (now - board.PlayerJoinedSquadTime) < 6.0f);

            // Check Radioman status & detect sudden loss or field recovery of squad Radioman
            Soldier rad = sq.GetRadioman();
            bool hasFootRadiomanNow = AiCore.IsUnityAlive(rad) && rad.IsAlive && !rad.HasSurrended();
            bool hasAliveRadNow = hasFootRadiomanNow || IsMountedOnGroundVehicle(leader);
            bool isFirstRadioInit = board.RadioNetToastInitState == 0;
            if (isFirstRadioInit || inSpawnGrace)
            {
                board.PreviouslyHadAliveRadioman = hasAliveRadNow;
                board.PreviouslyHadFootRadioman = hasFootRadiomanNow;
            }
            bool radiomanJustDied = !isFirstRadioInit && !inSpawnGrace && board.PreviouslyHadFootRadioman && !hasFootRadiomanNow && !hasAliveRadNow;
            bool radiomanJustRecovered = !isFirstRadioInit && !inSpawnGrace && !inPlayerJoinGrace && !board.PreviouslyHadFootRadioman && hasFootRadiomanNow;
            bool hadRecordedRadioLoss = board.LastRadiomanLostTime > 0f;

            if (radiomanJustDied)
            {
                _initialHqSpawnBriefingConsumed.Add(sqPtr);
                board.LastRadiomanLostTime = now;
                board.NetDirective = SquadNetDirective.Disconnected_Autonomous;
                RadioNetCutoffsCount++;
                TrySayTacticalVoice(leader, sq, VoiceManager.VoiceClip.radiomanIsDead, 0.35f);
                if (VisionConfig.DebugLogging.Value)
                {
                    AiCore.LogDebug("RadioNet", $"{leaderFac} squad '{sq.squadName}' lost its Radioman! Cut off from distant Command Net.");
                }
            }
            else if (hasAliveRadNow)
            {
                _initialHqSpawnBriefingConsumed.Add(sqPtr);
                board.LastRadiomanLostTime = 0f;
            }
            board.PreviouslyHadAliveRadioman = hasAliveRadNow;
            board.PreviouslyHadFootRadioman = hasFootRadiomanNow;

            board.IsConnectedToRadioNet = IsSquadConnectedToRadioNet(sq);
            if (!board.IsConnectedToRadioNet)
            {
                board.NetDirective = SquadNetDirective.Disconnected_Autonomous;
            }

            // Debounced Radio Net Disconnected / Regained Toasts for Player Squads (Local HUD + Host-Assist Co-op Chat)
            if (VisionConfig.EnableRadiomanIntelNet.Value)
            {
                bool liveRadioLink = HasLiveRadioOrRelayLink(sq);
                if (isFirstRadioInit || inSpawnGrace || playerJustJoined)
                {
                    board.RadioNetToastInitState = (liveRadioLink || hasAliveRadNow) ? (byte)2 : (byte)1;
                    board.RadioRelayPendingFlipSince = 0f;
                    if (playerJustJoined)
                        board.NextRadioNetStatusToastTime = AiCore.Max(board.NextRadioNetStatusToastTime, now + 6.0f);
                }
                else if (playerInSquadNow)
                {
                    if (radiomanJustDied)
                    {
                        board.RadioNetToastInitState = liveRadioLink ? (byte)2 : (byte)1;
                        board.RadioRelayPendingFlipSince = 0f;
                        board.NextRadioNetStatusToastTime = now + 16.0f;
                        board.EverNotifiedRadioCutoff = !liveRadioLink;
                        string lostMsg = !liveRadioLink
                            ? "Squad Radio: Radioman down \u2014 squad cut off from Command Net! (Loot a radio or stay near friendly squads)"
                            : "Squad Radio: Radioman down \u2014 squad holding HQ link via nearby friendly relay";
                        AiCore.TryShowLocalPlayerRadioHint(sq, lostMsg, requireLeader: false, minInterval: 6.0f);
                    }
                    else if (radiomanJustRecovered)
                    {
                        board.RadioNetToastInitState = 2;
                        board.RadioRelayPendingFlipSince = 0f;
                        board.NextRadioNetStatusToastTime = now + 16.0f;
                        if (hadRecordedRadioLoss || board.EverNotifiedRadioCutoff || (now - board.FirstSeenTime) >= 6.0f)
                        {
                            Soldier lp = Soldier.CurrentControlledSoldierOrNull();
                            bool playerIsRad = AiCore.IsUnityAlive(lp) && lp.IsAlive && !ReferenceEquals(lp.joinedSquad, null) && lp.joinedSquad.Pointer == sqPtr && lp.IsRadioman();
                            string recMsg = playerIsRad
                                ? "Squad Radio: You recovered a field radio \u2014 squad reconnected to HQ Command Net!"
                                : "Squad Radio: Field radio recovered \u2014 squad reconnected to HQ Command Net!";
                            AiCore.TryShowLocalPlayerRadioHint(sq, recMsg, requireLeader: false, minInterval: 6.0f);
                        }
                        board.EverNotifiedRadioCutoff = false;
                    }
                    else if (!hasAliveRadNow)
                    {
                        // Relay notices fire strictly when NO alive Radioman exists in the squad
                        bool wasNotifiedConnected = board.RadioNetToastInitState == 2;
                        if (liveRadioLink != wasNotifiedConnected)
                        {
                            if (!inPlayerJoinGrace)
                            {
                                if (board.RadioRelayPendingFlipSince <= 0f)
                                    board.RadioRelayPendingFlipSince = now;

                                if ((now - board.RadioRelayPendingFlipSince) >= 4.0f && now >= board.NextRadioNetStatusToastTime)
                                {
                                    board.RadioNetToastInitState = liveRadioLink ? (byte)2 : (byte)1;
                                    board.RadioRelayPendingFlipSince = 0f;
                                    board.NextRadioNetStatusToastTime = now + 20.0f;

                                    if (!liveRadioLink)
                                    {
                                        board.EverNotifiedRadioCutoff = true;
                                        AiCore.TryShowLocalPlayerRadioHint(
                                            sq,
                                            "Squad Radio: Squad out of friendly relay range \u2014 cut off from HQ Command Net",
                                            requireLeader: false,
                                            minInterval: 6.0f);
                                    }
                                    else if (board.EverNotifiedRadioCutoff)
                                    {
                                        board.EverNotifiedRadioCutoff = false;
                                        AiCore.TryShowLocalPlayerRadioHint(
                                            sq,
                                            "Squad Radio: Squad back in friendly relay range \u2014 reconnected to HQ Command Net",
                                            requireLeader: false,
                                            minInterval: 6.0f);
                                    }
                                }
                            }
                        }
                        else
                        {
                            board.RadioRelayPendingFlipSince = 0f;
                        }
                    }
                    else
                    {
                        board.RadioNetToastInitState = 2;
                        board.RadioRelayPendingFlipSince = 0f;
                        board.EverNotifiedRadioCutoff = false;
                    }
                }
            }

            // Populate Macro Objective & Dynamic Operations Ticket / Attrition state
            board.IsInvaderFaction = false;
            board.TicketRatio01 = 1.0f;
            board.HasActiveObjectiveTask = false;
            board.IsDefendingObjective = false;
            board.ObjectiveCaptureProgress = 0f;
            float capDelta = 0f;
            bool hasPrevCapSample = false;

            SquadTask curTask = sq.currentTask;
            bool hasCurTask = !ReferenceEquals(curTask, null) && curTask.Pointer != IntPtr.Zero;
            try
            {
                BattleData bd = BattleManager.GetCurrentBattleData();
                bool hasBd = !ReferenceEquals(bd, null) && bd.Pointer != IntPtr.Zero;
                if (!ConquestEconomy.IsActive && hasBd && !string.IsNullOrEmpty(leaderFac))
                {
                    board.IsInvaderFaction = bd.IsInvaderFaction(leaderFac);
                    if (board.IsInvaderFaction && bd.invadersTickets > 0)
                    {
                        short remTickets = bd.GetRemainingInvaderTickets();
                        board.TicketRatio01 = AiCore.Clamp01(remTickets / AiCore.Max(40f, (float)bd.invadersTickets));
                    }
                }

                if (hasCurTask)
                {
                    board.HasActiveObjectiveTask = true;
                    board.ObjectivePosition = curTask.GetTaskDestination();
                    AiCore.EvaluateSquadTaskForFaction(
                        curTask,
                        leaderFac,
                        bd,
                        _garrisonAssignedObjectiveBySquad.ContainsKey(sqPtr),
                        out board.IsDefendingObjective,
                        out board.ObjectiveCaptureProgress,
                        recentlyLostToInvaders: IsObjectiveRecentlyLostToInvaders(curTask.Pointer, now));
                    if (ConquestEconomy.IsActive)
                    {
                        board.IsInvaderFaction = !board.IsDefendingObjective;
                    }
                    if (board.PrevObjectiveTaskPtr == curTask.Pointer)
                    {
                        capDelta = board.ObjectiveCaptureProgress - board.PrevObjectiveCaptureProgress;
                        hasPrevCapSample = true;
                    }
                    else
                    {
                        board.ObjectiveTickingAgainstUntil = 0f;
                    }
                    board.PrevObjectiveTaskPtr = curTask.Pointer;
                    board.PrevObjectiveCaptureProgress = board.ObjectiveCaptureProgress;
                }
                else
                {
                    board.PrevObjectiveTaskPtr = IntPtr.Zero;
                    board.PrevObjectiveCaptureProgress = 0f;
                    board.ObjectiveTickingAgainstUntil = 0f;
                }
            }
            catch { }

            // Scan squad members once to find active threat, alive count, MG/Medic/AT/smoke/ammo presence & surrendered comrades
            board.HasActiveThreat = false;
            board.ThreatIsArmor = false;
            board.HasAliveMachineGunner = false;
            board.HasAliveMedic = false;
            board.SquadHasAntiTank = false;
            board.SquadHasSmokeAvailable = false;
            board.SquadOutOfAmmo = false;
            board.PrimaryTarget = null;
            board.SurrenderedComrade = null;
            board.AliveMemberCount = 0;
            board.NearbyEnemyCount42m = 0;
            board.NearbyFriendlyCount42m = 0;
            board.NearbyFriendlyCount25m = 0;
            board.FriendlyUnitsInsideObjective = 0;
            board.EnemyUnitsInsideObjective = 0;
            board.CloserFriendlyUnitsToObjective = 0;

            int dryAmmoMembers = 0;
            float bestThreatScore = -999f;
            var units = sq.units;
            if (units != null)
            {
                int uCount = units.Count;
                for (int i = 0; i < uCount; i++)
                {
                    Soldier u = units[i];
                    if (!AiCore.IsUnityAlive(u) || !u.IsAlive)
                        continue;

                    IntPtr uPtr = u.Pointer;
                    bool hasUH = AiCore.TryGetSoldierHandles(uPtr, out AiCore.SoldierFastHandles uH) && uH != null;
                    if (u.HasSurrended())
                    {
                        if (!AiCore.IsUnityAlive(board.SurrenderedComrade) &&
                            AiCore.IsTrueSurrenderedPrisoner(u) &&
                            (!hasUH || !uH.Goap.FootStuck.SurrenderedFromTrap))
                        {
                            Transform uTr = (hasUH && AiCore.IsUnityAlive(uH.Tr)) ? uH.Tr : u.transform;
                            if (AiCore.IsUnityAlive(uTr))
                            {
                                Vector3 uPos = AiCore.FastGetPosition(uTr);
                                float dxU = uPos.x - sqCenter.x;
                                float dzU = uPos.z - sqCenter.z;
                                float horizDistU = AiCore.Sqrt(dxU * dxU + dzU * dzU);
                                if (AiCore.Abs(uPos.y - sqCenter.y) <= 2.6f + horizDistU * 0.55f &&
                                    !HasArmedEnemyNearPosition(uPos, leaderFac, 10.0f))
                                {
                                    board.SurrenderedComrade = u;
                                }
                            }
                        }
                        continue;
                    }

                    board.AliveMemberCount++;
                    if (u.hasMg || u.IsGunner() || AiCore.IsUnityAlive(u.GetHeldFunctionalBipod()))
                    {
                        board.HasAliveMachineGunner = true;
                    }
                    if (u.hasSyringe)
                    {
                        board.HasAliveMedic = true;
                    }
                    if (!board.SquadHasAntiTank && HasUsableAntiTankCapability(u))
                    {
                        board.SquadHasAntiTank = true;
                    }
                    if (!board.SquadHasSmokeAvailable && AiCore.IsUnityAlive(u.inventory))
                    {
                        var uSmoke = AiCore.FindNonLethalSmokeInInventory(u.inventory);
                        if (!ReferenceEquals(uSmoke, null) && uSmoke.Pointer != IntPtr.Zero)
                            board.SquadHasSmokeAvailable = true;
                    }
                    if (!AiCore.HasUsableSmallArmsAmmo(u))
                    {
                        dryAmmoMembers++;
                    }

                    SoldierAI uAi = u.aiController;
                    bool hasUAi = AiCore.IsUnityAlive(uAi);
                    Spottable vt = null;
                    Vector3 tPos = AiCore.VecZero;
                    bool uOnVeh = u.IsOnVehicle();
                    if (hasUAi)
                    {
                        Spottable rawVt = uAi.visibleTarget;
                        if (!ReferenceEquals(rawVt, null) &&
                            rawVt.Pointer != IntPtr.Zero &&
                            (uOnVeh || !rawVt.IsAirVehicle()) &&
                            AiCore.TryGetSpottableCenter(rawVt, out tPos))
                        {
                            vt = rawVt;
                        }
                    }
                    if (ReferenceEquals(vt, null) && uOnVeh)
                    {
                        // Seated vehicle crew disable SoldierAI and aim via TurretAI.CurrentVisibleTarget
                        Vehicle curVeh = u.GetCurrentVehicle();
                        Turret mt = AiCore.IsUnityAlive(curVeh) ? curVeh.GetMainTurret(false) : null;
                        Spottable turretVt = (AiCore.IsUnityAlive(mt) && AiCore.IsUnityAlive(mt.autoPilot)) ? mt.autoPilot.CurrentVisibleTarget : null;
                        if (!ReferenceEquals(turretVt, null) && turretVt.Pointer != IntPtr.Zero && AiCore.TryGetSpottableCenter(turretVt, out tPos))
                        {
                            vt = turretVt;
                        }
                    }

                    if (!ReferenceEquals(vt, null))
                    {
                        float dist = AiCore.VecDist(in sqCenter, in tPos);
                        bool isArmor = !ReferenceEquals(vt.TryCast<VehicleTank>(), null);
                        float score = 200f - dist + (isArmor ? 35f : 0f);
                        if (score > bestThreatScore)
                        {
                            bestThreatScore = score;
                            board.HasActiveThreat = true;
                            board.ThreatIsArmor = isArmor;
                            board.PrimaryTarget = vt;
                            board.ThreatPosition = tPos;
                        }
                    }
                    else if (hasUH &&
                             uH.Vision.LastKnownTarget.LastSeenTime > 0f &&
                             now - uH.Vision.LastKnownTarget.LastSeenTime <= 6.5f)
                    {
                        LastKnownTargetInfo lk = uH.Vision.LastKnownTarget;
                        bool hasLkTarget = !ReferenceEquals(lk.Target, null) && lk.Target.Pointer != IntPtr.Zero;
                        bool lkIsAir = hasLkTarget && !uOnVeh && lk.Target.IsAirVehicle();
                        if (!lkIsAir)
                        {
                            float dist = AiCore.VecDist(in sqCenter, in lk.LastSeenPos);
                            float score = 120f - dist;
                            if (score > bestThreatScore)
                            {
                                bestThreatScore = score;
                                board.HasActiveThreat = true;
                                board.ThreatIsArmor = false;
                                board.PrimaryTarget = (hasLkTarget && AiCore.IsValidAliveSpottable(lk.Target)) ? lk.Target : null;
                                board.ThreatPosition = lk.LastSeenPos;
                            }
                        }
                    }

                    // If a Machine Gunner in the squad is actively firing at a visible enemy, mark threat as pinned
                    if (hasUAi && uAi.HasEnemyAndCanFireAtHim && (u.hasMg || u.IsGunner() || u.UsingBipod()))
                    {
                        board.Suppressor0Ptr = uPtr;
                        if (board.SuppressHoldUntil < now + 1.5f)
                            board.SuppressHoldUntil = now + 1.5f;
                    }
                }
            }

            if (!board.ThreatIsArmor && !string.IsNullOrEmpty(leaderFac))
            {
                RefreshCombinedArmsIntelIfNeeded();
                int gvCount = _activeGroundVehicles.Count;
                float bestArmorSq = 65.0f * 65.0f;
                int bestGvIdx = -1;
                for (int gi = 0; gi < gvCount; gi++)
                {
                    ActiveGroundVehicleInfo gv = _activeGroundVehicles[gi];
                    if (!gv.IsCombatArmored ||
                        gv.VehPtr == IntPtr.Zero ||
                        !AiCore.IsUnityAlive(gv.Veh) ||
                        AiCore.AreSameSideFactions(leaderFac, gv.Faction))
                    {
                        continue;
                    }

                    float dSq = AiCore.VecDistSq(in gv.Position, in sqCenter);
                    if (dSq > bestArmorSq)
                        continue;

                    bool memberSpotted = false;
                    if (units != null)
                    {
                        int uc = units.Count;
                        for (int ui = 0; ui < uc; ui++)
                        {
                            Soldier su = units[ui];
                            if (AiCore.IsUnityAlive(su) &&
                                AiCore.TryGetSoldierHandles(su.Pointer, out AiCore.SoldierFastHandles suH) &&
                                suH != null &&
                                suH.Combat.LastSeenEnemyArmorPtr == gv.VehPtr &&
                                now < suH.Combat.LastSeenEnemyArmorUntil)
                            {
                                memberSpotted = true;
                                break;
                            }
                        }
                    }

                    if (memberSpotted || dSq <= 42.0f * 42.0f || IsTankThreateningPosition(gv.Veh, sqCenter, 65.0f))
                    {
                        bestArmorSq = dSq;
                        bestGvIdx = gi;
                    }
                }

                if (bestGvIdx >= 0)
                {
                    ActiveGroundVehicleInfo armorInfo = _activeGroundVehicles[bestGvIdx];
                    board.HasActiveThreat = true;
                    board.ThreatIsArmor = true;
                    if (AiCore.IsValidAliveSpottable(armorInfo.Spottable))
                        board.PrimaryTarget = armorInfo.Spottable;
                    board.ThreatPosition = armorInfo.Position;
                }
            }

            board.SquadOutOfAmmo = board.AliveMemberCount > 0 && dryAmmoMembers * 2 >= board.AliveMemberCount;

            // Single flat-array pass over AiCore.WorldSquads/WorldSoldiers (0.60s per squad) to compute:
            //  1) Local 42m force ratio (NearbyFriendlyCount42m vs NearbyEnemyCount42m) for Tactical Retreat decisions
            //  2) Active capture-zone headcount (FriendlyUnitsInsideObjective vs EnemyUnitsInsideObjective) so squads
            //     know whether they actually have capture majority inside the circle!
            if (!string.IsNullOrEmpty(leaderFac))
            {
                AiCore.EnsureWorldSnapshot();
                var wSquads = AiCore.WorldSquads;
                var wSoldiers = AiCore.WorldSoldiers;
                int wSqCount = AiCore.WorldSquadCount;

                Vector3 objCenter = board.ObjectivePosition;
                bool countObjCircle = board.HasActiveObjectiveTask &&
                                      hasCurTask &&
                                      AiCore.VecDistSq(in sqCenter, in objCenter) <= 130.0f * 130.0f;
                float objRad = countObjCircle ? AiCore.Max(10.0f, curTask.GetTaskAreaRadius()) : 0f;
                float objRadSq = objRad * objRad;
                const float localR42Sq = 42.0f * 42.0f;
                const float coarseSqRadius = 90.0f * 90.0f;

                float myObjDistSq = board.HasActiveObjectiveTask ? AiCore.VecDistSq(in sqCenter, in objCenter) : float.MaxValue;
                for (int s = 0; s < wSqCount; s++)
                {
                    ref AiCore.SquadSnapshot sSnap = ref wSquads[s];
                    if (sSnap.UnitCount == 0 || sSnap.RefOnPlane || string.IsNullOrEmpty(sSnap.Faction))
                        continue;

                    bool sameSide = AiCore.AreSameSideFactions(leaderFac, sSnap.Faction);
                    if (board.HasActiveObjectiveTask && sameSide && sSnap.Ptr != sqPtr)
                    {
                        float otherObjDistSq = AiCore.VecDistSq(in sSnap.RefPos, in objCenter);
                        if (otherObjDistSq <= 95.0f * 95.0f && otherObjDistSq < myObjDistSq * 0.72f)
                        {
                            board.CloserFriendlyUnitsToObjective += sSnap.UnitCount;
                        }
                    }

                    bool nearSquad = AiCore.VecDistSq(in sSnap.RefPos, in sqCenter) <= coarseSqRadius;
                    bool nearObj = countObjCircle && AiCore.VecDistSq(in sSnap.RefPos, in objCenter) <= (objRad + 55.0f) * (objRad + 55.0f);
                    if (!nearSquad && !nearObj)
                        continue;

                    int end = sSnap.UnitStartIndex + sSnap.UnitCount;
                    const float localR25Sq = 25.0f * 25.0f;
                    for (int u = sSnap.UnitStartIndex; u < end; u++)
                    {
                        Vector3 uPos = wSoldiers[u].Pos;
                        if (nearSquad)
                        {
                            float dxL = uPos.x - sqCenter.x;
                            float dyL = uPos.y - sqCenter.y;
                            float dzL = uPos.z - sqCenter.z;
                            float horizSq = dxL * dxL + dzL * dzL;
                            if (horizSq <= localR42Sq && AiCore.Abs(dyL) <= 14.0f)
                            {
                                if (sameSide)
                                {
                                    board.NearbyFriendlyCount42m++;
                                    if (horizSq <= localR25Sq)
                                        board.NearbyFriendlyCount25m++;
                                }
                                else
                                {
                                    board.NearbyEnemyCount42m++;
                                }
                            }
                        }

                        if (nearObj)
                        {
                            float dxO = uPos.x - objCenter.x;
                            float dyO = uPos.y - objCenter.y;
                            float dzO = uPos.z - objCenter.z;
                            if (dxO * dxO + dzO * dzO <= objRadSq && AiCore.Abs(dyO) <= 16.0f)
                            {
                                if (sameSide) board.FriendlyUnitsInsideObjective++;
                                else board.EnemyUnitsInsideObjective++;
                            }
                        }
                    }
                }
            }

            if (hasPrevCapSample && board.HasActiveObjectiveTask)
            {
                bool tickingAgainst = board.IsDefendingObjective
                    ? (capDelta > 0.003f || (board.ObjectiveCaptureProgress >= 0.08f && capDelta >= -0.002f))
                    : (capDelta < -0.003f || (board.FriendlyUnitsInsideObjective > 0 && board.ObjectiveCaptureProgress < 0.96f && capDelta <= 0.002f));
                if (tickingAgainst)
                    board.ObjectiveTickingAgainstUntil = now + 8.0f;
            }

            // Vanilla Soldier.Surrender() detaches the soldier from sq.units (joinedSquad = null), so scan
            // AiCore.WorldSoldiers (O(N) flat struct array) for any surrendered friendly comrade within LiberateSearchRadius!
            if (!AiCore.IsUnityAlive(board.SurrenderedComrade) &&
                VisionConfig.EnableComradeLiberation.Value &&
                !string.IsNullOrEmpty(leaderFac))
            {
                AiCore.EnsureWorldSnapshot();
                int solCount = AiCore.WorldSoldierCount;
                var soldiers = AiCore.WorldSoldiers;
                float maxLibR = AiCore.Max(28.0f, VisionConfig.LiberateSearchRadius.Value + 12.0f);
                float bestSurrDistSq = maxLibR * maxLibR;

                for (int i = 0; i < solCount; i++)
                {
                    ref AiCore.SoldierSnapshot sSnap = ref soldiers[i];
                    if (!sSnap.HasSurrendered ||
                        !AiCore.AreSameSideFactions(leaderFac, sSnap.Faction) ||
                        sSnap.Ptr == IntPtr.Zero ||
                        (sSnap.Handles != null && sSnap.Handles.Goap.FootStuck.SurrenderedFromTrap))
                    {
                        continue;
                    }

                    float dx = sSnap.Pos.x - sqCenter.x;
                    float dz = sSnap.Pos.z - sqCenter.z;
                    float horizDist = AiCore.Sqrt(dx * dx + dz * dz);
                    if (AiCore.Abs(sSnap.Pos.y - sqCenter.y) > 2.6f + horizDist * 0.55f)
                        continue;

                    float dSq = AiCore.VecDistSq(in sSnap.Pos, in sqCenter);
                    if (dSq < bestSurrDistSq && !HasArmedEnemyNearPosition(sSnap.Pos, leaderFac, 10.0f))
                    {
                        bestSurrDistSq = dSq;
                        board.SurrenderedComrade = sSnap.Ref;
                    }
                }
            }

            if (board.HasActiveThreat)
            {
                board.LastKnownThreatPos = board.ThreatPosition;
                board.LastKnownThreatTime = now;
                Vector3 toThreat = AiCore.VecSub(in board.ThreatPosition, in sqCenter);
                toThreat.y = 0f;
                board.ThreatDirection = AiCore.VecSqrMag(in toThreat) > 0.01f ? AiCore.VecNorm(in toThreat) : ldrFwd;

                if (!leader.IsOnVehicle() &&
                    (now >= board.NextFlankCoverScanTime ||
                     (now >= board.FlankUntil && !AiCore.IsUnityAlive(board.FlankLeftCover) && !AiCore.IsUnityAlive(board.FlankRightCover))))
                {
                    int curFrame = AiCore.FastFrameCount;
                    // Cap flank octree scans to at most 1 per frame globally (and never on a SquadLeaderRoutine/snapshot frame)
                    if (AiCore.IsHeavyWorkFrame() || _lastFlankCoverOctreeFrame == curFrame)
                    {
                        board.NextFlankCoverScanTime = now + 0.25f;
                    }
                    else
                    {
                        _lastFlankCoverOctreeFrame = curFrame;
                        board.NextFlankCoverScanTime = now + 4.5f;
                        CombatCover prevLeft = (now < board.FlankUntil && board.FlankerLeftPtr != IntPtr.Zero) ? board.FlankLeftCover : null;
                        CombatCover prevRight = (now < board.FlankUntil && board.FlankerRightPtr != IntPtr.Zero) ? board.FlankRightCover : null;
                        FindSquadFlankCovers(sqCenter, board.ThreatPosition, board.ThreatDirection, leaderFac, out CombatCover newLeft, out CombatCover newRight, sqPtr);
                        board.FlankLeftCover = AiCore.IsUnityAlive(prevLeft) ? prevLeft : newLeft;
                        board.FlankRightCover = AiCore.IsUnityAlive(prevRight) ? prevRight : newRight;
                    }
                }
            }
            else
            {
                board.ThreatDirection = GetEffectiveThreatDirection(leader, sq, sqCenter, ldrFwd);
                board.FlankLeftCover = null;
                board.FlankRightCover = null;
            }

            if (now >= board.SuppressHoldUntil)
            {
                board.Suppressor0Ptr = IntPtr.Zero;
                board.Suppressor1Ptr = IntPtr.Zero;
            }
            if (now >= board.FlankUntil)
            {
                board.FlankerLeftPtr = IntPtr.Zero;
                board.FlankerRightPtr = IntPtr.Zero;
            }
            if (now >= board.BreachUntil)
            {
                board.BreacherPtr = IntPtr.Zero;
            }
            if (now >= board.DragClaimUntil)
            {
                board.DragRescuerPtr = IntPtr.Zero;
                board.DragPatientPtr = IntPtr.Zero;
            }

            TryUpdateSquadBuildingStrongpoint(sq, ref board, board.SquadCenter, leaderFac, now);

            _squadBlackboards[sqPtr] = board;
            return board;
            }
            finally
            {
                HitchProfiler.End(HitchBucket.GoapSquadBoard, profBoardStart);
            }
        }

        private static bool HasArmedEnemyNearPosition(Vector3 pos, string myFaction, float radius)
        {
            if (string.IsNullOrEmpty(myFaction) || radius <= 0f)
                return false;

            AiCore.EnsureWorldSnapshot();
            int sqCount = AiCore.WorldSquadCount;
            var squads = AiCore.WorldSquads;
            var soldiers = AiCore.WorldSoldiers;
            float rSq = radius * radius;
            float coarseSq = (radius + 45.0f) * (radius + 45.0f);

            for (int s = 0; s < sqCount; s++)
            {
                ref AiCore.SquadSnapshot sqSnap = ref squads[s];
                if (sqSnap.UnitCount == 0 || sqSnap.RefOnPlane || !AiCore.AreEnemyFactions(myFaction, sqSnap.Faction))
                    continue;

                if ((sqSnap.RefPos - pos).sqrMagnitude > coarseSq)
                    continue;

                int end = sqSnap.UnitStartIndex + sqSnap.UnitCount;
                for (int i = sqSnap.UnitStartIndex; i < end; i++)
                {
                    ref AiCore.SoldierSnapshot uSnap = ref soldiers[i];
                    if (uSnap.HasSurrendered || uSnap.IsInjured)
                        continue;

                    Vector3 d = uSnap.Pos - pos;
                    if (d.x * d.x + d.z * d.z <= rSq && Mathf.Abs(d.y) <= 4.5f)
                        return true;
                }
            }
            return false;
        }

        private static int _lastFlankCoverOctreeFrame = -1;

        private static void FindSquadFlankCovers(
            Vector3 squadCenter,
            Vector3 threatPos,
            Vector3 threatDir,
            string faction,
            out CombatCover leftFlankCover,
            out CombatCover rightFlankCover,
            IntPtr sqPtr = default)
        {
            long profFlankStart = HitchProfiler.Begin();
            try
            {
            leftFlankCover = null;
            rightFlankCover = null;

            var octree = CoverManager.staticCovers;
            if (octree == null)
                return;

            Vector3 midPoint = Vector3.Lerp(squadCenter, threatPos, 0.45f);
            var nearby = AiCore.GetNearbyCoversNonAlloc(octree, midPoint, 22.0f);
            if (nearby == null || nearby.Count == 0)
                return;

            Vector3 rightPerp = new Vector3(threatDir.z, 0f, -threatDir.x);
            float bestLeftScore = -999f;
            float bestRightScore = -999f;

            AiCore.EnsureWorldSnapshot();
            float nowFlank = AiCore.FastTime;
            int count = nearby.Count;
            int flStride = AiCore.GetCoverScanParams(count, 40, sqPtr, out int flStart);
            IntPtr coverCls = AiCore.CombatCoverClassPtr;
            int uncachedFlankShieldProbes = 0;

            for (int i = flStart; i < count; i += flStride)
            {
                AiDestination dest = nearby[i];
                if (dest == null || dest.Pointer == IntPtr.Zero)
                    continue;

                IntPtr destPtr = dest.Pointer;
                if (TryGetCachedStaticCoverMeta(destPtr, out StaticCoverMeta preFlank))
                {
                    if (Mathf.Abs(preFlank.Pos.y - squadCenter.y) > 3.2f)
                        continue;
                    Vector3 preToThreat = threatPos - preFlank.Pos;
                    preToThreat.y = 0f;
                    float preDist = preToThreat.magnitude;
                    if (preDist < 6.5f || preDist > 45.0f)
                        continue;
                    float preAng = Vector3.Angle(threatDir, preToThreat / preDist);
                    if (preAng < 18f || preAng > 75f)
                        continue;
                }
                else if (!AiCore.IsNativePtrAssignableTo(destPtr, coverCls))
                {
                    continue;
                }

                CombatCover cc = dest.TryCast<CombatCover>();
                if (!AiCore.IsCombatCoverIntact(cc))
                    continue;

                StaticCoverMeta flankMeta = GetOrCacheStaticCoverMeta(cc, destPtr);
                Vector3 covPos = flankMeta.Pos;
                if (Mathf.Abs(covPos.y - squadCenter.y) > 3.2f)
                    continue;

                Vector3 toThreatFromCov = threatPos - covPos;
                toThreatFromCov.y = 0f;
                float distToThreat = toThreatFromCov.magnitude;
                if (distToThreat < 6.5f || distToThreat > 45.0f)
                    continue;

                Vector3 covToThreatDir = toThreatFromCov / distToThreat;
                float angleOffAxis = Vector3.Angle(threatDir, covToThreatDir);
                if (angleOffAxis < 18f || angleOffAxis > 75f)
                    continue;

                if (!cc.IsCoverAvailable(covToThreatDir, faction))
                    continue;

                AiCore.EvaluateCoverSpotCrowding(
                    destPtr,
                    covPos,
                    faction,
                    IntPtr.Zero,
                    nowFlank,
                    checkLiveSoldiers: true,
                    out bool exactResv,
                    out bool hardOverlap,
                    out float nearestFriendlySq);
                if (exactResv || hardOverlap)
                {
                    if (exactResv)
                        AiCore.CoverReservationsBlockedCount++;
                    continue;
                }

                bool flankSheltered;
                if (TryGetCachedCoverExposure(destPtr, covToThreatDir, nowFlank, out bool flankExposed, out bool cachedFrontSheltered))
                {
                    if (VisionConfig.EnableSmartWallSideCover.Value && flankExposed)
                        continue;
                    flankSheltered = cachedFrontSheltered;
                }
                else
                {
                    if (VisionConfig.EnableSmartWallSideCover.Value)
                    {
                        if (uncachedFlankShieldProbes < 6)
                        {
                            uncachedFlankShieldProbes++;
                            if (IsPositionOnExposedSideOfWall(covPos, covToThreatDir, null, out _, out bool fbShield))
                                continue;
                            flankSheltered = fbShield;
                        }
                        else
                        {
                            flankSheltered = false;
                        }
                    }
                    else
                    {
                        flankSheltered = uncachedFlankShieldProbes < 6 &&
                                         IsPositionShelteredByFrontCover(covPos, covToThreatDir, null);
                        if (flankSheltered || uncachedFlankShieldProbes < 6)
                            uncachedFlankShieldProbes++;
                    }
                }

                CoverAndStancePolicy.ComputeCoverCrowdingPenalty(false, nearestFriendlySq, out float flankCrowdMult, out _);
                float crowdPen = flankCrowdMult > 1.0f ? 12.0f : 0f;
                float leewardBonus = flankSheltered ? 8.0f : 0f;
                float side = Vector3.Dot(covPos - squadCenter, rightPerp);
                float score = angleOffAxis * 0.5f - Mathf.Abs(distToThreat - 18f) * 0.4f + leewardBonus - crowdPen;
                if (side < -2.5f && score > bestLeftScore)
                {
                    bestLeftScore = score;
                    leftFlankCover = cc;
                }
                else if (side > 2.5f && score > bestRightScore)
                {
                    bestRightScore = score;
                    rightFlankCover = cc;
                }
            }
            }
            finally
            {
                HitchProfiler.End(HitchBucket.GoapFlankCovers, profFlankStart);
            }
        }

        internal static bool IsSquadActivelyRetreating(IntPtr sqPtr, float now)
        {
            return sqPtr != IntPtr.Zero &&
                   _squadBlackboards.TryGetValue(sqPtr, out SquadBlackboard b) &&
                   (b.NetDirective == SquadNetDirective.Regroup_SectorWithdrawal || now < b.AiSquadRetreatUntil);
        }

        private static bool AreMajorityOfSquadFollowersNearLeader(Squad sq, Soldier leader, Vector3 leaderPos, float maxDist)
        {
            if (sq == null || sq.units == null)
                return true;

            int aliveFootFollowers = 0;
            int closeFollowers = 0;
            float maxDistSq = maxDist * maxDist;
            IntPtr leaderPtr = leader != null ? leader.Pointer : IntPtr.Zero;
            int count = sq.units.Count;
            for (int i = 0; i < count; i++)
            {
                Soldier u = sq.units[i];
                if (u == null || u.Pointer == IntPtr.Zero || u.Pointer == leaderPtr || u.IsDead || u.HasSurrended() || u.IsOnVehicle() || u.transform == null)
                    continue;

                aliveFootFollowers++;
                if ((u.transform.position - leaderPos).sqrMagnitude <= maxDistSq)
                    closeFollowers++;
            }

            return aliveFootFollowers == 0 || (closeFollowers * 2 >= aliveFootFollowers);
        }

        internal static bool TrySelectSafeFlankDirection(
            Vector3 leaderPos,
            Vector3 axisDir,
            Vector3 perpRight,
            Vector3 targetPos,
            float fwdBias,
            float latBias,
            int preferredSideSign,
            out Vector3 safeFlankDir,
            out int chosenSideSign)
        {
            safeFlankDir = AiCore.VecZero;
            chosenSideSign = preferredSideSign >= 0 ? 1 : -1;

            float flatDx = targetPos.x - leaderPos.x;
            float flatDz = targetPos.z - leaderPos.z;
            float flatDistLeaderToTarget = AiCore.Sqrt(flatDx * flatDx + flatDz * flatDz);
            float dist3d = Vector3.Distance(leaderPos, targetPos);
            int envMask = AiCore.GetSolidEnvironmentMask();
            int initSign = chosenSideSign;

            for (int attempt = 0; attempt < 2; attempt++)
            {
                int side = attempt == 0 ? initSign : -initSign;
                Vector3 rawCand = new Vector3(
                    axisDir.x * fwdBias + perpRight.x * (side * latBias),
                    0f,
                    axisDir.z * fwdBias + perpRight.z * (side * latBias));
                if (AiCore.VecSqrMag(in rawCand) < 0.001f)
                    continue;

                Vector3 candDir = AiCore.VecNorm(in rawCand);
                Vector3 wpRaw = AiCore.VecAddScaled(in leaderPos, in candDir, dist3d * 0.7f);
                if (DoesStraightLineCrossDeepWater(leaderPos, wpRaw))
                    continue;

                float terrY = ResourcesManager.GetTerrainAltitude(wpRaw, leaderPos.y);
                float rayTopY = AiCore.Max(leaderPos.y, terrY) + 12.0f;
                bool hasHit = Physics.Raycast(
                    new Vector3(wpRaw.x, rayTopY, wpRaw.z),
                    AiCore.VecDown,
                    out RaycastHit wpHit,
                    40.0f,
                    envMask,
                    QueryTriggerInteraction.Ignore);
                float wpY = hasHit ? wpHit.m_Point.y : terrY;
                bool wpUnder = AiCore.IsPositionUnderground(new Vector3(wpRaw.x, wpY, wpRaw.z), 0.5f);
                float wpDx = targetPos.x - wpRaw.x;
                float wpDz = targetPos.z - wpRaw.z;
                float flatDistWpToTarget = AiCore.Sqrt(wpDx * wpDx + wpDz * wpDz);

                if (CommandAndHqPolicy.ShouldRejectHillsideWideFlankWaypoint(
                        leaderPos.y,
                        targetPos.y,
                        flatDistLeaderToTarget,
                        wpY,
                        flatDistWpToTarget,
                        wpUnder))
                {
                    continue;
                }

                safeFlankDir = candDir;
                chosenSideSign = side;
                return true;
            }

            return false;
        }

        private static readonly float[] _contourLatWeights = { 1.0f, -1.0f, 0.90f, -0.90f, 0.90f, -0.90f };
        private static readonly float[] _contourFwdWeights = { 0.0f, 0.0f, 0.44f, 0.44f, -0.44f, -0.44f };
        private static readonly float[] _contourDistances = { 38.0f, 48.0f, 28.0f, 20.0f };

        private static bool TryFindSquadHillsideContourPoint(
            Vector3 leaderPos,
            Vector3 objPos,
            IntPtr sqPtr,
            int stallCount,
            out Vector3 detourPos)
        {
            detourPos = AiCore.VecZero;
            Vector3 toObj = new Vector3(objPos.x - leaderPos.x, 0f, objPos.z - leaderPos.z);
            float sqMag = AiCore.VecSqrMag(in toObj);
            if (sqMag < 16.0f)
                return false;

            Vector3 fwd = AiCore.VecScale(in toObj, 1f / AiCore.Sqrt(sqMag));
            Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);
            int primarySign = ((AiCore.GetDeterministicHash(sqPtr, stallCount) & 1) == 0) ? 1 : -1;
            int moveMask = AiCore.GetMovementObstacleMask();
            bool hasWater = AiCore.TryGetActiveWaterLevel(out float waterLevel);
            Vector3 rayOrigin = new Vector3(leaderPos.x, leaderPos.y + 1.1f, leaderPos.z);
            bool foundAny = false;
            float bestScore = float.MinValue;
            Vector3 bestDetour = AiCore.VecZero;

            for (int i = 0; i < _contourLatWeights.Length; i++)
            {
                float rw = _contourLatWeights[i] * primarySign;
                float fw = _contourFwdWeights[i];
                Vector3 rawDir = new Vector3(right.x * rw + fwd.x * fw, 0f, right.z * rw + fwd.z * fw);
                Vector3 dir = AiCore.VecNorm(in rawDir);
                if (Physics.Raycast(rayOrigin, dir, 12.0f, moveMask, QueryTriggerInteraction.Ignore))
                    continue;

                for (int dIdx = 0; dIdx < _contourDistances.Length; dIdx++)
                {
                    float dist = _contourDistances[dIdx];
                    Vector3 cand = AiCore.VecAddScaled(in leaderPos, in dir, dist);
                    float detourLift = dist * 1.15f;
                    if (!AiCore.TrySnapWalkableGroundProbe(leaderPos, cand, detourLift, detourLift * 2.0f, 0.58f, 2.4f, hasWater, waterLevel, out Vector3 snappedDetour, 3.0f))
                        continue;

                    if (AiCore.IsPositionUnderground(snappedDetour, 0.5f) || !AiCore.IsWalkableHillsideClimb(leaderPos, snappedDetour))
                        continue;

                    float dy = snappedDetour.y - leaderPos.y;
                    float objDx = objPos.x - snappedDetour.x;
                    float objDz = objPos.z - snappedDetour.z;
                    float distToObj = AiCore.Sqrt(objDx * objDx + objDz * objDz);
                    float elevBonus = dy >= 1.0f ? 2000.0f : (dy >= -1.5f ? 500.0f : 0.0f);
                    float score = elevBonus - distToObj * 2.0f;

                    if (!foundAny || score > bestScore)
                    {
                        foundAny = true;
                        bestScore = score;
                        bestDetour = snappedDetour;
                    }

                    if (dy >= 1.0f)
                    {
                        detourPos = snappedDetour;
                        return true;
                    }
                }
            }

            if (foundAny)
            {
                detourPos = bestDetour;
                return true;
            }
            return false;
        }

        private static Squad FindBestAvailableHammerSquad(
            List<Squad> connectedInfantrySquads,
            int excludeIndex,
            IntPtr anvilSqPtr,
            string faction,
            IntPtr anvilTaskPtr,
            Vector3 threatPos,
            float maxDist,
            float now)
        {
            Squad bestHammerSq = null;
            float bestHammerDistSq = maxDist * maxDist;
            int count = connectedInfantrySquads.Count;

            for (int j = 0; j < count; j++)
            {
                if (j == excludeIndex)
                    continue;

                Squad candSq = connectedInfantrySquads[j];
                if (candSq == null || candSq.Pointer == IntPtr.Zero || candSq.Pointer == anvilSqPtr || IsSquadActivelyRetreating(candSq.Pointer, now))
                    continue;
                if (AiCore.HasAnyHumanPlayerInSquad(candSq) || _garrisonAssignedObjectiveBySquad.ContainsKey(candSq.Pointer))
                    continue;

                Soldier candLeader = candSq.Leader;
                if (candLeader == null || !candLeader.IsAlive || !AiCore.AreSameSideFactions(faction, candLeader.faction) || candLeader.transform == null)
                    continue;

                if (!AiCore.IsLocallyOwnedBot(candLeader))
                    continue;

                if (candLeader.Params != null && (!candLeader.Params.canGiveOrders || !candLeader.Params.canMove))
                    continue;

                if (_squadBlackboards.TryGetValue(candSq.Pointer, out SquadBlackboard candBoard))
                {
                    if (candBoard.IsDefendingObjective)
                        continue;
                    if (now < candBoard.NextHammerOrderTime || now < candBoard.AiSquadRetreatUntil)
                        continue;
                    if (candBoard.AliveMemberCount <= 2 && (candBoard.HasActiveThreat || candLeader.GetSuppressionValue() >= 12.0f))
                        continue;
                }
                if (IsSquadActivelyDefendingHeldObjective(candSq, faction))
                    continue;

                float dToThreatSq = (candLeader.transform.position - threatPos).sqrMagnitude;
                if (dToThreatSq >= bestHammerDistSq || dToThreatSq <= 15f * 15f)
                    continue;

                // Never pull a squad away from an unrelated objective across the map to flank a distant skirmish
                if (candSq.currentTask != null && candSq.currentTask.Pointer != IntPtr.Zero)
                {
                    bool sameObjective = anvilTaskPtr != IntPtr.Zero && candSq.currentTask.Pointer == anvilTaskPtr;
                    if (!sameObjective && dToThreatSq > 60f * 60f)
                    {
                        float taskToThreatSq = (candSq.currentTask.GetTaskDestination() - threatPos).sqrMagnitude;
                        if (taskToThreatSq > 85f * 85f)
                            continue;
                    }
                }

                bestHammerDistSq = dToThreatSq;
                bestHammerSq = candSq;
            }

            return bestHammerSq;
        }

        private static void TryOfferPlayerHammerFlankOrder(
            string anvilFaction,
            IntPtr anvilSqPtr,
            IntPtr anvilTaskPtr,
            Vector3 anvilPos,
            Vector3 threatPos,
            Vector3 axisDir,
            Vector3 perpRight,
            float now)
        {
            // In Co-op Host mode, also send a non-intrusive advisory HQ radio chat message to any remote unmodded
            // Squad Leader within range (never touching their SyncSqOrder or mentioning modded-only [Radial] menus).
            if (AiCore.IsInMultiplayerRoom() && AiCore.IsMasterClient())
            {
                AiCore.EnsureWorldSnapshot();
                int sqCount = AiCore.WorldSquadCount;
                var squads = AiCore.WorldSquads;
                for (int i = 0; i < sqCount; i++)
                {
                    ref AiCore.SquadSnapshot snap = ref squads[i];
                    if (!snap.LeaderIsAlive || snap.Ptr == IntPtr.Zero || snap.Ptr == anvilSqPtr || snap.LeaderOnVehicle)
                        continue;
                    if (!AiCore.AreSameSideFactions(anvilFaction, snap.Faction))
                        continue;

                    Soldier remLeader = snap.Leader;
                    Squad remSq = snap.Ref;
                    if (remLeader == null || !AiCore.IsAnyHumanPlayerSoldier(remLeader) || remLeader.transform == null || remSq == null || !HasLiveRadioOrRelayLink(remSq))
                        continue;

                    SyncSoldier syn = remLeader.soldierSyncher;
                    if (syn == null || syn.OwnSyncher)
                        continue;

                    Photon.Realtime.Player remotePlayer = syn.Controller ?? syn.Owner;
                    if (remotePlayer == null || remotePlayer.IsLocal || AiCore.IsPhotonPlayerConfirmedModded(remotePlayer))
                        continue;

                    Vector3 remLeaderPos = remLeader.transform.position;
                    float rdx = threatPos.x - remLeaderPos.x;
                    float rdz = threatPos.z - remLeaderPos.z;
                    float rdSq = rdx * rdx + rdz * rdz;
                    if (rdSq < 18.0f * 18.0f || rdSq > 125.0f * 125.0f)
                        continue;

                    string remBearing = AiCore.FormatRelativeBearingAndDistance(remLeaderPos, threatPos);
                    AiCore.SendTargetedVanillaChatMessage(
                        remotePlayer,
                        $"HQ Radio ({AiCore.FormatSquadPhoneticCallsign(remSq)}): Enemy contact {remBearing} \u2014 flanking opportunity!",
                        minPlayerInterval: 35.0f);
                }
            }

            Soldier localPlayer = Soldier.CurrentControlledSoldierOrNull();
            if (localPlayer == null || !localPlayer.IsAlive || localPlayer.IsOnVehicle() || localPlayer.transform == null)
                return;

            if (!AiCore.AreSameSideFactions(anvilFaction, localPlayer.faction))
                return;

            Squad playerSq = localPlayer.joinedSquad;
            if (playerSq == null || playerSq.Pointer == IntPtr.Zero || playerSq.Pointer == anvilSqPtr)
                return;

            if (playerSq.Leader == null || playerSq.Leader.Pointer != localPlayer.Pointer)
                return;

            if (now < _nextPlayerHqOrderAllowedTime || now < _lastPlayerHqOrderAcceptedUntil)
                return;

            if (!HasLiveRadioOrRelayLink(playerSq) ||
                IsSquadActivelyRetreating(playerSq.Pointer, now) ||
                IsFlankBalkedByPlayer(threatPos, now))
            {
                return;
            }

            if (TryGetActivePendingPlayerHqOrder(out PlayerPendingHqOrderState existing))
            {
                if (existing.Kind != PendingHqOrderKind.TacticalFlank ||
                    (existing.WorldPos - threatPos).sqrMagnitude > 22.0f * 22.0f)
                {
                    return;
                }
            }

            Vector3 playerPos = localPlayer.transform.position;
            float dx = threatPos.x - playerPos.x;
            float dz = threatPos.z - playerPos.z;
            float dSq = dx * dx + dz * dz;
            if (dSq < 18.0f * 18.0f || dSq > 125.0f * 125.0f)
                return;

            if (playerSq.currentTask != null &&
                playerSq.currentTask.Pointer != IntPtr.Zero &&
                playerSq.currentTask.Pointer != anvilTaskPtr &&
                dSq > 75.0f * 75.0f)
            {
                return;
            }

            float side = Vector3.Dot(playerPos - anvilPos, perpRight) >= 0f ? 1f : -1f;
            Vector3 flankDir = (axisDir * 0.68f + perpRight * (side * 0.73f)).normalized;
            string bearing = AiCore.FormatRelativeBearingAndDistance(playerPos, threatPos);

            PostPendingPlayerHqOrder(
                playerSq,
                PendingHqOrderKind.TacticalFlank,
                targetObj: null,
                targetTask: null,
                worldPos: threatPos,
                flankDir: flankDir,
                isAttackObjective: true,
                shortActionLabel: $"Flank ({bearing})",
                toastLabel: $"Flank Contact ({bearing})",
                mapBadgeText: "[HQ]",
                durationSeconds: 35.0f);
        }

        internal static void RecordPersistentFlankCorridor(
            ref SquadBlackboard b,
            IntPtr taskPtr,
            sbyte sideSign,
            Vector3 leaderPos,
            Vector3 targetPos,
            Vector3 perpRight,
            float now)
        {
            b.HasPersistentFlankCorridor = true;
            b.FlankCorridorSideSign = sideSign >= 0 ? (sbyte)1 : (sbyte)-1;
            b.FlankCorridorTaskPtr = taskPtr;
            b.FlankCorridorTargetPos = targetPos;
            b.FlankCorridorAnchor = Vector3.Lerp(leaderPos, targetPos, 0.5f) + perpRight * (b.FlankCorridorSideSign * 30.0f);
            b.FlankCorridorExpireTime = now + 45.0f;
            b.FlankCorridorInterruptedByContact = false;
            b.FlankCorridorLastContactTime = 0f;
        }

        private struct SquadLeaderOrderContext
        {
            public Squad Sq;
            public Soldier Leader;
            public AiCore.SoldierFastHandles LeaderHandles;
            public IntPtr SqPtr;
            public string LeaderFac;
            public Vector3 LeaderPos;
            public Vector3 LeaderFwd;
            public Vector3 LeaderRight;
            public float LeaderSupp;
            public float DistToThreat;
            public float DistToObj;
            public bool SyncOnline;
            public SquadTask SqCurTask;
            public bool HasSqCurTask;
            public float Now;
        }

        internal static void ExecuteEmergentSquadLeaderOrders(
            Squad sq,
            Soldier leader,
            ref SquadBlackboard board,
            EmergentEngine.Tier2SquadDirective t2Directive,
            EmergentEngine.Tier3NetLever activeT3Lever,
            float now,
            ref bool issuedSquadCoverOrderThisTick)
        {
            if (ReferenceEquals(sq, null) || sq.Pointer == IntPtr.Zero || !AiCore.IsUnityAlive(leader) || !leader.IsAlive)
                return;

            if (AiCore.HasAnyHumanPlayerInSquad(sq) || !AiCore.IsLocallyOwnedBot(leader))
                return;

            AiCore.SoldierFastHandles ldrH = AiCore.GetOrCreateSoldierHandles(leader);
            Transform ldrTr = (ldrH != null && AiCore.IsUnityAlive(ldrH.Tr)) ? ldrH.Tr : leader.transform;
            if (!AiCore.IsUnityAlive(ldrTr))
                return;

            CheckAndAbortSuicidalAiCharge(sq, leader, ref board, now);

            ldrTr.GetPositionAndRotation(out Vector3 leaderPos, out Quaternion ldrRot);
            SquadTask sqCurTask = sq.currentTask;
            var ctx = new SquadLeaderOrderContext
            {
                Sq = sq,
                Leader = leader,
                LeaderHandles = ldrH,
                SqPtr = sq.Pointer,
                LeaderFac = AiCore.GetCachedFaction(leader),
                LeaderPos = leaderPos,
                LeaderFwd = AiCore.QuaternionForward(in ldrRot),
                LeaderRight = AiCore.QuaternionRight(in ldrRot),
                LeaderSupp = leader.GetSuppressionValue(),
                DistToThreat = board.HasActiveThreat ? AiCore.VecDist(in leaderPos, in board.ThreatPosition) : 9999f,
                DistToObj = board.HasActiveObjectiveTask ? AiCore.VecDist(in leaderPos, in board.ObjectivePosition) : 9999f,
                SyncOnline = Photon.Pun.PhotonNetwork.InRoom,
                SqCurTask = sqCurTask,
                HasSqCurTask = !ReferenceEquals(sqCurTask, null) && sqCurTask.Pointer != IntPtr.Zero,
                Now = now
            };

            // A. Auto-Release AI Covert Hold-Fire immediately when discovered, suppressed, or entering close assault range.
            //    Strictly scoped to board.IsAiCovertHoldFireActive so mission-scripted Lua holdFire orders are NEVER touched!
            if (board.IsAiCovertHoldFireActive)
            {
                if (!sq.HoldFire)
                {
                    board.IsAiCovertHoldFireActive = false;
                    board.AiCovertHoldFireExpireTime = 0f;
                }
                else
                {
                    bool expired = board.AiCovertHoldFireExpireTime <= 0f || now >= board.AiCovertHoldFireExpireTime;
                    bool isLowVis = AiCore.IsLowVisibilityForStealth();
                    bool shouldRelease = CommandAndHqPolicy.ShouldReleaseAiCovertHoldFire(
                        expired,
                        sq.IsEnemyAwareOfThisSquad,
                        ctx.LeaderSupp,
                        leader.isBleeding,
                        ctx.DistToThreat,
                        ctx.DistToObj,
                        AiCore.IsSquadActivelyChargingFast(sq, now),
                        board.IsDefendingObjective,
                        board.ObjectiveCaptureProgress,
                        isLowVis,
                        board.HasActiveThreat);

                    if (shouldRelease && (!ctx.SyncOnline || AiCore.TryConsumeBotRpcBudget(0.20f)))
                    {
                        board.IsAiCovertHoldFireActive = false;
                        board.AiCovertHoldFireExpireTime = 0f;
                        try
                        {
                            sq.SetHoldFireOrder(false, false, !expired, ctx.SyncOnline);
                        }
                        catch { }
                        var relUnits = sq.units;
                        int relCount = relUnits != null ? relUnits.Count : 0;
                        for (int ri = 0; ri < relCount; ri++)
                        {
                            Soldier ru = relUnits[ri];
                            if (ru != null && ru.IsAlive && AiCore.TryGetSoldierHandles(ru.Pointer, out var ruh))
                                ruh.Stance.StealthCrouchUntil = 0f;
                        }
                    }
                }
            }

            // B. Auto-Release AI Follow Column March as soon as the squad nears the frontline (<= 78m) or takes contact
            //    so vanilla SquadLeaderRoutine deploys the squad into tactical cover immediately.
            if (board.AiFollowColumnUntil > 0f)
            {
                if (sq.order != Order.follow)
                {
                    board.AiFollowColumnUntil = 0f;
                }
                else if (now >= board.AiFollowColumnUntil ||
                         board.HasActiveThreat ||
                         sq.IsEnemyAwareOfThisSquad ||
                         ctx.LeaderSupp >= 4.0f ||
                         leader.isBleeding ||
                         ctx.DistToObj <= 78.0f)
                {
                    board.AiFollowColumnUntil = 0f;
                    if (sq.timed_order_end > now)
                        sq.timed_order_end = 0f;
                    if (ctx.HasSqCurTask && (!ctx.SyncOnline || AiCore.TryConsumeBotRpcBudget(0.35f)))
                    {
                        try
                        {
                            sq.Leader_OrderAttackCurrentTask(leader);
                            issuedSquadCoverOrderThisTick = true;
                        }
                        catch { }
                    }
                }
            }

            // B2. Auto-Release AI Fighting Withdrawal once rally window completes or squad is out of immediate danger
            if (board.AiSquadRetreatUntil > 0f)
            {
                if (now >= board.AiSquadRetreatUntil || (!board.HasActiveThreat && ctx.LeaderSupp < 5.0f))
                {
                    board.AiSquadRetreatUntil = 0f;
                }
                else
                {
                    return;
                }
            }

            if (!ResolveSquadObjectiveAction(in ctx, ref board, ref issuedSquadCoverOrderThisTick))
                return;

            ApplySquadDirectiveAndStance(in ctx, ref board, t2Directive, activeT3Lever, ref issuedSquadCoverOrderThisTick);
        }

        private static bool ResolveSquadObjectiveAction(
            in SquadLeaderOrderContext ctx,
            ref SquadBlackboard board,
            ref bool issuedSquadCoverOrderThisTick)
        {
            Squad sq = ctx.Sq;
            Soldier leader = ctx.Leader;
            IntPtr sqPtr = ctx.SqPtr;
            string leaderFac = ctx.LeaderFac;
            Vector3 leaderPos = ctx.LeaderPos;
            Vector3 leaderFwd = ctx.LeaderFwd;
            Vector3 leaderRight = ctx.LeaderRight;
            float leaderSupp = ctx.LeaderSupp;
            float distToObj = ctx.DistToObj;
            bool syncOnline = ctx.SyncOnline;
            SquadTask sqCurTask = ctx.SqCurTask;
            bool hasSqCurTask = ctx.HasSqCurTask;
            float now = ctx.Now;

            // B2b. Workstream C (#2): Flank Route Persistence After Mid-Route Contact
            if (board.HasPersistentFlankCorridor)
            {
                IntPtr curTaskPtrFlank = hasSqCurTask ? sqCurTask.Pointer : IntPtr.Zero;
                bool isGarFlank = _garrisonAssignedObjectiveBySquad.ContainsKey(sqPtr);
                bool hasContactNow = board.HasActiveThreat || sq.IsEnemyAwareOfThisSquad || leaderSupp >= 12.0f;
                float distToFlankTgt = AiCore.VecDist(in leaderPos, in board.FlankCorridorTargetPos);
                FlankCorridorAction flankAct = EvaluateFlankCorridorPersistence(
                    board.HasPersistentFlankCorridor,
                    board.FlankCorridorTaskPtr,
                    curTaskPtrFlank,
                    now,
                    board.FlankCorridorExpireTime,
                    hasContactNow,
                    board.FlankCorridorInterruptedByContact,
                    board.FlankCorridorLastContactTime,
                    IsSquadActivelyRetreating(sqPtr, now),
                    isGarFlank,
                    board.ConsecutiveStallCount >= 2,
                    distToFlankTgt);

                if (flankAct == FlankCorridorAction.ClearCorridor)
                {
                    board.HasPersistentFlankCorridor = false;
                    board.FlankCorridorInterruptedByContact = false;
                }
                else if (flankAct == FlankCorridorAction.HoldInContactKeepCorridor)
                {
                    board.FlankCorridorInterruptedByContact = true;
                    board.FlankCorridorLastContactTime = now;
                    float nextExpire = board.FlankCorridorExpireTime + 1.5f;
                    board.FlankCorridorExpireTime = AiCore.Min(nextExpire, now + 35.0f);
                    board.NetDirective = SquadNetDirective.Hammer_WideFlankEnvelopment;
                    board.NetDirectiveTargetPos = board.FlankCorridorTargetPos;
                    board.NetDirectiveExpireTime = AiCore.Max(board.NetDirectiveExpireTime, now + 8.0f);
                }
                else if (flankAct == FlankCorridorAction.ResumeFlankCorridor && !issuedSquadCoverOrderThisTick)
                {
                    Vector3 toTgt = AiCore.VecSub(in board.FlankCorridorTargetPos, in leaderPos);
                    toTgt.y = 0f;
                    bool hasFlankAxis = AiCore.VecSqrMag(in toTgt) > 4.0f;
                    Vector3 resumeFlankDir = AiCore.VecZero;
                    bool resumeSafe = !DoesStraightLineCrossDeepWater(leaderPos, board.FlankCorridorAnchor);
                    if (resumeSafe && hasFlankAxis)
                    {
                        Vector3 fAxis = AiCore.VecNorm(in toTgt);
                        Vector3 fPerp = AiCore.Vec3(fAxis.z, 0f, -fAxis.x);
                        float fBias = GetFactionCommandProfile(leaderFac).FlankLateralBias;
                        float fFwd = AiCore.Sqrt(AiCore.Max(0.1f, 1f - fBias * fBias));
                        int expectedSide = board.FlankCorridorSideSign >= 0 ? 1 : -1;
                        resumeSafe = TrySelectSafeFlankDirection(
                            leaderPos,
                            fAxis,
                            fPerp,
                            board.FlankCorridorTargetPos,
                            fFwd,
                            fBias,
                            expectedSide,
                            out resumeFlankDir,
                            out int chosenResumeSide) &&
                            chosenResumeSide == expectedSide;
                    }

                    if (!resumeSafe)
                    {
                        board.HasPersistentFlankCorridor = false;
                        board.FlankCorridorInterruptedByContact = false;
                    }
                    else if (!syncOnline || AiCore.TryConsumeBotRpcBudget(0.45f))
                    {
                        if (hasFlankAxis)
                        {
                            try
                            {
                                sq.AttackFromSide(resumeFlankDir, board.FlankCorridorTargetPos, 20.0f);
                                issuedSquadCoverOrderThisTick = true;
                            }
                            catch { }
                        }
                        board.FlankCorridorInterruptedByContact = false;
                        board.NetDirective = SquadNetDirective.Hammer_WideFlankEnvelopment;
                        board.NetDirectiveTargetPos = board.FlankCorridorTargetPos;
                        board.NetDirectiveExpireTime = now + 24.0f;
                        if (VisionConfig.DebugLogging.Value)
                        {
                            AiCore.LogDebug("FlankPersist", $"{leaderFac} squad '{sq.squadName}' resumed persistent flank corridor after mid-route contact.", 4.0f);
                        }
                    }
                }
            }

            // B3. Friendly Artillery Barrage Hold & Post-Barrage Surge + Enemy Shelling Pocket Lateral Flank
            if (board.IsConnectedToRadioNet)
            {
                bool hitFriendlyBarrage = TryGetFriendlyBarrageHoldZone(leaderFac, leaderPos, now, out Vector3 fBarrageCenter, out float fSafeRadius);
                if (!hitFriendlyBarrage && board.HasActiveObjectiveTask && distToObj <= 85.0f)
                {
                    hitFriendlyBarrage = TryGetFriendlyBarrageHoldZone(leaderFac, board.ObjectivePosition, now, out fBarrageCenter, out fSafeRadius);
                }
                if (!hitFriendlyBarrage && !board.IsDefendingObjective)
                {
                    Vector3 advDest = board.HasActiveObjectiveTask ? board.ObjectivePosition : sq.moveOrderPosition;
                    if (AiCore.VecSqrMag(in advDest) > 0.1f)
                    {
                        for (int zIdx = 0; zIdx < _friendlyArtilleryZoneCount; zIdx++)
                        {
                            ref ActiveBarragePocket z = ref _friendlyArtilleryZones[zIdx];
                            if (!z.IsConfirmed || !z.HasActiveBattery || now >= z.GraceExpiresAt || now >= z.ExpireTime || !AiCore.AreSameSideFactions(leaderFac, z.Faction))
                                continue;
                            if (CommandAndHqPolicy.DoesAdvanceSegmentIntersectBarrage(leaderPos.x, leaderPos.y, leaderPos.z, advDest.x, advDest.z, z.Position.x, z.Position.y, z.Position.z, z.Radius, 65.0f))
                            {
                                hitFriendlyBarrage = true;
                                fBarrageCenter = z.Position;
                                fSafeRadius = z.Radius;
                                break;
                            }
                        }
                    }
                }

                if (hitFriendlyBarrage)
                {
                    bool wasHolding = board.WasHoldingForFriendlyBarrage;
                    board.WasHoldingForFriendlyBarrage = true;

                    Vector3 away = AiCore.VecSub(in leaderPos, in fBarrageCenter);
                    away.y = 0f;
                    Vector3 awayDir = AiCore.VecSqrMag(in away) > 0.25f ? AiCore.VecNorm(in away) : AiCore.VecScale(in board.ThreatDirection, -1f);
                    Vector3 rawHold = AiCore.VecAddScaled(in fBarrageCenter, in awayDir, fSafeRadius + 8.0f);
                    bool hasHoldWater = AiCore.TryGetActiveWaterLevel(out float holdWaterLevel);
                    Vector3 holdSpot = AiCore.TrySnapWalkableGroundProbe(leaderPos, rawHold, 8.0f, 16.0f, 0.55f, 3.0f, hasHoldWater, holdWaterLevel, out Vector3 snappedHold)
                        ? snappedHold
                        : rawHold;

                    if (!issuedSquadCoverOrderThisTick)
                    {
                        Vector3 sqMovePos = sq.moveOrderPosition;
                        if ((!wasHolding || AiCore.VecDistSq(in sqMovePos, in holdSpot) > 8.0f * 8.0f) &&
                            (!syncOnline || AiCore.TryConsumeBotRpcBudget(0.45f)))
                        {
                            try
                            {
                                sq.HoldArea(holdSpot, 10.0f, false);
                                sq.timed_order_end = Mathf.Max(sq.timed_order_end, now + 10.0f);
                                issuedSquadCoverOrderThisTick = true;
                            }
                            catch { }
                        }
                    }
                }
                else if (board.WasHoldingForFriendlyBarrage)
                {
                    board.WasHoldingForFriendlyBarrage = false;
                    board.BarrageSurgeUntil = now + 10.0f;

                    if (hasSqCurTask &&
                        !issuedSquadCoverOrderThisTick &&
                        (!syncOnline || AiCore.TryConsumeBotRpcBudget(0.45f)))
                    {
                        try
                        {
                            sq.Leader_OrderAttackCurrentTask(leader);
                            issuedSquadCoverOrderThisTick = true;
                            TrySayTacticalVoice(leader, sq, VoiceManager.VoiceClip.charge, 0.10f);
                        }
                        catch { }
                    }
                }
            }

            if (!issuedSquadCoverOrderThisTick && hasSqCurTask)
            {
                bool inShellPocket = TryGetActiveEnemyShellingPocket(leaderFac, leaderPos, now, out Vector3 shellCenter, out float shellRad, out int shellHits, minHits: 2);
                if (!board.IsDefendingObjective)
                {
                    bool hasEsc = AiCore.VecSqrMag(in board.ShellEscapeTarget) > 0.1f && board.ShellEscapeUntil > 0f;
                    float escDist = hasEsc ? AiCore.VecDist(in leaderPos, in board.ShellEscapeLastPos) : 0f;
                    if (hasEsc)
                    {
                        if (escDist >= 1.25f)
                        {
                            board.ShellEscapeLastPos = leaderPos;
                            board.ShellEscapeStallSince = now;
                        }
                        else if (board.ShellEscapeStallSince <= 0f)
                        {
                            board.ShellEscapeLastPos = leaderPos;
                            board.ShellEscapeStallSince = now;
                        }
                    }

                    ShellingEscapeStatus escStatus = CombatAndSupportPolicy.EvaluateShellingEscapeCommitment(
                        hasEsc,
                        inShellPocket,
                        now,
                        board.ShellEscapeUntil,
                        escDist,
                        hasEsc && board.ShellEscapeStallSince > 0f ? (now - board.ShellEscapeStallSince) : 0f);

                    if (escStatus == ShellingEscapeStatus.EscapeComplete)
                    {
                        board.ShellEscapeTarget = AiCore.VecZero;
                        board.ShellEscapeUntil = 0f;
                        board.ShellEscapeStallSince = 0f;
                    }
                    else if (escStatus == ShellingEscapeStatus.PickNewExit && inShellPocket)
                    {
                        Vector3 fwdAxis = AiCore.VecSqrMag(in board.ThreatDirection) > 0.01f ? board.ThreatDirection : leaderFwd;
                        Vector3 perp = AiCore.Vec3(fwdAxis.z, 0f, -fwdAxis.x);
                        Vector3 latDir = AiCore.VecSqrMag(in perp) > 0.01f ? AiCore.VecNorm(in perp) : leaderRight;
                        Vector3 shellToLeader = AiCore.VecSub(in leaderPos, in shellCenter);
                        if (AiCore.VecDot(in shellToLeader, in latDir) < 0f)
                            latDir = AiCore.VecScale(in latDir, -1f);
                        if (hasEsc)
                        {
                            Vector3 shellToEsc = AiCore.VecSub(in board.ShellEscapeTarget, in shellCenter);
                            if (AiCore.VecDot(in shellToEsc, in latDir) > 0f)
                                latDir = AiCore.VecScale(in latDir, -1f);
                        }

                        Vector3 flankDest = AiCore.VecAddScaled(in shellCenter, in latDir, AiCore.Max(32.0f, shellRad + 8.0f));
                        bool hasShellWater = AiCore.TryGetActiveWaterLevel(out float shellWaterY);
                        if (AiCore.TrySnapWalkableGroundProbe(leaderPos, flankDest, 8.0f, 16.0f, 0.55f, 3.0f, hasShellWater, shellWaterY, out Vector3 snappedEsc))
                            flankDest = snappedEsc;

                        board.ShellEscapeTarget = flankDest;
                        board.ShellEscapeUntil = now + 9.0f;
                        board.ShellEscapeLastPos = leaderPos;
                        board.ShellEscapeStallSince = now;

                        if (!syncOnline || AiCore.TryConsumeBotRpcBudget(0.45f))
                        {
                            try
                            {
                                sq.AttackFromSide(latDir, flankDest, 14.0f);
                                sq.timed_order_end = Mathf.Max(sq.timed_order_end, board.ShellEscapeUntil);
                                issuedSquadCoverOrderThisTick = true;
                                TrySayTacticalVoice(leader, sq, VoiceManager.VoiceClip.keepYourHeadDown, 0.10f);
                            }
                            catch { }
                        }
                    }
                    else if (escStatus == ShellingEscapeStatus.KeepCommitted)
                    {
                        Vector3 sqMovePos = sq.moveOrderPosition;
                        if (AiCore.VecDistSq(in sqMovePos, in board.ShellEscapeTarget) > 10.0f * 10.0f &&
                            (!syncOnline || AiCore.TryConsumeBotRpcBudget(0.45f)))
                        {
                            Vector3 commitDir = AiCore.VecSub(in board.ShellEscapeTarget, in leaderPos);
                            commitDir.y = 0f;
                            commitDir = AiCore.VecSqrMag(in commitDir) > 0.01f ? AiCore.VecNorm(in commitDir) : leaderFwd;
                            try
                            {
                                sq.AttackFromSide(commitDir, board.ShellEscapeTarget, 14.0f);
                                sq.timed_order_end = Mathf.Max(sq.timed_order_end, board.ShellEscapeUntil);
                                issuedSquadCoverOrderThisTick = true;
                            }
                            catch { }
                        }
                    }
                }
                else
                {
                    bool indoorDef = AiCore.HasLowCeilingOverhead(leaderPos, 4.2f);
                    if (CombatAndSupportPolicy.ShouldDefendingSquadShiftFromShelling(true, indoorDef, shellHits, inShellPocket, board.IsObjectiveTickingAgainstUs(now)))
                    {
                        if (!board.DefenderShiftedForShelling)
                        {
                            Vector3 away = AiCore.VecSub(in leaderPos, in shellCenter);
                            away.y = 0f;
                            Vector3 shiftDir = AiCore.VecSqrMag(in away) > 0.25f ? AiCore.VecNorm(in away) : AiCore.VecScale(in board.ThreatDirection, -1f);
                            Vector3 rawShift = AiCore.VecAddScaled(in leaderPos, in shiftDir, 18.0f);
                            if (board.HasActiveObjectiveTask)
                            {
                                Vector3 fromObj = AiCore.VecSub(in rawShift, in board.ObjectivePosition);
                                fromObj.y = 0f;
                                if (AiCore.VecSqrMag(in fromObj) > 34.0f * 34.0f)
                                    rawShift = AiCore.VecAddScaled(in board.ObjectivePosition, AiCore.VecNorm(in fromObj), 28.0f);
                            }
                            bool hasShiftW = AiCore.TryGetActiveWaterLevel(out float shiftWY);
                            Vector3 shiftSpot = AiCore.TrySnapWalkableGroundProbe(leaderPos, rawShift, 6.0f, 14.0f, 0.55f, 3.0f, hasShiftW, shiftWY, out Vector3 snappedShift)
                                ? snappedShift
                                : rawShift;
                            if (!syncOnline || AiCore.TryConsumeBotRpcBudget(0.45f))
                            {
                                try
                                {
                                    sq.HoldArea(shiftSpot, 12.0f, false);
                                    sq.timed_order_end = Mathf.Max(sq.timed_order_end, now + 12.0f);
                                    board.DefenderShiftedForShelling = true;
                                    issuedSquadCoverOrderThisTick = true;
                                    TrySayTacticalVoice(leader, sq, VoiceManager.VoiceClip.keepYourHeadDown, 0.10f);
                                }
                                catch { }
                            }
                        }
                    }
                    else if (board.DefenderShiftedForShelling && !inShellPocket)
                    {
                        board.DefenderShiftedForShelling = false;
                        if (board.HasActiveObjectiveTask && (!syncOnline || AiCore.TryConsumeBotRpcBudget(0.45f)))
                        {
                            try
                            {
                                sq.HoldArea(board.ObjectivePosition, 16.0f, false);
                                issuedSquadCoverOrderThisTick = true;
                            }
                            catch { }
                        }
                    }
                }
            }

            // B3b. Radio Relay Cohesion & Reconnect:
            //      Squads without an alive intrinsic Radioman stay within friendly relay range
            //      without leashing attacking squads backward toward rear/garrison relays.
            bool isGarrisonedNow = _garrisonAssignedObjectiveBySquad.ContainsKey(sqPtr);
            if (VisionConfig.EnableRadiomanIntelNet.Value &&
                !issuedSquadCoverOrderThisTick &&
                !board.PreviouslyHadAliveRadioman &&
                now >= board.NextRelayCohesionOrderTime &&
                !AiCore.IsSoldierInVehicleOrTransition(leader) &&
                !leader.HasSurrended() &&
                !leader.IsInjured &&
                !AiCore.HasAnyHumanPlayerInSquad(sq) &&
                leaderSupp < 35.0f &&
                !IsSquadOnRetreatTask(sq) &&
                !_squadOrderedToVehicle.ContainsKey(sqPtr) &&
                !(board.HasActiveObjectiveTask && distToObj <= 26.0f) &&
                !(board.HasActiveThreat && AiCore.VecDistSq(in board.ThreatPosition, in leaderPos) <= 28.0f * 28.0f))
            {
                bool recoveringRadioPack =
                    (board.LastRadiomanLostTime > 0f && (now - board.LastRadiomanLostTime) < 6.0f) ||
                    HasActiveRadioPackClaimForSquad(sqPtr, now);

                if (!recoveringRadioPack)
                {
                    FactionCommandProfile relayProfile = GetFactionCommandProfile(leaderFac);
                    float relayR = relayProfile.RadioRelayRadius;
                    bool excludeGarrisonedRelays = !board.IsDefendingObjective && !isGarrisonedNow;
                    if (relayR > 1.0f &&
                        !(relayProfile.PreferAmbushWhenAlone && board.HasActiveThreat) &&
                        TryFindNearestFriendlyRelaySquad(sqPtr, leaderFac, leaderPos, relayR * 2.5f, out Vector3 relayPos, out float relayDist, excludeGarrisonedRelays))
                    {
                        float selfDistToObjSq = board.HasActiveObjectiveTask ? AiCore.VecDistSq(in leaderPos, in board.ObjectivePosition) : 0f;
                        float relayDistToObjSq = board.HasActiveObjectiveTask ? AiCore.VecDistSq(in relayPos, in board.ObjectivePosition) : 0f;
                        if (CommandAndHqPolicy.ShouldAllowRelayCohesionLeash(
                                board.IsConnectedToRadioNet,
                                board.IsDefendingObjective,
                                isGarrisonedNow,
                                board.HasActiveObjectiveTask,
                                selfDistToObjSq,
                                relayDistToObjSq,
                                relayDist,
                                relayR))
                        {
                            Vector3 axis = board.HasActiveObjectiveTask ? AiCore.VecSub(in board.ObjectivePosition, in relayPos) : AiCore.VecSub(in leaderPos, in relayPos);
                            axis.y = 0f;
                            float axisSq = AiCore.VecSqrMag(in axis);
                            Vector3 linkSpot;
                            if (axisSq > 1.0f)
                            {
                                float axisDist = AiCore.Sqrt(axisSq);
                                float offset = AiCore.Min(relayR * 0.65f, board.HasActiveObjectiveTask ? axisDist * 0.60f : relayR * 0.65f);
                                linkSpot = AiCore.VecAddScaled(in relayPos, in axis, offset / axisDist);
                            }
                            else
                            {
                                linkSpot = relayPos;
                            }

                            if (AiCore.TrySnapWalkableGroundProbe(leaderPos, linkSpot, 8.0f, 16.0f, 0.55f, 3.0f, false, 0f, out Vector3 snappedLink))
                                linkSpot = snappedLink;

                            Vector3 sqMovePos = sq.moveOrderPosition;
                            if (AiCore.VecDistSq(in sqMovePos, in linkSpot) > 10.0f * 10.0f &&
                                (!syncOnline || AiCore.TryConsumeBotRpcBudget(0.45f)))
                            {
                                try
                                {
                                    sq.HoldArea(linkSpot, 12.0f, false);
                                    sq.timed_order_end = Mathf.Max(sq.timed_order_end, now + 8.0f);
                                    board.NextRelayCohesionOrderTime = now + 16.0f;
                                    issuedSquadCoverOrderThisTick = true;
                                    AiCore.LogDebug("RadioNet", $"[RadioRelay] {leader.name} {(board.IsConnectedToRadioNet ? "leashing" : "reconnecting")} to relay ({relayDist:F0}m / {relayR:F0}m)");
                                }
                                catch { }
                            }
                        }
                    }
                }
            }

            // B3b2. Cut-Off Attacker Link-Up & March-to-the-Sound-of-the-Guns Failsafe (Auftragstaktik):
            //       Isolated attacking squads behind a moving front organically link up with forward advancing
            //       friendlies (restoring radio relay) or march toward dominant nearby gunfire.
            if (VisionConfig.EnableRadiomanIntelNet.Value &&
                !issuedSquadCoverOrderThisTick &&
                !board.IsConnectedToRadioNet &&
                !board.IsDefendingObjective &&
                !isGarrisonedNow &&
                now >= board.NextCutoffFailsafeOrderTime &&
                !AiCore.IsSoldierInVehicleOrTransition(leader) &&
                !leader.HasSurrended() &&
                !leader.IsInjured &&
                !AiCore.HasAnyHumanPlayerInSquad(sq) &&
                leaderSupp < 35.0f &&
                !IsSquadOnRetreatTask(sq) &&
                !IsSquadActivelyRetreating(sqPtr, now) &&
                !_squadOrderedToVehicle.ContainsKey(sqPtr))
            {
                bool hasFwdFriendly = false;
                Vector3 fwdFriendlyPos = AiCore.VecZero;
                float bestFwdScoreSq = float.MaxValue;
                float bestFwdDist = 0f;
                float myDistToObj = board.HasActiveObjectiveTask ? AiCore.VecDist(in leaderPos, in board.ObjectivePosition) : float.MaxValue;

                AiCore.EnsureWorldSnapshot();
                var wSquads = AiCore.WorldSquads;
                int wSqCount = AiCore.WorldSquadCount;
                for (int i = 0; i < wSqCount; i++)
                {
                    ref AiCore.SquadSnapshot candSnap = ref wSquads[i];
                    if (candSnap.Ptr == IntPtr.Zero || candSnap.Ptr == sqPtr || !candSnap.LeaderIsAlive || candSnap.UnitCount <= 0 || candSnap.RefOnPlane || candSnap.IsVehicleCrew)
                        continue;
                    if (!AiCore.AreSameSideFactions(leaderFac, candSnap.Faction))
                        continue;
                    if (_garrisonAssignedObjectiveBySquad.ContainsKey(candSnap.Ptr) || IsSquadActivelyRetreating(candSnap.Ptr, now))
                        continue;

                    float dSq = AiCore.VecDistSq(in candSnap.RefPos, in leaderPos);
                    if (dSq < 28.0f * 28.0f || dSq > 220.0f * 220.0f)
                        continue;

                    bool candCloserToObj = !board.HasActiveObjectiveTask ||
                                           AiCore.VecDistSq(in candSnap.RefPos, in board.ObjectivePosition) <= (myDistToObj - 15.0f) * (myDistToObj - 15.0f);
                    bool candActiveOrRadio = candSnap.HasRadioOrRelay ||
                                             (_squadBlackboards.TryGetValue(candSnap.Ptr, out SquadBlackboard cb) && cb.HasActiveThreat);
                    if (!candCloserToObj && !candActiveOrRadio)
                        continue;

                    float scoreSq = candCloserToObj ? dSq * 0.55f : dSq;
                    if (scoreSq < bestFwdScoreSq)
                    {
                        bestFwdScoreSq = scoreSq;
                        fwdFriendlyPos = candSnap.RefPos;
                        bestFwdDist = AiCore.Sqrt(dSq);
                        hasFwdFriendly = true;
                    }
                }

                bool hasGunfire = false;
                Vector3 gfDir = AiCore.VecZero;
                float gfDist = -1f;
                if (!hasFwdFriendly)
                {
                    hasGunfire = VisionPatches.TryGetDominantEnemyGunfireDirection(leaderPos, leaderFac, 340.0f, 12.0f, out gfDir, out gfDist) && gfDist > 0f;
                    if (hasGunfire)
                    {
                        gfDir.y = 0f;
                        if (AiCore.VecSqrMag(in gfDir) > 0.01f)
                            gfDir = AiCore.VecNorm(in gfDir);
                        else
                            hasGunfire = false;
                    }
                }

                CommandAndHqPolicy.CutoffAttackerAction cutoffAct = CommandAndHqPolicy.EvaluateCutoffAttackerFailsafe(
                    board.IsConnectedToRadioNet,
                    board.IsDefendingObjective,
                    isGarrisonedNow,
                    board.HasActiveThreat,
                    IsSquadActivelyRetreating(sqPtr, now),
                    AiCore.IsSoldierInVehicleOrTransition(leader),
                    board.HasActiveObjectiveTask,
                    distToObj,
                    hasFwdFriendly,
                    bestFwdDist,
                    hasGunfire,
                    gfDist);

                if (cutoffAct != CommandAndHqPolicy.CutoffAttackerAction.None && (!syncOnline || AiCore.TryConsumeBotRpcBudget(0.45f)))
                {
                    board.NextCutoffFailsafeOrderTime = now + 15.0f;
                    board.CutoffLinkUpUntil = now + 22.0f;
                    if (board.IsAiCovertHoldFireActive)
                    {
                        board.IsAiCovertHoldFireActive = false;
                        board.AiCovertHoldFireExpireTime = 0f;
                        try { sq.SetHoldFireOrder(false, false, false, syncOnline); } catch { }
                    }
                    var linkUnits = sq.units;
                    if (linkUnits != null)
                    {
                        int uCount = linkUnits.Count;
                        for (int ui = 0; ui < uCount; ui++)
                        {
                            Soldier u = linkUnits[ui];
                            if (u != null && u.IsAlive && u.Pointer != IntPtr.Zero &&
                                AiCore.TryGetSoldierHandles(u.Pointer, out var uh))
                            {
                                uh.Stance.StealthCrouchUntil = 0f;
                            }
                        }
                    }
                    if (cutoffAct == CommandAndHqPolicy.CutoffAttackerAction.LinkUpForwardFriendly)
                    {
                        Vector3 toFwd = AiCore.VecSub(in fwdFriendlyPos, in leaderPos);
                        toFwd.y = 0f;
                        Vector3 fDir = AiCore.VecSqrMag(in toFwd) > 0.01f ? AiCore.VecNorm(in toFwd) : leader.transform.forward;
                        Vector3 rawDest = board.HasActiveObjectiveTask
                            ? AiCore.VecAddScaled(in fwdFriendlyPos, in fDir, 10.0f)
                            : fwdFriendlyPos;
                        bool hasW = AiCore.TryGetActiveWaterLevel(out float wY);
                        Vector3 destPt = AiCore.TrySnapWalkableGroundProbe(leaderPos, rawDest, 8.0f, 16.0f, 0.55f, 3.0f, hasW, wY, out Vector3 snappedDest)
                            ? snappedDest
                            : fwdFriendlyPos;
                        try
                        {
                            AllowExplicitSquadUnstallRelease = true;
                            try { sq.OrderLeaveAllVehiclesAndCovers(false, true, false); }
                            finally { AllowExplicitSquadUnstallRelease = false; }
                            sq.formationDirection = fDir;
                            sq.HoldArea(destPt, 16.0f, false);
                            sq.timed_order_end = Mathf.Max(sq.timed_order_end, now + 12.0f);
                            issuedSquadCoverOrderThisTick = true;
                            AiCore.LogDebug("RadioNet", $"[CutoffFailsafe] {leader.name} linking up with forward friendly squad ({bestFwdDist:F0}m).", 4.0f);
                        }
                        catch { }
                    }
                    else if (cutoffAct == CommandAndHqPolicy.CutoffAttackerAction.MarchToGunfire)
                    {
                        float stepDist = Mathf.Clamp(gfDist * 0.65f, 45.0f, 105.0f);
                        Vector3 rawDest = AiCore.VecAddScaled(in leaderPos, in gfDir, stepDist);
                        bool hasW = AiCore.TryGetActiveWaterLevel(out float wY);
                        Vector3 destPt = AiCore.TrySnapWalkableGroundProbe(leaderPos, rawDest, 10.0f, 18.0f, 0.55f, 3.0f, hasW, wY, out Vector3 snappedDest)
                            ? snappedDest
                            : rawDest;
                        try
                        {
                            AllowExplicitSquadUnstallRelease = true;
                            try { sq.OrderLeaveAllVehiclesAndCovers(false, true, false); }
                            finally { AllowExplicitSquadUnstallRelease = false; }
                            sq.formationDirection = gfDir;
                            sq.HoldArea(destPt, 18.0f, false);
                            sq.timed_order_end = Mathf.Max(sq.timed_order_end, now + 12.0f);
                            issuedSquadCoverOrderThisTick = true;
                            AiCore.LogDebug("RadioNet", $"[CutoffFailsafe] {leader.name} marching to sound of gunfire ({gfDist:F0}m, step {stepDist:F0}m).", 4.0f);
                        }
                        catch { }
                    }
                    else if (cutoffAct == CommandAndHqPolicy.CutoffAttackerAction.AdvanceToObjective && hasSqCurTask)
                    {
                        try
                        {
                            AllowExplicitSquadUnstallRelease = true;
                            try { sq.OrderLeaveAllVehiclesAndCovers(false, true, false); }
                            finally { AllowExplicitSquadUnstallRelease = false; }
                            sq.Leader_OrderAttackCurrentTask(leader);
                            issuedSquadCoverOrderThisTick = true;
                            AiCore.LogDebug("RadioNet", $"[CutoffFailsafe] {leader.name} resuming push to objective ({distToObj:F0}m).", 4.0f);
                        }
                        catch { }
                    }
                }
            }

            // B3c. Approaching-Squad Killzone Memory & Open-Lane MG Avoidance:
            //      When >= 3 friendly infantry deaths cluster inside 18m within the last 55s along an attacking
            //      squad's approach corridor (radio-reported within 135m, or direct sight of the bodies <= 42m),
            //      screen the lane once with smoke and swing the squad laterally away from the shooter.
            if (VisionConfig.EnableEmergentDecisionEngine != null &&
                VisionConfig.EnableEmergentDecisionEngine.Value &&
                !issuedSquadCoverOrderThisTick)
            {
                FactionCommandProfile kzProf = GetFactionCommandProfile(leaderFac);
                bool kzGyokusai = IsTrueCoordinatedGyokusaiOrBanzaiCondition(in kzProf, sq, in board);
                if (CommandAndHqPolicy.EvaluateKillzoneAvoidanceEligibility(
                        isDefending: board.IsDefendingObjective,
                        isRetreating: IsSquadActivelyRetreating(sqPtr, now),
                        isHumanSquad: AiCore.HasAnyHumanPlayerInSquad(sq),
                        isGarrisoned: _garrisonAssignedObjectiveBySquad.ContainsKey(sqPtr),
                        isInVehicle: AiCore.IsSoldierInVehicleOrTransition(leader),
                        isOnBridge: AiCore.IsOnBridgeOrNarrowCrossing(leaderPos),
                        isGyokusai: kzGyokusai,
                        hasActiveTask: hasSqCurTask && board.HasActiveObjectiveTask,
                        distToObjMeters: distToObj,
                        hasActiveFlankCorridor: board.HasPersistentFlankCorridor,
                        inShellEscape: AiCore.VecSqrMag(in board.ShellEscapeTarget) > 0.1f && board.ShellEscapeUntil > now,
                        now: now,
                        nextAvoidTime: board.NextKillzoneAvoidTime) &&
                    EmergentRuntimeBridge.TryFindBlockingApproachKillzone(
                        leaderFac,
                        leaderPos,
                        board.ObjectivePosition,
                        board.IsConnectedToRadioNet,
                        now,
                        out CommandAndHqPolicy.KillzoneCluster kz))
                {
                    Vector3 kzCenter = new Vector3(kz.CenterX, kz.CenterY, kz.CenterZ);
                    if (now >= board.NextKillzoneSmokeTime && now >= board.SmokeActiveUntil)
                    {
                        float kzDist = Vector3.Distance(leaderPos, kzCenter);
                        if (kzDist >= 14.0f && kzDist <= 70.0f)
                        {
                            Vector3 smokeTarget = kz.HasShooter
                                ? new Vector3(kz.ShooterX, kz.ShooterY, kz.ShooterZ)
                                : Vector3.Lerp(kzCenter, board.ObjectivePosition, 0.35f);
                            var units = sq.units;
                            int uCount = units != null ? units.Count : 0;
                            for (int ui = -1; ui < uCount; ui++)
                            {
                                Soldier cand = (ui < 0) ? leader : units[ui];
                                if (cand == null || !cand.IsAlive || AiCore.IsAnyHumanPlayerSoldier(cand) || cand.HasSurrended() ||
                                    AiCore.IsSoldierInVehicleOrTransition(cand) || cand.inventory == null || cand.transform == null)
                                {
                                    continue;
                                }
                                if (cand.isInHandsAnimation || cand.isInBodyAnimation || now <= cand.throw_end_time + 4.0f)
                                    continue;
                                VirtualItem smoke = AiCore.FindNonLethalSmokeInInventory(cand.inventory);
                                if (smoke == null)
                                    continue;

                                if (TryThrowTacticalSmokeToward(cand, smoke, smokeTarget, null, isDefensive: false, now, isEmergencyRescueOrRetreat: false))
                                {
                                    AiCore.SoldierFastHandles candH = AiCore.GetOrCreateSoldierHandles(cand);
                                    if (candH != null)
                                        candH.Goap.NextSmokeGrenadeTime = now + 32.0f;
                                    board.SmokeActiveUntil = now + 22.0f;
                                    board.LastSmokeTargetPos = smokeTarget;
                                    board.NextKillzoneSmokeTime = now + 28.0f;
                                    GoapSmokeScreensCount++;
                                    break;
                                }
                            }
                        }
                    }

                    Vector3 toObj = AiCore.VecSub(in board.ObjectivePosition, in leaderPos);
                    toObj.y = 0f;
                    if (AiCore.VecSqrMag(in toObj) > 4.0f)
                    {
                        Vector3 axisDir = AiCore.VecNorm(in toObj);
                        Vector3 perpRight = AiCore.Vec3(axisDir.z, 0f, -axisDir.x);
                        int sideSign = CommandAndHqPolicy.ComputeKillzoneAvoidanceFlankSign(
                            leaderPos.x, leaderPos.z,
                            board.ObjectivePosition.x, board.ObjectivePosition.z,
                            in kz,
                            AiCore.GetDeterministicHash(sqPtr, 733));
                        float latBias = Mathf.Clamp(kzProf.FlankLateralBias + 0.14f, 0.50f, 0.80f);
                        float fwdBias = Mathf.Sqrt(Mathf.Max(0.1f, 1f - latBias * latBias));
                        bool flankClear = TrySelectSafeFlankDirection(
                            leaderPos,
                            axisDir,
                            perpRight,
                            board.ObjectivePosition,
                            fwdBias,
                            latBias,
                            sideSign,
                            out Vector3 flankDir,
                            out sideSign);

                        if (!flankClear)
                        {
                            board.NextKillzoneAvoidTime = now + 12.0f;
                        }
                        else if (!syncOnline || AiCore.TryConsumeBotRpcBudget(0.45f))
                        {
                            try
                            {
                                sq.AttackFromSide(flankDir, board.ObjectivePosition, 22.0f);
                                sq.timed_order_end = Mathf.Max(sq.timed_order_end, now + 22.0f);
                                issuedSquadCoverOrderThisTick = true;
                            }
                            catch { }

                            RecordPersistentFlankCorridor(ref board, sqCurTask.Pointer, (sbyte)sideSign, leaderPos, board.ObjectivePosition, perpRight, now);
                            board.NetDirective = SquadNetDirective.Hammer_WideFlankEnvelopment;
                            board.NetDirectiveExpireTime = now + 24.0f;
                            board.NetDirectiveTargetPos = board.ObjectivePosition;
                            board.NextKillzoneAvoidTime = now + 26.0f;
                            GoapPinAndFlankCount++;
                            TrySayTacticalVoice(leader, sq, VoiceManager.VoiceClip.keepYourHeadDown, 0.14f);
                            if (VisionConfig.DebugLogging.Value)
                            {
                                AiCore.LogDebug("KillzoneAvoid", $"{leaderFac} squad '{sq.squadName}' flanking around {kz.DeathCount}-death killzone (side={sideSign}, dist={distToObj:F0}m).", 4.0f);
                            }
                        }
                    }
                }
            }

            // B4. Attacking Squad Stall Watchdog: if an attacking AI foot squad makes < 3.5m progress for >= 8.5s
            //     (or fails to gain >= 3m elevation / close >= 7m horizontally toward a >= 8m higher hilltop objective for >= 13.5s)
            //     and is not pinned, release stale cover locks and contour around blocking cliffs/hillsides via a lateral HoldArea waypoint!
            float b4ObjDeltaY = board.HasActiveObjectiveTask ? (board.ObjectivePosition.y - leaderPos.y) : 0f;
            if (!issuedSquadCoverOrderThisTick &&
                !board.IsDefendingObjective &&
                !(board.IsStagingCounterattack && now < board.CounterattackStageUntil) &&
                board.HasActiveObjectiveTask &&
                CommandAndHqPolicy.ShouldEvaluateSquadHillsideStall(distToObj, b4ObjDeltaY) &&
                leaderSupp < 35.0f &&
                !AiCore.IsSoldierInVehicleOrTransition(leader) &&
                !leader.HasSurrended() &&
                !leader.IsInjured &&
                !IsSquadOnRetreatTask(sq) &&
                !_squadOrderedToVehicle.ContainsKey(sqPtr))
            {
                float b4ObjDx = board.ObjectivePosition.x - leaderPos.x;
                float b4ObjDz = board.ObjectivePosition.z - leaderPos.z;
                float curObjFlatSq = b4ObjDx * b4ObjDx + b4ObjDz * b4ObjDz;
                bool hillStalled = false;
                if (b4ObjDeltaY >= 8.0f)
                {
                    bool hillProgressed = board.HillStallStartTime <= 0f ||
                                          now < board.HillStallStartTime ||
                                          (leaderPos.y - board.HillStallStartY) >= 3.0f ||
                                          (AiCore.Sqrt(board.HillStallStartFlatDistSq) - AiCore.Sqrt(curObjFlatSq)) >= 7.0f;
                    if (hillProgressed)
                    {
                        board.HillStallStartTime = now;
                        board.HillStallStartY = leaderPos.y;
                        board.HillStallStartFlatDistSq = curObjFlatSq;
                    }
                    else
                    {
                        hillStalled = CoverAndStancePolicy.ShouldTriggerHillsideClimbStall(
                            b4ObjDeltaY,
                            now - board.HillStallStartTime,
                            board.HillStallStartY,
                            leaderPos.y,
                            board.HillStallStartFlatDistSq,
                            curObjFlatSq);
                    }
                }
                else
                {
                    board.HillStallStartTime = 0f;
                }

                bool microMoved = board.StallAnchorTime <= 0f || AiCore.VecDistSq(in board.SquadCenter, in board.StallAnchorCenter) > 3.5f * 3.5f;
                if (microMoved)
                {
                    board.StallAnchorCenter = board.SquadCenter;
                    board.StallAnchorTime = now;
                    board.ConsecutiveStallCount = 0;
                }

                bool microStalled = !microMoved && (now - board.StallAnchorTime) >= 8.5f;
                if ((hillStalled || microStalled) &&
                    now >= board.NextSquadUnstallTime &&
                    (!syncOnline || AiCore.TryConsumeBotRpcBudget(0.45f)))
                {
                    board.ConsecutiveStallCount++;
                    board.StallAnchorCenter = board.SquadCenter;
                    board.StallAnchorTime = now;
                    board.HillStallStartTime = now;
                    board.HillStallStartY = leaderPos.y;
                    board.HillStallStartFlatDistSq = curObjFlatSq;
                    board.NextSquadUnstallTime = now + (hillStalled ? 18.0f : 13.0f);
                    try
                    {
                        AllowExplicitSquadUnstallRelease = true;
                        try { sq.OrderLeaveAllVehiclesAndCovers(false, true, false); }
                        finally { AllowExplicitSquadUnstallRelease = false; }
                        if ((hillStalled || board.ConsecutiveStallCount >= 2) &&
                            TryFindSquadHillsideContourPoint(leaderPos, board.ObjectivePosition, sqPtr, board.ConsecutiveStallCount, out Vector3 detourPt))
                        {
                            sq.HoldArea(detourPt, 14.0f, false);
                            sq.timed_order_end = now + 18.0f;
                            if (VisionConfig.DebugLogging.Value)
                            {
                                AiCore.LogDebug("HillsideContour", $"{leaderFac} squad '{sq.squadName}' contouring laterally around steep hill (dy={b4ObjDeltaY:F1}m, stall={board.ConsecutiveStallCount}, hillStall={hillStalled}).", 4.0f);
                            }
                        }
                        else
                        {
                            sq.Leader_OrderAttackCurrentTask(leader);
                        }
                        issuedSquadCoverOrderThisTick = true;
                    }
                    catch { }
                    return false;
                }
            }
            else if (b4ObjDeltaY < 8.0f)
            {
                board.HillStallStartTime = 0f;
            }

            // B5. Garrison Hold-Fire Cleanup & Flank-Shift Cover Re-Orientation (~10.5s cadence when threat shifts > 55 deg)
            if (_garrisonAssignedObjectiveBySquad.ContainsKey(sqPtr) &&
                sq.HoldFire &&
                !board.IsAiCovertHoldFireActive &&
                (!syncOnline || AiCore.TryConsumeBotRpcBudget(0.25f)))
            {
                try { sq.SetHoldFireOrder(false, false, false, syncOnline); } catch { }
            }

            if (!issuedSquadCoverOrderThisTick &&
                sq.order == Order.defend &&
                !sq.InChargeTime() &&
                !AiCore.IsSoldierInVehicleOrTransition(leader) &&
                !leader.HasSurrended() &&
                !leader.IsInjured &&
                !IsSquadOnRetreatTask(sq) &&
                !_squadOrderedToVehicle.ContainsKey(sqPtr) &&
                now >= board.NextCoverSectorReorientTime &&
                (sq.IsInsideMoveOrderArea(leaderPos) || (board.HasActiveObjectiveTask && distToObj <= 38.0f)))
            {
                Vector3 activeSectorDir = AiCore.VecZero;
                if (board.HasActiveThreat)
                {
                    activeSectorDir = board.ThreatDirection;
                }
                else if (board.LastKnownThreatTime > 0f && (now - board.LastKnownThreatTime) <= 14.0f)
                {
                    Vector3 toLast = AiCore.VecSub(in board.LastKnownThreatPos, in board.SquadCenter);
                    toLast.y = 0f;
                    if (AiCore.VecSqrMag(in toLast) > 1.0f)
                        activeSectorDir = AiCore.VecNorm(in toLast);
                }
                else if (VisionPatches.TryGetDominantEnemyGunfireDirection(board.SquadCenter, leaderFac, 200.0f, 6.0f, out Vector3 gfDir, out _, out _))
                {
                    activeSectorDir = gfDir;
                }

                activeSectorDir.y = 0f;
                Vector3 curFormDir = sq.formationDirection;
                curFormDir.y = 0f;
                if (AiCore.VecSqrMag(in activeSectorDir) > 0.01f &&
                    (AiCore.VecSqrMag(in curFormDir) < 0.01f || AiCore.VecAngle(AiCore.VecNorm(in curFormDir), AiCore.VecNorm(in activeSectorDir)) > 55.0f))
                {
                    Vector3 normActiveDir = AiCore.VecNorm(in activeSectorDir);
                    sq.formationDirection = normActiveDir;

                    int aliveFoot = 0;
                    int settledInCover = 0;
                    var sqUnits = sq.units;
                    if (sqUnits != null)
                    {
                        int uCount = sqUnits.Count;
                        for (int ui = 0; ui < uCount; ui++)
                        {
                            Soldier u = sqUnits[ui];
                            if (u == null || u.Pointer == IntPtr.Zero || u.IsDead || AiCore.IsSoldierInVehicleOrTransition(u))
                                continue;
                            aliveFoot++;
                            if (AiCore.TryGetSoldierHandles(u.Pointer, out var uH) &&
                                AiCore.IsOnCoverFast(uH) &&
                                AiCore.ResolveTargetDestination(uH) == AiCore.CachedDestKind.CombatCover &&
                                AiCore.IsCombatCoverIntact(uH.CachedCover))
                            {
                                settledInCover++;
                            }
                        }
                    }

                    bool hasCloseThreat = board.HasActiveThreat && ctx.DistToThreat <= 65.0f;
                    if (CoverAndStancePolicy.ShouldSquadReorientSendUnitsToCovers(aliveFoot, settledInCover, hasCloseThreat) &&
                        (!syncOnline || AiCore.TryConsumeBotRpcBudget(0.45f)))
                    {
                        board.NextCoverSectorReorientTime = now + 24.0f;
                        Vector3 sqMoveAnchor = sq.moveOrderPosition;
                        Vector3 holdAnchor = AiCore.VecSqrMag(in sqMoveAnchor) > 0.01f
                            ? sqMoveAnchor
                            : (board.HasActiveObjectiveTask ? board.ObjectivePosition : board.SquadCenter);
                        float holdRad = sq.moveOrderRadius > 1.0f ? sq.moveOrderRadius : 16.0f;
                        try
                        {
                            sq.SendUnitsToCovers(holdAnchor, AiCore.Max(10.0f, holdRad));
                            BehaviorTelemetry.RecordDefenderSendCoversShuffle(sq);
                            issuedSquadCoverOrderThisTick = true;
                        }
                        catch { }
                        return false;
                    }

                    board.NextCoverSectorReorientTime = now + 14.0f;
                }
            }

            return true;
        }

        private static void ApplySquadDirectiveAndStance(
            in SquadLeaderOrderContext ctx,
            ref SquadBlackboard board,
            EmergentEngine.Tier2SquadDirective t2Directive,
            EmergentEngine.Tier3NetLever activeT3Lever,
            ref bool issuedSquadCoverOrderThisTick)
        {
            Squad sq = ctx.Sq;
            Soldier leader = ctx.Leader;
            AiCore.SoldierFastHandles ldrH = ctx.LeaderHandles;
            IntPtr sqPtr = ctx.SqPtr;
            string leaderFac = ctx.LeaderFac;
            Vector3 leaderPos = ctx.LeaderPos;
            float leaderSupp = ctx.LeaderSupp;
            float distToThreat = ctx.DistToThreat;
            float distToObj = ctx.DistToObj;
            bool syncOnline = ctx.SyncOnline;
            float now = ctx.Now;

            // C. H.A.R.M.-Guided Tier 2 Execution Orders (Charge! / Covert Hold-Fire / Follow Column / Fighting Withdrawal)
            if (issuedSquadCoverOrderThisTick)
                return;

            if (!ReferenceEquals(leader.Params, null) && leader.Params.Pointer != IntPtr.Zero &&
                (!leader.Params.canGiveOrders || !leader.Params.canMove))
                return;

            if (leader.HasSurrended() || leader.IsInjured || IsSquadOnRetreatTask(sq) || _squadOrderedToVehicle.ContainsKey(sqPtr))
                return;

            FactionCommandProfile profile = GetFactionCommandProfile(leaderFac);
            SoldierPersonality leaderPers = GetPersonality(leader);
            bool isTrueGyokusai = IsTrueCoordinatedGyokusaiOrBanzaiCondition(in profile, sq, in board);

            float bestCost = 0.98f;
            int bestAction = 0; // 1 = Charge, 2 = Covert HoldFire, 3 = Follow Column, 4 = Fighting Withdrawal / Regroup
            Vector3 chargeTarget = AiCore.VecZero;
            Vector3 retreatRallyPos = AiCore.VecZero;

            // 1. Evaluate Charge! (sq.Charge) — Short-Range Shock Breach
            bool chargeDiscipline = ModCompat.IsEnabled(VisionConfig.EnableCoordinatedChargeDiscipline, CompatYieldFlags.TacticalRetreatsAndRegroup);
            bool chargeMassOk = chargeDiscipline
                ? HasCoordinatedChargeMassAndCohesion(sq, leader, in board)
                : board.AliveMemberCount >= 3;
            bool chargeAllowedByDirective = isTrueGyokusai ||
                                            now < board.BarrageSurgeUntil ||
                                            activeT3Lever == EmergentEngine.Tier3NetLever.MassAssault ||
                                            activeT3Lever == EmergentEngine.Tier3NetLever.SectorDesperationBias ||
                                            t2Directive == EmergentEngine.Tier2SquadDirective.AdvanceBound ||
                                            t2Directive == EmergentEngine.Tier2SquadDirective.HammerFlank ||
                                            t2Directive == EmergentEngine.Tier2SquadDirective.SquadSmokePush;
            if (chargeAllowedByDirective &&
                !sq.InChargeTime() &&
                chargeMassOk &&
                now >= board.NextAiSquadChargeTime &&
                !AiCore.IsOnBridgeOrNarrowCrossing(leaderPos))
            {
                AiCore.BattleTheaterSnapshot chTheater = AiCore.GetBattleTheaterSnapshot();
                bool isDesperateOvertime = (board.HasActiveObjectiveTask && board.IsDefendingObjective && board.ObjectiveCaptureProgress >= 0.62f) ||
                                           (board.IsInvaderFaction && board.TicketRatio01 <= 0.16f && board.HasActiveObjectiveTask && !board.IsDefendingObjective);
                float baseMaxObjCharge = profile.AllowGyokusaiDesperation ? 28.0f : 26.0f;
                float baseMaxThreatCharge = profile.AllowGyokusaiDesperation ? 26.0f : 24.0f;
                if (chTheater.IsOpenDesertOrSteppeMap && !isTrueGyokusai)
                {
                    baseMaxObjCharge = 22.0f;
                    baseMaxThreatCharge = 20.0f;
                }

                float maxObjChargeDist = isTrueGyokusai ? 42.0f : (isDesperateOvertime ? 34.0f : baseMaxObjCharge);
                float maxThreatChargeDist = isTrueGyokusai ? 36.0f : baseMaxThreatCharge;

                bool hasChargeTarget = false;
                if (board.HasActiveObjectiveTask && distToObj >= 12.0f && distToObj <= maxObjChargeDist)
                {
                    chargeTarget = board.ObjectivePosition;
                    hasChargeTarget = !board.ThreatIsArmor || distToObj <= 24.0f;
                }
                else if (board.HasActiveThreat && !board.ThreatIsArmor && distToThreat >= 12.0f && distToThreat <= maxThreatChargeDist)
                {
                    chargeTarget = board.ThreatPosition;
                    hasChargeTarget = true;
                }

                if (hasChargeTarget && !isTrueGyokusai && !isDesperateOvertime && board.DecayedRecentDeaths >= 1.40f)
                {
                    hasChargeTarget = false;
                }

                if (hasChargeTarget)
                {
                    float chargeCost = 1.15f * profile.BayonetBreachCostMult;
                    bool isDesperateCap = isDesperateOvertime;
                    if (leaderPers == SoldierPersonality.Leader_Spearhead)
                        chargeCost *= 0.72f;
                    else if (leaderPers == SoldierPersonality.Leader_OldGuard || leaderPers == SoldierPersonality.Leader_Tactician)
                        chargeCost *= 1.18f;

                    if (board.HasActiveObjectiveTask && board.IsDefendingObjective && board.ObjectiveCaptureProgress >= 0.60f)
                        chargeCost *= 0.72f;
                    else if (board.HasActiveObjectiveTask && !board.IsDefendingObjective && board.FriendlyUnitsInsideObjective == 0 && board.AliveMemberCount >= 5 && distToObj <= 24.0f)
                        chargeCost *= 0.84f;

                    if (board.IsInvaderFaction && board.TicketRatio01 <= 0.18f && board.HasActiveObjectiveTask && !board.IsDefendingObjective)
                    {
                        isDesperateCap = true;
                        chargeCost *= 0.68f;
                    }

                    bool hasSmokeCover = now < board.SmokeActiveUntil &&
                                         AiCore.VecDistSq(in board.LastSmokeTargetPos, in chargeTarget) <= 28.0f * 28.0f;
                    bool blindSmokeBlocksCharge = AiCore.IsBlindSmokePathHighRisk(
                        ldrH,
                        leaderPos,
                        chargeTarget,
                        now,
                        isEscapingHazardOrRetreating: false,
                        isDesperateOvertimeOrGyokusai: isTrueGyokusai || isDesperateCap,
                        currentKnownHarm: 0f,
                        out _);
                    if (blindSmokeBlocksCharge)
                    {
                        hasSmokeCover = false;
                        hasChargeTarget = false;
                    }
                    if (hasSmokeCover)
                        chargeCost *= 0.68f;

                    bool enemyPinned = board.HasActiveThreat && board.IsThreatBeingPinned(now);
                    if (enemyPinned)
                        chargeCost *= 0.80f;

                    float targetDistNow = AiCore.VecDist(in leaderPos, in chargeTarget);
                    if (chTheater.IsOpenDesertOrSteppeMap && !hasSmokeCover && !isTrueGyokusai && !isDesperateCap && targetDistNow > 20.0f)
                        chargeCost *= 1.65f;

                    bool localTwoToOneOdds = board.NearbyFriendlyCount42m >= AiCore.MaxInt(4, board.NearbyEnemyCount42m * 2);
                    bool hasTacticalJustification = isTrueGyokusai || isDesperateCap || hasSmokeCover || enemyPinned || localTwoToOneOdds || now < board.BarrageSurgeUntil;

                    if (board.NetDirective == SquadNetDirective.Hammer_WideFlankEnvelopment && targetDistNow <= 26.0f)
                        chargeCost *= 0.86f;

                    if (!isDesperateCap && leaderSupp >= 42.0f && !isTrueGyokusai)
                        chargeCost *= 1.55f;

                    if (hasChargeTarget && hasTacticalJustification && chargeCost < bestCost)
                    {
                        bestCost = chargeCost;
                        bestAction = 1;
                    }
                }
            }

            // 2. Evaluate Covert Hold-Fire (sq.SetHoldFireOrder) — Stealth Hammer Envelopments, Tactician Infiltration, Ambush Doctrines
            if (!sq.HoldFire &&
                !sq.InChargeTime() &&
                !sq.IsEnemyAwareOfThisSquad &&
                !_garrisonAssignedObjectiveBySquad.ContainsKey(sqPtr) &&
                !(board.IsDefendingObjective && distToObj <= 55.0f) &&
                leaderSupp < 5.0f &&
                !leader.isBleeding &&
                board.AliveMemberCount >= 3 &&
                distToThreat > 42.0f &&
                distToObj > 40.0f &&
                (distToThreat <= 135.0f || distToObj <= 135.0f) &&
                now >= board.NextAiCovertOrderTime)
            {
                bool wantStealthFlank = t2Directive == EmergentEngine.Tier2SquadDirective.HammerFlank ||
                                        board.NetDirective == SquadNetDirective.Hammer_WideFlankEnvelopment;
                bool wantTacticianInfil = leaderPers == SoldierPersonality.Leader_Tactician && !board.IsDefendingObjective;
                bool wantDoctrineAmbush = profile.PreferAmbushWhenAlone && !board.IsConnectedToRadioNet && board.IsDefendingObjective;

                bool isLowVis = AiCore.IsLowVisibilityForStealth();
                float minApproachDist = AiCore.Min(distToThreat, distToObj);
                if (CommandAndHqPolicy.ShouldAllowAiCovertHoldFire(
                        board.IsConnectedToRadioNet,
                        board.IsDefendingObjective,
                        now < board.CutoffLinkUpUntil,
                        wantStealthFlank,
                        wantTacticianInfil,
                        profile.PreferAmbushWhenAlone,
                        isLowVis,
                        minApproachDist))
                {
                    float covertCost = 1.26f * profile.FlankMoveCostMult;
                    if (wantStealthFlank) covertCost *= 0.72f;
                    if (wantTacticianInfil) covertCost *= 0.76f;
                    if (wantDoctrineAmbush) covertCost *= 0.80f;
                    if (leaderPers == SoldierPersonality.Leader_Spearhead) covertCost *= 1.20f;
                    if (board.IsDefendingObjective && board.ObjectiveCaptureProgress >= 0.25f) covertCost *= 2.50f;

                    if (covertCost < bestCost)
                    {
                        bestCost = covertCost;
                        bestAction = 2;
                    }
                }
            }

            // 3. Evaluate Follow Column (sq.FollowLeader) — Fast Unengaged Rear-Echelon Approach (> 115m Out of Contact)
            if ((sq.order == Order.defend ||
                 (sq.order == Order.attackFromSide &&
                  board.NetDirective != SquadNetDirective.Hammer_WideFlankEnvelopment &&
                  !AiCore.TryResolveSquadActiveFlankWaypoint(sq, now, out _, out _))) &&
                !sq.InChargeTime() &&
                !board.HasActiveThreat &&
                !sq.IsEnemyAwareOfThisSquad &&
                !board.IsDefendingObjective &&
                !_garrisonAssignedObjectiveBySquad.ContainsKey(sqPtr) &&
                distToObj >= 115.0f &&
                distToObj < 9000.0f &&
                leaderSupp < 2.0f &&
                now >= board.NextAiFollowOrderTime &&
                AreMajorityOfSquadFollowersNearLeader(sq, leader, leaderPos, 28.0f))
            {
                const float followCost = 0.86f;
                if (followCost < bestCost)
                {
                    bestCost = followCost;
                    bestAction = 3;
                }
            }

            // 4. Evaluate Fighting Withdrawal / Regroup (sq.HoldArea + Smoke + 'Retreat!')
            if (ModCompat.IsEnabled(VisionConfig.EnableTacticalRetreatsAndRegroup, CompatYieldFlags.TacticalRetreatsAndRegroup) &&
                !sq.InChargeTime() &&
                board.HasActiveThreat &&
                distToThreat <= 68.0f &&
                !AiCore.IsOnBridgeOrNarrowCrossing(leaderPos) &&
                !(board.IsDefendingObjective && (distToObj <= 32.0f || board.IsObjectiveTickingAgainstUs(now) || board.ObjectiveCaptureProgress >= 0.15f)) &&
                !(board.IsInvaderFaction && board.TicketRatio01 <= 0.18f) &&
                now >= board.NextAiSquadRetreatTime)
            {
                Vehicle closeThreatTank = (board.ThreatIsArmor && !ReferenceEquals(board.PrimaryTarget, null) && board.PrimaryTarget.Pointer != IntPtr.Zero)
                    ? board.PrimaryTarget.TryCast<Vehicle>()
                    : null;
                bool noAtAgainstCloseTank =
                    board.ThreatIsArmor &&
                    !board.SquadHasAntiTank &&
                    distToThreat <= 42.0f &&
                    (!AiCore.IsUnityAlive(closeThreatTank) || IsTankThreateningPosition(closeThreatTank, leaderPos, 52.0f));
                bool isAmphibBeachInv = !board.IsDefendingObjective && AiCore.IsAmphibiousBeachheadInvader(AiCore.GetCachedFaction(leader), leaderPos);
                bool suppressBeachWithdrawal = CoverAndStancePolicy.ShouldSuppressRearwardFallback(true, isAmphibBeachInv, noAtAgainstCloseTank);
                bool fanaticalNoRetreat = (isTrueGyokusai && !noAtAgainstCloseTank) || suppressBeachWithdrawal;

                if (!fanaticalNoRetreat)
                {
                    bool netWithdrawal = t2Directive == EmergentEngine.Tier2SquadDirective.LocalFallback ||
                                         activeT3Lever == EmergentEngine.Tier3NetLever.AuthorizeWithdraw ||
                                         board.NetDirective == SquadNetDirective.Regroup_SectorWithdrawal;
                    bool mauledRemnant = board.AliveMemberCount <= 2 &&
                                         leaderSupp >= 22.0f &&
                                         board.NearbyEnemyCount42m > board.NearbyFriendlyCount42m;
                    bool pinnedAndOverwhelmed = board.AliveMemberCount <= 3 &&
                                                leaderSupp >= 38.0f &&
                                                board.NearbyEnemyCount42m >= board.NearbyFriendlyCount42m + 4;

                    if ((netWithdrawal || noAtAgainstCloseTank || mauledRemnant || pinnedAndOverwhelmed) &&
                        TryComputeTacticalFallbackPosition(leader, sq, leaderPos, board.ThreatPosition, 24.0f, 44.0f, out retreatRallyPos))
                    {
                        float retreatCost = (netWithdrawal || noAtAgainstCloseTank) ? 0.52f : 0.72f;
                        if (leaderPers == SoldierPersonality.Leader_OldGuard) retreatCost *= 0.80f;
                        else if (leaderPers == SoldierPersonality.Leader_Tactician) retreatCost *= 0.88f;
                        else if (leaderPers == SoldierPersonality.Leader_Spearhead) retreatCost *= 1.18f;

                        if (retreatCost < bestCost)
                        {
                            bestCost = retreatCost;
                            bestAction = 4;
                        }
                    }
                }
            }

            if (bestAction == 1)
            {
                if (!syncOnline || AiCore.TryConsumeBotRpcBudget(0.45f))
                {
                    if (board.IsAiCovertHoldFireActive)
                    {
                        board.IsAiCovertHoldFireActive = false;
                        board.AiCovertHoldFireExpireTime = 0f;
                        try { sq.SetHoldFireOrder(false, false, false, syncOnline); } catch { }
                    }
                    board.AiFollowColumnUntil = 0f;

                    try
                    {
                        RecordPreChargeUnmountedBayonets(sq);
                        sq.Charge(chargeTarget, 15.0f);
                        MarkModMountedBayonetsAfterCharge(sq, now);
                        if (sq.timed_order_end < now + 14.0f)
                            sq.timed_order_end = now + 14.0f;
                    }
                    catch { }

                    board.IsAiChargeOrdered = true;
                    board.AiChargeBaselineDeaths = board.DecayedRecentDeaths;
                    board.NextAiSquadChargeTime = now + 62.0f;
                    issuedSquadCoverOrderThisTick = true;
                    GoapPlansExecutedCount++;

                    if (VisionConfig.DebugLogging.Value)
                    {
                        AiCore.LogDebug(
                            "SquadCharge",
                            $"{leaderFac} {leaderPers} ordered Charge! on '{sq.squadName}' (cost:{bestCost:F2}, capProg:{board.ObjectiveCaptureProgress:F2}, dist:{AiCore.VecDist(in leaderPos, in chargeTarget):F0}m).",
                            3.0f);
                    }
                }
            }
            else if (bestAction == 2)
            {
                if (!syncOnline || AiCore.TryConsumeBotRpcBudget(0.40f))
                {
                    try
                    {
                        sq.SetHoldFireOrder(true, false, true, syncOnline);
                        board.IsAiCovertHoldFireActive = true;
                        board.AiCovertHoldFireExpireTime = now + 20.0f;
                    }
                    catch { }

                    board.NextAiCovertOrderTime = now + 38.0f;
                    issuedSquadCoverOrderThisTick = true;
                    GoapPlansExecutedCount++;

                    if (VisionConfig.DebugLogging.Value)
                    {
                        AiCore.LogDebug(
                            "SquadCovert",
                            $"{leaderFac} {leaderPers} ordered Covert Hold-Fire on '{sq.squadName}' (cost:{bestCost:F2}, directive:{t2Directive}).",
                            3.0f);
                    }
                }
            }
            else if (bestAction == 3)
            {
                if (!syncOnline || AiCore.TryConsumeBotRpcBudget(0.40f))
                {
                    try
                    {
                        sq.FollowLeader(false);
                        sq.timed_order_end = now + 12.0f;
                        board.AiFollowColumnUntil = now + 12.0f;
                    }
                    catch { }

                    board.NextAiFollowOrderTime = now + 32.0f;
                    issuedSquadCoverOrderThisTick = true;
                    GoapPlansExecutedCount++;
                }
            }
            else if (bestAction == 4)
            {
                if (!syncOnline || AiCore.TryConsumeBotRpcBudget(0.45f))
                {
                    if (board.IsAiCovertHoldFireActive)
                    {
                        board.IsAiCovertHoldFireActive = false;
                        board.AiCovertHoldFireExpireTime = 0f;
                        try { sq.SetHoldFireOrder(false, false, false, syncOnline); } catch { }
                    }
                    board.AiFollowColumnUntil = 0f;

                    TryPopSquadRetreatSmoke(sq, leader, ref board, now);
                    TrySayTacticalVoice(leader, sq, VoiceManager.VoiceClip.timeToRetreat, 0.05f);

                    try
                    {
                        sq.HoldArea(retreatRallyPos, 14.0f, false);
                        sq.timed_order_end = now + 17.0f;
                    }
                    catch { }

                    board.AiSquadRetreatUntil = now + 17.0f;
                    board.NextAiSquadRetreatTime = now + 48.0f;
                    issuedSquadCoverOrderThisTick = true;
                    TacticalRetreatsCount++;
                    GoapPlansExecutedCount++;
                    BotActionTrace.RecordEvent(leader, BotTraceEventKind.SquadRetreat, board.ThreatIsArmor ? "squad_withdraw_armor" : "squad_withdraw_mauled", distToThreat);

                    if (VisionConfig.DebugLogging.Value)
                    {
                        AiCore.LogDebug(
                            "SquadRetreat",
                            $"{leaderFac} {leaderPers} ordered Fighting Withdrawal / Regroup on '{sq.squadName}' (alive:{board.AliveMemberCount}, armor:{board.ThreatIsArmor}, rallyDist:{AiCore.VecDist(in leaderPos, in retreatRallyPos):F0}m).",
                            3.0f);
                    }
                }
            }
        }

        private static float _nextPlayerTier3RadioTime;

        internal static string DescribeTier3LeverForRadio(EmergentEngine.Tier3NetLever lever)
        {
            switch (lever)
            {
                case EmergentEngine.Tier3NetLever.FireBrigade:
                    return "Defense buckling \u2014 reinforce threatened sector";
                case EmergentEngine.Tier3NetLever.ArtilleryHE:
                    return "Heavy enemy resistance \u2014 artillery HE prep requested";
                case EmergentEngine.Tier3NetLever.SmokeBarrage:
                    return "Heavy fire across line \u2014 smoke & maneuver";
                case EmergentEngine.Tier3NetLever.MassAssault:
                    return "Enemy line softening \u2014 press the assault";
                case EmergentEngine.Tier3NetLever.ShiftAxisFlank:
                    return "Flank stalled \u2014 shifting attack axis";
                case EmergentEngine.Tier3NetLever.TankDispatch:
                case EmergentEngine.Tier3NetLever.ArmorInfantryPair:
                    return "Combined arms push \u2014 armor-infantry linkup";
                case EmergentEngine.Tier3NetLever.CasVector:
                    return "Strongpoint spotted \u2014 CAS airstrike vectoring";
                case EmergentEngine.Tier3NetLever.AtCounterRoute:
                    return "Enemy armor active \u2014 AT teams rotating to intercept";
                case EmergentEngine.Tier3NetLever.AuthorizeWithdraw:
                    return "Forward element pinned \u2014 authorized fighting withdrawal";
                case EmergentEngine.Tier3NetLever.AnvilAssign:
                    return "Fixing enemy front \u2014 Anvil pin & Hammer flank";
                case EmergentEngine.Tier3NetLever.HoldAndFormUp:
                    return "Consolidating line before next push";
                case EmergentEngine.Tier3NetLever.SectorDesperationBias:
                    return "Critical sector pressure \u2014 all squads push cap";
                default:
                    return "Standard objective push";
            }
        }

        private static void TryBroadcastTier3ShiftToVanillaCoopClients(
            string faction,
            EmergentEngine.Tier3NetLever newLever)
        {
            if (VisionConfig.EnableCoopVanillaHqRadioChat == null ||
                !VisionConfig.EnableCoopVanillaHqRadioChat.Value ||
                !VisionConfig.EnableRadiomanIntelNet.Value ||
                !AiCore.IsInMultiplayerRoom() ||
                !AiCore.IsMasterClient())
            {
                return;
            }

            if (newLever == EmergentEngine.Tier3NetLever.None ||
                newLever == EmergentEngine.Tier3NetLever.HoldAndFormUp)
            {
                return;
            }

            AiCore.EnsureWorldSnapshot();
            int sqCount = AiCore.WorldSquadCount;
            if (sqCount <= 0)
                return;

            string msg = $"[HQ Radio] {DescribeTier3LeverForRadio(newLever)}";
            var squads = AiCore.WorldSquads;
            for (int i = 0; i < sqCount; i++)
            {
                ref AiCore.SquadSnapshot snap = ref squads[i];
                if (snap.Ptr == IntPtr.Zero || snap.Ref == null || !snap.IsPlayerInSquad || !snap.LeaderIsAlive)
                    continue;
                if (!AiCore.AreSameSideFactions(faction, snap.Faction))
                    continue;
                if (!HasLiveRadioOrRelayLink(snap.Ref))
                    continue;

                var units = snap.Ref.units;
                int uCount = units != null ? units.Count : 0;
                for (int u = 0; u < uCount; u++)
                {
                    Soldier s = units[u];
                    if (s == null || !s.IsAlive || AiCore.IsLocalPlayerSoldier(s) || !AiCore.IsAnyHumanPlayerSoldier(s))
                        continue;

                    SyncSoldier syn = s.soldierSyncher;
                    if (syn == null || syn.OwnSyncher)
                        continue;

                    Photon.Realtime.Player remPlayer = syn.Controller ?? syn.Owner;
                    if (remPlayer == null || remPlayer.IsLocal || AiCore.IsPhotonPlayerConfirmedModded(remPlayer))
                        continue;

                    AiCore.SendTargetedVanillaChatMessage(remPlayer, msg, minPlayerInterval: 45.0f);
                }
            }
        }

        internal static void NotifyPlayerSquadLeaderOfTier3Shift(
            string faction,
            EmergentEngine.Tier3NetLever newLever,
            Vector3 focusPos,
            bool hasFocusPos,
            float now)
        {
            if (!VisionConfig.EnableMod.Value || !VisionConfig.EnableRadiomanIntelNet.Value || string.IsNullOrEmpty(faction))
                return;

            TryBroadcastTier3ShiftToVanillaCoopClients(faction, newLever);

            if (now < _nextPlayerTier3RadioTime - 60.0f)
                _nextPlayerTier3RadioTime = 0f;

            if (now < _nextPlayerTier3RadioTime || now < _nextPlayerHqOrderAllowedTime)
                return;

            if (newLever != EmergentEngine.Tier3NetLever.ShiftAxisFlank &&
                newLever != EmergentEngine.Tier3NetLever.FireBrigade &&
                newLever != EmergentEngine.Tier3NetLever.SmokeBarrage &&
                newLever != EmergentEngine.Tier3NetLever.MassAssault)
            {
                return;
            }

            Soldier lp = Soldier.CurrentControlledSoldierOrNull();
            if (lp == null || !lp.IsAlive || lp.IsInjured || lp.HasSurrended() || lp.transform == null || !lp.IsSquadLeader())
                return;

            if (!AiCore.AreSameSideFactions(faction, lp.faction))
                return;

            Squad lpSq = lp.joinedSquad;
            if (lpSq == null || lpSq.Pointer == IntPtr.Zero || !HasLiveRadioOrRelayLink(lpSq))
                return;

            if (newLever == EmergentEngine.Tier3NetLever.ShiftAxisFlank &&
                hasFocusPos &&
                !lp.IsOnVehicle() &&
                !TryGetActivePendingPlayerHqOrder(out _) &&
                !IsFlankBalkedByPlayer(focusPos, now))
            {
                Vector3 lpPos = lp.transform.position;
                Vector3 flatToFocus = focusPos - lpPos;
                flatToFocus.y = 0f;
                float dSq = flatToFocus.sqrMagnitude;
                if (dSq >= 30.0f * 30.0f && dSq <= 220.0f * 220.0f)
                {
                    float dist = Mathf.Sqrt(dSq);
                    Vector3 axisDir = flatToFocus / dist;
                    Vector3 perpRight = new Vector3(axisDir.z, 0f, -axisDir.x);
                    Vector3 flankDir = (axisDir * 0.65f + perpRight * 0.76f).normalized;
                    string bearing = AiCore.FormatRelativeBearingAndDistance(lpPos, focusPos);

                    PostPendingPlayerHqOrder(
                        lpSq,
                        PendingHqOrderKind.TacticalFlank,
                        targetObj: null,
                        targetTask: null,
                        worldPos: focusPos,
                        flankDir: flankDir,
                        isAttackObjective: true,
                        shortActionLabel: $"Flank MIA ({bearing})",
                        toastLabel: $"Flank Overrun ({bearing}) \u2014 Shift Axis",
                        mapBadgeText: "[HQ]",
                        durationSeconds: 45.0f);
                    _nextPlayerTier3RadioTime = now + 45.0f;
                    return;
                }
            }

            if (TryGetActivePendingPlayerHqOrder(out _))
                return;

            string msg;
            switch (newLever)
            {
                case EmergentEngine.Tier3NetLever.FireBrigade:
                    msg = "HQ Command Net: Defense buckling \u2014 reinforce threatened point";
                    break;
                case EmergentEngine.Tier3NetLever.SmokeBarrage:
                    msg = "HQ Command Net: Heavy fire across line \u2014 smoke & maneuver";
                    break;
                case EmergentEngine.Tier3NetLever.MassAssault:
                    msg = "HQ Command Net: Enemy defense softening \u2014 press the assault";
                    break;
                default:
                    msg = "HQ Command Net: Friendly element MIA \u2014 shift attack axis";
                    break;
            }

            AiCore.TryShowLocalPlayerRadioHint(
                lpSq,
                msg,
                requireLeader: true,
                minInterval: 18.0f,
                notifyRemoteVanillaSquadmates: false);
            _nextPlayerTier3RadioTime = now + 45.0f;
            _nextPlayerHqOrderAllowedTime = Mathf.Max(_nextPlayerHqOrderAllowedTime, now + 20.0f);
        }

        internal static void ExecuteEmergentTeamNetManeuvers(
            List<Squad> connectedInfantrySquads,
            List<Squad> activeVehicleAnvils,
            EmergentEngine.Tier3NetLever side0Lever,
            EmergentEngine.Tier3NetLever side1Lever,
            float now,
            ref bool issuedSquadCoverOrderThisTick)
        {
            bool syncOnline = Photon.Pun.PhotonNetwork.InRoom;
            int infCount = connectedInfantrySquads.Count;

            // Execute active Tier 3 fire-support levers (ArtilleryHE / SmokeBarrage) on an engaged AI squad
            for (int sideIdx = 0; sideIdx < 2; sideIdx++)
            {
                EmergentEngine.Tier3NetLever lev = sideIdx == 0 ? side0Lever : side1Lever;
                if (lev != EmergentEngine.Tier3NetLever.ArtilleryHE &&
                    lev != EmergentEngine.Tier3NetLever.SmokeBarrage &&
                    lev != EmergentEngine.Tier3NetLever.FireBrigade &&
                    lev != EmergentEngine.Tier3NetLever.AtCounterRoute)
                    continue;

                for (int i = 0; i < infCount; i++)
                {
                    Squad sq = connectedInfantrySquads[i];
                    if (sq == null || sq.Pointer == IntPtr.Zero || AiCore.HasAnyHumanPlayerInSquad(sq))
                        continue;
                    Soldier ldr = sq.Leader;
                    if (ldr == null || !ldr.IsAlive || !AiCore.IsLocallyOwnedBot(ldr) || string.IsNullOrEmpty(ldr.faction))
                        continue;

                    int sqSide = EmergentRuntimeBridge.ResolveSideIndex(ldr.faction);
                    if (sqSide != sideIdx)
                        continue;

                    if (_squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard b) && b.HasActiveThreat)
                    {
                        TryTriggerSquadRadioSupport(sq, ldr);
                        break;
                    }
                }
            }

            if (infCount == 0 && activeVehicleAnvils.Count == 0)
                return;

            // 1A. Vehicle/Tank Anvil + Infantry Hammer (Combined-Arms Flank)
            for (int v = 0; v < activeVehicleAnvils.Count; v++)
            {
                Squad vehSq = activeVehicleAnvils[v];
                if (vehSq == null || vehSq.Pointer == IntPtr.Zero)
                    continue;
                if (!_squadBlackboards.TryGetValue(vehSq.Pointer, out SquadBlackboard vehBoard) || !vehBoard.HasActiveThreat)
                    continue;

                Soldier vehLeader = vehSq.Leader;
                if (vehLeader == null || !vehLeader.IsAlive || vehLeader.transform == null || string.IsNullOrEmpty(vehLeader.faction))
                    continue;

                Vector3 vehPos = vehLeader.transform.position;
                Vector3 threatPos = vehBoard.ThreatPosition;
                Vector3 vehToThreat = threatPos - vehPos;
                vehToThreat.y = 0f;
                float vehDist = vehToThreat.magnitude;
                if (vehDist < 18f || vehDist > 180f)
                    continue;

                Vector3 axisDir = vehToThreat / vehDist;
                Vector3 perpRight = new Vector3(axisDir.z, 0f, -axisDir.x);
                IntPtr vehTaskPtr = vehSq.currentTask != null ? vehSq.currentTask.Pointer : IntPtr.Zero;

                Squad bestHammerSq = FindBestAvailableHammerSquad(connectedInfantrySquads, -1, vehSq.Pointer, vehLeader.faction, vehTaskPtr, threatPos, 115f, now);
                if (bestHammerSq != null)
                {
                    Soldier hammerLeader = bestHammerSq.Leader;
                    if (!issuedSquadCoverOrderThisTick &&
                        hammerLeader != null &&
                        hammerLeader.transform != null)
                    {
                        Vector3 hammerPos = hammerLeader.transform.position;
                        int prefSide = Vector3.Dot(hammerPos - vehPos, perpRight) >= 0f ? 1 : -1;
                        if (TrySelectSafeFlankDirection(hammerPos, axisDir, perpRight, threatPos, 0.55f, 0.835f, prefSide, out Vector3 flankDir, out int chosenSide) &&
                            (!syncOnline || AiCore.TryConsumeBotRpcBudget(0.45f)))
                        {
                            try
                            {
                                bestHammerSq.AttackFromSide(flankDir, threatPos, 20.0f);
                                bestHammerSq.timed_order_end = Mathf.Max(bestHammerSq.timed_order_end, now + 22.0f);
                                issuedSquadCoverOrderThisTick = true;
                            }
                            catch { }

                            if (_squadBlackboards.TryGetValue(bestHammerSq.Pointer, out SquadBlackboard hBoard))
                            {
                                hBoard.NetDirective = SquadNetDirective.Hammer_WideFlankEnvelopment;
                                hBoard.NetDirectiveExpireTime = now + 24.0f;
                                hBoard.NetDirectiveTargetPos = threatPos;
                                hBoard.NextHammerOrderTime = now + 26.0f;
                                IntPtr bTaskPtr = bestHammerSq.currentTask != null ? bestHammerSq.currentTask.Pointer : IntPtr.Zero;
                                RecordPersistentFlankCorridor(ref hBoard, bTaskPtr, (sbyte)chosenSide, hammerPos, threatPos, perpRight, now);
                                _squadBlackboards[bestHammerSq.Pointer] = hBoard;
                            }
                            ConsumeInitialHqSpawnBriefingIfNoRadio(bestHammerSq);
                            GoapPinAndFlankCount++;

                            if (vehSq.IsPlayerInSquad() && HasLiveRadioOrRelayLink(vehSq))
                            {
                                string infLabel = AiCore.FormatInfantrySupportCallsign(bestHammerSq, vehPos);
                                AiCore.TryShowLocalPlayerRadioHint(
                                    vehSq,
                                    $"Command Net: {infLabel} flanking enemy contact to support your position",
                                    requireLeader: false,
                                    minInterval: 20.0f);
                            }
                        }
                    }
                }

                TryOfferPlayerHammerFlankOrder(vehLeader.faction, vehSq.Pointer, vehTaskPtr, vehPos, threatPos, axisDir, perpRight, now);
            }

            if (infCount == 0)
                return;

            // 1B. Infantry Anvil + Infantry Hammer
            for (int i = 0; i < infCount; i++)
            {
                Squad anvilSq = connectedInfantrySquads[i];
                if (anvilSq == null || anvilSq.Pointer == IntPtr.Zero || IsSquadActivelyRetreating(anvilSq.Pointer, now))
                    continue;

                if (!_squadBlackboards.TryGetValue(anvilSq.Pointer, out SquadBlackboard anvilBoard) || !anvilBoard.HasActiveThreat)
                    continue;

                if (anvilBoard.NetDirective != SquadNetDirective.Anvil_PinAndCallSupport)
                    continue;

                Soldier anvilLeader = anvilSq.Leader;
                if (anvilLeader == null || !anvilLeader.IsAlive || anvilLeader.transform == null || string.IsNullOrEmpty(anvilLeader.faction))
                    continue;

                Vector3 anvilPos = anvilLeader.transform.position;
                Vector3 threatPos = anvilBoard.ThreatPosition;
                Vector3 anvilToThreat = threatPos - anvilPos;
                anvilToThreat.y = 0f;
                float anvilDist = anvilToThreat.magnitude;
                if (anvilDist < 18f || anvilDist > 160f)
                    continue;

                Vector3 axisDir = anvilToThreat / anvilDist;
                Vector3 perpRight = new Vector3(axisDir.z, 0f, -axisDir.x);
                IntPtr anvilTaskPtr = anvilSq.currentTask != null ? anvilSq.currentTask.Pointer : IntPtr.Zero;

                Squad bestHammerSq = FindBestAvailableHammerSquad(connectedInfantrySquads, i, anvilSq.Pointer, anvilLeader.faction, anvilTaskPtr, threatPos, 105f, now);
                if (bestHammerSq != null)
                {
                    Soldier hammerLeader = bestHammerSq.Leader;
                    if (!issuedSquadCoverOrderThisTick &&
                        hammerLeader != null &&
                        hammerLeader.transform != null)
                    {
                        Vector3 hammerPos = hammerLeader.transform.position;
                        int prefSide = Vector3.Dot(hammerPos - anvilPos, perpRight) >= 0f ? 1 : -1;
                        if (TrySelectSafeFlankDirection(hammerPos, axisDir, perpRight, threatPos, 0.55f, 0.835f, prefSide, out Vector3 flankDir, out int chosenSide) &&
                            (!syncOnline || AiCore.TryConsumeBotRpcBudget(0.45f)))
                        {
                            try
                            {
                                bestHammerSq.AttackFromSide(flankDir, threatPos, 20.0f);
                                bestHammerSq.timed_order_end = Mathf.Max(bestHammerSq.timed_order_end, now + 22.0f);
                                issuedSquadCoverOrderThisTick = true;
                            }
                            catch { }

                            if (_squadBlackboards.TryGetValue(bestHammerSq.Pointer, out SquadBlackboard hBoard))
                            {
                                hBoard.NetDirective = SquadNetDirective.Hammer_WideFlankEnvelopment;
                                hBoard.NetDirectiveExpireTime = now + 24.0f;
                                hBoard.NetDirectiveTargetPos = threatPos;
                                hBoard.NextHammerOrderTime = now + 26.0f;
                                IntPtr bTaskPtr = bestHammerSq.currentTask != null ? bestHammerSq.currentTask.Pointer : IntPtr.Zero;
                                RecordPersistentFlankCorridor(ref hBoard, bTaskPtr, (sbyte)chosenSide, hammerPos, threatPos, perpRight, now);
                                _squadBlackboards[bestHammerSq.Pointer] = hBoard;
                            }
                            ConsumeInitialHqSpawnBriefingIfNoRadio(bestHammerSq);
                            GoapPinAndFlankCount++;
                        }
                    }
                }

                TryOfferPlayerHammerFlankOrder(anvilLeader.faction, anvilSq.Pointer, anvilTaskPtr, anvilPos, threatPos, axisDir, perpRight, now);
            }

            // 2. Multi-Squad Objective Pincers (swing additional unengaged attacking squads onto left/right AttackFromSide arcs)
            if (issuedSquadCoverOrderThisTick || infCount < 2)
                return;

            for (int i = 0; i < infCount && !issuedSquadCoverOrderThisTick; i++)
            {
                Squad sq = connectedInfantrySquads[i];
                if (sq == null || sq.Pointer == IntPtr.Zero || sq.currentTask == null || sq.currentTask.Pointer == IntPtr.Zero)
                    continue;
                if (IsSquadActivelyRetreating(sq.Pointer, now) || AiCore.HasAnyHumanPlayerInSquad(sq) || _garrisonAssignedObjectiveBySquad.ContainsKey(sq.Pointer))
                    continue;

                if (!_squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard board))
                    continue;
                if (board.IsDefendingObjective || board.HasActiveThreat || now < board.NetDirectiveExpireTime || now < board.PincerOrderedUntil || now < board.NextHammerOrderTime)
                    continue;

                Soldier leader = sq.Leader;
                if (leader == null || !leader.IsAlive || leader.transform == null || !AiCore.IsLocallyOwnedBot(leader))
                    continue;
                if (leader.Params != null && (!leader.Params.canGiveOrders || !leader.Params.canMove))
                    continue;

                IntPtr taskPtr = sq.currentTask.Pointer;
                Vector3 taskPos = sq.currentTask.GetTaskDestination();
                Vector3 toTask = taskPos - leader.transform.position;
                toTask.y = 0f;
                float distToTask = toTask.magnitude;
                if (distToTask < 55f || distToTask > 175f)
                    continue;

                // Count how many connected same-faction squads earlier in the list share this objective task
                int earlierSameTaskCount = 0;
                for (int prev = 0; prev < i; prev++)
                {
                    Squad pSq = connectedInfantrySquads[prev];
                    if (pSq == null || pSq.Pointer == IntPtr.Zero || pSq.currentTask == null || pSq.currentTask.Pointer != taskPtr)
                        continue;
                    Soldier pLdr = pSq.Leader;
                    if (pLdr != null && AiCore.AreSameSideFactions(leader.faction, pLdr.faction))
                        earlierSameTaskCount++;
                }

                if (earlierSameTaskCount <= 0)
                {
                    ConsumeInitialHqSpawnBriefingIfNoRadio(sq);
                    continue;
                }

                FactionCommandProfile pincerProfile = GetFactionCommandProfile(leader.faction);
                Vector3 axisDir = toTask / distToTask;
                Vector3 perpRight = new Vector3(axisDir.z, 0f, -axisDir.x);
                int prefPincerSide = (earlierSameTaskCount % 2 == 1) ? -1 : 1;
                float latBias = pincerProfile.FlankLateralBias;
                float fwdBias = Mathf.Sqrt(Mathf.Max(0.1f, 1f - latBias * latBias));
                Vector3 pincerLdrPos = leader.transform.position;
                if (TrySelectSafeFlankDirection(pincerLdrPos, axisDir, perpRight, taskPos, fwdBias, latBias, prefPincerSide, out Vector3 pincerFlankDir, out int chosenPincerSide) &&
                    (!syncOnline || AiCore.TryConsumeBotRpcBudget(0.45f)))
                {
                    try
                    {
                        sq.AttackFromSide(pincerFlankDir, taskPos, 22.0f);
                        sq.timed_order_end = Mathf.Max(sq.timed_order_end, now + 22.0f);
                        issuedSquadCoverOrderThisTick = true;
                    }
                    catch { }

                    board.NetDirective = SquadNetDirective.Hammer_WideFlankEnvelopment;
                    board.NetDirectiveExpireTime = now + 24.0f;
                    board.NetDirectiveTargetPos = taskPos;
                    board.PincerOrderedTaskPtr = taskPtr;
                    board.PincerOrderedUntil = now + 28.0f;
                    board.NextHammerOrderTime = now + 28.0f;
                    RecordPersistentFlankCorridor(ref board, taskPtr, (sbyte)chosenPincerSide, pincerLdrPos, taskPos, perpRight, now);
                    _squadBlackboards[sq.Pointer] = board;
                    ConsumeInitialHqSpawnBriefingIfNoRadio(sq);
                    GoapPinAndFlankCount++;
                }
            }
        }

        private static bool TryFindNearestFriendlyRelaySquad(
            IntPtr selfSqPtr,
            string faction,
            Vector3 fromPos,
            float maxDist,
            out Vector3 relayPos,
            out float relayDist,
            bool excludeGarrisoned = false)
        {
            relayPos = Vector3.zero;
            relayDist = float.MaxValue;
            AiCore.EnsureWorldSnapshot();

            float bestSq = maxDist * maxDist;
            bool found = false;
            var squads = AiCore.WorldSquads;
            int count = AiCore.WorldSquadCount;
            for (int i = 0; i < count; i++)
            {
                ref AiCore.SquadSnapshot snap = ref squads[i];
                if (snap.Ptr == IntPtr.Zero || snap.Ptr == selfSqPtr || !snap.LeaderIsAlive || snap.RefOnPlane)
                    continue;
                if (excludeGarrisoned && _garrisonAssignedObjectiveBySquad.ContainsKey(snap.Ptr))
                    continue;
                if (!(snap.HasIntrinsicRadio || snap.LeaderOnGroundVehicle))
                    continue;
                if (!AiCore.AreSameSideFactions(faction, snap.Faction))
                    continue;

                float dSq = (snap.RefPos - fromPos).sqrMagnitude;
                if (dSq <= bestSq)
                {
                    bestSq = dSq;
                    relayPos = snap.RefPos;
                    found = true;
                }
            }

            if (found)
                relayDist = Mathf.Sqrt(bestSq);
            return found;
        }

        private static IntPtr _suppressVanillaAttackHoldFireSquadPtr;

        public struct LeaderAttackOrderState
        {
            public bool RestoreChargeSquad;
            public bool ClearSuppressHoldFire;
        }

        [HarmonyPatch(typeof(Squad), nameof(Squad.Leader_OrderAttackCurrentTask))]
        [CompatDomain(CompatYieldFlags.TacticalRetreatsAndRegroup)]
        public static class Squad_Leader_OrderAttackCurrentTask_Patch
        {
            public static bool Prefix(Squad __instance, Soldier __0, out LeaderAttackOrderState __state)
            {
                __state = default;
                if (__instance == null ||
                    __instance.Pointer == IntPtr.Zero ||
                    __0 == null ||
                    __0.Pointer == IntPtr.Zero ||
                    __instance.currentTask == null ||
                    __instance.currentTask.Pointer == IntPtr.Zero ||
                    __0.transform == null)
                {
                    return false;
                }

                if (!VisionConfig.EnableMod.Value)
                {
                    return true;
                }

                // Keep AI SL move order aligned with active Battle Hardened HQ flank corridor or garrison hold
                // instead of letting vanilla Leader_OrderAttackCurrentTask roll a conflicting random +-45 deg flank.
                if (!AiCore.IsAnyHumanPlayerSoldier(__0) &&
                    !AiCore.IsSoldierInVehicleOrTransition(__0) &&
                    AiCore.IsLocallyOwnedBot(__0))
                {
                    if (AiCore.HasAnyHumanPlayerInSquad(__instance) &&
                        _garrisonAssignedObjectiveBySquad.TryGetValue(__instance.Pointer, out IntPtr gPtr) &&
                        gPtr == __instance.currentTask.Pointer)
                    {
                        __instance.HoldArea(__instance.currentTask.GetTaskDestination(), Mathf.Max(10.0f, __instance.currentTask.GetTaskAreaRadius()), false);
                        return false;
                    }

                    if (_squadBlackboards.TryGetValue(__instance.Pointer, out SquadBlackboard bFlk) &&
                        bFlk.HasPersistentFlankCorridor &&
                        Time.time < bFlk.FlankCorridorExpireTime &&
                        bFlk.FlankCorridorTaskPtr == __instance.currentTask.Pointer)
                    {
                        Vector3 toTgt = bFlk.FlankCorridorTargetPos - __0.transform.position;
                        toTgt.y = 0f;
                        if (toTgt.sqrMagnitude > 24.0f * 24.0f)
                        {
                            Vector3 axisDir = toTgt.normalized;
                            Vector3 perpRight = new Vector3(axisDir.z, 0f, -axisDir.x);
                            float fBias = GetFactionCommandProfile(AiCore.GetCachedFaction(__0)).FlankLateralBias;
                            float fFwd = Mathf.Sqrt(Mathf.Max(0.1f, 1f - fBias * fBias));
                            float fLat = bFlk.FlankCorridorSideSign * fBias;
                            Vector3 alignedDir = (axisDir * fFwd + perpRight * fLat).normalized;
                            __instance.AttackFromSide(alignedDir, bFlk.FlankCorridorTargetPos, 20.0f);
                            return false;
                        }
                    }
                }

                if (!__instance.HoldFire &&
                    !AiCore.HasAnyHumanPlayerInSquad(__instance) &&
                    !AiCore.IsSquadOwnedOrOccupiedByRemoteHuman(__instance))
                {
                    _suppressVanillaAttackHoldFireSquadPtr = __instance.Pointer;
                    __state.ClearSuppressHoldFire = true;
                }

                if (!ModCompat.IsEnabled(VisionConfig.EnableCoordinatedChargeDiscipline, CompatYieldFlags.TacticalRetreatsAndRegroup))
                {
                    return true;
                }

                if (!__instance.isChargeSquad ||
                    AiCore.IsSoldierInVehicleOrTransition(__0) ||
                    !AiCore.IsLocallyOwnedBot(__0) ||
                    AiCore.HasAnyHumanPlayerInSquad(__instance))
                {
                    return true;
                }

                int aliveMembers = 0;
                var units = __instance.units;
                if (units != null)
                {
                    int uCount = units.Count;
                    for (int i = 0; i < uCount; i++)
                    {
                        Soldier u = units[i];
                        if (u != null && u.IsAlive && !u.HasSurrended())
                            aliveMembers++;
                    }
                }

                Vector3 leaderPos = __0.transform.position;
                float distToObj = Vector3.Distance(leaderPos, __instance.currentTask.GetTaskDestination());
                int nearby25m = aliveMembers;
                if (_squadBlackboards.TryGetValue(__instance.Pointer, out SquadBlackboard b) && b.NearbyFriendlyCount25m > aliveMembers)
                    nearby25m = b.NearbyFriendlyCount25m;

                bool leaderAlive = AiCore.IsAliveFast(__0);
                bool massOk = HasCoordinatedChargeWaveMass(aliveMembers, nearby25m, leaderAlive, isVanillaChargeSquad: true, distToObj);
                bool cohesive = AreMajorityOfSquadFollowersNearLeader(__instance, __0, leaderPos, 22.0f);

                if (!massOk || (aliveMembers >= 2 && !cohesive))
                {
                    __instance.isChargeSquad = false;
                    __state.RestoreChargeSquad = true;
                    SoloBanzaisPreventedCount++;
                }

                return true;
            }

            public static void Postfix(Squad __instance, LeaderAttackOrderState __state)
            {
                if (__state.ClearSuppressHoldFire && (__instance == null || _suppressVanillaAttackHoldFireSquadPtr == __instance.Pointer))
                    _suppressVanillaAttackHoldFireSquadPtr = IntPtr.Zero;
                if (__state.RestoreChargeSquad && __instance != null)
                    __instance.isChargeSquad = true;
            }
        }

        [HarmonyPatch(typeof(Squad), nameof(Squad.SetHoldFireOrder))]
        public static class Squad_SetHoldFireOrder_Patch
        {
            public static bool Prefix(Squad __instance, bool __0, bool __1, bool __2, bool __3)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null || __instance.Pointer == IntPtr.Zero)
                        return true;

                    if (__0 && __instance.Pointer == _suppressVanillaAttackHoldFireSquadPtr)
                    {
                        _suppressVanillaAttackHoldFireSquadPtr = IntPtr.Zero;
                        return false;
                    }

                    if (!__instance.HoldFire || __0 || __1 || !__2 || !__3)
                        return true;

                    if (!AiCore.HasAnyHumanPlayerInSquad(__instance) || AiCore.IsSquadOwnedOrOccupiedByRemoteHuman(__instance))
                        return true;

                    bool aiCovertActive = _squadBlackboards.TryGetValue(__instance.Pointer, out SquadBlackboard b) && b.IsAiCovertHoldFireActive;
                    if (aiCovertActive || AiCore.IsSquadActivelyChargingFast(__instance, Time.time) || __instance.isChargeSquad || __instance.IsEnemyAwareOfThisSquad)
                        return true;

                    bool anyCompromised = false;
                    bool pointBlankUnder12m = false;
                    float now = Time.time;
                    var units = __instance.units;
                    int uCount = units != null ? units.Count : 0;
                    for (int i = 0; i < uCount; i++)
                    {
                        Soldier u = units[i];
                        if (u == null || !u.IsAlive)
                            continue;
                        if (u.isBleeding || u.GetSuppressionValue() >= 18.0f)
                        {
                            anyCompromised = true;
                            break;
                        }
                        if (AiCore.TryGetSoldierHandles(u.Pointer, out var uh) &&
                            now < uh.Vision.UnderFireUntil &&
                            uh.Vision.UnderFireStartedAt > 0f &&
                            (now - uh.Vision.UnderFireStartedAt) <= 3.0f)
                        {
                            anyCompromised = true;
                            break;
                        }
                        SoldierAI uAi = u.aiController;
                        if (uAi != null &&
                            AiCore.TryResolveVisibleTargetFast(uAi, out _, out _, out _, out _) &&
                            u.transform != null &&
                            AiCore.TryGetVisibleTargetCenterFast(uAi, out Vector3 visPos) &&
                            (visPos - u.transform.position).sqrMagnitude < 12.0f * 12.0f)
                        {
                            pointBlankUnder12m = true;
                            break;
                        }
                    }

                    if (CombatAndSupportPolicy.ShouldBlockAutoHoldFireCancel(
                            currentlyHoldFire: true,
                            setEnabled: __0,
                            isHumanSquad: true,
                            isAiCovertHoldFireActive: false,
                            playOrderAnim: __1,
                            playOrderVoice: __2,
                            syncOnline: __3,
                            isEnemyAwareOfSquad: false,
                            anyMemberUnderDirectFireOrBleeding: anyCompromised,
                            hasPointBlankEnemyUnder12m: pointBlankUnder12m))
                    {
                        return false;
                    }
                }
                catch { }
                return true;
            }
        }

        [HarmonyPatch(typeof(Squad), nameof(Squad.TryAssignRadioOrder))]
        public static class Squad_TryAssignRadioOrder_Patch
        {
            public static bool Prefix(Squad __instance, SoldierAI __0, Soldier __1)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null || __instance.Pointer == IntPtr.Zero)
                        return true;

                    if (__instance.RadioRequestActive() && __instance.RadioRequestIsExplosiveArtillery)
                    {
                        Soldier rm = __instance.GetRadioman();
                        bool isHumanSq = AiCore.HasAnyHumanPlayerInSquad(__instance) ||
                                         AiCore.IsSquadOwnedOrOccupiedByRemoteHuman(__instance) ||
                                         (rm != null && AiCore.IsAnyHumanPlayerSoldier(rm));
                        if (!isHumanSq && (__1 == null || AiCore.IsLocallyOwnedBot(__1)))
                        {
                            string fac = __1 != null ? AiCore.GetCachedFaction(__1) : (rm != null ? AiCore.GetCachedFaction(rm) : string.Empty);
                            if (!string.IsNullOrEmpty(fac) &&
                                AiCore.IsIndirectFireImpactDangerClose(fac, __instance.radioRequestPosition, IntPtr.Zero, 38.0f, 45.0f))
                            {
                                __instance.CancelRadioRequest();
                                FriendlyFirePrevented++;
                                return false;
                            }
                        }
                    }
                }
                catch { }
                return true;
            }
        }

        [HarmonyPatch(typeof(Squad), nameof(Squad.GiveRadioRequest))]
        [CompatDomain(CompatYieldFlags.AiArtilleryFactionCooldown)]
        [CompatDomain(CompatYieldFlags.CombinedArmsPrioritySupport)]
        public static class Squad_GiveRadioRequest_Patch
        {
            [HarmonyPriority(Priority.High)]
            public static bool Prefix(Squad __instance, ref Vector3 __0, RadioRequest __1, bool __2)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null || __instance.Pointer == IntPtr.Zero)
                        return true;

                    if (__1 == RadioRequest.tankSupport)
                    {
                        if (!ModCompat.IsEnabled(VisionConfig.EnableArmorObjectiveStandoff, CompatYieldFlags.CombinedArmsPrioritySupport))
                            return true;

                        bool isHumanTankSq = AiCore.HasAnyHumanPlayerInSquad(__instance) || AiCore.IsSquadOwnedOrOccupiedByRemoteHuman(__instance);
                        Soldier tankLeader = __instance.Leader;
                        if (isHumanTankSq || tankLeader == null || tankLeader.Pointer == IntPtr.Zero || !AiCore.IsLocallyOwnedBot(tankLeader))
                            return true;

                        string tankFac = AiCore.GetCachedFaction(tankLeader);
                        if (string.IsNullOrEmpty(tankFac) || !AiCore.IsAsymmetricDefender(tankFac))
                            return true;

                        SquadTask curTask = __instance.currentTask;
                        bool hasTask = curTask != null && curTask.Pointer != IntPtr.Zero;
                        bool isDefendingObj = false;
                        Vector3 anchorPos;
                        float anchorRadius;
                        if (hasTask)
                        {
                            BattleData bd = null;
                            try { bd = BattleManager.GetCurrentBattleData(); } catch { }
                            AiCore.EvaluateSquadTaskForFaction(
                                curTask,
                                tankFac,
                                bd,
                                _garrisonAssignedObjectiveBySquad.ContainsKey(__instance.Pointer),
                                out isDefendingObj,
                                out _);
                            anchorPos = curTask.GetTaskDestination();
                            anchorRadius = Mathf.Clamp(curTask.GetTaskAreaRadius(), 14.0f, 45.0f);
                        }
                        else
                        {
                            Transform ldrTr = tankLeader.transform;
                            if (ldrTr == null)
                                return true;
                            anchorPos = ldrTr.position;
                            anchorRadius = 25.0f;
                        }

                        CommandAndHqPolicy.DefenderTankSupportDecision dec = CommandAndHqPolicy.EvaluateDefenderTankSupportPlacement(
                            isHumanSquad: false,
                            isAsymmetricDefender: true,
                            hasObjectiveTask: hasTask,
                            isDefendingHeldObjective: isDefendingObj,
                            anchorX: anchorPos.x,
                            anchorZ: anchorPos.z,
                            anchorRadius: anchorRadius,
                            reqX: __0.x,
                            reqZ: __0.z,
                            out float clampedX,
                            out float clampedZ);

                        if (dec == CommandAndHqPolicy.DefenderTankSupportDecision.RejectTooFar)
                        {
                            if (VisionConfig.DebugLogging.Value)
                            {
                                float dxR = __0.x - anchorPos.x;
                                float dzR = __0.z - anchorPos.z;
                                float reqDist = Mathf.Sqrt(dxR * dxR + dzR * dzR);
                                AiCore.LogDebug(
                                    "DefenderTankSupport",
                                    $"Blocked overextended defender tankSupport ({tankFac}) {reqDist:F0}m from defended anchor.",
                                    2.0f);
                            }
                            return false;
                        }

                        if (dec == CommandAndHqPolicy.DefenderTankSupportDecision.ClampToDefensiveLine)
                        {
                            float dxO = __0.x - anchorPos.x;
                            float dzO = __0.z - anchorPos.z;
                            float origDist = Mathf.Sqrt(dxO * dxO + dzO * dzO);
                            float clampedY = anchorPos.y;
                            if (Physics.Raycast(
                                    AiCore.Vec3(clampedX, Mathf.Max(anchorPos.y, __0.y) + 25.0f, clampedZ),
                                    AiCore.VecDown,
                                    out RaycastHit groundHit,
                                    80.0f,
                                    AiCore.GetSolidEnvironmentMask(),
                                    QueryTriggerInteraction.Ignore) &&
                                groundHit.normal.y >= 0.55f)
                            {
                                clampedY = groundHit.point.y;
                            }

                            __0 = AiCore.Vec3(clampedX, clampedY, clampedZ);
                            if (VisionConfig.DebugLogging.Value)
                            {
                                float dxN = clampedX - anchorPos.x;
                                float dzN = clampedZ - anchorPos.z;
                                float newDist = Mathf.Sqrt(dxN * dxN + dzN * dzN);
                                AiCore.LogDebug(
                                    "DefenderTankSupport",
                                    $"Clamped defender tankSupport ({tankFac}) from {origDist:F0}m -> {newDist:F0}m of defended anchor.",
                                    2.0f);
                            }
                        }
                        return true;
                    }

                    bool isExplosive = __1 == RadioRequest.artilleryHE || __1 == RadioRequest.artilleryAPHE;
                    bool isSmokeArty = __1 == RadioRequest.artillerySmoke;
                    if (!isExplosive && !isSmokeArty)
                        return true;

                    bool isHumanSq = AiCore.HasAnyHumanPlayerInSquad(__instance) || AiCore.IsSquadOwnedOrOccupiedByRemoteHuman(__instance);
                    Soldier leader = __instance.Leader;
                    if (isHumanSq || leader == null || !AiCore.IsLocallyOwnedBot(leader))
                        return true;

                    string fac = AiCore.GetCachedFaction(leader);
                    int sideIdx = EmergentRuntimeBridge.ResolveSideIndex(fac);
                    float now = Time.time;
                    bool artyCdYielded = ModCompat.IsYielded(CompatYieldFlags.AiArtilleryFactionCooldown);
                    float cooldownMult = AiCore.GetTacticalIntensityModifiersForFaction(fac).ArtilleryCooldownMult;
                    float cooldownSec = artyCdYielded
                        ? 0f
                        : (VisionConfig.AiArtilleryFactionCooldownSeconds != null
                            ? Mathf.Max(0f, VisionConfig.AiArtilleryFactionCooldownSeconds.Value)
                            : 75.0f);
                    if (cooldownSec > 0f)
                        cooldownSec *= cooldownMult;

                    if (isSmokeArty)
                    {
                        float smokeCooldownSec = artyCdYielded ? 0f : 60.0f * cooldownMult;
                        bool smokeNearTarget = AiCore.IsPointInsideSmoke(__0);
                        bool tier3WantsHe = EmergentRuntimeBridge.GetActiveTier3LeverForSide(sideIdx) == EmergentEngine.Tier3NetLever.ArtilleryHE;
                        bool heReadyForTarget = false;
                        if (tier3WantsHe && !smokeNearTarget)
                        {
                            bool dangerCloseForHe = !string.IsNullOrEmpty(fac) &&
                                                    AiCore.IsIndirectFireImpactDangerClose(fac, __0, IntPtr.Zero, 45.0f, 55.0f);
                            bool highValForHe = !dangerCloseForHe && HasHighValueArtilleryTargetNear(fac, __0);
                            heReadyForTarget = CommandAndHqPolicy.EvaluateAiExplosiveArtilleryGate(
                                isHumanSquad: false,
                                isExplosiveArtillery: true,
                                now: now,
                                lastSideArtyTime: _lastAiExplosiveArtilleryTime[sideIdx],
                                factionCooldownSec: cooldownSec,
                                isDangerClose: dangerCloseForHe,
                                meetsTargetValueGate: highValForHe);
                        }

                        if (!CommandAndHqPolicy.EvaluateAiSmokeArtilleryGate(
                                isHumanSquad: false,
                                isSmokeArtillery: true,
                                now: now,
                                lastSideSmokeTime: _lastAiSmokeArtilleryTime[sideIdx],
                                smokeCooldownSec: smokeCooldownSec,
                                tier3WantsExplosiveHe: tier3WantsHe,
                                heReadyForHighValueTarget: heReadyForTarget,
                                smokeAlreadyActiveNearTarget: smokeNearTarget))
                        {
                            return false;
                        }
                        return true;
                    }

                    bool dangerClose = !string.IsNullOrEmpty(fac) &&
                                       AiCore.IsIndirectFireImpactDangerClose(fac, __0, IntPtr.Zero, 45.0f, 55.0f);
                    bool highValue = !dangerClose && HasHighValueArtilleryTargetNear(fac, __0);

                    if (!CommandAndHqPolicy.EvaluateAiExplosiveArtilleryGate(
                            isHumanSquad: false,
                            isExplosiveArtillery: true,
                            now: now,
                            lastSideArtyTime: _lastAiExplosiveArtilleryTime[sideIdx],
                            factionCooldownSec: cooldownSec,
                            isDangerClose: dangerClose,
                            meetsTargetValueGate: highValue))
                    {
                        if (dangerClose)
                            FriendlyFirePrevented++;
                        return false;
                    }
                }
                catch { }
                return true;
            }

            public static void Postfix(Squad __instance, Vector3 __0, RadioRequest __1, bool __2, bool __runOriginal)
            {
                try
                {
                    if (!__runOriginal || !VisionConfig.EnableMod.Value || __instance == null || __instance.Pointer == IntPtr.Zero)
                        return;

                    bool isExplosive = __1 == RadioRequest.artilleryHE || __1 == RadioRequest.artilleryAPHE;
                    bool isSmokeArty = __1 == RadioRequest.artillerySmoke;
                    if ((!isExplosive && !isSmokeArty) || !__instance.RadioRequestActive())
                        return;

                    if (AiCore.HasAnyHumanPlayerInSquad(__instance) || AiCore.IsSquadOwnedOrOccupiedByRemoteHuman(__instance))
                        return;

                    Soldier leader = __instance.Leader;
                    if (leader == null || !AiCore.IsLocallyOwnedBot(leader))
                        return;

                    float now = Time.time;
                    int sideIdx = EmergentRuntimeBridge.ResolveSideIndex(AiCore.GetCachedFaction(leader));
                    if (isSmokeArty)
                    {
                        _lastAiSmokeArtilleryTime[sideIdx] = now;
                    }
                    else
                    {
                        _lastAiExplosiveArtilleryTime[sideIdx] = now;
                        __instance.radioRequestEnd = Mathf.Min(__instance.radioRequestEnd, now + 28.0f);
                    }
                }
                catch { }
            }
        }

        internal static bool IsSquadActivelyDefendingHeldObjective(Squad sq, string faction)
        {
            bool isAsymDef = !string.IsNullOrEmpty(faction) && AiCore.IsAsymmetricDefender(faction);
            if (sq == null || sq.Pointer == IntPtr.Zero)
                return isAsymDef;

            bool isOrderDefend = sq.order == Order.defend;
            bool isGarrisonAssigned = _garrisonAssignedObjectiveBySquad.TryGetValue(sq.Pointer, out IntPtr garPtr) &&
                                      AiCore.GetRawSquadCurrentTaskPtr(sq) == garPtr;
            bool hasActiveObjTask = false;
            bool isDefendingObj = false;
            if (_squadBlackboards.TryGetValue(sq.Pointer, out SquadBlackboard b))
            {
                hasActiveObjTask = b.HasActiveObjectiveTask;
                isDefendingObj = b.IsDefendingObjective;
            }

            return CoverAndStancePolicy.IsActivelyDefendingHeldPosition(
                isAsymDef,
                isOrderDefend,
                isGarrisonAssigned,
                hasActiveObjTask,
                isDefendingObj);
        }
    }
}
