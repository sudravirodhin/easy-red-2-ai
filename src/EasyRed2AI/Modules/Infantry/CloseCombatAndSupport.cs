using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using EasyRed2HumanAI.Logic;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;

namespace EasyRed2HumanAI
{
    public static partial class VeteranAndTacticsPatches
    {
        // =====================================================================
        // Point-Blank Bayonet, Melee & Butt-Stroke CQB Combat
        // =====================================================================
        private static bool HasMountedBayonet(GenericGun heldGun)
        {
            if (heldGun == null || heldGun.Pointer == IntPtr.Zero)
                return false;
            if (heldGun.integratedBayonet != null)
                return heldGun.integratedBayonet.IsMounted;
            return heldGun.HasAttachmentInstalled(AttachmentType.bayonet);
        }

        private static bool HasStowableMountedBayonet(GenericGun heldGun)
        {
            if (heldGun == null || heldGun.Pointer == IntPtr.Zero)
                return false;
            if (heldGun.integratedBayonet != null)
                return heldGun.integratedBayonet.IsMounted && heldGun.integratedBayonet.foldable;
            if (!heldGun.HasAttachmentInstalled(AttachmentType.bayonet))
                return false;
            Attachment bayAtt = heldGun.GetInstalledAttachment(AttachmentType.bayonet);
            return bayAtt != null && !heldGun.IsIntegrated(bayAtt);
        }

        private static void TryStowBayonetWhenCalm(Soldier soldier)
        {
            if (!AiCore.IsLocallyOwnedBot(soldier) ||
                AiCore.IsSoldierInVehicleOrTransition(soldier) ||
                soldier.IsDead || soldier.IsInjured ||
                !AiCore.CanBotMoveAutonomously(soldier))
            {
                return;
            }

            try
            {
                GenericGun heldGun = soldier.GetHeldGun(0);
                if (heldGun == null || heldGun.Pointer == IntPtr.Zero || heldGun.IsPistol() || heldGun.IsAtWeapon())
                    return;

                AiCore.SoldierFastHandles bayH = AiCore.GetOrCreateSoldierHandles(soldier);
                float now = Time.time;
                if (bayH == null ||
                    bayH.Combat.BayonetMountedByModGunPtr != heldGun.Pointer ||
                    AiCore.IsSoldierNonCombatantOrSurrendered(soldier, bayH) ||
                    now < bayH.Combat.NextBayonetCheckTime)
                {
                    return;
                }

                bayH.Combat.NextBayonetCheckTime = now + 1.50f;

                if (heldGun.integratedBayonet != null)
                {
                    if (heldGun.integratedBayonet.IsMounted && heldGun.integratedBayonet.foldable)
                    {
                        if (AiCore.IsInMultiplayerRoom())
                        {
                            if (!AiCore.TryConsumeBotRpcBudget(0.45f))
                                return;
                            SyncSoldier syncher = bayH.Syncher ?? soldier.soldierSyncher ?? soldier.GetSyncher();
                            if (syncher != null)
                                syncher.SetIntegratedBayonet(heldGun, false);
                            else
                                heldGun.integratedBayonet.SetMounted(false);
                        }
                        else
                        {
                            heldGun.integratedBayonet.SetMounted(false);
                        }

                        bayH.Combat.LastBayonetCheckedGunPtr = IntPtr.Zero;
                        bayH.Combat.BayonetMountedByModGunPtr = IntPtr.Zero;
                        bayH.Combat.BayonetHoldUntil = 0f;
                    }
                    return;
                }

                if (heldGun.HasAttachmentInstalled(AttachmentType.bayonet))
                {
                    Attachment bayAtt = heldGun.GetInstalledAttachment(AttachmentType.bayonet);
                    if (bayAtt == null || heldGun.IsIntegrated(bayAtt))
                        return;

                    SupportedAttachment baySlot = heldGun.GetInstalledAttachmentPosition(AttachmentType.bayonet);
                    string attId = !string.IsNullOrEmpty(bayAtt.item_id)
                        ? bayAtt.item_id
                        : (baySlot != null ? baySlot.GetAttachmentId(heldGun) : null);
                    if (string.IsNullOrEmpty(attId))
                        return;

                    var inv = soldier.inventory != null ? soldier.inventory.inventory : null;
                    if (inv == null)
                        return;

                    if (AiCore.IsInMultiplayerRoom() && !AiCore.TryConsumeBotRpcBudget(0.45f))
                        return;

                    VirtualItem stowedBay = bayAtt.ToVirtualItem();
                    if (!heldGun.RemoveAttachment(attId))
                        return;

                    if (stowedBay != null)
                        inv.AddVirtualItem(stowedBay);

                    if (AiCore.IsInMultiplayerRoom())
                    {
                        SyncSoldier syncher = bayH.Syncher ?? soldier.soldierSyncher ?? soldier.GetSyncher();
                        if (syncher != null)
                            syncher.OnEquipmentChanged();
                    }

                    bayH.Combat.LastBayonetCheckedGunPtr = IntPtr.Zero;
                    bayH.Combat.BayonetMountedByModGunPtr = IntPtr.Zero;
                    bayH.Combat.BayonetHoldUntil = 0f;
                    AiCore.LogDebug("Bayonet", $"{AiCore.GetCachedFaction(soldier)} stowed detachable bayonet '{attId}' on '{heldGun.name}'.");
                }
            }
            catch (Exception ex)
            {
                AiCore.ReportPatchException("TryStowBayonetWhenCalm", ex);
            }
        }

        private static void TryEnsureBayonetMounted(Soldier soldier)
        {
            if (!AiCore.IsLocallyOwnedBot(soldier) ||
                AiCore.IsSoldierInVehicleOrTransition(soldier) ||
                soldier.HasBayonetReady ||
                soldier.isInHandsAnimation ||
                soldier.IsReloading ||
                soldier.HoldsInventoryItem ||
                soldier.UsingBipod())
            {
                return;
            }

            float now = Time.time;
            AiCore.SoldierFastHandles bayH = AiCore.GetOrCreateSoldierHandles(soldier);
            if (bayH == null ||
                AiCore.IsSoldierNonCombatantOrSurrendered(soldier, bayH) ||
                now < bayH.Combat.NextBayonetCheckTime)
            {
                return;
            }

            try
            {
                GenericGun heldGun = soldier.GetHeldGun();
                if (heldGun == null || heldGun.Pointer == IntPtr.Zero)
                    return;

                if (bayH.Combat.LastBayonetCheckedGunPtr == heldGun.Pointer)
                    return;

                if (heldGun.HasAttachmentInstalled(AttachmentType.bayonet))
                {
                    bayH.Combat.LastBayonetCheckedGunPtr = heldGun.Pointer;
                    return;
                }

                if (heldGun.integratedBayonet != null)
                {
                    if (!heldGun.integratedBayonet.IsMounted)
                    {
                        if (AiCore.IsInMultiplayerRoom())
                        {
                            if (!AiCore.TryConsumeBotRpcBudget(0.45f))
                            {
                                bayH.Combat.NextBayonetCheckTime = now + 2.0f;
                                return;
                            }

                            SyncSoldier syncher = bayH.Syncher ?? soldier.soldierSyncher ?? soldier.GetSyncher();
                            if (syncher != null)
                                syncher.SetIntegratedBayonet(heldGun, true);
                            else
                                heldGun.integratedBayonet.SetMounted(true);
                        }
                        else
                        {
                            heldGun.integratedBayonet.SetMounted(true);
                        }

                        bayH.Combat.BayonetMountedByModGunPtr = heldGun.Pointer;
                        AiCore.LogDebug("Bayonet", $"{AiCore.GetCachedFaction(soldier)} unfolded integrated bayonet on '{heldGun.name}'.");
                    }

                    bayH.Combat.LastBayonetCheckedGunPtr = heldGun.Pointer;
                    return;
                }

                Inventory inv = soldier.inventory != null ? soldier.inventory.inventory : null;
                if (inv == null || heldGun.supportedAttachments == null || heldGun.supportedAttachments.Length == 0)
                {
                    bayH.Combat.LastBayonetCheckedGunPtr = heldGun.Pointer;
                    return;
                }

                foreach (SupportedAttachment sa in heldGun.supportedAttachments)
                {
                    if (sa == null || sa.GetAttachmentType(heldGun) != AttachmentType.bayonet)
                        continue;

                    string attId = sa.GetAttachmentId(heldGun);
                    if (string.IsNullOrEmpty(attId))
                        continue;

                    VirtualItem bayonetItem = inv.FindItemWithID(attId);
                    if (bayonetItem == null)
                        continue;

                    if (AiCore.IsInMultiplayerRoom() && !AiCore.TryConsumeBotRpcBudget(0.55f))
                    {
                        bayH.Combat.NextBayonetCheckTime = now + 2.5f;
                        return;
                    }

                    ItemObject prefab = bayonetItem.GetItemPrefab();
                    if (prefab == null || prefab.gameObject == null)
                        continue;

                    UnityEngine.GameObject instGo = UnityEngine.Object.Instantiate(prefab.gameObject);
                    if (instGo == null)
                        continue;

                    Attachment att = instGo.GetComponent<Attachment>();
                    if (att == null)
                    {
                        UnityEngine.Object.Destroy(instGo);
                        continue;
                    }

                    heldGun.InstallAttachment(att, false);
                    if (heldGun.HasAttachmentInstalled(AttachmentType.bayonet))
                    {
                        inv.RemoveVirtualItem(bayonetItem);
                        if (AiCore.IsInMultiplayerRoom())
                        {
                            SyncSoldier syncher = bayH.Syncher ?? soldier.soldierSyncher ?? soldier.GetSyncher();
                            if (syncher != null)
                                syncher.OnEquipmentChanged();
                        }

                        bayH.Combat.BayonetMountedByModGunPtr = heldGun.Pointer;
                        AiCore.LogDebug("Bayonet", $"{AiCore.GetCachedFaction(soldier)} fixed detachable bayonet '{attId}' on '{heldGun.name}'.");
                        bayH.Combat.LastBayonetCheckedGunPtr = heldGun.Pointer;
                        return;
                    }

                    UnityEngine.Object.Destroy(instGo);
                }

                bayH.Combat.LastBayonetCheckedGunPtr = heldGun.Pointer;
            }
            catch (Exception ex)
            {
                AiCore.ReportPatchException("TryEnsureBayonetMounted", ex);
            }
        }

        private static readonly List<IntPtr> _preChargeUnmountedSoldiers = new List<IntPtr>(16);

        internal static void RecordPreChargeUnmountedBayonets(Squad sq)
        {
            _preChargeUnmountedSoldiers.Clear();
            if (sq == null || sq.units == null)
                return;

            try
            {
                var units = sq.units;
                int count = units.Count;
                for (int i = 0; i < count; i++)
                {
                    Soldier u = units[i];
                    if (!AiCore.IsUnityAlive(u) || !AiCore.IsLocallyOwnedBot(u))
                        continue;

                    GenericGun gun = u.GetHeldGun(0);
                    if (AiCore.IsUnityAlive(gun) && !HasMountedBayonet(gun))
                        _preChargeUnmountedSoldiers.Add(u.Pointer);
                }
            }
            catch { }
        }

        internal static void MarkModMountedBayonetsAfterCharge(Squad sq, float now)
        {
            if (sq == null || sq.units == null || _preChargeUnmountedSoldiers.Count == 0)
            {
                _preChargeUnmountedSoldiers.Clear();
                return;
            }

            try
            {
                var units = sq.units;
                int count = units.Count;
                for (int i = 0; i < count; i++)
                {
                    Soldier u = units[i];
                    if (!AiCore.IsUnityAlive(u) || !_preChargeUnmountedSoldiers.Contains(u.Pointer))
                        continue;

                    GenericGun gun = u.GetHeldGun(0);
                    if (!AiCore.IsUnityAlive(gun) || !HasMountedBayonet(gun))
                        continue;

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(u);
                    if (h != null)
                    {
                        h.Combat.BayonetMountedByModGunPtr = gun.Pointer;
                        h.Combat.BayonetHoldUntil = Mathf.Max(h.Combat.BayonetHoldUntil, now + 14.0f);
                    }
                }
            }
            catch { }
            finally
            {
                _preChargeUnmountedSoldiers.Clear();
            }
        }

        private static bool TryClaimMeleeTargetSlot(Soldier attacker, Soldier target, float now, out int slotIndex)
        {
            slotIndex = 0;
            if (attacker == null || target == null || attacker.Pointer == IntPtr.Zero || target.Pointer == IntPtr.Zero)
                return false;

            IntPtr atkPtr = attacker.Pointer;
            IntPtr tgtPtr = target.Pointer;
            const float slotHoldSeconds = 0.90f;

            _meleeTargetSlots.TryGetValue(tgtPtr, out MeleeTargetSlotState state);

            if (state.Attacker0 == atkPtr)
            {
                state.Expire0 = now + slotHoldSeconds;
                _meleeTargetSlots[tgtPtr] = state;
                slotIndex = 0;
                return true;
            }

            if (state.Attacker1 == atkPtr)
            {
                state.Expire1 = now + slotHoldSeconds;
                _meleeTargetSlots[tgtPtr] = state;
                slotIndex = 1;
                return true;
            }

            if (state.Attacker0 == IntPtr.Zero || now >= state.Expire0)
            {
                state.Attacker0 = atkPtr;
                state.Expire0 = now + slotHoldSeconds;
                _meleeTargetSlots[tgtPtr] = state;
                slotIndex = 0;
                return true;
            }

            if (state.Attacker1 == IntPtr.Zero || now >= state.Expire1)
            {
                state.Attacker1 = atkPtr;
                state.Expire1 = now + slotHoldSeconds;
                _meleeTargetSlots[tgtPtr] = state;
                slotIndex = 1;
                return true;
            }

            return false;
        }

        private static SoldierPose GetDesiredMeleePose(Soldier enemy, float dist)
        {
            bool enemyIsLow = enemy != null &&
                              (enemy.m_pose == SoldierPose.Prone || enemy.m_pose == SoldierPose.Crouch);
            return (enemyIsLow && dist <= 2.75f) ? SoldierPose.Crouch : SoldierPose.Idle;
        }

        private static Vector3 GetMeleeApproachPosition(Soldier attacker, Soldier enemy, int slotIndex, float standoffDist)
        {
            Vector3 enemyPos = enemy.transform.position;
            Vector3 attackerPos = attacker.transform.position;
            Vector3 fromEnemy = attackerPos - enemyPos;
            fromEnemy.y = 0f;
            if (fromEnemy.sqrMagnitude < 0.04f)
            {
                fromEnemy = -attacker.transform.forward;
                fromEnemy.y = 0f;
            }
            fromEnemy = fromEnemy.sqrMagnitude > 0.001f ? fromEnemy.normalized : Vector3.back;

            // Primary attacker (Slot 0) approaches straight along the line of contact to standoffDist (0-deg offset)
            // so he never spirals in a tangential orbit or walks onto the enemy's center capsule!
            if (slotIndex == 0)
                return enemyPos + fromEnemy * standoffDist;

            // Secondary attacker (Slot 1) freezes +-65 deg off Attacker 0's bearing when claiming the target
            // so the flank angle never chases Slot 0 around the target every 0.18s.
            AiCore.SoldierFastHandles atkH = AiCore.GetOrCreateSoldierHandles(attacker);
            if (atkH != null &&
                atkH.Combat.FrozenMeleeFlankTargetPtr == enemy.Pointer &&
                atkH.Combat.FrozenMeleeFlankDir.sqrMagnitude > 0.01f)
            {
                Vector3 frozenDir = atkH.Combat.FrozenMeleeFlankDir;
                if (!AiCore.IsDirectionBlockedByEnvironment(enemyPos + Vector3.up * 0.85f, frozenDir, standoffDist + 0.25f, enemy.transform.root))
                    return enemyPos + frozenDir * standoffDist;
            }

            if (_meleeTargetSlots.TryGetValue(enemy.Pointer, out MeleeTargetSlotState slotState) &&
                slotState.Attacker0 != IntPtr.Zero &&
                slotState.Attacker0 != attacker.Pointer &&
                AiCore.TryGetSoldierHandles(slotState.Attacker0, out AiCore.SoldierFastHandles atk0H) &&
                atk0H != null &&
                atk0H.Tr != null)
            {
                Vector3 baseDir = atk0H.Tr.position - enemyPos;
                baseDir.y = 0f;
                if (baseDir.sqrMagnitude > 0.04f)
                {
                    baseDir.Normalize();
                    const float cos65 = 0.42262f;
                    const float sin65 = 0.90631f;
                    Vector3 flankLeft = new Vector3(
                        baseDir.x * cos65 - baseDir.z * sin65,
                        0f,
                        baseDir.x * sin65 + baseDir.z * cos65);
                    Vector3 flankRight = new Vector3(
                        baseDir.x * cos65 + baseDir.z * sin65,
                        0f,
                        -baseDir.x * sin65 + baseDir.z * cos65);

                    bool preferLeft = Vector3.Dot(flankLeft, fromEnemy) >= Vector3.Dot(flankRight, fromEnemy);
                    Vector3 primaryFlank = preferLeft ? flankLeft : flankRight;
                    Vector3 altFlank = preferLeft ? flankRight : flankLeft;
                    Transform enemyRoot = enemy.transform.root;
                    Vector3 probeOrigin = enemyPos + Vector3.up * 0.85f;

                    Vector3 chosenFlank = Vector3.zero;
                    if (!AiCore.IsDirectionBlockedByEnvironment(probeOrigin, primaryFlank, standoffDist + 0.25f, enemyRoot))
                        chosenFlank = primaryFlank;
                    else if (!AiCore.IsDirectionBlockedByEnvironment(probeOrigin, altFlank, standoffDist + 0.25f, enemyRoot))
                        chosenFlank = altFlank;

                    if (chosenFlank.sqrMagnitude > 0.01f)
                    {
                        if (atkH != null)
                        {
                            atkH.Combat.FrozenMeleeFlankTargetPtr = enemy.Pointer;
                            atkH.Combat.FrozenMeleeFlankDir = chosenFlank;
                        }
                        return enemyPos + chosenFlank * standoffDist;
                    }
                }
            }

            return enemyPos + fromEnemy * standoffDist;
        }

        private static void UpdatePointBlankMeleeEngagement(
            SoldierAI ai,
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            Soldier meleeEnemy,
            float dist,
            float strikeRange,
            int meleeSlot,
            float now,
            bool isPerFrameHook)
        {
            AiCore.SoldierFastHandles ch = h ?? AiCore.GetOrCreateSoldierHandles(soldier);
            if (ch != null && AiCore.IsUnityAlive(meleeEnemy))
            {
                ch.Combat.PointBlankFaceUntil = now + 0.65f;
                ch.Combat.CachedMeleeEnemy = meleeEnemy;
                if (ch.Combat.MeleeStallTargetPtr != meleeEnemy.Pointer ||
                    ch.Combat.MeleeStallStartTime <= 0f ||
                    (now - ch.Combat.MeleeStallStartTime) > 8.0f)
                {
                    ch.Combat.MeleeStallTargetPtr = meleeEnemy.Pointer;
                    ch.Combat.MeleeStallStartTime = now;
                }

                if (dist <= strikeRange + 0.15f &&
                    CombatAndSupportPolicy.ShouldAbortStalledMeleeEngagement(
                        ch.Combat.MeleeStallStartTime,
                        ch.Combat.LastMeleeSwingTime,
                        now,
                        !AiCore.IsHeldGunEmptyOrReloading(soldier, soldier.GetHeldGun())))
                {
                    ch.Combat.MeleeWhiffFallbackUntil = now + 3.5f;
                    ch.Combat.MeleeStallStartTime = 0f;
                    ch.Combat.MeleeStallTargetPtr = IntPtr.Zero;
                    ch.Combat.CachedInPointBlankMelee = false;
                    return;
                }
            }
            SoldierPose desiredPose = GetDesiredMeleePose(meleeEnemy, dist);
            if (ch != null)
            {
                ch.Stance.NoProneUntil = now + 2.5f;
                if (desiredPose == SoldierPose.Crouch)
                    ch.Stance.CombatCrouchLockUntil = now + 1.0f;
            }

            if (soldier.m_pose != desiredPose || ai.actualPose != desiredPose)
            {
                SetBotPose(ai, soldier, desiredPose, true, priority: SoldierStancePriority.EmergencyReflex);
            }

            bool inBodyAnim = soldier.isInBodyAnimation;
            if (!soldier.HasBayonetReady &&
                !soldier.HoldsMeleeWeapon &&
                !ReferenceEquals(soldier.InventoryKnife, null) &&
                soldier.InventoryKnife.Pointer != IntPtr.Zero &&
                !soldier.isInHandsAnimation &&
                AiCore.IsHeldGunEmptyOrReloading(soldier, soldier.GetHeldGun()) &&
                AiCore.TryConsumeBotRpcBudget(0.35f))
            {
                soldier.ToggleInventoryKnife();
            }

            // Maintain clean weapon-reach standoff matched to bayonet / combat knife / pistol-whip reach
            // while avoiding capsule overlap.
            float standoffDist;
            float minPersonalSpace;
            if (soldier.HasBayonetReady)
            {
                standoffDist = 1.25f;
                minPersonalSpace = 0.85f;
            }
            else if (soldier.HoldsMeleeWeapon)
            {
                standoffDist = 0.92f;
                minPersonalSpace = 0.65f;
            }
            else
            {
                standoffDist = 0.82f;
                minPersonalSpace = 0.58f;
            }

            if (!inBodyAnim)
            {
                if (dist > standoffDist + 0.12f)
                {
                    if (!isPerFrameHook || ch == null || now >= ch.Combat.NextMeleeStepTime)
                    {
                        if (ch != null)
                            ch.Combat.NextMeleeStepTime = now + 0.18f;
                        Vector3 approachPos = GetMeleeApproachPosition(soldier, meleeEnemy, meleeSlot, standoffDist);
                        AiCore.MoveBotTowardPosition(ai, soldier, approachPos, 0f, isPerFrameHook ? 0.55f : 0.85f);
                        ai.moveLookingTarget = true;
                    }
                }
                else if (dist < minPersonalSpace)
                {
                    AiCore.SoldierFastHandles enemyH = AiCore.GetOrCreateSoldierHandles(meleeEnemy);
                    Transform enemyTr = (enemyH != null && AiCore.IsUnityAlive(enemyH.Tr)) ? enemyH.Tr : meleeEnemy.transform;
                    Transform myTr = (h != null && AiCore.IsUnityAlive(h.Tr)) ? h.Tr : soldier.transform;
                    Vector3 enemyPos = AiCore.IsUnityAlive(enemyTr) ? AiCore.FastGetPosition(enemyTr) : AiCore.VecZero;
                    Vector3 myPos = AiCore.IsUnityAlive(myTr) ? AiCore.FastGetPosition(myTr) : AiCore.VecZero;
                    Vector3 away = AiCore.Vec3(myPos.x - enemyPos.x, 0f, myPos.z - enemyPos.z);
                    if (AiCore.VecSqrMag(in away) < 0.01f)
                    {
                        Vector3 fwd = AiCore.IsUnityAlive(myTr) ? AiCore.FastGetForward(myTr) : AiCore.VecForward;
                        away = AiCore.Vec3(-fwd.x, 0f, -fwd.z);
                    }
                    away = AiCore.VecSqrMag(in away) > 0.001f ? AiCore.VecNorm(in away) : AiCore.Vec3(0f, 0f, -1f);

                    if (!AiCore.IsMovementBlockedByObstacle(AiCore.VecAddScaled(in myPos, in AiCore.VecUp, 0.48f), away, standoffDist + 0.25f))
                    {
                        if (!isPerFrameHook || ch == null || now >= ch.Combat.NextMeleeStepTime)
                        {
                            if (ch != null)
                                ch.Combat.NextMeleeStepTime = now + 0.18f;
                            AiCore.MoveBotTowardPosition(ai, soldier, AiCore.VecAddScaled(in enemyPos, in away, standoffDist), 0f, 0.45f);
                            ai.moveLookingTarget = true;
                        }
                    }
                    else if (AiCore.IsMovingFast(ch, ai, now))
                    {
                        ai.Stop(true);
                    }
                }
                else
                {
                    if (ai.moveDirectlyToward_end > now)
                        ai.moveDirectlyToward_end = 0f;
                    if (AiCore.IsMovingFast(ch, ai, now))
                        ai.Stop(true);
                }
            }

            if (dist <= strikeRange)
            {
                TryExecuteMeleeAttack(ai, soldier, meleeEnemy);
            }
        }

        // Combat-safety gate preventing bleeding soldiers from holstering their weapon to bandage
        // while an enemy is at close quarters, actively engaging them with LOF, or firing right next to them.
        internal static bool CanSafelyBandageNow(
            SoldierAI ai,
            Soldier soldier,
            float now,
            out string blockReason,
            out float gunfireDist)
        {
            blockReason = null;
            gunfireDist = -1f;
            if (soldier == null)
                return false;

            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(soldier);
            if (h == null || h.Tr == null)
                return true;

            bool hasVisibleTarget = ai != null && ai.visibleTarget != null;
            float enemyDist = hasVisibleTarget ? ai.distFromTarget : 999f;

            // Never pull out a bandage within melee / point-blank reach of a visible enemy, even if dry on ammo!
            if (hasVisibleTarget && enemyDist <= 4.5f)
            {
                blockReason = "enemy_melee_range";
                return false;
            }

            bool canFightWithGun = AiCore.HasUsableSmallArmsAmmo(soldier);
            Vector3 myPos = h.Tr.position;
            string myFac = AiCore.GetCachedFaction(h, now);
            bool hasNearGunfire = VisionPatches.TryGetNearestEnemyGunfire(myPos, myFac, 18.0f, 3.0f, out gunfireDist);

            if (!canFightWithGun)
            {
                // Out of ammo: only block bandaging if still standing in the open under point-blank gunfire
                if (!soldier.IsOnCover() && hasNearGunfire && gunfireDist <= 10.5f)
                {
                    blockReason = "unarmed_exposed_gunfire";
                    return false;
                }
                return true;
            }

            if (hasVisibleTarget && enemyDist <= 10.5f)
            {
                blockReason = "enemy_very_close";
                return false;
            }

            bool tuckedInLowSuppCover = soldier.IsOnCover() && soldier.GetSuppressionValue() < 24.0f;
            float closeLofGate = tuckedInLowSuppCover ? 18.0f : 26.0f;
            if (ai != null && ai.HasEnemyAndCanFireAtHim && enemyDist <= closeLofGate)
            {
                blockReason = "enemy_lof_close";
                return false;
            }

            if (hasNearGunfire)
            {
                if (gunfireDist <= 10.5f)
                {
                    blockReason = "gunfire_point_blank";
                    return false;
                }

                // Between 10.5m and 18m: safe ONLY if tucked in cover with low active suppression (and no sub-18m visible shooter)
                if (!tuckedInLowSuppCover || (hasVisibleTarget && enemyDist <= 18.0f))
                {
                    blockReason = "gunfire_exposed";
                    return false;
                }
            }

            if (!soldier.IsOnCover() && soldier.GetSuppressionValue() >= 35f && hasVisibleTarget && enemyDist <= 45.0f)
            {
                blockReason = "suppressed_in_open";
                return false;
            }

            return true;
        }

        internal static CloseAmbushSuppressionResponse GetCloseAmbushSuppressionResponse(Soldier soldier, float distMeters)
        {
            if (soldier == null || soldier.Pointer == IntPtr.Zero || distMeters <= 0f || distMeters > 8.0f)
                return CloseAmbushSuppressionResponse.None;

            GenericGun gun = soldier.GetHeldGun();
            if (!AiCore.IsUnityAlive(gun))
                return CloseAmbushSuppressionResponse.None;

            bool isSmg = gun.automaticFire && !soldier.hasMg && !soldier.IsGunner();
            bool emptyOrReload = AiCore.IsHeldGunEmptyOrReloading(soldier, gun);
            return CoverAndStancePolicy.EvaluateCloseAmbushSuppressionExemption(
                distMeters,
                isSmg,
                AiCore.UsingBipodFast(soldier),
                emptyOrReload);
        }

        internal static bool ShouldDeferBandageForShortCoverHop(Soldier soldier, AiCore.SoldierFastHandles h, float now)
        {
            if (soldier == null || h == null || !AiCore.IsUnityAlive(h.Tr) || AiCore.IsOnCoverFast(h))
                return false;

            if (AiCore.IsSoldierHoldingOperativeStaticEmplacement(soldier))
                return false;

            AiCore.ResolveTargetDestination(h);
            bool hasCovDest = (h.DestKind == AiCore.CachedDestKind.CombatCover || h.DestKind == AiCore.CachedDestKind.DestinationWithoutCover) &&
                              !ReferenceEquals(h.CachedDest, null) &&
                              h.CachedDest.Pointer != IntPtr.Zero;
            float destDist = hasCovDest ? AiCore.VecDist(h.Tr.position, h.CachedDest.GetCoverPosition()) : 999f;
            bool critBleed = soldier.isBleeding && h.Combat.BleedingSince > 0f && (now - h.Combat.BleedingSince) >= 7.0f;
            return CoverAndStancePolicy.ShouldFinishShortCoverHopBeforeBandageOrReload(false, hasCovDest, destDist, critBleed);
        }

        private static void CountBandageBlocked(IntPtr ptr, float now)
        {
            if (AiCore.TryGetSoldierHandles(ptr, out var h) && now >= h.Combat.NextBandageBlockCountTime)
            {
                h.Combat.NextBandageBlockCountTime = now + 2.5f;
                UnsafeBandagesBlockedCount++;
            }
        }

        [HarmonyPatch(typeof(SoldierAI), nameof(SoldierAI.TryStopBleeding))]
        public static class SoldierAI_TryStopBleeding_Patch
        {
            public static bool Prefix(SoldierAI __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || ReferenceEquals(__instance, null))
                        return true;

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandlesByAi(__instance);
                    if (!AiCore.IsLocallyOwnedBot(h))
                        return true;

                    float now = Time.time;
                    Soldier soldier = h.Ref;

                    if (AiCore.IsSoldierHoldingOperativeStaticEmplacement(soldier))
                    {
                        if (__instance.visibleTarget != null && __instance.distFromTarget <= 6.0f)
                        {
                            CountBandageBlocked(h.Ptr, now);
                            BotActionTrace.RecordEvent(soldier, BotTraceEventKind.BandageBlocked, "enemy_melee_range", __instance.distFromTarget);
                            return false;
                        }

                        BotActionTrace.RecordEvent(soldier, BotTraceEventKind.BandageStart, "static_crew_pit", __instance.distFromTarget);
                        ApplyBandageLowPose(__instance, soldier, h, now);
                        return true;
                    }

