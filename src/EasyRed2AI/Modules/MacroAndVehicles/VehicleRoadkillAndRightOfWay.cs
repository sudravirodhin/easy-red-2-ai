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
        // =====================================================================
        // Friendly Infantry Right-of-Way & Anti-Roadkill
        // =====================================================================
        private static readonly HashSet<IntPtr> _nonSoldierTriggerColliders = new HashSet<IntPtr>(256);
        private static readonly Dictionary<IntPtr, Soldier> _soldierTriggerColliders = new Dictionary<IntPtr, Soldier>(256);

        internal static void ClearVehicleRoadkillCaches()
        {
            _nonSoldierTriggerColliders.Clear();
            _soldierTriggerColliders.Clear();
        }

        private static bool TryGetColliderLocalBox(Collider c, out Vector3 center, out Vector3 ext)
        {
            BoxCollider box = c.TryCast<BoxCollider>();
            if (box != null)
            {
                center = box.center;
                ext = box.size * 0.5f;
                return true;
            }

            MeshCollider meshCol = c.TryCast<MeshCollider>();
            if (meshCol != null)
            {
                Mesh sm = meshCol.sharedMesh;
                if (sm != null && sm.Pointer != IntPtr.Zero)
                {
                    Bounds mb = sm.bounds;
                    center = mb.center;
                    ext = mb.extents;
                    return true;
                }
                center = Vector3.zero;
                ext = Vector3.zero;
                return false;
            }

            CapsuleCollider cap = c.TryCast<CapsuleCollider>();
            if (cap != null)
            {
                float r = cap.radius;
                float hh = Mathf.Max(r, cap.height * 0.5f);
                center = cap.center;
                if (cap.direction == 0)
                    ext = new Vector3(hh, r, r);
                else if (cap.direction == 2)
                    ext = new Vector3(r, r, hh);
                else
                    ext = new Vector3(r, hh, r);
                return true;
            }

            SphereCollider sph = c.TryCast<SphereCollider>();
            if (sph != null)
            {
                float r = sph.radius;
                center = sph.center;
                ext = new Vector3(r, r, r);
                return true;
            }

            center = Vector3.zero;
            ext = Vector3.zero;
            return false;
        }

        /// <summary>
        /// Computes and caches rotation-invariant vehicle-local hull OBB
        /// (halfWidth, halfLength, localCenterX, localCenterZ), combining wheel bounds
        /// with non-turret low-hull solid colliders so truck hoods, bumpers, and cargo beds
        /// (plus off-center vehicle pivots) are accurately covered without including elevated gun barrels.
        /// </summary>
        internal static Vector4 GetCachedVehicleLocalHullObb(Vehicle veh)
        {
            Vector4 fallback = new Vector4(1.65f, 3.10f, 0f, 0f);
            if (veh == null || veh.Pointer == IntPtr.Zero)
                return fallback;

            AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(veh);
            if (vh != null && vh.HasCachedExtents)
                return vh.CachedExtents;

            bool hasBounds = false;
            float minX = 0f, maxX = 0f, minZ = 0f, maxZ = 0f;
            try
            {
                VehicleWithWheels wheeled = veh.TryCast<VehicleWithWheels>();
                if (wheeled != null)
                {
                    Bounds wb = wheeled.CalculateVehicleLocalBounds();
                    if (wb.extents.x > 0.05f || wb.extents.z > 0.05f)
                    {
                        minX = wb.center.x - wb.extents.x;
                        maxX = wb.center.x + wb.extents.x;
                        minZ = wb.center.z - wb.extents.z;
                        maxZ = wb.center.z + wb.extents.z;
                        hasBounds = true;
                    }
                }

                Transform vehTr = veh.transform;
                Collider[] solidCols = vehTr != null ? GetCachedVehicleSolidColliders(veh) : null;
                if (solidCols != null)
                {
                    for (int i = 0; i < solidCols.Length; i++)
                    {
                        Collider c = solidCols[i];
                        if (c == null || c.Pointer == IntPtr.Zero || !c.enabled)
                            continue;

                        // Exclude turrets/cannon barrels so elevated tank barrels do not protrude into ground roadkill OBB
                        if (c.GetComponentInParent<Turret>() != null)
                            continue;

                        if (!TryGetColliderLocalBox(c, out Vector3 cCenter, out Vector3 cExt))
                            continue;

                        Transform ct = c.transform;
                        if (ct == null)
                            continue;

                        float cMinX = float.MaxValue, cMaxX = float.MinValue;
                        float cMinY = float.MaxValue, cMaxY = float.MinValue;
                        float cMinZ = float.MaxValue, cMaxZ = float.MinValue;

                        for (int cornerIdx = 0; cornerIdx < 8; cornerIdx++)
                        {
                            float sx = (cornerIdx & 1) == 0 ? -cExt.x : cExt.x;
                            float sy = (cornerIdx & 2) == 0 ? -cExt.y : cExt.y;
                            float sz = (cornerIdx & 4) == 0 ? -cExt.z : cExt.z;
                            Vector3 vLocal = vehTr.InverseTransformPoint(
                                ct.TransformPoint(new Vector3(cCenter.x + sx, cCenter.y + sy, cCenter.z + sz)));

                            if (vLocal.x < cMinX) cMinX = vLocal.x;
                            if (vLocal.x > cMaxX) cMaxX = vLocal.x;
                            if (vLocal.y < cMinY) cMinY = vLocal.y;
                            if (vLocal.y > cMaxY) cMaxY = vLocal.y;
                            if (vLocal.z < cMinZ) cMinZ = vLocal.z;
                            if (vLocal.z > cMaxZ) cMaxZ = vLocal.z;
                        }

                        if (cMinY <= 1.55f && cMaxY >= -0.50f &&
                            (cMaxX - cMinX) <= 6.0f && (cMaxZ - cMinZ) <= 13.0f)
                        {
                            if (!hasBounds)
                            {
                                minX = cMinX; maxX = cMaxX;
                                minZ = cMinZ; maxZ = cMaxZ;
                                hasBounds = true;
                            }
                            else
                            {
                                if (cMinX < minX) minX = cMinX;
                                if (cMaxX > maxX) maxX = cMaxX;
                                if (cMinZ < minZ) minZ = cMinZ;
                                if (cMaxZ > maxZ) maxZ = cMaxZ;
                            }
                        }
                    }
                }
            }
            catch { }

            Vector4 obb = hasBounds
                ? new Vector4(
                    Mathf.Clamp((maxX - minX) * 0.5f, 1.15f, 2.55f),
                    Mathf.Clamp((maxZ - minZ) * 0.5f, 2.05f, 5.60f),
                    Mathf.Clamp((minX + maxX) * 0.5f, -0.60f, 0.60f),
                    Mathf.Clamp((minZ + maxZ) * 0.5f, -2.20f, 2.20f))
                : fallback;

            if (vh != null)
            {
                vh.HasCachedExtents = true;
                vh.CachedExtents = obb;
            }
            return obb;
        }

        private static Vector2 GetCachedVehicleHalfExtents(Vehicle veh)
        {
            Vector4 obb = GetCachedVehicleLocalHullObb(veh);
            return new Vector2(obb.x, obb.y);
        }

        private static bool TryRecordFriendlyYieldOrSave(AiCore.VehicleFastHandles vh, float now)
        {
            if (vh != null && now < vh.NextFriendlyYieldCountTime)
                return false;

            if (vh != null)
                vh.NextFriendlyYieldCountTime = now + 4.5f;
            FriendlyRoadkillsPreventedCount++;
            return AiCore.IsHotEnabled(AiCore.HotFlag.DebugLogging);
        }

        private static Collider[] GetCachedVehicleSolidColliders(Vehicle veh)
        {
            if (veh == null || veh.Pointer == IntPtr.Zero)
                return Array.Empty<Collider>();

            IntPtr vehPtr = veh.Pointer;
            if (_cachedVehicleSolidColliders.TryGetValue(vehPtr, out Collider[] cached))
                return cached;

            Collider[] solid = Array.Empty<Collider>();
            try
            {
                var rawCols = veh.GetComponentsInChildren<Collider>(false);
                if (rawCols != null && rawCols.Length > 0)
                {
                    var list = new List<Collider>(Mathf.Min(rawCols.Length, 16));
                    for (int i = 0; i < rawCols.Length; i++)
                    {
                        Collider c = rawCols[i];
                        if (c == null || c.Pointer == IntPtr.Zero || c.isTrigger)
                            continue;
                        if (c.TryCast<BoxCollider>() == null &&
                            c.TryCast<MeshCollider>() == null &&
                            c.TryCast<CapsuleCollider>() == null &&
                            c.TryCast<SphereCollider>() == null)
                        {
                            continue;
                        }
                        list.Add(c);
                    }
                    if (list.Count > 0)
                        solid = list.ToArray();
                }
            }
            catch { }

            _cachedVehicleSolidColliders[vehPtr] = solid;
            return solid;
        }

        private static void TemporarilyIgnoreFriendlyVehicleCollision(Soldier s, Vehicle veh, float restoreTime)
        {
            if (s == null || veh == null || s.Pointer == IntPtr.Zero || veh.Pointer == IntPtr.Zero)
                return;

            CharacterController cc = s.m_controller;
            if (cc == null || cc.Pointer == IntPtr.Zero || !cc.enabled)
                return;

            Collider[] hullCols = GetCachedVehicleSolidColliders(veh);
            if (hullCols == null || hullCols.Length == 0)
                return;

            long ccHash = cc.Pointer.ToInt64();
            for (int i = 0; i < hullCols.Length; i++)
            {
                Collider vc = hullCols[i];
                if (vc == null || vc.Pointer == IntPtr.Zero)
                    continue;

                long pairKey = (ccHash * 397L) ^ vc.Pointer.ToInt64();
                if (_ignoredFriendlyCollisionPairs.Contains(pairKey))
                {
                    for (int j = 0; j < _ignoredFriendlyVehicleCollisions.Count; j++)
                    {
                        if (_ignoredFriendlyVehicleCollisions[j].PairKey == pairKey)
                        {
                            var existing = _ignoredFriendlyVehicleCollisions[j];
                            if (restoreTime > existing.RestoreTime)
                            {
                                existing.RestoreTime = restoreTime;
                                _ignoredFriendlyVehicleCollisions[j] = existing;
                            }
                            break;
                        }
                    }
                    continue;
                }

                try
                {
                    Physics.IgnoreCollision(cc, vc, true);
                    _ignoredFriendlyCollisionPairs.Add(pairKey);
                    _ignoredFriendlyVehicleCollisions.Add(new IgnoredFriendlyVehicleCollisionEntry
                    {
                        Controller = cc,
                        VehCollider = vc,
                        PairKey = pairKey,
                        RestoreTime = restoreTime
                    });
                }
                catch { }
            }
        }

        public static void UpdateFriendlyVehicleCollisionRestores()
        {
            if (_ignoredFriendlyVehicleCollisions.Count == 0)
                return;

            float now = Time.time;
            if (now < _nextIgnoredVehicleCollisionSweepTime && _nextIgnoredVehicleCollisionSweepTime - now <= 2.0f)
                return;

            _nextIgnoredVehicleCollisionSweepTime = now + 0.35f;

            for (int i = _ignoredFriendlyVehicleCollisions.Count - 1; i >= 0; i--)
            {
                var entry = _ignoredFriendlyVehicleCollisions[i];
                if (now < entry.RestoreTime)
                    continue;

                _ignoredFriendlyCollisionPairs.Remove(entry.PairKey);
                int last = _ignoredFriendlyVehicleCollisions.Count - 1;
                _ignoredFriendlyVehicleCollisions[i] = _ignoredFriendlyVehicleCollisions[last];
                _ignoredFriendlyVehicleCollisions.RemoveAt(last);

                try
                {
                    if (entry.Controller != null && entry.Controller.Pointer != IntPtr.Zero &&
                        entry.VehCollider != null && entry.VehCollider.Pointer != IntPtr.Zero)
                    {
                        Physics.IgnoreCollision(entry.Controller, entry.VehCollider, false);
                    }
                }
                catch { }
            }
        }

        internal static void UpdatePlayerVehicleInfantryEvacuation()
        {
            if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || !AiCore.IsHotEnabled(AiCore.HotFlag.FriendlyVehicleRightOfWay) || Time.timeScale <= 0.01f)
                return;

            float now = Time.time;
            AiCore.EnsureVehicleDangerCorridorsUpdated(now);
            int corrCount = AiCore.ActiveVehicleDangerCorridorCount;
            if (corrCount <= 0)
                return;

            bool worldSnapEnsured = false;
            for (int i = 0; i < corrCount; i++)
            {
                ref AiCore.VehicleDangerCorridor c = ref AiCore.ActiveVehicleDangerCorridors[i];
                if (!c.IsPlayerDriven || c.Ref == null || c.Ref.Pointer == IntPtr.Zero || string.IsNullOrEmpty(c.Faction))
                    continue;

                AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(c.Ref);
                if (vh == null || now < vh.NextPlayerPedestrianSweepTime)
                    continue;

                vh.NextPlayerPedestrianSweepTime = now + 0.18f;
                if (!worldSnapEnsured)
                {
                    AiCore.EnsureWorldSnapshot();
                    worldSnapEnsured = true;
                }

                bool dummyPlayer = false;
                bool dummyAi = false;
                float minBrakeFwd = Mathf.Max(0.25f, c.HalfLength * 0.20f);
                float brakeHalfWidth = c.HalfWidth + 0.85f;

                Squad crewSquad = c.Ref.GetSquadInside();
                if (crewSquad != null && crewSquad.units != null)
                {
                    var crewUnits = crewSquad.units;
                    int crewCount = crewUnits.Count;
                    for (int u = 0; u < crewCount; u++)
                    {
                        EvaluateFriendlySoldierInVehicleCorridor(
                            crewUnits[u], c.Ref, c.Faction, c.HullCenter, c.TravelDirFlat, c.RightFlat,
                            c.HalfWidth, c.MinFwd, minBrakeFwd, c.MaxFwd, c.MaxFwd, c.MaxFwd, c.CorridorHalfWidth, brakeHalfWidth, brakeHalfWidth,
                            now, ref dummyPlayer, ref dummyAi);
                    }
                }

                int sqCount = AiCore.WorldSquadCount;
                if (sqCount <= 0)
                    continue;

                IntPtr crewSqPtr = crewSquad != null ? crewSquad.Pointer : IntPtr.Zero;
                var squads = AiCore.WorldSquads;
                var soldiers = AiCore.WorldSoldiers;
                for (int s = 0; s < sqCount; s++)
                {
                    ref AiCore.SquadSnapshot sqSnap = ref squads[s];
                    if (sqSnap.Ptr == crewSqPtr || sqSnap.UnitCount == 0 || string.IsNullOrEmpty(sqSnap.Faction))
                        continue;

                    if (!AiCore.AreSameSideFactions(c.Faction, sqSnap.Faction))
                        continue;

                    if ((sqSnap.RefPos - c.HullCenter).sqrMagnitude > 48f * 48f)
                        continue;

                    int uEnd = sqSnap.UnitStartIndex + sqSnap.UnitCount;
                    for (int u = sqSnap.UnitStartIndex; u < uEnd; u++)
                    {
                        Soldier f = soldiers[u].Ref;
                        if (f != null)
                        {
                            EvaluateFriendlySoldierInVehicleCorridor(
                                f, c.Ref, c.Faction, c.HullCenter, c.TravelDirFlat, c.RightFlat,
                                c.HalfWidth, c.MinFwd, minBrakeFwd, c.MaxFwd, c.MaxFwd, c.MaxFwd, c.CorridorHalfWidth, brakeHalfWidth, brakeHalfWidth,
                                now, ref dummyPlayer, ref dummyAi);
                        }
                    }
                }
            }
        }

        internal static bool TryEvadeFriendlyVehicleCorridor(
            Soldier s,
            SoldierAI sAi,
            AiCore.SoldierFastHandles sHandles,
            Vehicle veh,
            Vector3 hullCenter,
            Vector3 travelDir,
            Vector3 vehRight,
            float halfWidth,
            float now,
            bool ignoreHullCollision)
        {
            if (sHandles == null || sHandles.Tr == null || s == null || !s.IsAI() || !AiCore.IsLocallyOwnedBot(sHandles) || AiCore.IsSoldierInVehicleOrTransition(s))
                return false;

            if (IsBotActivelyBoardingOrRepairingVehicle(s, veh))
            {
                s.DisableHitByVehicleFor(2.0f);
                return false;
            }

            s.DisableHitByVehicleFor(2.0f);
            if (ignoreHullCollision && veh != null)
            {
                TemporarilyIgnoreFriendlyVehicleCollision(s, veh, now + 1.85f);
            }

            if ((sHandles.MoveOverride.Kind == AiCore.BotMoveOverrideKind.GrenadeReflex && now < sHandles.MoveOverride.ExpireTime) ||
                s.isInBodyAnimation ||
                (s.Params != null && !s.Params.canMove))
            {
                return false;
            }

            if (s.UsingBipod())
                s.UndeployBipodNow();

            sHandles.Stance.NoProneUntil = Mathf.Max(sHandles.Stance.NoProneUntil, now + 2.5f);
            if (s.IsOnCover() || sHandles.Stance.LocalCoverProtectedUntil > now || sHandles.Stance.CoverSettledUntil > now)
            {
                sHandles.Stance.LocalCoverProtectedUntil = 0f;
                sHandles.Stance.CoverSettledUntil = 0f;
                sHandles.Stance.SettledCoverPtr = IntPtr.Zero;
                sHandles.Goap.Plan.LockUnitCoverChange = false;
                if (s.IsOnCover())
                    s.CoverPosition(null);
            }

            if (s.m_pose == SoldierPose.Prone)
            {
                SetBotPose(sAi, s, SoldierPose.Idle, forceImmediate: true, priority: SoldierStancePriority.EmergencyReflex);
            }

            if (sHandles.MoveOverride.Kind == AiCore.BotMoveOverrideKind.VehicleEvade &&
                now < sHandles.MoveOverride.ExpireTime &&
                now < sHandles.Combat.NextFriendlyStepAsideTime)
            {
                if (!ReferenceEquals(sAi, null) && sAi != null &&
                    !AiCore.IsDirectSegmentBlockedByWall(sHandles.Tr.position, sHandles.MoveOverride.Dest, out _, ignoreVehicleObstacles: true))
                {
                    sAi.MoveDirectlyToward(sHandles.MoveOverride.Dest, 1.55f);
                }
                return true;
            }

            if (now < sHandles.Combat.NextFriendlyStepAsideTime)
                return false;

            Vector3 sPos = sHandles.Tr.position;
            Vector3 delta = sPos - hullCenter;
            float latSigned = Vector3.Dot(delta, vehRight);
            float sideSign = latSigned >= 0f ? 1f : -1f;
            float neededLat = Mathf.Max(2.2f, (halfWidth + 2.65f) - Mathf.Abs(latSigned));
            int solidMask = AiCore.GetSolidEnvironmentMask();
            Transform sRoot = sHandles.RootTr;
            bool onBridge = AiCore.IsHotEnabled(AiCore.HotFlag.EnableBridgeCrossingDiscipline) && AiCore.IsOnBridgeOrNarrowCrossing(sPos);

            Vector3 candidatePos = Vector3.zero;
            bool primaryValid = false;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                Vector3 sideDir = vehRight * (attempt == 1 ? -sideSign : sideSign);
                Vector3 cand = attempt == 2
                    ? (sPos + (sideDir * 0.85f + travelDir * 0.52f) * neededLat)
                    : (sPos + sideDir * neededLat + travelDir * 0.70f);
                Vector3 rayDir = cand - sPos;
                rayDir.y = 0f;
                float rayDist = Mathf.Max(1.0f, rayDir.magnitude);
                if (rayDist > 0.001f)
                    rayDir /= rayDist;

                bool blockedBySolidEnv =
                    AiCore.RaycastEnvironment(sPos + Vector3.up * 0.75f, rayDir, Mathf.Min(rayDist, 3.2f), sRoot, out RaycastHit evadeEnvHit) &&
                    !AiCore.IsVehicleCollider(evadeEnvHit.collider);
                if (!blockedBySolidEnv &&
                    Physics.Raycast(cand + Vector3.up * 0.85f, Vector3.down, out RaycastHit groundHit, 2.65f, solidMask, QueryTriggerInteraction.Ignore) &&
                    !AiCore.IsVehicleCollider(groundHit.collider))
                {
                    cand.y = groundHit.point.y;
                    if (!onBridge || AiCore.IsSafeBridgeDeckStep(sPos, cand, out cand))
                    {
                        candidatePos = cand;
                        primaryValid = true;
                        break;
                    }
                }
            }

            sHandles.Combat.NextFriendlyStepAsideTime = now + 0.85f;
            if (!primaryValid)
                return false;

            if (ReferenceEquals(sAi, null) || sAi == null)
                sAi = sHandles.Ai ?? s.aiController;
            if (ReferenceEquals(sAi, null) || sAi == null)
                return false;

            AiCore.SetBotMoveOverride(sHandles, AiCore.BotMoveOverrideKind.VehicleEvade, candidatePos, now + 1.85f);
            if ((candidatePos - sPos).sqrMagnitude <= 4.4f * 4.4f &&
                !AiCore.IsDirectSegmentBlockedByWall(sPos, candidatePos, out _, ignoreVehicleObstacles: true))
            {
                sAi.MoveDirectlyToward(candidatePos, 1.55f);
            }
            else
            {
                AiCore.SetBotMoveDestinationAndRefreshPath(sAi, candidatePos, 0.25f);
            }
            return true;
        }

        private static void EvaluateFriendlySoldierInVehicleCorridor(
            Soldier s,
            Vehicle veh,
            string vehFaction,
            Vector3 vehPos,
            Vector3 travelDir,
            Vector3 vehRight,
            float halfWidth,
            float minStepAsideFwd,
            float minBrakeFwd,
            float maxStepAsideFwd,
            float maxPlayerBrakeFwd,
            float maxAiBrakeFwd,
            float stepAsideHalfWidth,
            float playerBrakeHalfWidth,
            float aiBrakeHalfWidth,
            float now,
            ref bool playerInBrakeCorridor,
            ref bool aiInBrakeCorridor)
        {
            AiCore.SoldierFastHandles sHandles = AiCore.GetOrCreateSoldierHandles(s);
            if (sHandles == null || !AiCore.IsUnityAlive(sHandles.Tr) || !AiCore.IsAliveFast(s) || AiCore.IsOnVehicleFast(s))
                return;

            string sFac = AiCore.GetCachedFaction(sHandles, now);
            if (string.IsNullOrEmpty(sFac) || !AiCore.AreSameSideFactions(vehFaction, sFac))
                return;

            Vector3 sPos = AiCore.GetCachedPosition(sHandles, AiCore.FastFrameCount);
            Vector3 delta = AiCore.VecSub(sPos, vehPos);
            if (AiCore.Abs(delta.y) > 3.2f)
                return;

            float fwdDist = AiCore.VecDot(delta, travelDir);
            if (fwdDist < minStepAsideFwd || fwdDist > maxStepAsideFwd)
                return;

            float latAbs = AiCore.Abs(AiCore.VecDot(delta, vehRight));
            if (latAbs > stepAsideHalfWidth)
                return;

            // Protect friendly soldier from accidental low-speed contact while clearing the corridor
            s.DisableHitByVehicleFor(2.0f);

            if (s.IsAI() && !IsBotActivelyBoardingOrRepairingVehicle(s, veh))
            {
                bool closeHull = fwdDist <= (minBrakeFwd + 3.6f) && latAbs <= (halfWidth + 0.90f);
                TryEvadeFriendlyVehicleCorridor(s, sHandles.Ai, sHandles, veh, vehPos, travelDir, vehRight, halfWidth, now, closeHull);
            }

            if (fwdDist >= minBrakeFwd)
            {
                if (AiCore.IsAnyHumanPlayerSoldier(s))
                {
                    if (fwdDist <= maxPlayerBrakeFwd && latAbs <= playerBrakeHalfWidth)
                        playerInBrakeCorridor = true;
                }
                else if (fwdDist <= maxAiBrakeFwd && latAbs <= aiBrakeHalfWidth)
                {
                    aiInBrakeCorridor = true;
                }
            }
        }

        private static bool ShouldYieldToFriendlyInfantry(AIVehicle aiVeh, Vehicle veh, bool isReversing)
        {
            if (!AiCore.IsUnityAlive(veh))
                return false;

            AiCore.VehicleFastHandles vehH = AiCore.GetOrCreateVehicleHandles(veh);
            Transform tr = (vehH != null && AiCore.IsUnityAlive(vehH.Tr)) ? vehH.Tr : veh.transform;
            if (!AiCore.IsUnityAlive(tr))
                return false;

            if (!AiCore.IsLocallyOwnedVehicle(veh) || AiCore.IsAnyHumanPlayerDriving(veh))
                return false;

            float now = AiCore.FastTime;

            // Fast cached path between 0.18s spatial checks
            if (vehH != null && now < vehH.NextPedestrianScanTime)
            {
                return now < vehH.YieldUntilTime;
            }

            if (vehH != null)
                vehH.NextPedestrianScanTime = now + 0.18f;

            // Always hold brake if a squadmate is actively repairing the vehicle
            if (AiCore.IsUnityAlive(aiVeh) && aiVeh.squadInside != null && aiVeh.squadInside.SomeoneIsRepairing())
            {
                if (vehH != null)
                    vehH.YieldUntilTime = now + 0.25f;
                return true;
            }

            string vehFaction = GetVehicleCrewFaction(veh);
            if (string.IsNullOrEmpty(vehFaction))
                return false;

            Vector3 vehPos = AiCore.FastGetPosition(tr);
            Vector3 rawFwd = AiCore.FastGetForward(tr);
            Vector3 travelDir = isReversing ? AiCore.VecScale(rawFwd, -1f) : rawFwd;
            travelDir.y = 0f;
            if (AiCore.VecSqrMag(travelDir) < 0.001f)
                return false;
            travelDir = AiCore.VecNorm(travelDir);

            Vector3 rawRight = AiCore.FastGetRight(tr);
            Vector3 vehRight = AiCore.Vec3(rawRight.x, 0f, rawRight.z);
            vehRight = AiCore.VecSqrMag(vehRight) > 0.001f ? AiCore.VecNorm(vehRight) : AiCore.Vec3(1f, 0f, 0f);

            Vector4 obb = GetCachedVehicleLocalHullObb(veh);
            float halfWidth = obb.x;
            float halfLength = obb.y;
            Vector3 hullRight = AiCore.VecNorm(rawRight);
            Vector3 hullFwd = AiCore.VecNorm(rawFwd);
            Vector3 hullCenter = AiCore.VecAddScaled(AiCore.VecAddScaled(vehPos, hullRight, obb.z), hullFwd, obb.w);

            float speedMs = 0f;
            MovableVehicle mv = (vehH != null && AiCore.IsUnityAlive(vehH.Movable)) ? vehH.Movable : veh.TryCast<MovableVehicle>();
            if (AiCore.IsUnityAlive(mv))
                speedMs = AiCore.Abs(mv.GetCurrentSpeed());

            float minStepAsideFwd = -halfLength * 0.35f;
            float minBrakeFwd = AiCore.Max(0.25f, halfLength * 0.20f);
            float maxStepAsideFwd = AiCore.Clamp(halfLength + 5.8f + speedMs * 0.85f, 6.0f, 17.5f);
            float stepAsideHalfWidth = halfWidth + 1.85f;
            VehicleAndTurretPolicy.ComputeFriendlyVehicleBrakeCorridor(
                halfWidth,
                halfLength,
                speedMs,
                out float playerMaxBrakeFwd,
                out float aiMaxBrakeFwd,
                out float playerBrakeHalfWidth,
                out float aiBrakeHalfWidth,
                out float maxAiYieldSec);

            bool playerInBrakeCorridor = false;
            bool aiInBrakeCorridor = false;

            var lp = AiCore.GetCachedLocalPlayerHandles();
            Soldier player = lp.HasPlayer ? lp.Soldier : null;
            if (AiCore.IsUnityAlive(player))
            {
                EvaluateFriendlySoldierInVehicleCorridor(
                    player, veh, vehFaction, hullCenter, travelDir, vehRight,
                    halfWidth, minStepAsideFwd, minBrakeFwd, maxStepAsideFwd, playerMaxBrakeFwd, aiMaxBrakeFwd, stepAsideHalfWidth, playerBrakeHalfWidth, aiBrakeHalfWidth,
                    now, ref playerInBrakeCorridor, ref aiInBrakeCorridor);
            }

            Squad crewSquad = AiCore.IsUnityAlive(aiVeh) ? aiVeh.squadInside : null;
            if (crewSquad != null && crewSquad.units != null)
            {
                var crewUnits = crewSquad.units;
                int crewCount = crewUnits.Count;
                for (int i = 0; i < crewCount; i++)
                {
                    EvaluateFriendlySoldierInVehicleCorridor(
                        crewUnits[i], veh, vehFaction, hullCenter, travelDir, vehRight,
                        halfWidth, minStepAsideFwd, minBrakeFwd, maxStepAsideFwd, playerMaxBrakeFwd, aiMaxBrakeFwd, stepAsideHalfWidth, playerBrakeHalfWidth, aiBrakeHalfWidth,
                        now, ref playerInBrakeCorridor, ref aiInBrakeCorridor);
                }
            }

            AiCore.EnsureWorldSnapshot();
            int sqCount = AiCore.WorldSquadCount;
            if (sqCount > 0)
            {
                IntPtr crewSqPtr = crewSquad != null ? crewSquad.Pointer : IntPtr.Zero;
                var squads = AiCore.WorldSquads;
                var soldiers = AiCore.WorldSoldiers;

                for (int s = 0; s < sqCount; s++)
                {
                    ref AiCore.SquadSnapshot sqSnap = ref squads[s];
                    if (sqSnap.Ptr == crewSqPtr || sqSnap.UnitCount == 0 || string.IsNullOrEmpty(sqSnap.Faction))
                        continue;

                    if (!AiCore.AreSameSideFactions(vehFaction, sqSnap.Faction))
                        continue;

                    if (AiCore.VecDistSq(sqSnap.RefPos, hullCenter) > 48f * 48f)
                        continue;

                    int uEnd = sqSnap.UnitStartIndex + sqSnap.UnitCount;
                    for (int i = sqSnap.UnitStartIndex; i < uEnd; i++)
                    {
                        Soldier f = soldiers[i].Ref;
                        if (AiCore.IsUnityAlive(f))
                        {
                            EvaluateFriendlySoldierInVehicleCorridor(
                                f, veh, vehFaction, hullCenter, travelDir, vehRight,
                                halfWidth, minStepAsideFwd, minBrakeFwd, maxStepAsideFwd, playerMaxBrakeFwd, aiMaxBrakeFwd, stepAsideHalfWidth, playerBrakeHalfWidth, aiBrakeHalfWidth,
                                now, ref playerInBrakeCorridor, ref aiInBrakeCorridor);
                        }
                    }
                }
            }

            if (playerInBrakeCorridor || aiInBrakeCorridor)
            {
                float yieldStart = now;
                if (vehH != null)
                {
                    if (vehH.ContinuousYieldStart <= 0f)
                        vehH.ContinuousYieldStart = now;
                    yieldStart = vehH.ContinuousYieldStart;
                }

                // Always yield for the human player; yield briefly for AI infantry while they step aside
                if (playerInBrakeCorridor || (now - yieldStart) <= maxAiYieldSec)
                {
                    if (vehH != null)
                        vehH.YieldUntilTime = now + 0.24f;
                    if (TryRecordFriendlyYieldOrSave(vehH, now))
                    {
                        AiCore.LogDebug(
                            "FriendlyRightOfWay",
                            $"{vehFaction} vehicle yielded right-of-way to friendly {(playerInBrakeCorridor ? "player" : "infantry")} ({(isReversing ? "reverse" : "forward")}).");
                    }
                    return true;
                }
            }
            else if (vehH != null)
            {
                vehH.ContinuousYieldStart = 0f;
                vehH.YieldUntilTime = 0f;
            }

            return false;
        }

        private static AiCore.VehicleFastHandles ApplyMovableVehicleRoutinePrefix(AIVehicle aiVeh, AiCore.VehicleFastHandles bvh)
        {
            if (bvh == null)
                bvh = AiCore.GetCachedVehicleHandlesForAiVehicle(aiVeh);

            Vehicle veh = bvh != null ? bvh.Ref : null;
            if (!AiCore.IsUnityAlive(veh) || bvh.Ptr == IntPtr.Zero)
                return bvh;

            float now = AiCore.FastTime;
            bool isReversing = aiVeh.going_in_retro;
            IntPtr vehPathPtr = !isReversing ? AiCore.GetRawAiVehiclePathPtr(aiVeh) : IntPtr.Zero;
            VeteranAndTacticsPatches.TryUpdateTrackedTankArmorFacing(aiVeh, veh, bvh, isReversing, vehPathPtr, now);

            if (!AiCore.IsHotEnabled(AiCore.HotFlag.FriendlyVehicleRightOfWay) || aiVeh.placingInUnstuck)
                return bvh;

            if (!AiCore.IsAnyHumanPlayerInsideVehicle(veh) && AiCore.IsVehicleReservedByNearbyActiveHuman(veh, now))
            {
                float pauseUntil = now + 0.45f;
                if (aiVeh.resumeDriveTime < pauseUntil)
                    aiVeh.resumeDriveTime = pauseUntil;
                return bvh;
            }

            RepairStation st = bvh.SeekingRepairStation;
            if (AiCore.IsUnityAlive(st) && AiCore.IsUnityAlive(st.transform) && AiCore.IsUnityAlive(bvh.Tr))
            {
                float r = AiCore.Max(5.0f, st.radius) * 0.85f;
                if (AiCore.VecDistSq(AiCore.FastGetPosition(bvh.Tr), AiCore.FastGetPosition(st.transform)) <= r * r)
                {
                    float pauseUntil = now + 0.35f;
                    if (aiVeh.resumeDriveTime < pauseUntil)
                        aiVeh.resumeDriveTime = pauseUntil;
                    return bvh;
                }
            }
            if (now < bvh.BoardingWaitUntil)
            {
                bool waitForBoarders = false;
                if (!aiVeh.hasEnemy && veh.HasSpace())
                {
                    Squad sq = veh.GetSquadInside();
                    if (sq != null && sq.units != null)
                    {
                        int uc = sq.units.Count;
                        for (int ui = 0; ui < uc; ui++)
                        {
                            Soldier u = sq.units[ui];
                            if (AiCore.IsUnityAlive(u) && AiCore.IsAliveFast(u) && !AiCore.IsOnVehicleFast(u) &&
                                u.HasDestinationAssigned &&
                                AiCore.GetRawTargetDestinationPtr(u) == bvh.Ptr)
                            {
                                waitForBoarders = true;
                                break;
                            }
                        }
                    }
                }

                if (waitForBoarders &&
                    !VehicleMotionArbiter.IsBlockedByHigherPriority(in bvh.MotionLease, VehicleMotionPriority.BoardingWait, now))
                {
                    VehicleMotionArbiter.TryAcquire(ref bvh.MotionLease, VehicleMotionPriority.BoardingWait, now, 0.40f);
                    float pauseUntil = now + 0.35f;
                    if (aiVeh.resumeDriveTime < pauseUntil)
                        aiVeh.resumeDriveTime = pauseUntil;
                    return bvh;
                }
                bvh.BoardingWaitUntil = 0f;
                VehicleMotionArbiter.Release(ref bvh.MotionLease, VehicleMotionPriority.BoardingWait);
            }

            if (!isReversing && (vehPathPtr == IntPtr.Zero || AiCore.GetPathNodesCountFast(vehPathPtr) <= 0 || aiVeh.stopToShoot))
                return bvh;

            if (ShouldYieldToFriendlyInfantry(aiVeh, veh, isReversing))
            {
                // Setting resumeDriveTime uses AIVehicle.MovableVehicleRoutine's native pause branch:
                // it calls veh.HoldBrake() + veh.Move(Vector2.zero) and bypasses VehicleStuckCheck()!
                float pauseUntil = now + 0.24f;
                if (aiVeh.resumeDriveTime < pauseUntil)
                    aiVeh.resumeDriveTime = pauseUntil;
            }
            return bvh;
        }

        private static void ApplyMovableVehicleRoutinePostfix(AIVehicle aiVeh, AiCore.VehicleFastHandles vehH)
        {
            if (vehH == null)
                vehH = AiCore.GetCachedVehicleHandlesForAiVehicle(aiVeh);
            Vehicle veh = vehH != null ? vehH.Ref : null;
            if (!AiCore.IsUnityAlive(veh) || vehH.Ptr == IntPtr.Zero)
                return;

            IntPtr vehPtr = vehH.Ptr;
            float now = AiCore.FastTime;
            _claimedVehicleDestinations[vehPtr] = aiVeh.setVehicleDestination;

            vehH.AiVeh = aiVeh;
            vehH.AiVehChecked = true;
            TryEvaluateLoneDriverCombatOrBailout(aiVeh, veh, vehH, now);

            if (ModCompat.IsEnabled(VisionConfig.EnableSmartApcDismount, CompatYieldFlags.SmartApcDismount))
            {
                if (!vehH.TransportCrewSwapDone &&
                    now < vehH.TransportSwapRetryUntil &&
                    veh.IsTransportVehicle() &&
                    TrySwapTransportCrewSeats(veh))
                {
                    vehH.TransportCrewSwapDone = true;
                    vehH.TransportSwapRetryUntil = 0f;
                }

                if (now >= vehH.NextApcCheckTime)
                {
                    vehH.NextApcCheckTime = now + 0.75f;
                    TryDismountTransportUnderThreat(veh, aiVeh, false);
                }
            }

            if (ModCompat.IsEnabled(VisionConfig.EnableCombinedArmsPrioritySupport, CompatYieldFlags.CombinedArmsPrioritySupport))
            {
                if (now >= vehH.NextSupportSteerTime)
                {
                    vehH.NextSupportSteerTime = now + 2.5f;
                    TrySteerVehicleTowardKnownThreat(aiVeh, veh, now);
                }
            }
        }

        [HarmonyPatch(typeof(AIVehicle), nameof(AIVehicle.MovableVehicleRoutine))]
        [NativeDetourTarget(typeof(AIVehicle), nameof(AIVehicle.MovableVehicleRoutine))]
        public static class AIVehicle_MovableVehicleRoutine_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate void NativeMovableRoutineDelegate(IntPtr selfPtr, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeMovableRoutineDelegate _nativeDetourDelegate;
            private static NativeMovableRoutineDelegate _origMovableRoutine;

            public struct MovableRoutineState
            {
                public long ProfStart;
                public AiCore.VehicleFastHandles Vh;
            }

            internal static bool InstallNativeDetour()
            {
                return NativeDetourHelper.TryInstall<AIVehicle, NativeMovableRoutineDelegate>(
                    "NativeMethodInfoPtr_MovableVehicleRoutine_Private_Void_0",
                    "MovableVehicleRoutine",
                    "System.Void",
                    NativeMovableRoutineDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origMovableRoutine);
            }

            private static void NativeMovableRoutineDetour(IntPtr selfPtr, IntPtr methodInfo)
            {
                long profStart = HitchProfiler.BeginTopLevel();
                AiCore.VehicleFastHandles bvh = null;
                bool modOn = false;
                try
                {
                    modOn = AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) && selfPtr != IntPtr.Zero && AiCore.IsUnityNativePtrAlive(selfPtr);
                    if (modOn)
                    {
                        bvh = AiCore.GetOrCreateVehicleHandlesByAiVehiclePtr(selfPtr);
                        if (bvh != null && !ReferenceEquals(bvh.AiVeh, null))
                            bvh = ApplyMovableVehicleRoutinePrefix(bvh.AiVeh, bvh);
                    }
                }
                catch { }

                _origMovableRoutine?.Invoke(selfPtr, methodInfo);

                try
                {
                    if (modOn)
                    {
                        if (bvh == null)
                            bvh = AiCore.GetOrCreateVehicleHandlesByAiVehiclePtr(selfPtr);
                        if (bvh != null && !ReferenceEquals(bvh.AiVeh, null) && AiCore.IsUnityAlive(bvh.AiVeh))
                            ApplyMovableVehicleRoutinePostfix(bvh.AiVeh, bvh);
                    }
                }
                catch { }
                finally
                {
                    HitchProfiler.End(HitchBucket.GroundVehicles, profStart);
                }
            }

            public static void Prefix(AIVehicle __instance, out MovableRoutineState __state)
            {
                __state = new MovableRoutineState
                {
                    ProfStart = HitchProfiler.BeginTopLevel()
                };
                try
                {
                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || !AiCore.IsUnityAlive(__instance))
                        return;

                    __state.Vh = ApplyMovableVehicleRoutinePrefix(__instance, null);
                }
                catch { }
            }

            public static void Postfix(AIVehicle __instance, MovableRoutineState __state)
            {
                try
                {
                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) || !AiCore.IsUnityAlive(__instance))
                        return;

                    ApplyMovableVehicleRoutinePostfix(__instance, __state.Vh);
                }
                catch { }
                finally
                {
                    HitchProfiler.End(HitchBucket.GroundVehicles, __state.ProfStart);
                }
            }
        }

        private static bool HandleVehicleTriggerEnterPrefix(VehicleWithWheels wheeled, Collider col, IntPtr colPtr)
        {
            if (_nonSoldierTriggerColliders.Contains(colPtr))
                return true;

            if (!_soldierTriggerColliders.TryGetValue(colPtr, out Soldier soldier) || !AiCore.IsUnityAlive(soldier))
            {
                if (soldier != null)
                    _soldierTriggerColliders.Remove(colPtr);

                GameObject go = col.gameObject;
                if (!AiCore.IsUnityAlive(go))
                    return true;

                soldier = go.GetComponent<Soldier>();
                if (!AiCore.IsUnityAlive(soldier))
                {
                    Transform goTr = go.transform;
                    Transform rootTr = AiCore.IsUnityAlive(goTr) ? goTr.root : null;
                    if (!ReferenceEquals(rootTr, null) && rootTr.Pointer != IntPtr.Zero)
                    {
                        soldier = AiCore.TryGetSoldierHandles(rootTr.Pointer, out AiCore.SoldierFastHandles rootSolH)
                            ? rootSolH.Ref
                            : rootTr.GetComponent<Soldier>();
                    }
                }
                if (!AiCore.IsUnityAlive(soldier))
                {
                    if (_nonSoldierTriggerColliders.Count >= 2048)
                        _nonSoldierTriggerColliders.Clear();
                    _nonSoldierTriggerColliders.Add(colPtr);
                    return true;
                }

                if (_soldierTriggerColliders.Count >= 1024)
                    _soldierTriggerColliders.Clear();
                _soldierTriggerColliders[colPtr] = soldier;
            }

            if (!AiCore.IsAliveFast(soldier))
                return true;

            string vehFaction = GetVehicleCrewFaction(wheeled);
            string solFaction = AiCore.GetCachedFaction(soldier);
            bool isSameFaction = !string.IsNullOrEmpty(vehFaction) &&
                                 !string.IsNullOrEmpty(solFaction) &&
                                 AiCore.AreSameSideFactions(vehFaction, solFaction);

            if (isSameFaction)
            {
                // Friendly soldier: grant hit immunity and smoothly step AI bots clear of the hull/tracks!
                soldier.DisableHitByVehicleFor(2.0f);

                float now = AiCore.FastTime;
                Transform vTr = wheeled.transform;
                bool isMovingFastEnoughToEvade =
                    AiCore.GetEffectiveVehicleVelocity(wheeled).sqrMagnitude >= 0.75f * 0.75f ||
                    Mathf.Abs(wheeled.GetCurrentSpeed()) >= 0.75f;
                if (soldier.IsAI() &&
                    AiCore.IsUnityAlive(vTr) &&
                    isMovingFastEnoughToEvade &&
                    !IsBotActivelyBoardingOrRepairingVehicle(soldier, wheeled))
                {
                    Vector4 obb = GetCachedVehicleLocalHullObb(wheeled);
                    Vector3 rawFwd = AiCore.FastGetForward(vTr);
                    Vector3 vehFwd = AiCore.Vec3(rawFwd.x, 0f, rawFwd.z);
                    vehFwd = AiCore.VecSqrMag(vehFwd) > 0.001f ? AiCore.VecNorm(vehFwd) : AiCore.VecForward;
                    Vector3 rawRight = AiCore.FastGetRight(vTr);
                    Vector3 vehRight = AiCore.Vec3(rawRight.x, 0f, rawRight.z);
                    vehRight = AiCore.VecSqrMag(vehRight) > 0.001f ? AiCore.VecNorm(vehRight) : AiCore.VecRight;
                    Vector3 hullCenter = AiCore.VecAddScaled(AiCore.VecAddScaled(AiCore.FastGetPosition(vTr), vehRight, obb.z), vehFwd, obb.w);

                    AiCore.SoldierFastHandles sHandles = AiCore.GetOrCreateSoldierHandles(soldier);
                    TryEvadeFriendlyVehicleCorridor(soldier, sHandles != null ? sHandles.Ai : null, sHandles, wheeled, hullCenter, vehFwd, vehRight, obb.x, now, true);
                }

                if ((AiCore.IsAnyHumanPlayerSoldier(soldier) || AiCore.IsAnyHumanPlayerInsideVehicle(wheeled)) && TryRecordFriendlyYieldOrSave(AiCore.GetOrCreateVehicleHandles(wheeled), now))
                {
                    AiCore.LogDebug(
                        "FriendlyRightOfWay",
                        $"Prevented friendly {vehFaction} vehicle from roadkilling friendly {(AiCore.IsAnyHumanPlayerSoldier(soldier) ? "player" : "soldier")}.");
                }

                return false;
            }

            return true;
        }

        [HarmonyPatch(typeof(VehicleWithWheels), nameof(VehicleWithWheels.OnTriggerEnter))]
        [NativeDetourTarget(typeof(VehicleWithWheels), nameof(VehicleWithWheels.OnTriggerEnter), typeof(Collider))]
        [CompatDomain(CompatYieldFlags.FriendlyVehicleRightOfWay)]
        public static class VehicleWithWheels_OnTriggerEnter_Patch
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate void NativeOnTriggerEnterDelegate(IntPtr selfPtr, IntPtr colPtr, IntPtr methodInfo);

            private static INativeDetour _nativeDetour;
            private static NativeOnTriggerEnterDelegate _nativeDetourDelegate;
            private static NativeOnTriggerEnterDelegate _origOnTriggerEnter;

            internal static bool InstallNativeDetour()
            {
                return NativeDetourHelper.TryInstall<VehicleWithWheels, NativeOnTriggerEnterDelegate>(
                    "NativeMethodInfoPtr_OnTriggerEnter_Private_Void_Collider_0",
                    "OnTriggerEnter",
                    "System.Void",
                    NativeOnTriggerEnterDetour,
                    ref _nativeDetour,
                    ref _nativeDetourDelegate,
                    ref _origOnTriggerEnter,
                    "UnityEngine.Collider");
            }

            private static void NativeOnTriggerEnterDetour(IntPtr selfPtr, IntPtr colPtr, IntPtr methodInfo)
            {
                try
                {
                    if (AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) &&
                        AiCore.IsHotEnabled(AiCore.HotFlag.FriendlyVehicleRightOfWay) &&
                        selfPtr != IntPtr.Zero &&
                        colPtr != IntPtr.Zero &&
                        !_nonSoldierTriggerColliders.Contains(colPtr) &&
                        AiCore.IsUnityNativePtrAlive(selfPtr) &&
                        AiCore.IsUnityNativePtrAlive(colPtr))
                    {
                        if (!AiCore.TryGetVehicleHandles(selfPtr, out AiCore.VehicleFastHandles vh) || ReferenceEquals(vh.Wheeled, null))
                        {
                            VehicleWithWheels resolvedV = Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<VehicleWithWheels>(selfPtr);
                            vh = AiCore.GetOrCreateVehicleHandles(resolvedV);
                        }
                        VehicleWithWheels wheeled = vh != null ? vh.Wheeled : null;
                        Collider col = Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<Collider>(colPtr);
                        if (!ReferenceEquals(wheeled, null) && !ReferenceEquals(col, null) &&
                            !HandleVehicleTriggerEnterPrefix(wheeled, col, colPtr))
                        {
                            return;
                        }
                    }
                }
                catch { }
                _origOnTriggerEnter?.Invoke(selfPtr, colPtr, methodInfo);
            }

            public static bool Prefix(VehicleWithWheels __instance, Collider __0)
            {
                try
                {
                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) ||
                        !AiCore.IsHotEnabled(AiCore.HotFlag.FriendlyVehicleRightOfWay) ||
                        !AiCore.IsUnityAlive(__instance) ||
                        !AiCore.IsUnityAlive(__0))
                    {
                        return true;
                    }

                    return HandleVehicleTriggerEnterPrefix(__instance, __0, __0.Pointer);
                }
                catch { }
                return true;
            }
        }

        // NOTE: Never patch base Vehicle.OnVehicleSuppressed (0x180269ea0) because it is an
        // empty 3-byte `ret 0` virtual stub folded by IL2CPP ICF across 1,239 methods!
        // VehicleWithWheels.OnVehicleSuppressed (0x18087cae0) is a unique 54-byte method,
        // and tracked/halftrack APCs are covered via aiVeh.SomeoneIsSuppressed() above.
        [HarmonyPatch(typeof(VehicleWithWheels), nameof(VehicleWithWheels.OnVehicleSuppressed))]
        [CompatDomain(CompatYieldFlags.SmartApcDismount)]
        public static class Vehicle_OnVehicleSuppressed_Patch
        {
            public static void Postfix(VehicleWithWheels __instance)
            {
                try
                {
                    if (!AiCore.IsHotEnabled(AiCore.HotFlag.EnableMod) ||
                        !ModCompat.IsEnabled(VisionConfig.EnableSmartApcDismount, CompatYieldFlags.SmartApcDismount) ||
                        __instance == null)
                    {
                        return;
                    }

                    TryDismountTransportUnderThreat(__instance, null, true);
                }
                catch { }
            }
        }
    }
}
