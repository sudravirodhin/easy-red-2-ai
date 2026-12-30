using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BepInEx.Unity.IL2CPP.Hook;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    public static partial class VeteranAndTacticsPatches
    {
        internal struct VehicleAimCache
        {
            public IntPtr VehiclePtr;
            public float ExpireTime;
            public bool CanEngage;
            public bool HasCustomAimPoint;
            public Vector3 CustomAimPoint;
        }

        private static readonly Dictionary<IntPtr, float> _repairTaskStartTime = new Dictionary<IntPtr, float>(64);
        private static readonly HashSet<IntPtr> _countedRepairTasks = new HashSet<IntPtr>();
        private static readonly Dictionary<IntPtr, float> _unreachableEmplacementUntil = new Dictionary<IntPtr, float>(128);
        private static readonly List<RepairStation> _activeRepairStations = new List<RepairStation>(16);
        private static readonly Dictionary<IntPtr, IntPtr> _squadOrderedToVehicle = new Dictionary<IntPtr, IntPtr>(32);
        private static readonly Dictionary<IntPtr, float> _squadTaskCommittedUntil = new Dictionary<IntPtr, float>(64);
        private static readonly Dictionary<IntPtr, float> _nextTurretFFCheckTime = new Dictionary<IntPtr, float>(64);
        private static readonly Dictionary<IntPtr, float> _turretFFBlockedUntil = new Dictionary<IntPtr, float>(64);
        public static int ArmorObjectiveStandoffsCount;

        // =====================================================================
        // Helper: Sheltered Tank / Vehicle Repair Position (Leeward Hull Cover)
        // =====================================================================
        private static Vector3 GetShelteredRepairPosition(Vehicle veh, Soldier mechanic, out Vector3 shelterDir)
        {
            shelterDir = Vector3.back;
            if (veh == null || veh.transform == null)
                return Vector3.zero;

            Vector3 vehPos = veh.transform.position;
            Vector3 vehFwd = veh.transform.forward;
            vehFwd.y = 0f;
            vehFwd = vehFwd.sqrMagnitude > 0.001f ? vehFwd.normalized : Vector3.forward;

            Vector3 threatDir = Vector3.zero;

            // 1. Check the mechanic's own visible target first
            if (mechanic != null && mechanic.aiController != null &&
                AiCore.TryGetSpottableCenter(mechanic.aiController.visibleTarget, out Vector3 mechEnemyPos))
            {
                Vector3 toEnemy = mechEnemyPos - vehPos;
                toEnemy.y = 0f;
                if (toEnemy.sqrMagnitude > 0.25f)
                    threatDir = toEnemy.normalized;
            }

            // 2. Check the vehicle's main turret target
            Turret mainTurret = veh.GetMainTurret(false);
            if (threatDir.sqrMagnitude < 0.01f && mainTurret != null && mainTurret.autoPilot != null)
            {
                if (AiCore.TryGetSpottableCenter(mainTurret.autoPilot.CurrentVisibleTarget, out Vector3 turretEnemyPos))
                {
                    Vector3 toEnemy = turretEnemyPos - vehPos;
                    toEnemy.y = 0f;
                    if (toEnemy.sqrMagnitude > 0.25f)
                        threatDir = toEnemy.normalized;
                }
            }

            // 3. Check secondary seat turrets or seated crew members' targets
            if (threatDir.sqrMagnitude < 0.01f && veh.seats != null)
            {
                var seats = veh.seats;
                int seatCount = seats.Length;
                for (int i = 0; i < seatCount; i++)
                {
                    Seats seat = seats[i];
                    if (seat == null) continue;

                    if (seat.connectedTurret != null && seat.connectedTurret.autoPilot != null)
                    {
                        if (AiCore.TryGetSpottableCenter(seat.connectedTurret.autoPilot.CurrentVisibleTarget, out Vector3 secTurretPos))
                        {
                            Vector3 toEnemy = secTurretPos - vehPos;
                            toEnemy.y = 0f;
                            if (toEnemy.sqrMagnitude > 0.25f)
                            {
                                threatDir = toEnemy.normalized;
                                break;
                            }
                        }
                    }

                    if (seat.unitSet != null && seat.unitSet.aiController != null &&
                        AiCore.TryGetSpottableCenter(seat.unitSet.aiController.visibleTarget, out Vector3 seatEnemyPos))
                    {
                        Vector3 toEnemy = seatEnemyPos - vehPos;
                        toEnemy.y = 0f;
                        if (toEnemy.sqrMagnitude > 0.25f)
                        {
                            threatDir = toEnemy.normalized;
                            break;
                        }
                    }
                }
            }

            // 4. Use the main turret's aim / fire direction (points toward the last known threat sector)
            if (threatDir.sqrMagnitude < 0.01f && mainTurret != null)
            {
                Vector3 fireDir = mainTurret.GetFireDir();
                fireDir.y = 0f;
                if (fireDir.sqrMagnitude > 0.01f)
                    threatDir = fireDir.normalized;
            }

            // 5. Fallback to the tank hull's forward vector (enemies are typically ahead of the frontal glacis)
            if (threatDir.sqrMagnitude < 0.01f)
            {
                threatDir = vehFwd;
            }

            // Sheltered side is directly opposite the threat so the tank hull acts as solid armor cover
            shelterDir = -threatDir;

            Vector4 hullObb = GetCachedVehicleLocalHullObb(veh);
            float obbHalfW = Mathf.Max(1.4f, hullObb.x);
            float obbHalfL = Mathf.Max(2.3f, hullObb.y);
            float ComputePerimeterOffset(float absDot)
            {
                float baseOff = Mathf.Lerp(2.35f, 3.25f, absDot);
                float obbOff = Mathf.Lerp(obbHalfW, obbHalfL, absDot) + 0.95f;
                return Mathf.Clamp(Mathf.Max(baseOff, obbOff), 2.35f, 5.2f);
            }

            float absFwdDot = Mathf.Abs(Vector3.Dot(shelterDir, vehFwd));
            float hullOffset = ComputePerimeterOffset(absFwdDot);

            Transform vehRoot = veh.transform.root;
            Vector3 rayOrigin = vehPos + Vector3.up * 1.1f;
            if (AiCore.IsDirectionBlockedByEnvironment(rayOrigin, shelterDir, hullOffset + 0.5f, vehRoot))
            {
                Vector3 altLeft = Quaternion.Euler(0f, 55f, 0f) * shelterDir;
                float altLeftOffset = ComputePerimeterOffset(Mathf.Abs(Vector3.Dot(altLeft, vehFwd)));
                if (!AiCore.IsDirectionBlockedByEnvironment(rayOrigin, altLeft, altLeftOffset + 0.5f, vehRoot))
                {
                    shelterDir = altLeft;
                    hullOffset = altLeftOffset;
                }
                else
                {
                    Vector3 altRight = Quaternion.Euler(0f, -55f, 0f) * shelterDir;
                    float altRightOffset = ComputePerimeterOffset(Mathf.Abs(Vector3.Dot(altRight, vehFwd)));
                    if (!AiCore.IsDirectionBlockedByEnvironment(rayOrigin, altRight, altRightOffset + 0.5f, vehRoot))
                    {
                        shelterDir = altRight;
                        hullOffset = altRightOffset;
                    }
                }
            }

            float now = AiCore.FastTime;
            AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(veh);
            if (vh != null && vh.RepairShelterDir.sqrMagnitude > 0.25f)
            {
                Vector3 prevDir = new Vector3(vh.RepairShelterDir.x, 0f, vh.RepairShelterDir.z);
                if (prevDir.sqrMagnitude > 0.01f)
                {
                    prevDir.Normalize();
                    float prevOffset = ComputePerimeterOffset(Mathf.Abs(Vector3.Dot(prevDir, vehFwd)));
                    bool prevBlocked = AiCore.IsDirectionBlockedByEnvironment(rayOrigin, prevDir, prevOffset + 0.5f, vehRoot);
                    Vector3 prevPos = vehPos + prevDir * prevOffset;
                    float mechDistSq = (mechanic != null && AiCore.IsUnityAlive(mechanic.transform))
                        ? (mechanic.transform.position - prevPos).sqrMagnitude
                        : 999f;

                    if (VehicleAndTurretPolicy.ShouldRetainShelteredRepairSide(
                            hasCommittedSide: true,
                            committedSideBlocked: prevBlocked,
                            now: now,
                            commitUntil: vh.RepairShelterCommitUntil,
                            mechDistToCommittedSq: mechDistSq,
                            dotWithNewIdealDir: Vector3.Dot(prevDir, shelterDir)))
                    {
                        shelterDir = prevDir;
                        if (mechDistSq <= 2.8f * 2.8f)
                            vh.RepairShelterCommitUntil = Mathf.Max(vh.RepairShelterCommitUntil, now + 2.5f);
                        return prevPos;
                    }
                }
            }

            if (vh != null)
            {
                vh.RepairShelterDir = shelterDir;
                vh.RepairShelterCommitUntil = now + 4.8f;
            }

            return vehPos + shelterDir * hullOffset;
        }

        // =====================================================================
        // Smart Anti-Armor Target & Fire Discipline
        // =====================================================================
        private static bool TryEvaluateVehicleTarget(
            Soldier shooter,
            Vehicle veh,
            float dist,
            out Soldier exposedCrewTarget,
            out Vector3 customAimPoint,
            out bool hasCustomAimPoint)
        {
            exposedCrewTarget = null;
            customAimPoint = AiCore.VecZero;
            hasCustomAimPoint = false;

            if (!AiCore.IsUnityAlive(shooter) || !AiCore.IsUnityAlive(veh))
                return false;

            GenericGun heldGun = shooter.GetHeldGun();
            if (!AiCore.IsUnityAlive(heldGun))
                return false;

            float maxShootDist = heldGun.DamageRange();
            if (dist > maxShootDist + 5f)
                return false;

            bool isAtWeapon = heldGun.IsAtWeapon();
            bool isExplosiveOrFlame = heldGun.isFlamethrower || heldGun.IsGrenadeLauncher();
            float bulletPenMm = 0f;

            AmmoItem ammoItem = heldGun.GetAmmoItem();
            if (ReferenceEquals(ammoItem, null) || ammoItem.Pointer == IntPtr.Zero)
                ammoItem = heldGun.usedAmmoItem;

            if (!ReferenceEquals(ammoItem, null) && ammoItem.Pointer != IntPtr.Zero)
            {
                BulletData bd = ammoItem.GetBulletData();
                if (!ReferenceEquals(bd, null) && bd.Pointer != IntPtr.Zero)
                {
                    if (IsTrueHeOrAntiInfantryRound(bd) || bd.explosion_penetration > 10f || bd.mmPenetration > 25)
                    {
                        isExplosiveOrFlame = true;
                    }
                    bulletPenMm = bd.CalculateMmPenetrationWithFallof(dist);
                }
            }

            if (bulletPenMm <= 0.01f)
            {
                bulletPenMm = isAtWeapon ? 35f : 6f;
            }

            AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(shooter);
            Transform shTr = (sh != null && AiCore.IsUnityAlive(sh.Tr)) ? sh.Tr : shooter.transform;
            if (!AiCore.IsUnityAlive(shTr))
                return false;

            Vector3 shooterPos = AiCore.FastGetPosition(shTr);
            string shooterFac = AiCore.GetCachedFaction(shooter);

            // 1. Check for exposed crew members / passengers (Seats.showUnitSet == true) on ground/sea vehicles
            //    (Never target pilots inside aircraft cockpits directly as exposed crew!)
            var seats = veh.IsAirVehicle() ? null : veh.seats;
            if (seats != null)
            {
                float bestCrewDistSq = float.MaxValue;
                int seatCount = seats.Length;
                for (int i = 0; i < seatCount; i++)
                {
                    Seats seat = seats[i];
                    if (ReferenceEquals(seat, null) || seat.Pointer == IntPtr.Zero || !seat.showUnitSet)
                        continue;

                    Soldier crew = seat.unitSet;
                    if (!AiCore.IsUnityAlive(crew) || !crew.IsAlive || AiCore.AreSameSideFactions(AiCore.GetCachedFaction(crew), shooterFac))
                        continue;

                    Spottable crewSpottable = crew.Cast<Spottable>();
                    if (shooter.CanSee(crewSpottable))
                    {
                        AiCore.SoldierFastHandles ch = AiCore.GetOrCreateSoldierHandles(crew);
                        Transform crewTr = (ch != null && AiCore.IsUnityAlive(ch.Tr)) ? ch.Tr : crew.transform;
                        if (!AiCore.IsUnityAlive(crewTr))
                            continue;
                        Vector3 crewPos = AiCore.FastGetPosition(crewTr);
                        float dSq = AiCore.VecDistSq(in crewPos, in shooterPos);
                        if (dSq < bestCrewDistSq)
                        {
                            bestCrewDistSq = dSq;
                            exposedCrewTarget = crew;
                        }
                    }
                }

                if (AiCore.IsUnityAlive(exposedCrewTarget) && !isAtWeapon && !isExplosiveOrFlame)
                {
                    customAimPoint = exposedCrewTarget.GetCenterOfUnit();
                    hasCustomAimPoint = true;
                    return true;
                }
            }

            // 2. Dedicated explosive / HEAT / Flamethrower / heavy AT weapons (>40mm pen) can engage vehicle hulls directly
            if (isExplosiveOrFlame || bulletPenMm >= 40f)
            {
                return true;
            }

            bool isTank = !ReferenceEquals(veh.TryCast<VehicleTank>(), null);

            // Standard small arms (<12mm penetration) cannot penetrate tank hulls or tank tracks
            if (isTank && !isAtWeapon && bulletPenMm < 12f)
            {
                if (AiCore.IsUnityAlive(exposedCrewTarget))
                {
                    customAimPoint = exposedCrewTarget.GetCenterOfUnit();
                    hasCustomAimPoint = true;
                    return true;
                }
                return false;
            }

            // 3. Inspect vehicle damageable parts for penetrable hull armor, vulnerable wheels, or breakable tracks
            var parts = veh.damageableParts;
            if (parts != null)
            {
                bool canPenetrateMainHull = false;
                Vector3 bestPartPos = AiCore.VecZero;
                float bestPartDistSq = float.MaxValue;

                Vector3 bestWheelOrTrackPos = AiCore.VecZero;
                float bestWheelOrTrackDistSq = float.MaxValue;

                int partCount = parts.Count;
                for (int i = 0; i < partCount; i++)
                {
                    VehicleDamagablePart part = parts[i];
                    if (!AiCore.IsUnityAlive(part))
                        continue;

                    Transform partTr = part.transform;
                    if (!AiCore.IsUnityAlive(partTr))
                        continue;

                    if (!ReferenceEquals(part.TryCast<VehicleDamagableDetachablePart>(), null))
                        continue;

                    VehicleDamageableWheelPart wheelPart = part.TryCast<VehicleDamageableWheelPart>();
                    if (!ReferenceEquals(wheelPart, null) && wheelPart.Pointer != IntPtr.Zero)
                    {
                        if (!isTank && !wheelPart.WheelIsFlat && dist <= 60f && bulletPenMm > wheelPart.armorThickness + 0.5f)
                        {
                            Vector3 wPos = AiCore.FastGetPosition(partTr);
                            float dSq = AiCore.VecDistSq(in wPos, in shooterPos);
                            if (dSq < bestWheelOrTrackDistSq)
                            {
                                bestWheelOrTrackDistSq = dSq;
                                bestWheelOrTrackPos = wPos;
                            }
                        }
                        continue;
                    }

                    VehicleDamageableTrackPart trackPart = part.TryCast<VehicleDamageableTrackPart>();
                    if (!ReferenceEquals(trackPart, null) && trackPart.Pointer != IntPtr.Zero)
                    {
                        if (!trackPart.TrackIsBroken && bulletPenMm > trackPart.armorThickness + 0.5f)
                        {
                            Vector3 tPos = AiCore.FastGetPosition(partTr);
                            float dSq = AiCore.VecDistSq(in tPos, in shooterPos);
                            if (dSq < bestWheelOrTrackDistSq)
                            {
                                bestWheelOrTrackDistSq = dSq;
                                bestWheelOrTrackPos = tPos;
                            }
                        }
                        continue;
                    }

                    float effectiveArmor = part.considerAngledArmor ? (part.armorThickness * 1.15f) : part.armorThickness;
                    if (bulletPenMm > effectiveArmor + 0.5f)
                    {
                        canPenetrateMainHull = true;
                        Vector3 pPos = AiCore.FastGetPosition(partTr);
                        float dSq = AiCore.VecDistSq(in pPos, in shooterPos);
                        if (dSq < bestPartDistSq)
                        {
                            bestPartDistSq = dSq;
                            bestPartPos = pPos;
                        }
                    }
                }

                if (canPenetrateMainHull)
                {
                    if (isTank && bestPartDistSq < float.MaxValue)
                    {
                        customAimPoint = bestPartPos;
                        hasCustomAimPoint = true;
                    }
                    return true;
                }

                if (bestWheelOrTrackDistSq < float.MaxValue)
                {
                    customAimPoint = bestWheelOrTrackPos;
                    hasCustomAimPoint = true;
                    return true;
                }
            }

            if (AiCore.IsUnityAlive(exposedCrewTarget))
            {
                customAimPoint = exposedCrewTarget.GetCenterOfUnit();
                hasCustomAimPoint = true;
                return true;
            }

            return false;
        }

        internal static bool TryOpportunisticAtGrenadeAgainstPassingVehicle(
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            SoldierAI ai,
            float curTargetDist,
            float now)
        {
            if (!AiCore.IsLocallyOwnedBot(soldier) ||
                h == null ||
                h.Tr == null ||
                soldier.inventory == null ||
                ai == null)
            {
                return false;
            }

            float prevCheckTime = h.Combat.NextAtGrenadeOppCheckTime;
            if (now < prevCheckTime || now < h.Combat.NextGrenadeRetryAfterAbortTime)
                return false;

            if (soldier.HasMovementsSlowed() ||
                soldier.isInBodyAnimation ||
                soldier.isInHandsAnimation ||
                now < soldier.stopHandsAnim_end ||
                now < soldier.throw_end_time)
            {
                return false;
            }

            h.Combat.NextAtGrenadeOppCheckTime = now + 0.65f;

            VirtualItem atGren = AiCore.FindThrowableGrenadeInInventory(soldier, findAtGrenade: true, findFragGrenade: false);
            if (atGren == null)
                return false;

            AiCore.TryGetThrowablePrefabInfo(atGren, out AiCore.ThrowablePrefabInfo atInfo);
            bool atIsImpact = atInfo.IsValid && atInfo.Fuse == FuseType.ExplodeOnImpact;
            bool atIsPhos = atInfo.IsValid && atInfo.Type == GrenadeType.phosporusGrenade;
            CombatAndSupportPolicy.ResolveLethalThrowSafetyThresholds(
                targetIsVehicle: true,
                isDedicatedAtOrDemo: true,
                isImpactFuse: atIsImpact,
                isPhosphorus: atIsPhos,
                explosionRadius: atInfo.IsValid ? atInfo.ExplosionRadius : 0f,
                out float atMinSelfDist,
                out float atSafeRadius,
                out float atPlayerSafeRadius);
            float minEffectiveRange = atMinSelfDist <= 3.0f ? 2.8f : 5.5f;
            float maxThrowRange = Mathf.Min(32.0f, soldier.GetGrenadeThrowRange(atGren));
            if (maxThrowRange < minEffectiveRange)
                return false;

            Vector3 myPos = h.Tr.position;
            bool closeInfFire = false;
            float closestInfDist = float.MaxValue;
            if (now < h.Vision.UnderFireUntil &&
                h.Vision.UnderFireAttackerPtr != IntPtr.Zero &&
                AiCore.TryGetSoldierHandles(h.Vision.UnderFireAttackerPtr, out AiCore.SoldierFastHandles ufH) &&
                ufH != null && ufH.Ref != null && ufH.Ref.IsAlive && !ufH.Ref.HasSurrended() && ufH.Tr != null)
            {
                float dUf = Vector3.Distance(myPos, ufH.Tr.position);
                if (dUf < 12.0f)
                {
                    closeInfFire = true;
                    closestInfDist = dUf;
                }
            }

            IntPtr curVisPtr = AiCore.GetRawVisibleTargetPtr(ai);
            if (!closeInfFire &&
                curVisPtr != IntPtr.Zero &&
                curTargetDist > 0.01f &&
                curTargetDist < 12.0f &&
                AiCore.TryGetSoldierHandles(curVisPtr, out AiCore.SoldierFastHandles cvH) &&
                cvH != null && cvH.Ref != null && cvH.Ref.IsAlive && !cvH.Ref.HasSurrended() &&
                (VisionPatches.HasFiredRecently(cvH.Ref, 2.0f) || (cvH.Ai != null && cvH.Ai.allowFireAtEnemy && cvH.Ref.IsAiming)))
            {
                closeInfFire = true;
                closestInfDist = curTargetDist;
            }

            if (closeInfFire)
                return false;

            var allVehicles = Vehicle.allVehicles;
            if (allVehicles == null || allVehicles.Count == 0)
                return false;

            string myFac = AiCore.GetCachedFaction(h, now);
            Vehicle bestVeh = null;
            float bestDist = float.MaxValue;
            Vehicle secondVeh = null;
            float secondDist = float.MaxValue;

            int vCount = allVehicles.Count;
            for (int i = 0; i < vCount; i++)
            {
                Vehicle v = allVehicles[i];
                if (!AiCore.IsUnityAlive(v) ||
                    v.IsDisabled() ||
                    v.IsAirVehicle() ||
                    v.transform == null ||
                    !v.IsWheeledVehicleOrTank())
                {
                    continue;
                }

                if (!CanInfantryAttackVehicleWithThrowable(v, myFac))
                    continue;

                float d = Vector3.Distance(myPos, v.transform.position);
                if (d < atMinSelfDist || d > maxThrowRange || d >= secondDist)
                    continue;

                if (VisionConfig.PreventSmallArmsFireAtTanks.Value &&
                    !CanThrowableDamageOrFlushVehicle(soldier, atGren, v))
                {
                    continue;
                }

                if (d < bestDist)
                {
                    secondVeh = bestVeh;
                    secondDist = bestDist;
                    bestVeh = v;
                    bestDist = d;
                }
                else
                {
                    secondVeh = v;
                    secondDist = d;
                }
            }

            for (int c = 0; c < 2; c++)
            {
                Vehicle cand = c == 0 ? bestVeh : secondVeh;
                float candDist = c == 0 ? bestDist : secondDist;
                if (cand == null)
                    continue;

                Spottable vSpot = cand.Cast<Spottable>();
                bool hasLos = vSpot != null && AiCore.IsValidAliveSpottable(vSpot) && soldier.CanSee(vSpot);
                Vector3 vehPos = cand.transform.position;
                bool safeClearance = hasLos && IsSafeToThrowGrenadeAt(soldier, vehPos, candDist, atSafeRadius, atMinSelfDist, atPlayerSafeRadius, ignoreVehicles: true);
                bool arcClear = safeClearance && HasClearBallisticThrowArc(soldier, atGren, cand.GetCenterOfUnit(), ignoreVehicles: true);
                if (!VehicleAndTurretPolicy.ShouldInterruptForOpportunisticAtGrenade(
                        hasDedicatedAtGrenade: true,
                        candDist,
                        maxThrowRange,
                        hasLos,
                        closeInfFire,
                        closestInfDist,
                        safeClearance,
                        arcClear,
                        now,
                        prevCheckTime,
                        minVehicleDist: atMinSelfDist))
                {
                    continue;
                }

                if (!AiCore.TryConsumeBotRpcBudget(0.45f))
                    return false;

                soldier.Throw(atGren, vSpot);
                AiCore.InvalidateSoldierInventoryCache(soldier);
                AiCore.VehicleFastHandles candVehH = AiCore.GetOrCreateVehicleHandles(cand);
                TryEmitVehicleContactCallout(
                    soldier,
                    soldier.joinedSquad,
                    candVehH,
                    vehPos,
                    now,
                    0.08f);
                return true;
            }

            return false;
        }

        internal static bool CanInfantryAttackVehicleWithThrowable(Vehicle v, string shooterFaction)
        {
            if (!AiCore.IsUnityAlive(v) || AiCore.IsNeutralFaction(shooterFaction))
                return false;

            bool hasLivingHostileOccupant = v.peopleInside > 0 && HasHostileVehicleOccupant(v, shooterFaction);
            string vFac = hasLivingHostileOccupant
                ? (GetFirstAliveVehicleOccupantFaction(v) ?? v.GetVehicleFaction())
                : v.GetVehicleFaction();
            return VehicleAndTurretPolicy.ShouldInfantryAttackVehicleWithThrowable(
                vehicleAlive: true,
                vehicleDisabled: v.IsDisabled(),
                vehicleCoverDestroyed: v.IsCoverDestroyed(),
                vehicleCanReceiveDamage: v.CanReceiveDamage,
                vehicleFactionIsNeutral: AiCore.IsNeutralFaction(vFac),
                vehicleIsEnemyFaction: AiCore.AreEnemyFactions(shooterFaction, vFac),
                hasLivingHostileOccupant: hasLivingHostileOccupant);
        }

        private static void TryThrowNormalGrenadeAtVehicle(Soldier soldier, Vehicle targetVeh, float dist)
        {
            if (!AiCore.IsLocallyOwnedBot(soldier) || targetVeh == null || targetVeh.transform == null || soldier.inventory == null)
                return;

            if (dist > 32f || soldier.isInBodyAnimation || soldier.isInHandsAnimation)
                return;

            string myFac = AiCore.GetCachedFaction(soldier);
            if (!CanInfantryAttackVehicleWithThrowable(targetVeh, myFac))
                return;

            // Prefer dedicated throwable AT / sapper grenades first, then non-mine grenades (Molotov / HE / frag)
            VirtualItem grenadeItem = AiCore.FindThrowableGrenadeInInventory(soldier, findAtGrenade: true, findFragGrenade: false);
            if (grenadeItem == null)
                grenadeItem = AiCore.FindThrowableGrenadeInInventory(soldier, findAtGrenade: false, findFragGrenade: true);

            if (grenadeItem != null)
            {
                if (VisionConfig.PreventSmallArmsFireAtTanks.Value &&
                    !CanThrowableDamageOrFlushVehicle(soldier, grenadeItem, targetVeh))
                {
                    return;
                }

                AiCore.TryGetThrowablePrefabInfo(grenadeItem, out AiCore.ThrowablePrefabInfo gInfo);
                bool isAtOrDemo = (grenadeItem.TryCast<VirtualATGrenade>() != null) ||
                                  (gInfo.IsValid && (gInfo.Type == GrenadeType.ATGrenade || gInfo.IsSatchelOrHeavyDemo)) ||
                                  gInfo.IsSatchelOrHeavyDemo;
                bool isImpact = gInfo.IsValid && gInfo.Fuse == FuseType.ExplodeOnImpact;
                bool isPhos = gInfo.IsValid && gInfo.Type == GrenadeType.phosporusGrenade;
                CombatAndSupportPolicy.ResolveLethalThrowSafetyThresholds(
                    targetIsVehicle: true,
                    isDedicatedAtOrDemo: isAtOrDemo,
                    isImpactFuse: isImpact,
                    isPhosphorus: isPhos,
                    explosionRadius: gInfo.IsValid ? gInfo.ExplosionRadius : 0f,
                    out float minSelfDist,
                    out float safeRadius,
                    out float playerSafeRadius);
                if (dist < minSelfDist)
                    return;

                float maxThrowRange = soldier.GetGrenadeThrowRange(grenadeItem);
                if (dist <= maxThrowRange &&
                    UnityEngine.Random.Range(0, 100) > 65 &&
                    IsSafeToThrowGrenadeAt(soldier, targetVeh.transform.position, dist, safeRadius, minSelfDist, playerSafeRadius, ignoreVehicles: true) &&
                    AiCore.TryConsumeBotRpcBudget(0.45f))
                {
                    soldier.Throw(grenadeItem, targetVeh.Cast<Spottable>());
                    AiCore.InvalidateSoldierInventoryCache(soldier);
                    AiCore.VehicleFastHandles tVehH = AiCore.GetOrCreateVehicleHandles(targetVeh);
                    TryEmitVehicleContactCallout(
                        soldier,
                        soldier.joinedSquad,
                        tVehH,
                        targetVeh.transform.position,
                        Time.time,
                        0.08f);
                }
            }
        }

        internal static bool TryFindVisibleFootEnemy(Soldier shooter, out Spottable bestFootEnemy, out float bestFootDist)
        {
            bestFootEnemy = null;
            bestFootDist = float.MaxValue;
            if (shooter == null || shooter.transform == null)
                return false;

            GenericGun heldGun = shooter.GetHeldGun();
            float maxWeaponDist = heldGun != null ? Mathf.Min(heldGun.DamageRange(), 185.0f) : 140.0f;
            if (maxWeaponDist < 10.0f)
                return false;

            Vector3 myPos = shooter.transform.position;
            string myFaction = shooter.faction;

            // If this is an AT soldier, temporarily toggle isAtUnit off to query vanilla's octree
            if (shooter.isAtUnit)
            {
                shooter.isAtUnit = false;
                Spottable alt = shooter.GetBestVisibleEnemy(out float altDist);
                shooter.isAtUnit = true;
                if (alt != null && !alt.IsWheeledVehicleOrTank() && !alt.IsAirVehicle() && altDist <= maxWeaponDist)
                {
                    bestFootEnemy = alt;
                    bestFootDist = altDist;
                    return true;
                }
            }

            // For any infantryman whose octree nearest-enemy query returned an invulnerable tank,
            // check nearby enemy squads for a visible enemy foot soldier (e.g. infantry advancing with the tank!)
            RefreshCombinedArmsIntelIfNeeded();
            int clusterCount = _knownEnemyClusters.Count;
            for (int i = 0; i < clusterCount; i++)
            {
                KnownEnemyCluster cluster = _knownEnemyClusters[i];
                if (AiCore.AreSameSideFactions(cluster.Faction, myFaction))
                    continue;

                for (int pass = 0; pass < 2; pass++)
                {
                    Spottable cand = pass == 0 ? cluster.PrimarySoldier : cluster.SecondarySoldier;
                    if (cand == null || cand.Pointer == IntPtr.Zero)
                        continue;

                    float d = Vector3.Distance(myPos, cand.GetCenterOfUnit());
                    if (d >= bestFootDist || d > maxWeaponDist)
                        continue;

                    if (shooter.CanSee(cand))
                    {
                        bestFootDist = d;
                        bestFootEnemy = cand;
                    }
                }
            }

            return bestFootEnemy != null;
        }

        internal static bool AllowEmergencyAtSwapBypass;

        internal static bool TryEquipOrHoldStowedAtWeaponAgainstVehicle(Soldier soldier, Vehicle targetVeh, float dist)
        {
            if (soldier == null || targetVeh == null || soldier.IsOnVehicle() || dist > 125f)
                return false;

            GenericGun g0 = soldier.GetHeldGun(0);
            if (g0 != null && g0.IsAtWeapon() && (g0.GetCurrentAmmoCount() > 0 || !soldier.IsOutOfAmmosFor(g0)))
                return true;

            AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(soldier);
            float now = AiCore.FastTime;
            if (sh != null && VehicleAndTurretPolicy.ShouldHoldPendingWeaponSwitch(now, sh.Combat.PendingWeaponSwitchUntil, false, sh.Combat.PendingSwitchToAt))
                return true;

            if (sh != null && now < sh.Combat.AtWeaponSwapCooldownUntil &&
                g0 != null && (g0.GetCurrentAmmoCount() > 0 || !soldier.IsOutOfAmmosFor(g0)))
            {
                return false;
            }

            for (int slot = 1; slot <= 2; slot++)
            {
                GenericGun g = soldier.GetHeldGun(slot);
                if (g == null || !g.IsAtWeapon() || (g.GetCurrentAmmoCount() <= 0 && soldier.IsOutOfAmmosFor(g)))
                    continue;

                float engageWindow = Mathf.Max(65f, g.DamageRange() + 20f);
                if (dist > engageWindow)
                    continue;

                if (!soldier.IsReloading &&
                    !soldier.isInHandsAnimation &&
                    !soldier.isInBodyAnimation &&
                    soldier.CanSwitchHeldItem &&
                    (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.35f)))
                {
                    soldier.SetGunTriggerPressed(false);
                    soldier.SwitchTo(slot);
                    if (sh != null)
                    {
                        sh.Combat.PendingWeaponSwitchUntil = now + 1.85f;
                        sh.Combat.PendingWeaponSwitchSlot = slot;
                        sh.Combat.PendingSwitchToAt = true;
                        sh.Combat.AtCommitUntil = now + 5.5f;
                        sh.Combat.AtCommitTargetPtr = targetVeh.Pointer;
                        sh.Combat.AtWeaponSwapCooldownUntil = now + 3.8f;
                        sh.Combat.VehicleAim = default;
                    }
                }
                return true;
            }

            return false;
        }

        // =====================================================================
        // Vanilla AI Fix: Handheld AT vs. Primary Firearm Selection (SoldierAI.UseBestWearedWeaponCheck)
        // In vanilla SoldierAI.UseBestWearedWeaponCheck (0x180561950):
        // 1) Vanilla only checks if visibleTarget is VehicleTank (0x180561B2E). When targeting an armored
        //    VehicleWithWheels (halftrack / armored car), vanilla thinks the target is NOT a vehicle and
        //    switches the soldier AWAY from their AT launcher back to their rifle (SwitchTo(1))!
        // 2) Returning false early without running the tail (0x180561CE2..0x180561D83) would skip setting
        //    SoldierAI.enemyIsInRange (+0xAE) and calling RefillAmmoForWearedWeapon(0), leaving bots muted!
        // 3) Conversely, if a non-isAtUnit soldier scavenged an AT launcher into Slot 0 (or switched to an
        //    AT weapon against armor) and now targets foot infantry, switch back to a loaded non-AT firearm
        //    only if one actually has ammo (never switch to an empty Slot 1 weapon!).
        // =====================================================================
        [HarmonyPatch(typeof(SoldierAI), nameof(SoldierAI.UseBestWearedWeaponCheck))]
        public static class SoldierAI_UseBestWearedWeaponCheck_Patch
        {
            public static bool Prefix(SoldierAI __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null)
                        return true;

                    Soldier soldier = __instance.character;
                    if (!AiCore.IsLocallyOwnedBot(soldier) ||
                        soldier.IsOnVehicle() ||
                        soldier.HoldsMeleeWeapon ||
                        soldier.IsReloading ||
                        soldier.isInHandsAnimation ||
                        soldier.isInBodyAnimation ||
                        !soldier.CanSwitchHeldItem)
                    {
                        return true;
                    }

                    Spottable vt = __instance.visibleTarget;
                    bool hasTarget = vt != null && vt.Pointer != IntPtr.Zero;
                    bool targetIsArmoredVeh = false;
                    float dist = __instance.distFromTarget;

                    if (hasTarget && vt.IsWheeledVehicleOrTank() && !vt.IsAirVehicle())
                    {
                        Vehicle targetVeh = vt.TryCast<Vehicle>();
                        if (targetVeh != null &&
                            !targetVeh.IsStatic() &&
                            GetVehicleMaxHullArmorMm(targetVeh) >= 6.0f &&
                            soldier.transform != null)
                        {
                            targetIsArmoredVeh = true;
                            dist = Vector3.Distance(soldier.transform.position, vt.GetPosition());
                        }
                    }

                    GenericGun g0 = soldier.GetHeldGun(0);
                    bool g0IsAt = g0 != null && g0.IsAtWeapon();
                    bool g0HasAmmo = g0 != null && (g0.GetCurrentAmmoCount() > 0 || !soldier.IsOutOfAmmosFor(g0));
                    float g0Range = g0 != null ? g0.DamageRange() : 0f;

                    int stowedAtSlot = -1;
                    float stowedAtRange = 0f;
                    int stowedNonAtSlot = -1;
                    float stowedNonAtRange = 0f;

                    for (int slot = 1; slot <= 2; slot++)
                    {
                        GenericGun g = soldier.GetHeldGun(slot);
                        if (g == null || (g.GetCurrentAmmoCount() <= 0 && soldier.IsOutOfAmmosFor(g)))
                            continue;

                        if (g.IsAtWeapon())
                        {
                            if (stowedAtSlot < 0)
                            {
                                stowedAtSlot = slot;
                                stowedAtRange = g.DamageRange();
                            }
                        }
                        else if (stowedNonAtSlot < 0)
                        {
                            stowedNonAtSlot = slot;
                            stowedNonAtRange = g.DamageRange();
                        }
                    }

                    float closeInfDist = 999f;
                    float now = AiCore.FastTime;
                    AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(soldier);
                    if (sh != null && g0IsAt && !g0HasAmmo)
                    {
                        sh.Combat.AtCommitUntil = 0f;
                        sh.Combat.AtCommitTargetPtr = IntPtr.Zero;
                        sh.Combat.AtWeaponSwapCooldownUntil = 0f;
                    }
                    if (sh != null && sh.Tr != null)
                    {
                        Vector3 myPos = sh.Tr.position;
                        if (sh.Vision.LastKnownTarget.WasInfantry &&
                            sh.Vision.LastKnownTarget.LastSeenTime > 0f &&
                            (now - sh.Vision.LastKnownTarget.LastSeenTime) <= 4.0f)
                        {
                            float dLk = Vector3.Distance(myPos, sh.Vision.LastKnownTarget.LastSeenPos);
                            if (dLk < closeInfDist)
                                closeInfDist = dLk;
                        }
                        if (now < sh.Vision.UnderFireUntil &&
                            sh.Vision.UnderFireFromPos.sqrMagnitude > 0.01f &&
                            (ReferenceEquals(sh.Vision.UnderFireAttacker, null) || sh.Vision.UnderFireAttacker == null || !sh.Vision.UnderFireAttacker.IsWheeledVehicleOrTank()))
                        {
                            float dUf = Vector3.Distance(myPos, sh.Vision.UnderFireFromPos);
                            if (dUf < closeInfDist)
                                closeInfDist = dUf;
                        }
                    }

                    // 1. Async SwitchToCR lock: never re-invoke SwitchTo while an in-flight swap is still completing
                    if (sh != null && sh.Combat.PendingWeaponSwitchUntil > 0f)
                    {
                        if (VehicleAndTurretPolicy.ShouldHoldPendingWeaponSwitch(
                                now,
                                sh.Combat.PendingWeaponSwitchUntil,
                                g0IsAt,
                                sh.Combat.PendingSwitchToAt))
                        {
                            if (hasTarget)
                            {
                                float pendRange = sh.Combat.PendingSwitchToAt
                                    ? Mathf.Max(55.0f, stowedAtRange)
                                    : Mathf.Max(30.0f, stowedNonAtRange);
                                __instance.enemyIsInRange = dist <= pendRange;
                            }
                            return false;
                        }

                        sh.Combat.PendingWeaponSwitchUntil = 0f;
                        if (sh.Combat.PendingSwitchToAt && g0IsAt)
                            sh.Combat.VehicleAim = default;
                    }

                    // 2. Active AT commit window: keep launcher out against committed armor unless an enemy < 18m rushes us
                    if (sh != null && sh.Combat.AtCommitUntil > now && sh.Combat.AtCommitTargetPtr != IntPtr.Zero)
                    {
                        bool commitArmorValid = false;
                        Vehicle commitVeh = null;
                        float commitDist = 999f;
                        if (AiCore.TryResolveSpottableByPtr(sh.Combat.AtCommitTargetPtr, out _, out AiCore.VehicleFastHandles commitVehH, out _) &&
                            commitVehH != null &&
                            AiCore.IsUnityAlive(commitVehH.Ref) &&
                            commitVehH.Ref.CanFight() &&
                            !commitVehH.Ref.IsStatic())
                        {
                            commitVeh = commitVehH.Ref;
                            Vector3 myPos = sh.Tr != null ? sh.Tr.position : soldier.transform.position;
                            Vector3 vehPos = AiCore.GetCachedVehiclePosition(commitVehH, AiCore.FastFrameCount);
                            commitDist = Vector3.Distance(myPos, vehPos);
                            commitArmorValid = commitDist <= 125.0f;
                        }

                        if (VehicleAndTurretPolicy.ShouldHoldAtCommitWindow(
                                now,
                                sh.Combat.AtCommitUntil,
                                g0IsAt && g0HasAmmo,
                                commitArmorValid,
                                closeInfDist <= 18.0f,
                                closeInfDist))
                        {
                            if ((!hasTarget || !targetIsArmoredVeh) && commitVeh != null)
                            {
                                Spottable commitSpot = commitVeh.TryCast<Spottable>();
                                if (commitSpot != null)
                                {
                                    __instance.visibleTarget = commitSpot;
                                    soldier.CurrentVisibleTarget = commitSpot;
                                    __instance.distFromTarget = commitDist;
                                }
                            }
                            soldier.RefillAmmoForWearedWeapon(0, false, null, true, 0);
                            bool inRange = commitDist <= g0Range;
                            __instance.enemyIsInRange = inRange;
                            if (inRange && !soldier.IsStealth)
                            {
                                __instance.allowFireAtEnemy = true;
                                if (!soldier.HasMovementsSlowed())
                                    __instance.moveLookingTarget = true;
                            }
                            return false;
                        }

                        if (!commitArmorValid || !(g0IsAt && g0HasAmmo))
                        {
                            sh.Combat.AtCommitUntil = 0f;
                            sh.Combat.AtCommitTargetPtr = IntPtr.Zero;
                        }
                    }

                    AtWeaponSelectionDecision decision = VehicleAndTurretPolicy.DecideAtWeaponSelection(
                        hasTarget,
                        targetIsArmoredVeh,
                        dist,
                        g0IsAt,
                        g0HasAmmo,
                        g0Range,
                        stowedAtSlot,
                        stowedAtRange,
                        stowedNonAtSlot,
                        stowedNonAtRange,
                        hasCloseInfantryThreat: closeInfDist <= 18.0f,
                        closeInfantryDist: closeInfDist,
                        swapCooldownActive: sh != null && now < sh.Combat.AtWeaponSwapCooldownUntil);

                    if (decision.Action == AtWeaponSwitchAction.FallthroughToVanilla)
                        return true;

                    if (decision.Action == AtWeaponSwitchAction.SwitchToSlotAndFinalize)
                    {
                        bool canSwitch = !Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.35f);
                        if (canSwitch)
                        {
                            soldier.SetGunTriggerPressed(false);
                            bool emergencySwap = !g0HasAmmo || (g0IsAt && closeInfDist <= 18.0f);
                            AllowEmergencyAtSwapBypass = emergencySwap;
                            try
                            {
                                soldier.SwitchTo(decision.TargetSlot);
                            }
                            finally
                            {
                                AllowEmergencyAtSwapBypass = false;
                            }
                            if (sh != null)
                            {
                                bool switchingToAt = stowedAtSlot >= 1 && decision.TargetSlot == stowedAtSlot;
                                sh.Combat.PendingWeaponSwitchUntil = now + 1.85f;
                                sh.Combat.PendingWeaponSwitchSlot = decision.TargetSlot;
                                sh.Combat.PendingSwitchToAt = switchingToAt;
                                sh.Combat.AtWeaponSwapCooldownUntil = now + 3.8f;
                                sh.Combat.VehicleAim = default;
                                if (switchingToAt && hasTarget && targetIsArmoredVeh)
                                {
                                    sh.Combat.AtCommitUntil = now + 5.5f;
                                    sh.Combat.AtCommitTargetPtr = vt.Pointer;
                                }
                                else
                                {
                                    sh.Combat.AtCommitUntil = 0f;
                                    sh.Combat.AtCommitTargetPtr = IntPtr.Zero;
                                }
                            }
                        }
                        else if (hasTarget)
                        {
                            soldier.RefillAmmoForWearedWeapon(0, false, null, true, 0);
                        }

                        if (hasTarget)
                        {
                            bool inRange = canSwitch ? decision.EnemyIsInRange : (g0 != null && dist <= g0Range);
                            __instance.enemyIsInRange = inRange;
                            if (!canSwitch && inRange && !soldier.IsStealth)
                            {
                                __instance.allowFireAtEnemy = true;
                                if (!soldier.HasMovementsSlowed())
                                    __instance.moveLookingTarget = true;
                            }
                        }
                        return false;
                    }

                    // HoldSlot0AndFinalize: mirror vanilla tail so Slot 0 refills & enemyIsInRange (+0xAE) is set
                    if (sh != null && g0IsAt && g0HasAmmo && hasTarget && targetIsArmoredVeh)
                    {
                        sh.Combat.AtCommitUntil = AiCore.Max(sh.Combat.AtCommitUntil, now + 4.5f);
                        sh.Combat.AtCommitTargetPtr = vt.Pointer;
                    }
                    if (decision.ShouldRefillSlot0)
                    {
                        soldier.RefillAmmoForWearedWeapon(0, false, null, true, 0);
                    }
                    if (hasTarget)
                    {
                        __instance.enemyIsInRange = decision.EnemyIsInRange;
                        if (decision.EnemyIsInRange && !soldier.IsStealth)
                        {
                            __instance.allowFireAtEnemy = true;
                            if (!soldier.HasMovementsSlowed())
                                __instance.moveLookingTarget = true;
                        }
                    }
                    return false;
                }
                catch { }
                return true;
            }
        }

        internal static bool IsTankThreateningPosition(Vehicle tankVeh, Vector3 observerPos, float maxThreatDist = 85f)
        {
            if (tankVeh == null || tankVeh.Pointer == IntPtr.Zero || !tankVeh.CanFight() || tankVeh.transform == null)
                return false;

            Vector3 tankPos = tankVeh.transform.position;
            Vector3 toObs = observerPos - tankPos;
            float distSq = toObs.sqrMagnitude;
            if (distSq > maxThreatDist * maxThreatDist)
                return false;

            // 1. Point-blank crush / hull-traverse danger zone
            if (distSq <= 14.0f * 14.0f)
                return true;

            float dist3D = Mathf.Sqrt(Mathf.Max(0.01f, distSq));
            Vector3 dir3D = toObs / dist3D;

            // 2. Closing hull moving toward the soldier within 24m
            if (dist3D <= 24.0f)
            {
                Vector3 tankVel = AiCore.GetEffectiveVehicleVelocity(tankVeh);
                if (Vector3.Dot(tankVel, dir3D) > 1.2f)
                    return true;
            }

            // 3. Unbuttoned / open-top spotter within 14m ear/peripheral range with unobstructed LOS
            if (dist3D <= 14.0f)
            {
                AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(tankVeh);
                string tankFaction = GetVehicleCrewFaction(tankVeh);
                AiCore.GetCachedVehicleSpotterStatus(vh, tankFaction, Time.time, out bool hasOpenSpotter, out _);
                if (hasOpenSpotter &&
                    !AiCore.RaycastEnvironment(tankPos + Vector3.up * 2.1f, dir3D, Mathf.Max(0.5f, dist3D - 1.5f), tankVeh.transform.root, out _))
                {
                    return true;
                }
            }

            // 4. Staffed turret/hull-MG firing arcs, Commander periscope look cone, or active target lock near the observer
            var seats = tankVeh.seats;
            if (seats != null)
            {
                Vector3 toObsFlat = new Vector3(toObs.x, 0f, toObs.z);
                Vector3 dirToObsFlat = toObsFlat.sqrMagnitude > 0.001f ? toObsFlat.normalized : Vector3.forward;
                Turret mainTurret = tankVeh.GetMainTurret(false);
                int seatCount = seats.Length;
                for (int i = 0; i < seatCount; i++)
                {
                    Seats seat = seats[i];
                    if (seat == null || seat.unitSet == null || !seat.unitSet.IsAlive || seat.connectedTurret == null)
                        continue;

                    Turret turret = seat.connectedTurret;
                    if (turret.autoPilot != null &&
                        AiCore.TryGetSpottableCenter(turret.autoPilot.CurrentVisibleTarget, out Vector3 vtPos) &&
                        (vtPos - observerPos).sqrMagnitude <= 14.0f * 14.0f)
                    {
                        return true;
                    }

                    Vector3 fireDir = turret.GetFireDir();
                    Vector3 fireDirFlat = new Vector3(fireDir.x, 0f, fireDir.z);
                    if (fireDirFlat.sqrMagnitude > 0.001f)
                    {
                        AiCore.TurretFastTraits tTraits = AiCore.GetCachedTurretTraits(turret);
                        float halfCone = tTraits.IsCommanderTurret
                            ? (dist3D <= 52.0f ? 62f : 42f)
                            : ((mainTurret != null && turret.Pointer == mainTurret.Pointer) ? 45f : 36f);
                        if (Vector3.Angle(fireDirFlat.normalized, dirToObsFlat) <= halfCone)
                            return true;
                    }
                }
            }

            return false;
        }

        private static bool TryStalkTankBlindFlank(SoldierAI ai, Soldier soldier, Vehicle targetVeh, Vector3 myPos, float dist, float now)
        {
            if (ai == null || soldier == null || targetVeh == null || targetVeh.transform == null)
                return false;

            // If carrying or drawing a ranged AT launcher (Bazooka/Panzerschreck/Panzerfaust/PIAT) with ammo,
            // crouch/hold cover rather than flanking like a satchel or AT-grenade runner!
            GenericGun g0 = soldier.GetHeldGun(0);
            float rangedAtRange = (g0 != null && g0.IsAtWeapon() && (g0.GetCurrentAmmoCount() > 0 || !soldier.IsOutOfAmmosFor(g0)))
                ? g0.DamageRange()
                : 0f;
            if (rangedAtRange <= 0f)
            {
                for (int slot = 1; slot <= 2; slot++)
                {
                    GenericGun stowed = soldier.GetHeldGun(slot);
                    if (stowed != null && stowed.IsAtWeapon() && (stowed.GetCurrentAmmoCount() > 0 || !soldier.IsOutOfAmmosFor(stowed)))
                    {
                        rangedAtRange = stowed.DamageRange();
                        break;
                    }
                }
            }
            AiCore.SoldierFastHandles atSh = AiCore.GetOrCreateSoldierHandles(soldier);
            bool activeAtCommitOrSwitch = atSh != null &&
                ((now < atSh.Combat.PendingWeaponSwitchUntil && atSh.Combat.PendingSwitchToAt) ||
                 (now < atSh.Combat.AtCommitUntil && atSh.Combat.AtCommitTargetPtr == targetVeh.Pointer));
            if ((rangedAtRange > 0f && dist <= Mathf.Max(45f, rangedAtRange)) || activeAtCommitOrSwitch)
            {
                if (!ai.IsMoving())
                    SetBotPose(ai, soldier, SoldierPose.Crouch, priority: SoldierStancePriority.TacticalCoverOrCombat);
                return false;
            }

            bool tankLookingAtMe = IsTankThreateningPosition(targetVeh, myPos, 52f);
            if (dist <= 12.5f)
            {
                // Inside the tank hull's 11.5m dead-angle depression blind zone: stay crouched while closing for the throw/plant!
                if (atSh != null)
                    atSh.Stance.ArmorBlindCrouchUntil = now + 2.2f;
                if (soldier.m_pose == SoldierPose.Idle)
                    SetBotPose(ai, soldier, SoldierPose.Crouch, true, priority: SoldierStancePriority.ArmorOrSuppressionDuck);
                return false;
            }

            if (tankLookingAtMe)
            {
                // Tank turret or Commander periscope is sweeping over us: drop to Crouch (or Prone if stationary in cover)
                // so we don't sprint upright through the tank's optics!
                if (atSh != null)
                    atSh.Stance.ArmorBlindCrouchUntil = now + 2.2f;
                if (!ai.IsMoving() && soldier.IsOnCover() && dist > 18.0f)
                    SetBotPose(ai, soldier, SoldierPose.Prone, priority: SoldierStancePriority.ArmorOrSuppressionDuck);
                else if (soldier.m_pose == SoldierPose.Idle)
                    SetBotPose(ai, soldier, SoldierPose.Crouch, true, priority: SoldierStancePriority.ArmorOrSuppressionDuck);
            }

            // When closing from 15m-42m with close-assault AT grenades/satchels/mines, arc 55 degrees off the main turret's
            // sightline toward the tank's blind flank/rear instead of running straight down the cannon barrel!
            Turret mainTurret = targetVeh.GetMainTurret(false);
            Vector3 turretLook = mainTurret != null ? mainTurret.GetFireDir() : targetVeh.transform.forward;
            turretLook.y = 0f;
            if (turretLook.sqrMagnitude < 0.01f)
                turretLook = Vector3.forward;
            else
                turretLook.Normalize();

            Vector3 tankPos = targetVeh.transform.position;
            Vector3 fromTankToMe = myPos - tankPos;
            fromTankToMe.y = 0f;
            if (fromTankToMe.sqrMagnitude > 0.25f && Vector3.Angle(turretLook, fromTankToMe.normalized) < 52.0f)
            {
                AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(soldier);
                if (sh != null && now >= sh.Stance.NextLocalCoverSeekTime)
                {
                    sh.Stance.NextLocalCoverSeekTime = now + 2.4f;
                    Vector3 right = new Vector3(turretLook.z, 0f, -turretLook.x);
                    float side = Vector3.Dot(fromTankToMe, right) >= 0f ? 1f : -1f;
                    Vector3 blindFlankDir = (-turretLook * 0.45f + right * (0.89f * side)).normalized;
                    Vector3 flankPoint = tankPos + blindFlankDir * Mathf.Clamp(dist * 0.72f, 11.0f, 22.0f);
                    bool hasWater = AiCore.TryGetActiveWaterLevel(out float waterY);
                    if (AiCore.TrySnapWalkableGroundProbe(myPos, flankPoint, 10.0f, 22.0f, 0.55f, 2.5f, hasWater, waterY, out Vector3 snappedFlank))
                    {
                        if (tankLookingAtMe)
                            sh.Stance.ArmorBlindCrouchUntil = now + 2.2f;
                        SetBotPose(ai, soldier, tankLookingAtMe ? SoldierPose.Crouch : SoldierPose.Idle, true, priority: SoldierStancePriority.TacticalCoverOrCombat);
                        AiCore.MoveBotTowardPosition(ai, soldier, snappedFlank, 1.5f, 2.4f);
                        return true;
                    }
                }
            }

            return false;
        }

        // =====================================================================
        // Sheltered Tank & Vehicle Crew Repair Patches (VehicleRepairTask)
        // =====================================================================
        [HarmonyPatch(typeof(VehicleRepairTask), nameof(VehicleRepairTask.GetCoverPosition))]
        [CompatDomain(CompatYieldFlags.SmartTankCrewRepair)]
        public static class VehicleRepairTask_GetCoverPosition_Patch
        {
            public static void Postfix(VehicleRepairTask __instance, ref Vector3 __result)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        !ModCompat.IsEnabled(VisionConfig.EnableSmartTankCrewRepair, CompatYieldFlags.SmartTankCrewRepair) ||
                        __instance == null)
                    {
                        return;
                    }

                    Vehicle veh = __instance.vehToRepair;
                    if (veh == null || veh.Pointer == IntPtr.Zero || veh.transform == null)
                        return;

                    Vector3 shelterPos = GetShelteredRepairPosition(veh, null, out _);
                    __instance.targetPos = shelterPos;
                    __instance.pose = SoldierPose.Crouch;
                    __result = shelterPos;
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(VehicleRepairTask), nameof(VehicleRepairTask.IsReached))]
        [CompatDomain(CompatYieldFlags.SmartTankCrewRepair)]
        public static class VehicleRepairTask_IsReached_Patch
        {
            public static void Postfix(VehicleRepairTask __instance, Vector3 __0, ref bool __result)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        !ModCompat.IsEnabled(VisionConfig.EnableSmartTankCrewRepair, CompatYieldFlags.SmartTankCrewRepair) ||
                        __instance == null ||
                        !__instance.VehicleStillneedsRepair)
                    {
                        return;
                    }

                    Vehicle veh = __instance.vehToRepair;
                    if (veh == null || veh.Pointer == IntPtr.Zero || veh.transform == null)
                        return;

                    if (AiCore.IsFootBotStandingOnVehicleHull(__0))
                    {
                        __result = false;
                        return;
                    }

                    IntPtr taskPtr = __instance.Pointer;
                    if (!_repairTaskStartTime.TryGetValue(taskPtr, out float startTime))
                    {
                        startTime = Time.time;
                        _repairTaskStartTime[taskPtr] = startTime;
                    }

                    Vector3 shelterPos = GetShelteredRepairPosition(veh, null, out Vector3 shelterDir);
                    Vector3 vehPos = veh.transform.position;

                    // Even if vanilla IsReached returned false (e.g. long tank hull where shelterPos is 3.2m from center),
                    // consider the repair task reached as soon as the crewman is within 2.35m of shelterPos or 2.6m of the hull OBB!
                    Vector3 toShelter = __0 - shelterPos;
                    toShelter.y = 0f;
                    if (toShelter.sqrMagnitude <= 2.35f * 2.35f && Mathf.Abs(__0.y - vehPos.y) <= 3.2f)
                    {
                        __result = true;
                        return;
                    }

                    if (IsSoldierNearVehicleHullObb(veh, __0, 2.60f, 3.2f))
                    {
                        __result = true;
                        return;
                    }

                    if (!__result)
                        return;

                    if (Time.time - startTime > 5.5f)
                        return;

                    Vector3 toSoldier = __0 - vehPos;
                    toSoldier.y = 0f;
                    if (toSoldier.sqrMagnitude > 0.04f && Vector3.Dot(toSoldier.normalized, shelterDir) >= 0.25f)
                        return;

                    __result = false;
                }
                catch { }
            }
        }

        private static void CheckBrokenWheelsOrTracks(
            Vehicle veh,
            AiCore.VehicleFastHandles vh,
            out bool hasFlatWheel,
            out bool hasBrokenTrack)
        {
            hasFlatWheel = false;
            hasBrokenTrack = false;

            if (!vh.MobilityPartsChecked)
            {
                vh.MobilityPartsChecked = true;
                var parts = veh.damageableParts;
                int count = parts != null ? parts.Count : 0;
                if (count > 0)
                {
                    List<VehicleDamageableWheelPart> wheels = null;
                    List<VehicleDamageableTrackPart> tracks = null;
                    for (int i = 0; i < count; i++)
                    {
                        VehicleDamagablePart part = parts[i];
                        if (part == null || part.Pointer == IntPtr.Zero)
                            continue;

                        VehicleDamageableWheelPart wp = part.TryCast<VehicleDamageableWheelPart>();
                        if (wp != null)
                        {
                            if (wheels == null)
                                wheels = new List<VehicleDamageableWheelPart>(4);
                            wheels.Add(wp);
                            continue;
                        }

                        VehicleDamageableTrackPart tp = part.TryCast<VehicleDamageableTrackPart>();
                        if (tp != null)
                        {
                            if (tracks == null)
                                tracks = new List<VehicleDamageableTrackPart>(2);
                            tracks.Add(tp);
                        }
                    }

                    vh.CachedWheelParts = wheels != null ? wheels.ToArray() : null;
                    vh.CachedTrackParts = tracks != null ? tracks.ToArray() : null;
                }
            }

            VehicleDamageableWheelPart[] cachedWheels = vh.CachedWheelParts;
            if (cachedWheels != null)
            {
                for (int i = 0; i < cachedWheels.Length; i++)
                {
                    VehicleDamageableWheelPart w = cachedWheels[i];
                    if (w != null && w.Pointer != IntPtr.Zero && w.WheelIsFlat)
                    {
                        hasFlatWheel = true;
                        break;
                    }
                }
            }

            VehicleDamageableTrackPart[] cachedTracks = vh.CachedTrackParts;
            if (cachedTracks != null)
            {
                for (int i = 0; i < cachedTracks.Length; i++)
                {
                    VehicleDamageableTrackPart t = cachedTracks[i];
                    if (t != null && t.Pointer != IntPtr.Zero && t.TrackIsBroken)
                    {
                        hasBrokenTrack = true;
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// Vanilla <c>MovableVehicle.CanBeRepaired</c> only checks <c>engineLife == 0 || tracksLife == 0</c>,
        /// leaving vehicles with destroyed/flat wheels (<c>WheelIsFlat</c>) unrepairable by crew AI
        /// even though <c>VehicleDamageableWheelPart.OnRepaired</c> restores them when repaired.
        /// </summary>
        [HarmonyPatch(typeof(MovableVehicle), nameof(MovableVehicle.CanBeRepaired))]
        [CompatDomain(CompatYieldFlags.SmartTankCrewRepair)]
        public static class MovableVehicle_CanBeRepaired_Patch
        {
            public static void Postfix(MovableVehicle __instance, ref bool __result)
            {
                try
                {
                    if (__result)
                        return;

                    if (!VisionConfig.EnableMod.Value ||
                        !ModCompat.IsEnabled(VisionConfig.EnableSmartTankCrewRepair, CompatYieldFlags.SmartTankCrewRepair) ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero ||
                        __instance.vehicleDisabled ||
                        AiCore.GetVehicleRemainingHullLife(__instance) <= 0)
                    {
                        return;
                    }

                    if (!__instance.IsActive())
                        return;

                    AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(__instance);
                    if (vh == null)
                        return;

                    CheckBrokenWheelsOrTracks(__instance, vh, out bool flatWheel, out bool brokenTrack);
                    __result = VehicleAndTurretPolicy.ShouldTriggerWheelOrTrackRepair(__result, true, flatWheel, brokenTrack);
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(MovableVehicle), nameof(MovableVehicle.RepairPart))]
        [CompatDomain(CompatYieldFlags.SmartTankCrewRepair)]
        public static class MovableVehicle_RepairPart_Patch
        {
            public static void Postfix(MovableVehicle __instance, VehicleInternalPart __0)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        !ModCompat.IsEnabled(VisionConfig.EnableSmartTankCrewRepair, CompatYieldFlags.SmartTankCrewRepair) ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero ||
                        __0 != VehicleInternalPart.tracks)
                    {
                        return;
                    }

                    AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(__instance);
                    if (vh == null)
                        return;

                    short tracksLifeAfter = __instance.GetDamageFor(VehicleInternalPart.tracks);
                    CheckBrokenWheelsOrTracks(__instance, vh, out _, out bool brokenTrack);
                    if (VehicleAndTurretPolicy.ShouldRestoreBrokenTracksAfterPartRepair(true, tracksLifeAfter, brokenTrack))
                    {
                        __instance.SetTracksMeshDestroyed(false);
                    }
                }
                catch { }
            }
        }

        internal static bool IsSoldierNearVehicleHullObb(Vehicle veh, Vector3 pos, float extraRadius, float maxVerticalDelta = 3.2f)
        {
            if (veh == null || veh.Pointer == IntPtr.Zero || veh.transform == null)
                return false;

            if (Mathf.Abs(pos.y - veh.transform.position.y) > maxVerticalDelta)
                return false;

            Vector4 hullObb = GetCachedVehicleLocalHullObb(veh);
            Vector3 localPos = veh.transform.InverseTransformPoint(pos);
            float dx = Mathf.Max(0f, Mathf.Abs(localPos.x - hullObb.z) - hullObb.x);
            float dz = Mathf.Max(0f, Mathf.Abs(localPos.z - hullObb.w) - hullObb.y);
            return (dx * dx + dz * dz) <= (extraRadius * extraRadius);
        }

        internal static bool TryImmediateCrewReboard(Vehicle veh, Soldier soldier)
        {
            if (veh == null || veh.Pointer == IntPtr.Zero ||
                soldier == null || soldier.Pointer == IntPtr.Zero ||
                !soldier.IsAI() || !AiCore.IsLocallyOwnedBot(soldier) ||
                !soldier.IsAlive || soldier.IsInjured || soldier.HasSurrended() ||
                soldier.IsOnVehicle() || soldier.IsEnteringVehicle || soldier.isInBodyAnimation ||
                veh.IsDisabled() || veh.IsLocked() || veh.IsCoverDestroyed() || !veh.HasSpace())
            {
                return false;
            }

            AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(veh);
            if (vh == null || ReferenceEquals(vh.Movable, null) || vh.IsAir || vh.CrewRetreatedFrom)
                return false;

            float now = Time.time;
            bool hazardCooldownActive = now < vh.EmplacementHazardCooldownUntil;
            bool justRepairedThisVeh =
                AiCore.TryGetSoldierHandles(soldier.Pointer, out AiCore.SoldierFastHandles reboardSh) &&
                reboardSh != null &&
                reboardSh.Goap.LastRepairVehiclePtr == veh.Pointer &&
                now < reboardSh.Goap.LastRepairReboardUntil;
            bool isCrewOrRepairer = justRepairedThisVeh || AiCore.IsTrueVehicleCrewSquad(soldier.joinedSquad);
            if (VehicleAndTurretPolicy.ShouldBlockVehicleBoardOnHazardCooldown(
                    isExplicitBoardOrder: false,
                    isVehicleCrew: isCrewOrRepairer,
                    isMovableVehicle: true,
                    hazardCooldownActive: hazardCooldownActive,
                    crewRetreatedFrom: vh.CrewRetreatedFrom))
            {
                return false;
            }

            ClearEmplacementAssignment(soldier.Pointer, markUnreachable: false);
            soldier.CoverPosition(veh.Cast<AiDestination>());

            if (veh.TryCast<AutoTransportVehicle>() == null &&
                TryGetBestPriorityVehicleSeatIndex(veh, out int seatIdx))
            {
                veh.GetOnVehicle(seatIdx, soldier);
            }
            else if (TryGetAvailableTurretSeatIndex(veh, out int turretIdx))
            {
                veh.GetOnVehicle(turretIdx, soldier);
            }
            else
            {
                veh.GetOnVehicleBestPos(soldier);
            }

            if (soldier.IsOnVehicle() || soldier.IsEnteringVehicle)
            {
                if (VisionConfig.DebugLogging.Value)
                    AiCore.LogDebug("CrewReboard", $"{soldier.faction} crewman immediately reboarded '{veh.name}' (entering={soldier.IsEnteringVehicle}, seated={soldier.IsOnVehicle()}).", 1.5f);

                if (AiCore.TryGetSoldierHandles(soldier.Pointer, out AiCore.SoldierFastHandles sh))
                {
                    sh.Goap.RemountTargetVehiclePtr = IntPtr.Zero;
                    sh.Goap.RemountCooldownUntil = 0f;
                    sh.Goap.LastRepairVehiclePtr = IntPtr.Zero;
                    sh.Goap.LastRepairReboardUntil = 0f;
                    SoldierOrderArbiter.Release(ref sh.OrderLease, SoldierOrderPriority.VehicleRepairOrReboard);
                }
                return true;
            }

            return false;
        }

        private static bool TryReboardVehicleAfterRepair(Vehicle veh, Soldier soldier)
        {
            bool vehValidAndHasSpace =
                veh != null && veh.Pointer != IntPtr.Zero &&
                soldier != null && soldier.Pointer != IntPtr.Zero &&
                soldier.IsAlive && !soldier.IsInjured && !soldier.IsOnVehicle() &&
                !veh.IsDisabled() && !veh.IsLocked() && !veh.IsCoverDestroyed() && veh.HasSpace();
            AiCore.VehicleFastHandles vehH = (veh != null && veh.Pointer != IntPtr.Zero)
                ? AiCore.GetOrCreateVehicleHandles(veh)
                : null;
            bool vehCrewRetreated = vehH != null && vehH.CrewRetreatedFrom;
            bool isNearHullObb = vehValidAndHasSpace &&
                                 soldier.transform != null &&
                                 IsSoldierNearVehicleHullObb(veh, soldier.transform.position, 3.6f, 3.2f);

            PostRepairReboardAction action = VehicleAndTurretPolicy.EvaluatePostRepairReboardAction(
                vehValidAndHasSpace,
                vehCrewRetreated,
                isNearHullObb);

            if (action == PostRepairReboardAction.Release)
            {
                if (soldier != null && soldier.Pointer != IntPtr.Zero && AiCore.TryGetSoldierHandles(soldier.Pointer, out AiCore.SoldierFastHandles failSh))
                {
                    failSh.Goap.LastRepairVehiclePtr = IntPtr.Zero;
                    failSh.Goap.LastRepairReboardUntil = 0f;
                    SoldierOrderArbiter.Release(ref failSh.OrderLease, SoldierOrderPriority.VehicleRepairOrReboard);
                }
                return false;
            }

            if (action == PostRepairReboardAction.BoardImmediately && TryImmediateCrewReboard(veh, soldier))
                return true;

            float now = Time.time;
            AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(soldier);
            if (sh != null)
            {
                if (vehH != null)
                {
                    if (vehH.BoardingWaitUntil < now + 8.0f)
                        vehH.BoardingWaitUntil = now + 8.0f;
                    VehicleMotionArbiter.TryAcquire(ref vehH.MotionLease, VehicleMotionPriority.BoardingWait, now, 8.0f);
                }

                sh.Goap.LastRepairVehiclePtr = veh.Pointer;
                sh.Goap.LastRepairReboardUntil = now + 35.0f;
                sh.Goap.RemountCooldownUntil = 0f;

                return SoldierOrderArbiter.TryIssueCoverOrder(
                    soldier,
                    sh,
                    veh.Cast<AiDestination>(),
                    SoldierOrderPriority.VehicleRepairOrReboard,
                    "tank_reboard",
                    now,
                    18.0f);
            }

            soldier.CoverPosition(veh.Cast<AiDestination>());
            return true;
        }

        [HarmonyPatch(typeof(VehicleRepairTask), nameof(VehicleRepairTask.OnCoverReached))]
        [CompatDomain(CompatYieldFlags.SmartTankCrewRepair)]
        public static class VehicleRepairTask_OnCoverReached_Patch
        {
            public static bool Prefix(VehicleRepairTask __instance, Soldier __0)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        !ModCompat.IsEnabled(VisionConfig.EnableSmartTankCrewRepair, CompatYieldFlags.SmartTankCrewRepair) ||
                        __instance == null ||
                        __0 == null)
                    {
                        return true;
                    }

                    if (!__0.IsAI() || !AiCore.IsLocallyOwnedBot(__0))
                        return true;

                    Vehicle targetVeh = __instance.vehToRepair;
                    if (!__instance.VehicleStillneedsRepair || __0.GetRepairTools() == null)
                    {
                        if (__0.GetRepairTools() == null && __0.hasTools)
                            __0.DetectAndUpdateRole();

                        if (TryReboardVehicleAfterRepair(targetVeh, __0))
                            return false;

                        return true;
                    }

                    if (VisionConfig.EnableEmergentDecisionEngine != null &&
                        VisionConfig.EnableEmergentDecisionEngine.Value &&
                        (__0.joinedSquad == null || !AiCore.HasAnyHumanPlayerInSquad(__0.joinedSquad)) &&
                        targetVeh != null &&
                        EmergentRuntimeBridge.TryEvaluateEmergentVehicleCrew(targetVeh, out _, out _))
                    {
                        var vhRep = AiCore.GetOrCreateVehicleHandles(targetVeh);
                        if (vhRep != null &&
                            vhRep.Emergent.HasDecision &&
                            vhRep.Emergent.CurrentDecision.UnsafePrereqRejected)
                        {
                            TryReboardVehicleAfterRepair(targetVeh, __0);
                            return false;
                        }
                    }

                    // Ensure the crewman automatically remounts his tank/vehicle once repair finishes!
                    __instance.getOnVehicleAfter = true;

                    if (AiCore.TryGetSoldierHandles(__0.Pointer, out AiCore.SoldierFastHandles rsh))
                    {
                        float nowRep = Time.time;
                        if (targetVeh != null && targetVeh.Pointer != IntPtr.Zero)
                        {
                            rsh.Goap.LastRepairVehiclePtr = targetVeh.Pointer;
                            rsh.Goap.LastRepairReboardUntil = nowRep + 40.0f;
                        }
                        SoldierOrderArbiter.TryAcquire(
                            ref rsh.OrderLease,
                            SoldierOrderPriority.VehicleRepairOrReboard,
                            "tank_repair_active",
                            nowRep,
                            18.0f);
                    }

                    if (__0.aiController != null)
                    {
                        SetBotPose(__0.aiController, __0, SoldierPose.Crouch, forceImmediate: false, priority: SoldierStancePriority.MovementOverrideOrVault);
                        __0.SetGunTriggerPressed(false);

                        // Tank repair is absolute priority for dismounted crews—only abort for point-blank self-defense (< 6.0m)
                        if (__0.aiController.HasEnemyAndCanFireAtHim &&
                            __0.aiController.distFromTarget > 0.1f &&
                            __0.aiController.distFromTarget < 6.0f)
                        {
                            TryReboardVehicleAfterRepair(targetVeh, __0);
                            return false;
                        }
                    }
                    else
                    {
                        SetBotPose(null, __0, SoldierPose.Crouch, forceImmediate: false, priority: SoldierStancePriority.MovementOverrideOrVault);
                    }

                    if (_countedRepairTasks.Add(__instance.Pointer))
                    {
                        ShelteredRepairsCount++;
                    }
                }
                catch { }
                return true;
            }
        }

        internal static bool IsSquadVehicleSeekingRepairStation(Squad sq)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero || sq.Leader == null || !sq.Leader.IsOnVehicle())
                return false;

            Vehicle v = sq.Leader.GetCurrentVehicle();
            AiCore.VehicleFastHandles vh = v != null ? AiCore.GetOrCreateVehicleHandles(v) : null;
            RepairStation st = vh != null ? vh.SeekingRepairStation : null;
            return st != null && st.Pointer != IntPtr.Zero;
        }

        internal static bool IsSquadVehicleAnsweringTankSupport(Squad sq)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero || sq.Leader == null || !sq.Leader.IsOnVehicle())
                return false;

            Vehicle v = sq.Leader.GetCurrentVehicle();
            return v != null &&
                   AiCore.TryGetVehicleHandles(v.Pointer, out AiCore.VehicleFastHandles vh) &&
                   vh.AnsweringTankSupport;
        }

        internal static bool IsSquadVehicleHoldingObjectiveStandoff(Squad sq)
        {
            if (sq == null || sq.Pointer == IntPtr.Zero || sq.Leader == null || !sq.Leader.IsOnVehicle())
                return false;

            Vehicle v = sq.Leader.GetCurrentVehicle();
            if (v == null || !AiCore.TryGetVehicleHandles(v.Pointer, out AiCore.VehicleFastHandles vh) || !vh.ObjectiveStandoffActive)
                return false;

            SquadTask curTask = sq.currentTask;
            if (curTask == null || curTask.Pointer == IntPtr.Zero || vh.ObjectiveStandoffTaskPtr != curTask.Pointer)
                return false;

            MissionTask mt = curTask.TryCast<MissionTask>();
            if (mt != null && mt.Pointer != IntPtr.Zero && !mt.IsTaskEnabled())
                return false;

            if (Time.time < vh.ObjectiveStandoffHoldUntil)
                return true;

            return v.transform != null &&
                   (v.transform.position - vh.ObjectiveStandoffAnchor).sqrMagnitude <= 16.0f * 16.0f;
        }

        internal static bool ShouldSuppressVanillaVehicleMoveDestination(AIVehicle ai, Vehicle veh, Squad squadInside)
        {
            if (ai == null || veh == null || veh.Pointer == IntPtr.Zero || squadInside == null || squadInside.Pointer == IntPtr.Zero)
                return false;

            bool isLocallyOwnedAi = AiCore.IsLocallyOwnedVehicle(veh) &&
                                    !AiCore.IsAnyHumanPlayerInsideVehicle(veh) &&
                                    !AiCore.IsAnyHumanPlayerDriving(veh);
            bool hasHumanInSquad = AiCore.HasAnyHumanPlayerInSquad(squadInside);

            SquadTask curTask = squadInside.currentTask;
            bool hasActiveTask = curTask != null && curTask.Pointer != IntPtr.Zero;
            bool taskEnabled = hasActiveTask;
            if (hasActiveTask)
            {
                MissionTask mt = curTask.TryCast<MissionTask>();
                if (mt != null && mt.Pointer != IntPtr.Zero && !mt.IsTaskEnabled())
                    taskEnabled = false;
            }

            if (!AiCore.TryGetVehicleHandles(veh.Pointer, out AiCore.VehicleFastHandles vh))
                return false;

            bool seekingRepairStation = vh.SeekingRepairStation != null && vh.SeekingRepairStation.Pointer != IntPtr.Zero;
            bool answeringTankSupport = vh.AnsweringTankSupport;
            bool objectiveStandoffActive = vh.ObjectiveStandoffActive;
            bool standoffMatchesCurrentTask = hasActiveTask && vh.ObjectiveStandoffTaskPtr == curTask.Pointer;
            bool standoffHoldActiveOrParked = objectiveStandoffActive &&
                (Time.time < vh.ObjectiveStandoffHoldUntil ||
                 (veh.transform != null && (veh.transform.position - vh.ObjectiveStandoffAnchor).sqrMagnitude <= 16.0f * 16.0f));

            return VehicleAndTurretPolicy.ShouldSkipVanillaVehicleMoveDestinationUpdate(
                isLocallyOwnedAi,
                hasHumanInSquad,
                hasActiveTask,
                taskEnabled,
                seekingRepairStation,
                answeringTankSupport,
                objectiveStandoffActive,
                standoffMatchesCurrentTask,
                standoffHoldActiveOrParked);
        }

        [HarmonyPatch(typeof(VAI_Movable), nameof(VAI_Movable.UpdateMoveDestination))]
        [CompatDomain(CompatYieldFlags.CombinedArmsPrioritySupport)]
        public static class VAI_Movable_UpdateMoveDestination_Patch
        {
            public static bool Prefix(AIVehicle __0, Vehicle __1, Squad __2)
            {
                if (!VisionConfig.EnableMod.Value || ModCompat.IsYielded(CompatYieldFlags.CombinedArmsPrioritySupport))
                    return true;

                try
                {
                    if (ShouldSuppressVanillaVehicleMoveDestination(__0, __1, __2))
                        return false;
                }
                catch { }

                return true;
            }
        }

        [HarmonyPatch(typeof(VAI_MovableArtillery), nameof(VAI_MovableArtillery.UpdateMoveDestination))]
        [CompatDomain(CompatYieldFlags.CombinedArmsPrioritySupport)]
        public static class VAI_MovableArtillery_UpdateMoveDestination_Patch
        {
            public static bool Prefix(AIVehicle __0, Vehicle __1, Squad __2)
            {
                if (!VisionConfig.EnableMod.Value || ModCompat.IsYielded(CompatYieldFlags.CombinedArmsPrioritySupport))
                    return true;

                try
                {
                    if (ShouldSuppressVanillaVehicleMoveDestination(__0, __1, __2))
                        return false;
                }
                catch { }

                return true;
            }
        }

        private static bool TryRouteVehicleToRepairStation(AIVehicle aiVeh, Vehicle veh, float now)
        {
            if (aiVeh == null || veh == null || veh.Pointer == IntPtr.Zero || veh.transform == null)
                return false;

            IntPtr vehPtr = veh.Pointer;
            AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(veh);
            if (!AiCore.IsLocallyOwnedVehicle(veh) ||
                veh.IsDisabled() ||
                veh.IsAirVehicle() ||
                AiCore.IsAnyHumanPlayerInsideVehicle(veh) ||
                AiCore.IsAnyHumanPlayerDriving(veh) ||
                !veh.HasDriver())
            {
                if (vh != null)
                    vh.SeekingRepairStation = null;
                return false;
            }

            MovableVehicle mov = veh.TryCast<MovableVehicle>();
            if (mov == null)
                return false;

            // MovableVehicle.GetPercentageDamageFor (0x1808270C0) returns remaining health ratio [0..1] (1.0f = undamaged).
            // Cannot drive to a repair station if tracks or engine are destroyed (<= 5% health remaining; crew must field-repair first).
            float tracksHealth = Mathf.Clamp01(mov.GetPercentageDamageFor(VehicleInternalPart.tracks));
            float engineHealth = Mathf.Clamp01(mov.GetPercentageDamageFor(VehicleInternalPart.engine));
            if (tracksHealth <= 0.05f || engineHealth <= 0.05f)
            {
                if (vh != null)
                    vh.SeekingRepairStation = null;
                return false;
            }

            RefreshCombinedArmsIntelIfNeeded();
            if (_activeRepairStations.Count == 0)
            {
                if (vh != null)
                    vh.SeekingRepairStation = null;
                return false;
            }

            float hullDamage = 1.0f - Mathf.Clamp01(mov.GetPercentageDamageFor(VehicleInternalPart.hull));
            float fuelDamage = 1.0f - Mathf.Clamp01(mov.GetPercentageDamageFor(VehicleInternalPart.fuelTank));
            float tracksDamage = 1.0f - tracksHealth;
            float engineDamage = 1.0f - engineHealth;
            float maxPartDamage = Mathf.Max(Mathf.Max(hullDamage, fuelDamage), Mathf.Max(tracksDamage, engineDamage));

            Turret mainTurret = veh.GetMainTurret(false);
            bool outOfTurretAmmo = false;
            if (AiCore.IsUnityAlive(mainTurret) && mainTurret.WeaponsCount() > 0)
            {
                TurretGun mainGun = AiCore.IsTurretGunPtr(mainTurret.Pointer)
                    ? Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<TurretGun>(mainTurret.Pointer)
                    : mainTurret.TryCast<TurretGun>();
                if (AiCore.IsUnityAlive(mainGun))
                {
                    bool hasAmmoSlots = false;
                    var weapons = mainGun.weapons;
                    if (weapons != null)
                    {
                        for (int wi = 0; wi < weapons.Length; wi++)
                        {
                            TurretWeapon tw = weapons[wi];
                            if (tw != null && tw.ammos != null && tw.ammos.Length > 0)
                            {
                                hasAmmoSlots = true;
                                break;
                            }
                        }
                    }
                    bool hasLoadedOrStored = hasAmmoSlots && mainGun.HasAmmo();
                    bool hasInvAmmo = hasAmmoSlots && !hasLoadedOrStored && mainGun.HasAnyAmmo();
                    outOfTurretAmmo = VehicleAndTurretPolicy.IsTurretGunOutOfAmmoForResupply(
                        isTurretGun: true,
                        hasConfiguredAmmoSlots: hasAmmoSlots,
                        hasLoadedOrStoredAmmo: hasLoadedOrStored,
                        hasInventoryAmmo: hasInvAmmo);
                }
            }

            RepairStation activeStation = vh != null ? vh.SeekingRepairStation : null;
            bool alreadySeeking = activeStation != null &&
                                  activeStation.Pointer != IntPtr.Zero &&
                                  activeStation.gameObject != null &&
                                  activeStation.gameObject.activeInHierarchy &&
                                  activeStation.transform != null;

            if (!alreadySeeking && vh != null && now < vh.NextRepairStationAttemptTime)
                return false;

            Vector3 vehPos = veh.transform.position;
            float activeRadius = alreadySeeking ? Mathf.Max(5.0f, activeStation.radius) : 0f;
            bool insideStationNow = alreadySeeking &&
                                    (activeStation.transform.position - vehPos).sqrMagnitude <= activeRadius * activeRadius;
            bool needsStation = alreadySeeking
                ? (outOfTurretAmmo || maxPartDamage > 0.08f || (insideStationNow && (maxPartDamage > 0.02f || veh.CanRefillAmmmo())))
                : (outOfTurretAmmo || maxPartDamage >= 0.40f);

            if (!needsStation)
            {
                if (alreadySeeking)
                {
                    if (vh != null)
                    {
                        vh.SeekingRepairStation = null;
                        vh.RepairStationRouteStartedAt = 0f;
                        vh.RepairStationBestDist = 0f;
                    }
                    Squad sq = aiVeh.squadInside;
                    if (sq != null && !AiCore.HasAnyHumanPlayerInSquad(sq) && sq.Leader != null)
                    {
                        sq.timed_order_end = 0f;
                        sq.Leader_OrderAttackCurrentTask(sq.Leader);
                    }
                    aiVeh.rerollDestination = true;
                    try { aiVeh.UpdatePath(); } catch { }
                    if (VisionConfig.DebugLogging.Value)
                    {
                        AiCore.LogDebug("RepairStation", $"Vehicle finished repairing/re-arming at RepairStation and is returning to battle.");
                    }
                }
                return false;
            }

            string myFaction = GetVehicleCrewFaction(veh, mainTurret);
            RepairStation bestStation = alreadySeeking ? activeStation : null;

            if (bestStation != null && (bestStation.transform.position - vehPos).sqrMagnitude > 420.0f * 420.0f)
            {
                if (vh != null)
                    vh.SeekingRepairStation = null;
                bestStation = null;
            }

            if (bestStation == null)
            {
                // Cap repair-station detours to 360m when completely out of main turret ammo (240m for partial damage)
                // so armor never abandons the frontline to drive 700m+ across large Conquest/Operation maps!
                float maxSearchDist = outOfTurretAmmo ? 360.0f : 240.0f;
                float bestDistSq = maxSearchDist * maxSearchDist;
                for (int i = 0; i < _activeRepairStations.Count; i++)
                {
                    RepairStation st = _activeRepairStations[i];
                    if (st == null || st.Pointer == IntPtr.Zero || st.gameObject == null || !st.gameObject.activeInHierarchy || st.transform == null)
                        continue;

                    Vector3 stPos = st.transform.position;
                    float dSq = (stPos - vehPos).sqrMagnitude;
                    if (dSq >= bestDistSq)
                        continue;

                    bool overrun = false;
                    if (!string.IsNullOrEmpty(myFaction))
                    {
                        for (int c = 0; c < _knownEnemyClusters.Count; c++)
                        {
                            if (!AiCore.AreSameSideFactions(_knownEnemyClusters[c].Faction, myFaction) &&
                                (_knownEnemyClusters[c].Position - stPos).sqrMagnitude <= 40.0f * 40.0f)
                            {
                                overrun = true;
                                break;
                            }
                        }
                    }
                    if (overrun)
                        continue;

                    bestDistSq = dSq;
                    bestStation = st;
                }
            }

            if (bestStation == null)
                return false;

            bool startedNewRoute = !alreadySeeking || activeStation.Pointer != bestStation.Pointer;
            if (vh != null)
                vh.SeekingRepairStation = bestStation;
            Vector3 stationPos = bestStation.transform.position;
            float stationRadius = Mathf.Max(5.0f, bestStation.radius);
            float distToStation = Vector3.Distance(vehPos, stationPos);

            if (vh != null)
            {
                if (startedNewRoute || vh.RepairStationRouteStartedAt <= 0f)
                {
                    vh.RepairStationRouteStartedAt = now;
                    vh.RepairStationBestDist = distToStation;
                }
                else if (distToStation > stationRadius * 0.95f)
                {
                    if (distToStation < vh.RepairStationBestDist - 8.0f)
                    {
                        vh.RepairStationBestDist = distToStation;
                        vh.RepairStationRouteStartedAt = now;
                    }
                    else if ((now - vh.RepairStationRouteStartedAt) >= 24.0f)
                    {
                        vh.SeekingRepairStation = null;
                        vh.RepairStationRouteStartedAt = 0f;
                        vh.RepairStationBestDist = 0f;
                        vh.NextRepairStationAttemptTime = now + 45.0f;
                        Squad abortSq = aiVeh.squadInside;
                        if (abortSq != null && !AiCore.HasAnyHumanPlayerInSquad(abortSq) && abortSq.Leader != null)
                        {
                            abortSq.timed_order_end = 0f;
                            abortSq.Leader_OrderAttackCurrentTask(abortSq.Leader);
                        }
                        aiVeh.rerollDestination = true;
                        try { aiVeh.UpdatePath(); } catch { }
                        return false;
                    }
                }
                else
                {
                    vh.RepairStationBestDist = distToStation;
                    vh.RepairStationRouteStartedAt = now;
                }
            }

            Squad crewSq = aiVeh.squadInside;
            if (crewSq != null && !AiCore.HasAnyHumanPlayerInSquad(crewSq))
            {
                crewSq.order = Order.defend;
                crewSq.moveOrderPosition = stationPos;
                crewSq.moveOrderRadius = Mathf.Max(4.0f, stationRadius * 0.65f);
                if (crewSq.timed_order_end < now + 6.0f)
                    crewSq.timed_order_end = now + 6.0f;
            }

            if (distToStation <= stationRadius * 0.85f)
            {
                // Parked inside the RepairStation circle: hold brake while RepairStation.Update repairs parts & refills turrets!
                float holdUntil = now + 1.0f;
                if (aiVeh.resumeDriveTime < holdUntil)
                    aiVeh.resumeDriveTime = holdUntil;
                return true;
            }

            if ((aiVeh.setVehicleDestination - stationPos).sqrMagnitude > 4.0f * 4.0f)
            {
                aiVeh.setVehicleDestination = stationPos;
                aiVeh.rerollDestination = false;
                try { aiVeh.UpdatePath(); } catch { }
                if (TryRecordCombinedArmsAssist(vehPtr, now))
                {
                    AiCore.LogDebug(
                        "RepairStation",
                        $"{myFaction ?? "AI"} vehicle routing to RepairStation ({distToStation:F0}m away, dmg:{maxPartDamage * 100f:F0}%, dryAmmo:{outOfTurretAmmo}).");
                }
            }

            return true;
        }

        private static void TrySteerVehicleTowardKnownThreat(AIVehicle aiVeh, Vehicle veh, float now)
        {
            if (!AiCore.IsUnityAlive(aiVeh) || !AiCore.IsUnityAlive(veh))
                return;

            // 1. Route damaged or out-of-ammo vehicles to a nearby safe RepairStation
            if (TryRouteVehicleToRepairStation(aiVeh, veh, now))
                return;

            if (!ModCompat.IsEnabled(VisionConfig.EnableCombinedArmsPrioritySupport, CompatYieldFlags.CombinedArmsPrioritySupport) ||
                !AiCore.IsLocallyOwnedVehicle(veh) ||
                !veh.CanFight() ||
                veh.IsAirVehicle() ||
                AiCore.IsAnyHumanPlayerInsideVehicle(veh) ||
                AiCore.IsAnyHumanPlayerDriving(veh))
            {
                return;
            }

            MovableVehicle mv = veh.TryCast<MovableVehicle>();
            if (!AiCore.IsUnityAlive(mv))
                return;

            Turret mainTurret = veh.GetMainTurret(false);
            if (!AiCore.IsUnityAlive(mainTurret))
                return;

            string myFaction = GetVehicleCrewFaction(veh, mainTurret);
            if (string.IsNullOrEmpty(myFaction))
                return;

            RefreshCombinedArmsIntelIfNeeded();

            IntPtr vehPtr = veh.Pointer;
            AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(veh);
            Transform vehTr = (vh != null && AiCore.IsUnityAlive(vh.Tr)) ? vh.Tr : veh.transform;
            if (!AiCore.IsUnityAlive(vehTr))
                return;

            vehTr.GetPositionAndRotation(out Vector3 vehPos, out Quaternion vehRot);
            Vector3 vehFwd = AiCore.QuaternionForward(in vehRot);
            Vector3 squadDest = aiVeh.GetCurrentSquadDestination();
            Squad crewSq = aiVeh.squadInside;
            bool hasCrewSq = !ReferenceEquals(crewSq, null) && crewSq.Pointer != IntPtr.Zero;

            // Resolve the true objective task anchor (AIVehicle.GetCurrentSquadDestination returns
            // Squad.moveOrderPosition when order != follow, which would otherwise point at BH's own
            // previous standoff/intercept anchor instead of the objective).
            Vector3 objectiveRefPos = squadDest;
            float objectiveRefRadius = aiVeh.GetCurrentSquadDestinationAreaSize();
            SquadTask curTask = hasCrewSq ? crewSq.currentTask : null;
            bool hasCurTask = !ReferenceEquals(curTask, null) && curTask.Pointer != IntPtr.Zero;
            if (hasCurTask)
            {
                objectiveRefPos = curTask.GetTaskDestination();
                objectiveRefRadius = Mathf.Clamp(curTask.GetTaskAreaRadius(), 14.0f, 45.0f);
            }
            float objectiveInterceptThreshold = AiCore.Max(32.0f, objectiveRefRadius * 1.15f);

            // 2. Answer explicit friendly RadioRequest.tankSupport calls when within 320m of the objective;
            //    otherwise let combat tanks/TDs intercept Radio-Net-confirmed enemy armor when not
            //    already committed to objective standoff/close-support, keeping vanilla pathfinding intact.
            Vector3 bestFocusPos = AiCore.VecZero;
            float bestFocusScore = -999f;
            Squad focusSupportSquad = null;
            IntPtr focusTargetPtr = IntPtr.Zero;
            bool isCounterArmorIntercept = false;
            IntPtr lockedTargetPtr = vh != null ? vh.TankSupportTargetPtr : IntPtr.Zero;
            float lockedTargetScore = -999f;

            for (int r = 0; r < _activeRadioRequests.Count; r++)
            {
                ActiveRadioSupportInfo req = _activeRadioRequests[r];
                if (req.RequestType != RadioRequest.tankSupport || !AiCore.AreSameSideFactions(req.Faction, myFaction))
                    continue;

                float distToObj = AiCore.VecDist(in objectiveRefPos, in req.Position);
                if (distToObj > 320.0f)
                    continue;

                float score = 95.0f - (distToObj * 0.15f);
                IntPtr reqPtr = (!ReferenceEquals(req.SourceSquad, null) && req.SourceSquad.Pointer != IntPtr.Zero)
                    ? req.SourceSquad.Pointer
                    : IntPtr.Zero;
                if (lockedTargetPtr != IntPtr.Zero && reqPtr == lockedTargetPtr && score > lockedTargetScore)
                    lockedTargetScore = score;
                if (score > bestFocusScore)
                {
                    bestFocusScore = score;
                    bestFocusPos = req.Position;
                    focusSupportSquad = req.SourceSquad;
                    focusTargetPtr = reqPtr;
                }
            }

            bool selfIsTank = !ReferenceEquals(veh.TryCast<VehicleTank>(), null);
            if ((ReferenceEquals(focusSupportSquad, null) || focusSupportSquad.Pointer == IntPtr.Zero) &&
                !veh.IsTransportVehicle() &&
                (selfIsTank || GetVehicleMaxHullArmorMm(veh) >= 12.0f))
            {
                int clusterCount = _knownEnemyClusters.Count;
                for (int c = 0; c < clusterCount; c++)
                {
                    KnownEnemyCluster cluster = _knownEnemyClusters[c];
                    if (ReferenceEquals(cluster.VehicleTarget, null) || cluster.VehicleTarget.Pointer == IntPtr.Zero || AiCore.AreSameSideFactions(cluster.Faction, myFaction))
                        continue;

                    Vehicle enemyVeh = cluster.VehicleTarget.TryCast<Vehicle>();
                    if (!AiCore.IsUnityAlive(enemyVeh) ||
                        enemyVeh.IsAirVehicle() ||
                        !enemyVeh.IsWheeledVehicleOrTank() ||
                        !enemyVeh.CanFight() ||
                        GetVehicleMaxHullArmorMm(enemyVeh) < 12.0f)
                    {
                        continue;
                    }

                    AiCore.VehicleFastHandles evh = AiCore.GetOrCreateVehicleHandles(enemyVeh);
                    Transform evhTr = (evh != null && AiCore.IsUnityAlive(evh.Tr)) ? evh.Tr : enemyVeh.transform;
                    if (!AiCore.IsUnityAlive(evhTr))
                        continue;

                    Vector3 enemyPos = AiCore.FastGetPosition(evhTr);
                    float distToVeh = AiCore.VecDist(in vehPos, in enemyPos);
                    if (distToVeh < 45.0f || distToVeh > 340.0f)
                        continue;

                    if (AiCore.VecDistSq(in objectiveRefPos, in enemyPos) > 320.0f * 320.0f)
                        continue;

                    if (!CanTurretEffectivelyDamageArmoredVehicle(mainTurret, enemyVeh, distToVeh))
                        continue;

                    float spreadBonus = (AiCore.GetDeterministicHash(vehPtr, c + 11) & 3) * 3.0f;
                    float score = cluster.BasePriority +
                                  (cluster.IsEngagingFriendlies ? 32.0f : 0f) +
                                  (cluster.IsMarkedOrPinPoint ? 15.0f : 0f) +
                                  spreadBonus -
                                  (distToVeh * 0.14f);
                    if (lockedTargetPtr != IntPtr.Zero && enemyVeh.Pointer == lockedTargetPtr && score > lockedTargetScore)
                        lockedTargetScore = score;
                    if (score > bestFocusScore)
                    {
                        bestFocusScore = score;
                        bestFocusPos = enemyPos;
                        focusTargetPtr = enemyVeh.Pointer;
                        isCounterArmorIntercept = true;
                    }
                }
            }

            mainTurret.CheckBullets(out bool mainHasHe, out bool mainHasAp, out bool mainHasFire, out _);
            bool isPureFlameTank = mainHasFire && !mainHasHe && !mainHasAp;
            bool isIndirectArty = IsIndirectArtilleryVehicle(veh, vh, mainTurret);
            bool armorStandoffEnabled = ModCompat.IsEnabled(VisionConfig.EnableArmorObjectiveStandoff, CompatYieldFlags.CombinedArmsPrioritySupport);

            bool hasFocusSupportSq = !ReferenceEquals(focusSupportSquad, null) && focusSupportSquad.Pointer != IntPtr.Zero;
            bool isExplicitTankSupportRadio = hasFocusSupportSq;
            bool hasMissionFocus = !isIndirectArty && (hasFocusSupportSq || (isCounterArmorIntercept && bestFocusScore > -900f));
            float focusDistFromObjective = hasMissionFocus ? AiCore.VecDist(in objectiveRefPos, in bestFocusPos) : 0f;

            bool objectiveStandoffActive = vh != null && vh.ObjectiveStandoffActive;
            bool closeSupportCommittedSameTask = vh != null && hasCurTask &&
                vh.ObjectiveCloseSupportTaskPtr == curTask.Pointer &&
                (now < vh.ObjectiveCloseSupportCommitUntil || AiCore.VecDist(in vehPos, in objectiveRefPos) <= 75.0f);
            bool higherLeaseActive = vh != null &&
                VehicleMotionArbiter.IsBlockedByHigherPriority(in vh.MotionLease, VehicleMotionPriority.StandoffHold, now);
            bool alreadyAnswering = vh != null && vh.AnsweringTankSupport;
            bool sameTargetAsLocked = alreadyAnswering && lockedTargetPtr != IntPtr.Zero && focusTargetPtr == lockedTargetPtr;
            float tankSupportHoldUntil = vh != null ? vh.TankSupportHoldUntil : 0f;

            bool skipDesiredDestCompute = !hasMissionFocus ||
                (!isExplicitTankSupportRadio && (objectiveStandoffActive || closeSupportCommittedSameTask)) ||
                (focusDistFromObjective <= objectiveInterceptThreshold && !(alreadyAnswering && now < tankSupportHoldUntil));

            Vector3 desiredDest = AiCore.VecZero;
            float anchorDeltaMeters = 0f;
            if (!skipDesiredDestCompute)
            {
                Vector3 fromFocusToTank = AiCore.VecSub(in vehPos, in bestFocusPos);
                fromFocusToTank.y = 0f;
                Vector3 standoffDir = AiCore.VecSqrMag(in fromFocusToTank) > 0.25f ? AiCore.VecNorm(in fromFocusToTank) : AiCore.VecScale(in vehFwd, -1f);
                float standoffDist = isCounterArmorIntercept ? 82.0f : 38.0f;
                if (armorStandoffEnabled && !isPureFlameTank)
                {
                    AiCore.EnsureWorldSnapshot();
                    int infNearTank = 0;
                    int wSolCount = AiCore.WorldSoldierCount;
                    var wSols = AiCore.WorldSoldiers;
                    for (int wi = 0; wi < wSolCount; wi++)
                    {
                        ref AiCore.SoldierSnapshot ws = ref wSols[wi];
                        if (ws.IsOnVehicle || ws.HasSurrendered || !AiCore.AreSameSideFactions(myFaction, ws.Faction))
                            continue;
                        if (AiCore.VecDistSq(in ws.Pos, in vehPos) <= 65.0f * 65.0f)
                        {
                            infNearTank++;
                            if (infNearTank >= 3)
                                break;
                        }
                    }
                    if (isCounterArmorIntercept)
                        standoffDist = infNearTank >= 3 ? 82.0f : 90.0f;
                    else
                        standoffDist = infNearTank >= 3 ? 65.0f : 76.0f;
                }
                desiredDest = AiCore.VecAddScaled(in bestFocusPos, in standoffDir, standoffDist);
                if (Physics.Raycast(
                        AiCore.Vec3(desiredDest.x, bestFocusPos.y + 22.0f, desiredDest.z),
                        AiCore.VecDown,
                        out RaycastHit sHit,
                        50.0f,
                        AiCore.GetSolidEnvironmentMask(),
                        QueryTriggerInteraction.Ignore) &&
                    sHit.normal.y >= 0.70f)
                {
                    desiredDest = sHit.point;
                }
                else
                {
                    desiredDest.y = bestFocusPos.y;
                }

                Vector3 sqMovePos = hasCrewSq ? crewSq.moveOrderPosition : AiCore.VecZero;
                Vector3 currentAnchor = (alreadyAnswering && vh.TankSupportAnchor.sqrMagnitude > 0.01f)
                    ? vh.TankSupportAnchor
                    : ((hasCrewSq && AiCore.VecSqrMag(in sqMovePos) > 0.01f)
                        ? sqMovePos
                        : aiVeh.setVehicleDestination);
                anchorDeltaMeters = AiCore.VecDist(in currentAnchor, in desiredDest);
            }

            TankSupportSteerDecision steerDecision = VehicleAndTurretPolicy.EvaluateTankSupportIntercept(
                isIndirectArty: isIndirectArty,
                isExplicitTankSupportRadio: isExplicitTankSupportRadio,
                hasValidFocusTarget: hasMissionFocus,
                focusDistFromObjective: focusDistFromObjective,
                objectiveInterceptThreshold: objectiveInterceptThreshold,
                objectiveStandoffActive: objectiveStandoffActive,
                closeSupportCommittedSameTask: closeSupportCommittedSameTask,
                higherPriorityMotionLeaseActive: higherLeaseActive,
                alreadyAnswering: alreadyAnswering,
                sameTargetAsLocked: sameTargetAsLocked,
                candidateScore: bestFocusScore,
                lockedTargetScore: lockedTargetScore,
                anchorDeltaMeters: anchorDeltaMeters,
                now: now,
                tankSupportHoldUntil: tankSupportHoldUntil);

            if (steerDecision == TankSupportSteerDecision.YieldToObjective)
            {
                if (vh != null && vh.AnsweringTankSupport)
                {
                    vh.AnsweringTankSupport = false;
                    vh.TankSupportHoldUntil = 0f;
                    vh.TankSupportTargetPtr = IntPtr.Zero;
                    vh.TankSupportAnchor = AiCore.VecZero;
                    if (!vh.ObjectiveStandoffActive)
                    {
                        if (hasCrewSq && !AiCore.HasAnyHumanPlayerInSquad(crewSq))
                        {
                            crewSq.timed_order_end = 0f;
                            Soldier cLdr = crewSq.Leader;
                            if (AiCore.IsUnityAlive(cLdr) &&
                                (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.45f)))
                            {
                                crewSq.Leader_OrderAttackCurrentTask(cLdr);
                            }
                        }
                        aiVeh.rerollDestination = true;
                    }
                }

                TryApplyArmorObjectiveStandoff(aiVeh, veh, vh, mainTurret, crewSq, myFaction, isPureFlameTank, armorStandoffEnabled, now);
                return;
            }

            if (steerDecision == TankSupportSteerDecision.KeepCurrentIntercept)
            {
                if (vh != null && vh.AnsweringTankSupport)
                {
                    if (hasCrewSq && !AiCore.HasAnyHumanPlayerInSquad(crewSq))
                        crewSq.timed_order_end = AiCore.Max(crewSq.timed_order_end, now + 12.0f);
                    if (!higherLeaseActive && focusDistFromObjective > objectiveInterceptThreshold && now >= vh.TankSupportHoldUntil)
                        vh.TankSupportHoldUntil = now + 6.0f;
                }
                return;
            }

            if (vh != null)
            {
                vh.ObjectiveStandoffActive = false;
                vh.ObjectiveStandoffHoldUntil = 0f;
                vh.ObjectiveStandoffStartedAt = 0f;
                vh.ObjectiveStandoffTaskPtr = IntPtr.Zero;
                vh.AnsweringTankSupport = true;
                vh.TankSupportHoldUntil = now + 12.0f;
                vh.TankSupportTargetPtr = focusTargetPtr;
                vh.TankSupportAnchor = desiredDest;
                VehicleMotionArbiter.TryAcquire(ref vh.MotionLease, VehicleMotionPriority.StandoffHold, now, 2.0f);
            }
            if (hasCrewSq && !AiCore.HasAnyHumanPlayerInSquad(crewSq))
            {
                if (crewSq.order == Order.follow)
                    crewSq.order = Order.defend;
                crewSq.moveOrderPosition = desiredDest;
                crewSq.moveOrderRadius = (armorStandoffEnabled && !isPureFlameTank)
                    ? (selfIsTank ? 22.0f : 20.0f)
                    : (selfIsTank ? 46.0f : 34.0f);
                crewSq.timed_order_end = AiCore.Max(crewSq.timed_order_end, now + 16.0f);
            }

            aiVeh.setVehicleDestination = desiredDest;
            aiVeh.rerollDestination = false;
            _claimedVehicleDestinations[vehPtr] = desiredDest;

            if (hasFocusSupportSq)
            {
                Soldier fLdr = focusSupportSquad.Leader;
                Transform fLdrTr = AiCore.IsUnityAlive(fLdr) ? fLdr.transform : null;
                Vector3 listenerPos = AiCore.IsUnityAlive(fLdrTr) ? AiCore.FastGetPosition(fLdrTr) : desiredDest;
                string armorLabel = AiCore.FormatVehicleSupportCallsign(veh, crewSq, listenerPos);
                AiCore.TryShowLocalPlayerRadioHint(
                    focusSupportSquad,
                    $"Radio Net: {armorLabel} moving to support your position",
                    requireLeader: false,
                    minInterval: 22.0f);
            }

            if (TryRecordCombinedArmsAssist(vehPtr, now))
            {
                AiCore.LogDebug(
                    isCounterArmorIntercept ? "CombArmsAntiArmor" : "CombArmsTank",
                    isCounterArmorIntercept
                        ? $"{myFaction} combat vehicle moving to intercept Radio-Net-reported enemy armor."
                        : $"{myFaction} combat vehicle answering friendly tank support radio request.");
            }
        }

        private static void ClearObjectiveStandoffState(AIVehicle aiVeh, AiCore.VehicleFastHandles vh, Squad crewSq)
        {
            if (vh == null || !vh.ObjectiveStandoffActive)
                return;

            vh.ObjectiveStandoffActive = false;
            vh.ObjectiveStandoffHoldUntil = 0f;
            vh.ObjectiveStandoffStartedAt = 0f;
            vh.ObjectiveStandoffTaskPtr = IntPtr.Zero;
            vh.StandoffReverseStartTime = 0f;
            VehicleMotionArbiter.Release(ref vh.MotionLease, VehicleMotionPriority.StandoffHold);
            if (crewSq != null && !AiCore.HasAnyHumanPlayerInSquad(crewSq))
            {
                crewSq.timed_order_end = 0f;
                if (crewSq.Leader != null &&
                    (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.45f)))
                {
                    try { crewSq.Leader_OrderAttackCurrentTask(crewSq.Leader); } catch { }
                }
            }
            if (aiVeh != null)
                aiVeh.rerollDestination = true;
        }

        internal static bool IsIndirectArtilleryVehicle(
            Vehicle veh,
            AiCore.VehicleFastHandles vh = null,
            Turret mainTurret = null)
        {
            if (vh != null && vh.IsIndirectArtyChecked)
                return vh.IsIndirectArtyVehicle;

            bool isArty = false;
            try
            {
                if (veh != null && veh.Pointer != IntPtr.Zero)
                {
                    bool isSpa = vh?.Wheeled != null &&
                                 !ReferenceEquals(vh.Wheeled, null) &&
                                 vh.Wheeled.aiType == VehicleWithWheels.WheeledVehicleAi.selfPropelledArtillery;
                    if (!isSpa)
                    {
                        VehicleWithWheels vww = veh.TryCast<VehicleWithWheels>();
                        if (vww != null && vww.aiType == VehicleWithWheels.WheeledVehicleAi.selfPropelledArtillery)
                            isSpa = true;
                    }
                    bool isUpIndirect = false;
                    if (!isSpa)
                    {
                        Turret mt = mainTurret ?? veh.GetMainTurret(false);
                        if (AiCore.IsUnityAlive(mt))
                            isUpIndirect = mt.IsUpIndirectFire();
                    }
                    isArty = VehicleAndTurretPolicy.IsTrueIndirectFireWeapon(isUpIndirect, isSpa);
                }
            }
            catch { }

            if (vh != null)
            {
                vh.IsIndirectArtyChecked = true;
                vh.IsIndirectArtyVehicle = isArty;
            }
            return isArty;
        }

        internal static void TryUpdateTrackedTankArmorFacing(
            AIVehicle aiVeh,
            Vehicle veh,
            AiCore.VehicleFastHandles vh,
            bool isReversing,
            IntPtr vehPathPtr,
            float now)
        {
            if (!AiCore.IsUnityAlive(aiVeh) || !AiCore.IsUnityAlive(veh) || vh == null)
                return;

            bool isTrackedTank = !ReferenceEquals(vh.Tank, null);
            bool isBroadsideWheeled = !isTrackedTank && !ReferenceEquals(vh.Wheeled, null) && HasWheeledForwardTurretDeadZone(veh, vh);
            if (!isTrackedTank && !isBroadsideWheeled)
            {
                if (vh.ArmorFacingActive)
                {
                    aiVeh.faceDirMaxYAngle = vh.SavedVanillaFaceMaxYAngle > 0 ? vh.SavedVanillaFaceMaxYAngle : 90;
                    vh.ArmorFacingActive = false;
                }
                VehicleMotionArbiter.Release(ref vh.MotionLease, VehicleMotionPriority.ArmorFacingPivot);
                return;
            }

            if (!ModCompat.IsEnabled(VisionConfig.EnableArmorObjectiveStandoff, CompatYieldFlags.CombinedArmsPrioritySupport) ||
                !AiCore.IsLocallyOwnedVehicle(veh) ||
                AiCore.IsAnyHumanPlayerDriving(veh))
            {
                return;
            }

            bool isIndirectArty = IsIndirectArtilleryVehicle(veh, vh, null);
            bool isSeekingRepair = AiCore.IsUnityAlive(vh.SeekingRepairStation);

            Turret mainTurret = null;
            try { mainTurret = veh.GetMainTurret(false); } catch { }
            AiCore.TurretFastTraits mainTraits = AiCore.IsUnityAlive(mainTurret)
                ? AiCore.GetCachedTurretTraits(mainTurret)
                : default;
            bool isCasemate = isTrackedTank && !mainTraits.CanShoot360 && mainTraits.YawBondDeg <= 45.0f;

            float scanInterval = isCasemate ? 0.12f : 0.45f;
            bool hasHeavyThreatNow = aiVeh.hasEnemyTank || vh.UnderFireIsHeavy;

            if (now >= vh.NextArmorFacingScanTime)
            {
                vh.NextArmorFacingScanTime = now + scanInterval;
                Vector3 threatPos = AiCore.VecZero;
                bool hasThreatPos = false;

                Spottable visTgt = null;
                if (AiCore.IsUnityAlive(mainTurret) && mainTurret.autoPilot != null)
                    visTgt = mainTurret.autoPilot.CurrentVisibleTarget;
                if (!AiCore.IsValidAliveSpottable(visTgt))
                    visTgt = veh.CurrentVisibleTarget;

                bool visIsAir = AiCore.IsValidAliveSpottable(visTgt) && visTgt.IsAirVehicle();
                if (visIsAir && isBroadsideWheeled)
                {
                    // Never swing the halftrack chassis while its AA mount tracks overhead aircraft.
                    hasThreatPos = false;
                }
                else if (AiCore.IsValidAliveSpottable(visTgt) && AiCore.TryGetSpottableCenter(visTgt, out Vector3 visCenter))
                {
                    threatPos = visCenter;
                    hasThreatPos = true;
                }
                else if (isCasemate && AiCore.IsUnityAlive(mainTurret) && mainTurret.autoPilot != null)
                {
                    try
                    {
                        var areaOpt = mainTurret.autoPilot.AreaToTarget();
                        if (areaOpt.HasValue)
                        {
                            threatPos = areaOpt.Value;
                            hasThreatPos = true;
                        }
                    }
                    catch { }
                }

                if (!hasThreatPos && now < vh.UnderFireUntil && AiCore.VecSqrMag(in vh.UnderFireFromPos) > 1.0f)
                {
                    threatPos = vh.UnderFireFromPos;
                    hasThreatPos = true;
                }
                else if (!hasThreatPos && vh.ObjectiveStandoffActive)
                {
                    Squad sq = aiVeh.squadInside;
                    if (!ReferenceEquals(sq, null) && sq.Pointer != IntPtr.Zero && !ReferenceEquals(sq.currentTask, null) && sq.currentTask.Pointer != IntPtr.Zero)
                    {
                        threatPos = sq.currentTask.GetTaskDestination();
                        hasThreatPos = true;
                    }
                }

                if (hasThreatPos)
                {
                    Vector3 vehPos = AiCore.GetCachedVehiclePosition(vh, AiCore.FastFrameCount);
                    Vector3 dir = AiCore.VecSub(in threatPos, in vehPos);
                    dir.y = 0f;
                    float sq = AiCore.VecSqrMag(in dir);
                    if (sq > 1.0f)
                    {
                        Vector3 unitDir = AiCore.VecScale(in dir, 1f / AiCore.Sqrt(sq));
                        if (isBroadsideWheeled)
                        {
                            Vector3 hullFwd = AiCore.GetCachedVehicleForward(vh, AiCore.FastFrameCount);
                            vh.ArmorFacingDir = Logic.ArmorFacingAndBailoutPolicy.ComputeBroadsideFlankHeading(unitDir.x, unitDir.z, hullFwd.x, hullFwd.z, out float fx, out float fz)
                                ? new Vector3(fx, 0f, fz)
                                : AiCore.VecZero;
                        }
                        else
                        {
                            vh.ArmorFacingDir = unitDir;
                            vh.LastHullThreatDir = unitDir;
                            vh.LastHullThreatBearingTime = now + Logic.ArmorFacingAndBailoutPolicy.DefaultThreatBearingHoldSeconds;
                        }
                    }
                    else
                    {
                        vh.ArmorFacingDir = AiCore.VecZero;
                    }
                }
                else if (!isBroadsideWheeled &&
                         now < vh.LastHullThreatBearingTime &&
                         AiCore.VecSqrMag(in vh.LastHullThreatDir) > 0.01f)
                {
                    // 5s bearing hold avoids side-armor oscillation between brief line-of-sight blinks
                    vh.ArmorFacingDir = vh.LastHullThreatDir;
                }
                else
                {
                    vh.ArmorFacingDir = AiCore.VecZero;
                }
            }

            bool hasThreatDir = AiCore.VecSqrMag(in vh.ArmorFacingDir) > 0.01f;
            float hullYawErrorDeg = 0f;
            if (hasThreatDir)
            {
                Vector3 hullFwd = AiCore.GetCachedVehicleForward(vh, AiCore.FastFrameCount);
                hullYawErrorDeg = AiCore.VecHorizAngle(in hullFwd, in vh.ArmorFacingDir);
            }

            bool pauseAdvanceForArmor = hasThreatDir &&
                                        !isReversing &&
                                        !aiVeh.placingInUnstuck &&
                                        !isSeekingRepair &&
                                        !VehicleMotionArbiter.IsBlockedByHigherPriority(in vh.MotionLease, VehicleMotionPriority.ArmorFacingPivot, now) &&
                                        Logic.ArmorFacingAndBailoutPolicy.ShouldPauseAdvanceToFaceArmorThreat(
                                            isTrackedTank && !isCasemate,
                                            isCasemate,
                                            hasHeavyThreatNow || isCasemate,
                                            hullYawErrorDeg,
                                            now,
                                            vh.HullAdvanceCooldownUntil);

            if (pauseAdvanceForArmor)
            {
                if (now >= vh.HullAdvanceCooldownUntil && hullYawErrorDeg > Logic.ArmorFacingAndBailoutPolicy.ExposedFlankPauseAngleDegrees)
                    vh.HullAdvanceCooldownUntil = now + Logic.ArmorFacingAndBailoutPolicy.DefaultAdvanceResumeCooldownSeconds;
            }

            bool isStoppedOrEngaging = (vehPathPtr == IntPtr.Zero || AiCore.GetPathNodesCountFast(vehPathPtr) <= 0) ||
                                       aiVeh.stopToShoot ||
                                       aiVeh.hasEnemyTank ||
                                       vh.ObjectiveStandoffActive ||
                                       pauseAdvanceForArmor;

            bool apply = isTrackedTank
                ? Logic.ArmorFacingAndBailoutPolicy.EvaluateTrackedTankHullFacing(
                    isTrackedTank: true,
                    isIndirectArty: isIndirectArty,
                    isReversing: isReversing,
                    isUnstucking: aiVeh.placingInUnstuck,
                    isSeekingRepair: isSeekingRepair,
                    isStoppedOrEngaging: isStoppedOrEngaging,
                    hasThreatDir: hasThreatDir,
                    out int desiredMaxYAngle)
                : Logic.ArmorFacingAndBailoutPolicy.EvaluateBroadsideFlankHullFacing(
                    hasForwardDeadZone: true,
                    isIndirectArty: isIndirectArty,
                    isReversing: isReversing,
                    isUnstucking: aiVeh.placingInUnstuck,
                    isSeekingRepair: isSeekingRepair,
                    isStoppedOrEngaging: isStoppedOrEngaging,
                    hasGroundThreatDir: hasThreatDir,
                    out desiredMaxYAngle);

            if (apply && isCasemate)
            {
                desiredMaxYAngle = Logic.ArmorFacingAndBailoutPolicy.EvaluateCasemateYawLimit(mainTraits.YawBondDeg);
                if (Logic.ArmorFacingAndBailoutPolicy.ShouldHoldCasemateHeadingInDeadband(hullYawErrorDeg))
                {
                    VehicleMotionArbiter.ResetPivotWatchdog(ref vh.MotionLease);
                    apply = false;
                }
            }

            if (apply)
            {
                bool needsPivot = hullYawErrorDeg > Math.Max(4.0f, desiredMaxYAngle);
                if (needsPivot)
                {
                    bool watchdogOk = VehicleMotionArbiter.BeginOrCheckPivotWatchdog(ref vh.MotionLease, now) &&
                                      VehicleMotionArbiter.TryAcquire(ref vh.MotionLease, VehicleMotionPriority.ArmorFacingPivot, now, 0.55f);
                    if (!watchdogOk)
                        apply = false;
                }
                else
                {
                    VehicleMotionArbiter.ResetPivotWatchdog(ref vh.MotionLease);
                }
            }
            else
            {
                VehicleMotionArbiter.ResetPivotWatchdog(ref vh.MotionLease);
                VehicleMotionArbiter.Release(ref vh.MotionLease, VehicleMotionPriority.ArmorFacingPivot);
            }

            if (apply)
            {
                if (!vh.ArmorFacingActive)
                {
                    vh.SavedVanillaFaceMaxYAngle = aiVeh.faceDirMaxYAngle;
                    vh.ArmorFacingActive = true;
                }
                aiVeh.faceDirWhenStopped = new Il2CppSystem.Nullable<Vector3>(vh.ArmorFacingDir);
                aiVeh.faceDirMaxYAngle = desiredMaxYAngle;
            }
            else if (vh.ArmorFacingActive)
            {
                aiVeh.faceDirMaxYAngle = vh.SavedVanillaFaceMaxYAngle > 0 ? vh.SavedVanillaFaceMaxYAngle : 90;
                vh.ArmorFacingActive = false;
            }
        }

        private static bool HasWheeledForwardTurretDeadZone(Vehicle veh, AiCore.VehicleFastHandles vh)
        {
            if (vh == null ||
                ReferenceEquals(vh.Wheeled, null) ||
                !ReferenceEquals(vh.Tank, null) ||
                vh.IsAir ||
                vh.IsParachute ||
                vh.IsStaticEmplacement)
            {
                return false;
            }

            if (vh.ForwardTurretDeadZoneChecked)
                return vh.HasForwardTurretDeadZone;

            bool hasDeadZone = false;
            Turret mainTurret = null;
            try { mainTurret = veh.GetMainTurret(false); } catch { }
            if (AiCore.IsUnityAlive(mainTurret))
            {
                Vector3 vehFwd = AiCore.GetCachedVehicleForward(vh, AiCore.FastFrameCount);
                Vector3 flatFwd = new Vector3(vehFwd.x, 0f, vehFwd.z);
                float fwdSq = AiCore.VecSqrMag(in flatFwd);
                if (fwdSq > 1e-4f)
                {
                    flatFwd = AiCore.VecScale(in flatFwd, 1f / AiCore.Sqrt(fwdSq));
                    if (!mainTurret.CanShoot360)
                    {
                        bool canShootFwd = false;
                        try { canShootFwd = mainTurret.CanShootInDirection(flatFwd, 0.85f); } catch { }
                        if (!canShootFwd)
                            hasDeadZone = true;
                    }

                    if (!hasDeadZone && mainTurret.isAA)
                    {
                        Transform tTr = mainTurret.transform;
                        if (AiCore.IsUnityAlive(tTr))
                        {
                            Vector3 tFwd = tTr.forward;
                            Vector3 flatTFwd = new Vector3(tFwd.x, 0f, tFwd.z);
                            float tFwdSq = AiCore.VecSqrMag(in flatTFwd);
                            if (tFwdSq > 1e-4f)
                            {
                                flatTFwd = AiCore.VecScale(in flatTFwd, 1f / AiCore.Sqrt(tFwdSq));
                                if (AiCore.VecDot(in flatTFwd, in flatFwd) < -0.50f)
                                    hasDeadZone = true;
                            }
                        }

                        if (!hasDeadZone)
                        {
                            try
                            {
                                Vector3 tCenter = mainTurret.CenterOfTurret();
                                Vector3 vehPos = AiCore.GetCachedVehiclePosition(vh, AiCore.FastFrameCount);
                                Vector3 offset = AiCore.VecSub(in tCenter, in vehPos);
                                offset.y = 0f;
                                if (AiCore.VecSqrMag(in offset) > 0.04f && AiCore.VecDot(in offset, in flatFwd) < -0.30f)
                                    hasDeadZone = true;
                            }
                            catch { }
                        }
                    }
                }
            }

            vh.ForwardTurretDeadZoneChecked = true;
            vh.HasForwardTurretDeadZone = hasDeadZone;
            return hasDeadZone;
        }

        private static void TryApplyArmorObjectiveStandoff(
            AIVehicle aiVeh,
            Vehicle veh,
            AiCore.VehicleFastHandles vh,
            Turret mainTurret,
            Squad crewSq,
            string myFaction,
            bool isPureFlameTank,
            bool armorStandoffEnabled,
            float now)
        {
            bool isIndirectArty = IsIndirectArtilleryVehicle(veh, vh, mainTurret);
            if (!armorStandoffEnabled ||
                (isPureFlameTank && !isIndirectArty) ||
                veh.IsTransportVehicle() ||
                (!isIndirectArty && veh.TryCast<VehicleTank>() == null && GetVehicleMaxHullArmorMm(veh) < 12.0f) ||
                crewSq == null ||
                AiCore.HasAnyHumanPlayerInSquad(crewSq))
            {
                ClearObjectiveStandoffState(aiVeh, vh, crewSq);
                if (vh != null)
                {
                    vh.ObjectiveCloseSupportTaskPtr = IntPtr.Zero;
                    vh.ObjectiveCloseSupportCommitUntil = 0f;
                }
                return;
            }

            SquadTask curTask = crewSq.currentTask;
            if (curTask == null || curTask.Pointer == IntPtr.Zero)
            {
                ClearObjectiveStandoffState(aiVeh, vh, crewSq);
                if (vh != null)
                {
                    vh.ObjectiveCloseSupportTaskPtr = IntPtr.Zero;
                    vh.ObjectiveCloseSupportCommitUntil = 0f;
                }
                return;
            }

            MissionTask curMt = curTask.TryCast<MissionTask>();
            if (curMt != null && curMt.Pointer != IntPtr.Zero && !curMt.IsTaskEnabled())
            {
                ClearObjectiveStandoffState(aiVeh, vh, crewSq);
                if (vh != null)
                {
                    vh.ObjectiveCloseSupportTaskPtr = IntPtr.Zero;
                    vh.ObjectiveCloseSupportCommitUntil = 0f;
                }
                if (!AiCore.HasAnyHumanPlayerInSquad(crewSq))
                    crewSq.timed_order_end = 0f;
                if (aiVeh != null)
                    aiVeh.rerollDestination = true;
                return;
            }

            if (vh != null &&
                vh.ObjectiveCloseSupportTaskPtr != IntPtr.Zero &&
                vh.ObjectiveCloseSupportTaskPtr != curTask.Pointer)
            {
                vh.ObjectiveCloseSupportTaskPtr = IntPtr.Zero;
                vh.ObjectiveCloseSupportCommitUntil = 0f;
            }

            if (vh != null &&
                vh.ObjectiveStandoffActive &&
                vh.ObjectiveStandoffTaskPtr != IntPtr.Zero &&
                vh.ObjectiveStandoffTaskPtr != curTask.Pointer)
            {
                ClearObjectiveStandoffState(aiVeh, vh, crewSq);
            }

            Vector3 objCenter = curTask.GetTaskDestination();
            float objRadius = Mathf.Clamp(curTask.GetTaskAreaRadius(), 14.0f, 45.0f);
            BattleData bd = null;
            try { bd = BattleManager.GetCurrentBattleData(); } catch { }

            AiCore.EvaluateSquadTaskForFaction(
                curTask,
                myFaction,
                bd,
                _garrisonAssignedObjectiveBySquad.ContainsKey(crewSq.Pointer),
                out bool isDefendingObj,
                out float objCapProg);

            bool isDespOvertime = !isIndirectArty && isDefendingObj && objCapProg >= 0.72f;
            if (!isDespOvertime && !isIndirectArty && !isDefendingObj && !ConquestEconomy.IsActive && bd != null && bd.invadersTickets > 0 && bd.IsInvaderFaction(myFaction))
            {
                float ticketRatio = Mathf.Clamp01(bd.GetRemainingInvaderTickets() / Mathf.Max(40.0f, (float)bd.invadersTickets));
                if (ticketRatio <= 0.16f)
                    isDespOvertime = true;
            }

            if (isDespOvertime)
            {
                ClearObjectiveStandoffState(aiVeh, vh, crewSq);
                return;
            }

            Vector3 vehPos = veh.transform.position;
            AiCore.EnsureWorldSnapshot();
            int friendlyNearTank = 0;
            int friendlyNearObj = 0;
            int friendlyNearObjCapPush = 0;
            bool hasApproachingFriendlyInfantry = false;
            bool hasEnemyNearCap = false;
            float friendlyTankSqLimit = 65.0f * 65.0f;
            float friendlyObjSqLimit = (objRadius + 45.0f) * (objRadius + 45.0f);
            float friendlyObjCapPushSqLimit = (objRadius + 25.0f) * (objRadius + 25.0f);
            float approachingObjSqLimit = 260.0f * 260.0f;
            float approachingVehSqLimit = 180.0f * 180.0f;
            float enemyCapSqLimit = (objRadius + 45.0f) * (objRadius + 45.0f);
            float enemyVehSqLimit = (isIndirectArty ? 135.0f : 90.0f);
            enemyVehSqLimit *= enemyVehSqLimit;
            int wCount = AiCore.WorldSoldierCount;
            var wSoldiers = AiCore.WorldSoldiers;
            for (int i = 0; i < wCount; i++)
            {
                ref AiCore.SoldierSnapshot ws = ref wSoldiers[i];
                if (ws.HasSurrendered)
                    continue;
                if (AiCore.AreSameSideFactions(myFaction, ws.Faction))
                {
                    if (!ws.IsOnVehicle)
                    {
                        float dTankSq = (ws.Pos - vehPos).sqrMagnitude;
                        float dObjSq = (ws.Pos - objCenter).sqrMagnitude;
                        if (dTankSq <= friendlyTankSqLimit)
                            friendlyNearTank++;
                        if (dObjSq <= friendlyObjSqLimit)
                            friendlyNearObj++;
                        if (dObjSq <= friendlyObjCapPushSqLimit)
                            friendlyNearObjCapPush++;
                        if (!hasApproachingFriendlyInfantry && (dObjSq <= approachingObjSqLimit || dTankSq <= approachingVehSqLimit))
                            hasApproachingFriendlyInfantry = true;
                    }
                }
                else
                {
                    if (!hasEnemyNearCap &&
                        ((ws.Pos - objCenter).sqrMagnitude <= enemyCapSqLimit ||
                         (ws.Pos - vehPos).sqrMagnitude <= enemyVehSqLimit))
                    {
                        hasEnemyNearCap = true;
                    }
                }
            }
            bool hasFriendlyInfantry = friendlyNearTank >= 3 || friendlyNearObj >= 4;

            if (!hasEnemyNearCap)
            {
                for (int c = 0; c < _knownEnemyClusters.Count; c++)
                {
                    KnownEnemyCluster cl = _knownEnemyClusters[c];
                    if (!AiCore.AreSameSideFactions(myFaction, cl.Faction) &&
                        ((cl.Position - objCenter).sqrMagnitude <= enemyCapSqLimit ||
                         (cl.Position - vehPos).sqrMagnitude <= enemyVehSqLimit))
                    {
                        hasEnemyNearCap = true;
                        break;
                    }
                }
            }

            if (aiVeh.hasEnemyTank && vh != null)
                vh.LastEngagedTargetSeenTime = now;

            if (mainTurret != null && mainTurret.autoPilot != null)
            {
                Spottable visTgt = mainTurret.autoPilot.CurrentVisibleTarget;
                if (AiCore.IsValidAliveSpottable(visTgt))
                {
                    if (vh != null)
                        vh.LastEngagedTargetSeenTime = now;
                    if (!hasEnemyNearCap &&
                        AiCore.TryGetSpottableCenter(visTgt, out Vector3 visCenter) &&
                        (Vector3.Distance(objCenter, visCenter) <= 85.0f ||
                         Vector3.Distance(vehPos, visCenter) <= (isIndirectArty ? 140.0f : 95.0f)))
                    {
                        hasEnemyNearCap = true;
                    }
                }
            }

            if (!hasEnemyNearCap &&
                vh != null &&
                VehicleAndTurretPolicy.ShouldHoldStandoffForDuckingTarget(vh.ObjectiveStandoffActive, now, vh.LastEngagedTargetSeenTime, 3.5f))
            {
                hasEnemyNearCap = true;
                vh.ObjectiveStandoffHoldUntil = Mathf.Max(vh.ObjectiveStandoffHoldUntil, vh.LastEngagedTargetSeenTime + 3.5f);
            }

            bool isAmphibious = AiCore.IsAmphibiousVehicle(veh, vh);
            int nearbyFriendlyCombatVehs = 0;
            int liveGvCount = _activeGroundVehicles.Count;
            for (int vi = 0; vi < liveGvCount; vi++)
            {
                ActiveGroundVehicleInfo gv = _activeGroundVehicles[vi];
                if (gv.VehPtr != IntPtr.Zero &&
                    AiCore.AreSameSideFactions(myFaction, gv.Faction) &&
                    (gv.Position - objCenter).sqrMagnitude <= 160.0f * 160.0f)
                {
                    nearbyFriendlyCombatVehs++;
                }
            }

            bool effectiveHold = VehicleAndTurretPolicy.ShouldHoldArmorStandoffForApproachingInfantry(
                isIndirectArty: isIndirectArty,
                isDefendingObj: isDefendingObj,
                isDespOvertime: isDespOvertime,
                hasEnemyNearCap: hasEnemyNearCap,
                hasFriendlyInfantryScreen: hasFriendlyInfantry,
                hasApproachingFriendlyInfantry: hasApproachingFriendlyInfantry);

            VehicleAndTurretPolicy.ComputeVehicleStandoffBand(
                isIndirectArty: isIndirectArty,
                hasFriendlyInfantry: hasFriendlyInfantry,
                hasEnemyNearCap: effectiveHold,
                isAmphibious: isAmphibious,
                nearbyFriendlyCombatVehs: nearbyFriendlyCombatVehs,
                objRadius: objRadius,
                missionTankStandoffOverride: AiCore.ActiveMissionOverrides.TankStandoffMeters,
                missionArtyStandoffOverride: AiCore.ActiveMissionOverrides.ArtilleryStandoffMeters,
                out bool shouldHoldStandoff,
                out float minStandoff,
                out float idealBaseStandoff,
                out float maxStandoff,
                out bool requireDirectLos);

            if (!shouldHoldStandoff)
            {
                ClearObjectiveStandoffState(aiVeh, vh, crewSq);
                return;
            }

            Vector3 curSetDest = aiVeh.setVehicleDestination;
            float curDestDistToObj = curSetDest.sqrMagnitude > 0.1f ? Vector3.Distance(curSetDest, objCenter) : 0f;
            float vehDistToObj = Vector3.Distance(vehPos, objCenter);

            bool standoffActive = vh != null && vh.ObjectiveStandoffActive;
            bool closeSupportCommittedSameTask = vh != null && vh.ObjectiveCloseSupportTaskPtr == curTask.Pointer;
            bool closeSupportCommitWindowActive = vh != null && now < vh.ObjectiveCloseSupportCommitUntil;
            bool preBlindTimeoutReached = standoffActive &&
                VehicleAndTurretPolicy.ShouldReleaseBlindArmorStandoff(
                    isIndirectArty,
                    isDefendingObj,
                    requireDirectLos,
                    anyCandidateHasClearLos: true,
                    standoffActive: true,
                    vh.ObjectiveStandoffStartedAt,
                    vh.LastEngagedTargetSeenTime,
                    now,
                    defendingObjectiveContested: isDefendingObj && (objCapProg >= 0.20f || hasEnemyNearCap));

            AttackingArmorStandoffDecision transitionDecision =
                VehicleAndTurretPolicy.EvaluateAttackingArmorStandoffTransition(
                    isIndirectArty: isIndirectArty,
                    isDefendingObj: isDefendingObj,
                    isDespOvertime: isDespOvertime,
                    hasEnemyNearCap: hasEnemyNearCap,
                    hasApproachingFriendlyInfantry: hasApproachingFriendlyInfantry,
                    friendlyInfantryNearObj: friendlyNearObjCapPush,
                    friendlyInfantryNearTank: friendlyNearTank,
                    attackerCapProgress: objCapProg,
                    vehDistToObj: vehDistToObj,
                    minStandoff: minStandoff,
                    standoffActive: standoffActive,
                    closeSupportCommittedSameTask: closeSupportCommittedSameTask,
                    closeSupportCommitWindowActive: closeSupportCommitWindowActive,
                    anyCandidateHasClearLos: true,
                    blindTimeoutReached: preBlindTimeoutReached,
                    now: now,
                    lastEngagedTargetSeenTime: vh != null ? vh.LastEngagedTargetSeenTime : 0f);

            if (transitionDecision != AttackingArmorStandoffDecision.HoldStandoff)
            {
                ClearObjectiveStandoffState(aiVeh, vh, crewSq);
                if (transitionDecision == AttackingArmorStandoffDecision.ReleaseToCloseSupport && vh != null)
                {
                    if (!isIndirectArty && !isDefendingObj)
                    {
                        vh.ObjectiveCloseSupportTaskPtr = curTask.Pointer;
                        vh.ObjectiveCloseSupportCommitUntil = now + 45.0f;
                    }
                    if (preBlindTimeoutReached)
                        vh.StandoffReverseCooldownUntil = now + 18.0f;
                }
                return;
            }

            if (vh != null &&
                VehicleAndTurretPolicy.ShouldKeepActiveStandoffAnchor(
                    vh.ObjectiveStandoffActive,
                    Vector3.Distance(vh.ObjectiveStandoffAnchor, objCenter),
                    minStandoff,
                    maxStandoff))
            {
                vh.ObjectiveStandoffHoldUntil = Mathf.Max(vh.ObjectiveStandoffHoldUntil, now + 8.0f);
                crewSq.order = Order.defend;
                crewSq.moveOrderPosition = vh.ObjectiveStandoffAnchor;
                crewSq.moveOrderRadius = isIndirectArty ? 28.0f : 20.0f;
                crewSq.timed_order_end = Mathf.Max(crewSq.timed_order_end, vh.ObjectiveStandoffHoldUntil + 4.0f);
                if ((aiVeh.setVehicleDestination - vh.ObjectiveStandoffAnchor).sqrMagnitude > 6.0f * 6.0f)
                {
                    aiVeh.setVehicleDestination = vh.ObjectiveStandoffAnchor;
                    aiVeh.rerollDestination = false;
                }
                return;
            }

            bool needStandoffPullback =
                curDestDistToObj < (minStandoff - 6.0f) ||
                vehDistToObj < (minStandoff - 10.0f);

            if (!needStandoffPullback)
            {
                if (vh != null && vh.ObjectiveStandoffActive)
                    ClearObjectiveStandoffState(aiVeh, vh, crewSq);
                return;
            }

            if (vh != null && now < vh.StandoffReverseCooldownUntil)
                return;

            Vector3 baseOut = Vector3.zero;
            if ((isIndirectArty || isDefendingObj) && AiCore.TryGetEnemySpawnDirection(myFaction, objCenter, out Vector3 toEnemySpawn))
            {
                baseOut = -toEnemySpawn;
            }
            else
            {
                baseOut = vehPos - objCenter;
            }
            baseOut.y = 0f;
            if (baseOut.sqrMagnitude < 4.0f)
                baseOut = -veh.transform.forward;
            baseOut.y = 0f;
            baseOut = baseOut.sqrMagnitude > 0.01f ? baseOut.normalized : Vector3.back;

            IntPtr vehPtr = veh.Pointer;
            int vHash = AiCore.GetDeterministicHash(vehPtr, 503);
            float preferredSign = ((vHash & 1) == 0) ? -1f : 1f;
            int ringIdx = (vHash >> 2) % 3;
            float baseStandoff = Mathf.Clamp(idealBaseStandoff + ringIdx * (isIndirectArty ? 20.0f : 10.0f), minStandoff, maxStandoff);
            float[] candidateAngles = { 0f, -24f, 24f, -48f, 48f, -72f, 72f, -96f, 96f, -122f, 122f, -148f, 148f };
            int envMask = AiCore.GetSolidEnvironmentMask();
            bool hasWater = AiCore.TryGetActiveWaterLevel(out float waterY);
            Transform rootTr = veh.transform.root;

            Vector3 bestOverwatch = Vector3.zero;
            float bestOverwatchScore = -9999f;
            bool foundOverwatch = false;
            bool anyCandidateHasClearLos = false;

            for (int a = 0; a < candidateAngles.Length; a++)
            {
                float candAngle = candidateAngles[a];
                float candRadius = Mathf.Clamp(baseStandoff + ((a >= 5) ? (isIndirectArty ? 14.0f : 6.0f) : 0f), minStandoff, maxStandoff);
                Vector3 dir = Quaternion.Euler(0f, candAngle, 0f) * baseOut;
                Vector3 cand = objCenter + dir * candRadius;
                if (Physics.Raycast(
                        new Vector3(cand.x, Mathf.Max(vehPos.y, objCenter.y) + 28.0f, cand.z),
                        Vector3.down,
                        out RaycastHit gHit,
                        68.0f,
                        envMask,
                        QueryTriggerInteraction.Ignore))
                {
                    if (gHit.normal.y < 0.72f)
                        continue;
                    cand = gHit.point;
                }
                else
                {
                    cand.y = vehPos.y;
                }

                bool isShallowWater = false;
                if (hasWater && cand.y <= waterY + 0.35f)
                {
                    if (!isAmphibious || cand.y < waterY - 1.45f)
                        continue;
                    isShallowWater = true;
                }

                bool hasClearLos = false;
                if (requireDirectLos)
                {
                    Vector3 gunEye = cand + Vector3.up * 2.15f;
                    Vector3 capAim = objCenter + Vector3.up * 1.80f;
                    Vector3 toCap = capAim - gunEye;
                    float losDist = toCap.magnitude;
                    hasClearLos = losDist <= 4.0f ||
                                  !AiCore.RaycastEnvironment(gunEye, toCap / losDist, Mathf.Min(losDist - 3.0f, 85.0f), rootTr, out _);
                    if (hasClearLos)
                        anyCandidateHasClearLos = true;
                }

                float minLiveVehicleSep = 999f;
                for (int vi = 0; vi < liveGvCount; vi++)
                {
                    ActiveGroundVehicleInfo gv = _activeGroundVehicles[vi];
                    if (gv.VehPtr == IntPtr.Zero || gv.VehPtr == vehPtr)
                        continue;
                    if (!AiCore.AreSameSideFactions(myFaction, gv.Faction))
                        continue;

                    float dPos = Vector3.Distance(gv.Position, cand);
                    if (dPos < minLiveVehicleSep)
                        minLiveVehicleSep = dPos;
                    if (gv.TargetDest.sqrMagnitude > 1.0f)
                    {
                        float dDest = Vector3.Distance(gv.TargetDest, cand);
                        if (dDest < minLiveVehicleSep)
                            minLiveVehicleSep = dDest;
                    }
                }

                float minClaimedSep = 999f;
                foreach (var kvp in _claimedVehicleDestinations)
                {
                    if (kvp.Key == vehPtr)
                        continue;
                    float dClaim = Vector3.Distance(kvp.Value, cand);
                    if (dClaim < minClaimedSep)
                        minClaimedSep = dClaim;
                }

                float score = VehicleAndTurretPolicy.ScoreMultiVehicleStandoffSlot(
                    candAngle,
                    preferredSign,
                    Vector3.Distance(vehPos, cand),
                    minLiveVehicleSep,
                    minClaimedSep,
                    hasClearLos,
                    requireDirectLos,
                    isShallowWaterFallback: isShallowWater);

                if (score > bestOverwatchScore)
                {
                    bestOverwatchScore = score;
                    bestOverwatch = cand;
                    foundOverwatch = true;
                }
            }

            if (!foundOverwatch ||
                VehicleAndTurretPolicy.ShouldReleaseBlindArmorStandoff(
                    isIndirectArty,
                    isDefendingObj,
                    requireDirectLos,
                    anyCandidateHasClearLos,
                    vh != null && vh.ObjectiveStandoffActive,
                    vh != null ? vh.ObjectiveStandoffStartedAt : 0f,
                    vh != null ? vh.LastEngagedTargetSeenTime : 0f,
                    now,
                    defendingObjectiveContested: isDefendingObj && (objCapProg >= 0.20f || hasEnemyNearCap)))
            {
                ClearObjectiveStandoffState(aiVeh, vh, crewSq);
                if (vh != null)
                {
                    vh.StandoffReverseCooldownUntil = now + 12.0f;
                    if (!isIndirectArty && !isDefendingObj)
                    {
                        vh.ObjectiveCloseSupportTaskPtr = curTask.Pointer;
                        vh.ObjectiveCloseSupportCommitUntil = now + 45.0f;
                    }
                }
                return;
            }

            bool wasStandoffActive = vh != null && vh.ObjectiveStandoffActive;
            bool anchorChanged = !wasStandoffActive || (vh.ObjectiveStandoffAnchor - bestOverwatch).sqrMagnitude > 14.0f * 14.0f;
            if (vh != null)
            {
                if (!wasStandoffActive || vh.ObjectiveStandoffStartedAt <= 0f)
                    vh.ObjectiveStandoffStartedAt = now;
                vh.ObjectiveStandoffActive = true;
                vh.ObjectiveStandoffHoldUntil = now + 8.0f;
                vh.ObjectiveStandoffTaskPtr = curTask.Pointer;
                vh.ObjectiveStandoffAnchor = bestOverwatch;
                VehicleMotionArbiter.TryAcquire(ref vh.MotionLease, VehicleMotionPriority.StandoffHold, now, 2.0f);
            }

            if (crewSq.order == Order.follow)
                crewSq.order = Order.defend;
            crewSq.moveOrderPosition = bestOverwatch;
            crewSq.moveOrderRadius = isIndirectArty ? 28.0f : 20.0f;
            crewSq.timed_order_end = Mathf.Max(crewSq.timed_order_end, now + 12.0f);

            if (anchorChanged || (aiVeh.setVehicleDestination - bestOverwatch).sqrMagnitude > 8.0f * 8.0f)
            {
                aiVeh.setVehicleDestination = bestOverwatch;
                aiVeh.rerollDestination = false;
                _claimedVehicleDestinations[vehPtr] = bestOverwatch;

                if (vh == null || now >= vh.NextStandoffCountTime)
                {
                    if (vh != null)
                        vh.NextStandoffCountTime = now + 15.0f;
                    ArmorObjectiveStandoffsCount++;
                    AiCore.LogDebug(
                        "ArmorStandoff",
                        $"{myFaction} {(isIndirectArty ? "artillery" : "armor")} holding {Vector3.Distance(bestOverwatch, objCenter):F0}m {(isIndirectArty ? "indirect fire" : "overwatch")} perimeter outside objective (InfScreen:{hasFriendlyInfantry}).",
                        4.0f);
                }
            }
        }

        // =====================================================================
        // Smart APC / Transport Dismounting Under Fire
        // =====================================================================
        private static bool IsTransportShoreUsableForDismount(Vehicle veh, Vector3 vehPos)
        {
            if (veh == null || veh.Pointer == IntPtr.Zero)
                return false;

            VehicleWithWheels wheeled = veh.TryCast<VehicleWithWheels>();
            if (wheeled != null && wheeled.floatingObject != null && wheeled.floatingObject.OnWater)
                return false;

            if (AiCore.IsVehicleInWater(veh))
                return false;

            if (AiCore.TryGetActiveWaterLevel(out float waterY))
            {
                float minGroundY = waterY - 0.35f;
                if (ResourcesManager.GetTerrainAltitude(vehPos, vehPos.y) < minGroundY)
                    return false;

                if (veh.transform != null)
                {
                    Vector3 right = veh.transform.right * 2.8f;
                    Vector3 back = -veh.transform.forward * 2.8f;
                    if (ResourcesManager.GetTerrainAltitude(vehPos + right, vehPos.y) < minGroundY &&
                        ResourcesManager.GetTerrainAltitude(vehPos - right, vehPos.y) < minGroundY &&
                        ResourcesManager.GetTerrainAltitude(vehPos + back, vehPos.y) < minGroundY)
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        internal static int ScoreTransportOccupantValue(Soldier s)
        {
            if (s == null || s.Pointer == IntPtr.Zero)
                return 0;

            bool isSl = s.IsSquadLeader();
            bool isRad = s.IsRadioman();
            bool isMed = s.hasSyringe;
            bool isAt = s.isAtUnit;
            bool isFlame = false;
            try
            {
                GenericGun held = s.GetHeldGun(0);
                if (held != null && held.Pointer != IntPtr.Zero && held.isFlamethrower)
                    isFlame = true;
            }
            catch { }

            bool isMg = s.hasMg;
            bool isSap = s.isSapper || s.hasTools;
            bool isMrk = s.isMarksMan;
            bool isAmmo = s.hasAmmoBox;
            int rank = (int)s.rank;

            return Logic.VehicleCrewSeatPolicy.EvaluateTransportDismountPriorityScore(
                isSl, isRad, isMed, isAt, isFlame, isMg, isSap, isMrk, isAmmo, rank);
        }

        internal static bool TrySwapTransportCrewSeats(Vehicle veh, Seats[] seats = null)
        {
            if (veh == null || veh.Pointer == IntPtr.Zero || veh.IsDisabled() || !veh.IsTransportVehicle())
                return false;

            if (seats == null)
                seats = veh.seats;
            if (seats == null || seats.Length < 2)
                return false;

            if (AiCore.IsAnyHumanPlayerInsideVehicle(veh))
                return false;

            Squad sqInside = veh.GetSquadInside();
            if (sqInside != null && AiCore.HasAnyHumanPlayerInSquad(sqInside))
                return false;

            if (Photon.Pun.PhotonNetwork.InRoom && !AiCore.TryConsumeBotRpcBudget(0.35f))
                return false;

            float now = Time.time;
            bool anySwappedOrClean = true;

            for (int i = 0; i < seats.Length; i++)
            {
                Seats roleSeat = seats[i];
                if (roleSeat == null || (!AiCore.IsDriverSeatIndex(veh, i) && !roleSeat.hasTurret))
                    continue;

                Soldier occupant = roleSeat.unitSet;
                if (occupant == null ||
                    !occupant.IsAlive ||
                    !AiCore.IsLocallyOwnedBot(occupant) ||
                    AiCore.IsAnyHumanPlayerSoldier(occupant))
                {
                    continue;
                }

                bool occLocked = VehicleSeatArbiter.IsSeatLockedByPlayer(occupant, veh, now);
                int occPriority = ScoreTransportOccupantValue(occupant);
                // Only swap out roles more valuable than a baseline rifleman (rank-clamped <= 20)
                if (occPriority <= 20 || occLocked)
                    continue;

                if (!occupant.CanSwicthSeat())
                {
                    anySwappedOrClean = false;
                    continue;
                }

                Seats bestPassengerSeat = null;
                int bestPassengerPriority = int.MaxValue;
                for (int pIdx = 0; pIdx < seats.Length; pIdx++)
                {
                    Seats pSeat = seats[pIdx];
                    if (pSeat == null || AiCore.IsDriverSeatIndex(veh, pIdx) || pSeat.hasTurret)
                        continue;

                    Soldier pass = pSeat.unitSet;
                    if (pass == null || !pass.IsAlive || !AiCore.IsLocallyOwnedBot(pass) || !pass.CanSwicthSeat())
                        continue;

                    bool passLocked = VehicleSeatArbiter.IsSeatLockedByPlayer(pass, veh, now);
                    bool canLeave = !pass.dontLeaveVehicle && (pass.Params == null || !pass.Params.neverLeaveVehicle);
                    int passPriority = ScoreTransportOccupantValue(pass);

                    if (Logic.VehicleCrewSeatPolicy.ShouldSwapTransportCrewSeat(occPriority, passPriority, occLocked, passLocked, canLeave) &&
                        passPriority < bestPassengerPriority)
                    {
                        bestPassengerPriority = passPriority;
                        bestPassengerSeat = pSeat;
                    }
                }

                if (bestPassengerSeat != null)
                {
                    try
                    {
                        VehicleSeatArbiter.BeginAutoSeatPromotion();
                        occupant.SwitchSeat(bestPassengerSeat);
                    }
                    catch
                    {
                        anySwappedOrClean = false;
                    }
                    finally
                    {
                        VehicleSeatArbiter.EndAutoSeatPromotion();
                    }
                }
            }

            return anySwappedOrClean;
        }

        private static void TryDismountTransportUnderThreat(Vehicle veh, AIVehicle aiVeh, bool forcedBySuppression)
        {
            if (!AiCore.IsUnityAlive(veh))
                return;

            if (!AiCore.IsLocallyOwnedVehicle(veh) ||
                !veh.IsTransportVehicle() ||
                veh.TryCast<AutoTransportVehicle>() != null ||
                veh.IsAirVehicle() ||
                AiCore.IsAnyHumanPlayerDriving(veh) ||
                AiCore.IsAnyHumanPlayerInsideVehicle(veh))
                return;

            Squad sqCheck = veh.GetSquadInside();
            if (!ReferenceEquals(sqCheck, null) &&
                sqCheck.Pointer != IntPtr.Zero &&
                (AiCore.HasAnyHumanPlayerInSquad(sqCheck) || AiCore.IsSquadOwnedOrOccupiedByRemoteHuman(sqCheck)))
                return;

            AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(veh);
            Transform vehTr = (vh != null && AiCore.IsUnityAlive(vh.Tr)) ? vh.Tr : veh.transform;
            if (!AiCore.IsUnityAlive(vehTr))
                return;

            vehTr.GetPositionAndRotation(out Vector3 vehPos, out Quaternion vehRot);
            Vector3 vehFwd = AiCore.QuaternionForward(in vehRot);
            bool hullDoomed = AiCore.IsVehicleHullDoomed(veh, vh != null ? vh.Movable : null);
            int vehDmgTaken = AiCore.GetVehicleHullDamageTaken(veh);
            bool shoreUsable = IsTransportShoreUsableForDismount(veh, vehPos);
            if (VehicleAndTurretPolicy.ShouldHoldAmphibiousDismountInWater(false, false, !shoreUsable, hullDoomed))
                return;

            float now = AiCore.FastTime;
            if (vh != null && now < vh.NextApcDismountCooldown)
                return;

            var seats = veh.seats;
            if (seats == null || seats.Length == 0)
                return;

            bool hasDismountablePassengers = false;
            bool isUnarmedTransport = true;
            string faction = null;
            for (int i = 0; i < seats.Length; i++)
            {
                Seats s = seats[i];
                if (ReferenceEquals(s, null) || s.Pointer == IntPtr.Zero)
                    continue;

                if (s.hasTurret)
                {
                    if (AiCore.IsUnityAlive(s.connectedTurret) && s.connectedTurret.WeaponsCount() > 0)
                        isUnarmedTransport = false;
                    continue;
                }

                if (AiCore.IsDriverSeatIndex(veh, i))
                    continue;

                Soldier passenger = s.unitSet;
                if (AiCore.IsUnityAlive(passenger) && passenger.IsAlive && !AiCore.IsAnyHumanPlayerSoldier(passenger))
                {
                    if (passenger.dontLeaveVehicle || (!ReferenceEquals(passenger.Params, null) && passenger.Params.Pointer != IntPtr.Zero && passenger.Params.neverLeaveVehicle))
                        continue;

                    hasDismountablePassengers = true;
                    if (string.IsNullOrEmpty(faction))
                        faction = AiCore.GetCachedFaction(passenger);
                }
            }

            if (!hasDismountablePassengers)
                return;

            float maxHullArmorMm = GetVehicleMaxHullArmorMm(veh, vh);
            bool isSoftSkinnedUnarmed = isUnarmedTransport && maxHullArmorMm < 8.0f;

            bool hasAiVeh = AiCore.IsUnityAlive(aiVeh);
            bool closeEnemyTank = false;
            float directArmorDist = 999f;
            if (hasAiVeh && aiVeh.hasEnemyTank)
            {
                Spottable visTarget = veh.CurrentVisibleTarget;
                if (!ReferenceEquals(visTarget, null) &&
                    visTarget.Pointer != IntPtr.Zero &&
                    AiCore.TryGetSpottableCenter(visTarget, out Vector3 visTankPos))
                {
                    directArmorDist = AiCore.VecDist(in visTankPos, in vehPos);
                    closeEnemyTank = directArmorDist <= 140.0f;
                }
                else if (vehDmgTaken > 0)
                {
                    closeEnemyTank = true;
                    directArmorDist = 40.0f;
                }
            }

            Squad sqInsidePre = veh.GetSquadInside();
            bool hasRadioLink = !ReferenceEquals(sqInsidePre, null) && sqInsidePre.Pointer != IntPtr.Zero && HasLiveRadioOrRelayLink(sqInsidePre);
            Vector3 fwd = vehFwd;
            fwd.y = 0f;
            float fwdSq = AiCore.VecSqrMag(in fwd);
            if (fwdSq > 0.01f)
                fwd = AiCore.VecNorm(in fwd);

            bool hasArmorAhead = false;
            float bestArmorAheadDist = 999f;
            bool hasRadioEnemyClusterAhead = false;
            float bestRadioEnemyClusterDist = 999f;
            if (!closeEnemyTank && !string.IsNullOrEmpty(faction))
            {
                RefreshCombinedArmsIntelIfNeeded();
                float maxArmorRange = hasRadioLink ? 125.0f : 60.0f;
                float maxRadioInfRange = isSoftSkinnedUnarmed ? 105.0f : 65.0f;
                float maxScanRange = Mathf.Max(maxArmorRange, hasRadioLink ? maxRadioInfRange : 0f);
                float maxScanSq = maxScanRange * maxScanRange;
                for (int c = 0; c < _knownEnemyClusters.Count; c++)
                {
                    KnownEnemyCluster cl = _knownEnemyClusters[c];
                    if (!AiCore.AreEnemyFactions(faction, cl.Faction))
                        continue;

                    Vector3 toCl = AiCore.VecSub(in cl.Position, in vehPos);
                    toCl.y = 0f;
                    float dSq = AiCore.VecSqrMag(in toCl);
                    if (dSq > maxScanSq || dSq < 1.0f)
                        continue;

                    float d = AiCore.Sqrt(dSq);
                    if (fwdSq > 0.01f && AiCore.VecDot(in fwd, in toCl) / d < 0.35f)
                        continue;

                    if (!ReferenceEquals(cl.VehicleTarget, null) && cl.VehicleTarget.Pointer != IntPtr.Zero &&
                        d <= maxArmorRange && d < bestArmorAheadDist)
                    {
                        bestArmorAheadDist = d;
                        hasArmorAhead = true;
                    }

                    if (hasRadioLink && d <= maxRadioInfRange && d < bestRadioEnemyClusterDist)
                    {
                        bestRadioEnemyClusterDist = d;
                        hasRadioEnemyClusterAhead = true;
                    }
                }
            }

            bool earlyArmorUnload = VehicleAndTurretPolicy.ShouldTransportEarlyUnloadForArmor(
                isLocalAiTransport: true,
                hasPassengers: true,
                inWaterOrAfloat: !shoreUsable,
                hasRadioOrLocalComms: hasRadioLink || bestArmorAheadDist <= 60.0f,
                hasKnownArmorAhead: hasArmorAhead,
                armorDistMeters: bestArmorAheadDist,
                directDamage: vehDmgTaken);

            bool aiSuppressed = hasAiVeh && aiVeh.SomeoneIsSuppressed();
            bool combatHit = hasAiVeh && aiVeh.hasEnemy && vehDmgTaken > 0;
            bool objectiveApproachDismount = false;
            bool objectiveInDefilade = false;
            bool nonOmniscientContactDismount = false;
            bool shouldDismount = forcedBySuppression ||
                                  closeEnemyTank ||
                                  earlyArmorUnload ||
                                  aiSuppressed ||
                                  combatHit;

            if (!shouldDismount && !string.IsNullOrEmpty(faction) &&
                !ReferenceEquals(sqInsidePre, null) && sqInsidePre.Pointer != IntPtr.Zero)
            {
                SquadTask curTask = sqInsidePre.currentTask;
                if (!ReferenceEquals(curTask, null) && curTask.Pointer != IntPtr.Zero)
                {
                    Vector3 objCenter = curTask.GetTaskDestination();
                    float objRadius = Mathf.Clamp(curTask.GetTaskAreaRadius(), 14.0f, 45.0f);
                    float distToObj = AiCore.VecDist(in vehPos, in objCenter);
                    float dismountScale = VisionConfig.TransportDismountDistanceScale != null
                        ? VehicleAndTurretPolicy.ClampTransportDismountDistanceScale(VisionConfig.TransportDismountDistanceScale.Value)
                        : 1.0f;
                    float mandatoryStandoff = VehicleAndTurretPolicy.ComputeTransportObjectiveDismountStandoff(objRadius, isSoftSkinnedUnarmed, dismountScale);
                    float outerDefiladeBand = VehicleAndTurretPolicy.ComputeTransportDefiladeOuterBand(dismountScale);
                    if (distToObj <= mandatoryStandoff + outerDefiladeBand)
                    {
                        BattleData bd = null;
                        try { bd = BattleManager.GetCurrentBattleData(); } catch { }
                        AiCore.EvaluateSquadTaskForFaction(
                            curTask,
                            faction,
                            bd,
                            _garrisonAssignedObjectiveBySquad.ContainsKey(sqInsidePre.Pointer),
                            out bool isDefendingObj,
                            out float objCapProg);

                        bool objHostileOrHot = !isDefendingObj || objCapProg > 0.05f;
                        if (!objHostileOrHot)
                        {
                            float objHotRadius = objRadius + 55.0f;
                            if (VisionPatches.TryGetDominantEnemyGunfireDirection(objCenter, faction, objHotRadius, 6.0f, out _, out _))
                            {
                                objHostileOrHot = true;
                            }
                            else if (hasRadioLink)
                            {
                                float hotSq = objHotRadius * objHotRadius;
                                for (int c = 0; c < _knownEnemyClusters.Count; c++)
                                {
                                    KnownEnemyCluster cl = _knownEnemyClusters[c];
                                    if (AiCore.AreEnemyFactions(faction, cl.Faction) &&
                                        AiCore.VecDistSq(in cl.Position, in objCenter) <= hotSq)
                                    {
                                        objHostileOrHot = true;
                                        break;
                                    }
                                }
                            }
                        }

                        if (objHostileOrHot && distToObj > mandatoryStandoff)
                        {
                            objectiveInDefilade = AiCore.LinecastEnvironment(
                                vehPos + Vector3.up * 2.0f,
                                objCenter + Vector3.up * 1.5f,
                                vehTr.root,
                                out _,
                                ignoreVehicles: true);
                        }

                        objectiveApproachDismount = VehicleAndTurretPolicy.ShouldTransportDismountForObjectiveApproach(
                            isLocalAiTransport: true,
                            hasPassengers: true,
                            inWaterOrAfloat: !shoreUsable,
                            hasObjectiveTask: true,
                            objectiveIsHostileOrHot: objHostileOrHot,
                            distToObjectiveMeters: distToObj,
                            objectiveRadiusMeters: objRadius,
                            isSoftSkinnedUnarmed: isSoftSkinnedUnarmed,
                            inDefiladeFromObjective: objectiveInDefilade,
                            distanceScale: dismountScale);
                        if (objectiveApproachDismount)
                            shouldDismount = true;
                    }
                }
            }

            if (!shouldDismount && !string.IsNullOrEmpty(faction))
            {
                bool hasDirectVisualEnemy = false;
                float directVisualEnemyDist = 999f;
                if (hasAiVeh && aiVeh.hasEnemy)
                {
                    hasDirectVisualEnemy = true;
                    Spottable visEnemy = veh.CurrentVisibleTarget;
                    if (!ReferenceEquals(visEnemy, null) &&
                        visEnemy.Pointer != IntPtr.Zero &&
                        AiCore.TryGetSpottableCenter(visEnemy, out Vector3 visEnemyPos))
                    {
                        directVisualEnemyDist = AiCore.VecDist(in visEnemyPos, in vehPos);
                    }
                    else
                    {
                        directVisualEnemyDist = 90.0f;
                    }
                }

                bool hasAudibleGunfire = false;
                float audibleGunfireDist = -1f;
                if (VisionPatches.TryGetDominantEnemyGunfireDirection(
                        vehPos,
                        faction,
                        isSoftSkinnedUnarmed ? 105.0f : 70.0f,
                        4.5f,
                        out Vector3 gfDir,
                        out float gfDist))
                {
                    float allAroundCap = isSoftSkinnedUnarmed ? 65.0f : 45.0f;
                    if (gfDist <= allAroundCap || fwdSq <= 0.01f || AiCore.VecDot(in fwd, in gfDir) >= -0.20f)
                    {
                        hasAudibleGunfire = true;
                        audibleGunfireDist = gfDist;
                    }
                }

                bool hasCloseLosEnemy = false;
                float closeLosEnemyDist = 999f;
                if (!VehicleAndTurretPolicy.ShouldTransportDismountForNonOmniscientContact(
                        isLocalAiTransport: true,
                        hasPassengers: true,
                        inWaterOrAfloat: !shoreUsable,
                        isSoftSkinnedUnarmed: isSoftSkinnedUnarmed,
                        hasDirectVisualEnemy: hasDirectVisualEnemy,
                        directVisualEnemyDistMeters: directVisualEnemyDist,
                        hasAudibleEnemyGunfire: hasAudibleGunfire,
                        audibleEnemyGunfireDistMeters: audibleGunfireDist,
                        hasRadioEnemyClusterAhead: hasRadioEnemyClusterAhead,
                        radioEnemyClusterDistMeters: bestRadioEnemyClusterDist,
                        hasCloseLosEnemyInfantry: false,
                        closeLosEnemyInfantryDistMeters: 999f))
                {
                    const float closeAmbushSq = 45.0f * 45.0f;
                    AiCore.EnsureWorldSnapshot();
                    int solCount = AiCore.WorldSoldierCount;
                    var soldiers = AiCore.WorldSoldiers;
                    int losChecks = 0;
                    Vector3 vehEye = vehPos + Vector3.up * 1.85f;
                    for (int i = 0; i < solCount && losChecks < 4; i++)
                    {
                        ref AiCore.SoldierSnapshot sSnap = ref soldiers[i];
                        if (sSnap.HasSurrendered ||
                            sSnap.IsInjured ||
                            string.IsNullOrEmpty(sSnap.Faction) ||
                            AiCore.AreSameSideFactions(sSnap.Faction, faction) ||
                            Mathf.Abs(sSnap.Pos.y - vehPos.y) > 14.0f)
                        {
                            continue;
                        }

                        float dSq = AiCore.VecDistSq(in sSnap.Pos, in vehPos);
                        if (dSq > closeAmbushSq)
                            continue;

                        losChecks++;
                        if (!AiCore.LinecastEnvironment(vehEye, sSnap.Pos + Vector3.up * 1.25f, vehTr.root, out _, ignoreVehicles: true))
                        {
                            float d = AiCore.Sqrt(dSq);
                            if (d < closeLosEnemyDist)
                            {
                                closeLosEnemyDist = d;
                                hasCloseLosEnemy = true;
                            }
                        }
                    }
                }

                nonOmniscientContactDismount = VehicleAndTurretPolicy.ShouldTransportDismountForNonOmniscientContact(
                    isLocalAiTransport: true,
                    hasPassengers: true,
                    inWaterOrAfloat: !shoreUsable,
                    isSoftSkinnedUnarmed: isSoftSkinnedUnarmed,
                    hasDirectVisualEnemy: hasDirectVisualEnemy,
                    directVisualEnemyDistMeters: directVisualEnemyDist,
                    hasAudibleEnemyGunfire: hasAudibleGunfire,
                    audibleEnemyGunfireDistMeters: audibleGunfireDist,
                    hasRadioEnemyClusterAhead: hasRadioEnemyClusterAhead,
                    radioEnemyClusterDistMeters: bestRadioEnemyClusterDist,
                    hasCloseLosEnemyInfantry: hasCloseLosEnemy,
                    closeLosEnemyInfantryDistMeters: closeLosEnemyDist);
                if (nonOmniscientContactDismount)
                    shouldDismount = true;
            }

            if (shouldDismount)
            {
                if (vh != null)
                    vh.NextApcDismountCooldown = now + 8.0f;
                VehicleWithWheels wheeled = veh.TryCast<VehicleWithWheels>();
                if (AiCore.IsUnityAlive(wheeled))
                {
                    wheeled.Brake();
                }
                if (hasAiVeh && aiVeh.resumeDriveTime < now + 3.0f)
                {
                    aiVeh.resumeDriveTime = now + 3.0f;
                }

                if (isUnarmedTransport)
                {
                    TrySwapTransportCrewSeats(veh, seats);
                    veh.EjectAll(false, true);
                }
                else
                {
                    TrySwapTransportCrewSeats(veh, seats);
                    veh.DropInfantry(false);
                }

                if (VehicleAndTurretPolicy.ShouldIssueSquadOrderLeaveVehicleAfterDismount(isUnarmedTransport, hullDoomed))
                {
                    Squad sqInside = veh.GetSquadInside();
                    if (!ReferenceEquals(sqInside, null) && sqInside.Pointer != IntPtr.Zero && !AiCore.HasAnyHumanPlayerInSquad(sqInside))
                    {
                        sqInside.OrderLeaveVehicle(veh, false);
                    }
                }

                SmartApcDismountsCount++;
                if (VisionConfig.DebugLogging.Value)
                {
                    AiCore.LogDebug(
                        "ApcDismount",
                        $"Transport '{veh.name}' dismounted infantry (softSkin={isSoftSkinnedUnarmed}, dmg={vehDmgTaken}, forced={forcedBySuppression}, tank={closeEnemyTank}, early={earlyArmorUnload}, suppr={aiSuppressed}, hit={combatHit}, objApproach={objectiveApproachDismount}, defilade={objectiveInDefilade}, contact={nonOmniscientContactDismount}).");
                }
            }
        }

        // =====================================================================
        // Tank Rock / Rubble Belly High-Center Crawl Assist (VehicleTank.FixedUpdate)
        // =====================================================================
        private static void ApplyTankRockUnstickAssist(VehicleTank tank, AiCore.VehicleFastHandles vh)
        {
            if (vh == null)
                return;

            // Evaluate raycasts & damage/input state at most once per rendered frame per tank;
            // replay only cached AddForce on subsequent FixedUpdate physics substeps.
            int curFrame = AiCore.FastFrameCount;
            if (vh.UnstickLastFrame == curFrame)
            {
                if (vh.UnstickApplyForce)
                {
                    Rigidbody cachedRb = AiCore.GetCachedVehicleRb(vh);
                    if (AiCore.IsUnityAlive(cachedRb) && !cachedRb.isKinematic)
                        cachedRb.AddForce(vh.UnstickForceVec, ForceMode.Acceleration);
                }
                return;
            }

            vh.UnstickLastFrame = curFrame;

            if (!AiCore.IsVehicleOwnedFast(tank) ||
                !tank.engineStarted ||
                AiCore.IsVehicleDisabledFast(tank) ||
                !AiCore.IsUnityAlive(vh.Tr))
            {
                vh.UnstickApplyForce = false;
                return;
            }

            float throttleY = tank.GetMovingDir().y;
            if (AiCore.Abs(throttleY) <= 0.25f ||
                tank.GetPercentageDamageFor(VehicleInternalPart.tracks) <= 0.05f ||
                tank.GetPercentageDamageFor(VehicleInternalPart.engine) <= 0.05f)
            {
                vh.HighCenteredDuration = 0f;
                vh.UnstickApplyForce = false;
                return;
            }

            Rigidbody rb = AiCore.GetCachedVehicleRb(vh);
            if (!AiCore.IsUnityAlive(rb) || rb.isKinematic)
            {
                vh.UnstickApplyForce = false;
                return;
            }

            float speedSq = AiCore.VecSqrMag(rb.velocity);
            if (speedSq > 2.25f * 2.25f)
            {
                vh.HighCenteredDuration = 0f;
                vh.UnstickApplyForce = false;
                return;
            }

            if (speedSq < 0.85f * 0.85f)
            {
                vh.HighCenteredDuration += AiCore.Min(AiCore.FastDeltaTime, 0.10f);
            }
            else if (vh.HighCenteredDuration < 1.40f)
            {
                vh.UnstickApplyForce = false;
                return;
            }

            if (vh.HighCenteredDuration < 1.40f)
            {
                vh.UnstickApplyForce = false;
                return;
            }

            Vector3 tankPos = AiCore.FastGetPosition(vh.Tr);
            Vector3 rawFwd = AiCore.FastGetForward(vh.Tr);
            Vector3 driveDir = throttleY >= 0f ? AiCore.Vec3(rawFwd.x, 0f, rawFwd.z) : AiCore.Vec3(-rawFwd.x, 0f, -rawFwd.z);
            if (AiCore.VecSqrMag(driveDir) < 0.001f)
            {
                vh.UnstickApplyForce = false;
                return;
            }
            driveDir = AiCore.VecNorm(driveDir);

            Vector3 probeOrigin = AiCore.VecAddScaled(tankPos, AiCore.VecUp, 1.55f);
            bool forwardBlocked = AiCore.IsDirectionBlockedByEnvironment(probeOrigin, driveDir, 4.2f, vh.RootTr);
            Vector3 revDir = AiCore.Vec3(-driveDir.x, 0f, -driveDir.z);
            bool reverseBlocked = !forwardBlocked || throttleY <= 0f || vh.HighCenteredDuration < 3.0f
                ? true
                : AiCore.IsDirectionBlockedByEnvironment(probeOrigin, revDir, 4.5f, vh.RootTr);

            TankUnstickAction unstickAction = VehicleAndTurretPolicy.EvaluateTankUnstickDirection(
                forwardBlocked,
                reverseBlocked,
                vh.HighCenteredDuration,
                throttleY > 0f);

            float now = AiCore.FastTime;
            if (unstickAction == TankUnstickAction.None)
            {
                vh.UnstickApplyForce = false;
                return;
            }

            Vector3 forceVec;
            if (unstickAction == TankUnstickAction.ReverseNudgeAndRepath)
            {
                if (now < vh.ReverseUnstickUntil)
                {
                    forceVec = AiCore.Vec3(revDir.x * 4.2f, revDir.y * 4.2f + 0.65f, revDir.z * 4.2f);
                }
                else if (now >= vh.NextUnstickRepathTime)
                {
                    vh.ReverseUnstickUntil = now + 0.85f;
                    vh.NextUnstickRepathTime = now + 8.0f;
                    forceVec = AiCore.Vec3(revDir.x * 4.2f, revDir.y * 4.2f + 0.65f, revDir.z * 4.2f);
                    if (AiCore.IsUnityAlive(vh.AiVeh))
                    {
                        try { vh.AiVeh.UpdatePath(); } catch { }
                    }
                }
                else
                {
                    vh.UnstickApplyForce = false;
                    return;
                }
            }
            else
            {
                forceVec = AiCore.Vec3(driveDir.x * 5.8f, driveDir.y * 5.8f + 1.35f, driveDir.z * 5.8f);
            }

            vh.UnstickApplyForce = true;
            vh.UnstickForceVec = forceVec;
            rb.AddForce(forceVec, ForceMode.Acceleration);

            if (now >= vh.NextUnstickCountTime)
            {
                vh.NextUnstickCountTime = now + 5.0f;
                TankRockUnsticksCount++;
                if (VisionConfig.DebugLogging.Value)
                {
                    AiCore.LogDebug("TankUnstick", unstickAction == TankUnstickAction.ReverseNudgeAndRepath
                        ? $"Applied reverse unstick & repath assist to '{tank.name}'."
                        : $"Applied sprocket/track rock-crawl assist to '{tank.name}'.");
                }
            }
        }

        [HarmonyPatch(typeof(VehicleTank), nameof(VehicleTank.FixedUpdate))]
        [NativeDetourTarget(typeof(VehicleTank), nameof(VehicleTank.FixedUpdate))]
        [CompatDomain(CompatYieldFlags.VehicleRoadAndClearPathing)]
        public static class VehicleTank_FixedUpdate_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate void NativeFixedUpdateDelegate(IntPtr selfPtr, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeFixedUpdateDelegate _nativeDetourDelegate;
            private static NativeFixedUpdateDelegate _origFixedUpdate;

            internal static bool InstallNativeDetour()
            {
                return NativeDetourHelper.TryInstall<VehicleTank, NativeFixedUpdateDelegate>(
                    "NativeMethodInfoPtr_FixedUpdate_Protected_Void_0",
                    "FixedUpdate",
                    "System.Void",
                    NativeFixedUpdateDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origFixedUpdate);
            }

            private static void NativeFixedUpdateDetour(IntPtr selfPtr, IntPtr methodInfo)
            {
                long profStart = HitchProfiler.Begin();
                try
                {
                    _origFixedUpdate?.Invoke(selfPtr, methodInfo);
                    if (!VisionConfig.EnableMod.Value ||
                        !VisionConfig.EnableTankRockUnstickAssist.Value ||
                        ModCompat.IsYielded(CompatYieldFlags.VehicleRoadAndClearPathing) ||
                        selfPtr == IntPtr.Zero ||
                        !AiCore.IsUnityNativePtrAlive(selfPtr))
                    {
                        return;
                    }

                    if (!AiCore.TryGetVehicleHandles(selfPtr, out AiCore.VehicleFastHandles vh) || ReferenceEquals(vh.Tank, null))
                    {
                        VehicleTank resolved = Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<VehicleTank>(selfPtr);
                        vh = AiCore.GetOrCreateVehicleHandles(resolved);
                    }
                    if (vh != null && !ReferenceEquals(vh.Tank, null))
                        ApplyTankRockUnstickAssist(vh.Tank, vh);
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("TankFixedUpd", ex);
                }
                finally
                {
                    HitchProfiler.End(HitchBucket.VehFixedUpdate, profStart);
                }
            }

            public static void Prefix(out long __state)
            {
                __state = HitchProfiler.Begin();
            }

            public static void Postfix(VehicleTank __instance, long __state)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        !VisionConfig.EnableTankRockUnstickAssist.Value ||
                        ModCompat.IsYielded(CompatYieldFlags.VehicleRoadAndClearPathing) ||
                        !AiCore.IsUnityAlive(__instance))
                    {
                        return;
                    }

                    AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(__instance);
                    ApplyTankRockUnstickAssist(__instance, vh);
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("TankFixedUpd", ex);
                }
                finally
                {
                    HitchProfiler.End(HitchBucket.VehFixedUpdate, __state);
                }
            }
        }

        // =====================================================================
        // Urgent Straightaway AI Vehicle Cruise Speed (Preserves Corner Braking)
        // =====================================================================
        [HarmonyPatch(typeof(AIVehicle), nameof(AIVehicle.MoveTowardCurrentNodeWheeledVehicle))]
        [NativeDetourTarget(typeof(AIVehicle), nameof(AIVehicle.MoveTowardCurrentNodeWheeledVehicle))]
        [CompatDomain(CompatYieldFlags.UrgentVehicleCruiseSpeed)]
        public static class AIVehicle_MoveTowardCurrentNodeWheeledVehicle_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate void NativeMoveWheeledDelegate(IntPtr selfPtr, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeMoveWheeledDelegate _nativeDetourDelegate;
            private static NativeMoveWheeledDelegate _origMoveWheeled;

            internal static bool InstallNativeDetour()
            {
                return NativeDetourHelper.TryInstall<AIVehicle, NativeMoveWheeledDelegate>(
                    "NativeMethodInfoPtr_MoveTowardCurrentNodeWheeledVehicle_Private_Void_0",
                    "MoveTowardCurrentNodeWheeledVehicle",
                    "System.Void",
                    NativeMoveWheeledDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origMoveWheeled);
            }

            private static void NativeMoveWheeledDetour(IntPtr selfPtr, IntPtr methodInfo)
            {
                _origMoveWheeled?.Invoke(selfPtr, methodInfo);
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        !ModCompat.IsEnabled(VisionConfig.EnableUrgentVehicleCruiseSpeed, CompatYieldFlags.UrgentVehicleCruiseSpeed) ||
                        selfPtr == IntPtr.Zero)
                    {
                        return;
                    }

                    AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandlesByAiVehiclePtr(selfPtr);
                    if (vh != null && !ReferenceEquals(vh.AiVeh, null))
                        ApplyUrgentStraightawayCruiseBoost(vh.AiVeh, isTank: false, vh: vh);
                }
                catch { }
            }

            public static void Postfix(AIVehicle __instance)
            {
                try
                {
                    ApplyUrgentStraightawayCruiseBoost(__instance, isTank: false);
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(AIVehicle), nameof(AIVehicle.MoveTowardCurrentNodeTank))]
        [NativeDetourTarget(typeof(AIVehicle), nameof(AIVehicle.MoveTowardCurrentNodeTank))]
        public static class AIVehicle_MoveTowardCurrentNodeTank_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate void NativeMoveTankDelegate(IntPtr selfPtr, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeMoveTankDelegate _nativeDetourDelegate;
            private static NativeMoveTankDelegate _origMoveTank;

            internal static bool InstallNativeDetour()
            {
                return NativeDetourHelper.TryInstall<AIVehicle, NativeMoveTankDelegate>(
                    "NativeMethodInfoPtr_MoveTowardCurrentNodeTank_Private_Void_0",
                    "MoveTowardCurrentNodeTank",
                    "System.Void",
                    NativeMoveTankDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origMoveTank);
            }

            private static void NativeMoveTankDetour(IntPtr selfPtr, IntPtr methodInfo)
            {
                _origMoveTank?.Invoke(selfPtr, methodInfo);
                try
                {
                    if (!VisionConfig.EnableMod.Value || selfPtr == IntPtr.Zero)
                        return;

                    AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandlesByAiVehiclePtr(selfPtr);
                    if (vh != null && !ReferenceEquals(vh.AiVeh, null))
                        ApplyTankMobilityAndEscortPacing(vh.AiVeh, vh);
                }
                catch { }
            }

            public static void Postfix(AIVehicle __instance)
            {
                try
                {
                    ApplyTankMobilityAndEscortPacing(__instance, null);
                }
                catch { }
            }
        }

        private static EscortDoctrineKind ToEscortDoctrineKind(NationSpecialKind doctrine)
        {
            if (doctrine == NationSpecialKind.GermanyBlitzkrieg)
                return EscortDoctrineKind.GermanyBlitzkrieg;
            if (doctrine == NationSpecialKind.UssrRelentlessSmg)
                return EscortDoctrineKind.UssrRelentlessSmg;
            if (doctrine == NationSpecialKind.JapanLastStandBanzai)
                return EscortDoctrineKind.JapanLastStandBanzai;
            return EscortDoctrineKind.Standard;
        }

        private static void TryCheckAndAbortStalledStandoffReverse(AIVehicle ai, AiCore.VehicleFastHandles vh)
        {
            if (vh == null ||
                !AiCore.IsUnityAlive(ai) ||
                !AiCore.IsUnityAlive(vh.Ref) ||
                !AiCore.IsUnityAlive(vh.Tr) ||
                vh.IsAir ||
                AiCore.IsAnyHumanPlayerDriving(vh.Ref) ||
                !AiCore.IsLocallyOwnedVehicle(vh.Ref))
            {
                return;
            }

            float now = AiCore.FastTime;
            if (ai.going_in_retro &&
                !ai.placingInUnstuck &&
                (vh.ObjectiveStandoffActive || now < vh.ObjectiveStandoffHoldUntil))
            {
                Vector3 curPos = AiCore.FastGetPosition(vh.Tr);
                if (vh.StandoffReverseStartTime <= 0f)
                {
                    vh.StandoffReverseStartTime = now;
                    vh.StandoffReverseStartPos = curPos;
                }
                else
                {
                    float moved = AiCore.Sqrt(AiCore.VecDistSq(in curPos, in vh.StandoffReverseStartPos));
                    if (VehicleAndTurretPolicy.ShouldAbortStalledStandoffReverse(
                            true,
                            false,
                            now,
                            vh.StandoffReverseStartTime,
                            moved,
                            0.6f,
                            2.5f))
                    {
                        ai.going_in_retro = false;
                        ai.setVehicleDestination = curPos;
                        ai.rerollDestination = true;
                        VehicleMotionArbiter.Release(ref vh.MotionLease, VehicleMotionPriority.StandoffHold);
                        vh.ObjectiveStandoffActive = false;
                        vh.ObjectiveStandoffHoldUntil = 0f;
                        vh.ObjectiveStandoffStartedAt = 0f;
                        vh.ObjectiveStandoffTaskPtr = IntPtr.Zero;
                        vh.StandoffReverseStartTime = 0f;
                        vh.StandoffReverseCooldownUntil = now + 6.0f;
                    }
                }
            }
            else if (vh.StandoffReverseStartTime > 0f)
            {
                vh.StandoffReverseStartTime = 0f;
            }
        }

        private static void ApplyTankMobilityAndEscortPacing(AIVehicle ai, AiCore.VehicleFastHandles vh)
        {
            if (!VisionConfig.EnableMod.Value || !AiCore.IsUnityAlive(ai))
                return;

            if (vh == null)
                vh = AiCore.GetCachedVehicleHandlesForAiVehicle(ai);

            TryCheckAndAbortStalledStandoffReverse(ai, vh);

            if (TryApplyInfantryEscortTankPacing(ai, vh))
                return;

            ApplyUrgentStraightawayCruiseBoost(ai, isTank: true, vh: vh);
        }

        private static bool TryApplyInfantryEscortTankPacing(AIVehicle ai, AiCore.VehicleFastHandles vh)
        {
            if (!ModCompat.IsEnabled(VisionConfig.EnableCombinedArmsPrioritySupport, CompatYieldFlags.CombinedArmsPrioritySupport))
                return false;

            if (ai.going_in_retro || ai.lastDriveThrottle < 0f || ai.placingInUnstuck)
                return false;

            Vehicle veh = vh != null ? vh.Ref : null;
            if (!AiCore.IsUnityAlive(veh) || vh == null || vh.Ptr == IntPtr.Zero || !AiCore.IsUnityAlive(vh.Tr) ||
                !vh.IsTank || vh.IsAir || veh.IsDisabled() || veh.IsTransportVehicle() ||
                vh.SeekingRepairStation != null || AiCore.IsAnyHumanPlayerDriving(veh) ||
                !AiCore.IsLocallyOwnedVehicle(veh))
            {
                return false;
            }

            VehicleWithWheels wheeled = vh.Wheeled;
            if (!AiCore.IsUnityAlive(wheeled))
                return false;

            string myFac = !string.IsNullOrEmpty(vh.LastKnownFaction) ? vh.LastKnownFaction : GetVehicleCrewFaction(veh);
            if (string.IsNullOrEmpty(myFac))
                return false;
            vh.LastKnownFaction = myFac;

            NationSpecialKind doctrine = GetFactionCommandProfile(myFac).NationSpecial;
            if (doctrine == NationSpecialKind.JapanLastStandBanzai)
                return false;

            float now = AiCore.FastTime;
            if (now >= vh.NextInfantryEscortScanTime)
            {
                vh.NextInfantryEscortScanTime = now + 0.65f;
                AiCore.EnsureWorldSnapshot();
                Vector3 vPos = AiCore.FastGetPosition(vh.Tr);
                Vector3 vFwd = AiCore.FastGetForward(vh.Tr);
                Vector3 vRight = AiCore.FastGetRight(vh.Tr);
                float fLenSq = vFwd.x * vFwd.x + vFwd.z * vFwd.z;
                if (fLenSq < 0.001f)
                    return false;
                float invF = 1f / Mathf.Sqrt(fLenSq);
                float fx = vFwd.x * invF;
                float fz = vFwd.z * invF;
                float rx = vRight.x * invF;
                float rz = vRight.z * invF;

                int closeCount = 0;
                int midCount = 0;
                int totalSol = AiCore.WorldSoldierCount;
                var soldiers = AiCore.WorldSoldiers;
                for (int i = 0; i < totalSol; i++)
                {
                    ref AiCore.SoldierSnapshot ws = ref soldiers[i];
                    if (ws.IsOnVehicle || ws.HasSurrendered || string.IsNullOrEmpty(ws.Faction) ||
                        !AiCore.AreSameSideFactions(ws.Faction, myFac))
                    {
                        continue;
                    }

                    float dx = ws.Pos.x - vPos.x;
                    float dz = ws.Pos.z - vPos.z;
                    float dSq = dx * dx + dz * dz;
                    if (dSq < 4.84f || dSq > 1600.0f)
                        continue;

                    float fwdCoord = dx * fx + dz * fz;
                    float latCoord = Mathf.Abs(dx * rx + dz * rz);
                    if (dSq <= 210.25f && fwdCoord <= 2.5f && fwdCoord >= -14.0f && latCoord <= 7.0f)
                    {
                        closeCount++;
                    }
                    else if (fwdCoord <= 10.0f && fwdCoord >= -38.0f && latCoord <= 24.0f)
                    {
                        midCount++;
                    }

                    if (closeCount >= 4 && midCount >= 4)
                        break;
                }

                vh.CachedTrailingEscortCount = closeCount;
                vh.CachedMidEscortCount = midCount;
            }

            bool approachingUnheldObj = false;
            Squad crewSq = ai.squadInside;
            if (!ReferenceEquals(crewSq, null) && crewSq.Pointer != IntPtr.Zero)
            {
                SquadTask curTask = crewSq.currentTask;
                if (!ReferenceEquals(curTask, null) && curTask.Pointer != IntPtr.Zero)
                {
                    Vector3 objPos = curTask.GetTaskDestination();
                    Vector3 vPosNow = AiCore.FastGetPosition(vh.Tr);
                    if (AiCore.VecDistSq(in vPosNow, in objPos) <= 220.0f * 220.0f)
                    {
                        BattleData bd = null;
                        try { bd = BattleManager.GetCurrentBattleData(); } catch { }
                        AiCore.EvaluateSquadTaskForFaction(curTask, myFac, bd, false, out bool isDefObj, out _);
                        approachingUnheldObj = !isDefObj;
                    }
                }
            }

            float escortCapKmh = VehicleAndTurretPolicy.ComputeCombinedArmsCatchupTankSpeedCapKmh(
                vh.CachedTrailingEscortCount,
                vh.CachedMidEscortCount,
                ai.hasEnemy,
                approachingUnheldObj,
                ToEscortDoctrineKind(doctrine));
            if (escortCapKmh <= 0f)
                return false;

            ai.GetDriveData(out _, out _, out float kmhSpeed, out int movingDir);
            if (movingDir < 0)
                return false;

            float steerX = veh.movingDir.x;
            if (kmhSpeed > escortCapKmh)
            {
                wheeled.lastHoldBrakeFrame = -10;
                wheeled.lastBrakeRequestFrame = -10;
                ai.lastDriveThrottle = 0f;
                veh.Move(new Vector2(steerX, 0f));
            }
            else if (kmhSpeed > escortCapKmh - 1.5f)
            {
                wheeled.lastHoldBrakeFrame = -10;
                wheeled.lastBrakeRequestFrame = -10;
                ai.lastDriveThrottle = 0.28f;
                veh.Move(new Vector2(steerX, 0.28f));
            }

            return true;
        }

        private static void ApplyUrgentStraightawayCruiseBoost(AIVehicle ai, bool isTank, AiCore.VehicleFastHandles vh = null)
        {
            if (!VisionConfig.EnableMod.Value || !ModCompat.IsEnabled(VisionConfig.EnableUrgentVehicleCruiseSpeed, CompatYieldFlags.UrgentVehicleCruiseSpeed))
                return;

            if (!AiCore.IsUnityAlive(ai) || ai.going_in_retro || ai.lastDriveThrottle < 0f || ai.placingInUnstuck)
                return;

            if (vh == null)
                vh = AiCore.GetCachedVehicleHandlesForAiVehicle(ai);
            Vehicle veh = vh != null ? vh.Ref : null;
            if (!AiCore.IsUnityAlive(veh) || vh.Ptr == IntPtr.Zero || !AiCore.IsUnityAlive(vh.Tr) ||
                veh.IsDisabled() || vh.IsAir || AiCore.IsAnyHumanPlayerDriving(veh) ||
                !AiCore.IsLocallyOwnedVehicle(veh))
            {
                return;
            }

            VehicleWithWheels wheeled = vh.Wheeled;
            if (!AiCore.IsUnityAlive(wheeled))
                return;

            if (!vh.FloatingChecked)
            {
                vh.FloatingChecked = true;
                vh.CachedFloating = wheeled.floatingObject;
            }
            if (AiCore.IsUnityAlive(vh.CachedFloating) && vh.CachedFloating.OnWater)
                return;

            IntPtr pathPtr = AiCore.GetRawAiVehiclePathPtr(ai);
            if (pathPtr == IntPtr.Zero)
                return;

            int nodesCount = AiCore.GetPathNodesCountFast(pathPtr);
            if (nodesCount <= 0)
                return;

            if (nodesCount == 1 && ai.distFronCurrentNode < 18.0f)
                return;

            ai.GetDriveData(out float dirAngle, out _, out float kmhSpeed, out int movingDir);
            if (movingDir < 0 || dirAngle > 24.0f)
                return;

            if (kmhSpeed < 12.5f && ai.lastDriveThrottle >= 0.95f)
                return;

            float vehMaxKmh = wheeled.maxKmhSpeed;
            if (vehMaxKmh <= 5.0f)
                vehMaxKmh = isTank ? 32.0f : 48.0f;

            float straightCap;
            if (isTank)
            {
                straightCap = AiCore.Clamp(vehMaxKmh * 0.78f, 22.0f, 34.0f);
                if (ai.hasEnemy)
                    straightCap = AiCore.Min(straightCap, 25.0f);
            }
            else
            {
                bool isTransport = veh.IsTransportVehicle();
                straightCap = isTransport
                    ? AiCore.Clamp(vehMaxKmh * 0.74f, 28.0f, 46.0f)
                    : AiCore.Clamp(vehMaxKmh * 0.70f, 26.0f, 40.0f);
                if (!isTransport && ai.hasEnemy)
                    straightCap = AiCore.Min(straightCap, 30.0f);
            }

            Vector3 vPos = AiCore.FastGetPosition(vh.Tr);
            if (!AiCore.TryGetPathNodePointFast(pathPtr, 0, out Vector3 n0))
                return;
            Vector3 seg0 = AiCore.Vec3(n0.x - vPos.x, 0f, n0.z - vPos.z);
            float dist0 = AiCore.VecMag(seg0);
            float cornerCap = straightCap;

            if (nodesCount >= 2 && dist0 > 0.25f && AiCore.TryGetPathNodePointFast(pathPtr, 1, out Vector3 n1))
            {
                Vector3 seg1 = AiCore.Vec3(n1.x - n0.x, 0f, n1.z - n0.z);
                if (AiCore.VecSqrMag(seg1) > 0.25f)
                {
                    float turn1 = AiCore.VecAngle(in seg0, in seg1);
                    if (turn1 > 20.0f && dist0 < 28.0f)
                    {
                        float prox1 = AiCore.Clamp01(dist0 / 28.0f);
                        float turn1Max = turn1 >= 45.0f
                            ? 14.0f
                            : AiCore.Lerp(28.0f, 15.0f, (turn1 - 20.0f) / 25.0f);
                        cornerCap = AiCore.Min(cornerCap, AiCore.Lerp(turn1Max, straightCap, prox1 * prox1));
                    }

                    if (nodesCount >= 3)
                    {
                        float dist1 = dist0 + AiCore.VecMag(seg1);
                        if (dist1 < 34.0f && AiCore.TryGetPathNodePointFast(pathPtr, 2, out Vector3 n2))
                        {
                            Vector3 seg2 = AiCore.Vec3(n2.x - n1.x, 0f, n2.z - n1.z);
                            if (AiCore.VecSqrMag(seg2) > 0.25f)
                            {
                                float turn2 = AiCore.VecAngle(in seg1, in seg2);
                                if (turn2 > 28.0f)
                                {
                                    float prox2 = AiCore.Clamp01(dist1 / 34.0f);
                                    float turn2Max = turn2 >= 50.0f
                                        ? 15.0f
                                        : AiCore.Lerp(28.0f, 16.0f, (turn2 - 28.0f) / 22.0f);
                                    cornerCap = AiCore.Min(cornerCap, AiCore.Lerp(turn2Max, straightCap, prox2 * prox2));
                                }
                            }
                        }
                    }
                }
            }
            else if (nodesCount == 1)
            {
                float destProx = AiCore.Clamp01((dist0 - 18.0f) / 26.0f);
                cornerCap = AiCore.Min(cornerCap, AiCore.Lerp(17.0f, straightCap, destProx));
            }

            float alignFactor = isTank
                ? (dirAngle <= 5.0f ? 1.0f : AiCore.Clamp01(1.0f - (dirAngle - 5.0f) / 15.0f))
                : (dirAngle <= 8.0f ? 1.0f : AiCore.Clamp01(1.0f - (dirAngle - 8.0f) / 16.0f));
            float vanillaCap = isTank ? 17.0f : 16.0f;
            float targetKmh = AiCore.Lerp(vanillaCap, cornerCap, alignFactor);
            if (targetKmh <= vanillaCap + 0.5f)
                return;

            float steerX = veh.movingDir.x;
            if (isTank)
            {
                if (dirAngle <= 3.5f)
                {
                    steerX = 0f;
                }
                else if (AiCore.Abs(steerX) > 0.001f)
                {
                    float speedRatio = AiCore.Clamp01(kmhSpeed / AiCore.Max(10.0f, vehMaxKmh));
                    float vanillaRatio = AiCore.Clamp01(17.0f / AiCore.Max(10.0f, vehMaxKmh));
                    float gainComp = (1.0f + vanillaRatio) / (1.0f + speedRatio);
                    float dampedMag = AiCore.Clamp01((dirAngle - 3.5f) / 28.0f) * gainComp;
                    steerX = (steerX < 0f ? -1f : 1f) * AiCore.Min(AiCore.Abs(steerX), dampedMag);
                }
            }

            float brakeKmh = targetKmh * 1.10f;
            if (kmhSpeed <= targetKmh)
            {
                float throttle = kmhSpeed < (targetKmh - 3.0f)
                    ? 1.0f
                    : AiCore.Lerp(1.0f, 0.35f, (kmhSpeed - (targetKmh - 3.0f)) / 3.0f);
                wheeled.lastHoldBrakeFrame = -10;
                wheeled.lastBrakeRequestFrame = -10;
                ai.lastDriveThrottle = throttle;
                veh.Move(new Vector2(steerX, throttle));
            }
            else if (kmhSpeed <= brakeKmh)
            {
                wheeled.lastHoldBrakeFrame = -10;
                wheeled.lastBrakeRequestFrame = -10;
                ai.lastDriveThrottle = 0f;
                veh.Move(new Vector2(steerX, 0f));
            }
        }

        // =====================================================================
        // Vehicle & Tank Road-Preferring & Clear-Corridor Pathing (A.F.vehicleGrid)
        // =====================================================================
        private const byte VehicleCellClearOpen = 1;
        private const byte VehicleCellModerateClutter = 2;
        private const byte VehicleCellTightObstructed = 3;
        private const int MaxVehicleRoadCells = 45000;
        private const int MaxVehicleClearanceBankEntries = 12000;
        private const long VehicleRoadCachePollIntervalMs = 2500L;

        private static IntPtr _cachedVehicleGridPtr;
        private static int _cachedVehicleStaticObstacleMask;
        private static readonly HashSet<long> _vehicleRoadCells = new HashSet<long>(2048);
        private static Dictionary<long, byte> _vehicleCellClearanceActive = new Dictionary<long, byte>(4096);
        private static Dictionary<long, byte> _vehicleCellClearancePrevious = new Dictionary<long, byte>(4096);
        private static IntPtr _vehicleRoadCacheDbPtr;
        private static int _vehicleRoadCacheStreetCount = -1;
        private static float _vehicleRoadCacheNextSyncTime;
        private static long _vehicleRoadCacheNextPollMs;
        private static int _vehicleRoadCacheSyncAttempts;
        private static readonly Dictionary<int, Vector4> _reusableRoadNodes = new Dictionary<int, Vector4>(512);
        private static readonly HashSet<string> _reusableRiverProfileIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static long PackVehicleCell(int cx, int cz)
        {
            return ((long)cx << 32) | (uint)cz;
        }

        private static long PackVehicleCell(Vector3 worldPos)
        {
            int cx = (int)MathF.Round(worldPos.x * 0.25f);
            int cz = (int)MathF.Round(worldPos.z * 0.25f);
            return PackVehicleCell(cx, cz);
        }

        private static bool _afOffsetsAttempted;
        private static bool _afOffsetsReady;
        private static int _afPathInsideColOff = -1;
        private static int _afNodeWidthOff = -1;
        private static int _afPreferOpenOff = -1;
        private static int _agWorldPosOff = -1;
        private static int _agHCostOff = -1;
        private static int _agPrevNodeOff = -1;
        private static PropertyInfo _vehicleGridProp;

        private static bool EnsureAfFieldOffsetsResolved()
        {
            if (_afOffsetsAttempted)
                return _afOffsetsReady;
            _afOffsetsAttempted = true;
            Type gridType = AiCore.ResolvePathGridType();
            Type nodeType = AiCore.ResolvePathNodeType();
            Type profilesType = AiCore.ResolvePathProfilesType();
            _vehicleGridProp = profilesType?.GetProperty("vehicleGrid", BindingFlags.Public | BindingFlags.Static);
            _afOffsetsReady =
                gridType != null &&
                nodeType != null &&
                AiCore.TryResolveFieldOffset(gridType, "NativeFieldInfoPtr_pathIsInsideCollider", out _afPathInsideColOff) &&
                AiCore.TryResolveFieldOffset(gridType, "NativeFieldInfoPtr_nodeWidth", out _afNodeWidthOff) &&
                AiCore.TryResolveFieldOffset(gridType, "NativeFieldInfoPtr_preferOpenFieldNodes", out _afPreferOpenOff) &&
                AiCore.TryResolveFieldOffset(nodeType, "NativeFieldInfoPtr_worldPosition", out _agWorldPosOff) &&
                AiCore.TryResolveFieldOffset(nodeType, "NativeFieldInfoPtr_h_cost", out _agHCostOff) &&
                AiCore.TryResolveFieldOffset(nodeType, "NativeFieldInfoPtr__PreviousNode_k__BackingField", out _agPrevNodeOff);
            return _afOffsetsReady;
        }

        private static MethodBase ResolvePathGridMethod(string deobfName, string obfName, params Type[] paramTypes)
        {
            Type gridType = PathInteropTypes.PathGridType;
            if (gridType == null)
                return null;
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            return gridType.GetMethod(deobfName, flags, null, paramTypes, null)
                   ?? gridType.GetMethod(obfName, flags, null, paramTypes, null);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IsVehicleGridPtr(IntPtr gridPtr)
        {
            if (gridPtr == IntPtr.Zero)
                return false;

            if (_cachedVehicleGridPtr == IntPtr.Zero)
            {
                if (!_afOffsetsAttempted)
                    EnsureAfFieldOffsetsResolved();
                try
                {
                    Il2CppObjectBase vg = _vehicleGridProp?.GetValue(null) as Il2CppObjectBase;
                    if (vg != null && vg.Pointer != IntPtr.Zero)
                        _cachedVehicleGridPtr = vg.Pointer;
                }
                catch { }
            }

            if (_cachedVehicleGridPtr != IntPtr.Zero)
                return gridPtr == _cachedVehicleGridPtr;

            if (!_afOffsetsReady)
                return false;

            return Marshal.ReadByte(gridPtr + _afPreferOpenOff) != 0 ||
                   BitConverter.Int32BitsToSingle(Marshal.ReadInt32(gridPtr + _afNodeWidthOff)) >= 3.5f;
        }

        private static bool IsVehicleGrid(Il2CppObjectBase grid)
        {
            return grid != null && IsVehicleGridPtr(grid.Pointer);
        }

        private static int GetVehicleStaticObstacleMask()
        {
            if (_cachedVehicleStaticObstacleMask != 0)
                return _cachedVehicleStaticObstacleMask;

            int mask = 1 << 0; // Default (buildings, rocks, trees, walls, fences)
            int invWallLayer = LayerMask.NameToLayer("InvisibleWall");
            if (invWallLayer >= 0)
                mask |= (1 << invWallLayer);
            int invTrepLayer = LayerMask.NameToLayer("InvisibleTrepassableWall");
            if (invTrepLayer >= 0)
                mask |= (1 << invTrepLayer);

            _cachedVehicleStaticObstacleMask = mask;
            return mask;
        }

        internal static void ClearVehiclePathingCaches(bool keepRoadMap = false)
        {
            _nonSoldierTriggerColliders.Clear();
            _soldierTriggerColliders.Clear();
            _repairTaskStartTime.Clear();
            _countedRepairTasks.Clear();
            _reusableRoadNodes.Clear();
            _reusableRiverProfileIds.Clear();
            _vehicleCellClearanceActive.Clear();
            _vehicleCellClearancePrevious.Clear();
            if (!keepRoadMap)
            {
                _vehicleRoadCells.Clear();
                _cachedVehicleGridPtr = IntPtr.Zero;
                _vehicleRoadCacheDbPtr = IntPtr.Zero;
                _vehicleRoadCacheStreetCount = -1;
                _vehicleRoadCacheNextSyncTime = 0f;
                _vehicleRoadCacheNextPollMs = 0L;
                _vehicleRoadCacheSyncAttempts = 0;
            }
        }

        private static void MarkRoadDisk(float wx, float wz, float radius)
        {
            if (_vehicleRoadCells.Count >= MaxVehicleRoadCells)
                return;

            int centerCx = Mathf.RoundToInt(wx * 0.25f);
            int centerCz = Mathf.RoundToInt(wz * 0.25f);
            _vehicleRoadCells.Add(PackVehicleCell(centerCx, centerCz));

            int minCx = Mathf.RoundToInt((wx - radius) * 0.25f);
            int maxCx = Mathf.RoundToInt((wx + radius) * 0.25f);
            int minCz = Mathf.RoundToInt((wz - radius) * 0.25f);
            int maxCz = Mathf.RoundToInt((wz + radius) * 0.25f);
            float rSq = radius * radius;

            for (int cx = minCx; cx <= maxCx; cx++)
            {
                float dx = (cx * 4.0f) - wx;
                float dxSq = dx * dx;
                if (dxSq > rSq)
                    continue;

                for (int cz = minCz; cz <= maxCz; cz++)
                {
                    float dz = (cz * 4.0f) - wz;
                    if (dxSq + (dz * dz) <= rSq)
                    {
                        _vehicleRoadCells.Add(PackVehicleCell(cx, cz));
                        if (_vehicleRoadCells.Count >= MaxVehicleRoadCells)
                            return;
                    }
                }
            }
        }

        private static bool IsRiverProfileId(string profileId)
        {
            if (string.IsNullOrEmpty(profileId))
                return false;
            if (_reusableRiverProfileIds.Contains(profileId))
                return true;

            return profileId.IndexOf("river", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   profileId.IndexOf("stream", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   profileId.IndexOf("canal", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void EnsureVehicleRoadCellsBuilt()
        {
            // Pure C# wall-clock gate before crossing IL2CPP on every A* open-node expansion.
            long nowMs = Environment.TickCount64;
            if ((_vehicleRoadCells.Count > 0 || _vehicleRoadCacheSyncAttempts >= 1) &&
                nowMs < _vehicleRoadCacheNextPollMs)
            {
                return;
            }

            MapPropManager.MapPropDatabase db = null;
            IntPtr dbPtr = IntPtr.Zero;
            try
            {
                db = MapPropManager.MapPropDatabase.instance;
                if (!ReferenceEquals(db, null) && db != null)
                    dbPtr = db.Pointer;
            }
            catch { }

            Il2CppSystem.Collections.Generic.List<StreetColliderData> streetList = null;
            int streetCount = 0;
            try
            {
                streetList = StreetColliderManager.collidersToManage;
                streetCount = streetList != null ? streetList.Count : 0;
            }
            catch { }

            bool dbChanged = dbPtr != _vehicleRoadCacheDbPtr;
            bool streetChanged = streetCount != _vehicleRoadCacheStreetCount &&
                (_vehicleRoadCacheSyncAttempts < 3 || streetCount > _vehicleRoadCacheStreetCount + 4);
            bool retryEmpty = _vehicleRoadCells.Count == 0 &&
                _vehicleRoadCacheSyncAttempts < 2 &&
                Time.time >= _vehicleRoadCacheNextSyncTime;

            if (!dbChanged && !streetChanged && !retryEmpty)
            {
                _vehicleRoadCacheNextPollMs = nowMs + VehicleRoadCachePollIntervalMs;
                return;
            }

            _vehicleRoadCells.Clear();
            _vehicleRoadCacheDbPtr = dbPtr;
            _vehicleRoadCacheStreetCount = streetCount;
            _vehicleRoadCacheNextSyncTime = Time.time + 5.0f;
            _vehicleRoadCacheNextPollMs = nowMs + VehicleRoadCachePollIntervalMs;
            _vehicleRoadCacheSyncAttempts++;

            // Source 1: Corvostudio.Roads RoadNetwork (modern ER2 maps)
            if (db != null)
            {
                try
                {
                    Corvostudio.Roads.RoadSystem rs = db.roadSystem;
                    Corvostudio.Roads.RoadNetwork net = (rs != null && rs.network != null) ? rs.network : db.bakedRoadNetwork;
                    if (net != null && net.nodes != null && net.segments != null && net.segments.Count > 0)
                    {
                        _reusableRiverProfileIds.Clear();
                        var snapshots = db.bakedRoadProfileSnapshots;
                        if (snapshots != null)
                        {
                            int snapCount = snapshots.Count;
                            for (int i = 0; i < snapCount; i++)
                            {
                                RoadProfileSnapshot snap = snapshots[i];
                                if (snap != null &&
                                    snap.kind == Corvostudio.Roads.RoadProfileKind.River &&
                                    !string.IsNullOrEmpty(snap.profileId))
                                {
                                    _reusableRiverProfileIds.Add(snap.profileId);
                                }
                            }
                        }

                        _reusableRoadNodes.Clear();
                        var nodes = net.nodes;
                        int nodeCount = nodes.Count;
                        for (int i = 0; i < nodeCount; i++)
                        {
                            Corvostudio.Roads.RoadNode node = nodes[i];
                            if (node != null)
                            {
                                // Pack junction radius into node width upper bound only for endpoint disks when touched by non-river segments.
                                float endpointHalfW = Mathf.Max(node.width * 0.5f, node.junctionRadius > 0.5f ? node.junctionRadius : 0f);
                                _reusableRoadNodes[node.id] = new Vector4(node.positionX, node.junctionRadius > 0.5f ? endpointHalfW : node.width * 0.5f, node.positionZ, node.width);
                            }
                        }

                        var segments = net.segments;
                        int segCount = segments.Count;
                        for (int i = 0; i < segCount; i++)
                        {
                            if (_vehicleRoadCells.Count >= MaxVehicleRoadCells)
                                break;

                            Corvostudio.Roads.RoadSegment seg = segments[i];
                            if (seg == null)
                                continue;

                            // Strict river exclusion across all 4 signals so vehicles never treat rivers as roads.
                            if (rs != null && rs.SegmentIsRiver(seg.id))
                                continue;
                            Corvostudio.Roads.RoadProfile prof = seg.cachedProfile;
                            if (prof != null && (prof.IsRiver || prof.kind == Corvostudio.Roads.RoadProfileKind.River))
                                continue;
                            if (IsRiverProfileId(seg.profileId))
                                continue;

                            if (!_reusableRoadNodes.TryGetValue(seg.nodeAId, out Vector4 nA) ||
                                !_reusableRoadNodes.TryGetValue(seg.nodeBId, out Vector4 nB))
                            {
                                continue;
                            }

                            float halfWidth = Mathf.Clamp(Mathf.Max(nA.w, nB.w) * 0.5f, 2.5f, 10.0f) + 1.5f;
                            float endHalfA = Mathf.Clamp(nA.y, 2.5f, 14.0f) + 1.5f;
                            float endHalfB = Mathf.Clamp(nB.y, 2.5f, 14.0f) + 1.5f;

                            float dx = nB.x - nA.x;
                            float dz = nB.z - nA.z;
                            float segLen = Mathf.Sqrt((dx * dx) + (dz * dz));
                            int steps = Mathf.Clamp((int)(segLen * 0.5f) + 1, 1, 256);

                            MarkRoadDisk(nA.x, nA.z, endHalfA);
                            for (int s = 0; s <= steps; s++)
                            {
                                float t = steps > 0 ? ((float)s / steps) : 0f;
                                MarkRoadDisk(nA.x + (dx * t), nA.z + (dz * t), halfWidth);
                                if (_vehicleRoadCells.Count >= MaxVehicleRoadCells)
                                    break;
                            }
                            MarkRoadDisk(nB.x, nB.z, endHalfB);
                        }

                        _reusableRoadNodes.Clear();
                        _reusableRiverProfileIds.Clear();
                    }
                }
                catch
                {
                    _reusableRoadNodes.Clear();
                    _reusableRiverProfileIds.Clear();
                }
            }

            // Source 2: Legacy StreetColliderManager street pieces (oriented BoxCollider or bounded AABB)
            if (streetList != null && streetCount > 0 && _vehicleRoadCells.Count < MaxVehicleRoadCells)
            {
                try
                {
                    for (int i = 0; i < streetCount; i++)
                    {
                        if (_vehicleRoadCells.Count >= MaxVehicleRoadCells)
                            break;

                        StreetColliderData data = streetList[i];
                        if (data == null)
                            continue;

                        bool handledBox = false;
                        Collider col = data.collider;
                        if (col != null)
                        {
                            BoxCollider box = col.TryCast<BoxCollider>();
                            if (box != null && box.transform != null)
                            {
                                Vector3 ls = box.transform.lossyScale;
                                Vector3 localSize = box.size;
                                float worldX = Mathf.Abs(localSize.x * ls.x);
                                float worldZ = Mathf.Abs(localSize.z * ls.z);
                                float minAxis = Mathf.Min(worldX, worldZ);
                                float maxAxis = Mathf.Max(worldX, worldZ);
                                if (maxAxis >= 1.5f && minAxis <= 22.0f && maxAxis <= 85.0f)
                                {
                                    Vector3 center = box.center;
                                    Transform tf = box.transform;
                                    if (worldX >= worldZ)
                                    {
                                        float halfLen = localSize.x * 0.5f;
                                        float halfWidth = Mathf.Clamp(worldZ * 0.5f, 2.0f, 11.0f) + 1.5f;
                                        int steps = Mathf.Clamp((int)(worldX * 0.5f) + 1, 1, 64);
                                        for (int s = 0; s <= steps; s++)
                                        {
                                            float lx = Mathf.Lerp(-halfLen, halfLen, (float)s / steps);
                                            Vector3 wp = tf.TransformPoint(new Vector3(center.x + lx, center.y, center.z));
                                            MarkRoadDisk(wp.x, wp.z, halfWidth);
                                        }
                                    }
                                    else
                                    {
                                        float halfLen = localSize.z * 0.5f;
                                        float halfWidth = Mathf.Clamp(worldX * 0.5f, 2.0f, 11.0f) + 1.5f;
                                        int steps = Mathf.Clamp((int)(worldZ * 0.5f) + 1, 1, 64);
                                        for (int s = 0; s <= steps; s++)
                                        {
                                            float lz = Mathf.Lerp(-halfLen, halfLen, (float)s / steps);
                                            Vector3 wp = tf.TransformPoint(new Vector3(center.x, center.y, center.z + lz));
                                            MarkRoadDisk(wp.x, wp.z, halfWidth);
                                        }
                                    }
                                }
                                handledBox = true;
                            }
                        }

                        if (!handledBox)
                        {
                            Bounds b = data.bound;
                            float sizeX = b.size.x;
                            float sizeZ = b.size.z;
                            float minXZ = Mathf.Min(sizeX, sizeZ);
                            float maxXZ = Mathf.Max(sizeX, sizeZ);
                            if (maxXZ < 1.5f || minXZ > 22.0f || maxXZ > 85.0f)
                                continue;

                            int minCx = Mathf.RoundToInt((b.min.x - 1.0f) * 0.25f);
                            int maxCx = Mathf.RoundToInt((b.max.x + 1.0f) * 0.25f);
                            int minCz = Mathf.RoundToInt((b.min.z - 1.0f) * 0.25f);
                            int maxCz = Mathf.RoundToInt((b.max.z + 1.0f) * 0.25f);
                            for (int cx = minCx; cx <= maxCx; cx++)
                            {
                                for (int cz = minCz; cz <= maxCz; cz++)
                                {
                                    _vehicleRoadCells.Add(PackVehicleCell(cx, cz));
                                    if (_vehicleRoadCells.Count >= MaxVehicleRoadCells)
                                        break;
                                }
                                if (_vehicleRoadCells.Count >= MaxVehicleRoadCells)
                                    break;
                            }
                        }
                    }
                }
                catch { }
            }
        }

        private static byte ProbeVehicleCellClearance(Vector3 worldPos)
        {
            int mask = GetVehicleStaticObstacleMask();
            Vector3 outerCenter = AiCore.Vec3(worldPos.x, worldPos.y + 2.6f, worldPos.z);
            bool hitOuter = Physics.CheckBox(
                outerCenter,
                AiCore.Vec3(3.8f, 0.9f, 3.8f),
                AiCore.QuatIdentity,
                mask,
                QueryTriggerInteraction.Ignore);
            if (!hitOuter)
                return VehicleCellClearOpen;

            Vector3 innerCenter = AiCore.Vec3(worldPos.x, worldPos.y + 2.3f, worldPos.z);
            bool hitInner = Physics.CheckBox(
                innerCenter,
                AiCore.Vec3(2.2f, 0.85f, 2.2f),
                AiCore.QuatIdentity,
                mask,
                QueryTriggerInteraction.Ignore);
            return hitInner ? VehicleCellTightObstructed : VehicleCellModerateClutter;
        }

        private static void StoreVehicleCellClearance(long cellKey, byte cls)
        {
            if (_vehicleCellClearanceActive.Count >= MaxVehicleClearanceBankEntries)
            {
                var recycled = _vehicleCellClearancePrevious;
                _vehicleCellClearancePrevious = _vehicleCellClearanceActive;
                _vehicleCellClearanceActive = recycled;
                _vehicleCellClearanceActive.Clear();
            }
            _vehicleCellClearanceActive[cellKey] = cls;
        }

        private static int _vehCellProbeFrame = -1;
        private static int _vehCellProbesThisFrame;
        private const int MaxVehCellProbesPerFrame = 28;

        private static byte GetOrClassifyVehicleCell(long cellKey, Vector3 worldPos, bool storeInCache = true)
        {
            if (_vehicleCellClearanceActive.TryGetValue(cellKey, out byte cached))
                return cached;

            if (_vehicleCellClearancePrevious.TryGetValue(cellKey, out cached))
            {
                if (storeInCache)
                    StoreVehicleCellClearance(cellKey, cached);
                return cached;
            }

            // Cap uncached Physics.CheckBox A* probes per rendered frame to eliminate match-start stutter
            int curFrame = AiCore.FastFrameCount;
            if (curFrame != _vehCellProbeFrame)
            {
                _vehCellProbeFrame = curFrame;
                _vehCellProbesThisFrame = 0;
            }

            if (_vehCellProbesThisFrame >= MaxVehCellProbesPerFrame)
                return VehicleCellClearOpen;

            _vehCellProbesThisFrame++;
            byte cls = ProbeVehicleCellClearance(worldPos);
            if (storeInCache)
                StoreVehicleCellClearance(cellKey, cls);
            return cls;
        }

        private static float ComputeOpenNodeCostMultiplier(
            in Vector3 pos,
            float hCost,
            bool hasPrev,
            in Vector3 prevPos,
            float baseMult)
        {
            EnsureVehicleRoadCellsBuilt();

            long cellKey = PackVehicleCell(pos);
            bool isRoad = pos.y >= -0.35f && _vehicleRoadCells.Count > 0 && _vehicleRoadCells.Contains(cellKey);
            byte clearance = GetOrClassifyVehicleCell(cellKey, pos, storeInCache: true);

            float desiredMult;
            if (isRoad)
            {
                desiredMult = clearance == VehicleCellClearOpen ? 0.62f
                    : (clearance == VehicleCellModerateClutter ? 0.72f : 0.92f);
                if (baseMult > 1.05f)
                    desiredMult *= 1.10f;
            }
            else
            {
                desiredMult = clearance == VehicleCellClearOpen ? 1.00f
                    : (clearance == VehicleCellModerateClutter ? 1.48f : 2.05f);
                desiredMult *= (baseMult > 0.01f ? baseMult : 1.0f);
            }

            if (hasPrev)
            {
                float dx = pos.x - prevPos.x;
                float dz = pos.z - prevPos.z;
                float horizSq = (dx * dx) + (dz * dz);
                if (horizSq > 0.25f)
                {
                    float grade = AiCore.Abs(pos.y - prevPos.y) / AiCore.Sqrt(horizSq);
                    if (grade > 0.25f)
                    {
                        float slopePenalty = 1.0f + AiCore.Clamp01((grade - 0.25f) / 0.20f) * 0.45f;
                        desiredMult *= slopePenalty;
                    }
                }
            }

            desiredMult = AiCore.Clamp(desiredMult, 0.55f, 3.20f);
            if (hCost < 400f)
                desiredMult = AiCore.Lerp(baseMult, desiredMult, AiCore.Clamp01(hCost / 400f));

            return desiredMult;
        }

        [HarmonyPatch]
        [NativeDetourTarget]
        [CompatDomain(CompatYieldFlags.VehicleRoadAndClearPathing)]
        public static class A_f_EnqueueOrUpdateOpenNode_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate void NativeEnqueueOpenNodeDelegate(IntPtr selfPtr, IntPtr nodePtr, float costMult, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeEnqueueOpenNodeDelegate _nativeDetourDelegate;
            private static NativeEnqueueOpenNodeDelegate _origEnqueue;

            [HarmonyTargetMethod]
            public static MethodBase TargetMethod()
            {
                Type nodeType = PathInteropTypes.PathNodeType;
                return nodeType != null ? ResolvePathGridMethod("AddToOpenList", "A", nodeType, typeof(float)) : null;
            }

            internal static bool InstallNativeDetour()
            {
                if (!EnsureAfFieldOffsetsResolved())
                    return false;

                Type gridType = AiCore.ResolvePathGridType();
                if (gridType == null)
                    return false;
                bool isDeobf = string.Equals(gridType.Name, "CPathGrid", StringComparison.Ordinal);

                return NativeDetourHelper.TryInstall(
                    gridType,
                    isDeobf ? "NativeMethodInfoPtr_AddToOpenList_Private_Void_CPathNode_Single_0" : "NativeMethodInfoPtr_A_Private_Void_G_Single_0",
                    isDeobf ? "AddToOpenList" : "A",
                    "System.Void",
                    NativeEnqueueOpenNodeDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origEnqueue,
                    isDeobf ? "CPathNode" : "A.G", "System.Single");
            }

            private static void NativeEnqueueOpenNodeDetour(IntPtr selfPtr, IntPtr nodePtr, float costMult, IntPtr methodInfo)
            {
                try
                {
                    if (VisionConfig.EnableMod.Value &&
                        ModCompat.IsEnabled(VisionConfig.EnableVehicleRoadAndClearPathing, CompatYieldFlags.VehicleRoadAndClearPathing) &&
                        selfPtr != IntPtr.Zero &&
                        nodePtr != IntPtr.Zero &&
                        IsVehicleGridPtr(selfPtr) &&
                        Marshal.ReadByte(selfPtr + _afPathInsideColOff) == 0)
                    {
                        float hCost = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(nodePtr + _agHCostOff));
                        if (hCost > 0.01f && !float.IsNaN(hCost) && !float.IsInfinity(hCost))
                        {
                            Vector3 pos = AiCore.ReadVector3Native(nodePtr, _agWorldPosOff);
                            IntPtr prevPtr = Marshal.ReadIntPtr(nodePtr + _agPrevNodeOff);
                            bool hasPrev = prevPtr != IntPtr.Zero && prevPtr != nodePtr;
                            Vector3 prevPos = hasPrev ? AiCore.ReadVector3Native(prevPtr, _agWorldPosOff) : AiCore.VecZero;
                            costMult = ComputeOpenNodeCostMultiplier(in pos, hCost, hasPrev, in prevPos, costMult);
                        }
                    }
                }
                catch { }
                _origEnqueue?.Invoke(selfPtr, nodePtr, costMult, methodInfo);
            }

            static void Prefix(Il2CppObjectBase __instance, Il2CppObjectBase __0, ref float __1)
            {
                if (!VisionConfig.EnableMod.Value || !ModCompat.IsEnabled(VisionConfig.EnableVehicleRoadAndClearPathing, CompatYieldFlags.VehicleRoadAndClearPathing))
                    return;
                if (!EnsureAfFieldOffsetsResolved() || __instance == null || !IsVehicleGridPtr(__instance.Pointer))
                    return;
                if (__0 == null || __0.Pointer == IntPtr.Zero || Marshal.ReadByte(__instance.Pointer + _afPathInsideColOff) != 0)
                    return;

                IntPtr nodePtr = __0.Pointer;
                float hCost = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(nodePtr + _agHCostOff));
                if (hCost <= 0.01f || float.IsNaN(hCost) || float.IsInfinity(hCost))
                    return;

                Vector3 pos = AiCore.ReadVector3Native(nodePtr, _agWorldPosOff);
                IntPtr prevPtr = Marshal.ReadIntPtr(nodePtr + _agPrevNodeOff);
                bool hasPrev = prevPtr != IntPtr.Zero && prevPtr != nodePtr;
                Vector3 prevPos = hasPrev ? AiCore.ReadVector3Native(prevPtr, _agWorldPosOff) : AiCore.VecZero;
                __1 = ComputeOpenNodeCostMultiplier(in pos, hCost, hasPrev, in prevPos, __1);
            }
        }

        private static bool IsRoadCellOrAdjacent(Vector3 worldPos)
        {
            int cx = (int)MathF.Round(worldPos.x * 0.25f);
            int cz = (int)MathF.Round(worldPos.z * 0.25f);
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (_vehicleRoadCells.Contains(PackVehicleCell(cx + dx, cz + dz)))
                        return true;
                }
            }
            return false;
        }

        private static bool ShouldAllowStringPullSkip(in Vector3 a, in Vector3 b)
        {
            Vector3 mid = AiCore.Vec3((a.x + b.x) * 0.5f, (a.y + b.y) * 0.5f, (a.z + b.z) * 0.5f);
            long keyA = PackVehicleCell(a);
            long keyB = PackVehicleCell(b);
            long keyMid = PackVehicleCell(mid);

            bool hasRoads = _vehicleRoadCells.Count > 0;
            bool aRoad = hasRoads && _vehicleRoadCells.Contains(keyA);
            bool bRoad = hasRoads && _vehicleRoadCells.Contains(keyB);

            // Preserve road curve anchors while still string-pulling straight road segments cleanly.
            if (aRoad && bRoad)
            {
                float chordSq = (a.x - b.x) * (a.x - b.x) + (a.z - b.z) * (a.z - b.z);
                if (chordSq > 144f && !IsRoadCellOrAdjacent(mid))
                    return false;

                if (chordSq > 324f)
                {
                    Vector3 p1 = AiCore.Vec3(AiCore.Lerp(a.x, b.x, 0.333f), AiCore.Lerp(a.y, b.y, 0.333f), AiCore.Lerp(a.z, b.z, 0.333f));
                    Vector3 p2 = AiCore.Vec3(AiCore.Lerp(a.x, b.x, 0.667f), AiCore.Lerp(a.y, b.y, 0.667f), AiCore.Lerp(a.z, b.z, 0.667f));
                    if (!IsRoadCellOrAdjacent(p1) || !IsRoadCellOrAdjacent(p2))
                        return false;
                }
            }

            // Prevent string-pulling from cutting across tight obstructed woods, fences, or rubble corners.
            byte midClear = GetOrClassifyVehicleCell(keyMid, mid, storeInCache: true);
            if (midClear == VehicleCellTightObstructed)
            {
                byte aClear = GetOrClassifyVehicleCell(keyA, a, storeInCache: true);
                byte bClear = GetOrClassifyVehicleCell(keyB, b, storeInCache: true);
                if (aClear != VehicleCellTightObstructed || bClear != VehicleCellTightObstructed)
                    return false;
            }

            return true;
        }

        [HarmonyPatch]
        [NativeDetourTarget]
        [CompatDomain(CompatYieldFlags.VehicleRoadAndClearPathing)]
        public static class A_f_CanSkipStringPullNode_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate byte NativeCanSkipStringPullDelegate(IntPtr selfPtr, IntPtr nodeAPtr, IntPtr nodeBPtr, byte flags, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeCanSkipStringPullDelegate _nativeDetourDelegate;
            private static NativeCanSkipStringPullDelegate _origCanSkip;

            [HarmonyTargetMethod]
            public static MethodBase TargetMethod()
            {
                Type nodeType = PathInteropTypes.PathNodeType;
                return nodeType != null ? ResolvePathGridMethod("IsInLineOfSight", "A", nodeType, nodeType, typeof(byte)) : null;
            }

            internal static bool InstallNativeDetour()
            {
                if (!EnsureAfFieldOffsetsResolved())
                    return false;

                Type gridType = AiCore.ResolvePathGridType();
                if (gridType == null)
                    return false;
                bool isDeobf = string.Equals(gridType.Name, "CPathGrid", StringComparison.Ordinal);

                return NativeDetourHelper.TryInstall(
                    gridType,
                    isDeobf ? "NativeMethodInfoPtr_IsInLineOfSight_Private_Boolean_CPathNode_CPathNode_Byte_0" : "NativeMethodInfoPtr_A_Private_Boolean_G_G_Byte_0",
                    isDeobf ? "IsInLineOfSight" : "A",
                    "System.Boolean",
                    NativeCanSkipStringPullDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origCanSkip,
                    isDeobf ? "CPathNode" : "A.G", isDeobf ? "CPathNode" : "A.G", "System.Byte");
            }

            private static byte NativeCanSkipStringPullDetour(IntPtr selfPtr, IntPtr nodeAPtr, IntPtr nodeBPtr, byte flags, IntPtr methodInfo)
            {
                try
                {
                    if (VisionConfig.EnableMod.Value &&
                        ModCompat.IsEnabled(VisionConfig.EnableVehicleRoadAndClearPathing, CompatYieldFlags.VehicleRoadAndClearPathing) &&
                        selfPtr != IntPtr.Zero &&
                        nodeAPtr != IntPtr.Zero &&
                        nodeBPtr != IntPtr.Zero &&
                        IsVehicleGridPtr(selfPtr))
                    {
                        Vector3 a = AiCore.ReadVector3Native(nodeAPtr, _agWorldPosOff);
                        Vector3 b = AiCore.ReadVector3Native(nodeBPtr, _agWorldPosOff);
                        if (!ShouldAllowStringPullSkip(in a, in b))
                            return 0;
                    }
                }
                catch { }
                return _origCanSkip != null ? _origCanSkip(selfPtr, nodeAPtr, nodeBPtr, flags, methodInfo) : (byte)0;
            }

            static bool Prefix(Il2CppObjectBase __instance, Il2CppObjectBase __0, Il2CppObjectBase __1, byte __2, ref bool __result)
            {
                if (!VisionConfig.EnableMod.Value || !ModCompat.IsEnabled(VisionConfig.EnableVehicleRoadAndClearPathing, CompatYieldFlags.VehicleRoadAndClearPathing))
                    return true;
                if (!EnsureAfFieldOffsetsResolved() || __instance == null || !IsVehicleGridPtr(__instance.Pointer))
                    return true;
                if (__0 == null || __0.Pointer == IntPtr.Zero || __1 == null || __1.Pointer == IntPtr.Zero)
                    return true;

                Vector3 a = AiCore.ReadVector3Native(__0.Pointer, _agWorldPosOff);
                Vector3 b = AiCore.ReadVector3Native(__1.Pointer, _agWorldPosOff);
                if (!ShouldAllowStringPullSkip(in a, in b))
                {
                    __result = false;
                    return false;
                }

                return true;
            }
        }

        [HarmonyPatch]
        public static class A_f_ClearGrid_Patch
        {
            [HarmonyTargetMethod]
            public static MethodBase TargetMethod()
            {
                return ResolvePathGridMethod("ClearGrid", "A", typeof(bool));
            }

            static void Postfix(Il2CppObjectBase __instance)
            {
                if (IsVehicleGrid(__instance))
                    ClearVehiclePathingCaches(keepRoadMap: false);
            }
        }

        [HarmonyPatch]
        public static class A_f_InvalidateRadius_Patch
        {
            [HarmonyTargetMethod]
            public static MethodBase TargetMethod()
            {
                return ResolvePathGridMethod("ClearNodesInArea", "A", typeof(Vector3), typeof(float));
            }

            static void Postfix(Il2CppObjectBase __instance, Vector3 __0, float __1)
            {
                if (!IsVehicleGrid(__instance) || (_vehicleCellClearanceActive.Count == 0 && _vehicleCellClearancePrevious.Count == 0))
                    return;

                int cellRadius = Mathf.Clamp(Mathf.CeilToInt((__1 + 5.0f) * 0.25f), 1, 16);
                int centerCx = Mathf.RoundToInt(__0.x * 0.25f);
                int centerCz = Mathf.RoundToInt(__0.z * 0.25f);
                for (int dx = -cellRadius; dx <= cellRadius; dx++)
                {
                    for (int dz = -cellRadius; dz <= cellRadius; dz++)
                    {
                        long key = PackVehicleCell(centerCx + dx, centerCz + dz);
                        _vehicleCellClearanceActive.Remove(key);
                        _vehicleCellClearancePrevious.Remove(key);
                    }
                }
            }
        }
    }
}
