using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using EasyRed2HumanAI.Logic;


namespace EasyRed2HumanAI
{
    public static partial class VeteranAndTacticsPatches
    {
        internal static bool IsSoldierBailedOutVehicleCrew(Soldier soldier, Squad sq)
        {
            if (soldier == null || sq == null || !AiCore.IsTrueVehicleCrewSquad(sq) || soldier.IsOnVehicle())
                return false;

            if (!AiCore.IsConfirmedPlaneCrewSquad(sq) &&
                AiCore.HasAnyHumanPlayerInSquad(sq) &&
                !AiCore.IsHumanSoldierAfk(sq.Leader, Time.time, 25.0f) &&
                (!IsSquadOnRetreatTask(sq) ||
                 (sq.Leader != null && sq.Leader.IsAlive && AiCore.IsAnyHumanPlayerSoldier(sq.Leader))))
            {
                return false;
            }

            if (sq.SomeoneIsRepairing())
                return false;

            if (!IsSquadOnRetreatTask(sq) &&
                (soldier.IsReachingVehicleToMount() ||
                 soldier.IsEnteringVehicle ||
                 soldier.VehicleToOperate() != null))
            {
                if (!AiCore.TryGetSoldierHandles(soldier.Pointer, out AiCore.SoldierFastHandles h) ||
                    h.Goap.RemountCooldownUntil <= Time.time)
                {
                    return false;
                }
            }

            if (IsSquadOnRetreatTask(sq))
                return true;

            AiDestination td = soldier.targetDestination;
            return td == null || td.TryCast<VehicleRepairTask>() == null;
        }

        /// <summary>
        /// Returns true if a non-retreating grounded vehicle crewman outside initial bailout shock has a calm scavenge opportunity.
        /// </summary>
        private static bool IsBailedCrewPrioritizingScavenge(Soldier soldier, Squad sq, bool hasScavengeOpportunity, bool safeForScavenge, float now)
        {
            if (soldier == null || sq == null || AiCore.IsConfirmedPlaneCrewSquad(sq) || IsSquadOnRetreatTask(sq))
                return false;

            if (!hasScavengeOpportunity || !safeForScavenge)
                return false;

            if (AiCore.TryGetSoldierHandles(soldier.Pointer, out AiCore.SoldierFastHandles h) && now < h.Goap.BailoutShockUntil)
                return false;

            return true;
        }

