using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    public static partial class VeteranAndTacticsPatches
    {
        // Static battlefield / corpse / door / target-slot caches remain here;
        // per-soldier stance, cover, and combat state now live on AiCore.SoldierFastHandles.

        private struct MeleeTargetSlotState
        {
            public IntPtr Attacker0;
            public float Expire0;
            public IntPtr Attacker1;
            public float Expire1;
        }

        private static readonly Dictionary<IntPtr, MeleeTargetSlotState> _meleeTargetSlots = new Dictionary<IntPtr, MeleeTargetSlotState>(64);
        // Suppression-pacing & cover-protection timers are stored on AiCore.SoldierFastHandles.Stance / Combat.

        internal struct FireAndMovementState
        {
            public bool InFiringHalt;
            public float PhaseStartTime;
            public float PhaseEndTime;
            public float HaltLostSightTime;
            public Vector3 AnchorMoveDest;
        }

        // Active FireAndMovementState lives in AiCore.SoldierFastHandles.Combat.FireAndMovement.

        internal struct RotateAndFireFrameState
        {
            public int Frame;
            public bool BlockFire;
            public bool WallBlocked;
            public bool InPointBlankMelee;
            public bool IsMoving;
            public bool IsPeeking;
            public bool HasCustomTarget;
            public bool ClampDistForEmplacementShoot;
            public Vector3 CustomTargetPos;
        }

        internal struct InfantrySightReactionState
        {
            public IntPtr LastTargetPtr;
            public float LastSeenTime;
            public float LockedUntil;
            public IntPtr FirstSpotTargetPtr;
            public float FirstSpotTime;
        }

        // RotateAndFireFrameState / InfantrySightReactionState / LastBayonetCheckedGunPtr live in AiCore.SoldierFastHandles.Combat.
        private struct CoverExposureCacheEntry
        {
            public float ExpireTime;
            public bool IsInvalid;
            public bool IsFrontSheltered;
        }

        internal struct StaticCoverMeta
        {
            public Vector3 Pos;
            public Vector3 FwdFlat;
            public float LookWideness;
            public byte Pose;
            public byte IndoorFlag;
            public float IndoorExpireTime;
            public bool IsFortifiedOrTrench;
        }

        private static readonly Dictionary<long, CoverExposureCacheEntry> _coverExposureCache = new Dictionary<long, CoverExposureCacheEntry>(1024);
        private static readonly Dictionary<IntPtr, StaticCoverMeta> _staticCoverMetaCache = new Dictionary<IntPtr, StaticCoverMeta>(1024);
        private static float _nextPlayerCrosshairYieldPassTime;

        private struct CachedDoorInfo
        {
            public InteragibleDoor Door;
            public IntPtr RootPtr;
            public bool IsWindowShutter;
        }

        private static readonly Dictionary<IntPtr, CachedDoorInfo> _colliderDoorCache = new Dictionary<IntPtr, CachedDoorInfo>(256);
        private static readonly Dictionary<IntPtr, float> _nextDoorToggleTime = new Dictionary<IntPtr, float>(128);
        public static int DoorsStrategicallyClosedCount { get; private set; }
        public static int TankHullCoverUsesCount { get; private set; }
        public static int PlayerCrosshairYieldsCount { get; private set; }
        public static int UnsafeBandagesBlockedCount { get; private set; }
        public static int CloseGunfireMeleeSuppressedCount { get; private set; }
        public static int SlopedVaultsRejectedCount { get; private set; }

        public static void ClearDoorCaches(bool forceFull = false)
        {
            if (forceFull || _colliderDoorCache.Count > 512)
                _colliderDoorCache.Clear();
            if (forceFull || _nextDoorToggleTime.Count > 256)
                _nextDoorToggleTime.Clear();
            if (forceFull || _meleeTargetSlots.Count > 128)
                _meleeTargetSlots.Clear();
            if (forceFull || _staticCoverMetaCache.Count > 4096)
                _staticCoverMetaCache.Clear();
            _nextPlayerCrosshairYieldPassTime = 0f;
        }

        internal static void ClearInfantryTacticsCaches()
        {
            _coverExposureCache.Clear();
            _medicPatientClaims.Clear();
            _reusableDeadPatientPtrs.Clear();
            _barbedWireColliderCache.Clear();
            _reusableMoveOrderObjectives.Clear();
            _meleeTargetSlots.Clear();
            _staticCoverMetaCache.Clear();
            RapidStanceReversalsCount = 0;
            WitnessedKillerSwitchesCount = 0;
            LandingFanOutsCount = 0;
            LaneReservationsShiftedCount = 0;
            SmoothOrderPivotsCount = 0;
            MidStrideRefreshesCount = 0;
        }

        // =====================================================================
        // Muzzle Obstruction, Friendly Fire & Anti-Stacking Helpers
        // =====================================================================
        internal static void IncrementWallsBlocked() => WallsBlocked++;

        /// <summary>
        /// Catches rifle/SMG barrels clipping through thin walls (including leaning around corners into a wall)
        /// without falsely blocking legitimate shots over waist-high sandbags or window sills where face-to-muzzle is clear.
        /// </summary>
        internal static bool IsBotGunClippedThroughWall(
            Soldier shooter,
            bool targetIsVehicle = false,
            GenericGun preloadedGun = null,
            AiCore.SoldierFastHandles shooterH = null)
        {
            if (shooter == null || AiCore.IsSoldierInVehicleOrTransition(shooter))
                return false;

            GenericGun heldGun = preloadedGun ?? shooter.GetHeldGun();
            if (heldGun == null)
                return false;

            Vector3 muzzlePos = heldGun.GetBulletGenerationPosition();
            if (muzzlePos.sqrMagnitude < 0.01f)
                muzzlePos = shooter.GunPosition();

            AiCore.SoldierFastHandles sh = shooterH ?? AiCore.GetOrCreateSoldierHandles(shooter);
            Transform tr = (sh != null && !ReferenceEquals(sh.Tr, null) && sh.Tr != null) ? sh.Tr : shooter.transform;
            if (tr == null)
                return false;
            Transform myRoot = (sh != null && !ReferenceEquals(sh.RootTr, null) && sh.RootTr != null) ? sh.RootTr : tr.root;
            Vector3 basePos = tr.position;
            Vector3 unleanedTorso = basePos + Vector3.up * CoverAndStancePolicy.GetBarrelHeightForPose(AiCore.ToInfantryPose(shooter.m_pose));
            Vector3 facePos = shooter.FacePosition();
            Vector3 leanedTorso = new Vector3(facePos.x, unleanedTorso.y, facePos.z);

            if (Mathf.Abs(shooter.LeanAngle) >= 0.45f &&
                AiCore.LinecastEnvironment(unleanedTorso, leanedTorso, myRoot, out _, targetIsVehicle))
            {
                return true;
            }

            if (AiCore.LinecastEnvironment(leanedTorso, muzzlePos, myRoot, out _, targetIsVehicle) &&
                AiCore.LinecastEnvironment(facePos, muzzlePos, myRoot, out _, targetIsVehicle))
            {
                return true;
            }

            return false;
        }

        private static bool IsTargetFullyOccludedBySolidWall(Soldier shooter, Spottable target, Vector3 targetCenterPos, float distToTarget)
        {
            if (!AiCore.IsUnityAlive(shooter) || ReferenceEquals(target, null) || target.Pointer == IntPtr.Zero || distToTarget <= 0.45f || target.IsAirVehicle())
                return false;

            Transform shooterTr = shooter.transform;
            Transform myRoot = AiCore.IsUnityAlive(shooterTr) ? shooterTr.root : null;
            bool targetIsVehicle = AiCore.ShouldIgnoreVehiclesForTargetLos(target, AiCore.FastTime);
            Vector3 eyePos = shooter.FacePosition();
            Vector3 targetSpot = target.SpotPosition();

            if (!AiCore.LinecastEnvironment(eyePos, targetSpot, myRoot, out _, targetIsVehicle))
                return false;

            Vector3 basePos = AiCore.IsUnityAlive(shooterTr) ? AiCore.FastGetPosition(shooterTr) : eyePos;
            Vector3 barrelPos = AiCore.Vec3(basePos.x, basePos.y + CoverAndStancePolicy.GetBarrelHeightForPose(AiCore.ToInfantryPose(shooter.m_pose)), basePos.z);
            if (!AiCore.LinecastEnvironment(barrelPos, targetCenterPos, myRoot, out _, targetIsVehicle))
                return false;

            return true;
        }

        private static bool IsMuzzleBlockedByWall(Soldier shooter, Vector3 targetPos, float distToTarget, bool targetIsVehicle = false)
        {
            if (!AiCore.IsUnityAlive(shooter) || distToTarget <= 0.30f)
                return false;

            AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(shooter);
            Transform tr = (sh != null && AiCore.IsUnityAlive(sh.Tr)) ? sh.Tr : shooter.transform;
            if (!AiCore.IsUnityAlive(tr))
                return false;
            Transform myRoot = (sh != null && AiCore.IsUnityAlive(sh.RootTr)) ? sh.RootTr : tr.root;
            Vector3 soldierPos = AiCore.FastGetPosition(tr);

            if (AiCore.HorizontalAngleToDirection(shooter, AiCore.VecSub(in targetPos, in soldierPos)) > 35f)
                return false;

            float leanAngle = shooter.LeanAngle;
            bool activelyLeaning = AiCore.Abs(leanAngle) >= 0.45f;
            GenericGun heldGun = shooter.GetHeldGun();

            if (IsBotGunClippedThroughWall(shooter, targetIsVehicle, heldGun, sh))
                return true;

            float barrelH = CoverAndStancePolicy.GetBarrelHeightForPose(AiCore.ToInfantryPose(shooter.m_pose));
            bool actualGunRayClear = false;
            if (!shooter.isInBodyAnimation && !shooter.IsReloading && shooter.pointingGun)
            {
                Vector3 gunPos = shooter.GunPosition();
                Transform heldGunTr = AiCore.IsUnityAlive(heldGun) ? heldGun.transform : null;
                Vector3 receiverPos = AiCore.IsUnityAlive(heldGunTr) ? AiCore.FastGetPosition(heldGunTr) : gunPos;

                // Only clamp against sub-ground-plane bone anomalies; never lift rays up over low walls.
                float floorSafeY = soldierPos.y + 0.15f;
                if (receiverPos.y < floorSafeY) receiverPos.y = floorSafeY;
                if (gunPos.y < floorSafeY) gunPos.y = floorSafeY;

                // Skip hip/low-ready weapon bone probes while still raising the rifle into shoulder height.
                if (gunPos.y >= soldierPos.y + barrelH - 0.16f)
                {
                    Vector3 toTarget = AiCore.VecSub(in targetPos, in receiverPos);
                    Vector3 aimDir = AiCore.VecSqrMag(in toTarget) > 0.01f ? AiCore.VecNorm(in toTarget) : AiCore.GetSafeSoldierFireDir(shooter);

                    float gunCheckDist = AiCore.Min(VisionConfig.MuzzleObstructionCheckDist.Value + 0.65f, distToTarget - 0.35f);
                    if (gunCheckDist > 0.25f)
                    {
                        if (AiCore.IsDirectionBlockedByEnvironment(AiCore.VecAddScaled(in receiverPos, in aimDir, -0.10f), aimDir, gunCheckDist, myRoot, targetIsVehicle))
                            return true;

                        if (AiCore.IsDirectionBlockedByEnvironment(AiCore.VecAddScaled(in gunPos, in aimDir, -0.15f), aimDir, gunCheckDist, myRoot, targetIsVehicle))
                            return true;

                        actualGunRayClear = true;
                    }
                }
            }

            InfantryPose shooterPose = AiCore.ToInfantryPose(shooter.m_pose);
            Vector3 spineAtBarrel = AiCore.VecAddScaled(in soldierPos, in AiCore.VecUp, barrelH);
            if (AiCore.Abs(leanAngle) > 0.15f)
            {
                Vector3 trRight = AiCore.FastGetRight(tr);
                spineAtBarrel = AiCore.VecAddScaled(in spineAtBarrel, in trRight, leanAngle * 0.40f);
            }
            Vector3 toTargetFromSpine = AiCore.VecSub(in targetPos, in spineAtBarrel);
            if (AiCore.VecSqrMag(in toTargetFromSpine) > 0.04f)
            {
                Vector3 spineAimDir = AiCore.VecNorm(in toTargetFromSpine);
                if (!(actualGunRayClear && shooterPose == InfantryPose.Prone))
                {
                    float spineMaxCheck = CoverAndStancePolicy.ComputeMuzzleSpineObstructionCheckDist(
                        shooterPose,
                        VisionConfig.MuzzleObstructionCheckDist.Value,
                        distToTarget,
                        actualGunRayClear);
                    if (spineMaxCheck > 0.25f)
                    {
                        Vector3 spineStart = AiCore.VecAddScaled(in spineAtBarrel, in spineAimDir, -0.10f);
                        if (AiCore.IsDirectionBlockedByEnvironment(spineStart, spineAimDir, spineMaxCheck, myRoot, targetIsVehicle))
                            return true;
                    }
                }

                // Short solid-environment eye-lintel check catches face-in-wall or low window headers
                // without tripping on friendly silhouettes or waist-high parapets.
                if (!activelyLeaning)
                {
                    float eyeCheckDist = AiCore.Min(0.55f, distToTarget - 0.35f);
                    if (eyeCheckDist > 0.20f &&
                        AiCore.IsDirectionBlockedByEnvironment(shooter.FacePosition(), spineAimDir, eyeCheckDist, myRoot, targetIsVehicle))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        internal static bool TryResolveExposedOverWallAim(
            Soldier shooter,
            Spottable target,
            Vector3 torsoPos,
            float distToTarget,
            out Vector3 exposedPos)
        {
            exposedPos = torsoPos;
            if (!AiCore.IsUnityAlive(shooter) || ReferenceEquals(target, null) || target.Pointer == IntPtr.Zero || distToTarget <= 0.60f || target.IsWheeledVehicleOrTank() || target.IsAirVehicle())
                return false;

            Vector3 spotPos = target.SpotPosition();
            if (spotPos.y <= torsoPos.y + 0.04f)
                return false;

            Transform shooterTr = shooter.transform;
            if (!AiCore.IsUnityAlive(shooterTr))
                return false;

            Vector3 shooterPos = AiCore.FastGetPosition(shooterTr);
            Vector3 shoulderedOrigin = AiCore.Vec3(shooterPos.x, shooterPos.y + CoverAndStancePolicy.GetBarrelHeightForPose(AiCore.ToInfantryPose(shooter.m_pose)), shooterPos.z);
            float leanAngle = shooter.LeanAngle;
            if (AiCore.Abs(leanAngle) > 0.15f)
            {
                Vector3 shooterRight = AiCore.FastGetRight(shooterTr);
                shoulderedOrigin = AiCore.VecAddScaled(in shoulderedOrigin, in shooterRight, leanAngle * 0.40f);
            }
            Transform myRoot = shooterTr.root;

            for (int i = 0; i < 3; i++)
            {
                float lerpT = i == 0 ? 0.75f : (i == 1 ? 0.88f : 0.98f);
                Vector3 cand = AiCore.VecLerp(in torsoPos, in spotPos, lerpT);
                if (IsMuzzleBlockedByWall(shooter, cand, distToTarget))
                    continue;

                Vector3 toCand = AiCore.VecSub(in cand, in shoulderedOrigin);
                float candLenSq = AiCore.VecSqrMag(in toCand);
                if (candLenSq <= 0.40f * 0.40f)
                {
                    exposedPos = cand;
                    return true;
                }

                float candLen = AiCore.Sqrt(candLenSq);
                float checkDist = AiCore.Max(0.25f, candLen - 0.30f);
                if (!AiCore.RaycastEnvironment(shoulderedOrigin, AiCore.VecScale(in toCand, 1f / candLen), checkDist, myRoot, out _))
                {
                    exposedPos = cand;
                    return true;
                }
            }

            return false;
        }

        private static bool IsFriendlyInLineOfFire(Soldier shooter, Vector3 targetPos, float distToTarget, float vet01, out Vector3 sidestepDir, out Soldier blockingFriend)
        {
            sidestepDir = AiCore.VecZero;
            blockingFriend = null;
            if (distToTarget <= 1.8f)
                return false;

            Vector3 gunPos = shooter.GunPosition();
            Vector3 toTarget = AiCore.VecSub(in targetPos, in gunPos);
            Vector3 fireDir = AiCore.VecSqrMag(in toTarget) > 0.001f ? AiCore.VecNorm(in toTarget) : AiCore.GetSafeSoldierFireDir(shooter);

            float maxCheckDist = AiCore.Min(distToTarget - 0.5f, AiCore.Lerp(40f, 60f, vet01));
            if (maxCheckDist <= 0.5f)
                return false;

            float allowedConeDeg = VisionConfig.FriendlyFireConeDegrees.Value + (vet01 * 1.5f);
            float corridorWidth = VisionConfig.FriendlyFireCorridorWidth.Value;
            float now = AiCore.FastTime;
            AiCore.SoldierFastHandles shooterH = AiCore.GetOrCreateSoldierHandles(shooter);
            string myFaction = shooterH != null ? AiCore.GetCachedFaction(shooterH, now) : AiCore.InternFaction(shooter.faction);
            IntPtr myPtr = shooter.Pointer;

            AiCore.LocalPlayerFastHandles lp = AiCore.GetCachedLocalPlayerHandles();
            Soldier player = lp.HasPlayer ? lp.Soldier : null;
            if (AiCore.IsUnityAlive(player) &&
                player.Pointer != myPtr)
            {
                string pFaction = lp.Faction;
                if (!string.IsNullOrEmpty(pFaction) && AiCore.AreSameSideFactions(myFaction, pFaction))
                {
                    if (CheckSingleFriendlyInCone(gunPos, fireDir, maxCheckDist, allowedConeDeg, corridorWidth, shooter, player, out sidestepDir))
                    {
                        blockingFriend = player;
                        return true;
                    }
                }
            }

            // Scan flat WorldSoldiers directly so squadmates, detached vehicle crewmen, remote Co-op human players,
            // and allied sub-factions are all protected with pure C# L1-cache spatial culling.
            AiCore.EnsureWorldSnapshot();
            int solCount = AiCore.WorldSoldierCount;
            if (solCount > 0)
            {
                IntPtr playerPtr = AiCore.IsUnityAlive(player) ? player.Pointer : IntPtr.Zero;
                float maxDistWithMarginSq = (maxCheckDist + 3.0f) * (maxCheckDist + 3.0f);
                var soldiers = AiCore.WorldSoldiers;

                for (int i = 0; i < solCount; i++)
                {
                    ref AiCore.SoldierSnapshot solSnap = ref soldiers[i];
                    if (solSnap.Ptr == myPtr || solSnap.Ptr == playerPtr)
                        continue;

                    // Pure C# L1-cache spatial cull BEFORE any string/IL2CPP boundary crossing
                    Vector3 approxDelta = AiCore.Vec3(solSnap.Pos.x - gunPos.x, (solSnap.Pos.y + 0.9f) - gunPos.y, solSnap.Pos.z - gunPos.z);
                    float approxSq = AiCore.VecSqrMag(in approxDelta);
                    if (approxSq > maxDistWithMarginSq || AiCore.VecDot(in approxDelta, in fireDir) <= -0.5f)
                        continue;

                    if (!AiCore.AreSameSideFactions(myFaction, solSnap.Faction))
                        continue;

                    Soldier f = solSnap.Ref;
                    if (!AiCore.IsUnityAlive(f) || !AiCore.IsAliveFast(f))
                        continue;

                    if (CheckSingleFriendlyInCone(gunPos, fireDir, maxCheckDist, allowedConeDeg, corridorWidth, shooter, f, out sidestepDir))
                    {
                        blockingFriend = f;
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsPointBlockingFireLine(
            Vector3 pt,
            Vector3 gunPos,
            Vector3 fireDir,
            float maxCheckDist,
            float allowedConeDeg,
            float corridorRange,
            float lateralRadius,
            bool allowBarrelOverlap)
        {
            Vector3 toGun = pt - gunPos;
            float forwardDist = Vector3.Dot(toGun, fireDir);
            float lateralDist = Vector3.Cross(fireDir, toGun).magnitude;

            if (allowBarrelOverlap && forwardDist >= -0.18f && forwardDist <= 0.10f && lateralDist <= 0.28f)
                return true;

            if (forwardDist <= 0.10f || forwardDist >= maxCheckDist)
                return false;

            if (forwardDist <= corridorRange && lateralDist <= lateralRadius)
                return true;

            float angle = Vector3.Angle(toGun, fireDir);
            return angle <= allowedConeDeg;
        }

        private static bool CheckSingleFriendlyInCone(
            Vector3 gunPos,
            Vector3 fireDir,
            float maxCheckDist,
            float allowedConeDeg,
            float corridorWidth,
            Soldier shooter,
            Soldier friend,
            out Vector3 sidestepDir)
        {
            sidestepDir = Vector3.zero;
            Vector3 friendPos = friend.GetCenterOfUnit();
            Vector3 toFriend = friendPos - gunPos;
            float distSq = toFriend.sqrMagnitude;
            if (distSq > (maxCheckDist + 1.0f) * (maxCheckDist + 1.0f))
                return false;

            float effCorridor = corridorWidth;
            float corridorRange = 8.0f;
            bool inGroundVehicle = false;
            if (friend.IsOnVehicle())
            {
                Vehicle fv = friend.GetCurrentVehicle();
                if (fv != null && fv.Pointer != IntPtr.Zero && !fv.IsAirVehicle())
                {
                    IntPtr shooterVehPtr = (shooter.IsOnVehicle() && shooter.GetCurrentVehicle() != null)
                        ? shooter.GetCurrentVehicle().Pointer
                        : IntPtr.Zero;
                    if (shooterVehPtr != fv.Pointer)
                    {
                        inGroundVehicle = true;
                        effCorridor = Mathf.Max(corridorWidth, 1.65f);
                        corridorRange = 14.0f;
                    }
                }
            }

            if (!inGroundVehicle && distSq < 0.02f)
                return false;

            // Check BOTH torso and helmet/headGearPos (with tight point-blank barrel overlap)
            // so a crouched teammate pressed next to the barrel cannot take point-blank fire to the helmet.
            bool torsoHit = IsPointBlockingFireLine(
                friendPos,
                gunPos,
                fireDir,
                maxCheckDist,
                allowedConeDeg,
                corridorRange,
                effCorridor,
                allowBarrelOverlap: false);

            bool headHit = false;
            Vector3 headPos = friendPos;
            if (!torsoHit)
            {
                Transform hg = friend.headGearPos;
                bool hasExplicitHeadBone = hg != null && hg.Pointer != IntPtr.Zero;
                headPos = hasExplicitHeadBone ? hg.position : (friendPos + Vector3.up * 0.42f);
                float headLateralRadius = Mathf.Max(0.42f, effCorridor * 0.72f);
                headHit = IsPointBlockingFireLine(
                    headPos,
                    gunPos,
                    fireDir,
                    maxCheckDist,
                    allowedConeDeg,
                    corridorRange,
                    headLateralRadius,
                    allowBarrelOverlap: hasExplicitHeadBone);
            }

            if (torsoHit || headHit)
            {
                Vector3 right = shooter.transform.right;
                Vector3 refVec = (torsoHit ? friendPos : headPos) - (gunPos - fireDir * 0.35f);
                float side = Vector3.Dot(refVec, right);
                sidestepDir = side >= 0f ? -right : right;
                return true;
            }
            return false;
        }

        private static void TryNudgeFriendlyOutOfFireCone(Soldier shooter, Soldier friend, Vector3 targetPos)
        {
            if (!AiCore.IsUnityAlive(shooter) ||
                !AiCore.IsUnityAlive(friend) ||
                !AiCore.IsLocallyOwnedBot(friend) ||
                friend.IsOnVehicle() ||
                friend.UsingBipod() ||
                friend.isInBodyAnimation ||
                friend.IsCharging())
            {
                return;
            }

            AiCore.SoldierFastHandles friendH = AiCore.GetOrCreateSoldierHandles(friend);
            AiCore.SoldierFastHandles shooterH = AiCore.GetOrCreateSoldierHandles(shooter);
            Transform friendTr = (friendH != null && AiCore.IsUnityAlive(friendH.Tr)) ? friendH.Tr : friend.transform;
            Transform shooterTr = (shooterH != null && AiCore.IsUnityAlive(shooterH.Tr)) ? shooterH.Tr : shooter.transform;
            if (!AiCore.IsUnityAlive(friendTr) || !AiCore.IsUnityAlive(shooterTr))
                return;

            Vector3 gunPos = shooter.GunPosition();
            Vector3 friendPos = AiCore.FastGetPosition(friendTr);
            Vector3 toFriend = AiCore.VecSub(in friendPos, in gunPos);
            toFriend.y = 0f;
            float distSq = AiCore.VecSqrMag(in toFriend);
            if (distSq > 14.0f * 14.0f || distSq < 0.04f)
                return;

            if (friendH == null)
                return;

            float now = AiCore.FastTime;
            if (now < friendH.Combat.NextFriendlyStepAsideTime)
                return;

            friendH.Combat.NextFriendlyStepAsideTime = now + 3.8f;

            SoldierAI friendAi = friend.aiController;
            bool hasFriendAi = AiCore.IsUnityAlive(friendAi);
            // If standing right in front of the shooter (<= 5.0m), duck into a crouch so the gunner can fire over them immediately
            if (distSq <= 5.0f * 5.0f && friend.m_pose == SoldierPose.Idle && hasFriendAi)
            {
                SetBotPose(friendAi, friend, SoldierPose.Crouch, priority: SoldierStancePriority.TacticalCoverOrCombat);
                friendH.Stance.CombatCrouchLockUntil = AiCore.Max(friendH.Stance.CombatCrouchLockUntil, now + 2.2f);
                friendH.Stance.NoProneUntil = AiCore.Max(friendH.Stance.NoProneUntil, now + 2.5f);
            }

            if (!hasFriendAi || friend.IsOnCover() || now < friendH.Stance.LocalCoverProtectedUntil || !AiCore.CanBotMoveAutonomously(friend))
                return;

            Vector3 fireDir = AiCore.VecSub(in targetPos, in gunPos);
            fireDir.y = 0f;
            fireDir = AiCore.VecSqrMag(in fireDir) > 0.001f ? AiCore.VecNorm(in fireDir) : AiCore.FastGetForward(shooterTr);
            Vector3 right = AiCore.Vec3(fireDir.z, 0f, -fireDir.x);
            float side = AiCore.VecDot(in toFriend, in right);
            Vector3 clearDir = side >= 0f ? right : AiCore.VecScale(in right, -1f);

            Transform friendRoot = AiCore.IsUnityAlive(friendH.RootTr) ? friendH.RootTr : friendTr.root;
            Vector3 rayOrigin = AiCore.VecAddScaled(in friendPos, in AiCore.VecUp, 0.5f);
            Vector3 stepDir = clearDir;
            if (AiCore.RaycastEnvironment(rayOrigin, stepDir, 2.0f, friendRoot, out _))
            {
                stepDir = AiCore.VecScale(in clearDir, -1f);
                if (AiCore.RaycastEnvironment(rayOrigin, stepDir, 2.0f, friendRoot, out _))
                    return;
            }

            if (!friendAi.IsMoving())
            {
                AiCore.MoveBotTowardPosition(friendAi, friend, AiCore.VecAddScaled(in friendPos, in stepDir, 1.85f), 0f, 0.95f);
                TrySayTacticalVoice(friend, friend.joinedSquad, VoiceManager.VoiceClip.watchYourFire, 0.05f);
            }
            else
            {
                Vector3 curDest = friendAi.MoveDestination;
                if (AiCore.VecDistSq(in curDest, in friendPos) <= 9.0f * 9.0f)
                {
                    if (friendAi.moveDirectlyToward_end > now)
                        friendAi.moveDirectlyToward_end = 0f;
                    friendAi.MoveDestination = AiCore.VecAddScaled(in curDest, in stepDir, 1.65f);
                    friendAi.UpdatePath();
                }
            }
        }

        private static bool TrySidestepFriendlyFireLane(
            SoldierAI ai,
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            Vector3 myPos,
            Vector3 targetPos,
            float dist,
            Vector3 preferredSidestepDir,
            Soldier blockingFriend,
            bool isOnBridge,
            bool targetIsVehicle,
            float now)
        {
            if (h == null ||
                !AiCore.IsUnityAlive(ai) ||
                !AiCore.IsUnityAlive(soldier) ||
                !AiCore.IsAliveFast(soldier) ||
                isOnBridge ||
                !AiCore.CanBotMoveAutonomously(soldier) ||
                !AiCore.IsUnityAlive(h.Tr))
            {
                return false;
            }

            Vector3 toTargetXZ = AiCore.Vec3(targetPos.x - myPos.x, 0f, targetPos.z - myPos.z);
            float toTgtSq = AiCore.VecSqrMag(in toTargetXZ);
            if (toTgtSq < 0.25f)
            {
                h.Combat.NextFFSidestepTime = now + 2.8f;
                return false;
            }
            Vector3 aimFlat = AiCore.VecScale(in toTargetXZ, 1f / AiCore.Sqrt(toTgtSq));

            Vector3 prefFlat = AiCore.Vec3(preferredSidestepDir.x, 0f, preferredSidestepDir.z);
            float prefSq = AiCore.VecSqrMag(in prefFlat);
            Vector3 prefDir;
            if (prefSq > 0.01f)
            {
                prefDir = AiCore.VecScale(in prefFlat, 1f / AiCore.Sqrt(prefSq));
            }
            else
            {
                Vector3 right = AiCore.Vec3(aimFlat.z, 0f, -aimFlat.x);
                prefDir = (AiCore.GetDeterministicHash(h.Ptr, 67) & 1) != 0
                    ? AiCore.VecScale(in right, -1f)
                    : right;
            }

            Transform myRoot = AiCore.IsUnityAlive(h.RootTr) ? h.RootTr : h.Tr.root;
            bool startIndoors = AiCore.HasLowCeilingOverhead(myPos, 5.5f);
            bool isOnCover = soldier.IsOnCover();
            bool inTrench = !startIndoors && IsPositionInRecessedTrench(myPos, myRoot);
            bool hasWater = AiCore.TryGetActiveWaterLevel(out float waterY);
            bool onDryGround = hasWater && myPos.y > waterY + 0.45f;
            int envMask = AiCore.GetSolidEnvironmentMask();

            bool hasFriendPos = AiCore.IsUnityAlive(blockingFriend) && AiCore.IsUnityAlive(blockingFriend.transform);
            Vector3 friendPos = hasFriendPos ? AiCore.FastGetPosition(blockingFriend.transform) : AiCore.VecZero;

            for (int dIdx = 0; dIdx < 2; dIdx++)
            {
                float stepDist = dIdx == 0 ? 1.35f : 1.95f;
                for (int side = 0; side < 2; side++)
                {
                    Vector3 sideDir = side == 0 ? prefDir : AiCore.VecScale(in prefDir, -1f);
                    if (AiCore.IsDirectionBlockedByEnvironment(AiCore.Vec3(myPos.x, myPos.y + 0.55f, myPos.z), sideDir, stepDist + 0.30f, myRoot) ||
                        AiCore.IsMovementBlockedByObstacle(AiCore.Vec3(myPos.x, myPos.y + 0.48f, myPos.z), sideDir, stepDist + 0.25f))
                    {
                        continue;
                    }

                    Vector3 groundProbe = AiCore.Vec3(myPos.x + sideDir.x * stepDist, myPos.y + 1.25f, myPos.z + sideDir.z * stepDist);
                    if (!Physics.Raycast(groundProbe, AiCore.VecDown, out RaycastHit gHit, 2.6f, envMask, QueryTriggerInteraction.Ignore))
                        continue;

                    if (gHit.m_Normal.y < 0.65f || AiCore.Abs(gHit.m_Point.y - myPos.y) > 0.95f)
                        continue;

                    Vector3 stepPos = gHit.m_Point;
                    if (onDryGround && stepPos.y <= waterY + 0.35f)
                        continue;
                    bool stepStaysIndoors = startIndoors && AiCore.HasLowCeilingOverhead(stepPos, 5.5f);
                    bool stepHasFrontCover = !startIndoors && IsPositionShelteredByFrontCover(stepPos, aimFlat, myRoot, 2.25f);
                    if (!CoverAndStancePolicy.ShouldAllowCoveredBotSidestep(
                            isOnCover,
                            inTrench,
                            startIndoors,
                            stepStaysIndoors,
                            stepHasFrontCover,
                            stepPos.y - myPos.y))
                    {
                        continue;
                    }

                    Vector3 newToTgt = AiCore.Vec3(targetPos.x - stepPos.x, 0f, targetPos.z - stepPos.z);
                    float newToTgtSq = AiCore.VecSqrMag(in newToTgt);
                    if (newToTgtSq < 0.04f)
                        continue;
                    Vector3 newDir = AiCore.VecScale(in newToTgt, 1f / AiCore.Sqrt(newToTgtSq));

                    if (hasFriendPos)
                    {
                        float fdx = stepPos.x - friendPos.x;
                        float fdz = stepPos.z - friendPos.z;
                        if (fdx * fdx + fdz * fdz < 0.95f * 0.95f)
                            continue;

                        Vector3 fDelta = AiCore.Vec3(friendPos.x - stepPos.x, 0f, friendPos.z - stepPos.z);
                        float forwardDot = AiCore.VecDot(in fDelta, in newDir);
                        if (forwardDot > 0f && forwardDot < dist)
                        {
                            float lateralAbs = AiCore.Abs(newDir.x * fDelta.z - newDir.z * fDelta.x);
                            if (lateralAbs < 0.85f)
                                continue;
                        }
                    }

                    float barrelH = CoverAndStancePolicy.GetBarrelHeightForPose(AiCore.ToInfantryPose(soldier.m_pose));
                    float checkD = AiCore.Min(2.4f, dist - 0.35f);
                    if (checkD > 0.35f &&
                        AiCore.IsDirectionBlockedByEnvironment(AiCore.Vec3(stepPos.x, stepPos.y + barrelH, stepPos.z), newDir, checkD, myRoot, targetIsVehicle))
                    {
                        continue;
                    }

                    h.Combat.FFBlockedSince = 0f;
                    h.Combat.NextFFSidestepTime = now + 4.5f;
                    h.Stance.LocalCoverProtectedUntil = AiCore.Max(h.Stance.LocalCoverProtectedUntil, now + 4.5f);

                    bool keepIndoorCover = startIndoors && soldier.IsOnCover() && stepDist <= 1.45f;
                    if (!keepIndoorCover && (soldier.IsOnCover() || soldier.HasDestinationAssigned))
                    {
                        DestinationWithoutCover sideDest = new DestinationWithoutCover(stepPos, SoldierPose.Crouch);
                        soldier.CoverPosition(sideDest.Cast<AiDestination>());
                        AiCore.InvalidateTargetDestinationCache(soldier);
                        h.Stance.NoCoverDestIsSheltered = true;
                    }
                    if (!keepIndoorCover)
                    {
                        Vector3 curMoveDest = ai.MoveDestination;
                        if (AiCore.VecDistSq(in curMoveDest, in myPos) <= 3.0f * 3.0f)
                        {
                            ai.MoveDestination = stepPos;
                        }
                    }

                    AiCore.MoveBotTowardPosition(ai, soldier, stepPos, 0.05f, 2.0f);
                    AntiStackNudges++;
                    return true;
                }
            }

            h.Combat.NextFFSidestepTime = now + 2.8f;
            return false;
        }

        // =====================================================================
        // Human Player Crosshair Awareness & Proactive Yield (SP & Co-op)
        // Runs a lightweight player-centric pass every 0.12s (~8.3 Hz):
        //  1) Friendly bots caught inside a player's active sightline immediately
        //     duck under iron sights/scopes (<= 9.5m) and sidestep ~2m clear
        //     (even vacating non-locked cover right in front of an ADS player).
        //  2) Moving friendly bots about to cross in front of an ADS/firing player
        //     detour 1.65m BEHIND the player's back (when <= 4.5m) or crouch low
        //     under the player's sightline (4.5m..7.2m) instead of walking upright
        //     across the crosshair.
        // =====================================================================
        private static bool TryGetSafeYieldPoint(
            Vector3 originPos,
            Transform ignoreRoot,
            bool isOnBridge,
            Vector3 candidateXZ,
            out Vector3 validatedPos)
        {
            validatedPos = originPos;
            Vector3 delta = candidateXZ - originPos;
            delta.y = 0f;
            float dist = delta.magnitude;
            if (dist < 0.25f)
                return false;

            Vector3 dir = delta / dist;
            if (AiCore.IsMovementBlockedByObstacle(originPos + Vector3.up * 0.48f, dir, dist + 0.25f))
                return false;

            if (isOnBridge)
                return AiCore.IsSafeBridgeDeckStep(originPos, candidateXZ, out validatedPos);

            int envMask = AiCore.GetSolidEnvironmentMask();
            Vector3 groundProbe = new Vector3(candidateXZ.x, originPos.y + 1.30f, candidateXZ.z);
            if (!Physics.Raycast(groundProbe, Vector3.down, out RaycastHit groundHit, 2.8f, envMask, QueryTriggerInteraction.Ignore))
                return false;

            if (groundHit.normal.y < 0.60f || Mathf.Abs(groundHit.point.y - originPos.y) > 1.25f)
                return false;

            validatedPos = groundHit.point;
            return true;
        }

        private static bool TryFindClearLateralYieldStep(
            Vector3 botPos,
            Transform botRoot,
            bool isOnBridge,
            Vector3 preferredSideDir,
            in AiCore.PlayerAimLane lane,
            float forwardDist,
            out Vector3 stepPos)
        {
            const float lateralDist = 2.05f;
            if (TryGetSafeYieldPoint(botPos, botRoot, isOnBridge, botPos + preferredSideDir * lateralDist, out stepPos))
                return true;

            if (TryGetSafeYieldPoint(botPos, botRoot, isOnBridge, botPos - preferredSideDir * lateralDist, out stepPos))
                return true;

            if (forwardDist <= 3.5f &&
                !AiCore.RaycastEnvironment(lane.FeetPos + Vector3.up * 0.70f, -lane.AimDirFlat, 1.75f, lane.RootTr, out _) &&
                TryGetSafeYieldPoint(botPos, botRoot, isOnBridge, lane.FeetPos - lane.AimDirFlat * 1.65f, out stepPos))
            {
                return true;
            }

            stepPos = botPos;
            return false;
        }

        public static void UpdateFriendlyPlayerCrosshairYield()
        {
            if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) ||
                !AiCore.IsHotEnabled(AiCore.HotFlag.EnableFriendlyFireAvoidance) ||
                Time.timeScale <= 0.01f)
            {
                return;
            }

            try
            {
                UpdateFriendlyPlayerCrosshairYieldCore();
            }
            catch { }
        }

        private static void UpdateFriendlyPlayerCrosshairYieldCore()
        {
            float now = Time.time;
            if (now < _nextPlayerCrosshairYieldPassTime && _nextPlayerCrosshairYieldPassTime - now <= 2.0f)
                return;

            if (AiCore.ShouldSkipBotCycleForNetworkPing())
                return;

            _nextPlayerCrosshairYieldPassTime = now + 0.12f;

            AiCore.EnsureWorldSnapshot();
            int sqCount = AiCore.WorldSquadCount;
            if (sqCount <= 0)
                return;

            AiCore.EnsurePlayerAimLanesUpdated();
            int laneCount = AiCore.ActivePlayerAimLaneCount;
            if (laneCount <= 0)
                return;

            var squads = AiCore.WorldSquads;
            var soldiers = AiCore.WorldSoldiers;
            bool checkBridges = AiCore.IsHotEnabled(AiCore.HotFlag.EnableBridgeCrossingDiscipline);

            for (int pIdx = 0; pIdx < laneCount; pIdx++)
            {
                ref AiCore.PlayerAimLane lane = ref AiCore.ActivePlayerAimLanes[pIdx];
                for (int s = 0; s < sqCount; s++)
                {
                    ref AiCore.SquadSnapshot sqSnap = ref squads[s];
                    if (sqSnap.UnitCount == 0 || sqSnap.RefOnPlane || !AiCore.AreSameSideFactions(lane.Faction, sqSnap.Faction))
                        continue;

                    Vector3 sqDelta = sqSnap.RefPos - lane.FeetPos;
                    if (sqDelta.x * sqDelta.x + sqDelta.z * sqDelta.z > 44.0f * 44.0f)
                        continue;

                    int end = sqSnap.UnitStartIndex + sqSnap.UnitCount;
                    for (int i = sqSnap.UnitStartIndex; i < end; i++)
                    {
                        ref AiCore.SoldierSnapshot uSnap = ref soldiers[i];
                        if (uSnap.IsPlayer || uSnap.IsOnVehicle || uSnap.HasSurrendered || uSnap.Ptr == lane.Ptr)
                            continue;

                        if (Mathf.Abs(uSnap.Pos.y - lane.FeetPos.y) > 4.50f)
                            continue;

                        float snapDx = uSnap.Pos.x - lane.AimOrigin.x;
                        float snapDz = uSnap.Pos.z - lane.AimOrigin.z;
                        if (snapDx * snapDx + snapDz * snapDz > 22.0f * 22.0f)
                            continue;

                        Soldier bot = uSnap.Ref;
                        if (ReferenceEquals(bot, null) || bot == null || bot.Pointer == IntPtr.Zero)
                            continue;

                        AiCore.SoldierFastHandles botH = uSnap.Handles ?? AiCore.GetOrCreateSoldierHandles(bot);
                        if (botH == null ||
                            (now < botH.Combat.NextFriendlyStepAsideTime && now >= botH.Combat.PlayerFireLaneHoldUntil) ||
                            !AiCore.IsLocallyOwnedBot(botH) ||
                            botH.Ai == null ||
                            botH.Tr == null ||
                            bot.IsOnVehicle() ||
                            bot.UsingBipod() ||
                            bot.IsBipodTransitioning() ||
                            bot.isInBodyAnimation ||
                            bot.IsCharging() ||
                            bot.HasSurrended() ||
                            bot.IsCarried() ||
                            bot.IsCarryingBody() ||
                            IsActivelyHealingTeammate(bot, out _))
                        {
                            continue;
                        }

                        SoldierAI botAi = botH.Ai;
                        IntPtr botPtr = botH.Ptr;
                        Vector3 botPos = botH.Tr.position;
                        if (Mathf.Abs(botPos.y - lane.FeetPos.y) > 4.50f)
                            continue;

                        float dx = botPos.x - lane.AimOrigin.x;
                        float dz = botPos.z - lane.AimOrigin.z;
                        float fwd = dx * lane.AimDirFlat.x + dz * lane.AimDirFlat.z;
                        float sLat = dx * lane.RightFlat.x + dz * lane.RightFlat.z;
                        float halfWidth = lane.HalfCorridorWidth + Mathf.Max(0f, fwd) * 0.035f;
                        float rayY = lane.AimOrigin.y + lane.AimDir3D.y * Mathf.Max(0f, fwd);

                        bool insideCorridor = (lane.IsAdsOrFiring || fwd <= 4.5f) &&
                                              fwd >= 0.30f &&
                                              fwd <= lane.MaxClearForward &&
                                              Mathf.Abs(sLat) <= halfWidth &&
                                              rayY <= botPos.y + 2.35f &&
                                              rayY >= botPos.y - 0.55f;

                        if (insideCorridor)
                        {
                            if (fwd > 1.0f)
                            {
                                float startSkip = Mathf.Min(0.55f, Mathf.Max(0f, fwd - 0.65f));
                                Vector3 rayStart = lane.AimOrigin + lane.AimDir3D * startSkip;
                                Vector3 toBotChest = (botPos + Vector3.up * 0.95f) - rayStart;
                                float chestDist = toBotChest.magnitude;
                                bool chestBlocked = chestDist > 0.35f &&
                                    AiCore.RaycastEnvironment(rayStart, toBotChest / chestDist, chestDist - 0.25f, lane.RootTr, out _);
                                if (chestBlocked)
                                {
                                    Vector3 toBotHead = (botPos + Vector3.up * 1.40f) - rayStart;
                                    float headDist = toBotHead.magnitude;
                                    bool headBlocked = headDist > 0.35f &&
                                        AiCore.RaycastEnvironment(rayStart, toBotHead / headDist, headDist - 0.25f, lane.RootTr, out _);
                                    if (headBlocked)
                                        continue;
                                }
                            }

                            bool isOnBridge = checkBridges && AiCore.IsOnBridgeOrNarrowCrossing(botPos);
                            bool wasMovingInCorridor = botAi.IsMoving();
                            bool yielded = false;

                            // Immediately drop head below standing/crouched player's sights within 9.5m
                            if (fwd <= 9.5f &&
                                !lane.IsProne &&
                                bot.m_pose == SoldierPose.Idle &&
                                AiCore.CanBotChangePoseAutonomously(bot))
                            {
                                SetBotPose(botAi, bot, SoldierPose.Crouch, true, priority: SoldierStancePriority.MovementOverrideOrVault);
                                botH.Stance.CombatCrouchLockUntil = now + 2.2f;
                                botH.Stance.NoProneUntil = now + 2.5f;
                                yielded = true;
                            }

                            if (AiCore.CanBotMoveAutonomously(bot))
                            {
                                Vector3 clearDir = Mathf.Abs(sLat) > 0.08f
                                    ? (sLat >= 0f ? lane.RightFlat : -lane.RightFlat)
                                    : (((AiCore.GetDeterministicHash(botPtr, 97) & 1) == 0) ? lane.RightFlat : -lane.RightFlat);

                                bool isMovingNow = botAi.IsMoving();
                                if (isMovingNow && fwd <= 4.5f)
                                {
                                    Vector3 toDest = botAi.MoveDestination - botPos;
                                    toDest.y = 0f;
                                    float destSideDot = Vector3.Dot(toDest, lane.RightFlat);
                                    Vector3 destSide = Mathf.Abs(destSideDot) > 0.1f
                                        ? (destSideDot >= 0f ? lane.RightFlat : -lane.RightFlat)
                                        : clearDir;
                                    Vector3 behindTarget = lane.FeetPos - lane.AimDirFlat * 1.65f + destSide * 1.05f;

                                    if (!AiCore.RaycastEnvironment(lane.FeetPos + Vector3.up * 0.70f, -lane.AimDirFlat, 1.75f, lane.RootTr, out _) &&
                                        TryGetSafeYieldPoint(botPos, botH.RootTr, isOnBridge, behindTarget, out Vector3 safeBehind))
                                    {
                                        AiCore.MoveBotTowardPosition(botAi, botAi.character, safeBehind, 0f, 1.15f);
                                        botH.Combat.NextFriendlyStepAsideTime = now + 1.85f;
                                        PlayerCrosshairYieldsCount++;
                                        FriendlyFirePrevented++;
                                        continue;
                                    }
                                }

                                if (TryFindClearLateralYieldStep(botPos, botH.RootTr, isOnBridge, clearDir, in lane, fwd, out Vector3 stepPos))
                                {
                                    if (!isMovingNow)
                                    {
                                        bool protectedNoCover = now < botH.Stance.LocalCoverProtectedUntil;
                                        bool canVacateCover = (!bot.IsOnCover() && !protectedNoCover) ||
                                                              (lane.IsAdsOrFiring &&
                                                               fwd <= 3.0f &&
                                                               !HasActiveGoapCoverLock(botPtr, now) &&
                                                               !IsActivelyHeadingToEmplacement(bot, now));
                                        if (canVacateCover)
                                        {
                                            if (bot.IsOnCover() || bot.HasDestinationAssigned)
                                            {
                                                DestinationWithoutCover yieldDest = new DestinationWithoutCover(stepPos, SoldierPose.Crouch);
                                                botH.Stance.LocalCoverProtectedUntil = now + 4.5f;
                                                bot.CoverPosition(yieldDest.Cast<AiDestination>());
                                                AiCore.InvalidateTargetDestinationCache(bot);
                                                botH.Stance.NoCoverDestIsSheltered = true;
                                            }
                                            AiCore.MoveBotTowardPosition(botAi, bot, stepPos, 0f, 0.95f);
                                            if (lane.IsAdsOrFiring && fwd <= 6.5f)
                                            {
                                                TrySayTacticalVoice(bot, bot.joinedSquad, VoiceManager.VoiceClip.watchYourFire, 0.04f);
                                            }
                                            yielded = true;
                                        }
                                    }
                                    else
                                    {
                                        if ((botAi.MoveDestination - botPos).sqrMagnitude <= 10.0f * 10.0f)
                                        {
                                            if (botAi.moveDirectlyToward_end > now)
                                                botAi.moveDirectlyToward_end = 0f;
                                            botAi.MoveDestination += (stepPos - botPos);
                                        }
                                        AiCore.MoveBotTowardPosition(botAi, bot, stepPos, 0f, 0.75f);
                                        yielded = true;
                                    }
                                }
                            }

                            if (yielded)
                            {
                                botH.Combat.NextFriendlyStepAsideTime = now + (wasMovingInCorridor
                                    ? (lane.IsActivelyFiringOrMounted ? 0.85f : 2.2f)
                                    : 3.5f);
                                PlayerCrosshairYieldsCount++;
                                FriendlyFirePrevented++;
                            }
                        }
                        else if ((lane.IsAdsOrFiring || lane.IsActivelyFiringOrMounted) &&
                                 (botAi.IsMoving() || now < botH.Combat.PlayerFireLaneHoldUntil) &&
                                 fwd >= -0.60f &&
                                 fwd <= (lane.IsActivelyFiringOrMounted ? 16.50f : 7.80f) &&
                                 Mathf.Abs(sLat) <= (lane.IsActivelyFiringOrMounted ? 5.00f : 4.20f))
                        {
                            // Moving bot outside the corridor: check if its immediate travel vector is about to cross the player's ADS sightline
                            Vector3 moveVec = botAi.dir;
                            moveVec.y = 0f;
                            Vector3 toDest = botAi.MoveDestination - botPos;
                            toDest.y = 0f;
                            float toDestMag = toDest.magnitude;
                            Vector3 moveDir;
                            float remainingDist;
                            if (moveVec.sqrMagnitude > 0.01f)
                            {
                                moveDir = moveVec.normalized;
                                remainingDist = toDestMag >= 0.40f ? toDestMag : 3.50f;
                            }
                            else if (toDestMag >= 0.80f)
                            {
                                moveDir = toDest / toDestMag;
                                remainingDist = toDestMag;
                            }
                            else
                            {
                                continue;
                            }

                            float lookLen = Mathf.Min(remainingDist, 5.50f);
                            Vector3 endPt = botPos + moveDir * lookLen;
                            float endDx = endPt.x - lane.AimOrigin.x;
                            float endDz = endPt.z - lane.AimOrigin.z;
                            float endFwd = endDx * lane.AimDirFlat.x + endDz * lane.AimDirFlat.z;
                            float endSLat = endDx * lane.RightFlat.x + endDz * lane.RightFlat.z;

                            bool crossesRay = (sLat * endSLat <= 0f) ||
                                              (Mathf.Abs(endSLat) <= lane.HalfCorridorWidth * 0.85f &&
                                               Mathf.Abs(endSLat) < Mathf.Abs(sLat) - 0.35f);
                            if (!crossesRay)
                                continue;

                            float t = Mathf.Clamp01(Mathf.Abs(sLat) / Mathf.Max(Mathf.Abs(sLat - endSLat), 0.01f));
                            float crossFwd = Mathf.Lerp(fwd, endFwd, t);
                            float crossFwdMax = lane.IsActivelyFiringOrMounted ? 16.00f : 7.20f;
                            if (crossFwd < 0.35f || crossFwd > crossFwdMax)
                                continue;

                            float crossRayY = lane.AimOrigin.y + lane.AimDir3D.y * crossFwd;
                            if (crossRayY > botPos.y + 2.35f || crossRayY < botPos.y - 0.55f)
                                continue;

                            if (crossFwd > 1.0f)
                            {
                                float startSkip = Mathf.Min(0.55f, Mathf.Max(0f, crossFwd - 0.55f));
                                Vector3 rayStart = lane.AimOrigin + lane.AimDir3D * startSkip;
                                float probeLen = crossFwd - startSkip - 0.20f;
                                if (probeLen > 0.25f &&
                                    AiCore.RaycastEnvironment(rayStart, lane.AimDir3D, probeLen, lane.RootTr, out _))
                                {
                                    continue;
                                }
                            }

                            bool isOnBridge = checkBridges && AiCore.IsOnBridgeOrNarrowCrossing(botPos);
                            bool passBehindOk = false;
                            if (crossFwd <= 4.50f && AiCore.CanBotMoveAutonomously(bot))
                            {
                                Vector3 destSide = (endSLat >= sLat) ? lane.RightFlat : -lane.RightFlat;
                                Vector3 passBehind = lane.FeetPos - lane.AimDirFlat * 1.65f + destSide * 1.05f;
                                if (!AiCore.RaycastEnvironment(lane.FeetPos + Vector3.up * 0.70f, -lane.AimDirFlat, 1.75f, lane.RootTr, out _) &&
                                    TryGetSafeYieldPoint(botPos, botH.RootTr, isOnBridge, passBehind, out Vector3 safeBehind))
                                {
                                    AiCore.MoveBotTowardPosition(botAi, botAi.character, safeBehind, 0f, 1.20f);
                                    botH.Combat.NextFriendlyStepAsideTime = now + 2.10f;
                                    botH.Combat.PlayerFireLaneHoldUntil = 0f;
                                    botH.Combat.PlayerFireLaneHoldStartedAt = 0f;
                                    PlayerCrosshairYieldsCount++;
                                    FriendlyFirePrevented++;
                                    passBehindOk = true;
                                }
                            }
                            if (passBehindOk)
                                continue;

                            if (CoverAndStancePolicy.ShouldHoldShortForPlayerFireLane(
                                    lane.IsActivelyFiringOrMounted,
                                    crossFwd,
                                    crossFwdMax,
                                    passBehindSucceeded: false,
                                    now,
                                    botH.Combat.PlayerFireLaneHoldStartedAt,
                                    botH.Combat.PlayerFireLaneHoldCooldownUntil))
                            {
                                if (botH.Combat.PlayerFireLaneHoldStartedAt <= 0f ||
                                    now - botH.Combat.PlayerFireLaneHoldStartedAt > 4.0f)
                                {
                                    botH.Combat.PlayerFireLaneHoldStartedAt = now;
                                }
                                botH.Combat.PlayerFireLaneHoldUntil = now + 0.55f;
                                if (botAi.IsMoving())
                                    botAi.Stop(false);
                                if (!lane.IsProne && bot.m_pose == SoldierPose.Idle && AiCore.CanBotChangePoseAutonomously(bot))
                                    SetBotPose(botAi, bot, SoldierPose.Crouch, true, priority: SoldierStancePriority.MovementOverrideOrVault);
                                botH.Combat.NextFriendlyStepAsideTime = now + 0.10f;
                                PlayerCrosshairYieldsCount++;
                                FriendlyFirePrevented++;
                                continue;
                            }

                            if (botH.Combat.PlayerFireLaneHoldStartedAt > 0f &&
                                now - botH.Combat.PlayerFireLaneHoldStartedAt >= 2.5f)
                            {
                                botH.Combat.PlayerFireLaneHoldStartedAt = 0f;
                                botH.Combat.PlayerFireLaneHoldUntil = 0f;
                                botH.Combat.PlayerFireLaneHoldCooldownUntil = now + 3.0f;
                            }

                            if (!lane.IsProne && AiCore.CanBotChangePoseAutonomously(bot))
                            {
                                SetBotPose(botAi, bot, SoldierPose.Crouch, true, priority: SoldierStancePriority.MovementOverrideOrVault);
                                botH.Stance.CombatCrouchLockUntil = now + 2.0f;
                                botH.Stance.NoProneUntil = now + 2.5f;
                                botH.Combat.NextFriendlyStepAsideTime = now + 1.60f;
                                PlayerCrosshairYieldsCount++;
                                FriendlyFirePrevented++;
                            }
                        }
                    }
                }
            }
        }

        private static bool TryGetAntiStackPush(
            Soldier shooter,
            AiCore.SoldierFastHandles h,
            Vector3 myPos,
            out Vector3 pushDir,
            out float pushDist,
            out bool isIndoors)
        {
            pushDir = AiCore.VecZero;
            pushDist = 0f;
            isIndoors = false;

            float configuredSpace = VisionConfig.MinFriendlySpacingMeters.Value;
            if (configuredSpace <= 0.2f || shooter == null || h == null)
                return false;

            float outerSpace = AiCore.Clamp(configuredSpace, 0.5f, 3.2f);
            if (GetPersonality(shooter) == SoldierPersonality.Assaulter_Skirmisher)
                outerSpace = AiCore.Min(outerSpace * 1.15f, 3.5f);

            float outerSpaceSq = outerSpace * outerSpace;
            float effectiveSpace = outerSpace;
            float effectiveSpaceSq = outerSpaceSq;
            bool checkedIndoors = false;

            IntPtr myPtr = h.Ptr;
            string myFaction = AiCore.GetCachedFaction(h, AiCore.FastTime);

            AiCore.EnsureWorldSnapshot();
            int wCount = AiCore.WorldSoldierCount;
            Vector3 accum = AiCore.VecZero;
            float nearestDist = float.MaxValue;
            int crowdCount = 0;

            for (int i = 0; i < wCount; i++)
            {
                ref AiCore.SoldierSnapshot s = ref AiCore.WorldSoldiers[i];
                if (s.Ptr == IntPtr.Zero || s.Ptr == myPtr || s.IsOnVehicle || s.HasSurrendered || s.IsInjured)
                    continue;

                if (!AiCore.AreSameSideFactions(myFaction, s.Faction))
                    continue;

                if (AiCore.Abs(s.Pos.y - myPos.y) > 1.8f)
                    continue;

                Vector3 diff = AiCore.Vec3(myPos.x - s.Pos.x, 0f, myPos.z - s.Pos.z);
                float dSq = AiCore.VecSqrMag(in diff);
                if (dSq >= outerSpaceSq)
                    continue;

                if (!checkedIndoors)
                {
                    checkedIndoors = true;
                    isIndoors = AiCore.HasLowCeilingOverhead(myPos, 5.5f);
                    effectiveSpace = isIndoors ? AiCore.Min(outerSpace, 1.35f) : outerSpace;
                    effectiveSpaceSq = effectiveSpace * effectiveSpace;
                }

                if (dSq >= effectiveSpaceSq)
                    continue;

                // Deterministic tiebreaker so only one overlapping bot steps aside; bots always yield to human players.
                if (!s.IsPlayer && myPtr.ToInt64() < s.Ptr.ToInt64())
                    continue;

                float d = AiCore.Sqrt(dSq);
                Vector3 away;
                if (d > 0.05f)
                {
                    away = AiCore.VecScale(in diff, 1f / d);
                }
                else
                {
                    Vector3 trRight = AiCore.FastGetRight(h.Tr);
                    away = (myPtr.ToInt64() & 1) == 0 ? trRight : AiCore.VecScale(in trRight, -1f);
                }
                float weight = (effectiveSpace - d) / AiCore.Max(0.25f, effectiveSpace);
                float mult = 0.35f + weight;
                accum.x += away.x * mult;
                accum.z += away.z * mult;
                if (d < nearestDist)
                    nearestDist = d;
                crowdCount++;
            }

            if (wCount == 0)
            {
                Soldier player = Soldier.CurrentControlledSoldierOrNull();
                if (AiCore.IsUnityAlive(player) &&
                    AiCore.IsAliveFast(player) &&
                    player.Pointer != myPtr &&
                    AiCore.AreSameSideFactions(myFaction, player.faction) &&
                    !AiCore.IsOnVehicleFast(player) &&
                    AiCore.IsUnityAlive(player.transform))
                {
                    Vector3 pPos = AiCore.FastGetPosition(player.transform);
                    if (AiCore.Abs(pPos.y - myPos.y) <= 1.8f)
                    {
                        Vector3 diff = AiCore.Vec3(myPos.x - pPos.x, 0f, myPos.z - pPos.z);
                        float dSq = AiCore.VecSqrMag(in diff);
                        if (dSq < outerSpaceSq)
                        {
                            if (!checkedIndoors)
                            {
                                checkedIndoors = true;
                                isIndoors = AiCore.HasLowCeilingOverhead(myPos, 5.5f);
                                effectiveSpace = isIndoors ? AiCore.Min(outerSpace, 1.35f) : outerSpace;
                                effectiveSpaceSq = effectiveSpace * effectiveSpace;
                            }

                            if (dSq < effectiveSpaceSq)
                            {
                                float d = AiCore.Sqrt(dSq);
                                Vector3 away = d > 0.05f ? AiCore.VecScale(in diff, 1f / d) : AiCore.FastGetRight(h.Tr);
                                accum.x += away.x;
                                accum.z += away.z;
                                nearestDist = d;
                                crowdCount = 1;
                            }
                        }
                    }
                }
            }

            float accumSq = AiCore.VecSqrMag(in accum);
            if (crowdCount == 0 || accumSq < 0.0004f)
                return false;

            pushDir = AiCore.VecScale(in accum, 1f / MathF.Sqrt(accumSq));
            pushDist = AiCore.Clamp((effectiveSpace - nearestDist) + 0.50f, 1.15f, 2.35f);
            return true;
        }

        private static bool TryApplyAntiStackSpacingStep(
            SoldierAI ai,
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            Vector3 myPos,
            bool isOnBridge,
            float now,
            float missCooldown)
        {
            if (!ModCompat.IsEnabled(VisionConfig.EnableAntiStacking, CompatYieldFlags.AntiStacking) ||
                ReferenceEquals(ai, null) ||
                ReferenceEquals(soldier, null) ||
                h == null ||
                AiCore.IsMovingFast(h, ai, now) ||
                isOnBridge ||
                soldier.m_pose == SoldierPose.Prone ||
                AiCore.IsOnVehicleFast(soldier) ||
                AiCore.IsOnCoverFast(h) ||
                soldier.IsTowardWall() ||
                AiCore.UsingBipodFast(soldier) ||
                soldier.isBleeding ||
                soldier.isInBodyAnimation ||
                !AiCore.CanBotMoveAutonomously(soldier))
            {
                return false;
            }

            if (now < h.Combat.NextAntiStackTime)
                return false;

            h.Combat.NextAntiStackTime = now + missCooldown;
            if (!TryGetAntiStackPush(soldier, h, myPos, out Vector3 pushDir, out float pushDist, out bool isIndoors))
                return false;

            Vector3 pushTarget = AiCore.VecAddScaled(in myPos, in pushDir, pushDist);
            if (!AiCore.IsMovementBlockedByObstacle(AiCore.VecAddScaled(in myPos, in AiCore.VecUp, 0.48f), pushDir, pushDist + 0.30f) &&
                Physics.Raycast(AiCore.VecAddScaled(in pushTarget, in AiCore.VecUp, 0.90f), AiCore.VecDown, out RaycastHit gHit, 2.2f, AiCore.GetSolidEnvironmentMask(), QueryTriggerInteraction.Ignore) &&
                gHit.normal.y >= 0.65f &&
                AiCore.Abs(gHit.point.y - myPos.y) <= 0.95f &&
                (!isIndoors || AiCore.HasLowCeilingOverhead(gHit.point, 5.5f)))
            {
                ai.MoveDirectlyToward(gHit.point, 0.85f);
                h.Combat.NextAntiStackTime = now + 8.0f;
                AntiStackNudges++;
                return true;
            }

            return false;
        }
    }
}