                    if (VisionConfig.EnableEmergentDecisionEngine.Value && h.Emergent.HasDecision)
                    {
                        if (h.Emergent.CurrentDecision.Step0 != EmergentEngine.EmergentActionId.SelfBandage)
                            return false;

                        if (__instance.visibleTarget != null && __instance.distFromTarget <= 4.5f)
                        {
                            CountBandageBlocked(h.Ptr, now);
                            BotActionTrace.RecordEvent(soldier, BotTraceEventKind.BandageBlocked, "enemy_melee_range", __instance.distFromTarget);
                            return false;
                        }

                        if (ShouldDeferBandageForShortCoverHop(soldier, h, now))
                        {
                            CountBandageBlocked(h.Ptr, now);
                            BotActionTrace.RecordEvent(soldier, BotTraceEventKind.BandageBlocked, "short_cover_hop", __instance.distFromTarget);
                            return false;
                        }

                        BotActionTrace.RecordEvent(
                            soldier,
                            BotTraceEventKind.BandageStart,
                            soldier.IsOnCover() ? "in_cover" : "harm_approved",
                            __instance.distFromTarget);

                        ApplyBandageLowPose(__instance, soldier, h, now);
                        return true;
                    }

                    if (!CanSafelyBandageNow(__instance, soldier, now, out string blockReason, out float gfDist))
                    {
                        CountBandageBlocked(h.Ptr, now);
                        BotActionTrace.RecordEvent(soldier, BotTraceEventKind.BandageBlocked, blockReason, __instance.distFromTarget, gfDist);
                        return false;
                    }

                    if (ShouldDeferBandageForShortCoverHop(soldier, h, now))
                    {
                        CountBandageBlocked(h.Ptr, now);
                        BotActionTrace.RecordEvent(soldier, BotTraceEventKind.BandageBlocked, "short_cover_hop", __instance.distFromTarget, gfDist);
                        return false;
                    }

                    BotActionTrace.RecordEvent(
                        soldier,
                        BotTraceEventKind.BandageStart,
                        soldier.IsOnCover() ? "in_cover" : "safe_window",
                        __instance.distFromTarget,
                        gfDist);

