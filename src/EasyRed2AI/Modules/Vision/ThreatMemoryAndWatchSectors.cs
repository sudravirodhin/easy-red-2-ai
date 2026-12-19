using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BepInEx.Unity.IL2CPP.Hook;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    public static partial class VeteranAndTacticsPatches
    {
        internal struct WatchWindowCache
        {
            public Vector3 Pos;
            public float BaseAngleDeg;
            public Vector3 ResultDir;
            public Vector3 SecondaryDir;
            public bool IsWideOpen;
            public float ExpireTime;
        }

        internal struct ThreatSectorCache
        {
            public float ExpireTime;
            public Vector3 WatchDir;
            public bool HasActiveContact;
        }

        internal struct LocalCalloutRecord
        {
            public Vector3 EnemyPos;
            public float ExpireTime;
        }

        internal struct LastKnownTargetInfo
        {
            public Spottable Target;
            public Vector3 LastSeenPos;
            public float LastSeenTime;
            public bool WasInfantry;
        }

        internal struct CornerPieState
        {
            public float NextRefreshTime;
            public bool IsPieing;
            public bool RaiseRifle;
            public bool HasVerifiedCorner;
            public Vector3 PieLookDir;
            public Vector3 CachedNode0;
            public Vector3 CachedNode1;
        }

        internal struct StationaryWatchState
        {
            public float NextEvalTime;
            public bool HasWatchDir;
            public Vector3 WatchDir;
        }

        internal struct CoverEyeBlockState
        {
            public IntPtr CoverPtr;
            public SoldierPose Pose;
            public float ExpireTime;
            public bool Blocked;
        }

        public static int CornerPiesExecutedCount;

        // =====================================================================
        // Helpers: Under-Fire Attacker Tracking (Host + Co-op Remote Clients)
        // =====================================================================
        internal static void ResolveAttackerFromShooter(
            Soldier shooter,
            Vector3 fallbackOriginPos,
            out Spottable attacker,
            out Vector3 fromPos,
            out string shooterFaction)
        {
            if (shooter != null && shooter.Pointer != IntPtr.Zero && AiCore.IsAliveFast(shooter))
            {
                AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(shooter);
                shooterFaction = sh != null ? AiCore.GetCachedFaction(sh, AiCore.FastTime) : AiCore.GetCachedFaction(shooter);
                if (AiCore.IsOnVehicleFast(shooter))
                {
                    Vehicle sv = shooter.GetCurrentVehicle();
                    if (sv != null && sv.Pointer != IntPtr.Zero)
                    {
                        AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(sv);
                        attacker = AiCore.GetCachedSpottable(vh);
                        Transform svTr = (vh != null && AiCore.IsUnityAlive(vh.Tr)) ? vh.Tr : sv.transform;
                        fromPos = AiCore.IsUnityAlive(svTr)
                            ? AiCore.FastGetPosition(svTr)
                            : (sh != null && AiCore.IsUnityAlive(sh.Tr) ? AiCore.GetCachedPosition(sh, AiCore.FastFrameCount) : fallbackOriginPos);
                        return;
                    }
                }

                attacker = AiCore.GetCachedSpottable(sh);
                fromPos = (sh != null && AiCore.IsUnityAlive(sh.Tr)) ? AiCore.GetCachedPosition(sh, AiCore.FastFrameCount) : fallbackOriginPos;
                return;
            }

            attacker = null;
            fromPos = fallbackOriginPos;
            shooterFaction = null;
        }

        internal static void RecordSoldierUnderFire(
            Soldier victim,
            Soldier rawShooter,
            Spottable attacker,
            Vector3 fromPos,
            bool directHit,
            float now,
            int suppressOverride = -1)
        {
            if (victim == null ||
                victim.Pointer == IntPtr.Zero ||
                !victim.IsAlive ||
                !AiCore.IsLocallyOwnedBot(victim) ||
                AiCore.IsSoldierInVehicleOrTransition(victim) ||
                victim.HasSurrended())
            {
                return;
            }

            AiCore.SoldierFastHandles vh = AiCore.GetOrCreateSoldierHandles(victim);
            if (vh == null)
                return;

            bool freshUnderFire = now >= vh.Vision.UnderFireUntil;
            if (freshUnderFire || vh.Vision.UnderFireStartedAt <= 0f || now < vh.Vision.UnderFireStartedAt)
                vh.Vision.UnderFireStartedAt = now;

            vh.Vision.UnderFireAttacker = attacker;
            vh.Vision.UnderFireAttackerPtr = attacker != null ? attacker.Pointer : IntPtr.Zero;
            vh.Vision.UnderFireFromPos = fromPos;
            vh.Vision.UnderFireUntil = Mathf.Max(vh.Vision.UnderFireUntil, now + (directHit ? 7.0f : 5.0f));

            // Immediately invalidate stale sector/watch caches so the bot snaps onto incoming fire next tick.
            vh.Vision.ThreatSector.ExpireTime = 0f;
            vh.Vision.StationaryWatch.NextEvalTime = 0f;

            AiCore.RefreshAlertnessWithoutRaisingGun(victim, 12.0f);

            float fromDistSq = vh.Tr != null ? (fromPos - vh.Tr.position).sqrMagnitude : 9999f;
            bool closeAmbush = fromDistSq <= 32.0f * 32.0f;

            // Bypass vanilla Projectile.SuppressBots' global 0.5s battle-wide cooldown when suppressed by bullets,
            // and gate suppress_time_end on close/direct hits so native Suppress() doesn't lock body rotation or RPC-sync a multi-second cringe to vanilla clients.
            if (now >= vh.Vision.NextIncomingFireSuppressTime)
            {
                vh.Vision.NextIncomingFireSuppressTime = now + (directHit ? 0.55f : 0.75f);
                float savedSuppressEnd = victim.suppress_time_end;
                if (closeAmbush || directHit)
                    victim.suppress_time_end = now + 10.0f;
                int suppAmt = suppressOverride >= 0 ? suppressOverride : (directHit ? 28 : 16);
                victim.Suppress(suppAmt, rawShooter);
                if (closeAmbush || directHit)
                    victim.suppress_time_end = savedSuppressEnd;
            }

            if (vh.Ai != null)
            {
                IntPtr visPtr = AiCore.GetRawVisibleTargetPtr(vh.Ai);
                bool hasVis = visPtr != IntPtr.Zero;
                bool alreadyTargeting = hasVis && vh.Vision.UnderFireAttackerPtr != IntPtr.Zero && visPtr == vh.Vision.UnderFireAttackerPtr;
                bool isFireBlocked = now < vh.Combat.FFBlockedUntil || now < vh.Stance.WallBlockedUntil;
                float incomingDist = fromDistSq < 9998f ? Mathf.Sqrt(fromDistSq) : 999f;
                float curTgtDist = hasVis && vh.Ai.distFromTarget > 0.1f ? vh.Ai.distFromTarget : 999f;
                if (VisionAcousticsPolicy.ShouldEnqueueUnderFireWake(
                        hasVis,
                        alreadyTargeting,
                        isFireBlocked,
                        directHit,
                        incomingDist,
                        curTgtDist,
                        now,
                        vh.Vision.LastProximityWakeTime))
                {
                    float vet01 = GetVeterancy01(victim);
                    float baseWake = directHit ? Mathf.Lerp(0.18f, 0.10f, vet01) : Mathf.Lerp(0.32f, 0.18f, vet01);
                    float jitter = (AiCore.GetDeterministicHash(vh.Ptr, 313) & 15) * 0.012f;
                    AiCore.EnqueueUrgentUnderFireWake(vh, now + baseWake + jitter);
                    if (hasVis)
                    {
                        vh.Vision.LastProximityWakeTime = now;
                        AiCore.TotalCqbTargetSwitchWakes++;
                    }
                }
            }
        }

        internal static void RecordVehicleUnderFire(
            Vehicle veh,
            Spottable attacker,
            Vector3 fromPos,
            bool isHeavy,
            float now)
        {
            if (veh == null ||
                veh.Pointer == IntPtr.Zero ||
                veh.IsCoverDestroyed() ||
                !veh.CanFight())
            {
                return;
            }

            if (!AiCore.IsLocallyOwnedVehicle(veh) && !AiCore.IsAnyHumanPlayerInsideVehicle(veh))
                return;

            AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(veh);
            if (vh == null)
                return;

            IntPtr atkPtr = attacker != null ? attacker.Pointer : IntPtr.Zero;
            if (now >= vh.UnderFireUntil ||
                isHeavy ||
                !vh.UnderFireIsHeavy ||
                vh.UnderFireAttackerPtr == atkPtr)
            {
                vh.UnderFireAttacker = attacker;
                vh.UnderFireAttackerPtr = atkPtr;
                vh.UnderFireFromPos = fromPos;
                vh.UnderFireIsHeavy = isHeavy;
            }

            vh.UnderFireUntil = Mathf.Max(vh.UnderFireUntil, now + (vh.IsAir ? 9.5f : 8.0f));
            vh.LastDamageTime = now;
            vh.LastArmorCombatEventTime = now;
            vh.LastHazardPos = fromPos;

            if (now >= vh.NextUnderFireWakeTime)
            {
                vh.NextUnderFireWakeTime = now + 0.45f;
                var seats = veh.seats;
                if (seats != null)
                {
                    int sCount = seats.Length;
                    for (int s = 0; s < sCount; s++)
                    {
                        Seats seat = seats[s];
                        if (seat == null || !seat.hasTurret || seat.connectedTurret == null)
                            continue;

                        TurretAI tAi = seat.connectedTurret.autoPilot;
                        if (ReferenceEquals(tAi, null) || tAi == null)
                            _turretAiByTurretPtr.TryGetValue(seat.connectedTurret.Pointer, out tAi);

                        if (tAi != null && tAi.Pointer != IntPtr.Zero && tAi.nextRefreshTime > now + 0.30f)
                            tAi.nextRefreshTime = now + 0.30f;
                    }
                }
            }
        }

        internal static void NotifyProjectileImpactReaction(
            Corvostudio.Weapons.BulletInstance bullet,
            Vector3 hitDirection,
            BulletData bulletData,
            RaycastHit hit,
            Collider hitCol,
            in ColliderImpactEntry colMeta,
            Soldier shooter = null)
        {
            if (bullet == null || bulletData == null)
                return;

            if (hitCol == null || hitCol.Pointer == IntPtr.Zero)
                return;

            if (ReferenceEquals(shooter, null))
                shooter = bullet.shooter;
            if (ReferenceEquals(shooter, null) || shooter.Pointer == IntPtr.Zero)
                return;

            AiCore.SoldierFastHandles shooterH = AiCore.GetOrCreateSoldierHandles(shooter);
            if (shooterH == null || !AiCore.IsAliveFast(shooterH))
                return;

            float now = Time.time;
            bool isGenericEnvImpact = colMeta.IsTerrain ||
                                      ((ReferenceEquals(colMeta.VehiclePart, null) || colMeta.VehiclePart.Pointer == IntPtr.Zero) &&
                                       (ReferenceEquals(colMeta.BodyPart, null) || colMeta.BodyPart.Pointer == IntPtr.Zero));
            if (isGenericEnvImpact && now < shooterH.Vision.NextNearMissAlertTime)
                return;

            Vector3 fallbackFrom = hitDirection.sqrMagnitude > 0.0001f
                ? (hit.point - hitDirection.normalized * 60.0f)
                : hit.point;
            ResolveAttackerFromShooter(shooter, fallbackFrom, out Spottable attacker, out Vector3 fromPos, out string shooterFac);
            if (string.IsNullOrEmpty(shooterFac))
                return;

            bool isHeavy = AiCore.IsBulletHighCaliberFast(bulletData) ||
                           AiCore.IsBulletHeFast(bulletData) ||
                           AiCore.IsBulletFlakFast(bulletData) ||
                           bulletData.mmPenetration >= 12 ||
                           bulletData.caliber >= 12.5f;

            // Step A: Direct impact against a vehicle part or soldier body part (skip terrain colliders)
            IntPtr directHitFootPtr = IntPtr.Zero;
            if (!colMeta.IsTerrain)
            {
                VehicleDamagablePart vPart = colMeta.VehiclePart;
                if (vPart != null && vPart.Pointer != IntPtr.Zero)
                {
                    Vehicle hitVeh = vPart.rootVeh;
                    if (hitVeh == null || hitVeh.Pointer == IntPtr.Zero)
                        hitVeh = vPart.GetRootVehicle();

                    if (hitVeh != null && hitVeh.Pointer != IntPtr.Zero)
                    {
                        string vehFac = GetVehicleCrewFaction(hitVeh);
                        if (!string.IsNullOrEmpty(vehFac) && AiCore.AreEnemyFactions(shooterFac, vehFac))
                        {
                            RecordVehicleUnderFire(hitVeh, attacker, fromPos, isHeavy || hitVeh.IsAirVehicle(), now);
                        }
                    }
                    return;
                }

                BodyPart bPart = colMeta.BodyPart;
                if (bPart != null && bPart.Pointer != IntPtr.Zero && bPart.unit != null)
                {
                    Soldier hitSol = bPart.unit.TryCast<Soldier>();
                    if (hitSol != null && hitSol.Pointer != IntPtr.Zero)
                    {
                        AiCore.SoldierFastHandles hitSolH = AiCore.GetOrCreateSoldierHandles(hitSol);
                        if (hitSolH != null &&
                            AiCore.IsAliveFast(hitSolH) &&
                            AiCore.AreEnemyFactions(shooterFac, AiCore.GetCachedFaction(hitSolH, now)))
                        {
                            if (AiCore.IsOnVehicleFast(hitSol))
                            {
                                Vehicle sv = hitSol.GetCurrentVehicle();
                                if (sv != null && sv.Pointer != IntPtr.Zero)
                                    RecordVehicleUnderFire(sv, attacker, fromPos, isHeavy: true, now);
                                return;
                            }

                            RecordSoldierUnderFire(hitSol, shooter, attacker, fromPos, directHit: true, now);
                            directHitFootPtr = hitSol.Pointer;
                        }
                        else
                        {
                            return;
                        }
                    }
                    else
                    {
                        return;
                    }
                }
            }

            // Step B: Per-shooter throttled near-miss / companion alert using flat cached WorldSoldiers (zero allocations)
            float minNextAlert = directHitFootPtr != IntPtr.Zero
                ? (shooterH.Vision.NextNearMissAlertTime - 0.16f)
                : shooterH.Vision.NextNearMissAlertTime;
            if (now < minNextAlert)
                return;

            shooterH.Vision.NextNearMissAlertTime = now + 0.28f;

            int count = AiCore.WorldSoldierCount;
            if (count <= 0)
                return;

            var soldiers = AiCore.WorldSoldiers;
            Vector3 impactPos = hit.point;
            float rainBulletMult = VisionPatches.ComputeGunfireRainMaskMultiplier(AiCore.RainIntensity01);
            float footR = ((isHeavy || directHitFootPtr != IntPtr.Zero) ? 12.0f : 9.5f) * rainBulletMult;
            float footRadiusSq = footR * footR;
            float vehRadiusSq = isHeavy ? (11.0f * 11.0f) : (6.0f * 6.0f);
            int footAlerted = 0;
            int vehAlerted = 0;
            IntPtr lastVehPtr = IntPtr.Zero;

            for (int i = 0; i < count; i++)
            {
                ref AiCore.SoldierSnapshot snap = ref soldiers[i];
                if (snap.Ptr == directHitFootPtr ||
                    snap.IsPlayer ||
                    snap.HasSurrendered ||
                    string.IsNullOrEmpty(snap.Faction) ||
                    snap.Ref == null ||
                    snap.Ref.Pointer == IntPtr.Zero ||
                    !(snap.Handles != null ? AiCore.IsAliveFast(snap.Handles) : snap.Ref.IsAlive) ||
                    AiCore.AreSameSideFactions(shooterFac, snap.Faction))
                {
                    continue;
                }

                float dSq = (snap.Pos - impactPos).sqrMagnitude;
                if (!snap.IsOnVehicle)
                {
                    if (dSq <= footRadiusSq &&
                        footAlerted < 6 &&
                        snap.Handles != null &&
                        AiCore.IsLocallyOwnedBot(snap.Handles))
                    {
                        RecordSoldierUnderFire(snap.Ref, shooter, attacker, fromPos, directHit: false, now);
                        footAlerted++;
                    }
                }
                else if (dSq <= vehRadiusSq && vehAlerted < 2)
                {
                    Vehicle nearVeh = snap.Ref.GetCurrentVehicle();
                    if (nearVeh != null &&
                        nearVeh.Pointer != IntPtr.Zero &&
                        nearVeh.Pointer != lastVehPtr &&
                        !nearVeh.IsAirVehicle())
                    {
                        lastVehPtr = nearVeh.Pointer;
                        vehAlerted++;
                        RecordVehicleUnderFire(nearVeh, attacker, fromPos, isHeavy, now);
                    }
                }
            }
        }

        internal static void NotifyExplosionReactionOnSoldier(Soldier victim, Vector3 explosionPos, Soldier responsible, float blastRadius = 4.5f)
        {
            if (victim == null || victim.Pointer == IntPtr.Zero || !victim.IsAlive)
                return;

            ResolveAttackerFromShooter(responsible, explosionPos, out Spottable attacker, out Vector3 fromPos, out string shooterFac);
            if (!string.IsNullOrEmpty(shooterFac) && !AiCore.AreEnemyFactions(shooterFac, victim.faction))
                return;

            Transform vTr = victim.transform;
            float expDist = vTr != null ? Vector3.Distance(vTr.position, explosionPos) : -1f;
            bool blockedByCover = false;
            if (vTr != null && expDist > 0.6f)
            {
                Vector3 expOrigin = explosionPos + Vector3.up * 0.45f;
                Vector3 vicChest = vTr.position + Vector3.up * 0.85f;
                Vector3 toVic = vicChest - expOrigin;
                float len = toVic.magnitude;
                if (len > 0.6f &&
                    AiCore.RaycastEnvironment(expOrigin, toVic / len, len - 0.25f, vTr.root, out _))
                {
                    blockedByCover = true;
                }
            }

            int blastSupp = VisionAcousticsPolicy.ComputeBlastSuppressionAmount(28, expDist, blastRadius > 0.1f ? blastRadius : 4.5f, blockedByCover);
            if (!blockedByCover || blastSupp >= 18)
                EmergentRuntimeBridge.RecordLastHitContext(victim, 3, expDist, Time.time, VeteranAndTacticsPatches.ClassifyActiveExplosionDeathCause());
            RecordSoldierUnderFire(victim, responsible, attacker, fromPos, directHit: !blockedByCover, Time.time, blastSupp);
        }

        internal static void NotifyExplosionReactionOnVehicle(Vehicle veh, Vector3 explosionPos, Soldier responsible)
        {
            if (veh == null || veh.Pointer == IntPtr.Zero)
                return;

            ResolveAttackerFromShooter(responsible, explosionPos, out Spottable attacker, out Vector3 fromPos, out string shooterFac);
            string vehFac = GetVehicleCrewFaction(veh);
            if (!string.IsNullOrEmpty(shooterFac) && (string.IsNullOrEmpty(vehFac) || !AiCore.AreEnemyFactions(shooterFac, vehFac)))
                return;

            RecordVehicleUnderFire(veh, attacker, fromPos, isHeavy: true, Time.time);
        }

        // =====================================================================
        // Helper: Local Contact Callouts (15m) & Last-Known Target Memory
        // =====================================================================
        internal static void RecordAndBroadcastVisualContact(Soldier spotter, Spottable visibleEnemy)
        {
            AiCore.SoldierFastHandles spotterH = AiCore.GetOrCreateSoldierHandles(spotter);
            if (spotterH == null || spotterH.Tr == null ||
                !AiCore.TryResolveSpottableFast(visibleEnemy, out AiCore.SoldierFastHandles enemySolH, out AiCore.VehicleFastHandles enemyVehH))
            {
                return;
            }

            if ((enemyVehH != null && enemyVehH.IsAir) || (enemySolH == null && enemyVehH == null && visibleEnemy.IsAirVehicle()))
                return;

            Soldier enemySoldier = enemySolH != null ? enemySolH.Ref : null;
            if (enemySoldier != null && enemySoldier.IsOnVehicle())
            {
                AiCore.VehicleFastHandles evH = AiCore.GetOrCreateVehicleHandles(enemySoldier.GetCurrentVehicle());
                if (evH != null && evH.IsAir)
                    return;
            }

            IntPtr spotterPtr = spotterH.Ptr;
            Vector3 enemyPos = visibleEnemy.GetCenterOfUnit();
            float now = Time.time;

            if (VisionConfig.EnableLastKnownSuppression.Value)
            {
                bool isWheeledOrTank = enemyVehH != null ? enemyVehH.IsWheeledOrTank : (enemySolH == null && visibleEnemy.IsWheeledVehicleOrTank());
                spotterH.Vision.LastKnownTarget = new LastKnownTargetInfo
                {
                    Target = visibleEnemy,
                    LastSeenPos = enemyPos,
                    LastSeenTime = now,
                    WasInfantry = !isWheeledOrTank
                };
            }

            if (!VisionConfig.EnableLocalContactCallouts.Value)
                return;

            if (now < spotterH.Vision.NextSpotterCalloutTime)
                return;

            bool isMpWithPlayers = AiCore.IsMultiplayerWithRemotePlayers();
            spotterH.Vision.NextSpotterCalloutTime = now + (isMpWithPlayers ? 4.25f : 2.50f);

            Vector3 spotterPos = spotterH.Tr.position;
            string myFaction = AiCore.GetCachedFaction(spotterH, now);
            const float calloutRadiusSq = 15.0f * 15.0f;
            int sharedWith = 0;

            Squad mySquad = spotter.joinedSquad;
            if (mySquad != null && mySquad.units != null)
            {
                var units = mySquad.units;
                int c = units.Count;
                for (int i = 0; i < c; i++)
                {
                    Soldier ally = units[i];
                    if (ReferenceEquals(ally, null) || ally == null || !ally.IsAlive || ally.Pointer == spotterPtr || AiCore.IsAnyHumanPlayerSoldier(ally) || ally.IsOnVehicle())
                        continue;

                    AiCore.SoldierFastHandles allyH = AiCore.GetOrCreateSoldierHandles(ally);
                    if (allyH != null && allyH.Tr != null && (allyH.Tr.position - spotterPos).sqrMagnitude <= calloutRadiusSq)
                    {
                        allyH.Vision.LocalCallout = new LocalCalloutRecord
                        {
                            EnemyPos = enemyPos,
                            ExpireTime = now + 5.5f
                        };
                        AiCore.RefreshAlertnessWithoutRaisingGun(ally, 12f);
                        sharedWith++;
                    }
                }
            }

            if (!isMpWithPlayers && sharedWith == 0)
            {
                AiCore.EnsureWorldSnapshot();
                int sqCount = AiCore.WorldSquadCount;
                if (sqCount > 0)
                {
                    IntPtr mySqPtr = mySquad != null ? mySquad.Pointer : IntPtr.Zero;
                    var squads = AiCore.WorldSquads;
                    var soldiers = AiCore.WorldSoldiers;

                    for (int s = 0; s < sqCount; s++)
                    {
                        ref AiCore.SquadSnapshot sqSnap = ref squads[s];
                        if (sqSnap.Ptr == mySqPtr || sqSnap.UnitCount == 0 || sqSnap.Faction != myFaction)
                            continue;

                        if ((sqSnap.RefPos - spotterPos).sqrMagnitude > 36f * 36f)
                            continue;

                        int end = sqSnap.UnitStartIndex + sqSnap.UnitCount;
                        for (int i = sqSnap.UnitStartIndex; i < end; i++)
                        {
                            ref AiCore.SoldierSnapshot allySnap = ref soldiers[i];
                            if (allySnap.Ptr == spotterPtr || allySnap.IsPlayer || allySnap.IsOnVehicle)
                                continue;

                            if ((allySnap.Pos - spotterPos).sqrMagnitude <= calloutRadiusSq)
                            {
                                Soldier ally = allySnap.Ref;
                                if (ally == null || !ally.IsAlive)
                                    continue;

                                if (allySnap.Handles != null)
                                {
                                    allySnap.Handles.Vision.LocalCallout = new LocalCalloutRecord
                                    {
                                        EnemyPos = enemyPos,
                                        ExpireTime = now + 5.5f
                                    };
                                }
                                AiCore.RefreshAlertnessWithoutRaisingGun(ally, 12f);
                                sharedWith++;
                            }
                        }
                    }
                }
            }

            if (sharedWith > 0)
            {
                LocalCalloutsSharedCount += sharedWith;
                if (enemyVehH != null && enemyVehH.IsWheeledOrTank && !enemyVehH.IsAir)
                    TryEmitVehicleContactCallout(spotter, mySquad, enemyVehH, enemyPos, now, 0.15f);
                if (VisionConfig.DebugLogging.Value)
                {
                    AiCore.LogDebug("LocalCallout", $"{spotter.faction} soldier shared visual contact with {sharedWith} allies within 15m.");
                }
            }
        }

        internal static bool TryEmitVehicleContactCallout(
            Soldier speaker,
            Squad sq,
            AiCore.VehicleFastHandles vehH,
            Vector3 vehPos,
            float now,
            float delay = 0.15f)
        {
            if (vehH == null || !vehH.IsWheeledOrTank || vehH.IsAir)
                return false;

            float movedSq = vehH.LastContactCalloutTime > 0f
                ? (vehPos - vehH.LastContactCalloutPos).sqrMagnitude
                : float.MaxValue;
            if (!CommandAndHqPolicy.ShouldEmitVehicleContactCallout(now, vehH.LastContactCalloutTime, movedSq, 25.0f, 30.0f))
                return false;

            vehH.LastContactCalloutPos = vehPos;
            vehH.LastContactCalloutTime = now;
            if (VisionConfig.EnableTacticalVoiceCallouts.Value)
            {
                TrySayTacticalVoice(
                    speaker,
                    sq,
                    vehH.IsTank ? VoiceManager.VoiceClip.attackThatTank : VoiceManager.VoiceClip.attackThatVehicle,
                    delay);
            }
            return true;
        }

        private static bool IsUnitFacingTowardTarget(Transform tr, Vector3 unitPos, Vector3 targetPos)
        {
            if (tr == null)
                return false;

            Vector3 fwd = tr.forward;
            fwd.y = 0f;
            float fwdSq = fwd.sqrMagnitude;
            if (fwdSq <= 0.0001f)
                return false;

            Vector3 toTgt = targetPos - unitPos;
            toTgt.y = 0f;
            float toSq = toTgt.sqrMagnitude;
            if (toSq <= 0.04f)
                return false;

            float dot = Vector3.Dot(fwd, toTgt);
            return dot > 0f && (dot * dot) > (0.45f * 0.45f * fwdSq * toSq);
        }

        internal static bool IsSafeToThrowGrenadeAt(Soldier thrower, Vector3 targetPos, float dist, float friendlySafeRadius = 11.5f)
        {
            if (thrower == null || thrower.transform == null)
                return false;

            Vector3 myPos = thrower.transform.position;
            if (dist <= 0.01f)
            {
                dist = Vector3.Distance(myPos, targetPos);
            }

            // Never throw lethal grenades at point-blank targets (< 8.5m) where blast radius endangers thrower and squadmates
            if (dist < 8.5f)
            {
                VeteranAndTacticsPatches.FriendlyFirePrevented++;
                return false;
            }

            // Never throw grenades from indoors beneath a low ceiling (high risk of bouncing off window lintel/ceiling)
            if (AiCore.HasLowCeilingOverhead(myPos, 3.2f))
            {
                VeteranAndTacticsPatches.WallsBlocked++;
                return false;
            }

            // 1. Ensure pose-aware parabolic 4-segment throw arc is not blocked by walls, trees, props, or window lintels
            float releaseHeight = 1.45f;
            SoldierPose curPose = thrower.m_pose;
            if (curPose == SoldierPose.Prone)
                releaseHeight = 0.55f;
            else if (curPose == SoldierPose.Crouch && thrower.GetSuppressionValue() >= 65.0f)
                releaseHeight = 1.15f;

            if (!AiCore.IsThrowableArcClearOfObstacles(myPos, targetPos, thrower.transform.root, isLethal: true, out _, releaseHeight))
            {
                VeteranAndTacticsPatches.WallsBlocked++;
                return false;
            }

            // 2. Ensure no friendly soldiers (same-side sub-factions, local & remote Co-op human players, or downed casualties)
            //    are within the blast radius, close-crowd release zone, or throw trajectory corridor.
            string myFaction = thrower.faction;
            IntPtr throwerPtr = thrower.Pointer;
            float aiSafeRadius = Mathf.Max(friendlySafeRadius, 11.5f);
            float playerSafeRadius = Mathf.Max(aiSafeRadius + 3.0f, 15.0f);
            float moveCheckRadius = playerSafeRadius + 3.5f;
            float moveCheckRadiusSq = moveCheckRadius * moveCheckRadius;

            IntPtr localPlayerPtr = IntPtr.Zero;
            Soldier player = Soldier.CurrentControlledSoldierOrNull();
            if (player != null &&
                player.IsAlive &&
                player.Pointer != throwerPtr &&
                AiCore.AreSameSideFactions(myFaction, player.faction) &&
                player.transform != null)
            {
                localPlayerPtr = player.Pointer;
                Vector3 playerPos = player.transform.position;
                bool playerMovingToward = !player.IsOnVehicle() &&
                                          (playerPos - targetPos).sqrMagnitude <= moveCheckRadiusSq &&
                                          IsUnitFacingTowardTarget(player.transform, playerPos, targetPos);
                if (!CombatAndSupportPolicy.EvaluateGrenadeFriendlyClearance(
                        myPos.x, myPos.y, myPos.z, targetPos.x, targetPos.y, targetPos.z,
                        dist, playerPos.x, playerPos.y, playerPos.z, true, playerMovingToward, aiSafeRadius, playerSafeRadius))
                {
                    VeteranAndTacticsPatches.FriendlyFirePrevented++;
                    return false;
                }
            }

            AiCore.EnsureWorldSnapshot();

            int solCount = AiCore.WorldSoldierCount;
            if (solCount > 0)
            {
                var soldiers = AiCore.WorldSoldiers;
                for (int i = 0; i < solCount; i++)
                {
                    ref AiCore.SoldierSnapshot fSnap = ref soldiers[i];
                    if (fSnap.Ptr == throwerPtr || fSnap.Ptr == localPlayerPtr)
                        continue;
                    if (!AiCore.AreSameSideFactions(myFaction, fSnap.Faction))
                        continue;

                    bool movingToward = false;
                    if (!fSnap.IsOnVehicle &&
                        (fSnap.Pos - targetPos).sqrMagnitude <= moveCheckRadiusSq &&
                        fSnap.Handles != null &&
                        fSnap.Handles.Tr != null)
                    {
                        bool isAdvancing = fSnap.IsPlayer || (fSnap.Handles.Ai != null && fSnap.Handles.Ai.IsMoving());
                        if (isAdvancing)
                            movingToward = IsUnitFacingTowardTarget(fSnap.Handles.Tr, fSnap.Pos, targetPos);
                    }

                    if (!CombatAndSupportPolicy.EvaluateGrenadeFriendlyClearance(
                            myPos.x, myPos.y, myPos.z, targetPos.x, targetPos.y, targetPos.z,
                            dist, fSnap.Pos.x, fSnap.Pos.y, fSnap.Pos.z, fSnap.IsPlayer, movingToward, aiSafeRadius, playerSafeRadius))
                    {
                        VeteranAndTacticsPatches.FriendlyFirePrevented++;
                        return false;
                    }
                }
            }

            int injCount = AiCore.WorldInjuredSoldierCount;
            if (injCount > 0)
            {
                var injured = AiCore.WorldInjuredSoldiers;
                for (int i = 0; i < injCount; i++)
                {
                    ref AiCore.SoldierSnapshot iSnap = ref injured[i];
                    if (iSnap.Ptr == throwerPtr)
                        continue;
                    if (!AiCore.AreSameSideFactions(myFaction, iSnap.Faction))
                        continue;

                    if (!CombatAndSupportPolicy.EvaluateGrenadeFriendlyClearance(
                            myPos.x, myPos.y, myPos.z, targetPos.x, targetPos.y, targetPos.z,
                            dist, iSnap.Pos.x, iSnap.Pos.y, iSnap.Pos.z, iSnap.IsPlayer, false, aiSafeRadius, playerSafeRadius))
                    {
                        VeteranAndTacticsPatches.FriendlyFirePrevented++;
                        return false;
                    }
                }
            }

            return true;
        }

        internal static bool TryThrowTacticalFragGrenade(
            Soldier thrower,
            Spottable target,
            Vector3 targetPos,
            float dist,
            float minDist,
            float maxDist,
            float safeRadius,
            float now,
            bool sayVoice = true,
            Vector3? extraSafetyPos = null,
            float extraSafetyDist = 0f,
            float cooldownSeconds = 14.0f)
        {
            if (thrower == null ||
                target == null ||
                target.Pointer == IntPtr.Zero ||
                thrower.isInHandsAnimation ||
                thrower.isInBodyAnimation ||
                thrower.IsReloading ||
                thrower.inventory == null ||
                now <= thrower.throw_end_time + 5.0f)
            {
                return false;
            }

            if (dist < minDist || dist > maxDist)
                return false;

            if (extraSafetyPos.HasValue && (extraSafetyDist < minDist || extraSafetyDist > maxDist))
                return false;

            if (thrower.m_pose == SoldierPose.Prone && thrower.transform != null)
            {
                Vector3 mPos = thrower.transform.position;
                Vector3 toTgtFlat = targetPos - mPos;
                toTgtFlat.y = 0f;
                if (thrower.IsOnCover() ||
                    (toTgtFlat.sqrMagnitude > 0.01f &&
                     AiCore.IsDirectionBlockedByEnvironment(mPos + Vector3.up * 0.55f, toTgtFlat.normalized, 2.2f, thrower.transform.root)))
                {
                    return false;
                }
            }

            VirtualItem fragItem = AiCore.FindThrowableGrenadeInInventory(thrower, findAtGrenade: false, findFragGrenade: true);
            float checkRangeDist = extraSafetyPos.HasValue ? Mathf.Max(dist, extraSafetyDist) : dist;
            if (fragItem == null || checkRangeDist > thrower.GetGrenadeThrowRange(fragItem))
                return false;

            if (!IsSafeToThrowGrenadeAt(thrower, targetPos, dist, safeRadius))
                return false;

            if (extraSafetyPos.HasValue &&
                !IsSafeToThrowGrenadeAt(thrower, extraSafetyPos.Value, extraSafetyDist, safeRadius))
            {
                return false;
            }

            if (!AiCore.TryConsumeBotRpcBudget(0.45f))
                return false;

            AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(thrower);
            if (sh != null)
            {
                sh.Vision.NextSuppressiveGrenadeTime = now + cooldownSeconds;
            }

            thrower.Throw(fragItem, target);
            AiCore.InvalidateSoldierInventoryCache(sh);
            if (sayVoice)
                TrySayTacticalVoice(thrower, thrower.joinedSquad, VoiceManager.VoiceClip.granade, 0.05f);
            return true;
        }

        internal static bool TryFlushLastKnownEnemyWithGrenade(SoldierAI ai, Soldier soldier, bool allowWhileMoving = false)
        {
            if (!VisionConfig.EnableLastKnownSuppression.Value || ai == null || soldier == null || soldier.Pointer == IntPtr.Zero)
                return false;

            if (ai.visibleTarget != null ||
                (!allowWhileMoving && ai.IsMoving()) ||
                AiCore.IsSoldierInVehicleOrTransition(soldier) ||
                soldier.isInHandsAnimation ||
                soldier.isInBodyAnimation ||
                soldier.IsReloading ||
                soldier.inventory == null)
            {
                return false;
            }

            AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(soldier);
            if (sh == null)
                return false;

            float now = Time.time;
            if (now <= soldier.throw_end_time + 6.0f || now < sh.Vision.NextSuppressiveGrenadeTime)
                return false;

            LastKnownTargetInfo lastInfo = sh.Vision.LastKnownTarget;
            if (lastInfo.LastSeenTime <= 0f || !lastInfo.WasInfantry)
                return false;

            float elapsed = now - lastInfo.LastSeenTime;
            if (elapsed < 0.35f || elapsed > 6.0f)
                return false;

            if (lastInfo.Target == null || lastInfo.Target.Pointer == IntPtr.Zero)
                return false;

            Soldier targetSoldier = AiCore.TryResolveSpottableByPtr(lastInfo.Target.Pointer, out AiCore.SoldierFastHandles lkTgtSolH, out _, out _) && lkTgtSolH != null
                ? lkTgtSolH.Ref
                : null;
            if (AiCore.IsSoldierNonCombatantOrSurrendered(targetSoldier))
            {
                sh.Vision.LastKnownTarget = default;
                return false;
            }

            Vector3 myPos = soldier.transform.position;
            Vector3 liveTargetPos = targetSoldier != null ? targetSoldier.GetCenterOfUnit() : lastInfo.LastSeenPos;
            float dist = Vector3.Distance(myPos, lastInfo.LastSeenPos);
            if (elapsed <= 4.5f && (liveTargetPos - lastInfo.LastSeenPos).sqrMagnitude <= 7.0f * 7.0f)
            {
                float liveDist = Vector3.Distance(myPos, liveTargetPos);
                if (!TryThrowTacticalFragGrenade(
                        soldier,
                        lastInfo.Target,
                        liveTargetPos,
                        liveDist,
                        10.0f,
                        30.0f,
                        11.5f,
                        now,
                        sayVoice: true,
                        extraSafetyPos: lastInfo.LastSeenPos,
                        extraSafetyDist: dist))
                {
                    return false;
                }

                SuppressiveEventsCount++;
                if (VisionConfig.DebugLogging.Value)
                {
                    AiCore.LogDebug("LastKnownGrenade", $"{soldier.faction} soldier threw frag grenade at last-known enemy cover ({dist:F0}m).");
                }
                return true;
            }

            // Stage 6 (#18): Restrained blind-room frag into <=18m indoor openings (15-20% rate, 18s squad cooldown, +-0.6m dispersion)
            Squad sq = AiCore.GetCachedSquad(sh, now);
            IntPtr sqPtr = (sq != null && sq.Pointer != IntPtr.Zero) ? sq.Pointer : IntPtr.Zero;
            float squadNextBlindFragTime = 0f;
            SquadBlackboard blindBoard = default;
            bool hasBlindBoard = sqPtr != IntPtr.Zero && _squadBlackboards.TryGetValue(sqPtr, out blindBoard);
            if (hasBlindBoard)
                squadNextBlindFragTime = blindBoard.NextSquadBlindFragTime;

            bool hasIndoorOpening = dist >= 6.5f && dist <= 18.0f && AiCore.HasLowCeilingOverhead(lastInfo.LastSeenPos, 5.5f);
            int hashMod100 = (AiCore.GetDeterministicHash(soldier.Pointer, Mathf.FloorToInt(now * 0.25f)) & 0x7FFFFFFF) % 100;
            if (!CombatAndSupportPolicy.EvaluateBlindRoomFragEligibility(
                    elapsed,
                    dist,
                    lastInfo.WasInfantry,
                    hasIndoorOpening,
                    now,
                    squadNextBlindFragTime,
                    hashMod100))
            {
                return false;
            }

            CombatAndSupportPolicy.ComputeBlindFragDispersionOffset(
                AiCore.GetDeterministicHash(soldier.Pointer, Mathf.RoundToInt(now * 10f)),
                out float offX,
                out float offZ);
            Vector3 blindAimPos = new Vector3(lastInfo.LastSeenPos.x + offX, lastInfo.LastSeenPos.y, lastInfo.LastSeenPos.z + offZ);
            if (!AiCore.IsThrowableArcClearOfObstacles(myPos, blindAimPos, soldier.transform != null ? soldier.transform.root : null, isLethal: true, out _))
                return false;

            sh.Combat.PendingLethalAimPoint = blindAimPos;
            sh.Combat.PendingLethalAimUntil = now + 2.35f;
            sh.Combat.PendingLethalFixedBlindPoint = true;
            if (!TryThrowTacticalFragGrenade(
                    soldier,
                    lastInfo.Target,
                    blindAimPos,
                    Vector3.Distance(myPos, blindAimPos),
                    6.5f,
                    18.0f,
                    11.5f,
                    now,
                    sayVoice: true))
            {
                sh.Combat.PendingLethalFixedBlindPoint = false;
                sh.Combat.PendingLethalAimUntil = 0f;
                return false;
            }

            if (sqPtr != IntPtr.Zero)
            {
                blindBoard.NextSquadBlindFragTime = now + 18.0f;
                _squadBlackboards[sqPtr] = blindBoard;
            }
            SuppressiveEventsCount++;
            if (VisionConfig.DebugLogging.Value)
            {
                AiCore.LogDebug("BlindRoomGrenade", $"{soldier.faction} soldier tossed restrained room frag at vanished contact ({dist:F0}m).");
            }
            return true;
        }

        private static bool HasClearSuppressiveSightline(Soldier soldier, Vector3 aimPos, Vector3 gunPos, Vector3 toAim, float aimLen)
        {
            if (IsBotGunClippedThroughWall(soldier))
                return false;

            Transform myRoot = soldier.transform.root;
            Vector3 spineAtBarrel = soldier.transform.position + Vector3.up * CoverAndStancePolicy.GetBarrelHeightForPose(AiCore.ToInfantryPose(soldier.m_pose));
            Vector3 toAimFromBarrel = aimPos - spineAtBarrel;
            float barrelDist = toAimFromBarrel.magnitude;
            if (barrelDist > 3.5f)
            {
                float barrelCheckDist = Mathf.Min(12.0f, barrelDist * 0.45f);
                if (barrelCheckDist > 0.35f &&
                    AiCore.RaycastEnvironment(spineAtBarrel, toAimFromBarrel / barrelDist, barrelCheckDist, myRoot, out _))
                {
                    return false;
                }
            }

            if (soldier.pointingGun &&
                aimLen > 1.5f &&
                AiCore.RaycastEnvironment(gunPos, toAim / aimLen, aimLen - 0.65f, myRoot, out _))
            {
                return false;
            }

            return true;
        }

        private static void TryShareDefenderDoorwayCallout(Soldier observer, Squad sq, AiCore.SoldierFastHandles obsH, Vector3 lastSeenPos, float now)
        {
            if (observer == null || sq == null || sq.Pointer == IntPtr.Zero || obsH == null || obsH.Tr == null ||
                sq.isChargeSquad || (obsH.Ai != null && AiCore.GetRawVisibleTargetPtr(obsH.Ai) != IntPtr.Zero))
            {
                return;
            }

            bool isDefender = sq.order == Order.defend || _garrisonAssignedObjectiveBySquad.ContainsKey(sq.Pointer);
            float dSq = (lastSeenPos - obsH.Tr.position).sqrMagnitude;
            if (!VisionAcousticsPolicy.ShouldShareLastSeenDoorwayCallout(
                    isDefender,
                    observer.IsAlive,
                    observer.HasSurrended(),
                    now,
                    obsH.Vision.NextDefenderDoorwayCalloutTime,
                    0.5f,
                    true,
                    dSq))
            {
                return;
            }

            AiCore.EnsureWorldSnapshot();
            if (!AiCore.TryGetSquadSnapshot(sq.Pointer, out AiCore.SquadSnapshot sqSnap) || sqSnap.UnitCount <= 1)
                return;

            var soldiers = AiCore.WorldSoldiers;
            int uEnd = sqSnap.UnitStartIndex + sqSnap.UnitCount;
            AiCore.SoldierFastHandles bestMateH = null;
            float bestMateSq = 30.0f * 30.0f;
            Vector3 myPos = obsH.Tr.position;

            for (int i = sqSnap.UnitStartIndex; i < uEnd; i++)
            {
                ref var mate = ref soldiers[i];
                if (mate.Ptr == IntPtr.Zero || mate.Ptr == obsH.Ptr || mate.IsPlayer || mate.IsOnVehicle || mate.HasSurrendered || mate.IsInjured)
                    continue;
                AiCore.SoldierFastHandles mh = mate.Handles;
                if (mh == null || (mh.Ai != null && AiCore.GetRawVisibleTargetPtr(mh.Ai) != IntPtr.Zero) || now < mh.Vision.LocalCallout.ExpireTime)
                    continue;
                float mdSq = (mate.Pos - myPos).sqrMagnitude;
                if (mdSq < bestMateSq)
                {
                    bestMateSq = mdSq;
                    bestMateH = mh;
                }
            }

            if (bestMateH != null)
            {
                obsH.Vision.NextDefenderDoorwayCalloutTime = now + 5.0f;
                bestMateH.Vision.LocalCallout = new LocalCalloutRecord
                {
                    EnemyPos = lastSeenPos,
                    ExpireTime = now + 4.5f
                };
                LocalCalloutsSharedCount++;
            }
        }

        private static bool CanWeaponDeliverBlindSuppressiveFire(Soldier soldier, GenericGun heldGun, int ammoLeft, float dist)
        {
            if (soldier == null || heldGun == null || ammoLeft <= 3 || dist < 8.0f || dist > 135.0f || heldGun.DamageRange() < dist)
                return false;

            SoldierPersonality pers = GetPersonality(soldier);
            bool isDedicatedGunner = soldier.hasMg ||
                                     soldier.IsGunner() ||
                                     pers == SoldierPersonality.Gunner_Anchor ||
                                     pers == SoldierPersonality.Gunner_Overwatch ||
                                     pers == SoldierPersonality.Gunner_AssaultMG;
            if (isDedicatedGunner)
                return true;

            // Use isManualBoltOperated (+0x178 weapon archetype), NEVER raw bolt_required (+0xA8 chamber flag)!
            return !heldGun.isManualBoltOperated && ammoLeft >= 8 && dist <= 55.0f;
        }

        private static bool TryMaintainSuppressiveFireOnLastKnown(SoldierAI ai, Soldier soldier, float deltaTime)
        {
            if (!VisionConfig.EnableLastKnownSuppression.Value || ReferenceEquals(ai, null) || ai.Pointer == IntPtr.Zero)
                return false;

            AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(soldier);
            if (sh == null || !AiCore.IsUnityAlive(sh.Tr))
                return false;

            LastKnownTargetInfo lastInfo = sh.Vision.LastKnownTarget;
            if (lastInfo.LastSeenTime <= 0f || !lastInfo.WasInfantry)
                return false;

            float now = AiCore.FastTime;
            float elapsed = now - lastInfo.LastSeenTime;
            if (elapsed < 0.08f)
                return false;

            if (AiCore.GetSuppressionFast(soldier) >= 28f || soldier.IsReloading || soldier.MustReload() || now < sh.Combat.ThrowFireHoldUntil)
            {
                ai.shotFiresEnd = 0f;
                return false;
            }

            GenericGun heldGun = soldier.GetHeldGun();
            if (!AiCore.IsUnityAlive(heldGun))
            {
                ai.shotFiresEnd = 0f;
                return false;
            }

            int ammoLeft = heldGun.GetCurrentAmmoCount();
            SoldierPersonality supPers = GetPersonality(soldier);
            bool isStationaryMg = soldier.hasMg ||
                                  soldier.IsGunner() ||
                                  supPers == SoldierPersonality.Gunner_Anchor ||
                                  supPers == SoldierPersonality.Gunner_Overwatch ||
                                  supPers == SoldierPersonality.Gunner_AssaultMG;
            float maxWindow = VisionAcousticsPolicy.ComputeLastKnownSuppressionWindowSeconds(isStationaryMg, heldGun.isManualBoltOperated, ammoLeft, false);

            if (elapsed > maxWindow)
            {
                if (elapsed < maxWindow + 0.55f)
                {
                    ai.shotFiresEnd = 0f;
                    soldier.SetGunTriggerPressed(false);
                }
                return false;
            }

            if (ReferenceEquals(lastInfo.Target, null) || lastInfo.Target.Pointer == IntPtr.Zero)
                return false;

            Soldier targetSoldier = AiCore.TryResolveSpottableByPtr(lastInfo.Target.Pointer, out AiCore.SoldierFastHandles supSolH, out _, out _) && supSolH != null
                ? supSolH.Ref
                : null;
            if (AiCore.IsSoldierNonCombatantOrSurrendered(targetSoldier))
            {
                sh.Vision.LastKnownTarget = default;
                return false;
            }

            Vector3 myPos = AiCore.FastGetPosition(sh.Tr);
            Vector3 aimPos = AiCore.Vec3(lastInfo.LastSeenPos.x, lastInfo.LastSeenPos.y + 0.45f, lastInfo.LastSeenPos.z);
            float dist = AiCore.VecDist(in myPos, in aimPos);
            if (!CanWeaponDeliverBlindSuppressiveFire(soldier, heldGun, ammoLeft, dist))
                return false;

            // Verify unobstructed sightline both from barrel height (for low walls/berms up to 12m) and up to the enemy's cover edge.
            Vector3 gunPos = soldier.GunPosition();
            Vector3 toAim = AiCore.VecSub(in aimPos, in gunPos);
            float aimLen = AiCore.VecMag(in toAim);
            if (!HasClearSuppressiveSightline(soldier, aimPos, gunPos, toAim, aimLen))
                return false;

            Spottable prevVisible = ai.visibleTarget;
            bool prevAiming = ai.aimingEnemy;
            try
            {
                // Native SoldierAI.RotateAndFireToward (0x18055E454) returns early if visibleTarget == null
                // and checks aimingEnemy (0x18055E7FA) before starting a burst.
                ai.visibleTarget = lastInfo.Target;
                ai.distFromTarget = dist;
                ai.targetInWeaponRange = true;
                ai.allowFireAtEnemy = true;
                ai.aimingEnemy = AiCore.HorizontalAngleToDirection(soldier, AiCore.VecSub(in aimPos, in myPos)) < 25f;
                ai.RotateAndFireToward(aimPos, deltaTime);
            }
            finally
            {
                ai.visibleTarget = prevVisible;
                ai.aimingEnemy = prevAiming;
            }

            if (now >= sh.Vision.NextSuppressiveBurstCountTime)
            {
                sh.Vision.NextSuppressiveBurstCountTime = now + 3.0f;
                SuppressiveEventsCount++;
                if (VisionConfig.DebugLogging.Value)
                {
                    AiCore.LogDebug("LastKnownSupp", $"{soldier.faction} gunner firing suppressive burst at last-known cover ({dist:F0}m).");
                }
            }
            return true;
        }

        internal static bool CanDeliverSuppressiveFireTowardPoint(
            SoldierAI ai,
            Soldier soldier,
            Vector3 targetWorldPos,
            Spottable knownTarget,
            float now)
        {
            if (ai == null || soldier == null || soldier.Pointer == IntPtr.Zero)
                return false;

            if (ai.HasEnemyAndCanFireAtHim && AiCore.GetRawVisibleTargetPtr(ai) != IntPtr.Zero)
                return true;

            if (!VisionConfig.EnableLastKnownSuppression.Value ||
                ai.IsMoving() ||
                soldier.IsTowardWall() ||
                soldier.IsReloading ||
                soldier.MustReload() ||
                soldier.GetSuppressionValue() >= 28f)
            {
                return false;
            }

            AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(soldier);
            Spottable effTarget = (knownTarget != null && knownTarget.Pointer != IntPtr.Zero)
                ? knownTarget
                : (sh != null && sh.Vision.LastKnownTarget.LastSeenTime > 0f && now - sh.Vision.LastKnownTarget.LastSeenTime <= 2.25f
                    ? sh.Vision.LastKnownTarget.Target
                    : null);
            if (effTarget == null || effTarget.Pointer == IntPtr.Zero)
                return false;

            Soldier targetSoldier = AiCore.TryResolveSpottableByPtr(effTarget.Pointer, out AiCore.SoldierFastHandles effSolH, out _, out _) && effSolH != null
                ? effSolH.Ref
                : null;
            if (AiCore.IsSoldierNonCombatantOrSurrendered(targetSoldier))
            {
                if (sh != null && sh.Vision.LastKnownTarget.Target != null && sh.Vision.LastKnownTarget.Target.Pointer == effTarget.Pointer)
                    sh.Vision.LastKnownTarget = default;
                return false;
            }

            GenericGun heldGun = soldier.GetHeldGun();
            if (heldGun == null)
                return false;

            int ammoLeft = heldGun.GetCurrentAmmoCount();
            Vector3 aimPos = targetWorldPos + Vector3.up * 0.45f;
            Vector3 gunPos = soldier.GunPosition();
            Vector3 toAim = aimPos - gunPos;
            float dist = toAim.magnitude;
            if (!CanWeaponDeliverBlindSuppressiveFire(soldier, heldGun, ammoLeft, dist))
                return false;

            if (!HasClearSuppressiveSightline(soldier, aimPos, gunPos, toAim, dist))
                return false;

            // Seed LastKnownTarget when suppressing a verified unobstructed squad contact so MovementRoutine.Postfix
            // fires real suppressive bursts at the enemy's cover edge instead of silent phantom pinning!
            if (sh != null && (sh.Vision.LastKnownTarget.LastSeenTime <= 0f || now - sh.Vision.LastKnownTarget.LastSeenTime > 1.5f))
            {
                sh.Vision.LastKnownTarget = new LastKnownTargetInfo
                {
                    Target = effTarget,
                    LastSeenPos = targetWorldPos,
                    LastSeenTime = now - 0.15f,
                    WasInfantry = true
                };
            }

            return true;
        }

        internal static void InvalidateWatchWindowCache(IntPtr soldierPtr)
        {
            if (AiCore.TryGetSoldierHandles(soldierPtr, out AiCore.SoldierFastHandles sh))
            {
                sh.Vision.WatchWindow = default;
                sh.Vision.ThreatSector = default;
            }
        }

        // =====================================================================
        // Helper: Threat-Sector Gaze Concentration & Window-Aperture Alignment
        // =====================================================================
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool HasActiveThreatSectorContact(AiCore.SoldierFastHandles sh, float now)
        {
            return sh != null &&
                   now < sh.Vision.ThreatSector.ExpireTime &&
                   sh.Vision.ThreatSector.HasActiveContact;
        }

        public static bool HasActiveThreatSectorContact(Soldier soldier)
        {
            if (soldier == null || soldier.Pointer == IntPtr.Zero)
                return false;

            // Pure O(1) handle lookup — NEVER trigger Squad.AllSquads iteration or 18-angle window raycast
            // sweeps inside Creature.CanSee! ThreatSector is populated by SequentialUpdate & MovementRoutine.
            return AiCore.TryGetSoldierHandles(soldier.Pointer, out AiCore.SoldierFastHandles sh) &&
                   HasActiveThreatSectorContact(sh, Time.time);
        }

        private static readonly float[] _watchSweepOffsets = new float[]
        {
            0f, -18f, 18f, -36f, 36f, -54f, 54f, -72f, 72f, -90f, 90f, -112f, 112f, -135f, 135f, -158f, 158f, 180f
        };

        private static Vector3 CenterGazeInWindowAperture(Vector3 upperOrigin, Vector3 dir, Transform ignoreRoot, float fanT, float maxFanDeg)
        {
            float minOpenDeg = 0f;
            for (int step = 1; step <= 4; step++)
            {
                float deg = -8f * step;
                Vector3 probe = Quaternion.Euler(0f, deg, 0f) * dir;
                if (!AiCore.IsDirectionBlockedByEnvironment(upperOrigin, probe, 5.5f, ignoreRoot))
                    minOpenDeg = deg;
                else
                    break;
            }

            float maxOpenDeg = 0f;
            for (int step = 1; step <= 4; step++)
            {
                float deg = 8f * step;
                Vector3 probe = Quaternion.Euler(0f, deg, 0f) * dir;
                if (!AiCore.IsDirectionBlockedByEnvironment(upperOrigin, probe, 5.5f, ignoreRoot))
                    maxOpenDeg = deg;
                else
                    break;
            }

            float centerDeg = 0.5f * (minOpenDeg + maxOpenDeg);
            float halfWidth = 0.5f * (maxOpenDeg - minOpenDeg);
            float safeMargin = Mathf.Max(0f, halfWidth - 6f);
            float safeFan = Mathf.Clamp(fanT * maxFanDeg, -safeMargin, safeMargin);
            return (Quaternion.Euler(0f, centerDeg + safeFan, 0f) * dir).normalized;
        }

        private static Vector3 ResolveScannedWatchDirection(IntPtr ptr, in WatchWindowCache wCache, float maxFanDeg)
        {
            if (wCache.ResultDir.sqrMagnitude < 0.01f)
                return wCache.ResultDir;

            int h = AiCore.GetDeterministicHash(ptr, 97);
            int scanSlot = (int)(Time.time * 0.40f) + (h & 7);

            if (wCache.SecondaryDir.sqrMagnitude > 0.01f && (scanSlot % 5 == 1 || scanSlot % 5 == 3))
                return wCache.SecondaryDir;

            if (wCache.IsWideOpen)
            {
                int phase = scanSlot % 3;
                if (phase == 1 || phase == 2)
                {
                    float sweepDeg = Mathf.Min(22f, maxFanDeg + 8f);
                    float yaw = phase == 1 ? -sweepDeg : sweepDeg;
                    return (Quaternion.Euler(0f, yaw, 0f) * wCache.ResultDir).normalized;
                }
            }

            return wCache.ResultDir;
        }

        private static Vector3 PickClearWatchDirection(Soldier soldier, Vector3 myPos, Vector3 baseDir, float maxFanDeg)
        {
            baseDir.y = 0f;
            float baseSq = baseDir.x * baseDir.x + baseDir.z * baseDir.z;
            if (baseSq < 0.001f)
                return AiCore.VecZero;
            float baseInv = 1f / MathF.Sqrt(baseSq);
            baseDir = AiCore.Vec3(baseDir.x * baseInv, 0f, baseDir.z * baseInv);

            AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(soldier);
            if (sh == null)
                return AiCore.VecZero;

            IntPtr ptr = sh.Ptr;
            float now = AiCore.FastTime;
            float baseAngleDeg = MathF.Atan2(baseDir.x, baseDir.z) * AiCore.Rad2Deg;
            WatchWindowCache wCache = sh.Vision.WatchWindow;
            if (now < wCache.ExpireTime &&
                AiCore.VecDistSq(in myPos, in wCache.Pos) < 0.25f &&
                AiCore.Abs(AiCore.DeltaAngle(baseAngleDeg, wCache.BaseAngleDeg)) < 10.0f)
            {
                return ResolveScannedWatchDirection(ptr, in wCache, maxFanDeg);
            }

            int h = AiCore.GetDeterministicHash(ptr, 97);
            float t = ((h % 1001) / 500.0f) - 1.0f;
            float fanAngle = t * maxFanDeg;
            Vector3 fannedDir = AiCore.VecRotateY(in baseDir, fanAngle);

            Transform root = AiCore.IsUnityAlive(sh.RootTr) ? sh.RootTr : soldier.transform.root;
            // Probe at the soldier's ACTUAL stance eye height so crouched trench/parapet defenders (0.80m)
            // don't falsely treat a 1.15m dirt trench wall as "open" at 1.28m and stare straight into dirt!
            float eyeH = soldier.m_pose == SoldierPose.Prone ? 0.34f : (soldier.m_pose == SoldierPose.Crouch ? 0.80f : 1.28f);
            Vector3 upperOrigin = AiCore.Vec3(myPos.x, myPos.y + eyeH, myPos.z);
            Vector3 standOrigin = AiCore.Vec3(myPos.x, myPos.y + 1.28f, myPos.z);
            Vector3 sillOrigin = AiCore.Vec3(myPos.x, myPos.y + 0.52f, myPos.z);

            bool fannedBlocked = AiCore.RaycastEnvironment(upperOrigin, fannedDir, 6.5f, root, out _);
            bool fannedHasWindowSill = !fannedBlocked &&
                                       soldier.m_pose != SoldierPose.Prone &&
                                       !AiCore.RaycastEnvironment(standOrigin, fannedDir, 7.5f, root, out _) &&
                                       AiCore.RaycastEnvironment(sillOrigin, fannedDir, 2.35f, root, out _);

            Vector3 finalDir;
            if (fannedHasWindowSill)
            {
                finalDir = CenterGazeInWindowAperture(standOrigin, fannedDir, root, t, maxFanDeg);
                sh.Vision.WatchWindow = new WatchWindowCache
                {
                    Pos = myPos,
                    BaseAngleDeg = baseAngleDeg,
                    ResultDir = finalDir,
                    SecondaryDir = AiCore.VecZero,
                    IsWideOpen = false,
                    ExpireTime = now + 8.0f
                };
                return finalDir;
            }

            bool nearbyWindowDetected = false;
            bool inNarrowTrenchOrHall = false;
            if (!fannedBlocked)
            {
                Vector3 left90 = AiCore.Vec3(-fannedDir.z, 0f, fannedDir.x);
                Vector3 right90 = AiCore.Vec3(fannedDir.z, 0f, -fannedDir.x);
                bool leftCloseWall = AiCore.RaycastEnvironment(upperOrigin, left90, 2.35f, root, out _);
                bool rightCloseWall = AiCore.RaycastEnvironment(upperOrigin, right90, 2.35f, root, out _);
                if (leftCloseWall && rightCloseWall)
                {
                    inNarrowTrenchOrHall = true;
                }
                else if (soldier.m_pose != SoldierPose.Prone &&
                         ((AiCore.RaycastEnvironment(sillOrigin, left90, 2.35f, root, out _) && !AiCore.RaycastEnvironment(standOrigin, left90, 7.5f, root, out _)) ||
                          (AiCore.RaycastEnvironment(sillOrigin, right90, 2.35f, root, out _) && !AiCore.RaycastEnvironment(standOrigin, right90, 7.5f, root, out _))))
                {
                    nearbyWindowDetected = true;
                }
            }

            if (!fannedBlocked && !nearbyWindowDetected && !inNarrowTrenchOrHall)
            {
                sh.Vision.WatchWindow = new WatchWindowCache
                {
                    Pos = myPos,
                    BaseAngleDeg = baseAngleDeg,
                    ResultDir = fannedDir,
                    SecondaryDir = AiCore.VecZero,
                    IsWideOpen = true,
                    ExpireTime = now + 6.0f
                };
                return ResolveScannedWatchDirection(ptr, in sh.Vision.WatchWindow, maxFanDeg);
            }

            Vector3 bestDir = fannedDir;
            float bestScore = -999f;
            bool bestIsWindow = false;
            Vector3 secondApproachDir = AiCore.VecZero;
            float secondApproachScore = -999f;

            for (int i = 0; i < _watchSweepOffsets.Length; i++)
            {
                float angleOffset = _watchSweepOffsets[i];
                Vector3 cand = i == 0 ? baseDir : AiCore.VecRotateY(in baseDir, angleOffset);

                float clearDist = 18.0f;
                if (AiCore.RaycastEnvironment(upperOrigin, cand, 18.0f, root, out RaycastHit upperHit))
                {
                    clearDist = upperHit.m_Distance;
                }

                if (clearDist < 2.1f)
                    continue;

                bool isWindowAperture = soldier.m_pose != SoldierPose.Prone &&
                                        clearDist >= 7.0f &&
                                        AiCore.RaycastEnvironment(sillOrigin, cand, 2.35f, root, out RaycastHit sillHit) &&
                                        sillHit.m_Distance < clearDist - 3.0f;

                float alignDot = AiCore.VecDot(in cand, in baseDir);
                float score = clearDist + (alignDot * 6.5f);
                if (isWindowAperture)
                {
                    score += 18.0f;
                }

                if (score > bestScore)
                {
                    if (bestScore > -900f && AiCore.VecDot(in cand, in bestDir) < 0.50f)
                    {
                        secondApproachDir = bestDir;
                        secondApproachScore = bestScore;
                    }
                    bestScore = score;
                    bestDir = cand;
                    bestIsWindow = isWindowAperture;
                }
                else if (clearDist >= 5.5f && AiCore.VecDot(in cand, in bestDir) < 0.50f && score > secondApproachScore)
                {
                    secondApproachScore = score;
                    secondApproachDir = cand;
                }
            }

            finalDir = (bestIsWindow || fannedBlocked)
                ? CenterGazeInWindowAperture(upperOrigin, bestDir, root, t, maxFanDeg)
                : bestDir;

            float cacheDur = (fannedBlocked || inNarrowTrenchOrHall) ? 3.8f : 6.0f;
            float secMagSq = AiCore.VecSqrMag(in secondApproachDir);
            sh.Vision.WatchWindow = new WatchWindowCache
            {
                Pos = myPos,
                BaseAngleDeg = baseAngleDeg,
                ResultDir = finalDir,
                SecondaryDir = (!bestIsWindow && secMagSq > 0.01f) ? secondApproachDir : AiCore.VecZero,
                IsWideOpen = !fannedBlocked && !bestIsWindow && !inNarrowTrenchOrHall && secMagSq < 0.01f,
                ExpireTime = now + cacheDur
            };
            return ResolveScannedWatchDirection(ptr, in sh.Vision.WatchWindow, maxFanDeg);
        }

        private static void InsertClosestContact(
            Vector3 dir,
            float distSq,
            ref int count,
            ref Vector3 c0, ref float d0,
            ref Vector3 c1, ref float d1,
            ref Vector3 c2, ref float d2,
            ref Vector3 c3, ref float d3)
        {
            dir.y = 0f;
            float sq = dir.x * dir.x + dir.z * dir.z;
            if (sq < 0.25f)
                return;
            float inv = 1f / MathF.Sqrt(sq);
            Vector3 norm = AiCore.Vec3(dir.x * inv, 0f, dir.z * inv);

            if (count > 0 && AiCore.VecDot(in norm, in c0) > 0.95f)
            {
                if (distSq < d0) { c0 = norm; d0 = distSq; }
                return;
            }
            if (count > 1 && AiCore.VecDot(in norm, in c1) > 0.95f)
            {
                if (distSq < d1) { c1 = norm; d1 = distSq; }
                return;
            }
            if (count > 2 && AiCore.VecDot(in norm, in c2) > 0.95f)
            {
                if (distSq < d2) { c2 = norm; d2 = distSq; }
                return;
            }
            if (count > 3 && AiCore.VecDot(in norm, in c3) > 0.95f)
            {
                if (distSq < d3) { c3 = norm; d3 = distSq; }
                return;
            }

            if (count == 0 || distSq < d0)
            {
                c3 = c2; d3 = d2;
                c2 = c1; d2 = d1;
                c1 = c0; d1 = d0;
                c0 = norm; d0 = distSq;
                if (count < 4) count++;
            }
            else if (count == 1 || distSq < d1)
            {
                c3 = c2; d3 = d2;
                c2 = c1; d2 = d1;
                c1 = norm; d1 = distSq;
                if (count < 4) count++;
            }
            else if (count == 2 || distSq < d2)
            {
                c3 = c2; d3 = d2;
                c2 = norm; d2 = distSq;
                if (count < 4) count++;
            }
            else if (count == 3 || distSq < d3)
            {
                c3 = norm; d3 = distSq;
                if (count < 4) count++;
            }
        }

        private static bool TryGetKnownThreatSectorDirection(Soldier soldier, out Vector3 watchDir, out bool hasActiveContact)
        {
            watchDir = AiCore.VecZero;
            hasActiveContact = false;
            AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(soldier);
            if (sh == null || !AiCore.IsUnityAlive(sh.Tr))
                return false;

            IntPtr ptr = sh.Ptr;
            float now = AiCore.FastTime;
            ThreatSectorCache cached = sh.Vision.ThreatSector;
            bool hadPrevCache = cached.ExpireTime > 0f;
            if (now < cached.ExpireTime)
            {
                hasActiveContact = cached.HasActiveContact;
                watchDir = (sh.Vision.WatchWindow.ExpireTime > now && AiCore.VecSqrMag(in sh.Vision.WatchWindow.ResultDir) > 0.01f)
                    ? ResolveScannedWatchDirection(ptr, in sh.Vision.WatchWindow, hasActiveContact ? 14f : 24f)
                    : cached.WatchDir;
                return AiCore.VecSqrMag(in watchDir) > 0.01f;
            }

            Vector3 myPos = AiCore.FastGetPosition(sh.Tr);
            string myFaction = AiCore.GetCachedFaction(sh, now);
            Squad mySquad = soldier.joinedSquad;
            bool hasMySquad = !ReferenceEquals(mySquad, null) && mySquad.Pointer != IntPtr.Zero;
            IntPtr mySqPtr = hasMySquad ? mySquad.Pointer : IntPtr.Zero;
            SquadTask myTask = hasMySquad ? mySquad.currentTask : null;

            int contactCount = 0;
            Vector3 c0 = AiCore.VecZero, c1 = AiCore.VecZero, c2 = AiCore.VecZero, c3 = AiCore.VecZero;
            float d0 = float.MaxValue, d1 = float.MaxValue, d2 = float.MaxValue, d3 = float.MaxValue;

            if (now < sh.Vision.UnderFireUntil)
            {
                bool attackerVisible = AiCore.IsUnityAlive(sh.Ai) &&
                                       AiCore.GetRawVisibleTargetPtr(sh.Ai) != IntPtr.Zero &&
                                       !ReferenceEquals(sh.Vision.UnderFireAttacker, null) &&
                                       sh.Vision.UnderFireAttacker.Pointer == AiCore.GetRawVisibleTargetPtr(sh.Ai);
                bool useBearingOnly = VisionAcousticsPolicy.ShouldUseUnseenIncomingBearingOnly(
                    now,
                    sh.Vision.UnderFireStartedAt,
                    sh.Vision.UnderFireUntil,
                    attackerVisible,
                    out bool bearingExpired);
                if (!bearingExpired)
                {
                    Vector3 ufPos = (!useBearingOnly && AiCore.TryGetSpottableCenter(sh.Vision.UnderFireAttacker, out Vector3 liveUfPos))
                        ? liveUfPos
                        : sh.Vision.UnderFireFromPos;
                    Vector3 toUf = AiCore.Vec3(ufPos.x - myPos.x, 0f, ufPos.z - myPos.z);
                    float ufSq = AiCore.VecSqrMag(in toUf);
                    if (ufSq > 0.25f)
                    {
                        InsertClosestContact(toUf, ufSq * 0.12f, ref contactCount, ref c0, ref d0, ref c1, ref d1, ref c2, ref d2, ref c3, ref d3);
                    }
                }
            }

            if (VisionConfig.EnableLocalContactCallouts.Value &&
                now < sh.Vision.LocalCallout.ExpireTime)
            {
                LocalCalloutRecord callout = sh.Vision.LocalCallout;
                Vector3 toCalledEnemy = AiCore.Vec3(callout.EnemyPos.x - myPos.x, 0f, callout.EnemyPos.z - myPos.z);
                float callDistSq = AiCore.VecSqrMag(in toCalledEnemy);
                if (callDistSq > 0.25f)
                {
                    InsertClosestContact(toCalledEnemy, callDistSq * 0.45f, ref contactCount, ref c0, ref d0, ref c1, ref d1, ref c2, ref d2, ref c3, ref d3);
                }
            }

            // Personal LastKnownTarget memory (18s): don't forget the sector an enemy ducked behind 3s ago!
            if (sh.Vision.LastKnownTarget.LastSeenTime > 0f)
            {
                float lkAge = now - sh.Vision.LastKnownTarget.LastSeenTime;
                if (lkAge >= 0.25f && lkAge <= 1.80f && hasMySquad && sh.Vision.LastKnownTarget.WasInfantry)
                {
                    TryShareDefenderDoorwayCallout(soldier, mySquad, sh, sh.Vision.LastKnownTarget.LastSeenPos, now);
                }
                if (lkAge >= 0f && lkAge <= 18.0f)
                {
                    Vector3 toLk = AiCore.Vec3(sh.Vision.LastKnownTarget.LastSeenPos.x - myPos.x, 0f, sh.Vision.LastKnownTarget.LastSeenPos.z - myPos.z);
                    float lkSq = AiCore.VecSqrMag(in toLk);
                    if (lkSq > 0.25f)
                    {
                        float lkWeight = lkAge <= 6.0f ? 0.65f : 1.15f;
                        InsertClosestContact(toLk, lkSq * lkWeight, ref contactCount, ref c0, ref d0, ref c1, ref d1, ref c2, ref d2, ref c3, ref d3);
                    }
                }
            }

            AiCore.EnsureWorldSnapshot();

            if (mySqPtr != IntPtr.Zero)
            {
                if (_squadBlackboards.TryGetValue(mySqPtr, out SquadBlackboard sqBoard))
                {
                    if (sqBoard.HasActiveThreat)
                    {
                        Vector3 toSqThreat = AiCore.Vec3(sqBoard.ThreatPosition.x - myPos.x, 0f, sqBoard.ThreatPosition.z - myPos.z);
                        float sqTSq = AiCore.VecSqrMag(in toSqThreat);
                        if (sqTSq > 0.25f)
                        {
                            InsertClosestContact(toSqThreat, sqTSq * 0.65f, ref contactCount, ref c0, ref d0, ref c1, ref d1, ref c2, ref d2, ref c3, ref d3);
                        }
                    }
                    else if (sqBoard.LastKnownThreatTime > 0f && (now - sqBoard.LastKnownThreatTime) <= 20.0f)
                    {
                        Vector3 toRecentSqThreat = AiCore.Vec3(sqBoard.LastKnownThreatPos.x - myPos.x, 0f, sqBoard.LastKnownThreatPos.z - myPos.z);
                        float rSq = AiCore.VecSqrMag(in toRecentSqThreat);
                        if (rSq > 0.25f)
                        {
                            InsertClosestContact(toRecentSqThreat, rSq * 1.15f, ref contactCount, ref c0, ref d0, ref c1, ref d1, ref c2, ref d2, ref c3, ref d3);
                        }
                    }

                    if (sqBoard.IsConnectedToRadioNet &&
                        now < sqBoard.NetDirectiveExpireTime &&
                        AiCore.VecSqrMag(in sqBoard.NetDirectiveTargetPos) > 0.01f)
                    {
                        Vector3 toNetTarget = AiCore.Vec3(sqBoard.NetDirectiveTargetPos.x - myPos.x, 0f, sqBoard.NetDirectiveTargetPos.z - myPos.z);
                        float nSq = AiCore.VecSqrMag(in toNetTarget);
                        if (nSq > 4.0f * 4.0f && nSq <= 320.0f * 320.0f)
                        {
                            InsertClosestContact(toNetTarget, nSq * 1.35f, ref contactCount, ref c0, ref d0, ref c1, ref d1, ref c2, ref d2, ref c3, ref d3);
                        }
                    }
                }

                if (AiCore.TryGetSquadSnapshot(mySqPtr, out AiCore.SquadSnapshot mySqSnap) &&
                    mySqSnap.UnitCount > 0)
                {
                    var worldSoldiers = AiCore.WorldSoldiers;
                    int uEnd = mySqSnap.UnitStartIndex + mySqSnap.UnitCount;
                    for (int i = mySqSnap.UnitStartIndex; i < uEnd; i++)
                    {
                        AiCore.SoldierFastHandles mateH = worldSoldiers[i].Handles;
                        if (mateH == null || !AiCore.IsUnityAlive(mateH.Ai))
                            continue;
                        if (!AiCore.TryGetVisibleTargetCenterFast(mateH.Ai, out Vector3 mateEnemyPos, ignoreAirVehicles: true))
                            continue;

                        Vector3 toEnemy = AiCore.Vec3(mateEnemyPos.x - myPos.x, 0f, mateEnemyPos.z - myPos.z);
                        float dSq = AiCore.VecSqrMag(in toEnemy);
                        if (dSq > 0.25f)
                        {
                            InsertClosestContact(toEnemy, dSq * 0.55f, ref contactCount, ref c0, ref d0, ref c1, ref d1, ref c2, ref d2, ref c3, ref d3);
                        }
                    }
                }
            }

            // Acoustic Ring Buffer: distant small arms (~200m), tank cannons / emplacements (~260-340m), and artillery/explosions (~235-290m)
            if (VisionPatches.TryGetAudibleBattleDirection(myPos, myFaction, 9.0f, 11.0f, out Vector3 audibleVec, out float audibleEffDistSq))
            {
                InsertClosestContact(audibleVec, audibleEffDistSq, ref contactCount, ref c0, ref d0, ref c1, ref d1, ref c2, ref d2, ref c3, ref d3);
            }

            if (AiCore.TryGetNearestAudibleEnemyVehicle(myPos, myFaction, 155.0f, now, out Vector3 vehSoundPos, out _, out bool vehIsTank, out bool vehIsMoving))
            {
                Vector3 toVehSound = AiCore.Vec3(vehSoundPos.x - myPos.x, 0f, vehSoundPos.z - myPos.z);
                float vSq = AiCore.VecSqrMag(in toVehSound);
                if (vSq > 0.25f)
                {
                    float wMult = vehIsTank ? (vehIsMoving ? 0.80f : 1.15f) : (vehIsMoving ? 1.05f : 1.30f);
                    InsertClosestContact(toVehSound, vSq * wMult, ref contactCount, ref c0, ref d0, ref c1, ref d1, ref c2, ref d2, ref c3, ref d3);
                }
            }

            int sqCount = AiCore.WorldSquadCount;
            if (sqCount > 0)
            {
                var squads = AiCore.WorldSquads;
                var soldiers = AiCore.WorldSoldiers;

                for (int s = 0; s < sqCount; s++)
                {
                    ref AiCore.SquadSnapshot sqSnap = ref squads[s];
                    if (sqSnap.Ptr == mySqPtr || sqSnap.UnitCount == 0 || sqSnap.RefOnPlane || AiCore.AreSameSideFactions(myFaction, sqSnap.Faction))
                        continue;

                    Vector3 toSquad = AiCore.Vec3(sqSnap.RefPos.x - myPos.x, 0f, sqSnap.RefPos.z - myPos.z);
                    float dSq = AiCore.VecSqrMag(in toSquad);
                    // Allow stationary defenders to hear distant gunfire/battles up to 320m away so idle troops face the audible battle!
                    if (dSq > 320f * 320f || dSq < 0.25f)
                        continue;

                    bool isKnownContact = dSq <= 195f * 195f && sqSnap.IsSpottedOrAware;
                    Vector3 contactVector = toSquad;

                    if (!isKnownContact)
                    {
                        int end = sqSnap.UnitStartIndex + sqSnap.UnitCount;
                        for (int i = sqSnap.UnitStartIndex; i < end; i++)
                        {
                            ref AiCore.SoldierSnapshot uSnap = ref soldiers[i];
                            if ((dSq <= 180f * 180f && uSnap.IsSpotted) ||
                                (uSnap.Ptr != IntPtr.Zero && VisionPatches.HasFiredRecently(uSnap.Ref, 6.0f)))
                            {
                                isKnownContact = true;
                                contactVector = AiCore.Vec3(uSnap.Pos.x - myPos.x, 0f, uSnap.Pos.z - myPos.z);
                                dSq = AiCore.VecSqrMag(in contactVector);
                                if (dSq > 165f * 165f)
                                    dSq *= 1.35f; // Prioritize local (< 165m) contacts over distant audible gunfire
                                break;
                            }
                        }
                    }

                    if (!isKnownContact && !ReferenceEquals(myTask, null) && myTask.Pointer != IntPtr.Zero && dSq <= 55f * 55f)
                    {
                        if (myTask.IsInsideTaskArea(sqSnap.RefPos, 1.05f))
                        {
                            isKnownContact = true;
                        }
                    }

                    if (isKnownContact)
                    {
                        InsertClosestContact(contactVector, dSq, ref contactCount, ref c0, ref d0, ref c1, ref d1, ref c2, ref d2, ref c3, ref d3);
                    }
                }
            }

            AiCore.SoldierFastHandles pH = AiCore.CachedLocalPlayerHandles;
            if (pH != null &&
                AiCore.IsUnityAlive(pH.Ref) &&
                AiCore.IsUnityAlive(pH.Tr) &&
                AiCore.IsAliveFast(pH.Ref) &&
                !AiCore.AreSameSideFactions(myFaction, AiCore.GetCachedFaction(pH, now)))
            {
                Vector3 playerPos = AiCore.FastGetPosition(pH.Tr);
                Vector3 toPlayer = AiCore.Vec3(playerPos.x - myPos.x, 0f, playerPos.z - myPos.z);
                float pDistSq = AiCore.VecSqrMag(in toPlayer);
                if (pDistSq <= 175f * 175f && pDistSq > 0.25f)
                {
                    Soldier player = pH.Ref;
                    bool playerSquadAware = AiCore.CachedLocalPlayerSquadPtr != IntPtr.Zero &&
                                            AiCore.TryGetSquadSnapshot(AiCore.CachedLocalPlayerSquadPtr, out AiCore.SquadSnapshot pSqSnap) &&
                                            pSqSnap.IsSpottedOrAware;
                    bool playerIsKnown = player.IsSpotted ||
                                         VisionPatches.HasFiredRecently(player, 4.5f) ||
                                         playerSquadAware;

                    if (playerIsKnown)
                    {
                        InsertClosestContact(toPlayer, pDistSq, ref contactCount, ref c0, ref d0, ref c1, ref d1, ref c2, ref d2, ref c3, ref d3);
                    }
                }
            }

            long sqId = mySqPtr.ToInt64();
            bool radioConn = (mySqPtr != IntPtr.Zero && _squadBlackboards.TryGetValue(mySqPtr, out SquadBlackboard dsBoard)) &&
                             dsBoard.IsConnectedToRadioNet;
            if (EmergentRuntimeBridge.TryGetNearestDangerStampDirection(myFaction, myPos, sqId, radioConn, now, out Vector3 toStamp, out float stampDistSq))
            {
                InsertClosestContact(toStamp, stampDistSq * 1.25f, ref contactCount, ref c0, ref d0, ref c1, ref d1, ref c2, ref d2, ref c3, ref d3);
            }

            if (contactCount > 0)
            {
                hasActiveContact = true;
                // Avoid "% contactCount" index shifts when distant 3rd/4th contacts flicker in and out;
                // only split gaze between c0 and c1 when c1 is comparable in distance to c0.
                bool useSecondContact = contactCount >= 2 &&
                                        d1 <= d0 * 1.65f &&
                                        (AiCore.GetDeterministicHash(ptr, 41) & 1) == 1;
                Vector3 chosenBase = useSecondContact ? c1 : c0;
                float maxFan = (soldier.hasMg || soldier.isMarksMan) ? 8f : 14f;
                watchDir = PickClearWatchDirection(soldier, myPos, chosenBase, maxFan);
            }
            else
            {
                hasActiveContact = false;
                Vector3 fallbackBase = AiCore.FastGetForward(sh.Tr);
                bool foundObjectiveDir = false;

                // Prefer facing the squad's assigned objective when outside its perimeter so idle troops
                // look toward the contested battle area rather than an off-axis rear map edge!
                if (!ReferenceEquals(myTask, null) && myTask.Pointer != IntPtr.Zero && !myTask.IsInsideTaskArea(myPos, 0.90f))
                {
                    Vector3 taskDest = myTask.GetTaskDestination();
                    Vector3 toTask = AiCore.Vec3(taskDest.x - myPos.x, 0f, taskDest.z - myPos.z);
                    if (AiCore.VecSqrMag(in toTask) > 16.0f * 16.0f)
                    {
                        fallbackBase = toTask;
                        foundObjectiveDir = true;
                    }
                }

                if (!foundObjectiveDir &&
                    AiCore.TryGetNearestEnemyOrContestedObjectiveDirection(myFaction, myPos, out Vector3 contestedObjDir))
                {
                    fallbackBase = contestedObjDir;
                    foundObjectiveDir = true;
                }

                if (!foundObjectiveDir && AiCore.TryGetEnemySpawnDirection(myFaction, myPos, out Vector3 enemySpawnDir))
                {
                    fallbackBase = enemySpawnDir;
                }
                watchDir = PickClearWatchDirection(soldier, myPos, fallbackBase, 24f);
            }

            // Directional hysteresis: keep previous watch direction if the new sector is within ~25 degrees
            if (hadPrevCache &&
                cached.HasActiveContact == hasActiveContact &&
                AiCore.VecSqrMag(in cached.WatchDir) > 0.01f &&
                AiCore.VecSqrMag(in watchDir) > 0.01f &&
                AiCore.VecDot(in cached.WatchDir, in watchDir) >= 0.90f)
            {
                watchDir = cached.WatchDir;
            }

            float sectorJitter = (AiCore.GetDeterministicHash(ptr, 53) % 160) * 0.01f;
            float cacheDuration = hasActiveContact ? 2.80f : 4.50f;
            sh.Vision.ThreatSector = new ThreatSectorCache
            {
                ExpireTime = now + cacheDuration + sectorJitter,
                WatchDir = watchDir,
                HasActiveContact = hasActiveContact
            };

            return AiCore.VecSqrMag(in watchDir) > 0.01f;
        }

        private static bool IsBotSeekingCoverOrFallback(
            AiCore.SoldierFastHandles h,
            AiCore.CachedDestKind destKind,
            float now)
        {
            if (h == null)
                return false;

            if (destKind == AiCore.CachedDestKind.CombatCover && !AiCore.IsOnCoverFast(h))
                return true;

            if (now < h.MoveOverride.ExpireTime &&
                (h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.EmergencyFallback ||
                 h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.VehicleEvade ||
                 h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.GrenadeReflex))
            {
                return true;
            }

            if (h.Emergent.HasDecision)
            {
                var step0 = h.Emergent.CurrentDecision.Step0;
                if (step0 == EmergentEngine.EmergentActionId.SeekCover ||
                    step0 == EmergentEngine.EmergentActionId.RepositionWallSide ||
                    step0 == EmergentEngine.EmergentActionId.FallbackRegroup ||
                    step0 == EmergentEngine.EmergentActionId.EvadeGrenade ||
                    (step0 == EmergentEngine.EmergentActionId.PopSmoke &&
                     h.Emergent.CurrentDecision.Step1 == EmergentEngine.EmergentActionId.FallbackRegroup))
                {
                    return true;
                }
            }

            if (now < h.Goap.Plan.PlanExpireTime && h.Goap.Plan.IsEvacuatingBailedCrew)
                return true;

            return IsInIndividualOrGoapFallback(h.Ptr, now);
        }

        private static bool IsCloseAssaultWeaponFast(Soldier soldier)
        {
            if (!AiCore.IsUnityAlive(soldier))
                return false;

            GenericGun gun = soldier.GetHeldGun();
            if (!AiCore.IsUnityAlive(gun))
                return false;

            if (gun.automaticFire && !soldier.hasMg && !soldier.IsGunner())
                return true;

            BulletData bd = gun.GetBulletData();
            return !ReferenceEquals(bd, null) && bd.Pointer != IntPtr.Zero && AiCore.IsBulletShotgunFast(bd);
        }

        private static bool TryGetActiveCornerPieDirection(
            SoldierAI ai,
            AiCore.SoldierFastHandles h,
            out Vector3 pieLookDir,
            out bool raiseRifle)
        {
            pieLookDir = AiCore.VecZero;
            raiseRifle = false;
            if (h == null || !AiCore.IsUnityAlive(h.Tr) || !AiCore.IsUnityAlive(h.Ref))
                return false;

            Soldier soldier = h.Ref;
            float now = AiCore.FastTime;

            CornerPieState cached = h.Vision.CornerPie;
            bool hadCache = cached.NextRefreshTime > 0f;
            if (hadCache && now < cached.NextRefreshTime)
            {
                if (!cached.IsPieing || !cached.RaiseRifle || soldier.isTowardWallTps)
                    return false;

                pieLookDir = cached.PieLookDir;
                raiseRifle = cached.RaiseRifle;
                return AiCore.VecSqrMag(in pieLookDir) > 0.01f;
            }

            var path = AiCore.GetCachedAiPath(h, ai);
            int fastNodes = (!ReferenceEquals(path, null) && path.Pointer != IntPtr.Zero)
                ? AiCore.GetPathNodesCountFast(path.Pointer)
                : 0;
            if (ReferenceEquals(path, null) ||
                path.Pointer == IntPtr.Zero ||
                (fastNodes >= 0 ? fastNodes : path.NodesCount) < 2 ||
                soldier.isTowardWallTps)
            {
                h.Vision.CornerPie = new CornerPieState { NextRefreshTime = now + 0.32f, IsPieing = false };
                return false;
            }

            Vector3 myPos = AiCore.GetCachedPosition(h, AiCore.FastFrameCount);
            if (!AiCore.TryGetCurrentPathNodePoint(path, out Vector3 node0))
            {
                h.Vision.CornerPie = new CornerPieState { NextRefreshTime = now + 0.26f, IsPieing = false };
                return false;
            }
            Vector3 toCorner = AiCore.Vec3(node0.x - myPos.x, 0f, node0.z - myPos.z);
            float distToCornerSq = AiCore.VecSqrMag(in toCorner);
            if (distToCornerSq < 0.45f * 0.45f || distToCornerSq > 2.55f * 2.55f)
            {
                h.Vision.CornerPie = new CornerPieState { NextRefreshTime = now + 0.26f, IsPieing = false };
                return false;
            }

            bool indoor = AiCore.HasLowCeilingOverhead(myPos, 4.2f);
            if (!indoor)
            {
                // Restrict CornerPie strictly to indoor rooms/corridors so outdoor terrain/hedges never trigger sideways strafing.
                h.Vision.CornerPie = new CornerPieState { NextRefreshTime = now + 0.34f, IsPieing = false };
                return false;
            }
            raiseRifle = true;

            float distToCorner = AiCore.Sqrt(distToCornerSq);
            Vector3 seg0 = AiCore.VecScale(in toCorner, 1f / distToCorner);
            Vector3 node1;

            // Reuse cached node1 when approaching the exact same corner node0 so path.A(1) (Stack.GetEnumerator)
            // and the blind-corner raycast only run ONCE per corner instead of every 0.16s!
            if (hadCache && cached.HasVerifiedCorner && AiCore.VecDistSq(in node0, in cached.CachedNode0) <= 0.09f)
            {
                if (!cached.IsPieing)
                {
                    cached.NextRefreshTime = now + 0.30f;
                    h.Vision.CornerPie = cached;
                    return false;
                }
                node1 = cached.CachedNode1;
            }
            else
            {
                node1 = path.A(1);
                Vector3 checkSeg1 = AiCore.Vec3(node1.x - node0.x, 0f, node1.z - node0.z);
                float checkSeg1Sq = AiCore.VecSqrMag(in checkSeg1);
                if (checkSeg1Sq < 0.64f)
                {
                    h.Vision.CornerPie = new CornerPieState { NextRefreshTime = now + 0.30f, IsPieing = false, HasVerifiedCorner = true, CachedNode0 = node0, CachedNode1 = node1 };
                    return false;
                }

                Vector3 checkSeg1Norm = AiCore.VecScale(in checkSeg1, 1f / AiCore.Sqrt(checkSeg1Sq));
                float bendAngle = AiCore.VecAngle(in seg0, in checkSeg1Norm);
                if (bendAngle < 28f || bendAngle > 115f)
                {
                    h.Vision.CornerPie = new CornerPieState { NextRefreshTime = now + 0.30f, IsPieing = false, HasVerifiedCorner = true, CachedNode0 = node0, CachedNode1 = node1 };
                    return false;
                }

                // Confirm an actual solid wall/doorframe/trench corner blocks direct sight to node1 ("blind corner")!
                Vector3 eyePos = AiCore.Vec3(myPos.x, myPos.y + 0.95f, myPos.z);
                Vector3 beyondPt = AiCore.Vec3(node1.x, node1.y + 0.95f, node1.z);
                Vector3 toBeyond = AiCore.VecSub(in beyondPt, in eyePos);
                float beyondDist = AiCore.VecMag(in toBeyond);
                if (beyondDist < 1.2f ||
                    !AiCore.IsDirectionBlockedByEnvironment(eyePos, AiCore.VecScale(in toBeyond, 1f / beyondDist), AiCore.Min(beyondDist - 0.3f, 6.2f), h.RootTr))
                {
                    h.Vision.CornerPie = new CornerPieState { NextRefreshTime = now + 0.30f, IsPieing = false, HasVerifiedCorner = true, CachedNode0 = node0, CachedNode1 = node1 };
                    return false;
                }
            }

            Vector3 seg1 = AiCore.Vec3(node1.x - node0.x, 0f, node1.z - node0.z);
            float seg1Sq = AiCore.VecSqrMag(in seg1);
            if (seg1Sq < 0.04f)
                return false;
            seg1 = AiCore.VecScale(in seg1, 1f / AiCore.Sqrt(seg1Sq));

            // Smoothly "slice the pie" within <= 38 deg of travel vector seg0 so the aimed 4-way diagonal
            // walk/jog blend tree stays crisp with zero sideways foot-skating!
            float pieT = AiCore.Clamp01(1.0f - (distToCorner - 0.45f) / 2.10f);
            float frac = 0.28f + 0.44f * pieT;
            Vector3 slerpApprox = AiCore.Vec3(
                seg0.x + (seg1.x - seg0.x) * frac,
                0f,
                seg0.z + (seg1.z - seg0.z) * frac);
            Vector3 desiredPie = AiCore.VecNorm(in slerpApprox);
            float rawAngle = AiCore.VecHorizAngle(in seg0, in desiredPie);
            if (rawAngle > 38f)
            {
                float crossY = seg0.z * desiredPie.x - seg0.x * desiredPie.z;
                pieLookDir = AiCore.VecRotateY(in seg0, crossY >= 0f ? 38f : -38f);
            }
            else
            {
                pieLookDir = desiredPie;
            }

            h.Vision.CornerPie = new CornerPieState
            {
                NextRefreshTime = now + 0.14f,
                IsPieing = true,
                RaiseRifle = true,
                HasVerifiedCorner = true,
                PieLookDir = pieLookDir,
                CachedNode0 = node0,
                CachedNode1 = node1
            };

            if (now >= h.Vision.NextCornerPieCountTime)
            {
                h.Vision.NextCornerPieCountTime = now + 4.5f;
                CornerPiesExecutedCount++;
            }
            return true;
        }

        internal static bool _inMovementRoutine;

        // =====================================================================
        // Corner-Pieing & Stationary Threat-Sector Gaze (SoldierAI.MovementRoutine)
        // =====================================================================
        [HarmonyPatch(typeof(SoldierAI), nameof(SoldierAI.MovementRoutine))]
        [NativeDetourTarget(typeof(SoldierAI), nameof(SoldierAI.MovementRoutine), typeof(float))]
        [CompatDomain(CompatYieldFlags.SmartTankCrewRepair)]
        public static class SoldierAI_MovementRoutine_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate void NativeMovementRoutineDelegate(IntPtr selfPtr, float deltaTime, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeMovementRoutineDelegate _nativeDetourDelegate;
            private static NativeMovementRoutineDelegate _origMovementRoutine;

            public struct MovementRoutineState
            {
                public long ProfStart;
                public AiCore.SoldierFastHandles Handles;
                public AiCore.CachedDestKind DestKind;
                public bool PieHandled;
                public bool SkipPostfix;
                public bool RelaxedCarryBodyAnim;
                public float SavedStopBodyAnimEnd;
            }

            // Vanilla Soldier.CarryBody sets stopBodyAnim_end = Time.time + 100000f, which makes
            // SoldierAI.IsMoving() return false even though Soldier.Move exempts IsCarryingBody().
            private static void TryRelaxCarryBodyAnimForMovementRoutine(ref MovementRoutineState state)
            {
                if (state.Handles == null || !AiCore.IsUnityAlive(state.Handles.Ref))
                    return;

                Soldier s = state.Handles.Ref;
                float now = AiCore.FastTime;
                if (AiCore.IsCarryingBodyFast(s) && s.stopBodyAnim_end > now + 60.0f)
                {
                    state.SavedStopBodyAnimEnd = s.stopBodyAnim_end;
                    state.RelaxedCarryBodyAnim = true;
                    s.stopBodyAnim_end = now - 0.01f;
                }
            }

            private static void RestoreCarryBodyAnimAfterMovementRoutine(ref MovementRoutineState state)
            {
                if (!state.RelaxedCarryBodyAnim)
                    return;

                state.RelaxedCarryBodyAnim = false;
                if (state.Handles != null && AiCore.IsUnityAlive(state.Handles.Ref))
                {
                    Soldier s = state.Handles.Ref;
                    if (AiCore.IsCarryingBodyFast(s) && s.stopBodyAnim_end < state.SavedStopBodyAnimEnd)
                        s.stopBodyAnim_end = state.SavedStopBodyAnimEnd;
                }
            }

            internal static bool InstallNativeDetour()
            {
                return NativeDetourHelper.TryInstall<SoldierAI, NativeMovementRoutineDelegate>(
                    "NativeMethodInfoPtr_MovementRoutine_Private_Void_Single_0",
                    "MovementRoutine",
                    "System.Void",
                    NativeMovementRoutineDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origMovementRoutine,
                    "System.Single");
            }

            private static void NativeMovementRoutineDetour(IntPtr selfPtr, float deltaTime, IntPtr methodInfo)
            {
                long profStart = HitchProfiler.Begin();
                _inMovementRoutine = true;
                try
                {
                    if (!VisionConfig.EnableMod.Value || selfPtr == IntPtr.Zero)
                    {
                        _origMovementRoutine?.Invoke(selfPtr, deltaTime, methodInfo);
                        return;
                    }

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandlesByAiPtr(selfPtr);
                    if (h == null || ReferenceEquals(h.Ai, null))
                    {
                        _origMovementRoutine?.Invoke(selfPtr, deltaTime, methodInfo);
                        return;
                    }

                    MovementRoutineState state = new MovementRoutineState { ProfStart = profStart };
                    if (EvaluateMovementRoutinePrefix(h, h.Ai, deltaTime, ref state))
                    {
                        TryRelaxCarryBodyAnimForMovementRoutine(ref state);
                        try
                        {
                            _origMovementRoutine?.Invoke(selfPtr, deltaTime, methodInfo);
                        }
                        finally
                        {
                            RestoreCarryBodyAnimAfterMovementRoutine(ref state);
                        }
                    }

                    EvaluateMovementRoutinePostfix(deltaTime, ref state);
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("MovementRoutineDetour", ex);
                    try { _origMovementRoutine?.Invoke(selfPtr, deltaTime, methodInfo); } catch { }
                }
                finally
                {
                    _inMovementRoutine = false;
                    HitchProfiler.End(HitchBucket.MovementRoutine, profStart);
                }
            }

            private static void TryEnqueueAcousticUrgentWake(AiCore.SoldierFastHandles h, SoldierAI ai, float now)
            {
                if (h == null)
                    return;

                IntPtr visPtr = AiCore.GetRawVisibleTargetPtr(ai);
                if (visPtr != IntPtr.Zero && ai.distFromTarget <= 16.0f)
                    return;

                if (now >= h.Vision.LastProximityWakeTime + 0.65f || now < h.Vision.LastProximityWakeTime)
                {
                    AiCore.EnqueueUrgentUnderFireWake(h, now + 0.10f);
                    h.Vision.LastProximityWakeTime = now;
                    if (visPtr != IntPtr.Zero)
                        AiCore.TotalCqbTargetSwitchWakes++;
                }
            }

            public static bool Prefix(SoldierAI __instance, float __0, out MovementRoutineState __state)
            {
                _inMovementRoutine = true;
                __state = new MovementRoutineState { ProfStart = HitchProfiler.Begin() };
                try
                {
                    if (!VisionConfig.EnableMod.Value || ReferenceEquals(__instance, null))
                        return true;

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandlesByAi(__instance);
                    bool runOrig = EvaluateMovementRoutinePrefix(h, __instance, __0, ref __state);
                    if (runOrig)
                        TryRelaxCarryBodyAnimForMovementRoutine(ref __state);
                    return runOrig;
                }
                catch { }
                return true;
            }

            private static bool EvaluateMovementRoutinePrefix(
                AiCore.SoldierFastHandles h,
                SoldierAI __instance,
                float __0,
                ref MovementRoutineState __state)
            {
                try
                {
                    if (!AiCore.IsLocallyOwnedBot(h) || ModCompat.IsExternalRescueBot(h.Ref))
                        return true;

                    __state.Handles = h;
                    Soldier soldier = h.Ref;
                    float throwNow = AiCore.FastTime;
                    if (!AiCore.IsSoldierInVehicleOrTransition(soldier) &&
                        !AiCore.HasSurrendedFast(soldier) &&
                        !AiCore.IsCarriedFast(soldier))
                    {
                        if (SoldierOrderArbiter.GetActivePriority(in h.OrderLease, throwNow) >= SoldierOrderPriority.GrenadeEvade)
                        {
                            h.HasQueuedThrow = false;
                            h.QueuedThrowItem = null;
                        }
                        else if (h.HasQueuedThrow)
                        {
                            if (throwNow > h.QueuedThrowDeadline || !soldier.IsAlive || soldier.IsInjured)
                            {
                                h.HasQueuedThrow = false;
                                h.QueuedThrowItem = null;
                            }
                            else
                            {
                                __state.PieHandled = true;
                                if (__instance.IsMoving())
                                    __instance.Stop(false);
                                soldier.StopMove(soldier.m_pose, __0);
                                AiCore.RotateBodyWithoutRaisingGun(soldier, h.Combat.PendingThrowFaceDir, __0, 420f, unwindTorsoTwist: true);

                                if (soldier.stopBodyAnim_end <= throwNow &&
                                    AiCore.HorizontalAngleToDirection(soldier, h.Combat.PendingThrowFaceDir) <= 28.0f)
                                {
                                    Soldier_Throw_Patch.ExecuteQueuedThrowNow(soldier, h);
                                }
                                return false;
                            }
                        }
                        else if (throwNow < h.Combat.PendingThrowFaceUntil &&
                                 AiCore.IsInHandsAnimationFast(soldier, throwNow) &&
                                 AiCore.VecSqrMag(in h.Combat.PendingThrowFaceDir) > 0.01f)
                        {
                            __state.PieHandled = true;
                            if (__instance.IsMoving())
                                __instance.Stop(false);
                            soldier.StopMove(soldier.m_pose, __0);
                            AiCore.RotateBodyWithoutRaisingGun(soldier, h.Combat.PendingThrowFaceDir, __0, 420f, unwindTorsoTwist: true);
                            return false;
                        }
                    }

                    int frameCount = AiCore.FastFrameCount;
                    if (h.Vision.LastMovementRoutineRenderFrame == frameCount && frameCount > 0)
                    {
                        __state.SkipPostfix = true;
                        switch (h.Vision.LastMovementRoutineCatchUpMode)
                        {
                            case 1:
                                __state.PieHandled = true;
                                soldier.SetGunTriggerPressed(false);
                                __instance.MoveOptimized(true, __0);
                                return false;
                            case 2:
                                __state.PieHandled = true;
                                soldier.SetGunTriggerPressed(false);
                                __instance.MoveOptimized(false, __0);
                                return false;
                            case 3:
                                __state.PieHandled = true;
                                soldier.SetGunTriggerPressed(false);
                                __instance.MoveFPSOptimized(0.88f, __0);
                                soldier.RotateToward(h.Vision.CornerPie.PieLookDir, __0);
                                return false;
                            case 4:
                                __state.PieHandled = true;
                                __instance.MoveFPSOptimized(1.0f, __0);
                                if (AiCore.VecSqrMag(in h.Combat.PointBlankFaceDir) > 0.01f)
                                    AiCore.RotateSoldierClamped(soldier, h.Combat.PointBlankFaceDir, __0 * 1.8f, 360f);
                                return false;
                            case 5:
                                __state.PieHandled = true;
                                __instance.MoveFPSOptimized(h.Combat.MovingFireSpeedMult, __0);
                                if (AiCore.HasEnemyAndCanFireAtHimFast(__instance) && AiCore.GetRawVisibleTargetPtr(__instance) != IntPtr.Zero)
                                    __instance.RotateAndFireToward(h.Combat.MovingFireTargetPos, __0);
                                return false;
                            default:
                                return true;
                        }
                    }

                    h.Vision.LastMovementRoutineRenderFrame = frameCount;
                    h.Vision.LastMovementRoutineCatchUpMode = 0;

                    AiCore.CachedDestKind destKind = AiCore.ResolveTargetDestination(h);
                    __state.DestKind = destKind;

                    // Tank Crew Repair Priority: while assigned to a VehicleRepairTask, keep allowFireAtEnemy false
                    // (unless an enemy is point-blank <= 6.0m) so the crewman sprints to the sheltered hull side and
                    // repairs immediately without stopping to duel with a pistol/SMG!
                    if (ModCompat.IsEnabled(VisionConfig.EnableSmartTankCrewRepair, CompatYieldFlags.SmartTankCrewRepair) &&
                        destKind == AiCore.CachedDestKind.VehicleRepair)
                    {
                        bool pointBlankSelfDefense = AiCore.HasEnemyAndCanFireAtHimFast(__instance) &&
                                                     __instance.distFromTarget > 0.1f &&
                                                     __instance.distFromTarget <= 6.0f;
                        if (!pointBlankSelfDefense)
                        {
                            __instance.allowFireAtEnemy = false;
                            __instance.shotFiresEnd = 0f;
                            soldier.SetGunTriggerPressed(false);
                        }
                    }

                    float now = AiCore.FastTime;
                    if (AiCore.IsCarriedFast(soldier) ||
                        AiCore.IsSoldierInVehicleOrTransition(soldier) ||
                        AiCore.HasHeldMortarCached(h, __instance, now) ||
                        AiCore.HasSurrendedFast(soldier))
                    {
                        return true;
                    }

                    Vector3 myPos = AiCore.IsUnityAlive(h.Tr) ? AiCore.GetCachedPosition(h, frameCount) : AiCore.VecZero;
                    bool hasActiveEscapeMove = HasActiveEscapeOrMoveIntent(__instance, soldier, h, now);

                    if (__instance.actualPose == SoldierPose.Prone && hasActiveEscapeMove)
                    {
                        __instance.actualPose = SoldierPose.Crouch;
                    }

                    if (!AiCore.IsMovingFast(h, __instance, now) && !hasActiveEscapeMove)
                    {
                        // Native MovementRoutine (0x18055D4BD) skips RotateAndFireToward even when stationary if moveLookingTarget is false!
                        if (AiCore.HasEnemyAndCanFireAtHimFast(__instance))
                        {
                            bool statSupSlow = AiCore.HasMovementsSlowedFast(soldier, now);
                            if (!statSupSlow ||
                                (__instance.distFromTarget <= 8.0f &&
                                 VeteranAndTacticsPatches.GetCloseAmbushSuppressionResponse(soldier, __instance.distFromTarget) != CloseAmbushSuppressionResponse.None))
                            {
                                if (statSupSlow && soldier.suppress_time_end > now)
                                    soldier.suppress_time_end = 0f;
                                __instance.moveLookingTarget = true;
                            }
                        }

                        // Frame-1 Kneel on Committed Firing Halt (don't wait ~0.8s for next SequentialUpdate tick)
                        if (IsInCommittedFiringHalt(h.Ptr, now) &&
                            soldier.m_pose == SoldierPose.Idle &&
                            !soldier.isInBodyAnimation &&
                            !AiCore.UsingBipodFast(soldier) &&
                            !AiCore.IsBipodTransitioningFast(soldier))
                        {
                            SetBotPose(__instance, soldier, SoldierPose.Crouch);
                        }

                        return true;
                    }

                    // --- Moving Branch (IsMoving == true) ---
                    if (AiCore.IsInBodyAnimationFast(soldier, now) ||
                        AiCore.UsingBipodFast(soldier) ||
                        AiCore.IsBipodTransitioningFast(soldier))
                    {
                        return true;
                    }

                    Vector3 endpoint = GetCachedMoveEndpoint(h, __instance, soldier, out int nodesCount);
                    float remDistSq = AiCore.IsUnityAlive(h.Tr) ? AiCore.VecDistSq(in endpoint, in myPos) : 100f;

                    // Priority live-grenade sprint escape: exclusive control, blind to enemies, immediate escape heading,
                    // crisp turnaround pivot (drop sprint on >55 deg turns), and brace once at safe distance.
                    if (h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.GrenadeReflex &&
                        now < h.MoveOverride.ExpireTime)
                    {
                        ClearCombatTargetingForGrenadeEscape(__instance, soldier, h);

                        Vector3 toEsc = AiCore.Vec3(h.MoveOverride.Dest.x - myPos.x, 0f, h.MoveOverride.Dest.z - myPos.z);
                        float escDistSq = AiCore.VecSqrMag(in toEsc);
                        bool bracedAtEsc = Logic.GrenadeAvoidancePolicy.ShouldStayBracedAtEscapeDest(
                            escDistSq,
                            AiCore.Abs(h.MoveOverride.Dest.y - myPos.y),
                            h.Combat.GrenadeBracingAtEscape);
                        h.Combat.GrenadeBracingAtEscape = bracedAtEsc;
                        if (!bracedAtEsc)
                        {
                            if (soldier.m_pose != SoldierPose.Idle)
                                SetBotPose(__instance, soldier, SoldierPose.Idle, true);

                            float escDist = AiCore.Sqrt(escDistSq);
                            Vector3 steerDir = __instance.dir;
                            steerDir.y = 0f;
                            if (h.Combat.GrenadeEscapeDirectLine ||
                                !AiCore.HasPathFast(__instance) ||
                                AiCore.HasPathRequestFast(__instance) ||
                                AiCore.VecSqrMag(in steerDir) < 0.01f)
                            {
                                steerDir = AiCore.VecScale(in toEsc, 1f / escDist);
                                __instance.dir = steerDir;
                            }

                            float turnDeg = 0f;
                            if (AiCore.IsUnityAlive(h.Tr))
                            {
                                Vector3 fwd = AiCore.GetCachedForward(h, frameCount);
                                fwd.y = 0f;
                                if (AiCore.VecSqrMag(in fwd) > 0.01f && AiCore.VecSqrMag(in steerDir) > 0.01f)
                                    turnDeg = AiCore.VecAngle(in fwd, in steerDir);
                            }

                            if (turnDeg > 55.0f)
                                AiCore.RotateSoldierClamped(soldier, steerDir, __0, 540f);

                            bool shouldSprint = Logic.GrenadeAvoidancePolicy.ShouldSprintDuringGrenadeEscape(turnDeg, escDist);
                            __state.PieHandled = true;
                            h.Vision.LastMovementRoutineCatchUpMode = shouldSprint ? (byte)1 : (byte)2;
                            __instance.MoveOptimized(shouldSprint, __0);
                            return false;
                        }

                        if (__instance.IsMoving())
                            __instance.Stop(false);
                        SoldierPose bracePose = (h.Combat.GrenadeBraceProne &&
                                                 !(VisionConfig.EnableBridgeCrossingDiscipline.Value && AiCore.IsOnBridgeOrNarrowCrossing(myPos)))
                            ? SoldierPose.Prone
                            : SoldierPose.Crouch;
                        if (soldier.m_pose != bracePose)
                            SetBotPose(__instance, soldier, bracePose, true);
                        __state.PieHandled = true;
                        h.Vision.LastMovementRoutineCatchUpMode = 0;
                        soldier.StopMove(soldier.m_pose, __0);
                        return false;
                    }
                    else if (h.Combat.GrenadeBracingAtEscape)
                    {
                        h.Combat.GrenadeBracingAtEscape = false;
                    }

                    // Yield/Hold-Short for actively firing or mounted friendly player sightline
                    if (now < h.Combat.PlayerFireLaneHoldUntil &&
                        !AiCore.IsChargingFast(h, now) &&
                        !soldier.isBleeding &&
                        !hasActiveEscapeMove &&
                        !AiCore.IsCarryingBodyFast(soldier))
                    {
                        if (__instance.IsMoving())
                            __instance.Stop(false);
                        if (soldier.m_pose == SoldierPose.Idle && AiCore.CanBotChangePoseAutonomously(soldier))
                            SetBotPose(__instance, soldier, SoldierPose.Crouch, true);
                        soldier.StopMove(soldier.m_pose, __0);
                        __state.PieHandled = true;
                        h.Vision.LastMovementRoutineCatchUpMode = 0;
                        return false;
                    }

                    bool isChargingMoveFire = AiCore.IsChargingFast(h, now);
                    bool seekingCoverOrFallback = IsBotSeekingCoverOrFallback(h, destKind, now);

                    // Frame-1 Prone-Crawl Recovery: never keep belly-crawling while moving once hands/bandage lock ends.
                    // Lift straight to Idle (or Crouch for short shifts, reloads, repair, stealth, or < 0.8m overhangs).
                    if (soldier.m_pose == SoldierPose.Prone)
                    {
                        bool intentionalBandageHold =
                            now < h.Stance.BandageLowPoseUntil &&
                            (soldier.isBleeding || soldier.stopHandsAnim_end > now) &&
                            !(h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.GrenadeReflex && now < h.MoveOverride.ExpireTime) &&
                            !(h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.VehicleEvade && now < h.MoveOverride.ExpireTime);
                        if (intentionalBandageHold)
                        {
                            __instance.Stop(true);
                            return true;
                        }

                        if ((AiCore.HasPathFast(__instance) || __instance.moveDirectlyToward_end > now || hasActiveEscapeMove) &&
                            now >= h.Stance.NextStandLiftAttemptTime)
                        {
                            if (now < soldier.stopHandsAnim_end)
                            {
                                __instance.actualPose = SoldierPose.Crouch;
                                h.Stance.NextStandLiftAttemptTime = soldier.stopHandsAnim_end;
                                if (now < h.Stance.BandageLowPoseUntil &&
                                    !(h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.GrenadeReflex && now < h.MoveOverride.ExpireTime))
                                {
                                    __instance.Stop(false);
                                    return true;
                                }
                            }
                            else
                            {
                                bool stealthCrouch = ShouldBotStealthCrouch(__instance, soldier, h, now);

                                SoldierPose desiredMovePose = (destKind == AiCore.CachedDestKind.VehicleRepair ||
                                                               AiCore.IsReloadingFast(soldier) ||
                                                               AiCore.IsInHandsAnimationFast(soldier, now))
                                    ? SoldierPose.Crouch
                                    : GetDesiredMovingPose(__instance, soldier, remDistSq, AiCore.GetSuppressionFast(soldier), stealthCrouch);
                                SetBotPose(__instance, soldier, desiredMovePose, true);
                            }
                        }
                    }
                    // Frame-1 Rise from Crouch to Upright Sprint when starting or resuming a bound (eliminates 0.8s crouch-waddle lag)
                    else if (CoverAndStancePolicy.ShouldRiseFromCrouchOnMoveStart(
                                 remDistSq,
                                 AiCore.HasEnemyAndCanFireAtHimFast(__instance) &&
                                 !seekingCoverOrFallback &&
                                 !isChargingMoveFire &&
                                 __instance.distFromTarget > 0.1f &&
                                 __instance.distFromTarget <= 14.0f,
                                 isChargingMoveFire) &&
                             destKind != AiCore.CachedDestKind.VehicleRepair &&
                             !__instance.knifeCharge &&
                             (AiCore.HasPathFast(__instance) || __instance.moveDirectlyToward_end > now) &&
                             now >= h.Stance.StanceDropHoldFireUntil &&
                             now >= h.Stance.NextStandLiftAttemptTime &&
                             now >= h.Stance.CombatCrouchLockUntil &&
                             now >= h.Stance.PostDuckCrouchFloorUntil &&
                             now >= h.Stance.PoseLockUntil &&
                             now >= h.Combat.NextFriendlyStepAsideTime &&
                             (soldier.m_pose != SoldierPose.Idle || __instance.actualPose != SoldierPose.Idle) &&
                             !AiCore.IsInHandsAnimationFast(soldier, now) &&
                             !AiCore.IsReloadingFast(soldier))
                    {
                        bool stealthCrouch = ShouldBotStealthCrouch(__instance, soldier, h, now);
                        if (GetDesiredMovingPose(__instance, soldier, remDistSq, AiCore.GetSuppressionFast(soldier), stealthCrouch) == SoldierPose.Idle)
                        {
                            SetBotPose(__instance, soldier, SoldierPose.Idle, false);
                        }
                    }

                    if (__instance.moveDirectlyToward_end > now)
                    {
                        float moveTargetDist = __instance.distFromTarget;
                        if (AiCore.HasEnemyAndCanFireAtHimFast(__instance) &&
                            soldier.m_pose != SoldierPose.Prone &&
                            AiCore.IsUnityAlive(h.Tr) &&
                            AiCore.TryGetVisibleTargetCenterFast(__instance, out Vector3 mdEnemyPos))
                        {
                            bool mdSupSlow = AiCore.HasMovementsSlowedFast(soldier, now);
                            bool mdCanMoveFire = !mdSupSlow;
                            bool mdSnapshotPause = false;
                            if (mdSupSlow && moveTargetDist <= 8.0f)
                            {
                                var mdAmb = VeteranAndTacticsPatches.GetCloseAmbushSuppressionResponse(soldier, moveTargetDist);
                                if (mdAmb != CloseAmbushSuppressionResponse.None)
                                {
                                    if (soldier.suppress_time_end > now)
                                        soldier.suppress_time_end = 0f;
                                    mdCanMoveFire = mdAmb == CloseAmbushSuppressionResponse.SmgReturnFireMoving;
                                    mdSnapshotPause = mdAmb == CloseAmbushSuppressionResponse.RiflePauseSnapshot;
                                }
                            }
                            if (mdCanMoveFire || mdSnapshotPause)
                            {
                                Vector3 mdFwd = __instance.dir;
                                mdFwd.y = 0f;
                                if (AiCore.VecSqrMag(in mdFwd) < 0.01f)
                                {
                                    mdFwd = AiCore.GetCachedForward(h, frameCount);
                                    mdFwd.y = 0f;
                                }
                                Vector3 toMdEnemy = AiCore.Vec3(mdEnemyPos.x - myPos.x, 0f, mdEnemyPos.z - myPos.z);
                                float mdDistSq = AiCore.VecSqrMag(in toMdEnemy);
                                if (mdDistSq > 0.01f && mdDistSq <= 16.0f * 16.0f &&
                                    AiCore.VecSqrMag(in mdFwd) > 0.01f)
                                {
                                    float mdAngle = AiCore.VecAngle(in mdFwd, in toMdEnemy);
                                    bool useMdSnapshot = mdSnapshotPause && mdDistSq <= 14.0f * 14.0f && mdAngle <= 78f;
                                    bool useMdStrafe = !mdSnapshotPause && CoverAndStancePolicy.ShouldUseCqbMovingFireStrafe(
                                        mdAngle,
                                        mdDistSq,
                                        IsCloseAssaultWeaponFast(soldier),
                                        isChargingMoveFire,
                                        seekingCoverOrFallback);
                                    if (useMdSnapshot || useMdStrafe)
                                    {
                                        __instance.moveLookingTarget = true;
                                        if (useMdSnapshot)
                                        {
                                            if (__instance.IsMoving())
                                                __instance.Stop(false);
                                            soldier.StopMove(soldier.m_pose, __0);
                                            __instance.RotateAndFireToward(mdEnemyPos, __0);
                                            return false;
                                        }
                                        h.Combat.MovingFireSpeedMult = 0.72f;
                                        h.Combat.MovingFireTargetPos = mdEnemyPos;
                                        h.Vision.LastMovementRoutineCatchUpMode = 5;
                                        __state.PieHandled = true;
                                        __instance.MoveFPSOptimized(0.72f, __0);
                                        __instance.RotateAndFireToward(mdEnemyPos, __0);
                                        return false;
                                    }
                                }
                            }
                        }

                        if (VisionConfig.EnablePointBlankMelee.Value &&
                            (now < h.Combat.PointBlankFaceUntil || __instance.knifeCharge) &&
                            !AiCore.IsSoldierInVehicleOrTransition(soldier) &&
                            soldier.m_pose != SoldierPose.Prone &&
                            AiCore.IsUnityAlive(h.Tr))
                        {
                            Soldier pbEnemy = h.Combat.CachedMeleeEnemy;
                            if (!AiCore.IsUnityAlive(pbEnemy) || AiCore.IsSoldierNonCombatantOrSurrendered(pbEnemy))
                            {
                                IntPtr pbVisPtr = AiCore.GetRawVisibleTargetPtr(__instance);
                                pbEnemy = (pbVisPtr != IntPtr.Zero &&
                                           AiCore.TryResolveSpottableByPtr(pbVisPtr, out AiCore.SoldierFastHandles pbVisSolH, out _, out _) &&
                                           pbVisSolH != null)
                                    ? pbVisSolH.Ref
                                    : null;
                            }

                            if (AiCore.IsUnityAlive(pbEnemy) && !AiCore.IsSoldierNonCombatantOrSurrendered(pbEnemy))
                            {
                                AiCore.SoldierFastHandles pbH = AiCore.GetOrCreateSoldierHandles(pbEnemy);
                                Vector3 pbEnemyPos = (pbH != null && AiCore.IsUnityAlive(pbH.Tr)) ? AiCore.GetCachedPosition(pbH, frameCount) : AiCore.FastGetPosition(pbEnemy.transform);
                                Vector3 toPb = AiCore.Vec3(pbEnemyPos.x - myPos.x, 0f, pbEnemyPos.z - myPos.z);
                                float pbDistSq = AiCore.VecSqrMag(in toPb);
                                if (pbDistSq > 0.01f && pbDistSq <= 5.2f * 5.2f)
                                {
                                    Vector3 faceDir = AiCore.VecScale(in toPb, 1f / AiCore.Sqrt(pbDistSq));
                                    __state.PieHandled = true;
                                    h.Vision.LastMovementRoutineCatchUpMode = 4;
                                    h.Combat.PointBlankFaceDir = faceDir;
                                    __instance.MoveFPSOptimized(1.0f, __0);
                                    if (AiCore.HasEnemyAndCanFireAtHimFast(__instance) && AiCore.GetRawVisibleTargetPtr(__instance) != IntPtr.Zero)
                                        __instance.RotateAndFireToward(pbEnemyPos, __0);
                                    else
                                        AiCore.RotateSoldierClamped(soldier, faceDir, __0 * 1.8f, 360f);
                                    return false;
                                }
                            }
                        }
                        return true;
                    }

                    // Permit moving CQB fire inside a forward assault cone (<= 40 deg rifles/MGs, <= 52 deg SMGs/shotguns/charging),
                    // suppressed while actively seeking cover, repositioning, or falling back.
                    if (AiCore.HasEnemyAndCanFireAtHimFast(__instance) &&
                        soldier.m_pose != SoldierPose.Prone &&
                        AiCore.IsUnityAlive(h.Tr) &&
                        AiCore.TryGetVisibleTargetCenterFast(__instance, out Vector3 cqbPos))
                    {
                        bool cqbSupSlow = AiCore.HasMovementsSlowedFast(soldier, now);
                        bool cqbCanMoveFire = !cqbSupSlow;
                        bool cqbSnapshotPause = false;
                        if (cqbSupSlow && __instance.distFromTarget <= 8.0f)
                        {
                            var cqbAmb = VeteranAndTacticsPatches.GetCloseAmbushSuppressionResponse(soldier, __instance.distFromTarget);
                            if (cqbAmb != CloseAmbushSuppressionResponse.None)
                            {
                                if (soldier.suppress_time_end > now)
                                    soldier.suppress_time_end = 0f;
                                cqbCanMoveFire = cqbAmb == CloseAmbushSuppressionResponse.SmgReturnFireMoving;
                                cqbSnapshotPause = cqbAmb == CloseAmbushSuppressionResponse.RiflePauseSnapshot;
                            }
                        }
                        if (cqbCanMoveFire || cqbSnapshotPause)
                        {
                            Vector3 toCqb = AiCore.Vec3(cqbPos.x - myPos.x, 0f, cqbPos.z - myPos.z);
                            float cqbDistSq = AiCore.VecSqrMag(in toCqb);
                            if (cqbDistSq > 0.01f && cqbDistSq <= 16.0f * 16.0f)
                            {
                                Vector3 fwdRef = __instance.dir;
                                fwdRef.y = 0f;
                                if (AiCore.VecSqrMag(in fwdRef) < 0.01f)
                                {
                                    fwdRef = AiCore.GetCachedForward(h, frameCount);
                                    fwdRef.y = 0f;
                                }

                                if (AiCore.VecSqrMag(in fwdRef) > 0.01f)
                                {
                                    float cqbAngle = AiCore.VecAngle(in fwdRef, in toCqb);
                                    bool useCqbSnapshot = cqbSnapshotPause && cqbDistSq <= 14.0f * 14.0f && cqbAngle <= 78f;
                                    bool useCqbStrafe = !cqbSnapshotPause && CoverAndStancePolicy.ShouldUseCqbMovingFireStrafe(
                                        cqbAngle,
                                        cqbDistSq,
                                        IsCloseAssaultWeaponFast(soldier),
                                        isChargingMoveFire,
                                        seekingCoverOrFallback);
                                    if (useCqbSnapshot || useCqbStrafe)
                                    {
                                        __instance.moveLookingTarget = true;
                                        if (useCqbSnapshot)
                                        {
                                            if (__instance.IsMoving())
                                                __instance.Stop(false);
                                            soldier.StopMove(soldier.m_pose, __0);
                                            __instance.RotateAndFireToward(cqbPos, __0);
                                            return false;
                                        }
                                        float spdMult = isChargingMoveFire ? 1.0f : 0.72f;
                                        h.Combat.MovingFireSpeedMult = spdMult;
                                        h.Combat.MovingFireTargetPos = cqbPos;
                                        h.Vision.LastMovementRoutineCatchUpMode = 5;
                                        __state.PieHandled = true;
                                        __instance.MoveFPSOptimized(spdMult, __0);
                                        __instance.RotateAndFireToward(cqbPos, __0);
                                        return false;
                                    }
                                }
                            }
                        }
                    }

                    // Clear stale moveLookingTarget when moving away from enemies so TPS animator never slides backward.
                    if (__instance.moveLookingTarget)
                        __instance.moveLookingTarget = false;

                    if (VisionConfig.EnableThreatSectorConcentration.Value &&
                        !AiCore.HasEnemyAndCanFireAtHimFast(__instance) &&
                        !isChargingMoveFire &&
                        !seekingCoverOrFallback &&
                        now >= h.Vision.UnderFireUntil &&
                        !AiCore.IsCarryingBodyFast(soldier) &&
                        !soldier.isTowardWallTps &&
                        soldier.m_pose != SoldierPose.Prone &&
                        !h.Goap.Plan.IsEvacuatingBailedCrew &&
                        !IsInIndividualOrGoapFallback(h.Ptr, now) &&
                        TryGetActiveCornerPieDirection(__instance, h, out Vector3 pieDir, out bool raiseRifle) &&
                        raiseRifle)
                    {
                        __state.PieHandled = true;
                        h.Vision.LastMovementRoutineCatchUpMode = 3;
                        soldier.SetGunTriggerPressed(false);
                        __instance.MoveFPSOptimized(0.88f, __0);
                        soldier.RotateToward(pieDir, __0);
                        return false;
                    }

                    bool activeStealthCrouch = ShouldBotStealthCrouch(__instance, soldier, h, now);
                    if (activeStealthCrouch && remDistSq > 1.65f * 1.65f && !AiCore.IsCarryingBodyFast(soldier))
                    {
                        __state.PieHandled = true;
                        soldier.SetGunTriggerPressed(false);
                        if (soldier.m_pose == SoldierPose.Idle || __instance.actualPose == SoldierPose.Idle)
                            SetBotPose(__instance, soldier, SoldierPose.Crouch, false);
                        h.Vision.LastMovementRoutineCatchUpMode = 2;
                        __instance.MoveOptimized(false, __0);
                        return false;
                    }

                    // Committed Forward Bound: bypass vanilla's 2.0s ShouldLookTargetWhileMoving FPS strafe-shoot parity,
                    // vanilla's dist <= 60m sprint=false casual firefight stroll, and vanilla's NodesCount == 1 long slow-walk,
                    // while letting vanilla's MoveFPSOptimized settle smoothly inside 1.65m of the final endpoint and
                    // dropping sprint during sharp (>55 deg) turns so bots do not orbit waypoints.
                    if (remDistSq > 1.65f * 1.65f &&
                        !AiCore.IsCarryingBodyFast(soldier) &&
                        (AiCore.HasEnemyAndCanFireAtHimFast(__instance) ||
                         AiCore.GetRawVisibleTargetPtr(__instance) != IntPtr.Zero ||
                         (nodesCount >= 0 && nodesCount < 2)))
                    {
                        __state.PieHandled = true;
                        soldier.SetGunTriggerPressed(false);
                        bool sharpTurn = false;
                        if (AiCore.IsUnityAlive(h.Tr))
                        {
                            Vector3 steerDir = __instance.dir;
                            steerDir.y = 0f;
                            if (AiCore.VecSqrMag(in steerDir) < 0.01f)
                            {
                                steerDir = AiCore.Vec3(endpoint.x - myPos.x, 0f, endpoint.z - myPos.z);
                            }
                            Vector3 fwd = AiCore.GetCachedForward(h, frameCount);
                            fwd.y = 0f;
                            if (AiCore.VecSqrMag(in steerDir) > 0.01f && AiCore.VecSqrMag(in fwd) > 0.01f)
                            {
                                sharpTurn = AiCore.VecAngle(in fwd, in steerDir) > 55.0f;
                            }
                        }
                        bool shouldSprint = soldier.m_pose != SoldierPose.Prone &&
                                            !AiCore.IsStealthFast(h, now) &&
                                            !activeStealthCrouch &&
                                            !sharpTurn;
                        h.Vision.LastMovementRoutineCatchUpMode = shouldSprint ? (byte)1 : (byte)2;
                        __instance.MoveOptimized(shouldSprint, __0);
                        return false;
                    }
                }
                catch { }
                return true;
            }

            public static void Postfix(SoldierAI __instance, float __0, MovementRoutineState __state)
            {
                try
                {
                    RestoreCarryBodyAnimAfterMovementRoutine(ref __state);
                    EvaluateMovementRoutinePostfix(__0, ref __state);
                }
                catch { }
                finally
                {
                    RestoreCarryBodyAnimAfterMovementRoutine(ref __state);
                    _inMovementRoutine = false;
                    HitchProfiler.End(HitchBucket.MovementRoutine, __state.ProfStart);
                }
            }

            private static void EvaluateMovementRoutinePostfix(float __0, ref MovementRoutineState __state)
            {
                try
                {
                    AiCore.SoldierFastHandles h = __state.Handles;
                    if (h == null || __state.SkipPostfix)
                        return;

                    SoldierAI __instance = h.Ai;
                    if (ReferenceEquals(__instance, null))
                        return;

                    Soldier soldier = h.Ref;
                    IntPtr ptr = h.Ptr;

                    float now = AiCore.FastTime;
                    int frame = AiCore.FastFrameCount;
                    if (now < h.Combat.PendingThrowFaceUntil &&
                        AiCore.VecSqrMag(in h.Combat.PendingThrowFaceDir) > 0.01f &&
                        !AiCore.IsSoldierInVehicleOrTransition(soldier) &&
                        !AiCore.HasSurrendedFast(soldier) &&
                        !AiCore.IsCarriedFast(soldier))
                    {
                        AiCore.RotateBodyWithoutRaisingGun(soldier, h.Combat.PendingThrowFaceDir, __0, 420f, unwindTorsoTwist: true);
                        if (AiCore.IsInHandsAnimationFast(soldier, now))
                        {
                            h.Vision.IsTurningToWatchSector = false;
                            return;
                        }
                    }

                    if (__state.PieHandled)
                        return;

                    bool isMovingNow = AiCore.IsMovingFast(h, __instance, now);
                    if (isMovingNow)
                    {
                        h.Vision.WasMovingLastWatchTick = true;
                        if (__state.DestKind != AiCore.CachedDestKind.VehicleRepair &&
                            __state.DestKind != AiCore.CachedDestKind.MedicHeal &&
                            !AiCore.HasEnemyAndCanFireAtHimFast(__instance) &&
                            !AiCore.HasHeldMortarCached(h, __instance, now) &&
                            !AiCore.IsSoldierInVehicleOrTransition(soldier) &&
                            !AiCore.UsingBipodFast(soldier) &&
                            !AiCore.IsBipodTransitioningFast(soldier) &&
                            !AiCore.IsInBodyAnimationFast(soldier, now) &&
                            !AiCore.IsInHandsAnimationFast(soldier, now) &&
                            !AiCore.HasSurrendedFast(soldier) &&
                            !AiCore.IsCarriedFast(soldier) &&
                            !AiCore.IsCarryingBodyFast(soldier))
                        {
                            Vector3 reflexDir = AiCore.VecZero;
                            bool hasReflexDir = false;
                            Vector3 obsPos = AiCore.IsUnityAlive(h.Tr) ? AiCore.GetCachedPosition(h, frame) : AiCore.VecZero;
                            if (now < h.Vision.UnderFireUntil)
                            {
                                Vector3 ufPos = AiCore.TryGetSpottableCenter(h.Vision.UnderFireAttacker, out Vector3 liveUfPos)
                                    ? liveUfPos
                                    : h.Vision.UnderFireFromPos;
                                Vector3 toUf = AiCore.Vec3(ufPos.x - obsPos.x, 0f, ufPos.z - obsPos.z);
                                float ufSq = AiCore.VecSqrMag(in toUf);
                                if (ufSq > 0.04f)
                                {
                                    reflexDir = AiCore.VecScale(in toUf, 1f / AiCore.Sqrt(ufSq));
                                    hasReflexDir = true;
                                }
                            }
                            else if (now >= h.Vision.StationaryWatch.NextEvalTime)
                            {
                                h.Vision.StationaryWatch.NextEvalTime = now + 0.32f;
                                string obsFac = AiCore.GetCachedFaction(h, now);
                                Vector3 mSoundPos = AiCore.VecZero;
                                bool hasMovingAcoustic = !string.IsNullOrEmpty(obsFac) &&
                                    VisionPatches.TryGetNearestCloseAcousticThreat(obsPos, obsFac, now, out mSoundPos, out float mAcousticDist, out _) &&
                                    mAcousticDist <= 14.0f;
                                if (hasMovingAcoustic)
                                {
                                    Vector3 toSound = AiCore.Vec3(mSoundPos.x - obsPos.x, 0f, mSoundPos.z - obsPos.z);
                                    float tsSq = AiCore.VecSqrMag(in toSound);
                                    if (tsSq > 0.04f)
                                    {
                                        h.Vision.StationaryWatch.HasWatchDir = true;
                                        h.Vision.StationaryWatch.WatchDir = AiCore.VecScale(in toSound, 1f / AiCore.Sqrt(tsSq));
                                    }
                                    else
                                    {
                                        h.Vision.StationaryWatch.HasWatchDir = false;
                                    }
                                }
                                else
                                {
                                    h.Vision.StationaryWatch.HasWatchDir = false;
                                    if (!string.IsNullOrEmpty(obsFac) &&
                                        (obsPos.x != 0f || obsPos.y != 0f || obsPos.z != 0f) &&
                                        VeteranAndTacticsPatches.TryGetActiveFrontlineWatchForSoldier(obsFac, obsPos, out _) &&
                                        now >= soldier.alertEndTime - 1.0f)
                                    {
                                        soldier.SetAlertedFor(4.5f);
                                    }
                                }
                            }

                            if (!hasReflexDir && h.Vision.StationaryWatch.HasWatchDir && AiCore.VecSqrMag(in h.Vision.StationaryWatch.WatchDir) > 0.01f)
                            {
                                reflexDir = h.Vision.StationaryWatch.WatchDir;
                                hasReflexDir = true;
                            }

                            if (hasReflexDir)
                            {
                                bool isUnderFireMoving = now < h.Vision.UnderFireUntil;
                                float reflexTurnDt = isUnderFireMoving ? (__0 * 1.35f) : __0;
                                AiCore.RotateBodyWithoutRaisingGun(soldier, reflexDir, reflexTurnDt, isUnderFireMoving ? 290f : 220f);
                                if (now >= soldier.alertEndTime - 1.0f)
                                    soldier.SetAlertedFor(4.0f);
                                TryEnqueueAcousticUrgentWake(h, __instance, now);
                            }
                        }
                    }

                    bool hasFireableEnemy = AiCore.HasEnemyAndCanFireAtHimFast(__instance);
                    IntPtr curVisWatchPtr = hasFireableEnemy ? AiCore.GetRawVisibleTargetPtr(__instance) : IntPtr.Zero;
                    bool blockedUnderFireOverride = VisionAcousticsPolicy.ShouldAllowUnderFireTurnWhileFireBlocked(
                        hasFireableEnemy,
                        now < h.Vision.UnderFireUntil,
                        now < h.Combat.FFBlockedUntil,
                        now < h.Stance.WallBlockedUntil,
                        h.Vision.UnderFireAttackerPtr != IntPtr.Zero && h.Vision.UnderFireAttackerPtr == curVisWatchPtr);

                    if (__state.DestKind == AiCore.CachedDestKind.VehicleRepair ||
                        __state.DestKind == AiCore.CachedDestKind.MedicHeal ||
                        isMovingNow ||
                        (hasFireableEnemy && !blockedUnderFireOverride) ||
                        AiCore.HasHeldMortarCached(h, __instance, now) ||
                        AiCore.IsSoldierInVehicleOrTransition(soldier) ||
                        AiCore.IsInBodyAnimationFast(soldier, now) ||
                        AiCore.IsInHandsAnimationFast(soldier, now) ||
                        AiCore.HasSurrendedFast(soldier) ||
                        AiCore.IsCarriedFast(soldier) ||
                        AiCore.IsCarryingBodyFast(soldier))
                    {
                        h.Vision.IsTurningToWatchSector = false;
                        return;
                    }

                    if (h.Vision.WasMovingLastWatchTick)
                    {
                        h.Vision.WasMovingLastWatchTick = false;
                        h.Vision.ThreatSector.ExpireTime = 0f;
                        h.Vision.StationaryWatch.NextEvalTime = 0f;
                        h.Vision.WatchWindow.ExpireTime = 0f;
                    }

                    // Last-Known Position Suppressive Fire for stationary gunners / automatic weapons
                    if (VisionConfig.EnableLastKnownSuppression.Value &&
                        !blockedUnderFireOverride &&
                        AiCore.GetRawVisibleTargetPtr(__instance) == IntPtr.Zero &&
                        TryMaintainSuppressiveFireOnLastKnown(__instance, soldier, __0))
                    {
                        h.Vision.IsTurningToWatchSector = false;
                        return;
                    }

                    if (!VisionConfig.EnableThreatSectorConcentration.Value ||
                        AiCore.UsingBipodFast(soldier) ||
                        AiCore.IsBipodTransitioningFast(soldier))
                    {
                        h.Vision.IsTurningToWatchSector = false;
                        return;
                    }

                    Vector3 watchDir = AiCore.VecZero;
                    bool hasWatchDir = false;

                    StationaryWatchState wState = h.Vision.StationaryWatch;
                    if (now < wState.NextEvalTime)
                    {
                        hasWatchDir = wState.HasWatchDir;
                        watchDir = wState.WatchDir;
                    }
                    else
                    {
                        bool hasActiveWatchContact = false;
                        Vector3 obsPos = AiCore.IsUnityAlive(h.Tr) ? AiCore.GetCachedPosition(h, frame) : AiCore.VecZero;
                        bool hasObsPos = obsPos.x != 0f || obsPos.y != 0f || obsPos.z != 0f;
                        string obsFac = AiCore.GetCachedFaction(h, now);
                        if (now < h.Vision.UnderFireUntil)
                        {
                            Vector3 ufPos = AiCore.TryGetSpottableCenter(h.Vision.UnderFireAttacker, out Vector3 liveUfPos)
                                ? liveUfPos
                                : h.Vision.UnderFireFromPos;
                            Vector3 toUf = AiCore.Vec3(ufPos.x - obsPos.x, 0f, ufPos.z - obsPos.z);
                            float ufSq = AiCore.VecSqrMag(in toUf);
                            if (ufSq > 0.04f)
                            {
                                Vector3 rawDir = AiCore.VecScale(in toUf, 1f / AiCore.Sqrt(ufSq));
                                float eyeH = soldier.m_pose == SoldierPose.Prone ? 0.34f : (soldier.m_pose == SoldierPose.Crouch ? 0.80f : 1.28f);
                                Vector3 eyeOrigin = AiCore.Vec3(obsPos.x, obsPos.y + eyeH, obsPos.z);
                                if (hasObsPos && AiCore.IsDirectionBlockedByEnvironment(eyeOrigin, rawDir, 3.8f, h.RootTr))
                                {
                                    Vector3 clearDir = PickClearWatchDirection(soldier, obsPos, rawDir, 14f);
                                    watchDir = AiCore.VecSqrMag(in clearDir) > 0.01f ? clearDir : rawDir;
                                }
                                else
                                {
                                    watchDir = rawDir;
                                }
                                hasWatchDir = true;
                                hasActiveWatchContact = true;
                                if (now >= soldier.alertEndTime - 1.0f)
                                    soldier.SetAlertedFor(5.0f);
                            }
                        }

                        if (!hasWatchDir && !blockedUnderFireOverride)
                        {
                            Vector3 acousticPos = AiCore.VecZero;
                            bool heardCloseAcoustic = !string.IsNullOrEmpty(obsFac) &&
                                                      VisionPatches.TryGetNearestCloseAcousticThreat(obsPos, obsFac, now, out acousticPos, out _, out _);
                            if (heardCloseAcoustic)
                            {
                                Vector3 toSound = AiCore.Vec3(acousticPos.x - obsPos.x, 0f, acousticPos.z - obsPos.z);
                                float tsSq = AiCore.VecSqrMag(in toSound);
                                if (tsSq > 0.04f)
                                {
                                    Vector3 rawDir = AiCore.VecScale(in toSound, 1f / AiCore.Sqrt(tsSq));
                                    float eyeH = soldier.m_pose == SoldierPose.Prone ? 0.34f : (soldier.m_pose == SoldierPose.Crouch ? 0.80f : 1.28f);
                                    Vector3 eyeOrigin = AiCore.Vec3(obsPos.x, obsPos.y + eyeH, obsPos.z);
                                    if (hasObsPos && AiCore.IsDirectionBlockedByEnvironment(eyeOrigin, rawDir, 3.8f, h.RootTr))
                                    {
                                        Vector3 clearDir = PickClearWatchDirection(soldier, obsPos, rawDir, 14f);
                                        watchDir = AiCore.VecSqrMag(in clearDir) > 0.01f ? clearDir : rawDir;
                                    }
                                    else
                                    {
                                        watchDir = rawDir;
                                    }
                                    hasWatchDir = true;
                                    hasActiveWatchContact = true;
                                    if (now >= soldier.alertEndTime - 1.0f)
                                        soldier.SetAlertedFor(4.0f);
                                    TryEnqueueAcousticUrgentWake(h, __instance, now);
                                }
                            }
                        }

                        if (!hasWatchDir && !blockedUnderFireOverride)
                        {
                            hasWatchDir = TryGetKnownThreatSectorDirection(soldier, out watchDir, out hasActiveWatchContact) && AiCore.VecSqrMag(in watchDir) > 0.01f;
                            if (!hasActiveWatchContact &&
                                VisionConfig.EnableLocalContactCallouts.Value &&
                                !string.IsNullOrEmpty(obsFac) &&
                                hasObsPos &&
                                VisionPatches.TryGetFriendlyGunfireGlanceDirection(
                                    ptr,
                                    obsPos,
                                    obsFac,
                                    soldier.joinedSquad != null ? soldier.joinedSquad.Pointer : IntPtr.Zero,
                                    now,
                                    out Vector3 glanceRawDir))
                            {
                                float eyeH = soldier.m_pose == SoldierPose.Prone ? 0.34f : (soldier.m_pose == SoldierPose.Crouch ? 0.80f : 1.28f);
                                Vector3 eyeOrigin = AiCore.Vec3(obsPos.x, obsPos.y + eyeH, obsPos.z);
                                if (AiCore.IsDirectionBlockedByEnvironment(eyeOrigin, glanceRawDir, 3.8f, h.RootTr))
                                {
                                    Vector3 clearDir = PickClearWatchDirection(soldier, obsPos, glanceRawDir, 14f);
                                    watchDir = AiCore.VecSqrMag(in clearDir) > 0.01f ? clearDir : glanceRawDir;
                                }
                                else
                                {
                                    watchDir = glanceRawDir;
                                }
                                hasWatchDir = true;
                                if (now >= soldier.alertEndTime - 1.0f)
                                    AiCore.RefreshAlertnessWithoutRaisingGun(soldier, 4.0f);
                            }
                            if (!hasWatchDir &&
                                !string.IsNullOrEmpty(obsFac) &&
                                hasObsPos &&
                                VeteranAndTacticsPatches.TryGetActiveFrontlineWatchForSoldier(obsFac, obsPos, out Vector3 frontWatchDir))
                            {
                                watchDir = frontWatchDir;
                                hasWatchDir = true;
                                if (now >= soldier.alertEndTime - 1.0f)
                                    soldier.SetAlertedFor(4.5f);
                            }
                        }

                        if (hasWatchDir &&
                            AiCore.IsOnCoverFast(h) &&
                            !ReferenceEquals(h.CachedCover, null))
                        {
                            CombatCover activeCover = h.CachedCover;
                            if (activeCover.localLookAngleWideness < 145f)
                            {
                                Quaternion covRot = activeCover.GetLookRotation();
                                Vector3 coverFwd = AiCore.QuaternionForward(in covRot);
                                coverFwd.y = 0f;
                                float cfSq = AiCore.VecSqrMag(in coverFwd);
                                if (cfSq > 0.01f)
                                {
                                    coverFwd = AiCore.VecScale(in coverFwd, 1f / AiCore.Sqrt(cfSq));
                                    float flankAngle = AiCore.VecAngle(in coverFwd, in watchDir);
                                    if (hasActiveWatchContact && flankAngle > 55.0f)
                                    {
                                        // Active threat/gunfire/explosion on the flank (> 55 deg): allow the defender to turn
                                        // his body toward the flanking threat instead of clamping gaze to old coverFwd!
                                        if (soldier.m_pose == SoldierPose.Idle && AiCore.CanBotChangePoseAutonomously(soldier))
                                        {
                                            SetBotPose(__instance, soldier, SoldierPose.Crouch);
                                        }
                                    }
                                    else
                                    {
                                        IntPtr covPtr = activeCover.Pointer;
                                        SoldierPose pose = soldier.m_pose;
                                        bool coverFwdBlockedAtEye;

                                        CoverEyeBlockState eyeState = h.Vision.CoverEyeBlock;
                                        if (eyeState.CoverPtr == covPtr &&
                                            eyeState.Pose == pose &&
                                            now < eyeState.ExpireTime)
                                        {
                                            coverFwdBlockedAtEye = eyeState.Blocked;
                                        }
                                        else
                                        {
                                            float eyeH = pose == SoldierPose.Prone ? 0.34f : (pose == SoldierPose.Crouch ? 0.80f : 1.28f);
                                            coverFwdBlockedAtEye = AiCore.IsUnityAlive(h.Tr) && AiCore.IsDirectionBlockedByEnvironment(
                                                AiCore.Vec3(obsPos.x, obsPos.y + eyeH, obsPos.z),
                                                coverFwd,
                                                4.2f,
                                                h.RootTr);
                                            h.Vision.CoverEyeBlock = new CoverEyeBlockState
                                            {
                                                CoverPtr = covPtr,
                                                Pose = pose,
                                                ExpireTime = now + 2.5f,
                                                Blocked = coverFwdBlockedAtEye
                                            };
                                        }

                                        if (!coverFwdBlockedAtEye)
                                        {
                                            float maxHalfArc = AiCore.Clamp(activeCover.localLookAngleWideness * 0.5f, 22f, 52f);
                                            if (flankAngle > maxHalfArc)
                                            {
                                                float maxRad = maxHalfArc * AiCore.Deg2Rad;
                                                float sign = (coverFwd.x * watchDir.z - coverFwd.z * watchDir.x) < 0f ? 1f : -1f;
                                                float sinA = MathF.Sin(maxRad) * sign;
                                                float cosA = MathF.Cos(maxRad);
                                                watchDir = AiCore.VecNorm(AiCore.Vec3(
                                                    coverFwd.x * cosA + coverFwd.z * sinA,
                                                    0f,
                                                    -coverFwd.x * sinA + coverFwd.z * cosA));
                                            }
                                        }
                                    }
                                }
                            }
                        }

                        if (hasWatchDir && wState.HasWatchDir && AiCore.VecSqrMag(in wState.WatchDir) > 0.01f)
                        {
                            float angleDelta = AiCore.VecAngle(in wState.WatchDir, in watchDir);
                            if (!VisionAcousticsPolicy.EvaluateStationaryWatchDirectionSwitch(now, h.Vision.WatchDirHoldUntil, true, angleDelta, hasActiveWatchContact))
                            {
                                watchDir = wState.WatchDir;
                            }
                            else
                            {
                                h.Vision.WatchDirHoldUntil = now + (hasActiveWatchContact ? 0.85f : 1.65f);
                            }
                        }
                        else if (hasWatchDir)
                        {
                            h.Vision.WatchDirHoldUntil = now + (hasActiveWatchContact ? 0.85f : 1.65f);
                        }

                        float jitter = (AiCore.GetDeterministicHash(ptr, 89) & 15) * 0.01f;
                        float watchEvalInterval = (now < h.Vision.UnderFireUntil || hasActiveWatchContact) ? 0.28f : 0.55f;
                        h.Vision.StationaryWatch = new StationaryWatchState
                        {
                            NextEvalTime = now + watchEvalInterval + jitter,
                            HasWatchDir = hasWatchDir,
                            WatchDir = watchDir
                        };
                    }

                    if (hasWatchDir)
                    {
                        if (blockedUnderFireOverride &&
                            soldier.m_pose == SoldierPose.Idle &&
                            AiCore.CanBotChangePoseAutonomously(soldier))
                        {
                            SetBotPose(__instance, soldier, SoldierPose.Crouch);
                        }

                        float angle = AiCore.HorizontalAngleToDirection(soldier, watchDir);
                        bool underFireWatch = now < h.Vision.UnderFireUntil;
                        float turnDt = underFireWatch ? (__0 * 1.35f) : __0;
                        float maxWatchDegPerSec = underFireWatch ? 290f : 210f;
                        bool wasTurning = h.Vision.IsTurningToWatchSector;
                        if (h.Vision.IsTurningToWatchSector)
                        {
                            if (angle <= 4.0f)
                            {
                                h.Vision.IsTurningToWatchSector = false;
                            }
                            else
                            {
                                AiCore.RotateBodyWithoutRaisingGun(soldier, watchDir, turnDt, maxWatchDegPerSec);
                            }
                        }
                        else if (angle > 14.0f)
                        {
                            h.Vision.IsTurningToWatchSector = true;
                            ThreatSectorOrientationsCount++;
                            AiCore.RotateBodyWithoutRaisingGun(soldier, watchDir, turnDt, maxWatchDegPerSec);
                        }

                        if (VisionAcousticsPolicy.ShouldEnqueuePostTurnUnderFireWake(
                                underFireWatch,
                                AiCore.GetRawVisibleTargetPtr(__instance) != IntPtr.Zero,
                                blockedUnderFireOverride,
                                angle,
                                wasTurning,
                                now,
                                h.Vision.UnderFireStartedAt,
                                h.Vision.UnderFireTurnWakeStamp,
                                h.Vision.LastPostTurnUnderFireWakeTime))
                        {
                            AiCore.EnqueueUrgentUnderFireWake(h, now + 0.04f);
                            h.Vision.UnderFireTurnWakeStamp = h.Vision.UnderFireStartedAt;
                            h.Vision.LastPostTurnUnderFireWakeTime = now;
                            if (blockedUnderFireOverride)
                                AiCore.TotalCqbTargetSwitchWakes++;
                        }
                    }
                }
                catch { }
            }
        }
    }
}