        private static void ExecuteGoapScavengeSupplyFromCorpse(SoldierAI ai, Soldier soldier, Squad sq, AiCore.SoldierFastHandles shGoap, ref BotGoapPlan plan, float suppression, Vector3 myPos, float now)
        {
            // Reuse the BotScavengeCache populated by BuildSoldierWorldState (eliminates duplicate 50-line evaluation per tick)
            BotScavengeCache scavCache = shGoap != null ? shGoap.Goap.Scavenge : default;
            bool urgentPrimary = scavCache.IsUrgentPrimaryPickup ||
                                 (scavCache.IsRoleWeaponUpgrade && !HasRealPrimaryWithAmmo(soldier));
            bool urgentSquadMg = scavCache.IsRoleWeaponUpgrade &&
                                 scavCache.IsSquadMgInheritance &&
                                 (scavCache.TargetPosition - myPos).sqrMagnitude <= 10.0f * 10.0f;
            bool urgentAt = scavCache.IsAtWeaponPickup;
            bool urgentBleed = soldier.isBleeding && scavCache.NeedBandage;
            bool closeFootEnemy = ai.HasEnemyAndCanFireAtHim &&
                                  ai.distFromTarget <= 16.0f &&
                                  (ai.visibleTarget == null || !ai.visibleTarget.IsWheeledVehicleOrTank());
            bool combatInterrupt = urgentSquadMg
                ? (suppression >= 18.0f || (ai.HasEnemyAndCanFireAtHim && ai.distFromTarget <= 16.0f))
                : ((urgentPrimary || urgentAt || urgentBleed)
                    ? (suppression >= 22.0f || (urgentAt ? closeFootEnemy : (ai.HasEnemyAndCanFireAtHim && ai.distFromTarget <= 16.0f)))
                    : (suppression >= 5.0f || ai.HasEnemyAndCanFireAtHim));
            if (combatInterrupt)
            {
                if (shGoap != null)
                {
                    shGoap.Goap.Scavenge = default;
                    shGoap.Emergent.NextPlanTime = now;
                    AiCore.ClearBotMoveOverride(shGoap, AiCore.BotMoveOverrideKind.GoapAction);
                }
                if (ai.moveDirectlyToward_end > now)
                    ai.moveDirectlyToward_end = 0f;
                plan.LockUnitCoverChange = false;
                plan.HasMoveOverride = false;
                plan.PlanExpireTime = 0f;
                if (!soldier.IsOnCover() && AiCore.CanBotMoveAutonomously(soldier))
                    TrySeekNearbyCover(ai, soldier);
                return;
            }

            if (scavCache.TargetFloorItem != null ||
                scavCache.TargetRefillCrate != null ||
                scavCache.TargetInventory != null ||
                scavCache.TargetBuddyDonor != null ||
                scavCache.TargetNeedyAllyToFeed != null)
            {
                if ((scavCache.IsBuddyBandageRefill || scavCache.IsBuddyAmmoBorrow) &&
                    scavCache.TargetBuddyDonor != null &&
                    scavCache.TargetBuddyDonor.Pointer != IntPtr.Zero &&
                    scavCache.TargetBuddyDonor.IsAlive &&
                    scavCache.TargetBuddyDonor.transform != null)
                {
                    scavCache.TargetPosition = scavCache.TargetBuddyDonor.transform.position;
                }
                else if (scavCache.IsFeedingNeedyAlly &&
                         scavCache.TargetNeedyAllyToFeed != null &&
                         scavCache.TargetNeedyAllyToFeed.Pointer != IntPtr.Zero &&
                         scavCache.TargetNeedyAllyToFeed.IsAlive &&
                         scavCache.TargetNeedyAllyToFeed.transform != null)
                {
                    scavCache.TargetPosition = scavCache.TargetNeedyAllyToFeed.transform.position;
                }

                bool isBuddyHandoff = scavCache.IsBuddyBandageRefill ||
                                      scavCache.IsBuddyAmmoBorrow ||
                                      scavCache.IsFeedingNeedyAlly;
                bool outOfAmmo = scavCache.NeedAmmo;
                bool outOfBandage = scavCache.NeedBandage;
                Vector3 targetPos = scavCache.TargetPosition;
                float dSq = (targetPos - myPos).sqrMagnitude;
                float triggerRadius = isBuddyHandoff ? 3.8f : 3.3f;
                ApplyDesiredMovingPose(ai, soldier, dSq, suppression);
                if (dSq <= triggerRadius * triggerRadius)
                {
                    bool looted = false;
                    string lootedDesc = "supply";

                    // 0A. Buddy Bandage Refill from living friendly Medic
                    if (scavCache.IsBuddyBandageRefill &&
                        scavCache.TargetBuddyDonor != null &&
                        scavCache.TargetBuddyDonor.Pointer != IntPtr.Zero &&
                        scavCache.TargetBuddyDonor.IsAlive &&
                        !scavCache.TargetBuddyDonor.IsInjured)
                    {
                        if (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.25f))
                        {
                            soldier.RefillBandages();
                            if (shGoap != null)
                                shGoap.Goap.NextBuddyBandageRefillTime = now + 45.0f;
                            BuddyResuppliesCount++;
                            looted = true;
                            lootedDesc = "buddy bandage from medic";
                            TrySayTacticalVoice(soldier, sq, VoiceManager.VoiceClip.thankYou, 0.25f);
                        }
                    }
                    // 0B. Buddy Ammo Borrow from living friendly Ammo Carrier / Support rifleman
                    else if (scavCache.IsBuddyAmmoBorrow &&
                             scavCache.TargetBuddyDonor != null &&
                             scavCache.TargetBuddyDonor.Pointer != IntPtr.Zero &&
                             scavCache.TargetBuddyDonor.IsAlive &&
                             !scavCache.TargetBuddyDonor.IsInjured)
                    {
                        if (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.30f))
                        {
                            soldier.inventory?.RemoveEmptyAmmoAndMagazines();
                            Soldier donor = scavCache.TargetBuddyDonor;
                            donor.BorrowAmmos(soldier);
                            // Creature.BorrowAmmos (0x180A51A60) already calls RefillAmmoForWearedWeapon(0, true, ...)
                            // when donor has matching ammo. Only fall back to RefillSoldierPrimaryAndStowedWeapons if
                            // no async refill is pending, preventing duplicate Slot-0 refills (4 mags instead of 2).
                            if (!soldier.IsAmmoRefillPending())
                            {
                                RefillSoldierPrimaryAndStowedWeapons(soldier, 2);
                            }
                            else
                            {
                                ScheduleBotInventoryWeightAudit(soldier, 0.70f);
                            }
                            if (shGoap != null)
                                shGoap.Goap.NextBuddyAmmoResupplyTime = now + 35.0f;
                            BuddyResuppliesCount++;
                            looted = true;
                            lootedDesc = "buddy ammo from carrier";
                            TrySayTacticalVoice(soldier, sq, VoiceManager.VoiceClip.thankYou, 0.25f);
                        }
                    }
                    // 0C. Support / Ammo Carrier proactively feeding a dry MG gunner or AT specialist
                    else if (scavCache.IsFeedingNeedyAlly &&
                             scavCache.TargetNeedyAllyToFeed != null &&
                             scavCache.TargetNeedyAllyToFeed.Pointer != IntPtr.Zero &&
                             scavCache.TargetNeedyAllyToFeed.IsAlive &&
                             !scavCache.TargetNeedyAllyToFeed.IsInjured)
                    {
                        if (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.30f))
                        {
                            Soldier ally = scavCache.TargetNeedyAllyToFeed;
                            ally.inventory?.RemoveEmptyAmmoAndMagazines();
                            soldier.BorrowAmmos(ally);
                            if (AiCore.IsLocallyOwnedBot(ally))
                            {
                                if (!ally.IsAmmoRefillPending())
                                {
                                    RefillSoldierPrimaryAndStowedWeapons(ally, 2);
                                }
                                else
                                {
                                    ScheduleBotInventoryWeightAudit(ally, 0.70f);
                                }
                            }
                            if (shGoap != null)
                                shGoap.Goap.NextBuddyAmmoResupplyTime = now + 35.0f;
                            AiCore.SoldierFastHandles allyH = AiCore.GetOrCreateSoldierHandles(ally);
                            if (allyH != null)
                                allyH.Goap.NextBuddyAmmoResupplyTime = now + 35.0f;
                            BuddyResuppliesCount++;
                            looted = true;
                            lootedDesc = "fed ammo to needy MG/AT squadmate";
                        }
                    }
                    // 0D. Placed Map AmmoRefillCrate (trench / bunker / strongpoint resupply crate)
                    else if (scavCache.TargetRefillCrate != null &&
                             scavCache.TargetRefillCrate.Pointer != IntPtr.Zero &&
                             scavCache.TargetRefillCrate.gameObject != null &&
                             scavCache.TargetRefillCrate.gameObject.activeInHierarchy)
                    {
                        AmmoRefillCrate crate = scavCache.TargetRefillCrate;
                        CachedBoxOverrideInfo ov = GetCachedBoxOverrideInfo(
                            crate.Pointer,
                            crate.overrideContent,
                            crate.allowTakeWeaponIntoInventory);
                        looted = TryResupplyFromBoxOrCrate(
                            soldier,
                            crate.overrideContent,
                            crate.allowTakeWeaponIntoInventory,
                            ov,
                            outOfAmmo,
                            scavCache.NeedFragGrenade,
                            scavCache.NeedSmokeGrenade,
                            scavCache.IsAtWeaponPickup,
                            outOfBandage,
                            now,
                            ref plan,
                            out lootedDesc);
                    }
                    // 1. Pick up physical floor items (dropped AT launchers, primary rifles/SMGs/MGs, helmets, radios, DroppableAmmoBox, grenades, magazines, syringes)
                    else if (IsFloorItemFreeToPickUp(scavCache.TargetFloorItem))
                    {
                        DroppableAmmoBox floorBox = scavCache.IsDroppableAmmoBox
                            ? scavCache.TargetFloorItem.TryCast<DroppableAmmoBox>()
                            : null;
                        GenericGun floorGun = floorBox == null ? scavCache.TargetFloorItem.TryCast<GenericGun>() : null;

                        if (floorBox != null)
                        {
                            // Resupply from floor-dropped ammo box without locking out the player's 30s UI prompt or deleting the box!
                            CachedBoxOverrideInfo ov = GetCachedBoxOverrideInfo(floorBox.Pointer, floorBox.overrideContent, true);
                            looted = TryResupplyFromBoxOrCrate(
                                soldier,
                                floorBox.overrideContent,
                                true,
                                ov,
                                outOfAmmo,
                                scavCache.NeedFragGrenade,
                                scavCache.NeedSmokeGrenade,
                                scavCache.IsAtWeaponPickup,
                                outOfBandage,
                                now,
                                ref plan,
                                out lootedDesc);
                        }
                        else if (floorGun != null)
                        {
                            bool canSwitchWeaponNow = !AiCore.IsAnyHumanPlayerSoldier(soldier) &&
                                                      !soldier.isInHandsAnimation &&
                                                      !soldier.isInBodyAnimation &&
                                                      soldier.CanSwitchHeldItem &&
                                                      (now >= _nextGlobalBotWeaponPickupTime || now + 5.0f < _nextGlobalBotWeaponPickupTime);

                            if (canSwitchWeaponNow && (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.35f)))
                            {
                                int slot = floorGun.IsAtWeapon() ? 1 : 0;
                                soldier.SetGunTriggerPressed(false);
                                soldier.PickUpItem(scavCache.TargetFloorItem.gameObject, slot);
                                ScheduleDelayedPickedWeaponRefill(soldier, slot, now);
                                _nextGlobalBotWeaponPickupTime = now + 2.20f;
                                if (shGoap != null)
                                {
                                    shGoap.Goap.NextWeaponUpgradeAllowedTime = now + (scavCache.IsRoleWeaponUpgrade ? 90.0f : 20.0f);
                                    shGoap.Emergent.NextPlanTime = Mathf.Max(shGoap.Emergent.NextPlanTime, now + 2.50f);
                                }
                                looted = true;
                                if (scavCache.IsRoleWeaponUpgrade)
                                {
                                    RoleWeaponUpgradesCount++;
                                    lootedDesc = $"upgraded primary ({floorGun.name})";
                                }
                                else
                                {
                                    lootedDesc = floorGun.IsAtWeapon() ? "dropped AT weapon" : "dropped firearm";
                                }
                            }
                            else
                            {
                                if (shGoap != null)
                                    shGoap.Goap.NextWeaponUpgradeAllowedTime = now + 8.0f;
                            }
                        }
                        else if ((scavCache.IsHelmetPickup || scavCache.IsRadioPackPickup) && soldier.inventory != null)
                        {
                            if (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.35f))
                            {
                                VirtualItem addedWearable = soldier.inventory.AddItemToInventory(scavCache.TargetFloorItem);
                                if (addedWearable != null)
                                {
                                    ResourcesManager.SynchDestroy(scavCache.TargetFloorItem.gameObject, true);
                                    soldier.SetWerable(addedWearable, true);
                                    looted = true;
                                    if (scavCache.IsRadioPackPickup)
                                    {
                                        FieldRadiosInheritedCount++;
                                        if (sq != null && sq.Pointer != IntPtr.Zero)
                                            _nextSquadRadioScavengeTime[sq.Pointer] = now + 25.0f;
                                        lootedDesc = "floor radio pack";
                                    }
                                    else
                                    {
                                        HelmetsRecoveredCount++;
                                        lootedDesc = "helmet from ground";
                                        if (IsFriendlyPlayerWithinDistance(soldier, myPos, 7.5f))
                                        {
                                            TrySayTacticalVoice(soldier, sq, VoiceManager.VoiceClip.thankYou, 0.05f);
                                        }
                                    }
                                }
                            }
                        }
                        else if (soldier.inventory != null &&
                                 (scavCache.IsMedicSyringePickup ||
                                  scavCache.IsRecoverLifePickup ||
                                  (outOfBandage && soldier.isBleeding) ||
                                  CanSoldierAcceptExtraMass(soldier, scavCache.TargetFloorItem.mass, 0.15f)))
                        {
                            if (scavCache.IsRecoverLifePickup)
                            {
                                if ((!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.30f)) &&
                                    soldier.inventory.AddItemToInventoryAndDestroyInstance(scavCache.TargetFloorItem))
                                {
                                    VirtualRecoverLife vRec = soldier.inventory.FindItemOfType<VirtualRecoverLife>()?.TryCast<VirtualRecoverLife>();
                                    if (vRec != null)
                                        soldier.RecoverLife(vRec);
                                    ScheduleBotInventoryWeightAudit(soldier, 0.50f);
                                    looted = true;
                                    lootedDesc = "field rations/med tin";
                                }
                            }
                            else
                            {
                                bool pickedFloorAmmoOrMag = scavCache.TargetFloorItem.TryCast<AmmoItem>() != null ||
                                                            scavCache.TargetFloorItem.TryCast<Magazine>() != null;
                                if (soldier.inventory.AddItemToInventoryAndDestroyInstance(scavCache.TargetFloorItem))
                                {
                                    GenericGun g0Now = soldier.GetHeldGun(0);
                                    if (outOfAmmo && !pickedFloorAmmoOrMag && g0Now != null && soldier.IsOutOfAmmosFor(g0Now))
                                        RefillSoldierPrimaryAndStowedWeapons(soldier, 1);
                                    ScheduleBotInventoryWeightAudit(soldier, 0.50f);
                                    if (scavCache.IsMedicSyringePickup &&
                                        CountUniqueSyringesInInventory(soldier.inventory, out _, out _, out _) >= 3)
                                    {
                                        soldier.hasSyringe = true;
                                    }
                                    looted = true;
                                    if (scavCache.IsAtWeaponPickup)
                                        lootedDesc = "floor AT grenade";
                                    else if (scavCache.IsAtMinePickup)
                                        lootedDesc = "floor AT mine";
                                    else if (scavCache.IsDeployableTripodPickup)
                                        lootedDesc = "deployable tripod";
                                    else if (scavCache.IsShellAmmoPickup)
                                        lootedDesc = "mortar/cannon shell";
                                    else if (scavCache.IsToolboxPickup)
                                        lootedDesc = "repair toolbox";
                                    else if (scavCache.NeedFragGrenade)
                                        lootedDesc = "floor frag grenade";
                                    else if (scavCache.NeedSmokeGrenade)
                                        lootedDesc = "floor smoke grenade";
                                    else if (scavCache.IsMedicSyringePickup)
                                        lootedDesc = "fallen medic syringe";
                                    else
                                        lootedDesc = "floor ammo/bandage";
                                }
                            }
                        }
                    }
                    // 2. Scavenge from verified dead corpse inventory or supply crate
                    else if (IsInventoryValidCorpseOrCrate(
                                 scavCache.TargetInventory,
                                 soldier.faction,
                                 outOfAmmo || scavCache.NeedFragGrenade || scavCache.NeedSmokeGrenade,
                                 outOfBandage || scavCache.IsMedicSyringePickup,
                                 out _,
                                 out bool ownerStillDeadOrCrate))
                    {
                        InventoryManager targetInv = scavCache.TargetInventory;
                        bool canSwitchWeaponNow = ownerStillDeadOrCrate &&
                                                  !AiCore.IsAnyHumanPlayerSoldier(soldier) &&
                                                  !soldier.isInHandsAnimation &&
                                                  !soldier.isInBodyAnimation &&
                                                  soldier.CanSwitchHeldItem &&
                                                  (now >= _nextGlobalBotWeaponPickupTime || now + 5.0f < _nextGlobalBotWeaponPickupTime);

                        if ((scavCache.IsRadioPackPickup || scavCache.IsHelmetPickup) &&
                            ownerStillDeadOrCrate &&
                            soldier.inventory != null &&
                            scavCache.TargetInventoryWearable != null &&
                            targetInv.Contains(scavCache.TargetInventoryWearable))
                        {
                            if (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.35f))
                            {
                                VirtualItem wearable = scavCache.TargetInventoryWearable;
                                // InventoryManager.TakeIntoInventory (0x1807E50E0) always returns false (xor al, al):
                                // only VirtualHelmet (+0x113..+0x1BF) auto-calls soldier.SetWerable(copy, true), whereas
                                // VirtualClothing (radio packs!) jumps to +0x1C1 (AddVirtualItem) unworn and MUST be
                                // explicitly marked as worn via soldier.SetWerable(myRadio, true)!
                                soldier.inventory.TakeIntoInventory(wearable, targetInv);
                                if (!targetInv.Contains(wearable))
                                {
                                    looted = true;
                                    if (scavCache.IsRadioPackPickup)
                                    {
                                        VirtualItem myRadio = soldier.inventory.Contains(wearable)
                                            ? wearable
                                            : (soldier.inventory.inventory != null && !string.IsNullOrEmpty(wearable.item_id)
                                                ? soldier.inventory.inventory.FindItemWithID(wearable.item_id)
                                                : wearable);
                                        if (myRadio != null)
                                        {
                                            soldier.SetWerable(myRadio, true);
                                        }

                                        FieldRadiosInheritedCount++;
                                        if (sq != null && sq.Pointer != IntPtr.Zero)
                                            _nextSquadRadioScavengeTime[sq.Pointer] = now + 25.0f;
                                        lootedDesc = scavCache.IsEnemyRadioCapture
                                            ? "captured enemy field radio (retuned)"
                                            : "field radio pack from fallen comrade";
                                    }
                                    else
                                    {
                                        if (!soldier.hasHeadgear && soldier.inventory.Contains(wearable))
                                        {
                                            soldier.SetWerable(wearable, true);
                                        }

                                        HelmetsRecoveredCount++;
                                        lootedDesc = "helmet from fallen comrade";
                                    }
                                }
                            }
                        }
                        else if (scavCache.IsAtWeaponPickup && ownerStillDeadOrCrate)
                        {
                            if (scavCache.TargetInventoryAtWeapon != null && targetInv.Contains(scavCache.TargetInventoryAtWeapon))
                            {
                                if (canSwitchWeaponNow && (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.35f)))
                                {
                                    soldier.SetGunTriggerPressed(false);
                                    soldier.PickUpItemFromInventory(scavCache.TargetInventoryAtWeapon, targetInv, 1);
                                    ScheduleDelayedPickedWeaponRefill(soldier, 1, now);
                                    _nextGlobalBotWeaponPickupTime = now + 2.20f;
                                    if (shGoap != null)
                                    {
                                        shGoap.Goap.NextWeaponUpgradeAllowedTime = now + 20.0f;
                                        shGoap.Emergent.NextPlanTime = Mathf.Max(shGoap.Emergent.NextPlanTime, now + 2.50f);
                                    }
                                    looted = true;
                                    lootedDesc = "AT launcher from body/crate";
                                }
                                else
                                {
                                    if (shGoap != null)
                                        shGoap.Goap.NextWeaponUpgradeAllowedTime = now + 8.0f;
                                }
                            }
                            else if (soldier.inventory != null)
                            {
                                VirtualItem atGren = targetInv.FindItemOfType<VirtualATGrenade>();
                                if (atGren != null &&
                                    !AiCore.IsPressureMineItem(atGren, out _) &&
                                    CanSoldierAcceptExtraMass(soldier, atGren.GetMass(), 0.20f))
                                {
                                    soldier.inventory.TakeIntoInventory(atGren, targetInv);
                                    if (!targetInv.Contains(atGren))
                                    {
                                        looted = true;
                                        lootedDesc = "AT grenade from body/crate";
                                    }
                                }
                            }
                        }
                        else if (scavCache.IsRoleWeaponUpgrade &&
                                 scavCache.TargetInventoryPrimaryWeapon != null &&
                                 targetInv.Contains(scavCache.TargetInventoryPrimaryWeapon))
                        {
                            if (canSwitchWeaponNow && (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.35f)))
                            {
                                soldier.SetGunTriggerPressed(false);
                                soldier.PickUpItemFromInventory(scavCache.TargetInventoryPrimaryWeapon, targetInv, 0);
                                ScheduleDelayedPickedWeaponRefill(soldier, 0, now);
                                _nextGlobalBotWeaponPickupTime = now + 2.20f;
                                if (shGoap != null)
                                {
                                    shGoap.Goap.NextWeaponUpgradeAllowedTime = now + 90.0f;
                                    shGoap.Emergent.NextPlanTime = Mathf.Max(shGoap.Emergent.NextPlanTime, now + 2.50f);
                                }
                                RoleWeaponUpgradesCount++;
                                looted = true;
                                lootedDesc = "role-matched primary from body/crate";
                            }
                            else
                            {
                                if (shGoap != null)
                                    shGoap.Goap.NextWeaponUpgradeAllowedTime = now + 8.0f;
                            }
                        }

                        if (scavCache.NeedFragGrenade &&
                            soldier.inventory != null &&
                            AiCore.FindThrowableGrenadeInInventory(soldier, findAtGrenade: false, findFragGrenade: true) == null)
                        {
                            VirtualItem fg = targetInv.FindItemOfType<VirtualGrenade>();
                            if (fg != null &&
                                !AiCore.IsPressureMineItem(fg, out _) &&
                                CanSoldierAcceptExtraMass(soldier, fg.GetMass(), 0.20f))
                            {
                                soldier.inventory.TakeIntoInventory(fg, targetInv);
                                if (!targetInv.Contains(fg))
                                {
                                    looted = true;
                                    if (lootedDesc == "supply")
                                        lootedDesc = "frag grenade from body/crate";
                                }
                            }
                        }

                        if (scavCache.NeedSmokeGrenade &&
                            soldier.inventory != null &&
                            AiCore.FindNonLethalSmokeInInventory(soldier.inventory) == null)
                        {
                            VirtualItem sg = AiCore.FindNonLethalSmokeInInventory(targetInv);
                            if (sg != null && CanSoldierAcceptExtraMass(soldier, sg.GetMass(), 0.20f))
                            {
                                soldier.inventory.TakeIntoInventory(sg, targetInv);
                                if (!targetInv.Contains(sg))
                                {
                                    looted = true;
                                    if (lootedDesc == "supply")
                                        lootedDesc = "smoke grenade from body/crate";
                                }
                            }
                        }

                        if (scavCache.IsMedicSyringePickup &&
                            soldier.inventory != null &&
                            !IsFriendlyPlayerWithinDistance(soldier, scavCache.TargetPosition, 25.0f))
                        {
                            if (TryTransferFullMedicKitAtomically(soldier, targetInv))
                            {
                                looted = true;
                                if (lootedDesc == "supply")
                                    lootedDesc = "complete fallen medic kit (3/3)";
                            }
                        }

                        if (outOfBandage && soldier.inventory != null)
                        {
                            VirtualItem bnd = targetInv.FindItemOfType<VirtualBandages>();
                            if (bnd != null &&
                                CanSoldierAcceptExtraMass(soldier, bnd.GetMass(), soldier.isBleeding ? 0.0f : 0.20f))
                            {
                                soldier.inventory.TakeIntoInventory(bnd, targetInv);
                                if (soldier.inventory.FindItemOfType<VirtualBandages>() != null)
                                {
                                    looted = true;
                                    if (lootedDesc == "supply")
                                        lootedDesc = "bandage";
                                }
                            }
                        }

                        if (outOfAmmo && !scavCache.IsRoleWeaponUpgrade)
                        {
                            RefillSoldierPrimaryAndStowedWeapons(soldier, 2);
                            looted = true;
                            if (lootedDesc == "supply")
                                lootedDesc = "ammo";
                        }

                        if (scavCache.IsAtMinePickup && soldier.inventory != null && !HasPressureAtMineInInventory(soldier))
                        {
                            VirtualItem candMine = targetInv.FindItemOfType<VirtualATGrenade>();
                            if (candMine != null &&
                                AiCore.IsPressureMineItem(candMine, out bool atFlag) &&
                                atFlag &&
                                CanSoldierAcceptExtraMass(soldier, candMine.GetMass(), 0.20f))
                            {
                                soldier.inventory.TakeIntoInventory(candMine, targetInv);
                                if (!targetInv.Contains(candMine))
                                {
                                    looted = true;
                                    if (lootedDesc == "supply") lootedDesc = "AT mine from chest/corpse";
                                }
                            }
                        }

                        if (scavCache.IsDeployableTripodPickup && soldier.inventory != null &&
                            soldier.inventory.FindItemOfType<VirtualDeployableVehicle>() == null)
                        {
                            VirtualItem tripod = targetInv.FindItemOfType<VirtualDeployableVehicle>();
                            if (tripod != null && CanSoldierAcceptExtraMass(soldier, tripod.GetMass(), 0.15f))
                            {
                                soldier.inventory.TakeIntoInventory(tripod, targetInv);
                                if (!targetInv.Contains(tripod))
                                {
                                    looted = true;
                                    if (lootedDesc == "supply") lootedDesc = "deployable tripod from chest/corpse";
                                }
                            }
                        }

                        if (scavCache.IsShellAmmoPickup && soldier.inventory != null)
                        {
                            VirtualItem shell = targetInv.FindItemOfType<VirtualShellAmmo>();
                            if (shell != null && CanSoldierAcceptExtraMass(soldier, shell.GetMass(), 0.20f))
                            {
                                soldier.inventory.TakeIntoInventory(shell, targetInv);
                                if (!targetInv.Contains(shell))
                                {
                                    looted = true;
                                    if (lootedDesc == "supply") lootedDesc = "shell from chest/corpse";
                                }
                            }
                        }

                        if (scavCache.IsToolboxPickup && soldier.inventory != null && soldier.GetRepairTools() == null)
                        {
                            VirtualItem tb = targetInv.FindItemOfType<VirtualToolbox>();
                            if (tb != null && CanSoldierAcceptExtraMass(soldier, tb.GetMass(), 0.10f))
                            {
                                soldier.inventory.TakeIntoInventory(tb, targetInv);
                                if (!targetInv.Contains(tb))
                                {
                                    looted = true;
                                    if (lootedDesc == "supply") lootedDesc = "toolbox from chest/corpse";
                                }
                            }
                        }

                        if (scavCache.IsRecoverLifePickup && soldier.inventory != null &&
                            (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.30f)))
                        {
                            VirtualItem recVi = targetInv.FindItemOfType<VirtualRecoverLife>();
                            if (recVi != null && CanSoldierAcceptExtraMass(soldier, recVi.GetMass(), 0.0f))
                            {
                                soldier.inventory.TakeIntoInventory(recVi, targetInv);
                                VirtualRecoverLife myRec = soldier.inventory.FindItemOfType<VirtualRecoverLife>()?.TryCast<VirtualRecoverLife>();
                                if (myRec != null)
                                {
                                    soldier.RecoverLife(myRec);
                                    looted = true;
                                    if (lootedDesc == "supply") lootedDesc = "rations/med tin from chest/corpse";
                                }
                            }
                        }
                    }

                    if (shGoap != null)
                        shGoap.Goap.Scavenge = default;
                    if (looted)
                    {
                        AiCore.InvalidateSoldierInventoryCache(shGoap);
                        if (ai.moveDirectlyToward_end > now)
                            ai.moveDirectlyToward_end = 0f;
                        GoapPlansExecutedCount++;
                        plan.PlanExpireTime = 0f;
                        if (shGoap != null)
                            shGoap.Emergent.NextPlanTime = now;
                        if (!soldier.IsOnCover() &&
                            AiCore.CanBotMoveAutonomously(soldier) &&
                            (soldier.targetDestination == null || (soldier.targetDestination.GetCoverPosition() - myPos).sqrMagnitude > 5.5f * 5.5f))
                        {
                            TrySeekNearbyCover(ai, soldier);
                        }
                        if (VisionConfig.DebugLogging.Value)
                        {
                            AiCore.LogDebug(
                                "GoapScavenge",
                                $"{soldier.faction} {GetPersonality(soldier)} scavenged {lootedDesc}.",
                                3.0f);
                        }
                    }
                }
                else
                {
                    plan.LockUnitCoverChange = true;
                    plan.HasMoveOverride = true;
                    plan.MoveOverrideDest = targetPos;
                    // Stop at 2.35m arm's-length handoff distance for living buddies (1.15m for floor/corpse items)
                    // using overlap-safe duration / CPathFinding so bots never body-hug or drop into 0.5x slow-walk!
                    float standoff = isBuddyHandoff ? 2.35f : 1.15f;
                    AiCore.MoveBotTowardPosition(ai, soldier, targetPos, standoff, 2.8f);
                }
            }
        }

        internal static bool IsSquadOnRetreatTask(Squad sq)
        {
            if (sq == null || sq.currentTask == null)
                return false;

            if (sq.currentTask.TryCast<MissionTaskRetreat>() != null)
                return true;

            // Support Dynamic Lua Retreat Finales (SHARED/phase_4.lua on Budapest, Cassino, Shanghai, etc.)
            MissionTaskScripted mTask = sq.currentTask.TryCast<MissionTaskScripted>();
            if (mTask != null && mTask.customTextDefenders == "#retreat")
            {
                Soldier leader = sq.Leader;
                BattleData bd = BattleManager.GetCurrentBattleData();
                if (leader != null && bd != null && !string.IsNullOrEmpty(leader.faction) && !bd.IsInvaderFaction(leader.faction))
                    return true;
            }
            return false;
        }

        private static bool IsPilotOrVehicleCrewPersonality(SoldierPersonality p)
        {
            return p == SoldierPersonality.Pilot_Ace ||
                   p == SoldierPersonality.Pilot_Daredevil ||
                   p == SoldierPersonality.Pilot_Disciplined ||
                   p == SoldierPersonality.TankCrew_Brawler ||
                   p == SoldierPersonality.TankCrew_Sniper ||
                   p == SoldierPersonality.TankCrew_Support ||
                   p == SoldierPersonality.LightCrew_Outrider ||
                   p == SoldierPersonality.LightCrew_Escort ||
                   p == SoldierPersonality.LightCrew_FlakWatch;
        }

        private static void DetachStaleFootCoverForEvacuation(Soldier soldier)
        {
            if (soldier == null || soldier.Pointer == IntPtr.Zero)
                return;

            if (AiCore.TryGetSoldierHandles(soldier.Pointer, out var evacH))
                evacH.Stance.LocalCoverProtectedUntil = 0f;
            if (!soldier.HasDestinationAssigned)
                return;

            AiDestination td = soldier.targetDestination;
            if (td != null &&
                (td.TryCast<Vehicle>() != null ||
                 td.TryCast<VehicleRepairTask>() != null ||
                 td.TryCast<MedicHealingDestination>() != null))
            {
                return;
            }

            soldier.CoverPosition(null);
        }

        private static bool TryRetreatBailedCrewTowardFriendlySpawn(
            SoldierAI ai,
            Soldier soldier,
            Squad sq,
            Vector3 myPos,
            out Vector3 rawMoveDest,
            out bool hasRawMoveDest)
        {
            rawMoveDest = Vector3.zero;
            hasRawMoveDest = false;
            if (ai == null || soldier == null || string.IsNullOrEmpty(soldier.faction))
                return false;

            if (sq != null && AiCore.IsSquadOwnedOrOccupiedByRemoteHuman(sq))
                return false;

            try
            {
                bool isPlaneCrew = sq != null && AiCore.IsConfirmedPlaneCrewSquad(sq);
                Vector3 baseDest;
                bool alreadyRetreating = IsSquadOnRetreatTask(sq);
                if (alreadyRetreating)
                {
                    baseDest = sq.currentTask.GetTaskDestination();
                    float groundY = ResourcesManager.GetTerrainAltitude(baseDest, 0f);
                    if (Mathf.Abs(baseDest.y - groundY) > 3.5f && groundY >= 0.05f)
                    {
                        baseDest.y = groundY;
                    }
                }
                else
                {
                    if (!AiCore.TryComputeCrewRetreatDestination(soldier.faction, myPos, out baseDest, allowWaterSurfaceFallback: isPlaneCrew))
                        return false;

                    // Replace any null OR stale frontline objective with MissionTaskRetreat so SquadLeaderRoutine
                    // never re-orders bailed tankers or grounded aircrews forward toward an enemy objective!
                    if (sq != null && AiCore.IsTrueVehicleCrewSquad(sq))
                    {
                        AssignCrewSquadRetreatTask(sq, soldier.faction, myPos, allowWaterSurface: isPlaneCrew, replaceExistingIfFar: false);
                        if (sq.currentTask != null && sq.currentTask.TryCast<MissionTaskRetreat>() != null)
                        {
                            baseDest = sq.currentTask.GetTaskDestination();
                        }
                    }
                }

                // Deterministic 1.8m-4.0m personal offset well inside MissionTaskRetreat's 15m despawn sphere
                // prevents 3-4 crewmen from body-stacking while ensuring every survivor triggers Soldier.OnRetreat!
                int h = AiCore.GetDeterministicHash(soldier.Pointer, 733);
                float angRad = ((h & 0xFF) * (1f / 255f)) * (Mathf.PI * 2f);
                float rad = 1.8f + (((h >> 8) & 0xFF) * (1f / 255f)) * 2.2f;
                Vector3 spreadDest = new Vector3(
                    baseDest.x + Mathf.Cos(angRad) * rad,
                    baseDest.y,
                    baseDest.z + Mathf.Sin(angRad) * rad);
                float spreadAlt = ResourcesManager.GetTerrainAltitude(spreadDest, 0f);
                if (spreadAlt >= 0.05f && Mathf.Abs(spreadAlt - baseDest.y) <= 4.0f)
                {
                    spreadDest.y = spreadAlt;
                }
                else if (baseDest.y <= 0.05f && spreadAlt < 0.02f)
                {
                    // Water-surface rescue sphere: keep Y at 0f so swimming AI pilots trigger the 15m Euclidean check!
                    spreadDest.y = 0.0f;
                }
                else
                {
                    spreadDest = baseDest;
                }

                DetachStaleFootCoverForEvacuation(soldier);
                rawMoveDest = spreadDest;
                hasRawMoveDest = true;
                AiCore.MoveBotTowardPosition(ai, soldier, spreadDest, 0f, 3.2f);
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static bool CanCrewRemountVehicleNow(
            Soldier soldier,
            Squad sq,
            Vehicle veh,
            Vector3 myPos,
            float maxRadiusSq,
            bool allowUnoccupiedVehicle)
        {
            if (soldier == null || soldier.Pointer == IntPtr.Zero ||
                veh == null || veh.Pointer == IntPtr.Zero || veh.transform == null)
            {
                return false;
            }

            if (veh.IsLocked() ||
                veh.IsDisabled() ||
                veh.IsCoverDestroyed() ||
                veh.IsAirVehicle() ||
                veh.IsTransportVehicle())
            {
                return false;
            }

            MovableVehicle mov = veh.TryCast<MovableVehicle>();
            if (mov == null)
                return false;

            AiCore.VehicleFastHandles candVh = AiCore.GetOrCreateVehicleHandles(veh);
            if (candVh != null && candVh.CrewRetreatedFrom)
                return false;

            if (AiCore.IsVehicleHullDoomed(veh, mov))
                return false;

            if ((veh.transform.position - myPos).sqrMagnitude > maxRadiusSq)
                return false;

            string myFaction = soldier.faction;
            string vf = GetVehicleCrewFaction(veh);
            if (!string.IsNullOrEmpty(vf) && vf != "Civilian" && vf != myFaction)
                return false;

            Squad insideSq = veh.GetSquadInside();
            bool hasInsideSq = insideSq != null && insideSq.Pointer != IntPtr.Zero;
            if (hasInsideSq)
            {
                if (sq == null || insideSq.Pointer != sq.Pointer)
                    return false;
            }
            else if (!allowUnoccupiedVehicle)
            {
                return false;
            }

            bool allowAnySeat = hasInsideSq || (sq != null && AiCore.HasAnyHumanPlayerInSquad(sq));
            bool hasFreeSeat = false;
            if (veh.seats != null)
            {
                int sCount = veh.seats.Length;
                for (int s = 0; s < sCount; s++)
                {
                    Seats seat = veh.seats[s];
                    if (seat != null && seat.unitSet == null &&
                        (allowAnySeat || AiCore.IsDriverSeatIndex(veh, s) || seat.hasTurret))
                    {
                        hasFreeSeat = true;
                        break;
                    }
                }
            }
            if (!hasFreeSeat)
                return false;

            bool canBeRepaired = veh.CanBeRepaired();
            if (canBeRepaired)
            {
                bool squadHasLiveMechWithTools = false;
                if (sq != null && sq.units != null)
                {
                    var uList = sq.units;
                    int uCnt = uList.Count;
                    for (int uIdx = 0; uIdx < uCnt; uIdx++)
                    {
                        Soldier mu = uList[uIdx];
                        if (mu != null && mu.Pointer != IntPtr.Zero && mu.IsAlive && !mu.IsInjured && !mu.HasSurrended() && mu.GetRepairTools() != null)
                        {
                            squadHasLiveMechWithTools = true;
                            break;
                        }
                    }
                }

                bool isMobilityDead = mov.GetPercentageDamageFor(VehicleInternalPart.tracks) <= 0.05f ||
                                      mov.GetPercentageDamageFor(VehicleInternalPart.engine) <= 0.05f;
                Turret mt = veh.GetMainTurret(false);
                bool hasUsableTurretWeapon = mt != null && mt.WeaponsCount() > 0 && HasAnyEmplacementTurretAmmo(veh, mt);
                if (!VehicleAndTurretPolicy.ShouldCrewRemountDamagedVehicle(
                        canBeRepaired: true,
                        squadHasLiveMechWithTools,
                        isHullDoomed: false,
                        isMobilityDead,
                        hasUsableTurretWeapon))
                {
                    return false;
                }
            }

            return true;
        }

        internal static bool TryFindOperableSquadVehicleToReboard(
            Soldier soldier,
            Squad sq,
            AiCore.SoldierFastHandles h,
            Vector3 myPos,
            float maxRadius,
            float now,
            out Vehicle operableVeh)
        {
            operableVeh = null;
            if (soldier == null || soldier.Pointer == IntPtr.Zero ||
                sq == null || sq.Pointer == IntPtr.Zero ||
                soldier.IsOnVehicle() || IsSquadOnRetreatTask(sq))
            {
                return false;
            }

            float maxRadiusSq = maxRadius * maxRadius;

            // Priority 1: Vehicle this soldier most recently repaired
            if (h != null && h.Goap.LastRepairVehiclePtr != IntPtr.Zero && now < h.Goap.LastRepairReboardUntil)
            {
                if (AiCore.TryGetVehicleHandles(h.Goap.LastRepairVehiclePtr, out AiCore.VehicleFastHandles lvh) &&
                    lvh != null &&
                    AiCore.IsUnityAlive(lvh.Ref) &&
                    CanCrewRemountVehicleNow(soldier, sq, lvh.Ref, myPos, maxRadiusSq, allowUnoccupiedVehicle: true))
                {
                    operableVeh = lvh.Ref;
                    return true;
                }
            }

            // Priority 2: Vehicle currently occupied by any living squadmate (including human Tank Commander)
            var units = sq.units;
            if (units != null)
            {
                int uCount = units.Count;
                for (int i = 0; i < uCount; i++)
                {
                    Soldier mate = units[i];
                    if (mate == null || mate.Pointer == IntPtr.Zero || mate.Pointer == soldier.Pointer || !mate.IsAlive || !mate.IsOnVehicle())
                        continue;

                    Vehicle mateVeh = mate.GetCurrentVehicle();
                    if (AiCore.IsUnityAlive(mateVeh) &&
                        CanCrewRemountVehicleNow(soldier, sq, mateVeh, myPos, maxRadiusSq, allowUnoccupiedVehicle: false))
                    {
                        operableVeh = mateVeh;
                        return true;
                    }
                }
            }

            // Priority 3: Nearest operable crew vehicle for AI-only vehicle crew squads
            if (!AiCore.HasAnyHumanPlayerInSquad(sq) && AiCore.IsTrueVehicleCrewSquad(sq))
            {
                var allVehicles = Vehicle.allVehicles;
                if (allVehicles != null)
                {
                    float bestDistSq = maxRadiusSq;
                    Vehicle bestVeh = null;
                    int vCount = allVehicles.Count;
                    for (int i = 0; i < vCount; i++)
                    {
                        Vehicle veh = allVehicles[i];
                        if (veh == null || veh.Pointer == IntPtr.Zero || veh.transform == null)
                            continue;
                        if (AiCore.IsAnyHumanPlayerInsideVehicle(veh))
                            continue;
                        if (!CanCrewRemountVehicleNow(soldier, sq, veh, myPos, bestDistSq, allowUnoccupiedVehicle: true))
                            continue;

                        float dSq = (veh.transform.position - myPos).sqrMagnitude;
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            bestVeh = veh;
                        }
                    }

                    if (bestVeh != null)
                    {
                        operableVeh = bestVeh;
                        return true;
                    }
                }
            }

            return false;
        }

        internal static bool TryRemountSpecificCrewVehicle(
            SoldierAI ai,
            Soldier soldier,
            Squad sq,
            Vehicle targetVeh,
            Vector3 myPos)
        {
            if (ai == null || soldier == null || soldier.Pointer == IntPtr.Zero ||
                targetVeh == null || targetVeh.Pointer == IntPtr.Zero || targetVeh.transform == null ||
                soldier.IsOnVehicle())
            {
                return false;
            }

            if (soldier.targetDestination != null && soldier.targetDestination.TryCast<VehicleRepairTask>() != null)
                return false;

            float now = Time.time;
            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(soldier);
            bool locallyOwned = AiCore.IsLocallyOwnedBot(soldier);
            if (h != null && now < h.Goap.RemountCooldownUntil)
            {
                if (locallyOwned && (soldier.VehicleToOperate() != null || soldier.IsReachingVehicleToMount()))
                {
                    soldier.CoverPosition(null);
                    AiCore.InvalidateTargetDestinationCache(soldier);
                }
                return false;
            }

            if (h != null)
            {
                bool justRepaired = h.Goap.LastRepairVehiclePtr == targetVeh.Pointer && now < h.Goap.LastRepairReboardUntil;
                bool isNewRemountTarget = h.Goap.RemountTargetVehiclePtr != targetVeh.Pointer;
                if (isNewRemountTarget ||
                    (justRepaired && now - h.Goap.RemountAttemptStartedAt > 12.0f) ||
                    now - h.Goap.RemountAttemptStartedAt > 20.0f)
                {
                    if (isNewRemountTarget && VisionConfig.DebugLogging.Value)
                    {
                        Vector3 tvPos = targetVeh.transform.position;
                        AiCore.LogDebug("CrewReboard", $"{soldier.faction} crewman approaching '{targetVeh.name}' perimeter to remount ({AiCore.VecDist(in myPos, in tvPos):F1}m).", 2.0f);
                    }
                    h.Goap.RemountTargetVehiclePtr = targetVeh.Pointer;
                    h.Goap.RemountAttemptStartedAt = now;
                }
                else if (now - h.Goap.RemountAttemptStartedAt > 14.0f)
                {
                    h.Goap.RemountCooldownUntil = now + 12.0f;
                    h.Goap.RemountTargetVehiclePtr = IntPtr.Zero;
                    if (locallyOwned)
                    {
                        soldier.CoverPosition(null);
                        AiCore.InvalidateTargetDestinationCache(soldier);
                    }
                    return false;
                }
            }

            if (locallyOwned && IsSoldierNearVehicleHullObb(targetVeh, myPos, 3.6f, 3.2f))
            {
                if (TryImmediateCrewReboard(targetVeh, soldier))
                    return true;
            }

            AiCore.VehicleFastHandles vehH = AiCore.GetOrCreateVehicleHandles(targetVeh);
            if (vehH != null)
            {
                if (vehH.BoardingWaitUntil < now + 6.0f)
                    vehH.BoardingWaitUntil = now + 6.0f;
                VehicleMotionArbiter.TryAcquire(ref vehH.MotionLease, VehicleMotionPriority.BoardingWait, now, 6.0f);
            }

            if (h != null)
            {
                SoldierOrderArbiter.TryAcquire(
                    ref h.OrderLease,
                    SoldierOrderPriority.VehicleRepairOrReboard,
                    "tank_reboard",
                    now,
                    14.0f);
            }

            if (soldier.targetDestination == null || soldier.targetDestination.Pointer != targetVeh.Pointer)
                AiCore.AssignBotCoverOrDestination(ai, soldier, targetVeh.Cast<AiDestination>());

            Vector3 approachPos = GetShelteredRepairPosition(targetVeh, soldier, out _);
            if (AiCore.TryNormalizeFootSpawnPoint(approachPos, out Vector3 groundedApproach))
                approachPos = groundedApproach;

            AiCore.MoveBotTowardPosition(ai, soldier, approachPos, 0f, 1.0f);
            return true;
        }

        private static bool TryRemountNearbyOperableCrewVehicle(
            SoldierAI ai,
            Soldier soldier,
            Squad sq,
            Vector3 myPos,
            float maxRadius)
        {
            if (ai == null || soldier == null || soldier.IsOnVehicle())
                return false;

            if (soldier.targetDestination != null && soldier.targetDestination.TryCast<VehicleRepairTask>() != null)
                return false;

            float now = Time.time;
            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(soldier);
            bool locallyOwned = AiCore.IsLocallyOwnedBot(soldier);
            if (h != null && now < h.Goap.RemountCooldownUntil)
            {
                if (locallyOwned && (soldier.VehicleToOperate() != null || soldier.IsReachingVehicleToMount()))
                {
                    soldier.CoverPosition(null);
                    AiCore.InvalidateTargetDestinationCache(soldier);
                }
                return false;
            }

            if (!TryFindOperableSquadVehicleToReboard(soldier, sq, h, myPos, maxRadius, now, out Vehicle bestVeh))
                return false;

            return TryRemountSpecificCrewVehicle(ai, soldier, sq, bestVeh, myPos);
        }

        internal static bool TryDirectRevivedCrewBackToVehicle(Soldier soldier, AiCore.SoldierFastHandles h, float now)
        {
            if (soldier == null || h == null || !AiCore.IsUnityAlive(soldier) || !soldier.IsAlive || soldier.IsInjured || soldier.HasSurrended())
                return false;

            if (soldier.IsOnVehicle() || AiCore.IsAnyHumanPlayerSoldier(h) || !AiCore.IsLocallyOwnedBot(soldier))
            {
                h.Goap.RevivedReturnVehicle = null;
                h.Goap.RevivedReturnUntil = 0f;
                return false;
            }

            Vehicle veh = h.Goap.RevivedReturnVehicle;
            if (now >= h.Goap.RevivedReturnUntil ||
                veh == null ||
                veh.Pointer == IntPtr.Zero ||
                !AiCore.IsUnityAlive(veh) ||
                veh.transform == null ||
                soldier.transform == null)
            {
                h.Goap.RevivedReturnVehicle = null;
                h.Goap.RevivedReturnUntil = 0f;
                return false;
            }

            Squad sq = soldier.joinedSquad;
            bool isPilotSquad = sq != null && AiCore.IsConfirmedPlaneCrewSquad(sq);
            AiCore.VehicleFastHandles vh = AiCore.GetOrCreateVehicleHandles(veh);
            bool vehOperable = !veh.IsLocked() && !veh.IsDisabled() && !veh.IsCoverDestroyed();
            bool vehCombatNonTransport = !veh.IsAirVehicle() && !veh.IsTransportVehicle() && veh.TryCast<MovableVehicle>() != null;
            bool hasFreeCombatSeat = false;
            if (veh.seats != null)
            {
                int sCount = veh.seats.Length;
                for (int s = 0; s < sCount; s++)
                {
                    Seats seat = veh.seats[s];
                    if (seat != null && seat.unitSet == null && (AiCore.IsDriverSeatIndex(veh, s) || seat.hasTurret))
                    {
                        hasFreeCombatSeat = true;
                        break;
                    }
                }
            }

            Squad insideSq = veh.GetSquadInside();
            bool sameOrEmptySquadInside = insideSq == null || insideSq.Pointer == IntPtr.Zero || (sq != null && insideSq.Pointer == sq.Pointer);
            string vf = GetVehicleCrewFaction(veh);
            bool friendlyOrEmptyFaction = string.IsNullOrEmpty(vf) || vf == "Civilian" || vf == soldier.faction;
            bool mySqIsPlayerSquad = sq != null && AiCore.HasAnyHumanPlayerInSquad(sq);
            bool vehOccupiedByHuman = AiCore.IsAnyHumanPlayerInsideVehicle(veh);
            Vector3 myPos = soldier.transform.position;
            float dist = Vector3.Distance(myPos, veh.transform.position);

            if (!VehicleCrewSeatPolicy.ShouldRevivedCrewReturnToVehicle(
                    vehOperable,
                    vehCombatNonTransport,
                    vh != null && vh.CrewRetreatedFrom,
                    hasFreeCombatSeat,
                    dist,
                    sameOrEmptySquadInside,
                    friendlyOrEmptyFaction,
                    vehOccupiedByHuman,
                    mySqIsPlayerSquad,
                    isPilotSquad,
                    85.0f))
            {
                h.Goap.RevivedReturnVehicle = null;
                h.Goap.RevivedReturnUntil = 0f;
                return false;
            }

            SoldierAI ai = h.Ai != null && AiCore.IsUnityNativePtrAlive(h.AiPtr) ? h.Ai : soldier.GetComponent<SoldierAI>();
            if (ai == null)
                return false;

            return TryRemountNearbyOperableCrewVehicle(ai, soldier, sq, myPos, 85.0f);
        }

        private static bool ShouldBailedCrewRetreatOverJoinSquad(Soldier soldier, Squad sq, Vector3 myPos)
        {
            bool isPilot = (sq != null && AiCore.IsConfirmedPlaneCrewSquad(sq));
            SoldierPersonality pers = GetPersonality(soldier);
            if (!isPilot)
            {
                isPilot = pers == SoldierPersonality.Pilot_Ace ||
                          pers == SoldierPersonality.Pilot_Daredevil ||
                          pers == SoldierPersonality.Pilot_Disciplined;
            }

            bool optInScavengeAndFight = VisionConfig.BailedCrewScavengeAndFight != null &&
                                         VisionConfig.BailedCrewScavengeAndFight.Value;
            bool isAggressiveCrew = pers == SoldierPersonality.TankCrew_Brawler ||
                                    pers == SoldierPersonality.LightCrew_Outrider ||
                                    pers == SoldierPersonality.LightCrew_Escort;
            bool stayAndFight = VehicleCrewSeatPolicy.ShouldGroundedTankCrewStayAndFight(
                optInScavengeAndFight,
                isPilot,
                IsSquadOnRetreatTask(sq),
                HasNearbyOpenFriendlyInfantrySquad(sq, soldier.faction, myPos, 85.0f),
                HasRealPrimaryWithAmmo(soldier) || ShouldGroundedTankCrewStayAndJoinInfantry(sq, soldier.faction, myPos),
                isAggressiveCrew);
            return !stayAndFight;
        }

        internal static bool HasDismountedMemberWithinDistance(Squad sq, Transform fromTr, float maxDistMeters)
        {
            if (sq == null || fromTr == null || sq.units == null)
                return false;

            Vector3 fromPos = fromTr.position;
            float maxDistSq = maxDistMeters * maxDistMeters;
            var units = sq.units;
            int cnt = units.Count;
            for (int i = 0; i < cnt; i++)
            {
                Soldier u = units[i];
                if (u == null || !u.IsAlive || u.IsInjured || u.HasSurrended() || u.IsOnVehicle() || u.transform == null)
                    continue;
                if ((u.transform.position - fromPos).sqrMagnitude <= maxDistSq)
                    return true;
            }
            return false;
        }

        private static bool TryFindNearestDismountedMemberPos(
            Squad sq,
            Vector3 fromPos,
            out Vector3 memberPos,
            out float bestDistSq,
            out bool hasMemberOnCombatVehicle)
        {
            memberPos = fromPos;
            bestDistSq = float.MaxValue;
            hasMemberOnCombatVehicle = false;
            if (sq == null || sq.units == null)
                return false;

            var units = sq.units;
            int cnt = units.Count;
            bool found = false;
            for (int i = 0; i < cnt; i++)
            {
                Soldier u = units[i];
                if (u == null || u.IsDead || !u.IsAlive || u.HasSurrended())
                    continue;

                if (u.IsOnVehicle())
                {
                    Vehicle veh = u.GetCurrentVehicle();
                    if (veh != null && veh.Pointer != IntPtr.Zero && !veh.IsTransportVehicle())
                        hasMemberOnCombatVehicle = true;
                    continue;
                }

                if (u.IsInjured || u.transform == null)
                    continue;

                Vector3 p = u.transform.position;
                float dSq = (p - fromPos).sqrMagnitude;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    memberPos = p;
                    found = true;
                }
            }
            return found;
        }

        internal static bool TryLinkUpOrJoinFriendlySquad(
            SoldierAI ai,
            Soldier self,
            Vector3 myPos,
            float maxRadius,
            out Vector3 activeMoveDest)
        {
            activeMoveDest = myPos;
            AiCore.EnsureWorldSnapshot();
            int sqCount = AiCore.WorldSquadCount;
            if (sqCount == 0 || self == null || self.Pointer == IntPtr.Zero)
                return false;

            float bestSq = maxRadius * maxRadius;
            Squad bestSquad = null;
            Vector3 anchorPos = Vector3.zero;
            string myFaction = self.faction;
            IntPtr mySqPtr = self.joinedSquad != null ? self.joinedSquad.Pointer : IntPtr.Zero;
            bool selfIsPlayer = AiCore.IsAnyHumanPlayerSoldier(self);

            var squads = AiCore.WorldSquads;
            for (int i = 0; i < sqCount; i++)
            {
                ref AiCore.SquadSnapshot other = ref squads[i];
                if (!other.LeaderIsAlive || other.Ptr == mySqPtr || other.IsVehicleCrew || other.Faction != myFaction)
                    continue;
                if (other.UnitCount >= 10)
                    continue;
                // Allow lone AI stragglers to reinforce depleted (< 8) player squads too!
                if (!selfIsPlayer && other.IsPlayerInSquad && other.UnitCount >= 8)
                    continue;

                Vector3 candPos = other.RefPos;
                float dSq;
                if (other.LeaderOnVehicle)
                {
                    if (!TryFindNearestDismountedMemberPos(other.Ref, myPos, out candPos, out dSq, out bool onCombatVeh) || onCombatVeh)
                        continue;
                }
                else
                {
                    dSq = (candPos - myPos).sqrMagnitude;
                }

                if (dSq < bestSq)
                {
                    bestSq = dSq;
                    bestSquad = other.Ref;
                    anchorPos = candPos;
                }
            }

            if (bestSquad == null || ai == null)
                return false;

            // Vanilla Squad.UpdateSquadData (0x18080C561) skips merging any squad with isOpenForJoiners == false
            // (including vehicle crews and transport-spawned squads!). Handle both grounded tank crews and
            // cross-origin transport<->foot lone-survivor merges cleanly under Co-op ownership.
            Squad curSq = self.joinedSquad;
            Soldier targetLeader = bestSquad.Leader;
            if (!selfIsPlayer &&
                bestSq <= 10.0f * 10.0f &&
                AiCore.IsLocallyOwnedBot(self) &&
                !AiCore.IsSoldierInVehicleOrTransition(self) &&
                curSq != null &&
                !AiCore.HasAnyHumanPlayerInSquad(curSq) &&
                !AiCore.IsSquadOwnedOrOccupiedByRemoteHuman(curSq) &&
                !AiCore.IsConfirmedPlaneCrewSquad(curSq) &&
                !IsSquadOnRetreatTask(curSq) &&
                targetLeader != null &&
                targetLeader.IsAlive &&
                !targetLeader.IsInjured &&
                !targetLeader.HasSurrended())
            {
                bool curIsTrueCrew = AiCore.IsTrueVehicleCrewSquad(curSq);
                bool canTankCrewMerge = curIsTrueCrew &&
                                        bestSquad.isOpenForJoiners &&
                                        !targetLeader.IsOnVehicle();
                bool canTransportInfantryMerge = false;
                if (!canTankCrewMerge && !curIsTrueCrew && !ModCompat.IsAcmActive())
                {
                    bool targetHasCombatVeh = false;
                    bool hasDismountedInRange = TryFindNearestDismountedMemberPos(bestSquad, myPos, out _, out float dmDistSq, out targetHasCombatVeh) &&
                                                dmDistSq <= 10.0f * 10.0f;
                    int srcLiving = 0;
                    if (curSq.units != null)
                    {
                        for (int u = 0; u < curSq.units.Count; u++)
                        {
                            Soldier m = curSq.units[u];
                            if (m != null && !m.IsDead && (m.IsAlive || m.IsInjured) && !m.HasSurrended())
                                srcLiving++;
                        }
                    }
                    canTransportInfantryMerge = VehicleCrewSeatPolicy.ShouldAllowCrossOriginInfantrySquadMerge(
                        sourceIsTrueVehicleCrew: false,
                        targetIsTrueVehicleCrew: AiCore.IsTrueVehicleCrewSquad(bestSquad),
                        sourceOpenForJoiners: curSq.isOpenForJoiners,
                        targetOpenForJoiners: bestSquad.isOpenForJoiners,
                        sourceLivingCount: srcLiving,
                        targetUnitCount: bestSquad.units != null ? bestSquad.units.Count : 0,
                        joinerIsHumanPlayer: false,
                        targetHasHumanPlayer: AiCore.HasAnyHumanPlayerInSquad(bestSquad),
                        hasDismountedTargetMemberInRange: hasDismountedInRange,
                        targetHasMemberOnCombatVehicle: targetHasCombatVeh);
                }

                if ((canTankCrewMerge || canTransportInfantryMerge) &&
                    (!Photon.Pun.PhotonNetwork.InRoom || AiCore.TryConsumeBotRpcBudget(0.40f)))
                {
                    bestSquad.Join(self);
                    if (VisionConfig.DebugLogging.Value)
                    {
                        AiCore.LogDebug(
                            canTankCrewMerge ? "CrewBailout" : "TransportMerge",
                            $"{self.faction} lone survivor merged into friendly squad '{bestSquad.squadName}'.");
                    }
                    activeMoveDest = anchorPos;
                    return true;
                }
            }

            // Steer lone AI stragglers/survivors directly toward the friendly anchor;
            // once within 10m, vanilla Squad.UpdateSquadData or cross-origin merge handles Squad.Join & SyncSquad RPC.
            activeMoveDest = anchorPos;
            AiCore.MoveBotTowardPosition(ai, self, anchorPos, 3.5f, 3.0f);
            return true;
        }

        internal static void SyncBotOrdersOnSquadJoin(Squad newSquad, Soldier soldier)
        {
            if (newSquad == null || newSquad.Pointer == IntPtr.Zero || soldier == null || soldier.Pointer == IntPtr.Zero)
                return;

            AiCore.SoldierFastHandles h = AiCore.GetOrCreateSoldierHandles(soldier);
            if (h == null ||
                !AiCore.IsLocallyOwnedBot(h) ||
                AiCore.IsSoldierInVehicleOrTransition(soldier) ||
                soldier.IsDead ||
                !soldier.IsAlive ||
                soldier.IsInjured ||
                soldier.HasSurrended())
            {
                return;
            }

            SoldierAI ai = h.Ai;
            if (ReferenceEquals(ai, null) || ai == null || ai.Pointer == IntPtr.Zero)
                return;

            AiCore.CachedDestKind curKind = AiCore.ResolveTargetDestination(h);
            if (curKind == AiCore.CachedDestKind.MedicHeal || curKind == AiCore.CachedDestKind.VehicleRepair)
                return;

            h.Goap.Plan = default;
            h.Emergent.NextPlanTime = 0f;
            h.Stance.LocalCoverProtectedUntil = 0f;
            h.Stance.CoverSettledUntil = 0f;
            h.Stance.SettledCoverPtr = IntPtr.Zero;
            h.Stance.NextLocalCoverSeekTime = 0f;
            h.Stance.StealthCrouchUntil = 0f;
            if (h.MoveOverride.Kind != AiCore.BotMoveOverrideKind.GrenadeReflex &&
                h.MoveOverride.Kind != AiCore.BotMoveOverrideKind.VehicleEvade)
            {
                h.MoveOverride = default;
            }

            if (soldier.HasDestinationAssigned || AiCore.GetRawTargetDestinationPtr(soldier) != IntPtr.Zero)
            {
                soldier.targetDestination = null;
                AiCore.InvalidateTargetDestinationCache(soldier);
            }

            if (newSquad.order == Order.follow)
            {
                Soldier leader = newSquad.Leader;
                if (leader != null && leader.Pointer != IntPtr.Zero && leader.Pointer != soldier.Pointer && leader.IsAlive)
                {
                    Vector3 leaderPos = AiCore.TryGetSoldierHandles(leader.Pointer, out AiCore.SoldierFastHandles lh) && lh.Tr != null
                        ? lh.Tr.position
                        : (leader.transform != null ? leader.transform.position : Vector3.zero);
                    if (leaderPos.sqrMagnitude > 0.01f)
                    {
                        ai.moveDirectlyToward_end = 0f;
                        AiCore.ResetBotPathLockout(ai);
                        ai.MoveDestination = leaderPos;
                        ai.UpdatePath();
                    }
                }
            }
            else
            {
                Vector3 orderPos = newSquad.moveOrderPosition;
                if (orderPos.sqrMagnitude <= 1.0f && newSquad.currentTask != null)
                    orderPos = newSquad.currentTask.GetTaskDestination();

                if (orderPos.sqrMagnitude > 1.0f)
                {
                    float orderRadius = Mathf.Clamp(newSquad.moveOrderRadius > 1.0f ? newSquad.moveOrderRadius : 12.0f, 6.0f, 45.0f);
                    AiDestination newDest = soldier.GetDestinationInPosition(orderPos, orderRadius, null, false, newSquad.MoveOrderBoxTask);
                    if (!ReferenceEquals(newDest, null) && newDest != null && newDest.Pointer != IntPtr.Zero)
                    {
                        AiCore.AssignBotCoverOrDestination(ai, soldier, newDest, requestImmediatePath: true);
                    }
                    else
                    {
                        ai.moveDirectlyToward_end = 0f;
                        AiCore.ResetBotPathLockout(ai);
                        ai.MoveDestination = orderPos;
                        ai.UpdatePath();
                    }
                }
            }
        }

        private static float _nextLonePlayerRejoinCheckTime;
        private static float _nextCrossOriginMergeCheckTime;
        private static readonly HashSet<IntPtr> _hadMultiMemberPlayerSquads = new HashSet<IntPtr>();
        internal static readonly Dictionary<IntPtr, IntPtr> _warnedWipedSquadByPlayerSoldier = new Dictionary<IntPtr, IntPtr>(8);

        public static void UpdateLonePlayerSquadStatusAndRejoin()
        {
            if (!VisionConfig.EnableMod.Value || Time.timeScale <= 0.01f)
                return;

            float now = Time.time;
            if (now >= _nextCrossOriginMergeCheckTime || (_nextCrossOriginMergeCheckTime - now) > 5.0f)
            {
                _nextCrossOriginMergeCheckTime = now + 1.0f;
                if (!ModCompat.IsAcmActive())
                    UpdateCrossOriginTransportSquadMerges();
            }

            if (now < _nextLonePlayerRejoinCheckTime && (_nextLonePlayerRejoinCheckTime - now) <= 5.0f)
                return;

            _nextLonePlayerRejoinCheckTime = now + 0.25f;
            if (_hadMultiMemberPlayerSquads.Count > 128)
                _hadMultiMemberPlayerSquads.Clear();
            if (_warnedWipedSquadByPlayerSoldier.Count > 32)
                _warnedWipedSquadByPlayerSoldier.Clear();

            // 1. Local Player
            Soldier localPlayer = Soldier.CurrentControlledSoldierOrNull();
            if (localPlayer != null && localPlayer.Pointer != IntPtr.Zero && localPlayer.IsAlive)
            {
                EvaluateSingleHumanLoneSurvivor(localPlayer, isLocalPlayer: true, remoteVanillaOwner: null);
            }

            // 2. Remote Unmodded Co-op Players (Host-Assist)
            if (AiCore.IsInMultiplayerRoom() && AiCore.IsMasterClient())
            {
                AiCore.EnsureWorldSnapshot();
                var wSoldiers = AiCore.WorldSoldiers;
                int wCount = AiCore.WorldSoldierCount;
                IntPtr localPtr = localPlayer != null ? localPlayer.Pointer : IntPtr.Zero;
                for (int i = 0; i < wCount; i++)
                {
                    ref AiCore.SoldierSnapshot sSnap = ref wSoldiers[i];
                    if (!sSnap.IsPlayer || sSnap.Ptr == IntPtr.Zero || sSnap.Ptr == localPtr || sSnap.IsOnVehicle || sSnap.Ref == null)
                        continue;

                    SyncSoldier syn = sSnap.Ref.soldierSyncher;
                    if (syn == null || syn.OwnSyncher)
                        continue;

                    Photon.Realtime.Player owner = syn.Controller ?? syn.Owner;
                    if (owner == null || owner.IsLocal || AiCore.IsPhotonPlayerConfirmedModded(owner))
                        continue;

                    EvaluateSingleHumanLoneSurvivor(sSnap.Ref, isLocalPlayer: false, remoteVanillaOwner: owner);
                }
            }
        }

        private static void EvaluateSingleHumanLoneSurvivor(
            Soldier player,
            bool isLocalPlayer,
            Photon.Realtime.Player remoteVanillaOwner)
        {
            if (player == null || !player.IsAlive || player.IsOnVehicle() || player.HasSurrended() || player.transform == null)
                return;

            Squad sq = player.joinedSquad;
            if (sq == null || sq.Pointer == IntPtr.Zero || AiCore.IsTrueVehicleCrewSquad(sq))
                return;

            int activeOrDownedCount = 0;
            var units = sq.units;
            if (units != null)
            {
                int uTotal = units.Count;
                for (int i = 0; i < uTotal; i++)
                {
                    Soldier u = units[i];
                    if (u != null && !u.IsDead && (u.IsAlive || u.IsInjured) && !u.HasSurrended())
                        activeOrDownedCount++;
                }
            }

            if (activeOrDownedCount >= 2)
            {
                _hadMultiMemberPlayerSquads.Add(sq.Pointer);
                return;
            }

            if (activeOrDownedCount != 1 || !_hadMultiMemberPlayerSquads.Contains(sq.Pointer))
                return;

            IntPtr oldSqPtr = sq.Pointer;
            if (_warnedWipedSquadByPlayerSoldier.TryGetValue(player.Pointer, out IntPtr warnedSq) && warnedSq == oldSqPtr)
                return;

            _warnedWipedSquadByPlayerSoldier[player.Pointer] = oldSqPtr;
            Vector3 pPos = player.transform.position;
            bool hasNearSq = TryFindNearestOpenFriendlyFootSquad(player.faction, oldSqPtr, pPos, out Squad nearSq, out Vector3 nearLeaderPos);

            string warnMsg;
            if (player.HasRadio() && hasNearSq)
            {
                string callsign = AiCore.FormatSquadPhoneticCallsign(nearSq);
                string bearing = AiCore.FormatRelativeBearingAndDistance(pPos, nearLeaderPos);
                warnMsg = $"Field Radio: Squad wiped out \u2014 {callsign} Leader is {bearing}, approach to rejoin";
            }
            else
            {
                warnMsg = "Your squad was wiped out \u2014 approach a friendly squad leader to rejoin";
            }

            if (isLocalPlayer)
            {
                AiCore.ShowPlayerOrderOrRadioNotification(warnMsg);
            }
            else if (remoteVanillaOwner != null)
            {
                AiCore.SendTargetedVanillaChatMessage(remoteVanillaOwner, warnMsg, minPlayerInterval: 10.0f);
            }
        }

        private static void UpdateCrossOriginTransportSquadMerges()
        {
            AiCore.EnsureWorldSnapshot();
            int sqCount = AiCore.WorldSquadCount;
            if (sqCount < 2)
                return;

            var squads = AiCore.WorldSquads;
            bool inRoom = Photon.Pun.PhotonNetwork.InRoom;
            for (int i = 0; i < sqCount; i++)
            {
                ref AiCore.SquadSnapshot srcSnap = ref squads[i];
                if (srcSnap.IsVehicleCrew || srcSnap.Ptr == IntPtr.Zero || srcSnap.Ref == null)
                    continue;

                Squad srcSq = srcSnap.Ref;
                if (!srcSq.fullySpawned || srcSq.units == null)
                    continue;

                int livingCount = 0;
                Soldier candidate = null;
                var srcUnits = srcSq.units;
                int srcTotal = srcUnits.Count;
                for (int u = 0; u < srcTotal; u++)
                {
                    Soldier m = srcUnits[u];
                    if (m != null && !m.IsDead && (m.IsAlive || m.IsInjured) && !m.HasSurrended())
                    {
                        livingCount++;
                        candidate = m;
                    }
                }

                if (livingCount != 1 || candidate == null || candidate.Pointer == IntPtr.Zero)
                    continue;
                if (!candidate.IsAlive || candidate.IsInjured || candidate.HasSurrended() ||
                    AiCore.IsSoldierInVehicleOrTransition(candidate) || candidate.transform == null)
                    continue;

                bool joinerIsHuman = AiCore.IsAnyHumanPlayerSoldier(candidate);
                if (inRoom)
                {
                    if (joinerIsHuman)
                    {
                        SyncSoldier syn = candidate.soldierSyncher;
                        if (syn == null || !syn.OwnSyncher)
                            continue;
                    }
                    else if (!AiCore.IsLocallyOwnedBot(candidate))
                    {
                        continue;
                    }
                }
                else if (!joinerIsHuman && !AiCore.IsLocallyOwnedBot(candidate))
                {
                    continue;
                }

                string srcFac = candidate.faction;
                if (string.IsNullOrEmpty(srcFac))
                    continue;

                Vector3 candPos = candidate.transform.position;
                Squad bestTarget = null;
                float bestDistSq = 10.0f * 10.0f;

                for (int j = 0; j < sqCount; j++)
                {
                    if (j == i)
                        continue;
                    ref AiCore.SquadSnapshot tgtSnap = ref squads[j];
                    if (tgtSnap.IsVehicleCrew || tgtSnap.Ptr == IntPtr.Zero || tgtSnap.Ptr == srcSnap.Ptr || tgtSnap.Ref == null)
                        continue;
                    if (tgtSnap.UnitCount <= 0 || tgtSnap.UnitCount >= 10 || !AiCore.AreSameSideFactions(srcFac, tgtSnap.Faction))
                        continue;
                    Squad tgtSq = tgtSnap.Ref;
                    if (!tgtSq.fullySpawned || tgtSq.units == null)
                        continue;

                    Soldier tgtLeader = tgtSq.Leader;
                    if (tgtLeader == null || !tgtLeader.IsAlive || tgtLeader.IsInjured || tgtLeader.HasSurrended())
                        continue;

                    if (srcSq.isOpenForJoiners && tgtSq.isOpenForJoiners)
                        continue;

                    bool hasDismounted = TryFindNearestDismountedMemberPos(tgtSq, candPos, out _, out float dmDistSq, out bool hasCombatVeh);
                    bool allowed = VehicleCrewSeatPolicy.ShouldAllowCrossOriginInfantrySquadMerge(
                        sourceIsTrueVehicleCrew: false,
                        targetIsTrueVehicleCrew: false,
                        sourceOpenForJoiners: srcSq.isOpenForJoiners,
                        targetOpenForJoiners: tgtSq.isOpenForJoiners,
                        sourceLivingCount: 1,
                        targetUnitCount: tgtSq.units.Count,
                        joinerIsHumanPlayer: joinerIsHuman,
                        targetHasHumanPlayer: tgtSnap.IsPlayerInSquad,
                        hasDismountedTargetMemberInRange: hasDismounted && dmDistSq <= 10.0f * 10.0f,
                        targetHasMemberOnCombatVehicle: hasCombatVeh);

                    if (!allowed || dmDistSq > bestDistSq)
                        continue;

                    bestDistSq = dmDistSq;
                    bestTarget = tgtSq;
                }

                if (bestTarget == null)
                    continue;

                if (inRoom && !joinerIsHuman && !AiCore.TryConsumeBotRpcBudget(0.40f))
                    continue;

                bestTarget.Join(candidate);
                if (VisionConfig.DebugLogging.Value)
                {
                    AiCore.LogDebug(
                        "TransportMerge",
                        $"{srcFac} lone {(joinerIsHuman ? "player" : "soldier")} merged into '{bestTarget.squadName}' ({Mathf.Sqrt(bestDistSq):F1}m).");
                }
            }
        }

        private static bool TryFindNearestOpenFriendlyFootSquad(
            string myFaction,
            IntPtr excludeSqPtr,
            Vector3 fromPos,
            out Squad nearestSquad,
            out Vector3 nearestLeaderPos)
        {
            nearestSquad = null;
            nearestLeaderPos = fromPos;
            if (string.IsNullOrEmpty(myFaction))
                return false;

            AiCore.EnsureWorldSnapshot();
            int sqCount = AiCore.WorldSquadCount;
            var squads = AiCore.WorldSquads;
            float bestDistSq = 450.0f * 450.0f;

            for (int i = 0; i < sqCount; i++)
            {
                ref AiCore.SquadSnapshot other = ref squads[i];
                if (!other.LeaderIsAlive ||
                    other.Ptr == IntPtr.Zero ||
                    other.Ptr == excludeSqPtr ||
                    other.IsVehicleCrew ||
                    other.UnitCount <= 0 ||
                    other.UnitCount >= 10 ||
                    other.Faction != myFaction)
                {
                    continue;
                }

                Vector3 anchorPos = other.RefPos;
                float dSq;
                if (other.LeaderOnVehicle)
                {
                    if (!TryFindNearestDismountedMemberPos(other.Ref, fromPos, out anchorPos, out dSq, out bool onCombatVeh) || onCombatVeh)
                        continue;
                }
                else
                {
                    dSq = (anchorPos - fromPos).sqrMagnitude;
                }

                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    nearestSquad = other.Ref;
                    nearestLeaderPos = anchorPos;
                }
            }

            return nearestSquad != null;
        }
    }
}