                    ApplyBandageLowPose(__instance, soldier, h, now);
                }
                catch { }
                return true;
            }
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.UseBandages))]
        public static class Soldier_UseBandages_Patch
        {
            public static void Prefix(Soldier __instance, VirtualBandages __0)
            {
                try
                {
                    if (BehaviorTelemetry.IsEnabled && __instance != null && __instance.Pointer != IntPtr.Zero && __0 != null)
                        BehaviorTelemetry.RecordBandage(__instance, isSelf: true);
                    if (!VisionConfig.EnableMod.Value || __instance == null || __0 == null ||
                        !__instance.IsAI() || AiCore.IsAnyHumanPlayerSoldier(__instance) || !__instance.isBleeding || !__instance.IsAlive)
                        return;

                    if (!AiCore.IsLocallyOwnedBot(__instance) || AiCore.IsSoldierInVehicleOrTransition(__instance))
                        return;

                    if (!__instance.CanPlaySpecialAnim())
                        return;

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(__instance);
                    AiCore.InvalidateSoldierInventoryCache(h);
                    SoldierAI ai = h != null ? h.Ai : __instance.aiController;
                    if (ai != null)
                    {
                        ApplyBandageLowPose(ai, __instance, h, Time.time);
                    }
                }
                catch { }
            }
        }

        internal static bool TryResolvePointBlankTargetSoldier(
            SoldierAI ai,
            out Soldier enemySoldier,
            out bool isExposedEmplacementGunner)
        {
            enemySoldier = null;
            isExposedEmplacementGunner = false;
            if (ai == null || ai.visibleTarget == null)
                return false;

            Soldier s = ai.visibleTarget.TryCast<Soldier>();
            if (s != null)
            {
                if (!s.IsAlive || s.HasSurrended())
                    return false;

                if (!s.IsOnVehicle())
                {
                    enemySoldier = s;
                    return true;
                }

                Seats seat = s.currentVehicleSeat;
                Vehicle v = s.GetCurrentVehicle();
                if (seat != null && seat.showUnitSet && (v == null || v.TryCast<MovableVehicle>() == null))
                {
                    enemySoldier = s;
                    isExposedEmplacementGunner = true;
                    return true;
                }
                return false;
            }

            Vehicle veh = ai.visibleTarget.TryCast<Vehicle>();
            if (veh != null && veh.TryCast<MovableVehicle>() == null && veh.seats != null)
            {
                var seats = veh.seats;
                for (int i = 0; i < seats.Length; i++)
                {
                    Seats seat = seats[i];
                    if (seat != null && seat.showUnitSet && seat.unitSet != null &&
                        seat.unitSet.IsAlive && !seat.unitSet.HasSurrended())
                    {
                        enemySoldier = seat.unitSet;
                        isExposedEmplacementGunner = true;
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsEngagedInPointBlankMelee(
            SoldierAI ai,
            Soldier soldier,
            float dist,
            out Soldier enemySoldier,
            out float lungeRange,
            out float ceaseFireRange,
            out float strikeRange,
            out int meleeSlotIndex)
        {
            enemySoldier = null;
            lungeRange = 0f;
            ceaseFireRange = 0f;
            strikeRange = 0f;
            meleeSlotIndex = 0;

            if (!VisionConfig.EnablePointBlankMelee.Value ||
                !AiCore.IsUnityAlive(ai) ||
                !AiCore.IsUnityAlive(soldier) ||
                dist > 6.0f ||
                AiCore.GetRawVisibleTargetPtr(ai) == IntPtr.Zero ||
                AiCore.IsUnityAlive(ai.HeldMortar) ||
                AiCore.IsSoldierInVehicleOrTransition(soldier) ||
                soldier.UsingBipod() ||
                soldier.IsBipodTransitioning() ||
                soldier.HasSurrended() ||
                soldier.IsCarryingBody() ||
                soldier.IsCarried())
            {
                return false;
            }

            AiCore.SoldierFastHandles meleeEvalH = AiCore.GetOrCreateSoldierHandles(soldier);
            int curFrame = AiCore.FastFrameCount;
            if (meleeEvalH != null && curFrame > 0 && meleeEvalH.Combat.LastMeleeEvalFrame == curFrame)
            {
                if (!meleeEvalH.Combat.CachedInPointBlankMelee)
                    return false;

                Soldier cachedEnemy = meleeEvalH.Combat.CachedMeleeEnemy;
                AiCore.SoldierFastHandles cachedEnemyH = AiCore.IsUnityAlive(cachedEnemy) ? AiCore.GetOrCreateSoldierHandles(cachedEnemy) : null;
                if (!AiCore.IsUnityAlive(cachedEnemy) ||
                    !AiCore.IsAliveFast(cachedEnemy) ||
                    CombatAndSupportPolicy.ShouldCancelAttackOnSurrenderingEnemy(
                        cachedEnemy.HasSurrended(),
                        AiCore.FastTime,
                        cachedEnemyH != null ? cachedEnemyH.SurrenderedSinceTime : 0f,
                        0.35f))
                {
                    if (ai.knifeCharge)
                        ai.knifeCharge = false;
                    return false;
                }

                enemySoldier = cachedEnemy;
                lungeRange = meleeEvalH.Combat.CachedMeleeLungeRange;
                ceaseFireRange = meleeEvalH.Combat.CachedMeleeCeaseFireRange;
                strikeRange = meleeEvalH.Combat.CachedMeleeStrikeRange;
                meleeSlotIndex = meleeEvalH.Combat.CachedMeleeSlotIndex;
                return true;
            }

            if (meleeEvalH != null && curFrame > 0)
            {
                meleeEvalH.Combat.LastMeleeEvalFrame = curFrame;
                meleeEvalH.Combat.CachedInPointBlankMelee = false;
                meleeEvalH.Combat.CachedMeleeEnemy = null;
            }

            if (!TryResolvePointBlankTargetSoldier(ai, out enemySoldier, out bool isExposedEmplacementGunner))
                return false;

            Transform solTr = (meleeEvalH != null && AiCore.IsUnityAlive(meleeEvalH.Tr)) ? meleeEvalH.Tr : soldier.transform;
            AiCore.SoldierFastHandles enemyH = AiCore.GetOrCreateSoldierHandles(enemySoldier);
            Transform enTr = (enemyH != null && AiCore.IsUnityAlive(enemyH.Tr)) ? enemyH.Tr : enemySoldier.transform;
            if (!AiCore.IsUnityAlive(solTr) || !AiCore.IsUnityAlive(enTr))
                return false;

            Vector3 myPos = AiCore.FastGetPosition(solTr);
            Vector3 enemyPos = AiCore.FastGetPosition(enTr);
            if (AiCore.Abs(enemyPos.y - myPos.y) > 1.65f)
                return false;

            float now = AiCore.FastTime;
            if (CombatAndSupportPolicy.ShouldCancelAttackOnSurrenderingEnemy(
                    enemySoldier.HasSurrended(),
                    now,
                    enemyH != null ? enemyH.SurrenderedSinceTime : 0f,
                    0.35f))
            {
                if (ai.knifeCharge)
                    ai.knifeCharge = false;
                return false;
            }
            bool hasBayonet = soldier.HasBayonetReady;
            bool holdsMelee = soldier.HoldsMeleeWeapon;
            bool isChargingOrder = soldier.IsCharging();
            GenericGun heldGun = soldier.GetHeldGun();
            bool hasHeldGun = AiCore.IsUnityAlive(heldGun);
            bool isPistol = hasHeldGun && heldGun.IsPistol();
            bool gunEmptyOrReloading = AiCore.IsHeldGunEmptyOrReloading(soldier, heldGun);
            if (meleeEvalH != null && now < meleeEvalH.Combat.MeleeWhiffFallbackUntil && !gunEmptyOrReloading && !holdsMelee)
            {
                if (ai.knifeCharge)
                    ai.knifeCharge = false;
                return false;
            }
            // When facing an exposed static-emplacement gunner while holding a loaded firearm
            // (and not charging or holding a melee weapon), shoot point-blank instead of lunging into the tripod!
            if (isExposedEmplacementGunner && !gunEmptyOrReloading && !holdsMelee && !isChargingOrder)
                return false;

            // CRITICAL: Use heldGun.boltActionRequired (isManualBoltOperated && bolt_required @ 0x180876300),
            // NEVER raw heldGun.bolt_required!
            bool boltCyclingClose = soldier.CantAimDueToBoltActionUsage ||
                                    (hasHeldGun && (heldGun.boltActionRequired || heldGun.IsReloadingOrUsingBolt()));

            string myFac = AiCore.GetCachedFaction(soldier);
            bool hasCloseGunfire = VisionPatches.TryGetNearestEnemyGunfire(myPos, myFac, 15.0f, 2.5f, out float nearGunfireDist) ||
                                   VisionPatches.HasFiredRecently(enemySoldier, 2.5f);

            const float unbayonetedStrikeRange = 1.15f;
            const float meleeWeaponStrikeRange = 1.28f;
            const float bayonetStrikeRange = 1.68f;

            if (holdsMelee)
            {
                lungeRange = 5.6f;
                ceaseFireRange = 5.6f;
                strikeRange = meleeWeaponStrikeRange;
            }
            else if (isPistol && !gunEmptyOrReloading && !hasBayonet)
            {
                // Keep firing a loaded pistol at CQB range unless already inside physical contact reach.
                lungeRange = isChargingOrder ? 1.45f : 0.95f;
                ceaseFireRange = 0.72f;
                strikeRange = unbayonetedStrikeRange;
            }
            else if (isChargingOrder)
            {
                lungeRange = hasBayonet ? 5.2f : 3.6f;
                ceaseFireRange = (gunEmptyOrReloading || boltCyclingClose) ? 4.5f : 2.5f;
                strikeRange = hasBayonet ? bayonetStrikeRange : unbayonetedStrikeRange;
            }
            else if (gunEmptyOrReloading)
            {
                lungeRange = hasBayonet ? 4.2f : 3.2f;
                ceaseFireRange = lungeRange;
                strikeRange = hasBayonet ? bayonetStrikeRange : unbayonetedStrikeRange;
            }
            else if (hasCloseGunfire)
            {
                // Active gunfire within 15m while holding a loaded firearm (and NOT on a squad bayonet charge):
                // Keep point-shooting unless the enemy physically enters strike reach.
                strikeRange = hasBayonet ? bayonetStrikeRange : unbayonetedStrikeRange;
                lungeRange = boltCyclingClose ? (hasBayonet ? 2.35f : 1.85f) : (hasBayonet ? 1.85f : 1.55f);
                ceaseFireRange = boltCyclingClose ? lungeRange : (strikeRange + 0.10f);

                if (dist > lungeRange && dist <= 4.2f)
                {
                    AiCore.SoldierFastHandles supH = AiCore.GetOrCreateSoldierHandles(soldier);
                    if (supH != null && now >= supH.Combat.NextMeleeSuppressCountTime)
                    {
                        supH.Combat.NextMeleeSuppressCountTime = now + 2.5f;
                        CloseGunfireMeleeSuppressedCount++;
                    }
                    BotActionTrace.RecordEvent(soldier, BotTraceEventKind.MeleeSuppressed, "close_gunfire", dist, nearGunfireDist);
                    return false;
                }
            }
            else
            {
                // Quiet CQB / indoor corner encounter with no surrounding gunfire
                strikeRange = hasBayonet ? bayonetStrikeRange : unbayonetedStrikeRange;
                lungeRange = boltCyclingClose ? (hasBayonet ? 3.1f : 2.2f) : (hasBayonet ? 2.55f : 1.80f);
                ceaseFireRange = boltCyclingClose ? lungeRange : (strikeRange + 0.10f);
            }

            if (isExposedEmplacementGunner)
            {
                strikeRange = AiCore.Max(strikeRange, 1.55f);
                lungeRange = AiCore.Max(lungeRange, strikeRange + 0.35f);
            }

            if (dist > lungeRange)
                return false;

            // 1-on-1 CQB melee discipline: never lunge into 1-vs-many melee when holding a loaded firearm.
            if (!gunEmptyOrReloading && !holdsMelee && dist > 2.0f)
            {
                int nearbyEnemies = 0;
                int wCount = AiCore.WorldSoldierCount;
                var wSoldiers = AiCore.WorldSoldiers;
                for (int i = 0; i < wCount; i++)
                {
                    if (wSoldiers[i].Ptr == IntPtr.Zero || !AiCore.AreEnemyFactions(myFac, wSoldiers[i].Faction))
                        continue;
                    Soldier ws = wSoldiers[i].Ref;
                    if (!AiCore.IsUnityAlive(ws) || !ws.IsAlive || ws.HasSurrended())
                        continue;
                    if (AiCore.VecDistSq(in wSoldiers[i].Pos, in enemyPos) <= 36.0f && ++nearbyEnemies >= 2)
                        return false;
                }
            }

            // Anti-stacking cap: allow at most 2 friendly bots to actively melee the same target;
            // additional bots keep squad spacing and cover with firearms instead of dogpiling.
            if (!TryClaimMeleeTargetSlot(soldier, enemySoldier, now, out meleeSlotIndex))
                return false;

            if (!isExposedEmplacementGunner)
            {
                Vector3 eyeMy = AiCore.VecAddScaled(in myPos, in AiCore.VecUp, 1.05f);
                Vector3 eyeEn = AiCore.VecAddScaled(in enemyPos, in AiCore.VecUp, 1.05f);
                Vector3 toEnemy = AiCore.VecSub(in eyeEn, in eyeMy);
                float checkDist = AiCore.Min(dist - 0.25f, 3.5f);
                Transform solRoot = (meleeEvalH != null && AiCore.IsUnityAlive(meleeEvalH.RootTr)) ? meleeEvalH.RootTr : solTr.root;
                if (checkDist > 0.30f &&
                    AiCore.IsDirectionBlockedByEnvironment(eyeMy, AiCore.VecNorm(in toEnemy), checkDist, solRoot))
                {
                    return false;
                }
            }

            if (meleeEvalH != null && curFrame > 0)
            {
                meleeEvalH.Combat.CachedInPointBlankMelee = true;
                meleeEvalH.Combat.CachedMeleeEnemy = enemySoldier;
                meleeEvalH.Combat.CachedMeleeLungeRange = lungeRange;
                meleeEvalH.Combat.CachedMeleeCeaseFireRange = ceaseFireRange;
                meleeEvalH.Combat.CachedMeleeStrikeRange = strikeRange;
                meleeEvalH.Combat.CachedMeleeSlotIndex = meleeSlotIndex;
            }

            BotActionTrace.RecordEvent(
                soldier,
                BotTraceEventKind.MeleeEnter,
                isChargingOrder ? "charge_order" : (gunEmptyOrReloading ? "gun_empty" : "point_blank"),
                dist,
                nearGunfireDist);
            return true;
        }

        private static void TryExecuteMeleeAttack(SoldierAI ai, Soldier soldier, Soldier enemy)
        {
            if (ai == null || !AiCore.IsLocallyOwnedBot(soldier) || enemy == null)
                return;

            Vector3 toEnemy = enemy.transform.position - soldier.transform.position;
            toEnemy.y = 0f;
            if (toEnemy.sqrMagnitude > 0.01f)
            {
                AiCore.RotateSoldierClamped(soldier, toEnemy, Time.deltaTime * 2.0f, 380f);
                if (AiCore.HorizontalAngleToDirection(soldier, toEnemy) > 24f)
                    return;
            }

            // Native Soldier+<MeleeDamageCR>d__489 (0x18077EDDA) casts a horizontal 0.30m-radius OverlapCapsule
            // forward from Soldier.FacePosition() (animated headBone.position @ [rdx+160h]). Standing FacePosition().y (~1.62m)
            // puts the capsule bottom at ~1.12m, passing completely over prone/crouched enemies or seated low tripod gunners!
            // Crouch first and wait briefly so the animated headBone drops within strike height.
            bool isSeatedLowGunner = enemy.IsOnVehicle() && (soldier.FacePosition().y - enemy.FacePosition().y) > 0.38f;
            if (enemy.m_pose == SoldierPose.Prone || enemy.m_pose == SoldierPose.Crouch || isSeatedLowGunner)
            {
                if (soldier.m_pose != SoldierPose.Crouch || ai.actualPose != SoldierPose.Crouch)
                    SetBotPose(ai, soldier, SoldierPose.Crouch, true, priority: SoldierStancePriority.EmergencyReflex);

                if (AiCore.CanBotChangePoseAutonomously(soldier) &&
                    ((!enemy.IsOnVehicle() && (soldier.FacePosition().y - enemy.transform.position.y) > 1.34f) ||
                     (isSeatedLowGunner && soldier.m_pose != SoldierPose.Crouch)))
                {
                    return;
                }
            }

            bool shouldBlock = (enemy.DoingMelee() || enemy.HoldsMeleeWeapon || enemy.HasBayonetReady) &&
                               ai.MeleeBlockWindow();
            if (soldier.CanBlock)
            {
                soldier.SetAiming(shouldBlock);
            }
            if (shouldBlock || soldier.IsBlocking || soldier.isInHandsAnimation || soldier.isInBodyAnimation)
                return;

            AiCore.SoldierFastHandles meleeH = AiCore.GetOrCreateSoldierHandles(soldier);
            if (meleeH == null || Time.time < meleeH.Combat.NextMeleeAttemptTime)
                return;

            if (!AiCore.TryConsumeBotRpcBudget(0.25f))
            {
                meleeH.Combat.NextMeleeAttemptTime = Time.time + 0.12f;
                return;
            }

            meleeH.Combat.NextMeleeAttemptTime = Time.time + 0.45f;
            if (soldier.isSprinting)
                soldier.isSprinting = false;
            soldier.SetGunTriggerPressed(false);
            AiCore.InvokeSoldierMelee(soldier);
            MeleeAttacksTriggered++;

            float swingNow = Time.time;
            if (meleeH.Combat.LastMeleeSwingTargetPtr == enemy.Pointer && (swingNow - meleeH.Combat.LastMeleeSwingTime) < 3.5f)
            {
                if (meleeH.Combat.ConsecutiveMeleeSwingsOnTarget < 250)
                    meleeH.Combat.ConsecutiveMeleeSwingsOnTarget++;
            }
            else
            {
                meleeH.Combat.LastMeleeSwingTargetPtr = enemy.Pointer;
                meleeH.Combat.ConsecutiveMeleeSwingsOnTarget = 1;
            }
            meleeH.Combat.LastMeleeSwingTime = swingNow;
            if (meleeH.Combat.ConsecutiveMeleeSwingsOnTarget >= 3 &&
                enemy.IsAlive &&
                !enemy.IsInjured)
            {
                meleeH.Combat.MeleeWhiffFallbackUntil = swingNow + 4.0f;
                meleeH.Combat.ConsecutiveMeleeSwingsOnTarget = 0;
                if (swingNow >= meleeH.NextAnomalyAlertTime)
                {
                    meleeH.NextAnomalyAlertTime = swingNow + 8.0f;
                    AiCore.AnomalyMeleeCount++;
                    BotActionTrace.RecordEvent(soldier, BotTraceEventKind.AnomalyAlert, "melee_whiff_loop", Mathf.Sqrt(toEnemy.sqrMagnitude), 3f);
                }
            }
        }

        internal static bool ExecuteSoldierPointBlankCqbStep(
            SoldierAI ai,
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            float dist,
            float now)
        {
            if (!IsEngagedInPointBlankMelee(
                    ai,
                    soldier,
                    dist,
                    out Soldier meleeEnemy,
                    out _,
                    out _,
                    out float seqStrikeRange,
                    out int seqMeleeSlot) ||
                meleeEnemy == null)
            {
                return false;
            }

            ai.knifeCharge = soldier.HoldsMeleeWeapon || soldier.HasBayonetReady;
            ai.moveLookingTarget = true;

            if (!soldier.HasBayonetReady &&
                !soldier.HoldsMeleeWeapon &&
                soldier.InventoryKnife != null &&
                !soldier.isInHandsAnimation)
            {
                GenericGun heldGun = soldier.GetHeldGun();
                bool gunEmpty = AiCore.IsHeldGunEmptyOrReloading(soldier, heldGun);
                // Only holster firearm for inventory knife if the held gun is actually empty/reloading;
                // if loaded at point-blank, buttstroke with Melee() or keep point-shooting!
                if (gunEmpty && AiCore.TryConsumeBotRpcBudget(0.35f))
                {
                    soldier.ToggleInventoryKnife();
                }
            }

            UpdatePointBlankMeleeEngagement(
                ai,
                soldier,
                h ?? AiCore.GetOrCreateSoldierHandles(soldier),
                meleeEnemy,
                dist,
                seqStrikeRange,
                seqMeleeSlot,
                now,
                isPerFrameHook: false);
            return true;
        }

        [HarmonyPatch]
        public static class Soldier_MeleeDamageCR_Patch
        {
            private static Type _stateType;
            private static PropertyInfo _propState;
            private static PropertyInfo _propThis;
            private static PropertyInfo _propMountedBlade;
            private static PropertyInfo _propDist;
            private static PropertyInfo _propLockedOn;
            private static PropertyInfo _propDam;
            private static PropertyInfo _propHitTime;
            private static bool _hasBetaLockOnStateMachine;
            private static int _offState = int.MinValue;
            private static int _offLockedOn = int.MinValue;
            private static int _offHitTime = int.MinValue;

            [HarmonyTargetMethod]
            public static MethodBase TargetMethod()
            {
                MethodInfo m = AiCore.ResolveCoroutineMoveNext(typeof(Soldier), "_MeleeDamageCR_d__", out _stateType);
                if (m == null || _stateType == null)
                    return null;
                _propState = _stateType.GetProperty("__1__state", BindingFlags.Public | BindingFlags.Instance);
                _propThis = _stateType.GetProperty("__4__this", BindingFlags.Public | BindingFlags.Instance);
                _propMountedBlade = _stateType.GetProperty("mountedBlade", BindingFlags.Public | BindingFlags.Instance);
                _propDist = _stateType.GetProperty("dist", BindingFlags.Public | BindingFlags.Instance);
                _propLockedOn = _stateType.GetProperty("lockedOn", BindingFlags.Public | BindingFlags.Instance);
                _propDam = _stateType.GetProperty("dam", BindingFlags.Public | BindingFlags.Instance);
                _propHitTime = _stateType.GetProperty("_hit_5__4", BindingFlags.Public | BindingFlags.Instance);
                _hasBetaLockOnStateMachine = _propLockedOn != null;
                return (_propState != null && _propThis != null && _propMountedBlade != null && _propDist != null) ? m : null;
            }

            public static void Prefix(Il2CppObjectBase __instance)
            {
                try
                {
                    if (__instance == null || __instance.Pointer == IntPtr.Zero || _propState == null || _propThis == null)
                        return;

                    if (_offState == int.MinValue)
                        _offState = AiCore.ResolveIl2CppFieldOffset(_stateType, "<>1__state");
                    int curState = _offState > 0 ? Marshal.ReadInt32(__instance.Pointer + _offState) : (int)_propState.GetValue(__instance);
                    if (!_hasBetaLockOnStateMachine)
                    {
                        if (curState != 1)
                            return;
                    }
                    else if (curState != 1 && curState != 2)
                    {
                        return;
                    }

                    bool hasLockedOn = false;
                    if (_hasBetaLockOnStateMachine)
                    {
                        if (_offLockedOn == int.MinValue)
                            _offLockedOn = AiCore.ResolveIl2CppFieldOffset(_stateType, "lockedOn");
                        if (_offHitTime == int.MinValue)
                            _offHitTime = AiCore.ResolveIl2CppFieldOffset(_stateType, "<hit>5__4");

                        hasLockedOn = _offLockedOn > 0
                            ? Marshal.ReadIntPtr(__instance.Pointer + _offLockedOn) != IntPtr.Zero
                            : (_propLockedOn != null && _propLockedOn.GetValue(__instance) != null);

                        float hitTime = 0f;
                        if (curState == 1 && hasLockedOn)
                        {
                            hitTime = _offHitTime > 0
                                ? BitConverter.Int32BitsToSingle(Marshal.ReadInt32(__instance.Pointer + _offHitTime))
                                : (_propHitTime != null ? (float)_propHitTime.GetValue(__instance) : 0f);
                        }

                        if (!CombatAndSupportPolicy.ShouldRunMeleeDamageImpactHook(
                                curState,
                                _hasBetaLockOnStateMachine,
                                hasLockedOn,
                                AiCore.FastTime,
                                hitTime))
                        {
                            return;
                        }
                    }

                    if (!VisionConfig.EnableMod.Value || !VisionConfig.EnablePointBlankMelee.Value)
                        return;

                    Soldier s = _propThis.GetValue(__instance) as Soldier;
                    if (s == null || AiCore.IsAnyHumanPlayerSoldier(s))
                        return;

                    bool isEmpGunner = false;
                    if (s.aiController != null &&
                        TryResolvePointBlankTargetSoldier(s.aiController, out Soldier target, out isEmpGunner) &&
                        target != null)
                    {
                        AiCore.SoldierFastHandles tgtH = AiCore.GetOrCreateSoldierHandles(target);
                        if (CombatAndSupportPolicy.ShouldCancelAttackOnSurrenderingEnemy(
                                target.HasSurrended(),
                                AiCore.FastTime,
                                tgtH != null ? tgtH.SurrenderedSinceTime : 0f,
                                0.35f))
                        {
                            s.aiController.knifeCharge = false;
                            s.aiController.visibleTarget = null;
                            _propLockedOn?.SetValue(__instance, null);
                            _propDist.SetValue(__instance, 0f);
                            _propDam?.SetValue(__instance, 0f);
                            return;
                        }

                        Vector3 toTarget = target.transform.position - s.transform.position;
                        toTarget.y = 0f;
                        if (toTarget.sqrMagnitude > 0.01f &&
                            toTarget.sqrMagnitude <= 2.6f * 2.6f &&
                            AiCore.HorizontalAngleToDirection(s, toTarget) <= 55f)
                        {
                            AiCore.RotateSoldierClamped(s, toTarget, Mathf.Min(Time.deltaTime * 2.5f, 0.05f), 420f);
                        }
                    }

                    Transform mountedBlade = _propMountedBlade.GetValue(__instance) as Transform;
                    if (!hasLockedOn && mountedBlade == null)
                    {
                        float minReach = isEmpGunner ? 1.50f : 1.15f;
                        float curDist = (float)_propDist.GetValue(__instance);
                        if (curDist < minReach)
                            _propDist.SetValue(__instance, minReach);
                    }
                }
                catch { }
            }
        }

        internal static bool TryExecuteComradeLiberationStep(
            SoldierAI ai,
            Soldier rescuer,
            AiCore.SoldierFastHandles rescH,
            Soldier targetSurr,
            float dSq,
            float maxApproachDistSq,
            float timeoutSeconds,
            bool canApproach,
            float now,
            out bool liberatedNow)
        {
            liberatedNow = false;
            if (rescuer == null || targetSurr == null)
                return false;

            if (dSq <= 3.8f * 3.8f)
            {
                if (rescH != null)
                    rescH.Combat.LiberateMoveStartTime = 0f;
                if (ai != null && ai.moveDirectlyToward_end > now)
                    ai.moveDirectlyToward_end = 0f;
                if (AiCore.TryConsumeBotRpcBudget(0.45f))
                {
                    Squad sq = rescuer.joinedSquad;
                    string sqId = sq != null ? sq.InstanceID.ToString() : "";
                    targetSurr.UnSurrenderSynched(sqId);
                    ComradesLiberated++;
                    AddCombatExperienceBonus(rescuer, 30f);
                    liberatedNow = true;
                }
                return true;
            }

            if (canApproach && dSq <= maxApproachDistSq)
            {
                if (rescH == null || now < rescH.Combat.LiberateMoveCooldownUntil)
                    return false;

                if (rescH.Combat.LiberateMoveStartTime <= 0f)
                {
                    rescH.Combat.LiberateMoveStartTime = now;
                }
                else if (now - rescH.Combat.LiberateMoveStartTime > timeoutSeconds)
                {
                    rescH.Combat.LiberateMoveStartTime = 0f;
                    rescH.Combat.LiberateMoveCooldownUntil = now + 20.0f;
                    return false;
                }

                AiCore.MoveBotTowardPosition(ai, rescuer, targetSurr.transform.position, 2.0f, 2.8f);
                return true;
            }

            return false;
        }

        // =====================================================================
        // Shell-Shocked & Skittish Dynamic Surrender Helper
        // =====================================================================
        private static bool TryEvaluateShellShockSurrender(
            SoldierAI ai,
            Soldier soldier,
            SoldierPersonality personality,
            float vet01,
            float suppression)
        {
            if (ai == null ||
                AiCore.IsSoldierInVehicleOrTransition(soldier) ||
                soldier.HasSurrended() ||
                soldier.IsCharging() ||
                soldier.IsSquadLeader())
            {
                return false;
            }

            // Officers and fearless/fanatic archetypes never surrender dynamically
            if (personality == SoldierPersonality.Leader_Spearhead ||
                personality == SoldierPersonality.Leader_Tactician ||
                personality == SoldierPersonality.Leader_OldGuard ||
                personality == SoldierPersonality.Assaulter_Shock ||
                personality == SoldierPersonality.Gunner_Anchor ||
                personality == SoldierPersonality.Medic_Heroic)
            {
                return false;
            }

            bool isSkittish = personality == SoldierPersonality.Rifleman_Cautious ||
                              personality == SoldierPersonality.Medic_Triage;
            if (isSkittish && VisionConfig.VeterancyCuresSkittishness.Value && vet01 >= 0.35f)
            {
                isSkittish = false;
            }

            FactionCommandProfile doc = GetFactionCommandProfile(soldier.faction);
            bool isFanaticDoctrine = doc.PreferAmbushWhenAlone && doc.BayonetBreachCostMult <= 0.78f;

            GenericGun heldGun = soldier.GetHeldGun();
            bool isCompletelyOutOfAmmo = heldGun != null &&
                                         heldGun.GetCurrentAmmoCount() <= 0 &&
                                         soldier.IsOutOfAmmosFor(heldGun);
            bool isBleeding = soldier.isBleeding || soldier.GetBleedValue() > 0.01f;
            bool isBleedingOrDry = isBleeding ||
                                   heldGun == null ||
                                   isCompletelyOutOfAmmo ||
                                   (heldGun.GetCurrentAmmoCount() <= 0 && soldier.MustReload());

            // Fanatic doctrines (Japan, Gurkha, Finland) never surrender unless critically wounded/bleeding under extreme suppression.
            // Pre-1945 non-bleeding Japan with AllowGyokusaiDesperation may still evaluate the close-range last-stand bayonet swap.
            bool canJapanLastStandSwapOnly = !isBleeding &&
                                             doc.NationSpecial == NationSpecialKind.JapanLastStandBanzai &&
                                             doc.AllowGyokusaiDesperation &&
                                             suppression >= 74f;
            if (isFanaticDoctrine && !isBleeding && !canJapanLastStandSwapOnly)
            {
                return false;
            }

            bool isGreenRookie = !isSkittish && vet01 < 0.20f;
            bool isDryRegular = !isSkittish && !isGreenRookie && isCompletelyOutOfAmmo && vet01 < 0.45f;
            bool isEncircledRegular = !isSkittish && !isGreenRookie && !isDryRegular && vet01 < 0.60f && !isFanaticDoctrine;
            if (!isSkittish && !isGreenRookie && !isDryRegular && !isEncircledRegular && !canJapanLastStandSwapOnly)
            {
                return false;
            }

            float reqSupp;
            if (isSkittish)
            {
                float vetBonus = VisionConfig.VeterancyCuresSkittishness.Value ? (vet01 * 24f) : 0f;
                reqSupp = (isBleedingOrDry ? 52f : 68f) + vetBonus;
            }
            else if (isDryRegular)
            {
                reqSupp = 62f + (vet01 * 20f);
            }
            else if (isEncircledRegular)
            {
                reqSupp = isBleedingOrDry ? 55f : 72f;
            }
            else
            {
                reqSupp = isBleedingOrDry ? 70f : 86f;
            }

            if (isFanaticDoctrine)
            {
                reqSupp += 22f;
            }

            reqSupp += doc.SurrenderSuppDelta;
            string myFaction = AiCore.GetCachedFaction(soldier);
            AiCore.BattleTheaterSnapshot surTheater = AiCore.GetBattleTheaterSnapshot();
            bool isKesselDefender = surTheater.Atmosphere == BattleAtmosphereArchetype.KesselEncircledPocket &&
                                    !string.IsNullOrEmpty(surTheater.DefendersFactionId) &&
                                    AiCore.AreSameSideFactions(myFaction, surTheater.DefendersFactionId);
            string theaterOppFaction = string.Empty;
            if (!string.IsNullOrEmpty(surTheater.DefendersFactionId) && AiCore.AreSameSideFactions(myFaction, surTheater.DefendersFactionId))
                theaterOppFaction = surTheater.InvadersFactionId ?? string.Empty;
            else if (!string.IsNullOrEmpty(surTheater.InvadersFactionId) && AiCore.AreSameSideFactions(myFaction, surTheater.InvadersFactionId))
                theaterOppFaction = surTheater.DefendersFactionId ?? string.Empty;

            if (isCompletelyOutOfAmmo && isKesselDefender)
            {
                reqSupp -= 10f;
            }
            float baseReqSupp = Mathf.Clamp(reqSupp, 42f, 98f);

            if (!canJapanLastStandSwapOnly && suppression < baseReqSupp)
            {
                return false;
            }

            AiCore.SoldierFastHandles surH = AiCore.GetOrCreateSoldierHandles(soldier);
            IntPtr ptr = soldier.Pointer;
            float now = Time.time;
            if (surH == null || now < surH.Combat.NextSurrenderCheckTime || now < surH.SectorOverrunLastStandUntil)
            {
                return false;
            }
            surH.Combat.NextSurrenderCheckTime = now + 1.50f;

            AiCore.EnsureWorldSnapshot();
            int sqCount = AiCore.WorldSquadCount;
            if (sqCount == 0)
            {
                return false;
            }

            Vector3 myPos = soldier.transform.position;
            int enemyCloseCount = 0;
            int friendlyCloseCount = 0;
            float closestEnemyDistSq = 9999f;
            Vector3 closestEnemyPos = myPos;
            string closestEnemyFaction = null;
            var squads = AiCore.WorldSquads;
            var soldiers = AiCore.WorldSoldiers;

            for (int s = 0; s < sqCount; s++)
            {
                ref AiCore.SquadSnapshot sqSnap = ref squads[s];
                if (sqSnap.UnitCount == 0 || (sqSnap.RefPos - myPos).sqrMagnitude > 65f * 65f)
                    continue;

                int end = sqSnap.UnitStartIndex + sqSnap.UnitCount;
                for (int i = sqSnap.UnitStartIndex; i < end; i++)
                {
                    ref AiCore.SoldierSnapshot uSnap = ref soldiers[i];
                    if (uSnap.Ptr == ptr || uSnap.HasSurrendered)
                        continue;

                    float dSq = (uSnap.Pos - myPos).sqrMagnitude;
                    if (AiCore.AreSameSideFactions(myFaction, uSnap.Faction))
                    {
                        if (dSq <= 22f * 22f)
                        {
                            Soldier u = uSnap.Ref;
                            if (u != null)
                            {
                                SoldierPersonality allyPers = GetPersonality(u);
                                if (uSnap.IsSquadLeader ||
                                    allyPers == SoldierPersonality.Leader_Spearhead ||
                                    allyPers == SoldierPersonality.Leader_OldGuard)
                                {
                                    // Inspiring officer nearby keeps wavering soldiers in the fight
                                    return false;
                                }
                            }
                        }

                        if (dSq <= 16f * 16f)
                        {
                            friendlyCloseCount++;
                            if (friendlyCloseCount > 1)
                                return false;
                        }
                    }
                    else if (!uSnap.IsInjured &&
                             !string.IsNullOrEmpty(uSnap.Faction) &&
                             AiCore.AreEnemyFactions(myFaction, uSnap.Faction) &&
                             dSq <= 18f * 18f &&
                             Mathf.Abs(uSnap.Pos.y - myPos.y) <= 6.5f)
                    {
                        enemyCloseCount++;
                        if (dSq < closestEnemyDistSq)
                        {
                            closestEnemyDistSq = dSq;
                            closestEnemyPos = uSnap.Pos;
                            closestEnemyFaction = uSnap.Faction;
                        }
                    }
                }
            }

            Soldier player = Soldier.CurrentControlledSoldierOrNull();
            if (player != null && player.IsAlive && player.Pointer != ptr && !player.HasSurrended() && player.transform != null)
            {
                float pDistSq = (player.transform.position - myPos).sqrMagnitude;
                string playerFaction = AiCore.GetCachedFaction(player);
                if (AiCore.AreSameSideFactions(myFaction, playerFaction))
                {
                    if (pDistSq <= 18f * 18f)
                        return false;
                }
                else if (pDistSq <= 18f * 18f && AiCore.AreEnemyFactions(myFaction, playerFaction))
                {
                    enemyCloseCount++;
                    if (pDistSq < closestEnemyDistSq)
                    {
                        closestEnemyDistSq = pDistSq;
                        closestEnemyPos = player.transform.position;
                        closestEnemyFaction = playerFaction;
                    }
                }
            }

            if (enemyCloseCount < 1 || friendlyCloseCount > 1)
            {
                return false;
            }

            if (isEncircledRegular && (enemyCloseCount < 4 || friendlyCloseCount > 0 || closestEnemyDistSq > 12.0f * 12.0f))
            {
                return false;
            }

            bool isOverrun = isEncircledRegular ||
                             enemyCloseCount > friendlyCloseCount ||
                             (closestEnemyDistSq <= 10.5f * 10.5f && isBleedingOrDry);
            if (!isOverrun)
            {
                return false;
            }

            // Japan Last-Stand Banzai Swap (non-Kuribayashi only): surrounded IJA fighters turn shell-shock surrender
            // at close range into a desperate bayonet/knife charge rather than capitulating.
            if (doc.NationSpecial == NationSpecialKind.JapanLastStandBanzai &&
                doc.AllowGyokusaiDesperation &&
                !soldier.isBleeding &&
                suppression >= 74f &&
                closestEnemyDistSq <= 18.0f * 18.0f &&
                closestEnemyPos != myPos)
            {
                SoldierAI banzaiAi = soldier.aiController;
                if (banzaiAi != null)
                {
                    banzaiAi.moveDirectlyToward_end = 0f;
                    banzaiAi.knifeCharge = soldier.HoldsMeleeWeapon || soldier.HasBayonetReady;
                    banzaiAi.moveLookingTarget = true;
                    AiCore.SetBotMoveOverride(surH, AiCore.BotMoveOverrideKind.GoapAction, closestEnemyPos, now + 4.0f);
                    SetBotPose(banzaiAi, soldier, SoldierPose.Idle, true, priority: SoldierStancePriority.EmergencyReflex);
                    soldier.SetAlertedFor(5.0f);
                    return true;
                }
            }

            if (canJapanLastStandSwapOnly)
            {
                return false;
            }

            if (VisionConfig.EnableFactionNetDoctrines.Value)
            {
                string oppFaction = !string.IsNullOrEmpty(closestEnemyFaction) ? closestEnemyFaction : theaterOppFaction;
                float matchupReqSupp = Mathf.Clamp(
                    reqSupp + SurrenderPolicy.ComputeMatchupSurrenderSuppDelta(
                        myFaction,
                        oppFaction,
                        isBleeding,
                        isCompletelyOutOfAmmo,
                        isKesselDefender),
                    42f,
                    98f);
                if (suppression < matchupReqSupp)
                {
                    return false;
                }
            }

            // Before surrendering at mid-close range (> 11m), able-bodied isolated soldiers first attempt
            // an "Oh Shit!" break-contact sprint rearward (with smoke if carried) toward friendly lines/cover!
            if (ModCompat.IsEnabled(VisionConfig.EnableTacticalRetreatsAndRegroup, CompatYieldFlags.TacticalRetreatsAndRegroup) &&
                !soldier.isBleeding &&
                closestEnemyDistSq > 11.0f * 11.0f &&
                TryTriggerImmediateIndividualFallback(soldier, myPos))
            {
                return true;
            }

            float detRoll01 = (AiCore.GetDeterministicHash(ptr, 731) & 0xFFFF) / 65535.0f;
            if (VisionConfig.EnableFactionNetDoctrines.Value &&
                !SurrenderPolicy.ShouldAllowDynamicJapanSurrender(myFaction, isBleeding, isCompletelyOutOfAmmo, detRoll01))
            {
                return false;
            }

            if (!AiCore.TryConsumeBotRpcBudget(0.60f))
            {
                return false;
            }

            soldier.SetGunTriggerPressed(false);
            InvokeInternalBypassSurrender(soldier);
            ShellShockSurrendersCount++;

            if (VisionConfig.DebugLogging.Value)
            {
                string reason = isEncircledRegular
                    ? "Encircled Regular"
                    : (isSkittish ? "Skittish/Shell-Shocked" : "Green Rookie Overrun");
                AiCore.LogDebug("Surrender", $"{myFaction} soldier surrendered ({reason}, supp={suppression:F0}, enemiesWithin18m={enemyCloseCount}).");
            }

            return true;
        }

        // =====================================================================
        // Downed Casualty vs Surrender Animator State Fix
        // Native Root Causes (GameAssembly.dll):
        //  1) Soldier.SetIncapacitated(true) (0x180765290) sets life_total = 0 (IsAlive == false,
        //     IsInjured == true), triggers Base Layer 0 "Incapacitated", and disables Upper Body
        //     Layer 1 (m_Animator.SetLayerWeight(1, 0f) @ 0x180765A64) without clearing suppressionValue.
        //  2) BattleManager.SurrenderUnitsOnMissionAreas (0x1805961A0 on phase advance) and
        //     BattleManager.OnWin (0x1805937CB) call SurrenderSynched() on downed IsInjured casualties,
        //     and Soldier.Surrender() (0x18076A500) permits !IsAlive && IsInjured! Setting
        //     m_Animator.SetBool("Surrender", true) transitions Base Layer 0 out of "Incapacitated"
        //     into standing upright "Surrender" while LayerWeight(1) remains 0f and IsAlive remains false,
        //     leaving downed bots standing upright with arms down staring blankly into the distance!
        //  3) In Soldier+<UseSyryngeCR>d__571.MoveNext (0x1807A5466), enemy syringe capture calls
        //     patient.SurrenderSynched() BEFORE patient.SetIncapacitated(false) (0x1807A548B), which
        //     then overwrites m_pose to Crouch and calls SetAlertedFor(5.0f).
        //  4) Soldier.OnRetreat (0x180758650) sets surrended = true (+0x49E = 1) during the 3s despawn
        //     without setting Animator "Surrender", causing liberation / RefreshAnimatorState side effects.
        // =====================================================================
        internal static void ClearAllFriendlyTargetLocksOnSoldier(Soldier target)
        {
            if (ReferenceEquals(target, null) || target == null || target.Pointer == IntPtr.Zero)
                return;

            IntPtr targetPtr = target.Pointer;
            AiCore.EnsureWorldSnapshot();
            int count = AiCore.WorldSoldierCount;
            var soldiers = AiCore.WorldSoldiers;
            for (int i = 0; i < count; i++)
            {
                ref AiCore.SoldierSnapshot snap = ref soldiers[i];
                if (snap.Ptr == IntPtr.Zero || snap.Ptr == targetPtr)
                    continue;

                AiCore.SoldierFastHandles sh = snap.Handles;
                Soldier s = snap.Ref;
                SoldierAI ai = sh != null ? sh.Ai : (s != null ? s.aiController : null);

                if (sh != null)
                {
                    if (sh.Vision.LastKnownTarget.Target != null &&
                        sh.Vision.LastKnownTarget.Target.Pointer == targetPtr)
                    {
                        sh.Vision.LastKnownTarget = default;
                    }

                    if (!ReferenceEquals(sh.Combat.CachedMeleeEnemy, null) &&
                        sh.Combat.CachedMeleeEnemy != null &&
                        sh.Combat.CachedMeleeEnemy.Pointer == targetPtr)
                    {
                        sh.Combat.CachedMeleeEnemy = null;
                    }
                }

                if (!ReferenceEquals(ai, null) && ai != null && AiCore.GetRawVisibleTargetPtr(ai) == targetPtr)
                {
                    ai.visibleTarget = null;
                    ai.allowFireAtEnemy = false;
                    ai.targetInWeaponRange = false;
                    ai.aimingEnemy = false;
                    ai.shotFiresEnd = 0f;
                    if (s != null)
                    {
                        s.CurrentVisibleTarget = null;
                        s.SetGunTriggerPressed(false);
                    }
                    if (sh != null)
                        sh.Combat.RotateFireFrame.Frame = -1;
                }
                else if (s != null && s.CurrentVisibleTarget != null && s.CurrentVisibleTarget.Pointer == targetPtr)
                {
                    s.CurrentVisibleTarget = null;
                    s.SetGunTriggerPressed(false);
                }
            }

            if (_turretAiByTurretPtr.Count > 0)
            {
                foreach (var kvp in _turretAiByTurretPtr)
                {
                    TurretAI tAi = kvp.Value;
                    if (ReferenceEquals(tAi, null) || tAi == null)
                        continue;

                    Spottable curVis = tAi.CurrentVisibleTarget;
                    if (!ReferenceEquals(curVis, null) && curVis != null && curVis.Pointer == targetPtr)
                    {
                        tAi.CurrentVisibleTarget = null;
                        tAi.targetInWeaponRange = false;
                        if (tAi.turret != null)
                            tAi.turret.SetGunTriggerPressed(false, null);
                    }
                }
            }
        }

        private static bool IsDownedPatientUndergoingEnemySyringeCapture(Soldier patient, AiCore.SoldierFastHandles patH)
        {
            if (patient == null || patient.Pointer == IntPtr.Zero || patient.IsDead)
                return false;

            float now = Time.time;
            if (patH != null && now < patH.EnemySyringeCaptureUntil)
                return true;

            if (patient.transform != null)
            {
                string patFac = patH != null ? AiCore.GetCachedFaction(patH, now) : AiCore.GetCachedFaction(patient);
                if (!string.IsNullOrEmpty(patFac))
                {
                    Vector3 patPos = patient.transform.position;
                    const float maxCaptureDistSq = 6.5f * 6.5f;

                    Soldier localCtrl = Soldier.CurrentControlledSoldierOrNull();
                    if (localCtrl != null &&
                        localCtrl.Pointer != IntPtr.Zero &&
                        localCtrl.Pointer != patient.Pointer &&
                        localCtrl.IsAlive &&
                        !localCtrl.IsInjured &&
                        !localCtrl.HasSurrended() &&
                        localCtrl.transform != null)
                    {
                        string localFac = AiCore.GetCachedFaction(localCtrl);
                        if (!string.IsNullOrEmpty(localFac) &&
                            AiCore.AreEnemyFactions(patFac, localFac) &&
                            (localCtrl.transform.position - patPos).sqrMagnitude <= maxCaptureDistSq)
                        {
                            return true;
                        }
                    }

                    AiCore.EnsureWorldSnapshot();
                    int count = AiCore.WorldSoldierCount;
                    var soldiers = AiCore.WorldSoldiers;
                    for (int i = 0; i < count; i++)
                    {
                        ref AiCore.SoldierSnapshot snap = ref soldiers[i];
                        if (snap.Ptr == IntPtr.Zero ||
                            snap.Ptr == patient.Pointer ||
                            snap.IsInjured ||
                            snap.HasSurrendered ||
                            string.IsNullOrEmpty(snap.Faction) ||
                            !AiCore.AreEnemyFactions(patFac, snap.Faction))
                        {
                            continue;
                        }

                        Vector3 livePos = (snap.Handles != null && snap.Handles.Tr != null)
                            ? snap.Handles.Tr.position
                            : snap.Pos;
                        if ((livePos - patPos).sqrMagnitude <= maxCaptureDistSq)
                            return true;
                    }
                }
            }

            return false;
        }

        internal static void EnsureSurrenderedPrisonerAnimatorAndPose(Soldier s)
        {
            if (s == null || s.Pointer == IntPtr.Zero || !s.IsAlive || s.IsInjured || s.IsDead || !s.HasSurrended())
                return;

            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(s);
            if (h != null && h.IsRetreatDespawning)
                return;

            if (s.IsCarryingBody())
                s.CarryBody(null);

            s.SetGunTriggerPressed(false);
            s.pointGunEndTime = 0f;
            s.alertEndTime = 0f;

            SoldierAI ai = h != null ? h.Ai : s.aiController;
            if (!ReferenceEquals(ai, null) && ai != null)
            {
                ai.actualPose = SoldierPose.Idle;
                ai.moveDirectlyToward_end = 0f;
                ai.visibleTarget = null;
                ai.allowFireAtEnemy = false;
                ai.shotFiresEnd = 0f;
            }

            if (s.m_pose != SoldierPose.Idle && !AiCore.IsSoldierInVehicleOrTransition(s))
            {
                SetBotPose(ai, s, SoldierPose.Idle, forceImmediate: true, priority: SoldierStancePriority.EmergencyReflex, leaseSec: 0f, poseLerpTime: -1f);
            }

            Animator anim = s.m_Animator;
            if (anim != null)
            {
                if (anim.layerCount > 1)
                    anim.SetLayerWeight(1, 1.0f);
                anim.ResetTrigger("StartInjured");
                anim.SetBool("Injured", false);
                anim.SetBool("Surrended", true);
            }

            ClearAllFriendlyTargetLocksOnSoldier(s);
        }

        private static bool _inMatchEndWinSurrender;
        private static bool _inInternalSurrenderCall;
        private static string _matchEndWinnerFaction;

        internal static void ResetSurrenderPolicyFlags()
        {
            _inMatchEndWinSurrender = false;
            _inInternalSurrenderCall = false;
            _matchEndWinnerFaction = null;
            SectorLastStandsTriggeredCount = 0;
        }

        internal static void SetMatchEndWinSurrenderActive(bool active)
        {
            _inMatchEndWinSurrender = active;
        }

        internal static void SetMatchEndWinnerFaction(string winnerFaction)
        {
            _matchEndWinnerFaction = winnerFaction;
        }

        internal static bool IsMatchEndSurrenderActive()
        {
            return _inMatchEndWinSurrender || BattleManager.isBattleEnded;
        }

        internal static bool IsLosingSideAfterMatchEnd(string faction)
        {
            if (!BattleManager.isBattleEnded || string.IsNullOrEmpty(faction))
                return false;

            string win = !string.IsNullOrEmpty(_matchEndWinnerFaction)
                ? _matchEndWinnerFaction
                : BattleManager.battleResults.winnerFaction;
            return !string.IsNullOrEmpty(win) && !AiCore.AreSameSideFactions(faction, win);
        }

        internal static void InvokeInternalBypassSurrender(Soldier soldier)
        {
            if (soldier == null || soldier.Pointer == IntPtr.Zero)
                return;

            _inInternalSurrenderCall = true;
            try
            {
                soldier.SurrenderSynched();
            }
            finally
            {
                _inInternalSurrenderCall = false;
            }
        }

        private static bool TryFindNearestEnemyForSurrenderCheck(
            Soldier soldier,
            Vector3 myPos,
            string myFaction,
            float maxRangeMeters,
            out float nearestDist,
            out Vector3 nearestPos,
            out string nearestFaction)
        {
            nearestDist = -1f;
            nearestPos = myPos;
            nearestFaction = null;
            if (string.IsNullOrEmpty(myFaction))
                return false;

            float maxRangeSq = maxRangeMeters * maxRangeMeters;
            float bestDistSq = float.MaxValue;
            IntPtr selfPtr = soldier.Pointer;

            AiCore.EnsureWorldSnapshot();
            int sCount = AiCore.WorldSoldierCount;
            var soldiers = AiCore.WorldSoldiers;
            for (int i = 0; i < sCount; i++)
            {
                ref AiCore.SoldierSnapshot snap = ref soldiers[i];
                if (snap.Ptr == IntPtr.Zero ||
                    snap.Ptr == selfPtr ||
                    snap.IsInjured ||
                    snap.HasSurrendered ||
                    string.IsNullOrEmpty(snap.Faction) ||
                    !AiCore.AreEnemyFactions(myFaction, snap.Faction))
                {
                    continue;
                }

                Vector3 ePos = (snap.Handles != null && snap.Handles.Tr != null) ? snap.Handles.Tr.position : snap.Pos;
                float dSq = (ePos - myPos).sqrMagnitude;
                if (dSq <= maxRangeSq && dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    nearestPos = ePos;
                    nearestFaction = snap.Faction;
                }
            }

            Soldier player = Soldier.CurrentControlledSoldierOrNull();
            if (player != null &&
                player.Pointer != IntPtr.Zero &&
                player.Pointer != selfPtr &&
                player.IsAlive &&
                !player.IsInjured &&
                !player.HasSurrended() &&
                player.transform != null)
            {
                string playerFaction = AiCore.GetCachedFaction(player);
                if (!string.IsNullOrEmpty(playerFaction) && AiCore.AreEnemyFactions(myFaction, playerFaction))
                {
                    Vector3 pPos = player.transform.position;
                    float pSq = (pPos - myPos).sqrMagnitude;
                    if (pSq <= maxRangeSq && pSq < bestDistSq)
                    {
                        bestDistSq = pSq;
                        nearestPos = pPos;
                        nearestFaction = playerFaction;
                    }
                }
            }

            if (bestDistSq < float.MaxValue)
            {
                nearestDist = Mathf.Sqrt(bestDistSq);
                return true;
            }
            return false;
        }

        private static bool TryHandleSectorOverrunLastStand(Soldier soldier, AiCore.SoldierFastHandles h, float now)
        {
            if (IsMatchEndSurrenderActive() || h == null || h.SectorOverrunLastStandUsed)
                return false;

            Transform tr = (h.Tr != null) ? h.Tr : soldier.transform;
            if (tr == null)
                return false;

            Vector3 myPos = tr.position;
            string myFaction = AiCore.GetCachedFaction(h, now);
            if (string.IsNullOrEmpty(myFaction))
                return false;

            if (!TryFindNearestEnemyForSurrenderCheck(
                    soldier,
                    myPos,
                    myFaction,
                    SurrenderPolicy.MaxLastStandEnemyRangeMeters,
                    out float nearestEnemyDist,
                    out Vector3 nearestEnemyPos,
                    out string nearestEnemyFaction))
            {
                return false;
            }

            AiCore.BattleTheaterSnapshot theater = AiCore.GetBattleTheaterSnapshot();
            bool isKesselDefender = theater.Atmosphere == BattleAtmosphereArchetype.KesselEncircledPocket &&
                                    !string.IsNullOrEmpty(theater.DefendersFactionId) &&
                                    AiCore.AreSameSideFactions(myFaction, theater.DefendersFactionId);
            if (string.IsNullOrEmpty(nearestEnemyFaction))
            {
                if (!string.IsNullOrEmpty(theater.DefendersFactionId) && AiCore.AreSameSideFactions(myFaction, theater.DefendersFactionId))
                    nearestEnemyFaction = theater.InvadersFactionId ?? string.Empty;
                else if (!string.IsNullOrEmpty(theater.InvadersFactionId) && AiCore.AreSameSideFactions(myFaction, theater.InvadersFactionId))
                    nearestEnemyFaction = theater.DefendersFactionId ?? string.Empty;
            }

            GenericGun heldGun = soldier.GetHeldGun();
            bool isCompletelyOutOfAmmo = heldGun == null ||
                                         (heldGun.GetCurrentAmmoCount() <= 0 && soldier.IsOutOfAmmosFor(heldGun));
            bool isBleeding = soldier.isBleeding || soldier.GetBleedValue() > 0.01f;
            bool hasMeleeOrWeapon = (heldGun != null && !isCompletelyOutOfAmmo) ||
                                    soldier.HoldsMeleeWeapon ||
                                    soldier.HasBayonetReady;
            bool isSquadLeader = soldier.IsSquadLeader();
            float vet01 = GetVeterancy01(soldier);
            FactionCommandProfile doc = GetFactionCommandProfile(myFaction);
            float deterministicRoll01 = (AiCore.GetDeterministicHash(soldier.Pointer, 733) & 0xFFFF) / 65535.0f;

            SectorOverrunSurrenderDecision decision = SurrenderPolicy.EvaluateSectorOverrunSurrender(
                myFaction,
                nearestEnemyFaction,
                isBleeding,
                isCompletelyOutOfAmmo,
                hasMeleeOrWeapon,
                isSquadLeader,
                vet01,
                doc.AllowGyokusaiDesperation,
                isKesselDefender,
                nearestEnemyDist,
                deterministicRoll01,
                h.SectorOverrunLastStandUsed,
                IsMatchEndSurrenderActive());

            if (decision == SectorOverrunSurrenderDecision.AllowSurrender)
                return false;

            bool isCharge = decision == SectorOverrunSurrenderDecision.LastStandCountercharge;
            h.SectorOverrunLastStandUsed = true;
            h.SectorOverrunLastStandUntil = now + SurrenderPolicy.DefaultLastStandDurationSeconds;
            h.SectorOverrunLastStandTargetPos = nearestEnemyPos;
            h.SectorOverrunLastStandCharge = isCharge;

            SoldierAI ai = h.Ai != null ? h.Ai : soldier.aiController;
            if (ai != null)
            {
                ai.moveDirectlyToward_end = 0f;
                ai.moveLookingTarget = true;
                if (isCharge)
                {
                    ai.knifeCharge = soldier.HoldsMeleeWeapon || soldier.HasBayonetReady;
                    AiCore.SetBotMoveOverride(h, AiCore.BotMoveOverrideKind.GoapAction, nearestEnemyPos, now + 8.0f);
                    SetBotPose(ai, soldier, SoldierPose.Idle, true, priority: SoldierStancePriority.EmergencyReflex);
                    TrySayTacticalVoice(soldier, soldier.joinedSquad, VoiceManager.VoiceClip.imCharging, 0.25f);
                }
                else
                {
                    ai.knifeCharge = false;
                    if (!AiCore.IsOnCoverFast(h) && nearestEnemyDist > 22.0f)
                    {
                        AiCore.SetBotMoveOverride(h, AiCore.BotMoveOverrideKind.GoapAction, nearestEnemyPos, now + 6.0f);
                    }
                }
            }
            soldier.SetAlertedFor(10.0f);

            SectorLastStandsTriggeredCount++;
            float prob = SurrenderPolicy.ComputeSectorOverrunSurrenderProbability(
                myFaction,
                nearestEnemyFaction,
                isBleeding,
                isCompletelyOutOfAmmo,
                isSquadLeader,
                vet01,
                isKesselDefender);
            BotActionTrace.RecordEvent(
                soldier,
                BotTraceEventKind.Surrender,
                isCharge ? "last_stand_charge" : "last_stand_hold",
                nearestEnemyDist,
                prob);

            if (VisionConfig.DebugLogging.Value)
            {
                AiCore.LogDebug(
                    "Surrender",
                    $"{myFaction} defender refused sector surrender vs {nearestEnemyFaction} ({decision}, dist={nearestEnemyDist:F1}m, p={prob:F2}).");
            }

            return true;
        }

        internal static bool TryTickSectorOverrunLastStandExpiry(
            SoldierAI ai,
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            float now)
        {
            if (h == null || h.SectorOverrunLastStandUntil <= 0f)
                return false;

            if (ai == null || soldier == null || !soldier.IsAlive || soldier.IsDead || soldier.HasSurrended())
            {
                h.SectorOverrunLastStandUntil = 0f;
                return false;
            }

            if (BattleManager.isBattleEnded)
            {
                h.SectorOverrunLastStandUntil = 0f;
                h.SectorOverrunLastStandCharge = false;
                soldier.SetGunTriggerPressed(false);
                InvokeInternalBypassSurrender(soldier);
                return true;
            }

            if (now < h.SectorOverrunLastStandUntil)
            {
                soldier.SetAlertedFor(4.0f);
                return false;
            }

            bool hasVis = AiCore.GetRawVisibleTargetPtr(ai) != IntPtr.Zero;
            float nearestEnemyDist = -1f;
            if (!hasVis)
            {
                Transform tr = (h.Tr != null) ? h.Tr : soldier.transform;
                if (tr != null)
                {
                    string myFaction = AiCore.GetCachedFaction(h, now);
                    TryFindNearestEnemyForSurrenderCheck(
                        soldier,
                        tr.position,
                        myFaction,
                        50.0f,
                        out nearestEnemyDist,
                        out _,
                        out _);
                }
            }

            if (!SurrenderPolicy.ShouldExpireSectorLastStand(now, h.SectorOverrunLastStandUntil, nearestEnemyDist, hasVis))
                return false;

            if (!AiCore.TryConsumeBotRpcBudget(0.60f))
                return false;

            h.SectorOverrunLastStandUntil = 0f;
            soldier.SetGunTriggerPressed(false);
            InvokeInternalBypassSurrender(soldier);
            BotActionTrace.RecordEvent(soldier, BotTraceEventKind.Surrender, "last_stand_expired", nearestEnemyDist, 0f);
            return true;
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.SurrenderSynched))]
        public static class Soldier_SurrenderSynched_Patch
        {
            public static bool Prefix(Soldier __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null || __instance.Pointer == IntPtr.Zero)
                        return true;

                    bool matchEnd = IsMatchEndSurrenderActive();
                    bool inVehOrTrans = AiCore.IsSoldierInVehicleOrTransition(__instance);
                    Vehicle curVeh = inVehOrTrans ? __instance.GetCurrentVehicle() : null;
                    bool isAir = curVeh != null && curVeh.IsAirVehicle();
                    if (!SurrenderPolicy.ShouldAllowMatchEndVehicleCrewSurrender(matchEnd, __instance.IsDead, isAir, inVehOrTrans))
                        return false;
                    if (matchEnd && curVeh != null && !isAir)
                    {
                        try
                        {
                            curVeh.DisableAllTurrets();
                            curVeh.HoldBrake();
                        }
                        catch { }
                    }

                    if (!__instance.IsAlive || __instance.IsInjured)
                    {
                        AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(__instance);
                        if (IsDownedPatientUndergoingEnemySyringeCapture(__instance, h))
                        {
                            // Revive the patient BEFORE SurrenderSynched -> Surrender runs so Upper Body Layer 1
                            // weight is 1.0f and the subsequent SetIncapacitated(false) in UseSyryngeCR is a no-op!
                            // Keep EnemySyringeCaptureUntil active so Soldier_Surrender_Patch.Prefix and friendly AI
                            // target filters continue protecting this unit through revival + surrender!
                            if (h != null)
                                h.EnemySyringeCaptureUntil = Mathf.Max(h.EnemySyringeCaptureUntil, Time.time + 3.5f);
                            __instance.SetIncapacitated(false);
                            ClearAllFriendlyTargetLocksOnSoldier(__instance);
                            return true;
                        }

                        // Block BattleManager.SurrenderUnitsOnMissionAreas / OnWin from surrendering downed casualties!
                        return false;
                    }

                    if (__instance.HasSurrended() ||
                        matchEnd ||
                        _inInternalSurrenderCall ||
                        !VisionConfig.EnableFactionNetDoctrines.Value ||
                        !__instance.IsAI() ||
                        AiCore.IsAnyHumanPlayerSoldier(__instance) ||
                        !AiCore.IsLocallyOwnedBot(__instance))
                    {
                        return true;
                    }

                    AiCore.SoldierFastHandles surH = AiCore.GetOrCreateSoldierHandles(__instance);
                    float now = Time.time;
                    if (surH != null && now < surH.SectorOverrunLastStandUntil)
                        return false;

                    if (TryHandleSectorOverrunLastStand(__instance, surH, now))
                        return false;
                }
                catch { }
                return true;
            }
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.Surrender))]
        public static class Soldier_Surrender_Patch
        {
            public static bool Prefix(Soldier __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null || __instance.Pointer == IntPtr.Zero)
                        return true;

                    bool matchEnd = IsMatchEndSurrenderActive();
                    bool inVehOrTrans = AiCore.IsSoldierInVehicleOrTransition(__instance);
                    Vehicle curVeh = inVehOrTrans ? __instance.GetCurrentVehicle() : null;
                    bool isAir = curVeh != null && curVeh.IsAirVehicle();
                    if (!SurrenderPolicy.ShouldAllowMatchEndVehicleCrewSurrender(matchEnd, __instance.IsDead, isAir, inVehOrTrans))
                        return false;
                    if (matchEnd && curVeh != null && !isAir)
                    {
                        try
                        {
                            curVeh.DisableAllTurrets();
                            curVeh.HoldBrake();
                        }
                        catch { }
                    }

                    if (__instance.IsCarryingBody())
                        __instance.CarryBody(null);

                    if (!__instance.IsAlive || __instance.IsInjured)
                    {
                        AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(__instance);
                        if (IsDownedPatientUndergoingEnemySyringeCapture(__instance, h))
                        {
                            if (h != null)
                                h.EnemySyringeCaptureUntil = Mathf.Max(h.EnemySyringeCaptureUntil, Time.time + 3.5f);
                            __instance.SetIncapacitated(false);
                            ClearAllFriendlyTargetLocksOnSoldier(__instance);
                            return true;
                        }

                        return false;
                    }
                }
                catch { }
                return true;
            }

            public static void Postfix(Soldier __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null || __instance.Pointer == IntPtr.Zero)
                        return;

                    if (__instance.HasSurrended())
                    {
                        float surNow = Time.time;
                        AiCore.SoldierFastHandles surH = AiCore.GetOrCreateSoldierHandles(__instance);
                        if (surH != null)
                        {
                            if (surH.SurrenderedSinceTime <= 0f)
                                surH.SurrenderedSinceTime = surNow;
                            surH.SectorOverrunLastStandUntil = 0f;
                            surH.SectorOverrunLastStandCharge = false;
                            if (surH.Ai != null)
                                surH.Ai.knifeCharge = false;
                        }
                        ClearAllFriendlyTargetLocksOnSoldier(__instance);
                        NotifySquadLeaderLost(__instance, surNow);
                        BotActionTrace.RecordEvent(
                            __instance,
                            BotTraceEventKind.Surrender,
                            __instance.IsOnVehicle() ? "on_vehicle" : "on_foot");
                    }

                    EnsureSurrenderedPrisonerAnimatorAndPose(__instance);
                    VeteranAndTacticsPatches.RefreshSquadSoldierLabelIfShown(__instance);
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.SetIncapacitated))]
        public static class Soldier_SetIncapacitated_Patch
        {
            public static void Postfix(Soldier __instance, bool __0)
            {
                try
                {
                    if (BehaviorTelemetry.IsEnabled && __instance != null && __instance.Pointer != IntPtr.Zero)
                        BehaviorTelemetry.RecordIncapacitatedChange(__instance, __0);
                    if (!VisionConfig.EnableMod.Value || __instance == null || __instance.Pointer == IntPtr.Zero)
                        return;

                    if (__0)
                    {
                        if (__instance.IsCarryingBody())
                        {
                            __instance.CarryBody(null);
                        }

                        // Clear suppressionValue when downed so BattleManager.SurrenderUnitsOnMissionAreas skips this casualty,
                        // clear Animator "Surrended", and force Injured/LayerWeight(1, 0f) even when downed in a vehicle seat.
                        __instance.suppressionValue = 0;
                        MarkPlayerAttributionIncapacitated(__instance);
                        VeteranAndTacticsPatches.TryAwardKillVeterancyBonus(__instance, _activeDamageAttackerPtr);
                        VeteranAndTacticsPatches.RecordMechanicCasualtyIfRepairing(__instance);
                        float incNow = AiCore.FastTime;
                        AiCore.SoldierFastHandles incH = AiCore.GetOrCreateSoldierHandles(__instance);
                        if (incH != null)
                        {
                            Vehicle knockedOutVeh = __instance.GetCurrentVehicle();
                            if ((knockedOutVeh == null || knockedOutVeh.Pointer == IntPtr.Zero) &&
                                incH.CachedVehicleHandles != null &&
                                !ReferenceEquals(incH.CachedVehicleHandles.Ref, null))
                            {
                                knockedOutVeh = incH.CachedVehicleHandles.Ref;
                            }
                            if (knockedOutVeh != null &&
                                knockedOutVeh.Pointer != IntPtr.Zero &&
                                AiCore.IsUnityAlive(knockedOutVeh) &&
                                !knockedOutVeh.IsAirVehicle() &&
                                !knockedOutVeh.IsTransportVehicle() &&
                                !knockedOutVeh.IsDisabled() &&
                                !knockedOutVeh.IsCoverDestroyed() &&
                                knockedOutVeh.TryCast<MovableVehicle>() != null)
                            {
                                incH.Goap.RevivedReturnVehicle = knockedOutVeh;
                                incH.Goap.RevivedReturnUntil = incNow + 180.0f;
                            }
                        }
                        if (incH == null || incH.Combat.LastFatalWitnessNotifyTime <= 0f || (incNow - incH.Combat.LastFatalWitnessNotifyTime) >= 0.75f)
                        {
                            if (incH != null)
                                incH.Combat.LastFatalWitnessNotifyTime = incNow;
                            Soldier incKiller = (incH != null &&
                                                 incH.Combat.LastAttackerTime > 0f &&
                                                 (incNow - incH.Combat.LastAttackerTime) <= 6.0f &&
                                                 AiCore.IsUnityAlive(incH.Combat.LastAttackerSoldier))
                                ? incH.Combat.LastAttackerSoldier
                                : null;
                            bool incHasOrigin = incKiller != null && AiCore.IsUnityAlive(incKiller.transform);
                            Vector3 incOrigin = incHasOrigin ? AiCore.FastGetPosition(incKiller.transform) : Vector3.zero;
                            VeteranAndTacticsPatches.NotifyFriendlyHitOrCasualty(__instance, incOrigin, incHasOrigin, isFatalOrDown: true, killer: incKiller);
                        }
                        VeteranAndTacticsPatches.NotifySquadLeaderLost(__instance, Time.time);
                        if (__instance.m_Animator != null)
                        {
                            __instance.m_Animator.SetBool("Surrended", false);
                            __instance.m_Animator.SetBool("Injured", true);
                            if (__instance.m_Animator.layerCount > 1)
                                __instance.m_Animator.SetLayerWeight(1, 0f);
                        }
                    }
                    else
                    {
                        if (__instance.m_Animator != null)
                        {
                            __instance.m_Animator.ResetTrigger("StartInjured");
                            __instance.m_Animator.SetBool("Injured", false);
                        }

                        if (__instance.IsAlive && !__instance.IsInjured && __instance.HasSurrended())
                        {
                            EnsureSurrenderedPrisonerAnimatorAndPose(__instance);
                        }
                        else if (__instance.IsAlive && !__instance.IsInjured)
                        {
                            float revNow = Time.time;
                            AiCore.SoldierFastHandles revH = AiCore.GetOrCreateSoldierHandles(__instance);
                            if (revH != null && revH.Goap.RevivedReturnVehicle != null)
                            {
                                revH.Goap.RevivedReturnUntil = revNow + 45.0f;
                                revH.Goap.RemountCooldownUntil = 0f;
                                VeteranAndTacticsPatches.TryDirectRevivedCrewBackToVehicle(__instance, revH, revNow);
                            }
                        }
                    }

                    VeteranAndTacticsPatches.RefreshSquadSoldierLabelIfShown(__instance);
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.RefreshAnimatorState))]
        public static class Soldier_RefreshAnimatorState_Patch
        {
            private static readonly int AnimHashSurrended = Animator.StringToHash("Surrended");
            private static readonly int AnimHashInjured = Animator.StringToHash("Injured");
            private static readonly int AnimHashStartInjured = Animator.StringToHash("StartInjured");

            public static void Postfix(Soldier __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null || __instance.Pointer == IntPtr.Zero)
                        return;

                    Animator anim = __instance.m_Animator;
                    if (anim == null)
                        return;

                    if ((__instance.IsInjured || !__instance.IsAlive) && !__instance.IsDead)
                    {
                        anim.SetBool(AnimHashSurrended, false);
                        anim.SetBool(AnimHashInjured, true);
                        if (anim.layerCount > 1)
                            anim.SetLayerWeight(1, 0f);
                        if (!AiCore.IsOnVehicleFast(__instance))
                        {
                            anim.ResetTrigger(AnimHashStartInjured);
                            __instance.ForceAnimatorState("Injured", 0, 0f);
                        }
                    }
                    else if (__instance.IsAlive && !__instance.IsInjured)
                    {
                        anim.ResetTrigger(AnimHashStartInjured);
                        anim.SetBool(AnimHashInjured, false);
                        if (AiCore.HasSurrendedFast(__instance))
                        {
                            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(__instance);
                            if (h != null && h.IsRetreatDespawning)
                            {
                                anim.SetBool(AnimHashSurrended, false);
                            }
                            else
                            {
                                anim.SetBool(AnimHashSurrended, true);
                                if (anim.layerCount > 1)
                                    anim.SetLayerWeight(1, 1.0f);
                            }
                        }
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.SetAnimatorController))]
        public static class Soldier_SetAnimatorController_Patch
        {
            public static void Postfix(Soldier __instance, RuntimeAnimatorController __0, bool __1, string __2)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null || __instance.Pointer == IntPtr.Zero || __0 == null)
                        return;

                    // Fix vanilla Soldier.SetAnimatorController (0x1807636F3: cmp byte ptr [rbx+49Eh],0; jne return)
                    // aborting when SetWalkingAnimatorControllerCR tries to replace a vehicle seat AnimatorController
                    // on a bailed-out soldier whose surrended flag (+0x49E) became true during exit.
                    if (__instance.HasSurrended() &&
                        (!__instance.IsOnVehicle() || __1) &&
                        (__instance.IsAlive || __instance.IsInjured))
                    {
                        Animator anim = __instance.m_Animator;
                        if (anim != null && anim.runtimeAnimatorController != __0)
                        {
                            __instance.cur_anim_controller_name = !string.IsNullOrEmpty(__2) ? __2 : __0.name;
                            anim.runtimeAnimatorController = __0;
                            __instance.RefreshAnimatorState();
                            if (AiCore.IsTrueSurrenderedPrisoner(__instance))
                            {
                                EnsureSurrenderedPrisonerAnimatorAndPose(__instance);
                            }
                        }
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.OnRetreat))]
        public static class Soldier_OnRetreat_Patch
        {
            public static bool Prefix(Soldier __instance)
            {
                try
                {
                    if (__instance == null || __instance.Pointer == IntPtr.Zero)
                        return true;

                    if (VisionConfig.EnableMod.Value &&
                        AiCore.IsInMultiplayerRoom() &&
                        !AiCore.IsAnyHumanPlayerSoldier(__instance) &&
                        (!AiCore.IsLocallyOwnedSoldier(__instance) ||
                         (__instance.joinedSquad != null && AiCore.IsSquadOwnedOrOccupiedByRemoteHuman(__instance.joinedSquad))))
                    {
                        return false;
                    }

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(__instance);
                    if (h != null)
                    {
                        h.IsRetreatDespawning = true;
                        h.RetreatDespawnForceCleanupAt = Time.time + 0.35f;
                    }
                    BotActionTrace.RecordEvent(__instance, BotTraceEventKind.RetreatDespawn, "mission_task_retreat");
                }
                catch { }
                return true;
            }
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.UnSurrender))]
        public static class Soldier_UnSurrender_Patch
        {
            public static void Postfix(Soldier __instance)
            {
                try
                {
                    if (__instance == null || __instance.Pointer == IntPtr.Zero)
                        return;

                    AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(__instance);
                    if (h != null)
                    {
                        h.IsRetreatDespawning = false;
                        h.RetreatDespawnForceCleanupAt = 0f;
                        h.EnemySyringeCaptureUntil = 0f;
                        h.Goap.FootStuck.SurrenderedFromTrap = false;
                        h.Goap.FootStuck.RoomTrapSince = 0f;
                        h.Goap.FootStuck.CliffStepOffUntil = 0f;
                        h.SurrenderedSinceTime = 0f;
                        h.UnliberatedWithNearbyAllySince = 0f;
                        h.Combat.NextSurrenderCheckTime = SurrenderPolicy.ComputePostUnSurrenderNextCheckTime(
                            Time.time,
                            h.Combat.NextSurrenderCheckTime);
                    }
                    BotActionTrace.RecordEvent(__instance, BotTraceEventKind.UnSurrender, "liberated");
                }
                catch { }
            }
        }

        // =====================================================================
        // Tactical Smoke & Lethal Ballistic Arc Intercept (Vanilla + Mod Unified)
        // Native Soldier.Throw -> InstantiateAndThrowAfter (<>d__594) falls back to
        // Soldier.LookRotation() whenever aimTarget dies/nulls during wind-up OR fixed-angle
        // CalculateBallisticThrow fails (elevated windows, blocked arcs, or max range).
        // =====================================================================
        private static bool _activeSmokeBallisticOverride;
        private static Vector3 _activeSmokeBallisticTarget;
        private static bool _activeLethalBallisticOverride;
        private static Vector3 _activeLethalBallisticTarget;
        private static bool _activeLethalBallisticIsVehicle;
        private static bool _activeLethalUseCallerTarget;
        private static float _activeLethalBallisticVetScale;
        private static float _activeLethalBallisticSupp;
        private static Transform _activeBallisticIgnoreRoot;
        private static bool _activeBallisticIgnoreVehicles;
        private static Vector3 _activeBallisticPullbackPos;
        private static bool _activeBallisticHasPullback;

        private static readonly float[] _ballisticCandidateAngles = { 54f, 30f, 22f };
        private static readonly Func<Vector3, Vector3, bool> _activeBallisticSegmentBlockedCheck = IsBallisticSegmentBlockedForActiveThrow;

        private static bool IsBallisticSegmentBlockedForActiveThrow(Vector3 a, Vector3 b)
        {
            return AiCore.LinecastEnvironment(a, b, _activeBallisticIgnoreRoot, out _, ignoreVehicles: _activeBallisticIgnoreVehicles);
        }

        private static bool TrySolveFixedAngleBallistic(
            Vector3 flatDir,
            float flatDist,
            float dy,
            float maxSpeed,
            float g,
            float angleDeg,
            out Vector3 velocity,
            out float flightTime)
        {
            const float degToRad = 0.0174532925f;
            float rad = AiCore.Clamp(angleDeg, 15.0f, 78.0f) * degToRad;
            float cos = MathF.Cos(rad);
            float sin = MathF.Sin(rad);
            float tan = sin / cos;
            float denom = (flatDist * tan - dy) * (2.0f * cos * cos);
            if (denom <= 0.01f)
            {
                velocity = default;
                flightTime = 0f;
                return false;
            }

            float vSq = (g * flatDist * flatDist) / denom;
            if (vSq <= 0f)
            {
                velocity = default;
                flightTime = 0f;
                return false;
            }

            float v = MathF.Sqrt(vSq);
            if (v > maxSpeed)
            {
                velocity = default;
                flightTime = 0f;
                return false;
            }

            float horizSpeed = cos * v;
            velocity = AiCore.Vec3(flatDir.x * horizSpeed, sin * v, flatDir.z * horizSpeed);
            flightTime = flatDist / AiCore.Max(0.1f, horizSpeed);
            return true;
        }

        internal static bool TrySolveAdaptiveBallisticThrow(
            Vector3 startPos,
            Vector3 targetPos,
            float maxSpeed,
            float gravityMagnitude,
            Func<Vector3, Vector3, bool> isSegmentBlocked,
            out Vector3 velocity,
            out float solvedAngleDeg)
        {
            velocity = default;
            solvedAngleDeg = 40.0f;
            if (maxSpeed < 1.0f || gravityMagnitude < 0.5f)
                return false;

            float dx = targetPos.x - startPos.x;
            float dz = targetPos.z - startPos.z;
            float flatDistSq = dx * dx + dz * dz;
            if (flatDistSq < 0.25f)
                return false;

            float flatDist = MathF.Sqrt(flatDistSq);
            Vector3 flatDir = AiCore.Vec3(dx / flatDist, 0f, dz / flatDist);
            float dy = targetPos.y - startPos.y;
            float elevAngleDeg = MathF.Atan2(dy, flatDist) * 57.2957795f;
            float optDeg = AiCore.Clamp(45.0f + 0.5f * elevAngleDeg, 28.0f, 70.0f);

            float defaultAngle = 40.0f;
            try
            {
                if (Soldier.aiThrowAngleDeg > 1.0f)
                    defaultAngle = AiCore.Clamp(Soldier.aiThrowAngleDeg, 25.0f, 65.0f);
            }
            catch { }

            bool hasAnyValid = false;
            Vector3 fallbackVel = default;
            float fallbackAngle = defaultAngle;

            for (int c = 0; c < 5; c++)
            {
                float candAngle = c == 0
                    ? defaultAngle
                    : (c == 1 ? optDeg : _ballisticCandidateAngles[c - 2]);

                if (!TrySolveFixedAngleBallistic(flatDir, flatDist, dy, maxSpeed, gravityMagnitude, candAngle, out Vector3 candVel, out float flightTime))
                    continue;

                if (!hasAnyValid)
                {
                    hasAnyValid = true;
                    fallbackVel = candVel;
                    fallbackAngle = candAngle;
                }
                else if (isSegmentBlocked != null && candAngle < fallbackAngle)
                {
                    fallbackVel = candVel;
                    fallbackAngle = candAngle;
                }

                if (isSegmentBlocked == null)
                {
                    velocity = candVel;
                    solvedAngleDeg = candAngle;
                    return true;
                }

                bool arcBlocked = false;
                Vector3 prev = startPos;
                for (int seg = 0; seg < 4; seg++)
                {
                    float frac = seg == 3 ? 0.92f : ((seg + 1) * 0.25f);
                    float t = flightTime * frac;
                    Vector3 next = AiCore.Vec3(
                        startPos.x + candVel.x * t,
                        startPos.y + candVel.y * t - 0.5f * gravityMagnitude * t * t,
                        startPos.z + candVel.z * t);
                    if (isSegmentBlocked(prev, next))
                    {
                        arcBlocked = true;
                        break;
                    }
                    prev = next;
                }

                if (!arcBlocked)
                {
                    velocity = candVel;
                    solvedAngleDeg = candAngle;
                    return true;
                }
            }

            if (hasAnyValid)
            {
                velocity = fallbackVel;
                solvedAngleDeg = fallbackAngle;
                return true;
            }

            // Target stepped slightly past maximum physical throw range during wind-up:
            // clamp cleanly along the exact target bearing at optimal elevation instead of falling back to LookRotation().
            float optRad = optDeg * 0.0174532925f;
            float clampSpeed = maxSpeed * 0.97f;
            float cosOpt = MathF.Cos(optRad);
            float sinOpt = MathF.Sin(optRad);
            velocity = AiCore.Vec3(flatDir.x * cosOpt * clampSpeed, sinOpt * clampSpeed, flatDir.z * cosOpt * clampSpeed);
            solvedAngleDeg = optDeg;
            return true;
        }

        internal static float ComputeThrowableFriendlySafeRadius(VirtualItem item, float baseRadius = 11.5f)
        {
            float reqSafeRadius = baseRadius;
            if (item != null && AiCore.TryGetThrowablePrefabInfo(item, out AiCore.ThrowablePrefabInfo tInfo) && tInfo.IsValid)
            {
                if (tInfo.Type == GrenadeType.phosporusGrenade)
                {
                    reqSafeRadius = Mathf.Max(14.0f, tInfo.ExplosionRadius + 5.0f);
                }
                else if (tInfo.ExplosionRadius > 0.1f)
                {
                    reqSafeRadius = Mathf.Max(baseRadius, tInfo.ExplosionRadius + 3.5f);
                    if (tInfo.IsSatchelOrHeavyDemo)
                        reqSafeRadius = Mathf.Max(reqSafeRadius, 16.0f);
                }
            }
            return reqSafeRadius;
        }

        internal static bool HasClearBallisticThrowArc(
            Soldier soldier,
            VirtualItem grenadeItem,
            Vector3 targetPos,
            bool ignoreVehicles)
        {
            if (soldier == null || soldier.transform == null || grenadeItem == null)
                return false;

            float maxRange = Mathf.Max(4.0f, soldier.GetGrenadeThrowRange(grenadeItem));
            float g = Mathf.Max(1.0f, Mathf.Abs(Physics.gravity.y));
            float maxSpeed = Mathf.Sqrt(maxRange * g * 1.10f);
            Transform tr = soldier.transform;
            Vector3 startPos = tr.position + Vector3.up * 1.45f + tr.forward * 0.35f;

            float dx = targetPos.x - startPos.x;
            float dz = targetPos.z - startPos.z;
            float flatDistSq = dx * dx + dz * dz;
            if (flatDistSq < 0.25f)
                return true;

            float flatDist = MathF.Sqrt(flatDistSq);
            Vector3 flatDir = AiCore.Vec3(dx / flatDist, 0f, dz / flatDist);
            float dy = targetPos.y - startPos.y;
            float elevAngleDeg = MathF.Atan2(dy, flatDist) * 57.2957795f;
            float optDeg = AiCore.Clamp(45.0f + 0.5f * elevAngleDeg, 28.0f, 70.0f);
            float defaultAngle = 40.0f;
            try
            {
                if (Soldier.aiThrowAngleDeg > 1.0f)
                    defaultAngle = AiCore.Clamp(Soldier.aiThrowAngleDeg, 25.0f, 65.0f);
            }
            catch { }

            Transform prevRoot = _activeBallisticIgnoreRoot;
            bool prevIgnoreVeh = _activeBallisticIgnoreVehicles;
            _activeBallisticIgnoreRoot = tr.root;
            _activeBallisticIgnoreVehicles = ignoreVehicles;
            try
            {
                for (int c = 0; c < 5; c++)
                {
                    float candAngle = c == 0
                        ? defaultAngle
                        : (c == 1 ? optDeg : _ballisticCandidateAngles[c - 2]);
                    if (!TrySolveFixedAngleBallistic(flatDir, flatDist, dy, maxSpeed, g, candAngle, out Vector3 candVel, out float flightTime))
                        continue;

                    bool arcBlocked = false;
                    Vector3 prev = startPos;
                    for (int seg = 0; seg < 4; seg++)
                    {
                        float frac = seg == 3 ? 0.92f : ((seg + 1) * 0.25f);
                        float t = flightTime * frac;
                        Vector3 next = AiCore.Vec3(
                            startPos.x + candVel.x * t,
                            startPos.y + candVel.y * t - 0.5f * g * t * t,
                            startPos.z + candVel.z * t);
                        if (_activeBallisticSegmentBlockedCheck(prev, next))
                        {
                            arcBlocked = true;
                            break;
                        }
                        prev = next;
                    }

                    if (!arcBlocked)
                        return true;
                }
            }
            finally
            {
                _activeBallisticIgnoreRoot = prevRoot;
                _activeBallisticIgnoreVehicles = prevIgnoreVeh;
            }

            return false;
        }

        internal static bool TryHandleBotSmokeThrowAim(Soldier soldier, VirtualItem item, ref Spottable aimTarget)
        {
            try
            {
                if (!VisionConfig.EnableMod.Value || soldier == null || item == null)
                    return true;

                AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(soldier);
                if (!AiCore.IsLocallyOwnedBot(h))
                    return true;

                if (!AiCore.IsNonLethalSmokeItem(item))
                    return !AiCore.IsWhitePhosphorusItem(item);

                float now = Time.time;
                if (now <= h.Combat.PendingSmokeAimUntil)
                {
                    if (aimTarget == null || !AiCore.IsValidAliveSpottable(aimTarget) || aimTarget.IsAirVehicle())
                        aimTarget = soldier.Cast<Spottable>();
                    return true;
                }

                Vector3 myPos = h.Tr != null ? h.Tr.position : (soldier.transform != null ? soldier.transform.position : Vector3.zero);
                if (!TryResolveBotSmokeThreatPosition(soldier, h, myPos, now, aimTarget, out Vector3 threatPos, out Spottable resolvedTarget))
                    return false;

                bool isDefendingPos = IsSoldierDefendingPosition(soldier, h, myPos, now, out Squad sq, out _, out _);
                string fac = AiCore.GetCachedFaction(h, now);
                bool isRetreating = IsInIndividualOrGoapFallback(h.Ptr, now) ||
                                    (sq != null && sq.Pointer != IntPtr.Zero && IsSquadActivelyRetreating(sq.Pointer, now));
                bool isBleedingExposed = soldier.isBleeding && !soldier.IsOnCover();
                bool isScreeningCasualty = HasFriendlyInjuredInOpenNear(fac, myPos, 18.0f);
                bool isUncounterableArmor = resolvedTarget != null &&
                                            resolvedTarget.IsWheeledVehicleOrTank() &&
                                            (threatPos - myPos).sqrMagnitude <= 45.0f * 45.0f &&
                                            !HasUsableAntiTankCapability(soldier);

                if (!CombatAndSupportPolicy.ShouldAllowDefenderTacticalSmoke(
                        isDefendingPosition: isDefendingPos,
                        isRetreatingOrFallback: isRetreating,
                        isBleedingExposedNoCover: isBleedingExposed,
                        isScreeningCasualtyOrMedic: isScreeningCasualty,
                        isUncounterableCloseArmor: isUncounterableArmor,
                        isCoveringOpenCrossingToObjective: !isDefendingPos && !soldier.IsOnCover()))
                {
                    if (VisionConfig.DebugLogging.Value)
                        AiCore.LogDebug("SmokeBlocked", $"Blocked defensive panic smoke for {fac} near defended position.", 4.0f);
                    return false;
                }

                bool isEmergencyScreen = isRetreating || isBleedingExposed || isScreeningCasualty;
                if (!TryPrepareBotSmokeThrowAim(soldier, h, item, threatPos, isDefensive: isEmergencyScreen, now, checkRpcBudget: false, isEmergencyRescueOrRetreat: isEmergencyScreen))
                    return false;

                CoverAndStancePolicy.SmokeThrows.RecordThrow(
                    h.Combat.PendingSmokeAimPoint.x,
                    h.Combat.PendingSmokeAimPoint.y,
                    h.Combat.PendingSmokeAimPoint.z,
                    EmergentRuntimeBridge.ResolveSideIndex(soldier.faction),
                    now);
                aimTarget = resolvedTarget ?? soldier.Cast<Spottable>();
                return true;
            }
            catch
            {
                return true;
            }
        }

        [HarmonyPatch]
        public static class Soldier_InstantiateAndThrowAfter_MoveNext_Patch
        {
            private static Type _stateType;
            private static PropertyInfo _propState;
            private static PropertyInfo _propThis;
            private static PropertyInfo _propObjPrefab;
            private static PropertyInfo _propAimTarget;
            private static int _offState = int.MinValue;

            [HarmonyTargetMethod]
            public static MethodBase TargetMethod()
            {
                MethodInfo m = AiCore.ResolveCoroutineMoveNext(typeof(Soldier), "_InstantiateAndThrowAfter_d__", out _stateType);
                if (m == null || _stateType == null)
                    return null;
                _propState = _stateType.GetProperty("__1__state", BindingFlags.Public | BindingFlags.Instance);
                _propThis = _stateType.GetProperty("__4__this", BindingFlags.Public | BindingFlags.Instance);
                _propObjPrefab = _stateType.GetProperty("objPrefab", BindingFlags.Public | BindingFlags.Instance);
                _propAimTarget = _stateType.GetProperty("aimTarget", BindingFlags.Public | BindingFlags.Instance);
                return (_propState != null && _propThis != null && _propObjPrefab != null && _propAimTarget != null) ? m : null;
            }

            public static void Prefix(Il2CppObjectBase __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value || __instance == null || __instance.Pointer == IntPtr.Zero ||
                        _propState == null || _propThis == null || _propObjPrefab == null || _propAimTarget == null)
                        return;

                    if (_offState == int.MinValue)
                        _offState = AiCore.ResolveIl2CppFieldOffset(_stateType, "<>1__state");
                    int curState = _offState > 0 ? Marshal.ReadInt32(__instance.Pointer + _offState) : (int)_propState.GetValue(__instance);
                    if (curState != 2)
                        return;

                    Soldier thrower = _propThis.GetValue(__instance) as Soldier;
                    if (!AiCore.IsLocallyOwnedBot(thrower) ||
                        !AiCore.TryGetSoldierHandles(thrower.Pointer, out AiCore.SoldierFastHandles h))
                    {
                        return;
                    }

                    float now = AiCore.FastTime;
                    GameObject objPrefab = _propObjPrefab.GetValue(__instance) as GameObject;
                    if (now <= h.Combat.PendingSmokeAimUntil &&
                        (h.Combat.PendingSmokePrefabPtr == IntPtr.Zero ||
                         (objPrefab != null && objPrefab.Pointer == h.Combat.PendingSmokePrefabPtr)))
                    {
                        _activeSmokeBallisticOverride = true;
                        _activeSmokeBallisticTarget = h.Combat.PendingSmokeAimPoint;
                        _activeBallisticHasPullback = false;
                        h.Combat.PendingSmokeAimUntil = 0f;
                        h.Combat.PendingSmokePrefabPtr = IntPtr.Zero;

                        Spottable smokeTarget = _propAimTarget.GetValue(__instance) as Spottable;
                        if (smokeTarget == null ||
                            !AiCore.IsValidAliveSpottable(smokeTarget) ||
                            smokeTarget.IsAirVehicle())
                        {
                            _propAimTarget.SetValue(__instance, thrower.Cast<Spottable>());
                        }
                        return;
                    }

                    if (now <= h.Combat.PendingLethalAimUntil &&
                        (h.Combat.PendingLethalPrefabPtr == IntPtr.Zero ||
                         (objPrefab != null && objPrefab.Pointer == h.Combat.PendingLethalPrefabPtr)))
                    {
                        Vector3 effectivePos = h.Combat.PendingLethalAimPoint;
                        bool isVeh = h.Combat.PendingLethalIsVehicle;
                        bool fixedBlindPoint = h.Combat.PendingLethalFixedBlindPoint;
                        bool useCallerTarget = false;
                        Spottable aimTarget = _propAimTarget.GetValue(__instance) as Spottable;
                        if (fixedBlindPoint)
                        {
                            if (aimTarget == null || !AiCore.IsValidAliveSpottable(aimTarget))
                                _propAimTarget.SetValue(__instance, thrower.Cast<Spottable>());
                        }
                        else if (aimTarget != null && AiCore.IsValidAliveSpottable(aimTarget))
                        {
                            bool stillSeesTarget = !ReferenceEquals(h.Ai, null) &&
                                                   AiCore.GetRawVisibleTargetPtr(h.Ai) == aimTarget.Pointer &&
                                                   AiCore.HasEnemyAndCanFireAtHimFast(h.Ai);
                            if (isVeh)
                            {
                                useCallerTarget = true;
                            }
                            else if (CombatAndSupportPolicy.ShouldTrackLiveGrenadeTargetAtRelease(fixedBlindPoint, isVeh, stillSeesTarget))
                            {
                                Vector3 livePos = aimTarget.GetCenterOfUnit();
                                Vector3 diff = AiCore.VecSub(in livePos, in effectivePos);
                                float diffSq = AiCore.VecSqrMag(in diff);
                                if (diffSq <= 2.5f * 2.5f)
                                {
                                    effectivePos = livePos;
                                }
                                else if (diffSq > 0.01f)
                                {
                                    float diffLen = MathF.Sqrt(diffSq);
                                    effectivePos = AiCore.VecAddScaled(in effectivePos, AiCore.VecScale(in diff, 1f / diffLen), 2.5f);
                                }
                            }
                        }
                        else
                        {
                            _propAimTarget.SetValue(__instance, thrower.Cast<Spottable>());
                        }

                        _activeLethalBallisticOverride = true;
                        _activeLethalBallisticTarget = effectivePos;
                        _activeLethalBallisticIsVehicle = isVeh;
                        _activeLethalUseCallerTarget = useCallerTarget;
                        _activeLethalBallisticVetScale = AiCore.Clamp(h.Combat.PendingLethalVetScale, 0.55f, 1.0f);
                        _activeLethalBallisticSupp = AiCore.GetSuppressionFast(thrower);
                        _activeBallisticIgnoreRoot = h.Tr != null ? h.Tr.root : null;
                        _activeBallisticIgnoreVehicles = isVeh;
                        _activeBallisticHasPullback = false;

                        h.Combat.PendingLethalAimUntil = 0f;
                        h.Combat.PendingLethalPrefabPtr = IntPtr.Zero;
                        h.Combat.PendingLethalFixedBlindPoint = false;
                    }
                }
                catch { }
            }

            public static Exception Finalizer(Exception __exception)
            {
                _activeSmokeBallisticOverride = false;
                _activeLethalBallisticOverride = false;
                _activeLethalBallisticIsVehicle = false;
                _activeLethalUseCallerTarget = false;
                _activeLethalBallisticSupp = 0f;
                _activeBallisticIgnoreRoot = null;
                _activeBallisticIgnoreVehicles = false;
                _activeBallisticHasPullback = false;
                return __exception;
            }
        }

        [HarmonyPatch(typeof(Soldier), nameof(Soldier.CalculateBallisticThrow))]
        public static class Soldier_CalculateBallisticThrow_Patch
        {
            public static bool Prefix(Vector3 __0, ref Vector3 __1, float __2, ref Vector3 __3, ref bool __result)
            {
                if (_activeSmokeBallisticOverride)
                {
                    try
                    {
                        Vector3 startSmoke = _activeBallisticHasPullback ? _activeBallisticPullbackPos : __0;
                        Vector3 target = _activeSmokeBallisticTarget;
                        Vector3 flat = AiCore.Vec3(target.x - startSmoke.x, 0f, target.z - startSmoke.z);
                        float flatDist = AiCore.VecMag(in flat);
                        float g = AiCore.Max(1.0f, AiCore.Abs(Physics.gravity.y));
                        float angleRad = AiCore.Clamp(Soldier.aiThrowAngleDeg, 15.0f, 75.0f) * 0.0174532925f;
                        float safeMaxHoriz = AiCore.Max(4.0f, (__2 * __2 / g) * 0.68f * AiCore.Clamp(MathF.Sin(2.0f * angleRad), 0.50f, 1.0f));
                        float clampedDist = AiCore.Clamp(flatDist, 2.0f, safeMaxHoriz);
                        Vector3 dir = flatDist > 0.001f ? AiCore.VecScale(in flat, 1f / flatDist) : AiCore.Vec3(0f, 0f, 1f);

                        float targetY = AiCore.Clamp(target.y, startSmoke.y - 6.0f, startSmoke.y + 1.25f);
                        float maxCeilingY = startSmoke.y + clampedDist * MathF.Tan(angleRad) - AiCore.Max(1.0f, clampedDist * 0.25f);
                        if (targetY > maxCeilingY)
                            targetY = maxCeilingY;

                        Vector3 clampedSmokeTarget = AiCore.Vec3(startSmoke.x + dir.x * clampedDist, targetY, startSmoke.z + dir.z * clampedDist);
                        __1 = clampedSmokeTarget;
                        if (TrySolveAdaptiveBallisticThrow(startSmoke, clampedSmokeTarget, __2, g, null, out Vector3 smokeVel, out _))
                        {
                            __3 = smokeVel;
                            __result = true;
                            return false;
                        }
                    }
                    catch { }
                    return true;
                }

                if (_activeLethalBallisticOverride)
                {
                    try
                    {
                        Vector3 startPos = _activeBallisticHasPullback ? _activeBallisticPullbackPos : __0;
                        Vector3 baseTarget = (_activeLethalBallisticIsVehicle && _activeLethalUseCallerTarget)
                            ? __1
                            : _activeLethalBallisticTarget;

                        float dx = baseTarget.x - startPos.x;
                        float dz = baseTarget.z - startPos.z;
                        float flatDist = MathF.Sqrt(dx * dx + dz * dz);
                        float aimY = baseTarget.y;
                        if (!_activeLethalBallisticIsVehicle && (aimY - startPos.y) <= 1.8f)
                            aimY -= 0.35f;

                        Vector3 aimedTarget = AiCore.Vec3(baseTarget.x, aimY, baseTarget.z);
                        if (!_activeLethalBallisticIsVehicle && flatDist > 6.5f)
                        {
                            Vector3 flatDir = AiCore.Vec3(dx / flatDist, 0f, dz / flatDist);
                            Vector3 perp = AiCore.Vec3(flatDir.z, 0f, -flatDir.x);
                            float spreadRadius = CombatAndSupportPolicy.ComputeLethalGrenadeScatterRadius(
                                flatDist,
                                _activeLethalBallisticVetScale,
                                _activeLethalBallisticSupp);
                            float latOff = UnityEngine.Random.Range(-1f, 1f) * spreadRadius;
                            float rngOff = UnityEngine.Random.Range(-1f, 1f) * spreadRadius;
                            aimedTarget.x += perp.x * latOff + flatDir.x * rngOff;
                            aimedTarget.z += perp.z * latOff + flatDir.z * rngOff;
                        }

                        float g = AiCore.Max(1.0f, AiCore.Abs(Physics.gravity.y));
                        __result = TrySolveAdaptiveBallisticThrow(
                            startPos,
                            aimedTarget,
                            __2,
                            g,
                            _activeBallisticSegmentBlockedCheck,
                            out Vector3 solvedVel,
                            out _);
                        __3 = solvedVel;
                        return false;
                    }
                    catch { }
                }
                return true;
            }
        }

        // =====================================================================
        // Vanilla AI Fix: Anti-Dogpile Medic Triage Reservation (Squad.MedicRoutine)
        // In vanilla Squad.MedicRoutine (0x1808079B0), every medic calls character.GetNearestInjured()
        // and creates a new MedicHealingDestination(injured, character) with ZERO reservation check,
        // causing 3-4 medics to dogpile the same wounded soldier while other casualties bleed out.
        // This patch caps each casualty to 1 medic (or 2 max ONLY if the primary medic is > 20m away
        // or heavily suppressed >= 40f), IMMEDIATELY releases claims if the medic dies, goes down
        // (IsInjured), surrenders, or drops the task, and spreads extra medics to other wounded allies!
        // =====================================================================
        internal struct MedicPatientClaim
        {
            public Soldier PrimaryMedic;
            public Soldier BackupMedic;
        }

        internal static readonly Dictionary<IntPtr, MedicPatientClaim> _medicPatientClaims = new Dictionary<IntPtr, MedicPatientClaim>(32);
        private static readonly List<IntPtr> _reusableDeadPatientPtrs = new List<IntPtr>(32);
        public static int MedicTriageRedirectsCount;

        private static bool IsMedicClaimStillActiveForPatient(Soldier medic, IntPtr patientPtr)
        {
            AiCore.SoldierFastHandles mh = AiCore.GetOrCreateSoldierHandles(medic);
            if (mh == null ||
                !medic.IsAlive ||
                medic.IsInjured ||
                medic.HasSurrended() ||
                AiCore.IsSoldierInVehicleOrTransition(medic) ||
                medic.IsCarried())
            {
                return false;
            }

            if (AiCore.ResolveTargetDestination(mh) != AiCore.CachedDestKind.MedicHeal || mh.CachedHealDest == null)
                return false;

            MedicHealingDestination healDest = mh.CachedHealDest;
            if (healDest.soldierToHealUp == null ||
                healDest.soldierToHealUp.Pointer != patientPtr ||
                healDest.soldierToHealUp.IsDead ||
                !healDest.soldierToHealUp.IsInjured ||
                healDest.soldierToHealUp.IsCarried())
            {
                return false;
            }

            return true;
        }

        private static void PruneAndValidateMedicClaims(IntPtr selfMedicPtr, out IntPtr alreadyClaimedPatientPtr)
        {
            alreadyClaimedPatientPtr = IntPtr.Zero;
            if (_medicPatientClaims.Count == 0)
                return;

            _reusableDeadPatientPtrs.Clear();
            foreach (var kvp in _medicPatientClaims)
            {
                IntPtr patPtr = kvp.Key;
                MedicPatientClaim claim = kvp.Value;

                bool p1Valid = IsMedicClaimStillActiveForPatient(claim.PrimaryMedic, patPtr);
                bool p2Valid = IsMedicClaimStillActiveForPatient(claim.BackupMedic, patPtr);

                if (!p1Valid && p2Valid)
                {
                    claim.PrimaryMedic = claim.BackupMedic;
                    claim.BackupMedic = null;
                    p1Valid = true;
                    p2Valid = false;
                }
                else if (!p2Valid)
                {
                    claim.BackupMedic = null;
                }

                if (!p1Valid)
                {
                    _reusableDeadPatientPtrs.Add(patPtr);
                }
                else
                {
                    _medicPatientClaims[patPtr] = claim;
                    if (claim.PrimaryMedic != null && claim.PrimaryMedic.Pointer == selfMedicPtr)
                        alreadyClaimedPatientPtr = patPtr;
                    else if (claim.BackupMedic != null && claim.BackupMedic.Pointer == selfMedicPtr)
                        alreadyClaimedPatientPtr = patPtr;
                }
            }

            for (int i = 0; i < _reusableDeadPatientPtrs.Count; i++)
            {
                _medicPatientClaims.Remove(_reusableDeadPatientPtrs[i]);
            }
            _reusableDeadPatientPtrs.Clear();
        }

        internal static void ReleaseMedicClaimForSoldier(IntPtr medicPtr, IntPtr patientPtr)
        {
            if (medicPtr == IntPtr.Zero || patientPtr == IntPtr.Zero || _medicPatientClaims.Count == 0)
                return;

            if (!_medicPatientClaims.TryGetValue(patientPtr, out MedicPatientClaim claim))
                return;

            if (claim.PrimaryMedic != null && claim.PrimaryMedic.Pointer == medicPtr)
            {
                if (claim.BackupMedic != null && claim.BackupMedic.Pointer != IntPtr.Zero)
                {
                    claim.PrimaryMedic = claim.BackupMedic;
                    claim.BackupMedic = null;
                    _medicPatientClaims[patientPtr] = claim;
                }
                else
                {
                    _medicPatientClaims.Remove(patientPtr);
                }
            }
            else if (claim.BackupMedic != null && claim.BackupMedic.Pointer == medicPtr)
            {
                claim.BackupMedic = null;
                _medicPatientClaims[patientPtr] = claim;
            }
        }

        [HarmonyPatch(typeof(Squad), nameof(Squad.MedicRoutine))]
        [CompatDomain(CompatYieldFlags.AntiDogpileMedicTriage)]
        [CompatDomain(CompatYieldFlags.BuddyCasualtyDragging)]
        public static class Squad_MedicRoutine_Patch
        {
            public static bool Prefix(SoldierAI ai, Soldier character, out long __state)
            {
                __state = HitchProfiler.BeginTopLevel();
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        !ModCompat.IsEnabled(VisionConfig.EnableAntiDogpileMedicTriage, CompatYieldFlags.AntiDogpileMedicTriage) ||
                        ReferenceEquals(character, null) ||
                        character.Pointer == IntPtr.Zero)
                    {
                        return true;
                    }

                    AiCore.SoldierFastHandles mh = AiCore.GetOrCreateSoldierHandles(character);
                    if (!AiCore.IsLocallyOwnedBot(mh))
                        return true;

                    float now = Time.time;
                    // Match vanilla Squad.MedicRoutine (@ 0x1808079B0), verifying an actual VirtualSyringe item exists in inventory
                    if (!AiCore.HasUsableSyringe(character) ||
                        !character.IsAlive ||
                        character.IsInjured ||
                        (character.Params != null && (!character.Params.canDoMedic || !character.Params.canMove)) ||
                        character.IsCharging() ||
                        character.isInBodyAnimation ||
                        now < mh.Goap.ActiveSyringeHealUntil ||
                        character.HasSurrended() ||
                        AiCore.IsSoldierInVehicleOrTransition(character) ||
                        character.IsCarryingBody() ||
                        mh.Tr == null)
                    {
                        return false;
                    }

                    IntPtr medicPtr = mh.Ptr;
                    PruneAndValidateMedicClaims(medicPtr, out IntPtr activePatientPtr);
                    if (activePatientPtr == IntPtr.Zero &&
                        now < mh.Goap.DefensiveMedicReturnCoverUntil &&
                        !character.IsOnCover())
                    {
                        mh.Goap.DefensiveMedicReturnCoverUntil = 0f;
                        TrySeekNearbyCover(ai, character);
                    }

                    // If this medic is already actively heading to a valid incapacitated (!IsDead && IsInjured) patient, let him continue!
                    if (activePatientPtr != IntPtr.Zero)
                    {
                        IntPtr curDestRaw = AiCore.GetRawTargetDestinationPtr(character);
                        if (curDestRaw != IntPtr.Zero && curDestRaw != mh.CachedDestPtr)
                            mh.NextDestCheckTime = 0f;
                        if (AiCore.ResolveTargetDestination(mh) == AiCore.CachedDestKind.MedicHeal &&
                            mh.CachedHealDest != null)
                        {
                            MedicHealingDestination curHeal = mh.CachedHealDest;
                            Soldier curPat = curHeal.soldierToHealUp;
                            if (curPat != null &&
                                !curPat.IsDead &&
                                curPat.IsInjured &&
                                !curPat.IsCarried())
                            {
                                string myActiveFac = AiCore.GetCachedFaction(mh, now);
                                string patActiveFac = AiCore.GetCachedFaction(curPat);
                                if (AiCore.AreEnemyFactions(myActiveFac, patActiveFac) &&
                                    !IsMedicConfidentlySafeToHealEnemy(ai, character, mh, curPat, now))
                                {
                                    ReleaseMedicClaimForSoldier(medicPtr, curPat.Pointer);
                                    character.CoverPosition(null);
                                    AiCore.InvalidateTargetDestinationCache(character);
                                }
                                else
                                {
                                    DriveMedicHealingApproach(ai, character, mh, curHeal, now);
                                    return false;
                                }
                            }
                        }
                    }

                    Vector3 medicPos = mh.Tr.position;
                    string myFaction = AiCore.GetCachedFaction(mh, now);
                    if (string.IsNullOrEmpty(myFaction))
                        return true;

                    AiCore.EnsureWorldSnapshot();
                    int injCount = AiCore.WorldInjuredSoldierCount;
                    var injuredSoldiers = AiCore.WorldInjuredSoldiers;

                    Soldier bestPatient = null;
                    float bestScoreDistSq = 55.0f * 55.0f;
                    Soldier bestEnemyPow = null;
                    float bestEnemyDistSq = 20.0f * 20.0f;
                    bool skippedDogpiledNearest = false;

                    for (int i = 0; i < injCount; i++)
                    {
                        ref AiCore.SoldierSnapshot sSnap = ref injuredSoldiers[i];
                        if (!sSnap.IsInjured || sSnap.Ptr == medicPtr || sSnap.IsOnVehicle || sSnap.Ref == null)
                            continue;

                        if (mh.Goap.MedicUnreachablePatientPtr == sSnap.Ptr && now < mh.Goap.MedicUnreachableUntil)
                            continue;

                        float dSq = (sSnap.Pos - medicPos).sqrMagnitude;
                        bool sameFloorOrFar = !(Mathf.Abs(sSnap.Pos.y - medicPos.y) > 4.5f && dSq < 12.0f * 12.0f);
                        if (!AiCore.AreSameSideFactions(myFaction, sSnap.Faction))
                        {
                            if (bestPatient == null &&
                                dSq < bestEnemyDistSq &&
                                sameFloorOrFar &&
                                AiCore.AreEnemyFactions(myFaction, sSnap.Faction))
                            {
                                Soldier ePat = sSnap.Ref;
                                if (!ePat.IsDead &&
                                    ePat.IsInjured &&
                                    !ePat.IsCarried() &&
                                    !ePat.IsOnVehicle() &&
                                    !ePat.HasSurrended() &&
                                    (!_medicPatientClaims.TryGetValue(sSnap.Ptr, out MedicPatientClaim eClaim) ||
                                     eClaim.PrimaryMedic == null ||
                                     eClaim.PrimaryMedic.Pointer == medicPtr))
                                {
                                    bestEnemyDistSq = dSq;
                                    bestEnemyPow = ePat;
                                }
                            }
                            continue;
                        }

                        Soldier pat = sSnap.Ref;
                        if (pat.IsDead || !pat.IsInjured || pat.IsCarried() || pat.IsOnVehicle())
                            continue;

                        if (dSq > 55.0f * 55.0f || !sameFloorOrFar)
                            continue;

                        bool isBackupSlot = false;
                        if (_medicPatientClaims.TryGetValue(sSnap.Ptr, out MedicPatientClaim existingClaim) &&
                            existingClaim.PrimaryMedic != null &&
                            existingClaim.PrimaryMedic.Pointer != medicPtr)
                        {
                            // Hard cap of 2 medics max per casualty (and only allow a 2nd medic if the 1st medic is > 20m away or heavily suppressed >= 40f!)
                            if (existingClaim.BackupMedic != null && existingClaim.BackupMedic.Pointer != medicPtr)
                            {
                                skippedDogpiledNearest = true;
                                continue;
                            }

                            Soldier p1 = existingClaim.PrimaryMedic;
                            float p1DistSq = p1.transform != null ? (p1.transform.position - sSnap.Pos).sqrMagnitude : 0f;
                            bool p1NeedsBackup = p1DistSq > 20.0f * 20.0f || p1.GetSuppressionValue() >= 40.0f;
                            if (!p1NeedsBackup)
                            {
                                skippedDogpiledNearest = true;
                                continue;
                            }
                            isBackupSlot = true;
                        }

                        // Strongly prefer completely unclaimed casualties over adding a 2nd backup medic
                        float effectiveDistSq = isBackupSlot ? (dSq * 2.5f + 225.0f) : dSq;
                        if (effectiveDistSq < bestScoreDistSq)
                        {
                            bestScoreDistSq = effectiveDistSq;
                            bestPatient = pat;
                        }
                    }

                    if (bestPatient == null &&
                        bestEnemyPow != null &&
                        IsMedicConfidentlySafeToHealEnemy(ai, character, mh, bestEnemyPow, now, knownHasWoundedFriendlyNearby: false))
                    {
                        bestPatient = bestEnemyPow;
                    }

                    if (bestPatient != null)
                    {
                        if (VisionConfig.EnableEmergentDecisionEngine.Value)
                        {
                            Vector3 patPos = bestPatient.transform != null ? bestPatient.transform.position : medicPos;
                            bool patInOpen = !bestPatient.IsOnCover() && !AiCore.HasLowCeilingOverhead(patPos, 4.2f);
                            bool medUnderFire = now < mh.Vision.UnderFireUntil;
                            float medHarmEst = Mathf.Clamp01(character.GetSuppressionValue() / 65.0f + (medUnderFire ? 0.35f : 0f));
                            float patHarmEst = patInOpen ? (medUnderFire ? 0.45f : 0.32f) : 0.15f;
                            bool hasCloseThreat = ai != null && ai.HasEnemyAndCanFireAtHim && ai.distFromTarget > 0.1f && ai.distFromTarget <= 24.0f;
                            Squad medSq = AiCore.GetCachedSquad(mh, now);
                            bool smokeActive = medSq != null && medSq.Pointer != IntPtr.Zero && _squadBlackboards.TryGetValue(medSq.Pointer, out SquadBlackboard medB) && now < medB.SmokeActiveUntil;
                            bool canDrag = ModCompat.IsEnabled(VisionConfig.EnableBuddyCasualtyDragging, CompatYieldFlags.BuddyCasualtyDragging) &&
                                           patInOpen &&
                                           !bestPatient.IsOnCover() &&
                                           !character.isBleeding &&
                                           (patPos - medicPos).sqrMagnitude <= 10.0f * 10.0f;
                            var tier = EmergentEngine.EvaluateDefensiveMedicTier(
                                patInOpen,
                                smokeActive,
                                hasCloseThreat,
                                medHarmEst,
                                patHarmEst,
                                character.GetSuppressionValue(),
                                canDrag,
                                character.IsCarryingBody());
                            if (tier == EmergentEngine.DefensiveMedicTier.HoldCoverAbort ||
                                (tier == EmergentEngine.DefensiveMedicTier.DragToCoverThenRevive && patInOpen))
                            {
                                ReleaseMedicClaimForSoldier(medicPtr, bestPatient.Pointer);
                                mh.Goap.MedicUnreachablePatientPtr = bestPatient.Pointer;
                                mh.Goap.MedicUnreachableUntil = now + 1.5f;
                                if (AiCore.ResolveTargetDestination(mh) == AiCore.CachedDestKind.MedicHeal)
                                {
                                    character.CoverPosition(null);
                                    AiCore.InvalidateTargetDestinationCache(character);
                                }
                                if (tier == EmergentEngine.DefensiveMedicTier.HoldCoverAbort && !character.IsOnCover())
                                    TrySeekNearbyCover(ai, character);
                                return false;
                            }
                        }

                        IntPtr bestPtr = bestPatient.Pointer;
                        _medicPatientClaims.TryGetValue(bestPtr, out MedicPatientClaim claim);
                        if (claim.PrimaryMedic == null || claim.PrimaryMedic.Pointer == medicPtr)
                            claim.PrimaryMedic = character;
                        else
                            claim.BackupMedic = character;
                        _medicPatientClaims[bestPtr] = claim;

                        MedicHealingDestination newHealDest = new MedicHealingDestination(bestPatient, character);
                        AiCore.AssignBotCoverOrDestination(ai, character, newHealDest.Cast<AiDestination>(), requestImmediatePath: true);
                        DriveMedicHealingApproach(ai, character, mh, newHealDest, now);

                        if (skippedDogpiledNearest)
                        {
                            MedicTriageRedirectsCount++;
                            AiCore.LogDebug("MedicTriage", $"{myFaction} medic redirected to secondary casualty (avoided dogpile).");
                        }
                    }
                    else
                    {
                        IntPtr postDestRaw = AiCore.GetRawTargetDestinationPtr(character);
                        if (postDestRaw != IntPtr.Zero)
                        {
                            if (postDestRaw != mh.CachedDestPtr)
                                mh.NextDestCheckTime = 0f;
                            if (AiCore.ResolveTargetDestination(mh) == AiCore.CachedDestKind.MedicHeal)
                            {
                                character.CoverPosition(null);
                                AiCore.InvalidateTargetDestinationCache(character);
                            }
                        }
                        if (skippedDogpiledNearest)
                        {
                            // All nearby wounded already have a healthy nearby medic (or 2 max): keep rifle up in cover!
                            MedicTriageRedirectsCount++;
                        }
                    }

                    return false;
                }
                catch { }
                return true;
            }

            public static void Postfix(long __state)
            {
                HitchProfiler.End(HitchBucket.VanMedicRtn, __state);
            }
        }

        [HarmonyPatch(typeof(MedicHealingDestination), nameof(MedicHealingDestination.OnCoverReached))]
        public static class MedicHealingDestination_OnCoverReached_Patch
        {
            public static bool Prefix(MedicHealingDestination __instance, Soldier __0)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        ReferenceEquals(__instance, null) ||
                        ReferenceEquals(__0, null) ||
                        __0.Pointer == IntPtr.Zero)
                    {
                        return true;
                    }

                    AiCore.SoldierFastHandles medH = AiCore.GetOrCreateSoldierHandles(__0);
                    if (!AiCore.IsLocallyOwnedBot(medH))
                        return true;

                    Soldier patient = __instance.soldierToHealUp;
                    if (ReferenceEquals(patient, null) || patient == null || patient.Pointer == IntPtr.Zero)
                        return true;

                    if (!AiCore.HasUsableSyringe(__0))
                    {
                        __instance.coverReached = true;
                        ReleaseMedicClaimForSoldier(__0.Pointer, patient.Pointer);
                        __0.CoverPosition(null);
                        AiCore.InvalidateTargetDestinationCache(__0);
                        return false;
                    }

                    float now = Time.time;
                    string medFac = AiCore.GetCachedFaction(medH, now);
                    string patFac = AiCore.GetCachedFaction(patient);
                    if (AiCore.AreEnemyFactions(medFac, patFac) &&
                        !IsMedicConfidentlySafeToHealEnemy(medH.Ai, __0, medH, patient, now))
                    {
                        __instance.coverReached = true;
                        ReleaseMedicClaimForSoldier(__0.Pointer, patient.Pointer);
                        __0.CoverPosition(null);
                        AiCore.InvalidateTargetDestinationCache(__0);
                        return false;
                    }
                }
                catch { }
                return true;
            }
        }

        // =====================================================================
        // Vanilla AI Fix: Handheld Knee-Mortar Danger-Close Friendly-Fire Guard
        // In vanilla SoldierAI.MortarTarget (0x18055CA60), mortar bots pick the single closest
        // spotted enemy (or keep shelling Squad.mortarOrderPos) with ZERO friendly-troop blast check.
        // Redirect danger-close mortar aims to a spotted enemy cluster clear of friendlies, or hold fire!
        // =====================================================================
        [HarmonyPatch(typeof(SoldierAI), nameof(SoldierAI.MortarTarget))]
        public static class SoldierAI_MortarTarget_Patch
        {
            public static void Postfix(SoldierAI __instance, ref float __0, ref Spottable __result)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        VisionConfig.FriendlyFireConeDegrees.Value <= 0.1f ||
                        __instance == null ||
                        __result == null ||
                        __result.Pointer == IntPtr.Zero)
                    {
                        return;
                    }

                    AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandlesByAi(__instance);
                    if (!AiCore.IsLocallyOwnedBot(sh) || sh.Tr == null)
                        return;

                    Soldier soldier = sh.Ref;
                    string myFaction = AiCore.GetCachedFaction(sh, Time.time);
                    if (string.IsNullOrEmpty(myFaction))
                        return;

                    Vector3 targetPos = __result.GetCenterOfUnit();
                    if (!AiCore.IsIndirectFireImpactDangerClose(myFaction, targetPos, sh.Ptr, 14.0f, 18.0f))
                        return;

                    FriendlyFirePrevented++;

                    KneeMortar mortar = __instance.HeldMortar;
                    Spottable bestSafeTarget = null;
                    float bestSafeDist = 0f;
                    float bestScore = -9999f;

                    if (mortar != null && mortar.Pointer != IntPtr.Zero)
                    {
                        RefreshCombinedArmsIntelIfNeeded();
                        Vector3 myPos = sh.Tr.position;
                        int clusterCount = _knownEnemyClusters.Count;

                        for (int i = 0; i < clusterCount; i++)
                        {
                            KnownEnemyCluster cluster = _knownEnemyClusters[i];
                            if (AiCore.AreSameSideFactions(myFaction, cluster.Faction))
                                continue;

                            for (int pass = 0; pass < 2; pass++)
                            {
                                Spottable cand = pass == 0 ? cluster.PrimarySoldier : cluster.SecondarySoldier;
                                if (!AiCore.IsValidAliveSpottable(cand))
                                    continue;

                                Vector3 candPos = cand.GetCenterOfUnit();
                                float d = Vector3.Distance(myPos, candPos);
                                if (!mortar.InRange(soldier, d))
                                    continue;

                                if (AiCore.IsIndirectFireImpactDangerClose(myFaction, candPos, sh.Ptr, 14.0f, 18.0f))
                                    continue;

                                float score = cluster.BasePriority - d * 0.15f;
                                if (score > bestScore)
                                {
                                    bestScore = score;
                                    bestSafeTarget = cand;
                                    bestSafeDist = d;
                                }
                                break;
                            }
                        }
                    }

                    if (bestSafeTarget != null)
                    {
                        __result = bestSafeTarget;
                        __0 = bestSafeDist;
                        AiCore.LogDebug("MortarFFSaved", $"{myFaction} mortarman shifted target away from danger-close friendlies ({bestSafeDist:F0}m).", 5.0f);
                    }
                    else
                    {
                        __result = null;
                        __0 = 0f;
                        AiCore.LogDebug("MortarFFSaved", $"{myFaction} mortarman held fire (all targets danger-close to friendlies).", 5.0f);
                    }
                }
                catch { }
            }
        }

        private static float FindClosestFriendlyDistToPointForMortar(string myFaction, IntPtr shooterPtr, Vector3 impactPos)
        {
            AiCore.EnsureWorldSnapshot();
            float bestSq = float.MaxValue;

            var soldiers = AiCore.WorldSoldiers;
            int count = AiCore.WorldSoldierCount;
            for (int i = 0; i < count; i++)
            {
                ref AiCore.SoldierSnapshot ss = ref soldiers[i];
                if (ss.Ptr == IntPtr.Zero || ss.Ptr == shooterPtr || !AiCore.AreSameSideFactions(myFaction, ss.Faction))
                    continue;
                float dSq = (ss.Pos - impactPos).sqrMagnitude;
                if (dSq < bestSq)
                    bestSq = dSq;
            }

            var injured = AiCore.WorldInjuredSoldiers;
            int injCount = AiCore.WorldInjuredSoldierCount;
            for (int i = 0; i < injCount; i++)
            {
                ref AiCore.SoldierSnapshot inj = ref injured[i];
                if (inj.Ptr == IntPtr.Zero || inj.Ptr == shooterPtr || !AiCore.AreSameSideFactions(myFaction, inj.Faction))
                    continue;
                float dSq = (inj.Pos - impactPos).sqrMagnitude;
                if (dSq < bestSq)
                    bestSq = dSq;
            }

            return bestSq < float.MaxValue ? Mathf.Sqrt(bestSq) : -1f;
        }

        private static bool IsKneeMortarAimDangerCloseForBot(KneeMortar mortar, Soldier shooter)
        {
            if (mortar == null || shooter == null || shooter.transform == null || string.IsNullOrEmpty(shooter.faction))
                return false;

            Vector3 shooterPos = shooter.transform.position;
            Vector3 aimDir = Vector3.zero;
            Spottable vis = shooter.aiController != null ? shooter.aiController.visibleTarget : null;
            if (vis != null && AiCore.IsValidAliveSpottable(vis) && !vis.IsAirVehicle())
            {
                Vector3 toVis = vis.GetCenterOfUnit() - shooterPos;
                toVis.y = 0f;
                if (toVis.sqrMagnitude > 0.001f)
                    aimDir = toVis.normalized;
            }
            if (aimDir.sqrMagnitude <= 0.001f)
            {
                Vector3 flatFwd = shooter.transform.forward;
                flatFwd.y = 0f;
                aimDir = flatFwd.sqrMagnitude > 0.001f ? flatFwd.normalized : Vector3.forward;
            }

            float targetDist = -1f;
            try
            {
                float td = KneeMortar.TargetDistance(shooter);
                if (td > 1.0f && td < 9999.0f)
                    targetDist = td;
            }
            catch { }

            float range = CombatAndSupportPolicy.ResolveKneeMortarPredictedRange(
                targetDist,
                mortar.CurrentRange,
                mortar.rangeMeters,
                mortar.minRange,
                mortar.maxRange);

            string myFac = shooter.faction;
            IntPtr shooterPtr = shooter.Pointer;

            for (int s = 0; s < 3; s++)
            {
                float mult = s == 0 ? 0.92f : (s == 1 ? 1.0f : 1.08f);
                float sampleDist = range * mult;
                Vector3 predictedImpact = shooterPos + aimDir * sampleDist;
                float closestFriend = FindClosestFriendlyDistToPointForMortar(myFac, shooterPtr, predictedImpact);
                if (CombatAndSupportPolicy.EvaluateKneeMortarFollowUpSafety(sampleDist, closestFriend, 18.0f, 13.0f) != KneeMortarFireSafety.Safe ||
                    AiCore.IsIndirectFireImpactDangerClose(myFac, predictedImpact, shooterPtr, 13.0f, 17.0f))
                {
                    return true;
                }
            }

            return false;
        }

        [HarmonyPatch(typeof(KneeMortar), nameof(KneeMortar.Use))]
        public static class KneeMortar_Use_Patch
        {
            public static bool Prefix(KneeMortar __instance, Creature __0, ref bool __result)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        VisionConfig.FriendlyFireConeDegrees.Value <= 0.1f ||
                        __instance == null ||
                        __0 == null)
                    {
                        return true;
                    }

                    Soldier soldier = __0.TryCast<Soldier>();
                    if (!AiCore.IsLocallyOwnedBot(soldier))
                        return true;

                    if (IsKneeMortarAimDangerCloseForBot(__instance, soldier))
                    {
                        FriendlyFirePrevented++;
                        __result = false;
                        return false;
                    }
                }
                catch { }
                return true;
            }
        }

        [HarmonyPatch(typeof(KneeMortar), nameof(KneeMortar.Fire))]
        public static class KneeMortar_Fire_Patch
        {
            public static bool Prefix(KneeMortar __instance, Creature __0, ref bool __result)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        VisionConfig.FriendlyFireConeDegrees.Value <= 0.1f ||
                        __instance == null ||
                        __0 == null)
                    {
                        return true;
                    }

                    Soldier soldier = __0.TryCast<Soldier>();
                    if (!AiCore.IsLocallyOwnedBot(soldier))
                        return true;

                    if (IsKneeMortarAimDangerCloseForBot(__instance, soldier))
                    {
                        FriendlyFirePrevented++;
                        __result = false;
                        return false;
                    }
                }
                catch { }
                return true;
            }
        }

        // =====================================================================
        // Live Grenade Kick-Back & Evasion Reflexes (Single-Kicker Auction + Co-op Sync)
        // =====================================================================
        internal const byte GrenadeKickPhotonEventCode = CoopProtocol.GrenadeKickEventCode;

        internal struct LiveGrenadeEntry
        {
            public IntPtr Ptr;
            public ItemGrenade Ref;
            public Soldier Activator;
            public Vector3 Pos;
            public Vector3 ThrowOrigin;
            public string ThrowerFaction;
            public float ActivatedTime;
            public float ReleasedTime;
            public float ExpectedExplodeTime;
            public float BlastRadius;
            public Vector3 Vel;
            public float SpeedSq;
            public bool IsHeldInHand;
            public bool IsKickable;
            public bool CanDamageLocal;
            public bool IsPhosphorus;
            public bool WasKicked;
            public float NextKickAllowedTime;
            public IntPtr AssignedKickerPtr;
            public float AssignedKickerUntil;
            public bool HasImpacted;
            public bool IsImpactFuse;
        }

        private static readonly List<LiveGrenadeEntry> _activeLiveGrenades = new List<LiveGrenadeEntry>(16);
        private static float _nextLiveGrenadeRefreshTime;

        internal static void ClearActiveLiveGrenades()
        {
            _activeLiveGrenades.Clear();
            _nextLiveGrenadeRefreshTime = 0f;
        }

        private static bool IsThrowerAliveAndActive(Soldier activator)
        {
            return AiCore.IsAliveFast(activator) && !AiCore.IsInjuredFast(activator);
        }

        private static void ClearPreChargeUnmountedSoldiers()
        {
            _preChargeUnmountedSoldiers.Clear();
        }

        internal static void RegisterCloseCombatSceneResets()
        {
            BattleStateRegistry.RegisterSceneReset("LiveGrenades", ClearActiveLiveGrenades);
            BattleStateRegistry.RegisterSceneReset("SurrenderPolicyFlags", ResetSurrenderPolicyFlags);
            BattleStateRegistry.RegisterSceneReset("PreChargeBayonets", ClearPreChargeUnmountedSoldiers);
        }

        [HarmonyPatch(typeof(ItemGrenade), nameof(ItemGrenade.ActivateGrenade))]
        [CompatDomain(CompatYieldFlags.LiveGrenadeReflexes)]
        public static class ItemGrenade_ActivateGrenade_Patch
        {
            public static void Postfix(ItemGrenade __instance, Soldier __0, bool __1)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero)
                    {
                        return;
                    }

                    // Prevent fast-thrown/kicked grenades from tunneling through thin walls, doors, or sandbags,
                    // and pull back grenades whose rightHand spawn point clipped through a wall from the thrower's chest.
                    Rigidbody grenRb = __instance.RB;
                    if (grenRb != null && !grenRb.isKinematic)
                    {
                        grenRb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
                    }

                    if (__0 != null &&
                        __0.Pointer != IntPtr.Zero &&
                        !AiCore.IsAnyHumanPlayerSoldier(__0) &&
                        __0.transform != null &&
                        __instance.transform != null)
                    {
                        float originH = __0.m_pose == SoldierPose.Prone ? 0.45f : (__0.m_pose == SoldierPose.Crouch ? 1.00f : 1.35f);
                        Vector3 originPos = __0.transform.position + Vector3.up * originH;
                        Vector3 grenPos = __instance.transform.position;
                        Vector3 delta = grenPos - originPos;
                        float distSq = delta.sqrMagnitude;
                        if (distSq > 0.04f && distSq <= 1.9f * 1.9f &&
                            AiCore.LinecastEnvironment(originPos, grenPos, __0.transform.root, out RaycastHit wallHit, ignoreVehicles: false))
                        {
                            Vector3 safePos = wallHit.point + wallHit.normal * 0.14f;
                            if ((safePos - originPos).sqrMagnitude > distSq)
                                safePos = Vector3.Lerp(originPos, wallHit.point, 0.72f);
                            Vector3 liftPos = AiCore.Vec3(safePos.x, safePos.y + 0.18f, safePos.z);
                            if (!AiCore.LinecastEnvironment(safePos, liftPos, __0.transform.root, out _, ignoreVehicles: false))
                                safePos = liftPos;
                            __instance.transform.position = safePos;
                            if (grenRb != null && !grenRb.isKinematic)
                                grenRb.position = safePos;
                            if (_activeSmokeBallisticOverride || _activeLethalBallisticOverride)
                            {
                                _activeBallisticPullbackPos = safePos;
                                _activeBallisticHasPullback = true;
                            }
                        }
                    }

                    if (!ModCompat.IsEnabled(VisionConfig.EnableLiveGrenadeReflexes, CompatYieldFlags.LiveGrenadeReflexes))
                        return;

                    bool isSmoke = __instance.grenadeType == GrenadeType.smokeGrenade;
                    bool isPhosphorus = __instance.grenadeType == GrenadeType.phosporusGrenade;
                    if (!Logic.GrenadeAvoidancePolicy.ShouldTrackLiveGrenade(
                            isSmoke,
                            isPhosphorus,
                            __instance.explosionDamage,
                            IsIncendiaryGrenadeObject(__instance)))
                    {
                        return;
                    }

                    FuseType fuse = __instance.fuseType;
                    if (fuse != FuseType.TimeFuse &&
                        fuse != FuseType.StickyTimeFuse &&
                        fuse != FuseType.ExplodeOnImpact)
                    {
                        return;
                    }

                    float now = AiCore.FastTime;
                    Transform gTr = __instance.transform;
                    Vector3 pos = AiCore.IsUnityAlive(gTr) ? AiCore.FastGetPosition(gTr) : Vector3.zero;
                    bool isHeldInHand = (AiCore.IsUnityAlive(gTr) && gTr.parent != null) || !__instance.IsPhysicEnabled();
                    Vector3 throwOrigin = AiCore.IsUnityAlive(__0) && AiCore.IsUnityAlive(__0.transform)
                        ? AiCore.FastGetPosition(__0.transform)
                        : pos;
                    string throwerFaction = AiCore.IsUnityAlive(__0) ? AiCore.GetCachedFaction(__0) : string.Empty;

                    bool isImpactFuse = fuse == FuseType.ExplodeOnImpact;
                    float rawFuse = __instance.explodeAfter;
                    float fuseSeconds = isImpactFuse
                        ? 1.6f
                        : Mathf.Clamp(rawFuse > 0.1f ? rawFuse : 4.0f, 0.8f, 12.0f);
                    float rawBlast = __instance.explosionRadius > 0.1f ? __instance.explosionRadius : 6.5f;
                    float blastRadius = Mathf.Clamp(rawBlast * AiCore.GetActiveExplosionRadiusMultiplier(), Logic.GrenadeAvoidancePolicy.MinTrackedBlastRadiusMeters, 16.0f);
                    Rigidbody initRb = __instance.RB;
                    Vector3 initVel = AiCore.IsUnityAlive(initRb) ? initRb.velocity : Vector3.zero;
                    float initSpeedSq = AiCore.VecSqrMag(in initVel);

                    IntPtr ptr = __instance.Pointer;
                    for (int i = 0; i < _activeLiveGrenades.Count; i++)
                    {
                        if (_activeLiveGrenades[i].Ptr == ptr)
                        {
                            LiveGrenadeEntry existing = _activeLiveGrenades[i];
                            existing.Ref = __instance;
                            existing.Activator = __0;
                            existing.Pos = pos;
                            existing.ThrowOrigin = throwOrigin;
                            existing.ThrowerFaction = throwerFaction;
                            existing.ActivatedTime = now;
                            existing.ReleasedTime = now;
                            existing.ExpectedExplodeTime = now + fuseSeconds;
                            existing.BlastRadius = blastRadius;
                            existing.Vel = initVel;
                            existing.SpeedSq = initSpeedSq;
                            existing.IsHeldInHand = isHeldInHand;
                            existing.IsKickable = fuse == FuseType.TimeFuse;
                            existing.CanDamageLocal = __1;
                            existing.IsPhosphorus = isPhosphorus;
                            existing.WasKicked = false;
                            existing.NextKickAllowedTime = 0f;
                            existing.AssignedKickerPtr = IntPtr.Zero;
                            existing.AssignedKickerUntil = 0f;
                            existing.HasImpacted = false;
                            existing.IsImpactFuse = isImpactFuse;
                            _activeLiveGrenades[i] = existing;
                            _nextLiveGrenadeRefreshTime = 0f;
                            return;
                        }
                    }

                    if (_activeLiveGrenades.Count >= 48)
                        return;

                    _activeLiveGrenades.Add(new LiveGrenadeEntry
                    {
                        Ptr = ptr,
                        Ref = __instance,
                        Activator = __0,
                        Pos = pos,
                        ThrowOrigin = throwOrigin,
                        ThrowerFaction = throwerFaction,
                        ActivatedTime = now,
                        ReleasedTime = now,
                        ExpectedExplodeTime = now + fuseSeconds,
                        BlastRadius = blastRadius,
                        Vel = initVel,
                        SpeedSq = initSpeedSq,
                        IsHeldInHand = isHeldInHand,
                        IsKickable = fuse == FuseType.TimeFuse,
                        CanDamageLocal = __1,
                        IsPhosphorus = isPhosphorus,
                        WasKicked = false,
                        NextKickAllowedTime = 0f,
                        AssignedKickerPtr = IntPtr.Zero,
                        AssignedKickerUntil = 0f,
                        HasImpacted = false,
                        IsImpactFuse = isImpactFuse
                    });
                    _nextLiveGrenadeRefreshTime = 0f;
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("Grenade.Activate", ex);
                }
            }
        }

        [HarmonyPatch(typeof(ItemGrenade), nameof(ItemGrenade.OnCollisionEnter))]
        [CompatDomain(CompatYieldFlags.LiveGrenadeReflexes)]
        public static class ItemGrenade_OnCollisionEnter_Patch
        {
            public static void Postfix(ItemGrenade __instance)
            {
                try
                {
                    if (_activeLiveGrenades.Count == 0 ||
                        !VisionConfig.EnableMod.Value ||
                        !ModCompat.IsEnabled(VisionConfig.EnableLiveGrenadeReflexes, CompatYieldFlags.LiveGrenadeReflexes) ||
                        ReferenceEquals(__instance, null))
                    {
                        return;
                    }

                    IntPtr ptr = __instance.Pointer;
                    if (ptr == IntPtr.Zero)
                        return;

                    for (int i = 0; i < _activeLiveGrenades.Count; i++)
                    {
                        if (_activeLiveGrenades[i].Ptr != ptr)
                            continue;

                        LiveGrenadeEntry g = _activeLiveGrenades[i];
                        float now = AiCore.FastTime;
                        bool newlyImpacted = !g.HasImpacted;

                        if (g.IsHeldInHand)
                        {
                            g.IsHeldInHand = false;
                            g.ReleasedTime = now;
                            if (AiCore.IsUnityAlive(g.Activator) && AiCore.IsUnityAlive(g.Activator.transform))
                                g.ThrowOrigin = AiCore.FastGetPosition(g.Activator.transform);
                        }

                        g.HasImpacted = true;

                        Transform gTr = __instance.transform;
                        if (AiCore.IsUnityAlive(gTr))
                            g.Pos = AiCore.FastGetPosition(gTr);

                        Rigidbody rb = __instance.RB;
                        Vector3 vel = AiCore.IsUnityAlive(rb) ? rb.velocity : Vector3.zero;
                        g.Vel = vel;
                        g.SpeedSq = AiCore.VecSqrMag(in vel);

                        _activeLiveGrenades[i] = g;
                        if (newlyImpacted)
                            _nextLiveGrenadeRefreshTime = 0f;
                        return;
                    }
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("Grenade.OnCollisionEnter", ex);
                }
            }
        }

        [HarmonyPatch(typeof(ItemGrenade), nameof(ItemGrenade.Kick))]
        [CompatDomain(CompatYieldFlags.LiveGrenadeReflexes)]
        public static class ItemGrenade_Kick_Patch
        {
            public static void Postfix(ItemGrenade __instance, GameObject __0)
            {
                try
                {
                    if (_activeLiveGrenades.Count == 0 ||
                        !VisionConfig.EnableMod.Value ||
                        !ModCompat.IsEnabled(VisionConfig.EnableLiveGrenadeReflexes, CompatYieldFlags.LiveGrenadeReflexes) ||
                        ReferenceEquals(__instance, null))
                    {
                        return;
                    }

                    IntPtr ptr = __instance.Pointer;
                    if (ptr == IntPtr.Zero)
                        return;

                    for (int i = 0; i < _activeLiveGrenades.Count; i++)
                    {
                        if (_activeLiveGrenades[i].Ptr != ptr)
                            continue;

                        LiveGrenadeEntry g = _activeLiveGrenades[i];
                        float now = AiCore.FastTime;
                        g.IsHeldInHand = false;
                        g.HasImpacted = false;
                        g.ReleasedTime = now;
                        g.WasKicked = true;
                        g.AssignedKickerPtr = IntPtr.Zero;
                        g.AssignedKickerUntil = 0f;
                        g.NextKickAllowedTime = now + 1.2f;

                        if (AiCore.IsUnityAlive(__0))
                        {
                            Soldier kickerSol = __0.GetComponent<Soldier>();
                            if (!AiCore.IsUnityAlive(kickerSol))
                            {
                                Transform kickerTr = __0.transform;
                                Transform kickerRoot = AiCore.IsUnityAlive(kickerTr) ? kickerTr.root : null;
                                if (AiCore.IsUnityAlive(kickerRoot))
                                    kickerSol = kickerRoot.GetComponent<Soldier>();
                            }
                            if (AiCore.IsUnityAlive(kickerSol))
                            {
                                g.Activator = kickerSol;
                                g.ThrowerFaction = AiCore.GetCachedFaction(kickerSol);
                                if (AiCore.IsUnityAlive(kickerSol.transform))
                                    g.ThrowOrigin = AiCore.FastGetPosition(kickerSol.transform);
                            }
                        }

                        Transform gTr = __instance.transform;
                        if (AiCore.IsUnityAlive(gTr))
                            g.Pos = AiCore.FastGetPosition(gTr);

                        Rigidbody rb = __instance.RB;
                        if (AiCore.IsUnityAlive(rb))
                        {
                            if (!rb.isKinematic)
                                rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
                            Vector3 vel = rb.velocity;
                            g.Vel = vel;
                            g.SpeedSq = AiCore.VecSqrMag(in vel);
                        }
                        else
                        {
                            g.Vel = Vector3.zero;
                            g.SpeedSq = 0f;
                        }

                        _activeLiveGrenades[i] = g;
                        _nextLiveGrenadeRefreshTime = 0f;
                        return;
                    }
                }
                catch (Exception ex)
                {
                    AiCore.ReportPatchException("Grenade.Kick", ex);
                }
            }
        }

        private static bool IsActiveLiveGrenadePtr(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero)
                return false;
            for (int i = 0; i < _activeLiveGrenades.Count; i++)
            {
                if (_activeLiveGrenades[i].Ptr == ptr)
                    return true;
            }
            return false;
        }

        private static void ClearExpiredGrenadeReflexes(float now)
        {
            AiCore.EnsureWorldSnapshot();
            int solCount = AiCore.WorldSoldierCount;
            var soldiers = AiCore.WorldSoldiers;
            for (int i = 0; i < solCount; i++)
            {
                ref AiCore.SoldierSnapshot s = ref soldiers[i];
                if (s.IsPlayer || ReferenceEquals(s.Ref, null))
                    continue;

                AiCore.SoldierFastHandles h = s.Handles;
                if (h == null && !AiCore.TryGetSoldierHandles(s.Ref.Pointer, out h))
                    continue;

                if (h == null || h.MoveOverride.Kind != AiCore.BotMoveOverrideKind.GrenadeReflex || !AiCore.IsLocallyOwnedBot(h))
                    continue;

                if (_activeLiveGrenades.Count == 0 || !IsActiveLiveGrenadePtr(h.Combat.LastEvadedGrenadePtr))
                {
                    AiCore.ClearBotMoveOverride(h, AiCore.BotMoveOverrideKind.GrenadeReflex);
                    SoldierOrderArbiter.Release(ref h.OrderLease, SoldierOrderPriority.GrenadeEvade);
                    h.Combat.GrenadeBraceProne = false;
                    h.Combat.GrenadeEscapeDirectLine = false;
                    h.Combat.GrenadeEscapeDestShielded = false;
                    h.Combat.GrenadeBracingAtEscape = false;
                    h.Stance.PostGrenadeCoverReselectUntil = Mathf.Max(h.Stance.PostGrenadeCoverReselectUntil, now + 3.0f);
                }
            }
        }

        internal static void RefreshActiveLiveGrenadesIfDue()
        {
            if (_activeLiveGrenades.Count == 0)
                return;

            float now = AiCore.FastTime;
            if (now < _nextLiveGrenadeRefreshTime)
                return;

            _nextLiveGrenadeRefreshTime = now + 0.08f;
            bool anyRemoved = false;

            for (int i = _activeLiveGrenades.Count - 1; i >= 0; i--)
            {
                LiveGrenadeEntry g = _activeLiveGrenades[i];
                if (!AiCore.IsUnityAlive(g.Ref) ||
                    now > g.ExpectedExplodeTime + 1.5f ||
                    (g.IsImpactFuse && g.Ref.exploded))
                {
                    _activeLiveGrenades.RemoveAt(i);
                    anyRemoved = true;
                    continue;
                }
                GameObject gGo = g.Ref.gameObject;
                if (!AiCore.IsUnityAlive(gGo) || !gGo.activeInHierarchy)
                {
                    _activeLiveGrenades.RemoveAt(i);
                    anyRemoved = true;
                    continue;
                }

                Transform gTr = g.Ref.transform;
                if (AiCore.IsUnityAlive(gTr))
                    g.Pos = AiCore.FastGetPosition(gTr);

                Rigidbody rb = g.Ref.RB;
                if (g.IsHeldInHand)
                {
                    bool stillHeld = (AiCore.IsUnityAlive(gTr) && gTr.parent != null) || !g.Ref.IsPhysicEnabled();
                    if (!stillHeld)
                    {
                        g.IsHeldInHand = false;
                        g.ReleasedTime = now;
                        if (AiCore.IsUnityAlive(g.Activator) && AiCore.IsUnityAlive(g.Activator.transform))
                            g.ThrowOrigin = AiCore.FastGetPosition(g.Activator.transform);
                        if (AiCore.IsUnityAlive(rb) && !rb.isKinematic)
                            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
                    }
                }

                Vector3 vel = AiCore.IsUnityAlive(rb) ? rb.velocity : Vector3.zero;
                g.Vel = vel;
                g.SpeedSq = AiCore.VecSqrMag(in vel);

                if (Logic.GrenadeAvoidancePolicy.ShouldInferGrenadeImpactFallback(
                        g.IsHeldInHand,
                        g.HasImpacted,
                        now - g.ReleasedTime,
                        g.SpeedSq))
                {
                    g.HasImpacted = true;
                }

                if (g.AssignedKickerPtr != IntPtr.Zero &&
                    (now > g.AssignedKickerUntil ||
                     !AiCore.TryGetSoldierHandles(g.AssignedKickerPtr, out AiCore.SoldierFastHandles kh) ||
                     !AiCore.IsUnityAlive(kh.Ref) ||
                     !AiCore.IsAliveFast(kh.Ref)))
                {
                    g.AssignedKickerPtr = IntPtr.Zero;
                    g.AssignedKickerUntil = 0f;
                }

                _activeLiveGrenades[i] = g;
            }

            if (anyRemoved)
                ClearExpiredGrenadeReflexes(now);

            WakeThreatenedBotsForLiveGrenades(now);
        }

        private static void WakeThreatenedBotsForLiveGrenades(float now)
        {
            if (_activeLiveGrenades.Count == 0 ||
                !VisionConfig.EnableMod.Value ||
                !ModCompat.IsEnabled(VisionConfig.EnableLiveGrenadeReflexes, CompatYieldFlags.LiveGrenadeReflexes))
            {
                return;
            }

            AiCore.EnsureWorldSnapshot();
            int solCount = AiCore.WorldSoldierCount;
            if (solCount <= 0)
                return;

            var soldiers = AiCore.WorldSoldiers;
            bool checkBridge = VisionConfig.EnableBridgeCrossingDiscipline.Value;

            for (int gIdx = 0; gIdx < _activeLiveGrenades.Count; gIdx++)
            {
                LiveGrenadeEntry g = _activeLiveGrenades[gIdx];
                if (ReferenceEquals(g.Ref, null) || g.Ref == null || now > g.ExpectedExplodeTime)
                    continue;
                float fuseRem = Mathf.Max(0f, g.ExpectedExplodeTime - now);
                if (Logic.GrenadeAvoidancePolicy.ShouldIgnoreHeldGrenade(
                        g.IsHeldInHand,
                        IsThrowerAliveAndActive(g.Activator),
                        fuseRem))
                {
                    continue;
                }
                if (!g.HasImpacted && g.SpeedSq > 36.0f && (now - g.ReleasedTime) < 0.25f)
                    continue;

                float maxThreat = Mathf.Max(
                    11.0f,
                    g.BlastRadius * Logic.GrenadeAvoidancePolicy.FragmentsRadiusMult + 3.0f);
                float maxThreatSq = maxThreat * maxThreat;

                for (int sIdx = 0; sIdx < solCount; sIdx++)
                {
                    ref AiCore.SoldierSnapshot s = ref soldiers[sIdx];
                    if (s.IsPlayer || s.IsOnVehicle || s.HasSurrendered || s.IsInjured || ReferenceEquals(s.Ref, null))
                        continue;

                    if (Mathf.Abs(g.Pos.y - s.Pos.y) > 2.8f)
                        continue;

                    float dx = g.Pos.x - s.Pos.x;
                    float dz = g.Pos.z - s.Pos.z;
                    if (dx * dx + dz * dz > maxThreatSq)
                        continue;

                    AiCore.SoldierFastHandles h = s.Handles ?? AiCore.GetOrCreateSoldierHandles(s.Ref);
                    if (h == null ||
                        !AiCore.IsLocallyOwnedBot(h) ||
                        !AiCore.IsUnityAlive(h.Ai))
                    {
                        continue;
                    }

                    bool onBridge = checkBridge && AiCore.IsOnBridgeOrNarrowCrossing(s.Pos);
                    TryHandleLiveGrenadeReflex(h.Ai, h.Ref, h, GetPersonality(h.Ref), GetVeterancy01(h.Ref), onBridge, now);
                }
            }
        }

        private static Vector3 RotateHorizontalDirection(Vector3 dir, float cosAngle, float sinAngle)
        {
            return new Vector3(dir.x * cosAngle - dir.z * sinAngle, 0f, dir.x * sinAngle + dir.z * cosAngle);
        }

        private static bool IsKickCorridorClearOfFriendlies(Vector3 grenPos, Vector3 dir, string kickerFaction)
        {
            int solCount = AiCore.WorldSoldierCount;
            var soldiers = AiCore.WorldSoldiers;
            const float corridorRadiusSq = 4.2f * 4.2f;

            for (int i = 0; i < solCount; i++)
            {
                ref AiCore.SoldierSnapshot solSnap = ref soldiers[i];
                if (solSnap.Ref == null || string.IsNullOrEmpty(solSnap.Faction))
                    continue;

                if (!AiCore.AreSameSideFactions(kickerFaction, solSnap.Faction))
                    continue;

                float dx = solSnap.Pos.x - grenPos.x;
                float dz = solSnap.Pos.z - grenPos.z;
                float proj = dx * dir.x + dz * dir.z;
                if (proj >= 2.5f && proj <= 14.0f)
                {
                    float perpSq = (dx * dx + dz * dz) - proj * proj;
                    if (perpSq <= corridorRadiusSq)
                        return false;
                }
            }

            return true;
        }

        private static bool TryFindSafeGrenadeKickDirection(
            Vector3 grenPos,
            Vector3 kickerPos,
            Vector3 throwOrigin,
            string kickerFaction,
            Transform ignoreRoot,
            out Vector3 bestKickDir)
        {
            bestKickDir = Vector3.zero;
            AiCore.EnsureWorldSnapshot();

            Vector3 awayDir = AiCore.HorizontalDirectionOrFallback(kickerPos, grenPos, Vector3.forward);
            Vector3 toThrower = throwOrigin - grenPos;
            toThrower.y = 0f;
            bool hasThrowerDir = toThrower.sqrMagnitude > 2.5f * 2.5f;
            Vector3 throwerDir = hasThrowerDir ? toThrower.normalized : Vector3.zero;

            const float cos60 = 0.5f;
            const float sin60 = 0.8660254f;

            Vector3 rayOrigin = grenPos + Vector3.up * 0.35f;
            for (int i = 0; i < 4; i++)
            {
                Vector3 cand;
                if (i == 0)
                {
                    if (!hasThrowerDir)
                        continue;
                    cand = throwerDir;
                }
                else if (i == 1)
                {
                    cand = awayDir;
                }
                else if (i == 2)
                {
                    cand = RotateHorizontalDirection(awayDir, cos60, sin60);
                }
                else
                {
                    cand = RotateHorizontalDirection(awayDir, cos60, -sin60);
                }

                if (AiCore.RaycastEnvironment(rayOrigin, cand, 5.2f, ignoreRoot, out _))
                    continue;

                if (!IsKickCorridorClearOfFriendlies(grenPos, cand, kickerFaction))
                    continue;

                bestKickDir = cand;
                return true;
            }

            return false;
        }

        private static bool IsEligibleToKickGrenade(
            ref LiveGrenadeEntry g,
            SoldierAI ai,
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            SoldierPersonality personality,
            float vet01,
            string myFaction,
            Vector3 myPos,
            float dist,
            float fuseRemaining,
            float now,
            out Vector3 kickDir)
        {
            kickDir = Vector3.zero;
            bool alreadyClaimedByMe = g.AssignedKickerPtr == h.Ptr;
            if (!g.IsKickable ||
                g.IsHeldInHand ||
                g.WasKicked ||
                now < g.NextKickAllowedTime ||
                g.SpeedSq > 22.0f ||
                (g.AssignedKickerPtr != IntPtr.Zero && !alreadyClaimedByMe) ||
                (!string.IsNullOrEmpty(g.ThrowerFaction) && AiCore.AreSameSideFactions(myFaction, g.ThrowerFaction)) ||
                !AiCore.CanBotMoveAutonomously(soldier) ||
                soldier.IsCarryingBody() ||
                soldier.isInBodyAnimation ||
                soldier.isInHandsAnimation)
            {
                return false;
            }

            // Close-feet kick-back only: bots never charge several meters toward a live grenade.
            bool reachable = dist <= 2.0f && fuseRemaining >= 1.10f;
            if (!reachable)
                return false;

            if (!alreadyClaimedByMe)
            {
                int threshold;
                if (soldier.isBleeding ||
                    personality == SoldierPersonality.Rifleman_Cautious ||
                    personality == SoldierPersonality.Medic_Triage ||
                    personality == SoldierPersonality.TankCrew_Support ||
                    personality == SoldierPersonality.LightCrew_Escort ||
                    personality == SoldierPersonality.Pilot_Disciplined)
                {
                    if (dist > 1.85f)
                        return false;
                    threshold = 18;
                }
                else if (personality == SoldierPersonality.Assaulter_Shock ||
                         personality == SoldierPersonality.Assaulter_Breacher ||
                         personality == SoldierPersonality.Leader_Spearhead ||
                         personality == SoldierPersonality.AT_Demolitionist ||
                         vet01 >= 0.50f)
                {
                    threshold = dist <= 2.40f ? 78 : 55;
                }
                else
                {
                    threshold = dist <= 2.40f ? 48 : 28;
                }

                int salt = (int)(((long)g.Ptr >> 4) & 0x7FFFFFFF) ^ 733;
                int roll = AiCore.GetDeterministicHash(h.Ptr, salt) % 100;
                if (roll >= threshold)
                    return false;
            }

            return TryFindSafeGrenadeKickDirection(g.Pos, myPos, g.ThrowOrigin, myFaction, h.Tr.root, out kickDir);
        }

        private static bool IsEscapeSpotShieldedFromBlast(Vector3 candPos, Vector3 grenProbePos, Transform ignoreRoot)
        {
            Vector3 toGrenHoriz = new Vector3(grenProbePos.x - candPos.x, 0f, grenProbePos.z - candPos.z);
            float horizSq = toGrenHoriz.sqrMagnitude;
            if (horizSq < 0.25f)
                return false;

            float invLen = 1f / Mathf.Sqrt(horizSq);
            Vector3 perp = new Vector3(-toGrenHoriz.z * invLen, 0f, toGrenHoriz.x * invLen);
            Vector3 low = candPos + Vector3.up * 0.35f;
            Vector3 high = candPos + Vector3.up * 1.15f;
            Vector3 midCenter = candPos + Vector3.up * 0.85f;
            Vector3 midLeft = midCenter - perp * 0.32f;
            Vector3 midRight = midCenter + perp * 0.32f;

            return AiCore.LinecastEnvironment(low, grenProbePos, ignoreRoot, out _, ignoreVehicles: true) &&
                   AiCore.LinecastEnvironment(high, grenProbePos, ignoreRoot, out _, ignoreVehicles: true) &&
                   AiCore.LinecastEnvironment(midLeft, grenProbePos, ignoreRoot, out _, ignoreVehicles: true) &&
                   AiCore.LinecastEnvironment(midRight, grenProbePos, ignoreRoot, out _, ignoreVehicles: true);
        }

        private static bool TryFindGrenadeEscapePosition(
            Vector3 myPos,
            Vector3 grenPos,
            Vector3 awayDir,
            float escapeDist,
            float baseBlastRadius,
            float fuseRemainingSec,
            bool isPhosphorus,
            bool isOnBridge,
            Transform ignoreRoot,
            out Vector3 bestEscPos,
            out Vector3 bestEscDir,
            out bool bestDirectLine,
            out bool bestShielded)
        {
            Vector3 bestEscPosLocal = Vector3.zero;
            Vector3 bestEscDirLocal = awayDir;
            bool bestDirectLineLocal = false;
            bool bestShieldedLocal = false;
            bool bestReachableSafeLocal = false;
            float bestScore = -999f;
            bool found = false;

            const float cos30 = 0.8660254f;
            const float sin30 = 0.50f;
            const float cos60 = 0.50f;
            const float sin60 = 0.8660254f;
            const float cos95 = -0.08715574f;
            const float sin95 = 0.9961947f;
            const float cos120 = -0.50f;
            const float sin120 = 0.8660254f;

            float effectiveBlastR = Mathf.Max(Logic.GrenadeAvoidancePolicy.MinTrackedBlastRadiusMeters, baseBlastRadius) * Logic.GrenadeAvoidancePolicy.FragmentsRadiusMult;
            float reachableSprint = Logic.GrenadeAvoidancePolicy.EstimateHumanSprintReachMeters(fuseRemainingSec);
            bool hasWater = AiCore.TryGetActiveWaterLevel(out float waterY);
            Vector3 waist = myPos + Vector3.up * 0.55f;
            Vector3 chest = myPos + Vector3.up * 0.78f;
            Vector3 grenProbePos = grenPos + Vector3.up * 0.35f;
            Vector3 offset = new Vector3(myPos.x - grenPos.x, 0f, myPos.z - grenPos.z);

            void EvaluateCandidate(Vector3 candGround, Vector3 escDir, int dirIndex, bool directLine, bool isTwoLegCorner, float scoreBias)
            {
                if (AiCore.TryGetNearbyKnownMine(candGround, 4.0f, false, out _))
                    return;

                float candDistFromGren = Vector3.Distance(candGround, grenPos);
                float botStepDist = Vector3.Distance(myPos, candGround);
                bool shielded = candDistFromGren < effectiveBlastR &&
                                IsEscapeSpotShieldedFromBlast(candGround, grenProbePos, ignoreRoot);
                float score = Logic.GrenadeAvoidancePolicy.ScoreGrenadeEscapeCandidateV2(
                    directLine,
                    shielded,
                    candDistFromGren,
                    baseBlastRadius,
                    effectiveBlastR,
                    dirIndex,
                    isTwoLegCorner,
                    botStepDist,
                    reachableSprint) + scoreBias;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestEscPosLocal = candGround;
                    bestEscDirLocal = escDir;
                    bestDirectLineLocal = directLine;
                    bestShieldedLocal = shielded;
                    bestReachableSafeLocal = ((candDistFromGren >= effectiveBlastR) ||
                                              (shielded && candDistFromGren >= Mathf.Max(2.4f, baseBlastRadius * 0.45f))) &&
                                             botStepDist <= reachableSprint + 0.75f;
                    found = true;
                }
            }

            // 1. Primary 7-direction full-distance search with law-of-cosines angle compensation
            for (int a = 0; a < 7; a++)
            {
                Vector3 escDir = a == 0
                    ? awayDir
                    : (a == 1
                        ? RotateHorizontalDirection(awayDir, cos30, sin30)
                        : (a == 2
                            ? RotateHorizontalDirection(awayDir, cos30, -sin30)
                            : (a == 3
                                ? RotateHorizontalDirection(awayDir, cos60, sin60)
                                : (a == 4
                                    ? RotateHorizontalDirection(awayDir, cos60, -sin60)
                                    : (a == 5
                                        ? RotateHorizontalDirection(awayDir, cos95, sin95)
                                        : RotateHorizontalDirection(awayDir, cos95, -sin95))))));

                if (AiCore.IsMovementBlockedByObstacle(waist, escDir, 1.8f))
                    continue;

                float stepDist = Logic.GrenadeAvoidancePolicy.ComputeDirectionalEscapeStepDistance(
                    offset.x, offset.z, escDir.x, escDir.z, baseBlastRadius, isPhosphorus);
                Vector3 rawCand = myPos + escDir * stepDist;
                Vector3 snappedEsc;
                if (isOnBridge)
                {
                    if (!AiCore.IsSafeBridgeDeckStep(myPos, rawCand, out snappedEsc))
                        continue;
                }
                else if (!AiCore.TrySnapWalkableGroundProbe(myPos, rawCand, 4.5f, 9.5f, 0.58f, 2.2f, hasWater, waterY, out snappedEsc))
                {
                    continue;
                }

                Vector3 candChest = snappedEsc + Vector3.up * 0.78f;
                Vector3 seg = candChest - chest;
                float segLen = seg.magnitude;
                if (segLen <= 0.35f)
                {
                    EvaluateCandidate(snappedEsc, escDir, a, directLine: true, isTwoLegCorner: false, scoreBias: 0f);
                    continue;
                }

                if (!AiCore.RaycastEnvironment(chest, seg / segLen, segLen - 0.20f, ignoreRoot, out RaycastHit segHit))
                {
                    EvaluateCandidate(snappedEsc, escDir, a, directLine: true, isTwoLegCorner: false, scoreBias: 0f);
                    continue;
                }

                if (segHit.distance >= 4.5f)
                {
                    Vector3 horizDelta = new Vector3(snappedEsc.x - myPos.x, 0f, snappedEsc.z - myPos.z);
                    float hLen = horizDelta.magnitude;
                    Vector3 horizDir = hLen > 0.1f ? horizDelta / hLen : escDir;
                    Vector3 rawBack = myPos + horizDir * (segHit.distance - 1.0f);
                    Vector3 snappedBack;
                    bool snappedBackOk = isOnBridge
                        ? AiCore.IsSafeBridgeDeckStep(myPos, rawBack, out snappedBack)
                        : AiCore.TrySnapWalkableGroundProbe(myPos, rawBack, 4.5f, 9.5f, 0.58f, 2.2f, hasWater, waterY, out snappedBack);
                    if (snappedBackOk)
                    {
                        Vector3 backSeg = (snappedBack + Vector3.up * 0.78f) - chest;
                        float backLen = backSeg.magnitude;
                        if (backLen <= 0.35f || !AiCore.RaycastEnvironment(chest, backSeg / backLen, backLen - 0.18f, ignoreRoot, out _))
                        {
                            EvaluateCandidate(snappedBack, escDir, a, directLine: true, isTwoLegCorner: false, scoreBias: 0f);
                        }
                    }
                }

                if (!isOnBridge)
                {
                    EvaluateCandidate(snappedEsc, escDir, a, directLine: false, isTwoLegCorner: false, scoreBias: 0f);
                }
            }

            // 2. Medium/short lateral sandbag/trench-hugging fallback only when no primary path resolved
            if (!isOnBridge && !found)
            {
                float fallbackDist = Mathf.Clamp(escapeDist * 0.65f, 4.5f, 7.5f);

                for (int a = 0; a < 7; a++)
                {
                    Vector3 escDir = a == 0
                        ? awayDir
                        : (a == 1
                            ? RotateHorizontalDirection(awayDir, cos60, sin60)
                            : (a == 2
                                ? RotateHorizontalDirection(awayDir, cos60, -sin60)
                                : (a == 3
                                    ? RotateHorizontalDirection(awayDir, cos95, sin95)
                                    : (a == 4
                                        ? RotateHorizontalDirection(awayDir, cos95, -sin95)
                                        : (a == 5
                                            ? RotateHorizontalDirection(awayDir, cos120, sin120)
                                            : RotateHorizontalDirection(awayDir, cos120, -sin120))))));

                    if (AiCore.IsMovementBlockedByObstacle(waist, escDir, 1.45f))
                        continue;

                    Vector3 rawCand = myPos + escDir * fallbackDist;
                    if (!AiCore.TrySnapWalkableGroundProbe(myPos, rawCand, 3.5f, 7.5f, 0.55f, 2.0f, hasWater, waterY, out Vector3 snappedShort))
                        continue;

                    Vector3 candChest = snappedShort + Vector3.up * 0.78f;
                    Vector3 seg = candChest - chest;
                    float segLen = seg.magnitude;
                    if (segLen > 0.35f && AiCore.RaycastEnvironment(chest, seg / segLen, segLen - 0.18f, ignoreRoot, out _))
                        continue;

                    EvaluateCandidate(snappedShort, escDir, a, directLine: true, isTwoLegCorner: false, scoreBias: -6.0f);
                }
            }

            // 3. 2-leg L-bend corner / doorway detour when straight lines remain unreachable or exposed inside blast envelope
            if (!isOnBridge && (!found || !bestReachableSafeLocal))
            {
                Vector3 right = new Vector3(-awayDir.z, 0f, awayDir.x);
                float leg2Dist = Mathf.Clamp(Mathf.Min(escapeDist * 0.70f, Mathf.Max(3.5f, reachableSprint - 3.0f)), 3.5f, 8.0f);
                for (int side = 0; side < 2; side++)
                {
                    Vector3 latDir = side == 0 ? right : -right;
                    Vector3 leg1Raw = myPos + latDir * 3.0f;
                    if (!AiCore.TrySnapWalkableGroundProbe(myPos, leg1Raw, 4.0f, 6.0f, 0.58f, 2.0f, hasWater, waterY, out Vector3 midSnapped))
                        continue;

                    Vector3 midChest = midSnapped + Vector3.up * 0.78f;
                    Vector3 seg1 = midChest - chest;
                    float len1 = seg1.magnitude;
                    if (len1 > 0.35f && AiCore.RaycastEnvironment(chest, seg1 / len1, len1 - 0.20f, ignoreRoot, out _))
                        continue;

                    for (int bend = 0; bend < 2; bend++)
                    {
                        Vector3 leg2Dir = bend == 0 ? awayDir : Vector3.Normalize(awayDir + latDir * 0.5f);
                        Vector3 leg2Raw = midSnapped + leg2Dir * leg2Dist;
                        if (!AiCore.TrySnapWalkableGroundProbe(midSnapped, leg2Raw, 4.0f, 8.5f, 0.58f, 2.2f, hasWater, waterY, out Vector3 leg2Snapped))
                            continue;

                        Vector3 leg2Chest = leg2Snapped + Vector3.up * 0.78f;
                        Vector3 seg2 = leg2Chest - midChest;
                        float len2 = seg2.magnitude;
                        if (len2 > 0.35f && AiCore.RaycastEnvironment(midChest, seg2 / len2, len2 - 0.20f, ignoreRoot, out _))
                            continue;

                        EvaluateCandidate(leg2Snapped, latDir, side, directLine: false, isTwoLegCorner: true, scoreBias: 0f);
                    }
                }
            }

            bestEscPos = bestEscPosLocal;
            bestEscDir = bestEscDirLocal;
            bestDirectLine = bestDirectLineLocal;
            bestShielded = bestShieldedLocal;
            return found;
        }

        private static void SendGrenadeKickPhotonEvent(Vector3 grenPos, Vector3 kickVel, Soldier kicker)
        {
            try
            {
                SyncSoldier syn = kicker != null ? kicker.soldierSyncher : null;
                int kickerViewId = syn != null ? syn.ViewID : 0;

                var payload = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray(new string[]
                {
                    grenPos.x.ToString("R", CultureInfo.InvariantCulture),
                    grenPos.y.ToString("R", CultureInfo.InvariantCulture),
                    grenPos.z.ToString("R", CultureInfo.InvariantCulture),
                    kickVel.x.ToString("R", CultureInfo.InvariantCulture),
                    kickVel.y.ToString("R", CultureInfo.InvariantCulture),
                    kickVel.z.ToString("R", CultureInfo.InvariantCulture),
                    kickerViewId.ToString(CultureInfo.InvariantCulture)
                });

                var opts = new Photon.Realtime.RaiseEventOptions
                {
                    Receivers = Photon.Realtime.ReceiverGroup.Others
                };

                Photon.Pun.PhotonNetwork.RaiseEvent(
                    GrenadeKickPhotonEventCode,
                    payload.Cast<Il2CppSystem.Object>(),
                    opts,
                    ExitGames.Client.Photon.SendOptions.SendReliable);
            }
            catch { }
        }

        internal static void HandleRemoteGrenadeKickPhotonEvent(ExitGames.Client.Photon.EventData ev)
        {
            try
            {
                if (ev == null || _activeLiveGrenades.Count == 0 || ev.CustomData == null)
                    return;

                var arr = ev.CustomData.TryCast<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray>();
                if (arr == null || arr.Length < 7)
                    return;

                if (!float.TryParse(arr[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float px) ||
                    !float.TryParse(arr[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float py) ||
                    !float.TryParse(arr[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float pz) ||
                    !float.TryParse(arr[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float vx) ||
                    !float.TryParse(arr[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float vy) ||
                    !float.TryParse(arr[5], NumberStyles.Float, CultureInfo.InvariantCulture, out float vz))
                {
                    return;
                }

                int.TryParse(arr[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out int kickerViewId);
                Vector3 eventPos = new Vector3(px, py, pz);
                Vector3 kickVel = new Vector3(vx, vy, vz);

                int bestIdx = -1;
                float bestDistSq = 4.5f * 4.5f;
                for (int i = 0; i < _activeLiveGrenades.Count; i++)
                {
                    LiveGrenadeEntry entry = _activeLiveGrenades[i];
                    if (ReferenceEquals(entry.Ref, null) || entry.Ref == null)
                        continue;

                    Vector3 livePos = entry.Ref.transform != null ? entry.Ref.transform.position : entry.Pos;
                    float dSq = (livePos - eventPos).sqrMagnitude;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestIdx = i;
                    }
                }

                if (bestIdx < 0)
                    return;

                LiveGrenadeEntry target = _activeLiveGrenades[bestIdx];
                Rigidbody rb = target.Ref.RB;
                if (rb != null)
                {
                    if (!rb.isKinematic)
                        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
                    rb.velocity = kickVel;
                }

                if (kickerViewId > 0)
                {
                    AiCore.EnsureWorldSnapshot();
                    int solCount = AiCore.WorldSoldierCount;
                    var soldiers = AiCore.WorldSoldiers;
                    for (int i = 0; i < solCount; i++)
                    {
                        Soldier s = soldiers[i].Ref;
                        if (s == null)
                            continue;
                        SyncSoldier syn = s.soldierSyncher;
                        if (syn != null && syn.ViewID == kickerViewId)
                        {
                            target.Ref.activator = s;
                            target.Activator = s;
                            target.ThrowerFaction = soldiers[i].Faction;
                            target.ThrowOrigin = soldiers[i].Pos;
                            break;
                        }
                    }
                }

                float now = AiCore.FastTime;
                target.IsHeldInHand = false;
                target.HasImpacted = false;
                target.ReleasedTime = now;
                target.Vel = kickVel;
                target.SpeedSq = AiCore.VecSqrMag(in kickVel);
                target.WasKicked = true;
                target.AssignedKickerPtr = IntPtr.Zero;
                target.NextKickAllowedTime = now + 1.2f;
                _activeLiveGrenades[bestIdx] = target;
            }
            catch (Exception ex)
            {
                AiCore.ReportPatchException("Grenade.RemoteKick", ex);
            }
        }

        internal static bool HasActiveLiveGrenadesFast()
            => _activeLiveGrenades.Count > 0;

        internal static void ClearCombatTargetingForGrenadeEscape(SoldierAI ai, Soldier soldier, AiCore.SoldierFastHandles h)
        {
            if (ai != null)
            {
                ai.visibleTarget = null;
                ai.allowFireAtEnemy = false;
                ai.targetInWeaponRange = false;
                ai.aimingEnemy = false;
                ai.moveLookingTarget = false;
                ai.shotFiresEnd = 0f;
            }
            if (soldier != null)
            {
                soldier.CurrentVisibleTarget = null;
                soldier.SetGunTriggerPressed(false);
            }
            if (h != null)
                h.Combat.RotateFireFrame.Frame = -1;
        }

        private static void TryStartValidatedGrenadeMicroStep(SoldierAI ai, Vector3 myPos, Vector3 targetEsc)
        {
            float dx = targetEsc.x - myPos.x;
            float dz = targetEsc.z - myPos.z;
            float horizSq = dx * dx + dz * dz;
            if (horizSq <= 0.04f)
                return;

            Vector3 stepCand;
            if (horizSq <= 2.4f * 2.4f)
            {
                stepCand = targetEsc;
            }
            else
            {
                float invLen = 1f / Mathf.Sqrt(horizSq);
                stepCand = new Vector3(myPos.x + dx * invLen * 2.4f, myPos.y, myPos.z + dz * invLen * 2.4f);
            }

            if (AiCore.TryValidateAndSnapDirectMicroStep(
                    myPos,
                    stepCand,
                    out Vector3 microEsc,
                    out _,
                    maxFlatDist: 2.6f,
                    maxStepDeltaY: 0.75f,
                    maxStepDownDeltaY: 1.25f))
            {
                ai.MoveDirectlyToward(microEsc, 0.35f);
            }
        }

        internal static bool TryHandleLiveGrenadeReflex(
            SoldierAI ai,
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            SoldierPersonality personality,
            float vet01,
            bool isOnBridge,
            float now)
        {
            if (!ModCompat.IsEnabled(VisionConfig.EnableLiveGrenadeReflexes, CompatYieldFlags.LiveGrenadeReflexes) ||
                !VisionConfig.EnableMod.Value ||
                ai == null ||
                h == null ||
                h.Tr == null ||
                soldier == null ||
                !soldier.IsAlive)
            {
                return false;
            }

            if (_activeLiveGrenades.Count == 0)
            {
                AiCore.ClearBotMoveOverride(h, AiCore.BotMoveOverrideKind.GrenadeReflex);
                if (h.Stance.PostGrenadeCoverReselectUntil > 0f)
                {
                    if (now < h.Stance.PostGrenadeCoverReselectUntil)
                    {
                        if (!ai.IsMoving() && !soldier.IsOnCover() && !soldier.IsOnVehicle() && AiCore.CanBotMoveAutonomously(soldier))
                        {
                            h.Stance.PostGrenadeCoverReselectUntil = 0f;
                            TrySeekNearbyCover(ai, soldier);
                        }
                    }
                    else
                    {
                        h.Stance.PostGrenadeCoverReselectUntil = 0f;
                    }
                }
                return false;
            }

            Vector3 myPos = h.Tr.position;
            Vector3 myFwd = h.Tr.forward;
            Transform myRoot = h.RootTr != null ? h.RootTr : h.Tr.root;
            string myFaction = AiCore.GetCachedFaction(h, now);
            var soldiers = AiCore.WorldSoldiers;
            int solCount = AiCore.WorldSoldierCount;

            int bestIdx = -1;
            float bestDistSq = float.MaxValue;
            float bestFuseRem = 0f;
            float bestReactDelay = 0.25f;
            bool bestHasBlastLos = true;

            for (int i = 0; i < _activeLiveGrenades.Count; i++)
            {
                LiveGrenadeEntry entry = _activeLiveGrenades[i];
                if (ReferenceEquals(entry.Ref, null) || entry.Ref == null || now > entry.ExpectedExplodeTime + 0.5f)
                    continue;

                if (entry.Ptr == h.Combat.LastEvadedGrenadePtr && now < h.Combat.GrenadeReflexCooldownUntil)
                    continue;

                float dy = entry.Pos.y - myPos.y;
                if (Mathf.Abs(dy) > 3.5f)
                    continue;

                float fuseRem = Mathf.Max(0f, entry.ExpectedExplodeTime - now);
                if (Logic.GrenadeAvoidancePolicy.ShouldIgnoreHeldGrenade(
                        entry.IsHeldInHand,
                        IsThrowerAliveAndActive(entry.Activator),
                        fuseRem))
                {
                    continue;
                }
                if (dy > 2.4f && fuseRem > 1.2f)
                    continue;

                float dx = entry.Pos.x - myPos.x;
                float dz = entry.Pos.z - myPos.z;
                float dSq = dx * dx + dz * dz;
                float maxThreat = Mathf.Max(
                    6.5f,
                    entry.BlastRadius * Logic.GrenadeAvoidancePolicy.FragmentsRadiusMult + 2.0f);
                if (dSq > maxThreat * maxThreat)
                    continue;

                float distNow = Mathf.Sqrt(dSq);
                float reactDelay = Logic.GrenadeAvoidancePolicy.EvaluateGrenadeReflexReactionDelay(vet01, distNow);
                float sinceReleased = Mathf.Max(0f, now - entry.ReleasedTime);
                if (sinceReleased < reactDelay)
                    continue;

                bool alreadyEvadingThisGrenade = h.Combat.LastEvadedGrenadePtr == entry.Ptr;
                bool isSameSideThrower = !string.IsNullOrEmpty(entry.ThrowerFaction) &&
                                         AiCore.AreSameSideFactions(myFaction, entry.ThrowerFaction);
                bool movingTowardBot = (entry.Vel.x * -dx + entry.Vel.z * -dz) > 0.25f;
                if (Logic.GrenadeAvoidancePolicy.ShouldIgnoreFriendlyGrenade(
                        isSameSideThrower,
                        alreadyEvadingThisGrenade,
                        distNow,
                        entry.BlastRadius,
                        sinceReleased,
                        entry.SpeedSq,
                        movingTowardBot,
                        hasImpacted: entry.HasImpacted || entry.IsHeldInHand,
                        fuseRemainingSec: fuseRem))
                {
                    continue;
                }

                // Non-omniscient grenade perception gate for new detections: forward FOV+LOS, audible close clink (<=11.5m),
                // or warned ally nearby (<=16m). Skip on already-evading bots so turning away to sprint causes zero amnesia.
                bool inFovWithLos = false;
                Vector3 grenProbePos = entry.Pos + Vector3.up * 0.25f;
                if (!alreadyEvadingThisGrenade)
                {
                    if (distNow <= 0.6f)
                    {
                        inFovWithLos = true;
                    }
                    else
                    {
                        float invD = 1f / distNow;
                        float fwdDot = (dx * myFwd.x + dz * myFwd.z) * invD;
                        if (fwdDot >= 0.15f)
                        {
                            Vector3 eyePos = myPos + Vector3.up * 1.40f;
                            inFovWithLos = !AiCore.LinecastEnvironment(eyePos, grenProbePos, myRoot, out _, ignoreVehicles: true);
                        }
                    }

                    bool landedRecently = entry.HasImpacted || entry.IsHeldInHand;
                    float nearestWarnedAllyDist = -1f;
                    if (!inFovWithLos && !(landedRecently && distNow <= Logic.GrenadeAvoidancePolicy.AudibleClinkRadiusMeters))
                    {
                        float bestWarnSq = Logic.GrenadeAvoidancePolicy.AlliedCalloutRadiusMeters * Logic.GrenadeAvoidancePolicy.AlliedCalloutRadiusMeters;
                        for (int sIdx = 0; sIdx < solCount; sIdx++)
                        {
                            ref AiCore.SoldierSnapshot fs = ref soldiers[sIdx];
                            if (fs.Ptr == h.Ptr || fs.IsInjured || !AiCore.AreSameSideFactions(myFaction, fs.Faction))
                                continue;
                            if (fs.Handles == null || fs.Handles.Combat.LastEvadedGrenadePtr != entry.Ptr)
                                continue;
                            float adSq = AiCore.VecDistSq(in myPos, in fs.Pos);
                            if (adSq <= bestWarnSq)
                            {
                                bestWarnSq = adSq;
                                nearestWarnedAllyDist = Mathf.Sqrt(adSq);
                            }
                        }
                    }

                    if (!Logic.GrenadeAvoidancePolicy.EvaluateGrenadePerceivedAlert(inFovWithLos, distNow, landedRecently, nearestWarnedAllyDist))
                        continue;
                }

                // 3-height solid-cover blast-LOS check so bots behind walls/trenches hold firm safely
                bool hasBlastLos = inFovWithLos ||
                    !AiCore.LinecastEnvironment(myPos + Vector3.up * 0.25f, grenProbePos, myRoot, out _, ignoreVehicles: true) ||
                    !AiCore.LinecastEnvironment(myPos + Vector3.up * 0.85f, grenProbePos, myRoot, out _, ignoreVehicles: true) ||
                    !AiCore.LinecastEnvironment(myPos + Vector3.up * 1.45f, grenProbePos, myRoot, out _, ignoreVehicles: true);

                if (!hasBlastLos && distNow > Mathf.Max(2.2f, entry.BlastRadius * 0.40f))
                    continue;

                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestIdx = i;
                    bestFuseRem = fuseRem;
                    bestReactDelay = reactDelay;
                    bestHasBlastLos = hasBlastLos;
                }
            }

            if (bestIdx < 0)
            {
                AiCore.ClearBotMoveOverride(h, AiCore.BotMoveOverrideKind.GrenadeReflex);
                SoldierOrderArbiter.Release(ref h.OrderLease, SoldierOrderPriority.GrenadeEvade);
                h.Combat.GrenadeBracingAtEscape = false;
                if (h.Stance.PostGrenadeCoverReselectUntil > 0f && now < h.Stance.PostGrenadeCoverReselectUntil)
                {
                    h.Stance.PostGrenadeCoverReselectUntil = 0f;
                    if (!ai.IsMoving() && !soldier.IsOnCover() && !soldier.IsOnVehicle() && AiCore.CanBotMoveAutonomously(soldier))
                        TrySeekNearbyCover(ai, soldier);
                }
                return false;
            }

            LiveGrenadeEntry g = _activeLiveGrenades[bestIdx];
            float dist = Mathf.Sqrt(bestDistSq);

            if (IsEligibleToKickGrenade(ref g, ai, soldier, h, personality, vet01, myFaction, myPos, dist, bestFuseRem, now, out Vector3 kickDir))
            {
                ClearCombatTargetingForGrenadeEscape(ai, soldier, h);
                h.HasQueuedThrow = false;
                h.QueuedThrowItem = null;
                SoldierOrderArbiter.TryAcquire(ref h.OrderLease, SoldierOrderPriority.GrenadeEvade, "grenade_kick", now, 1.8f);

                g.AssignedKickerPtr = h.Ptr;
                g.AssignedKickerUntil = now + 1.6f;
                _activeLiveGrenades[bestIdx] = g;

                TrySayTacticalVoice(soldier, soldier.joinedSquad, VoiceManager.VoiceClip.granade, 0.65f);

                if (dist <= 2.25f)
                {
                    Vector3 kickVel = (kickDir + Vector3.up * 0.42f) * 14.5f;
                    if (g.Ref.activated && g.Ref.gameObject != null)
                        g.Ref.Kick(soldier.gameObject);

                    Rigidbody rb = g.Ref.RB;
                    if (rb != null)
                        rb.velocity = kickVel;

                    g.Ref.activator = soldier;
                    g.Activator = soldier;
                    g.IsHeldInHand = false;
                    g.HasImpacted = false;
                    g.ReleasedTime = now;
                    g.Vel = kickVel;
                    g.SpeedSq = AiCore.VecSqrMag(in kickVel);
                    g.WasKicked = true;
                    g.NextKickAllowedTime = now + 1.2f;
                    g.AssignedKickerPtr = IntPtr.Zero;
                    g.AssignedKickerUntil = 0f;
                    g.ThrowerFaction = myFaction;
                    g.ThrowOrigin = myPos;
                    _activeLiveGrenades[bestIdx] = g;

                    if (AiCore.IsInMultiplayerRoom())
                        SendGrenadeKickPhotonEvent(g.Pos, kickVel, soldier);

                    GrenadesKickedCount++;
                    BotActionTrace.RecordEvent(soldier, BotTraceEventKind.GrenadeKick, "kicked", dist, bestFuseRem);
                    AiCore.ClearBotMoveOverride(h, AiCore.BotMoveOverrideKind.GrenadeReflex);
                    SoldierOrderArbiter.Release(ref h.OrderLease, SoldierOrderPriority.GrenadeEvade);
                    h.Combat.GrenadeBracingAtEscape = false;
                    h.Combat.LastEvadedGrenadePtr = g.Ptr;
                    h.Combat.GrenadeReflexCooldownUntil = now + 0.65f;
                    SetBotPose(ai, soldier, SoldierPose.Crouch, true, priority: SoldierStancePriority.EmergencyReflex);
                    return true;
                }

                SetBotPose(ai, soldier, SoldierPose.Idle, true, priority: SoldierStancePriority.EmergencyReflex);
                AiCore.SetBotMoveOverride(h, AiCore.BotMoveOverrideKind.GrenadeReflex, g.Pos, now + 1.2f);
                AiCore.MoveBotTowardPosition(ai, soldier, g.Pos, 0.1f, 0.9f);
                return true;
            }

            if (g.AssignedKickerPtr == h.Ptr)
            {
                g.AssignedKickerPtr = IntPtr.Zero;
                g.AssignedKickerUntil = 0f;
                _activeLiveGrenades[bestIdx] = g;
            }

            // Cancel any pending offensive grenade throw & cowering Suppress state cleanly!
            ClearCombatTargetingForGrenadeEscape(ai, soldier, h);
            h.HasQueuedThrow = false;
            h.QueuedThrowItem = null;
            SoldierOrderArbiter.TryAcquire(ref h.OrderLease, SoldierOrderPriority.GrenadeEvade, "grenade_evade", now, 2.5f);
            if (soldier.m_Animator != null)
                soldier.m_Animator.SetBool("Suppress", false);
            if (soldier.suppress_time_end > now)
            {
                float prevSuppEnd = soldier.suppress_time_end;
                soldier.suppress_time_end = 0f;
                if (soldier.stopBodyAnim_end > now && soldier.stopBodyAnim_end <= prevSuppEnd + 0.08f)
                    soldier.stopBodyAnim_end = now - 0.01f;
            }

            TrySayTacticalVoice(soldier, soldier.joinedSquad, VoiceManager.VoiceClip.granade, 0.55f);
            h.Stance.LocalCoverProtectedUntil = 0f;
            h.Stance.CoverSettledUntil = 0f;
            h.Stance.CoverArrivedTime = 0f;
            h.Stance.SettledCoverPtr = IntPtr.Zero;
            h.Stance.PostGrenadeCoverReselectUntil = Mathf.Max(g.ExpectedExplodeTime + 4.5f, now + 5.5f);
            if (soldier.HasDestinationAssigned && soldier.targetDestination != null &&
                (soldier.targetDestination.GetCoverPosition() - g.Pos).sqrMagnitude <= (g.BlastRadius + 2.5f) * (g.BlastRadius + 2.5f))
            {
                soldier.CoverPosition(null);
                AiCore.InvalidateTargetDestinationCache(soldier);
            }
            h.Goap.Plan.LockUnitCoverChange = false;

            bool hasActiveGrenOverride = h.MoveOverride.Kind == AiCore.BotMoveOverrideKind.GrenadeReflex && now < h.MoveOverride.ExpireTime;
            bool sameEvadedGrenade = h.Combat.LastEvadedGrenadePtr == g.Ptr;
            bool canMoveNow = AiCore.CanBotMoveAutonomously(soldier);
            if (hasActiveGrenOverride && sameEvadedGrenade)
            {
                float destDistFromGren = Vector3.Distance(h.MoveOverride.Dest, g.Pos);
                float botToDest = Vector3.Distance(myPos, h.MoveOverride.Dest);
                float refreshedExpire = Mathf.Max(h.MoveOverride.ExpireTime, Mathf.Min(g.ExpectedExplodeTime + 0.5f, now + 3.2f));
                float escDx = h.MoveOverride.Dest.x - myPos.x;
                float escDz = h.MoveOverride.Dest.z - myPos.z;
                float escHorizSq = escDx * escDx + escDz * escDz;
                float escAbsDy = Mathf.Abs(h.MoveOverride.Dest.y - myPos.y);
                bool arrivedAtLockedEsc = Logic.GrenadeAvoidancePolicy.ShouldStayBracedAtEscapeDest(
                    escHorizSq,
                    escAbsDy,
                    h.Combat.GrenadeBracingAtEscape);
                h.Combat.GrenadeBracingAtEscape = arrivedAtLockedEsc;
                float effBlastR = Mathf.Max(Logic.GrenadeAvoidancePolicy.MinTrackedBlastRadiusMeters, g.BlastRadius) * Logic.GrenadeAvoidancePolicy.FragmentsRadiusMult;
                bool alreadySafeNow = dist >= effBlastR + 1.0f || (!bestHasBlastLos && dist > Mathf.Max(2.2f, g.BlastRadius * 0.40f));

                if (arrivedAtLockedEsc && alreadySafeNow)
                {
                    h.Combat.GrenadeBraceProne = false;
                    if (ai.IsMoving() || ai.moveDirectlyToward_end > now)
                        ai.Stop(true);
                    AiCore.SetBotMoveOverride(h, AiCore.BotMoveOverrideKind.GrenadeReflex, myPos, refreshedExpire);
                    SetBotPose(ai, soldier, SoldierPose.Crouch, true, priority: SoldierStancePriority.EmergencyReflex);
                    return true;
                }

                bool canContinueFleeing = canMoveNow && bestFuseRem > Logic.GrenadeAvoidancePolicy.LastChanceBraceFuseSeconds;
                if (Logic.GrenadeAvoidancePolicy.ShouldBraceProneAtEscapeDestination(
                        dist, g.BlastRadius, bestFuseRem, bestHasBlastLos, g.IsPhosphorus, isOnBridge, arrivedAtLockedEsc, canContinueFleeing))
                {
                    h.Combat.GrenadeBraceProne = true;
                    h.Combat.GrenadeEscapeDirectLine = false;
                    h.Combat.GrenadeEscapeDestShielded = false;
                    if (ai.IsMoving() || ai.moveDirectlyToward_end > now)
                        ai.Stop(true);
                    AiCore.SetBotMoveOverride(h, AiCore.BotMoveOverrideKind.GrenadeReflex, myPos, refreshedExpire);
                    SetBotPose(ai, soldier, SoldierPose.Prone, true, priority: SoldierStancePriority.EmergencyReflex);
                    return true;
                }

                if ((!arrivedAtLockedEsc || alreadySafeNow) &&
                    Logic.GrenadeAvoidancePolicy.ShouldRetainCommittedEscapeDestination(
                        true,
                        true,
                        destDistFromGren,
                        g.BlastRadius,
                        g.IsPhosphorus,
                        bestFuseRem,
                        botToDest,
                        h.Combat.GrenadeEscapeDestShielded))
                {
                    h.Combat.GrenadeBraceProne = false;
                    Vector3 lockedEsc = h.MoveOverride.Dest;
                    AiCore.SetBotMoveOverride(h, AiCore.BotMoveOverrideKind.GrenadeReflex, lockedEsc, refreshedExpire);
                    if (canMoveNow && !arrivedAtLockedEsc)
                    {
                        SetBotPose(ai, soldier, SoldierPose.Idle, true, priority: SoldierStancePriority.EmergencyReflex);
                        bool needPathRefresh = (ai.MoveDestination - lockedEsc).sqrMagnitude > 1.2f * 1.2f ||
                                               (!ai.HasPath && !ai.HasPathRequest && ai.moveDirectlyToward_end <= now);
                        if (needPathRefresh)
                        {
                            if (ai.moveDirectlyToward_end > now)
                                ai.moveDirectlyToward_end = 0f;
                            float minDeltaSq = (!ai.HasPath && !ai.HasPathRequest) ? -1f : 0.25f;
                            AiCore.SetBotMoveDestinationAndRefreshPath(ai, lockedEsc, minDeltaSq);
                            if (h.Combat.GrenadeEscapeDirectLine && !AiCore.HasPathFast(ai))
                                TryStartValidatedGrenadeMicroStep(ai, myPos, lockedEsc);
                        }
                    }
                    return true;
                }
            }

            if (h.Combat.LastEvadedGrenadePtr != g.Ptr)
            {
                h.Combat.LastEvadedGrenadePtr = g.Ptr;
                GrenadesEvadedCount++;
                BotActionTrace.RecordEvent(
                    soldier,
                    BotTraceEventKind.GrenadeEvade,
                    bestFuseRem <= Logic.GrenadeAvoidancePolicy.LastChanceBraceFuseSeconds ? "dive_prone" : "sprint_evade",
                    dist,
                    bestFuseRem);
            }

            Vector3 awayDir = AiCore.HorizontalDirectionOrFallback(g.Pos, myPos, myFwd);
            float escapeDist = Logic.GrenadeAvoidancePolicy.ComputeGrenadeEscapeDistance(dist, g.BlastRadius, g.IsPhosphorus);
            Vector3 escPos = Vector3.zero;
            bool directLine = false;
            bool destShielded = false;
            bool foundEsc = canMoveNow &&
                            bestFuseRem > Logic.GrenadeAvoidancePolicy.LastChanceBraceFuseSeconds &&
                            TryFindGrenadeEscapePosition(
                                myPos,
                                g.Pos,
                                awayDir,
                                escapeDist,
                                g.BlastRadius,
                                bestFuseRem,
                                g.IsPhosphorus,
                                isOnBridge,
                                myRoot,
                                out escPos,
                                out _,
                                out directLine,
                                out destShielded);

            Logic.GrenadeAvoidanceAction action = Logic.GrenadeAvoidancePolicy.EvaluateGrenadeAvoidanceAction(
                dist,
                g.BlastRadius,
                bestFuseRem,
                bestHasBlastLos,
                canKick: false,
                hasCoverWithinRange: false,
                canFleeSafe: foundEsc,
                isPhosphorus: g.IsPhosphorus);

            if (action == Logic.GrenadeAvoidanceAction.None)
            {
                AiCore.ClearBotMoveOverride(h, AiCore.BotMoveOverrideKind.GrenadeReflex);
                SoldierOrderArbiter.Release(ref h.OrderLease, SoldierOrderPriority.GrenadeEvade);
                h.Combat.GrenadeBracingAtEscape = false;
                return false;
            }

            if (action == Logic.GrenadeAvoidanceAction.DiveProne || !foundEsc)
            {
                h.Combat.GrenadeBraceProne = !isOnBridge;
                h.Combat.GrenadeEscapeDirectLine = false;
                h.Combat.GrenadeEscapeDestShielded = false;
                h.Combat.GrenadeBracingAtEscape = true;
                AiCore.SetBotMoveOverride(
                    h,
                    AiCore.BotMoveOverrideKind.GrenadeReflex,
                    myPos,
                    Mathf.Min(g.ExpectedExplodeTime + 0.35f, now + 2.2f));
                if (ai.IsMoving() || ai.moveDirectlyToward_end > now)
                    ai.Stop(true);
                SetBotPose(ai, soldier, isOnBridge ? SoldierPose.Crouch : SoldierPose.Prone, true, priority: SoldierStancePriority.EmergencyReflex);
                return true;
            }

            h.Combat.GrenadeBraceProne = false;
            h.Combat.GrenadeEscapeDirectLine = directLine;
            h.Combat.GrenadeEscapeDestShielded = destShielded;
            h.Combat.GrenadeBracingAtEscape = false;
            SetBotPose(ai, soldier, SoldierPose.Idle, true, priority: SoldierStancePriority.EmergencyReflex);
            AiCore.SetBotMoveOverride(
                h,
                AiCore.BotMoveOverrideKind.GrenadeReflex,
                escPos,
                Mathf.Min(g.ExpectedExplodeTime + 0.5f, now + 3.2f));

            if ((ai.MoveDestination - escPos).sqrMagnitude > 1.2f * 1.2f ||
                (!ai.HasPath && !ai.HasPathRequest && ai.moveDirectlyToward_end <= now))
            {
                if (ai.moveDirectlyToward_end > now)
                    ai.moveDirectlyToward_end = 0f;
                float minDeltaSq = (!ai.HasPath && !ai.HasPathRequest) ? -1f : 0.25f;
                AiCore.SetBotMoveDestinationAndRefreshPath(ai, escPos, minDeltaSq);
                if (directLine && !AiCore.HasPathFast(ai))
                    TryStartValidatedGrenadeMicroStep(ai, myPos, escPos);
            }

            return true;
        }

        // =====================================================================
        // Field Casualty Stabilization (Player Interaction, AI Buddy Aid & Co-op Sync)
        // =====================================================================
        internal const string FieldStabilizationInteractionText = "Stabilize Bleeding (+45s)";

        private static bool TryGetBandageStack(Soldier s, out VirtualBandages bandages)
        {
            bandages = null;
            if (s == null || s.Pointer == IntPtr.Zero || s.inventory == null)
                return false;
            try
            {
                bandages = s.inventory.FindItemOfType<VirtualBandages>()?.TryCast<VirtualBandages>();
                return bandages != null && bandages.Pointer != IntPtr.Zero && bandages.GetStackCount() > 0;
            }
            catch
            {
                bandages = null;
                return false;
            }
        }

        private static bool TryConsumeOneBandage(Soldier sourceSoldier)
        {
            if (!TryGetBandageStack(sourceSoldier, out VirtualBandages stack))
                return false;

            try
            {
                int curCount = stack.GetStackCount();
                if (curCount > 1)
                {
                    stack.SetStackCount(curCount - 1);
                }
                else
                {
                    Inventory inv = sourceSoldier.inventory != null ? sourceSoldier.inventory.inventory : null;
                    if (inv == null)
                        return false;
                    inv.RemoveVirtualItem(stack.Cast<VirtualItem>());
                }

                sourceSoldier.DetectAndUpdateRole();
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void SendFieldStabilizationPhotonEvent(Soldier casualty, float newDeathTime)
        {
            try
            {
                SyncSoldier syn = casualty != null ? casualty.soldierSyncher : null;
                int casViewId = syn != null ? syn.ViewID : 0;
                if (casViewId <= 0)
                    return;

                var payload = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray(new string[]
                {
                    casViewId.ToString(CultureInfo.InvariantCulture),
                    newDeathTime.ToString("R", CultureInfo.InvariantCulture)
                });

                var opts = new Photon.Realtime.RaiseEventOptions
                {
                    Receivers = Photon.Realtime.ReceiverGroup.Others
                };

                Photon.Pun.PhotonNetwork.RaiseEvent(
                    CoopProtocol.FieldStabilizationEventCode,
                    payload.Cast<Il2CppSystem.Object>(),
                    opts,
                    ExitGames.Client.Photon.SendOptions.SendReliable);
            }
            catch { }
        }

        internal static void HandleRemoteFieldStabilizationPhotonEvent(ExitGames.Client.Photon.EventData ev)
        {
            try
            {
                if (ev == null || ev.CustomData == null)
                    return;

                var arr = ev.CustomData.TryCast<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray>();
                if (arr == null || arr.Length < 2)
                    return;

                if (!int.TryParse(arr[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int casViewId) || casViewId <= 0)
                    return;

                float.TryParse(arr[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float syncedDeadline);

                AiCore.EnsureWorldSnapshot();
                int solCount = AiCore.WorldSoldierCount;
                var soldiers = AiCore.WorldSoldiers;
                for (int i = 0; i < solCount; i++)
                {
                    Soldier s = soldiers[i].Ref;
                    if (s == null || s.Pointer == IntPtr.Zero)
                        continue;

                    SyncSoldier syn = s.soldierSyncher;
                    if (syn != null && syn.ViewID == casViewId)
                    {
                        float now = Time.time;
                        float targetDeadline = syncedDeadline > now
                            ? syncedDeadline
                            : Logic.FieldStabilizationPolicy.ComputeExtendedBleedOutDeadline(s.injureDeathTime, now);
                        s.injureDeathTime = Mathf.Max(s.injureDeathTime, targetDeadline);
                        AiCore.SoldierFastHandles sh = AiCore.GetOrCreateSoldierHandles(s);
                        if (sh != null)
                            sh.FieldStabilizedOnce = true;
                        break;
                    }
                }
            }
            catch { }
        }

        internal static bool TryApplyFieldCasualtyStabilization(Soldier helper, Soldier casualty, bool isAiHelper)
        {
            if (!VisionConfig.EnableMod.Value || !VisionConfig.EnableFieldCasualtyStabilization.Value)
                return false;

            if (helper == null || helper.Pointer == IntPtr.Zero ||
                casualty == null || casualty.Pointer == IntPtr.Zero ||
                helper.Pointer == casualty.Pointer)
            {
                return false;
            }

            AiCore.SoldierFastHandles casH = AiCore.GetOrCreateSoldierHandles(casualty);
            if (casH == null || helper.transform == null || casualty.transform == null)
                return false;

            float dist = Vector3.Distance(helper.transform.position, casualty.transform.position);
            string hFac = AiCore.GetCachedFaction(helper);
            string cFac = AiCore.GetCachedFaction(casualty);
            bool sameSide = AiCore.AreSameSideFactions(hFac, cFac);

            if (!Logic.FieldStabilizationPolicy.CanStabilizeCasualty(
                    !casualty.IsDead,
                    casualty.IsInjured,
                    casH.FieldStabilizedOnce,
                    sameSide,
                    helper.IsAlive && !helper.IsDead,
                    helper.IsInjured,
                    dist))
            {
                return false;
            }

            bool casHas = TryGetBandageStack(casualty, out _);
            bool helperHas = TryGetBandageStack(helper, out _);
            Logic.BandageSourceKind src = Logic.FieldStabilizationPolicy.SelectBandageSource(casHas, helperHas);
            if (src == Logic.BandageSourceKind.None)
                return false;

            Soldier donor = src == Logic.BandageSourceKind.CasualtyInventory ? casualty : helper;
            if (!TryConsumeOneBandage(donor))
            {
                Soldier fallbackDonor = donor.Pointer == casualty.Pointer ? helper : casualty;
                if (!TryConsumeOneBandage(fallbackDonor))
                    return false;
            }

            float now = Time.time;
            float newDeadline = Logic.FieldStabilizationPolicy.ComputeExtendedBleedOutDeadline(casualty.injureDeathTime, now);
            casualty.injureDeathTime = newDeadline;
            casH.FieldStabilizedOnce = true;

            if (isAiHelper)
                helper.Say(VoiceManager.VoiceClip.keepYourHeadDown, 0f, -1, null);

            if (AiCore.IsInMultiplayerRoom())
                SendFieldStabilizationPhotonEvent(casualty, newDeadline);

            return true;
        }

        [HarmonyPatch(typeof(BodyPart), nameof(BodyPart.GetInteractions))]
        public static class BodyPart_GetInteractions_Patch
        {
            public static void Postfix(BodyPart __instance, InventoryManager __0, ref Il2CppSystem.Collections.Generic.List<Interaction> __result)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        !VisionConfig.EnableFieldCasualtyStabilization.Value ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero ||
                        __0 == null ||
                        __0.Pointer == IntPtr.Zero ||
                        __result == null)
                    {
                        return;
                    }

                    Creature cr = __instance.GetUnit();
                    Soldier casualty = cr != null ? cr.TryCast<Soldier>() : null;
                    if (casualty == null || casualty.Pointer == IntPtr.Zero || casualty.IsDead || !casualty.IsInjured)
                        return;

                    Soldier helper = __0.GetComponent<Soldier>();
                    if (helper == null || helper.Pointer == IntPtr.Zero || helper.Pointer == casualty.Pointer ||
                        helper.IsAI() || !helper.IsAlive || helper.IsInjured)
                    {
                        return;
                    }

                    AiCore.SoldierFastHandles casH = AiCore.GetOrCreateSoldierHandles(casualty);
                    if (casH == null || casH.FieldStabilizedOnce || helper.transform == null || casualty.transform == null)
                        return;

                    float dist = Vector3.Distance(helper.transform.position, casualty.transform.position);
                    bool sameSide = AiCore.AreSameSideFactions(AiCore.GetCachedFaction(helper), AiCore.GetCachedFaction(casualty));
                    if (!Logic.FieldStabilizationPolicy.CanStabilizeCasualty(
                            true, true, false, sameSide, true, false, dist))
                    {
                        return;
                    }

                    if (!TryGetBandageStack(casualty, out _) && !TryGetBandageStack(helper, out _))
                        return;

                    var stabInter = new Interaction();
                    stabInter.classType = casualty;
                    stabInter.text = FieldStabilizationInteractionText;
                    stabInter.SetDescription("Apply bandage to slow bleeding (+45s)");
                    stabInter.SetAsHoldAction();
                    __result.Add(stabInter);
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(Interaction), nameof(Interaction.Call))]
        public static class Interaction_Call_Patch
        {
            public static bool Prefix(Interaction __instance)
            {
                try
                {
                    if (!VisionConfig.EnableMod.Value ||
                        !VisionConfig.EnableFieldCasualtyStabilization.Value ||
                        __instance == null ||
                        __instance.Pointer == IntPtr.Zero ||
                        !string.Equals(__instance.text, FieldStabilizationInteractionText, StringComparison.Ordinal) ||
                        __instance.classType == null)
                    {
                        return true;
                    }

                    Soldier casualty = __instance.classType.TryCast<Soldier>();
                    Soldier helper = Soldier.CurrentControlledSoldierOrNull();
                    if (casualty != null && helper != null)
                        TryApplyFieldCasualtyStabilization(helper, casualty, isAiHelper: false);
                    return false;
                }
                catch { }
                return true;
            }
        }

        internal static bool TryTickAiBuddyFieldStabilization(
            SoldierAI ai,
            Soldier soldier,
            AiCore.SoldierFastHandles h,
            float suppression,
            float now)
        {
            if (!VisionConfig.EnableMod.Value ||
                !VisionConfig.EnableFieldCasualtyStabilization.Value ||
                !ModCompat.IsEnabled(VisionConfig.EnableBuddyCasualtyDragging, CompatYieldFlags.BuddyCasualtyDragging))
            {
                return false;
            }

            if (ai == null || soldier == null || h == null || !AiCore.IsUnityAlive(h.Tr) ||
                !AiCore.IsLocallyOwnedBot(h) || soldier.IsMedic() || soldier.IsSquadLeader() || soldier.IsRadioman() ||
                soldier.isBleeding || soldier.IsInjured || soldier.IsOnVehicle() || soldier.IsCarryingBody() ||
                suppression >= 22.0f ||
                (ai.HasEnemyAndCanFireAtHim && ai.distFromTarget > 0.1f && ai.distFromTarget <= 16.0f))
            {
                if (h != null && h.StabilizeTargetPtr != IntPtr.Zero)
                {
                    h.StabilizeTargetPtr = IntPtr.Zero;
                    h.StabilizeStartTime = 0f;
                    SoldierOrderArbiter.Release(ref h.OrderLease, SoldierOrderPriority.CasualtyStabilizeOrDrag);
                }
                return false;
            }

            if (SoldierOrderArbiter.IsBlockedByHigherPriority(in h.OrderLease, SoldierOrderPriority.CasualtyStabilizeOrDrag, now))
                return false;

            Vector3 myPos = h.Tr.position;
            string myFac = AiCore.GetCachedFaction(h, now);

            if (h.StabilizeTargetPtr != IntPtr.Zero)
            {
                if (AiCore.TryGetSoldierHandles(h.StabilizeTargetPtr, out AiCore.SoldierFastHandles casH) &&
                    casH != null && casH.Ref != null && !casH.Ref.IsDead && casH.Ref.IsInjured &&
                    !casH.FieldStabilizedOnce && !casH.Ref.IsOnVehicle() && AiCore.IsUnityAlive(casH.Tr))
                {
                    Vector3 casPos = casH.Tr.position;
                    float dist = Vector3.Distance(myPos, casPos);
                    if (dist <= 3.1f)
                    {
                        if (h.StabilizeStartTime <= 0f)
                            h.StabilizeStartTime = now;

                        if (ai.IsMoving())
                            ai.Stop(false);
                        SetBotPose(ai, soldier, SoldierPose.Crouch, true, priority: SoldierStancePriority.BandagingOrStabilize);
                        AiCore.RotateBodyWithoutRaisingGun(soldier, casPos - myPos, Time.deltaTime > 0f ? Time.deltaTime : 0.02f, 360f);

                        if (now - h.StabilizeStartTime >= Logic.FieldStabilizationPolicy.DefaultStabilizeDurationSeconds)
                        {
                            TryApplyFieldCasualtyStabilization(soldier, casH.Ref, isAiHelper: true);
                            h.StabilizeTargetPtr = IntPtr.Zero;
                            h.StabilizeStartTime = 0f;
                            SoldierOrderArbiter.Release(ref h.OrderLease, SoldierOrderPriority.CasualtyStabilizeOrDrag);
                        }
                        return true;
                    }
                    else if (dist <= 16.0f)
                    {
                        h.StabilizeStartTime = 0f;
                        AiCore.MoveBotTowardPosition(ai, soldier, casPos, 1.4f, 1.8f);
                        return true;
                    }
                }

                h.StabilizeTargetPtr = IntPtr.Zero;
                h.StabilizeStartTime = 0f;
                SoldierOrderArbiter.Release(ref h.OrderLease, SoldierOrderPriority.CasualtyStabilizeOrDrag);
                return false;
            }

            if (now < h.Goap.CasualtyDrag.NextScanTime)
                return false;

            h.Goap.CasualtyDrag.NextScanTime = now + 1.25f;
            bool helperHasBandage = TryGetBandageStack(soldier, out _);

            AiCore.EnsureWorldSnapshot(0.35f);
            int injCount = AiCore.WorldInjuredSoldierCount;
            var injured = AiCore.WorldInjuredSoldiers;
            int solCount = AiCore.WorldSoldierCount;
            var soldiers = AiCore.WorldSoldiers;

            Soldier bestCas = null;
            float bestDistSq = 14.0f * 14.0f;
            IntPtr mySqPtr = soldier.joinedSquad != null ? soldier.joinedSquad.Pointer : IntPtr.Zero;

            for (int i = 0; i < injCount; i++)
            {
                ref var candSnap = ref injured[i];
                Soldier cand = candSnap.Ref;
                if (candSnap.Ptr == IntPtr.Zero || candSnap.Ptr == h.Ptr || cand == null ||
                    cand.IsDead || !cand.IsInjured || cand.IsOnVehicle() || cand.IsCarried())
                {
                    continue;
                }

                if (!AiCore.AreSameSideFactions(myFac, candSnap.Faction))
                    continue;

                IntPtr candSqPtr = cand.joinedSquad != null ? cand.joinedSquad.Pointer : IntPtr.Zero;
                if (mySqPtr != IntPtr.Zero && candSqPtr != mySqPtr)
                    continue;

                AiCore.SoldierFastHandles candH = AiCore.GetOrCreateSoldierHandles(cand);
                if (candH == null || candH.FieldStabilizedOnce)
                    continue;

                if (!helperHasBandage && !TryGetBandageStack(cand, out _))
                    continue;

                float dSq = (candSnap.Pos - myPos).sqrMagnitude;
                if (dSq >= bestDistSq || Mathf.Abs(candSnap.Pos.y - myPos.y) > 2.5f)
                    continue;

                bool medicClose = false;
                for (int m = 0; m < solCount; m++)
                {
                    ref var ms = ref soldiers[m];
                    if (ms.IsInjured || ms.IsOnVehicle || !(ms.IsMedic || (ms.IsPlayer && ms.Ref != null && ms.Ref.hasSyringe)))
                        continue;
                    if (AiCore.AreSameSideFactions(myFac, ms.Faction) && (ms.Pos - candSnap.Pos).sqrMagnitude <= 7.0f * 7.0f)
                    {
                        medicClose = true;
                        break;
                    }
                }
                if (medicClose)
                    continue;

                bestDistSq = dSq;
                bestCas = cand;
            }

            if (bestCas == null)
                return false;

            if (!SoldierOrderArbiter.TryAcquire(ref h.OrderLease, SoldierOrderPriority.CasualtyStabilizeOrDrag, "buddy_stabilize", now, 12.0f))
                return false;

            h.StabilizeTargetPtr = bestCas.Pointer;
            h.StabilizeStartTime = 0f;
            if (bestCas.transform != null)
                AiCore.MoveBotTowardPosition(ai, soldier, bestCas.transform.position, 1.4f, 1.8f);
            return true;
        }
    }
}
