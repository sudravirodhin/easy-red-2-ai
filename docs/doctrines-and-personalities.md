# Faction Doctrines, Battle Atmospheres & Soldier Personalities

This guide has two parts so you can review how armies, maps, and soldiers behave **without needing to read code or formulas**:

* **[Part 1: Plain-English Player Guide](#part-1-plain-english-player-guide)** — How each nation fights, what the `M`-map `Doctrine | Theater` label means, how the 9 theaters change battles, and what soldier personalities do in-game.
* **[Part 2: Programmer & Modder Technical Reference](#part-2-programmer--modder-technical-reference)** — Exact multipliers, thresholds, C# method links, and H.A.R.M. utility weights.

---

## Part 1: Plain-English Player Guide

### Reading the `M`-Map Header (`Doctrine | Theater`)

Every match stacks **two separate layers** on top of each other:

1. **Your Nation's Doctrine (left side of the `|`):** How *your* army fights based on its nationality, era, and unit type.
2. **The Map's Theater Atmosphere (right side: `Theater: ...`):** Battlefield conditions shared across that mission that nudge attackers and defenders according to their role.

For example, playing US Marines on Iwo Jima shows **`US Firepower | Theater: Island Garrison`** — the Marines still fight with US firepower, smoke, and bunker-clearing habits while the island defense pushes Japanese defenders deeper into caves and static guns. Playing the Soviets on *The Vienna Offensive* shows **`Red Army Deep Battle`** rather than German `Schwerpunkt`.

### How All 21 National Doctrines Fight In-Game

*Most Western factions leave unarmed enemy medics alone unless they shoot. Japan, USSR, China, Manchukuo, and Finland — plus ruthless pockets/sieges (`Order No. 227`, `Kessel Pocket`, `Island Garrison`) — treat all enemy personnel as valid targets.*

| Nation / Faction | `M`-Map Doctrine Name | How They Fight In-Game |
| :--- | :--- | :--- |
| **Germany** | `Wehrmacht Schwerpunkt` | Squad leaders and NCOs act on their own even without a working radio. Heavy MG base-of-fire pinning, fast flanking pushes alongside tanks, and steady battlefield weapon scavenging. |
| **United States** | `US Firepower` | Longest radio range in the game, frequent smoke screens, strong buddy rescue, and infantry hold back briefly while friendly HE artillery preps the objective. **USMC, Airborne & Rangers** add tougher suppression grit, heavier grenades, and sharper close-quarters shock. |
| **US 92nd Infantry** | `US Firepower` | Strong radio net with close-range flanking, grenade clearing, steady overwatch, and dedicated buddy rescue. |
| **United Kingdom / England** | `British Combined Push` | Methodical "Bite & Hold" whole-squad pushes anchored tightly to the Squad Leader, backed by heavier garrisons, smoke screens, and steady overwatch fire. |
| **Canada** | `Canadian Assault` | Good Commonwealth radio range paired with aggressive beach/urban flanking, frequent grenades, smoke, and buddy aid. |
| **Australia (AIF)** | `Australian Flanking` | Independent bush and desert flanking even when cut off from radio, tough close-quarters grit, and strong mateship rescue. |
| **New Zealand** | `NZ Shock` | Hard-hitting close assaults and bayonet shock with sharper close-range reflexes and strong comrade recovery. |
| **India** | `Indian Fire-Base` | Disciplined mountain and desert overwatch, proactive static gun staffing, and sturdy objective garrisons. |
| **Gurkha** | `Gurkha CQB` | Fearless close-quarters melee and flanking with sharper close reflexes, stubborn solo ambushes, and active scavenging. *(Never triggers Japanese banzai charges.)* |
| **France** | `French Methodical` | In **1940**, rigid top-down fortified defense with heavy static-gun staffing and dug-in cover grit. In **1943–45 (Free French, FFI & Goumiers)**, automatically shifts to US-style radios, smoke, and independent flanking. |
| **Poland** | `Polish Mobile Defense` | Tenacious mobile defense with stronger leader morale, active weapon scavenging, and dependable comrade rescue. |
| **Greece** | `Greek Mountain Hold` | Stubborn mountain fortification defense, heavy emplacement staffing, and close-quarters counter-charge grit. |
| **USSR (Red Army)** | `Red Army Deep Battle` | Wide pincer flanks, relentless close SMG and grenade pushes, and high casualty tolerance before shifting attacks. **Stalingrad & 1943–45 Guards/Shock/Storm** units gain independent NCO flanking, better radios, and smoke. |
| **Mongolia** | `Mongolian Steppe` | Wide steppe flanking and autonomous recon maneuvers even without a radio link. |
| **China (NRA)** | `NRA Ambush` | Low radio reliance, heavy battlefield scavenging, solo holdouts, and frequent close grenade ambushes. |
| **Japan (IJA / SNLF)** | `IJA Infiltration` *(or `IJA Defense-in-Depth`)* | Early/mid-war uses stealthy bush camouflage, flanking, smoke, and rare night/final-stand desperate charges (no blind daytime open-field banzai). **Late-war 1945 Pacific defenders (Iwo Jima, Peleliu, Okinawa)** switch to **Gen. Kuribayashi Defense-in-Depth**: mass banzai disabled, deep bunker/cave/gun holds, and stubborn attrition. |
| **Manchukuo** | `Manchukuo Guard` | Officer- and radio-dependent garrison auxiliaries that duck for cover early under fire. |
| **Italy** | `Italian Emplacement` | Strongest static-gun and AT staffing in the game, prioritizing enemy MGs and AT crews. Officer-dependent early war; **1943–45 Co-Belligerents & Elites (Folgore, Alpini, Bersaglieri, San Marco)** gain independent flanking, tougher grit, and close grenades. |
| **Romania** | `Romanian Defense` | Heavy static AT/artillery gun staffing and steady defensive overwatch. |
| **Hungary** | `Hungarian Defense` | Tenacious emplacement defense paired with close grenade counter-punches. |
| **Finland** | `Finnish Motti` | Wide *Motti* encirclement flanks, independent forest ambushes, top battlefield scavenging, and strong buddy rescue. |

### How All 9 Theater Atmospheres Play

| `M`-Map Theater Label | Where It Applies | How the Battle Plays Differently |
| :--- | :--- | :--- |
| **`Order No. 227`** | Stalingrad / Volga / Mamayev / Tractor Factory (w/ USSR) | Soviet squads hold far firmer around officers with tougher morale, stronger close grenade/bayonet clearing, and larger garrisons. |
| **`Kessel Pocket`** | Encircled pocket missions (`Gumrak`, `Kessel`, `Budapest Has Fallen`, 1943+ German Stalingrad defense) | Defenders scavenge aggressively, hold fortified strongpoints with heavier static-gun staffing, and refuse to abandon positions easily. |
| **`Urban Fortress`** | Dense cities, streets, factories, citadels, Sihang Warehouse | Both sides hold tighter garrisons and throw more grenades in house-to-house fights, with tighter street flanks. |
| **`Beachhead`** | Normandy beaches, Anzio, Pointe du Hoc, landing missions | Attackers push off the sand under heavier smoke and flanking; defenders man coastal guns and dig into beach overlooks. |
| **`Bastogne`** | Bastogne, Foy, Noville, Marvie, 101st/Airborne siege missions | Defenders dig into tight perimeters with boosted morale, scavenging, and comrade rescue; attackers flank wider under smoke. |
| **`Island Garrison`** | Pacific island/bunker maps with Japan (Kwajalein, Makin, Iwo Jima, etc.) | Defenders man bunkers and static guns deeply; attackers use extra grenades and smoke to clear fortified positions. *(On 1945 Iwo Jima / Peleliu / Okinawa, Kuribayashi defense disables banzai charges.)* |
| **`Mountain Ridge`** | Monte Cassino, Takrouna, steep non-urban ridges and monasteries | Both sides lean harder on smoke screens, overwatch suppression, and taking quick cover along uphill fire lanes. |
| **`Armored Spearhead`** | Stonne, Sedan, Kasserine, Sidi Bou Zid, German Balaton offensives *(Spring Awakening / Konrad)* | Attackers press faster armored flanks and pivot earlier off stalls; defenders man AT guns and overwatch lines heavily. *(Soviet Balaton offensives like Vienna Offensive do not use this tag.)* |
| **`Night Airborne`** | Pegasus Bridge, Ste-Mère-Église, non-Pacific night paradrops | Both sides operate in small autonomous groups with ambushes, aggressive flanking, and close-quarters shock. |

### Soldier Personalities & 15-Minute Veterancy (Plain English)

* **Every soldier rolls a role-based personality at spawn** (shown on your squad roster when enabled), so squadmates don't act like clones:
  * **Squad Leaders:** *Spearhead* (pushes hard, biggest bravery aura), *Tactician* (smart flanks, smoke & cover), *Old Guard* (keeps squads alive and pulls pinned teams out of killzones).
  * **SMGs / Riflemen:** *Shock* & *Breacher* push close and clear rooms with frags; *Skirmisher* fans out wide; *Grenadier* favors rifle/hand grenades; *Cautious* rookies stay ducked longer under fire until combat experience steadies them into *Composed* veterans.
  * **MGs, Snipers & AT:** *Anchor* / *Overwatch* MGs lock down sightlines while *Assault MGs* advance with the squad; *Deadeye* / *Stalker* / *Spotter* snipers trade tighter aim vs. shorter muzzle-flash reveals vs. wider scope awareness; *Tank Hunter* / *Ambusher* / *Demolitionist* AT units stalk armor flanks.
  * **Medics, Tank Crews & Pilots:** *Heroic* / *Combat Medic* / *Triage* medics balance daring smoke rescues vs. staying alive; *Brawler* / *Sniper Crew* / *Support Crew* tanks differ on close-in speed vs. long-range optics vs. infantry support; *Outrider* / *Escort* / *Flak Watch* light/AA crews vary aggression and sky-scan width; *Ace* / *Daredevil* / *Disciplined* pilots differ on dogfight refresh, dive pull-out courage, and bailout discipline.
* **15-Minute Veterancy (No Aimbots):** Surviving soldiers gradually earn promotions (`Private` -> `Corporal` -> `Sergeant` -> `First Sergeant`) over 15 minutes of combat, sped up moderately by kills, revives, firefights, and suppression. Veterans get slightly steadier aim (capped at 20% tighter spread), quicker grenade reactions, and calmer nerves — plus shoulder rank decals update even for unmodded Co-op friends.

---

## Part 2: Programmer & Modder Technical Reference

*Battle Hardened* layers national tactical doctrine, historical battle conditions, individual role personalities, deterministic micro-variance, and survival veterancy on top of the **H.A.R.M. (*Heuristic Action & Risk Model*)** 3-Tier Emergent Decision Engine. HUD header formatting lives in [`CommandAndHqPolicy.GetFactionDoctrineShortLabel`](../src/EasyRed2AI/Logic/CommandAndHqPolicy.cs), `GetBattleAtmosphereTheaterLabel`, and `FormatHqCardHeaderLine`.

```
National Doctrine (21 Factions + Era/Elite + Terrain)
        │
        ▼
Battle Atmosphere Directive (9 Historical Archetypes, +/-10–25% theater bias)
        │
        ▼
Locked Role Personality (10 Roles × 3 Archetypes = 30 Personalities)
        │
        ▼
Deterministic Micro-Variance (Aggression, Caution, Reaction Jitter, Suppression Grit, Pitch)
        │
        ▼
15-Minute Linear Veterancy (Gradual steadiness, crouch/prone poise, comms & cures Cautious skittishness)
```

* **Config toggles (`F6`)**:
  * `EnableFactionNetDoctrines` (Factions, sub-factions, era & terrain modifiers)
  * `EnableBattleAtmosphereDirectives` (9 historical theater directives + spawn `[HQ Dispatch]` chat line)
  * `EnableRolePersonalities` / `EnableInfantryPersonalities` / `EnableVehicleAndPilotPersonalities`
  * `AiIndividualismScale` (`0.0 = Off / Strict Squad 0%`, `0.5 = Disciplined 50%`, `1.0 = Balanced 100%`; gates solo `FlankManeuver` onto real tactical openings and pairs with soft squad-leader tether cover scoring)
  * `InvaderFlagGarrisonMode` (`-1 = Auto [Doctrine]`, `0 = Off`, `1 = 1 Squad`, `2 = 2 Squads` held on captured objectives)
  * `EnableVeteranSystem` (`VeteranFullMaturitySeconds = 900s`, `EnableStartingTourVeterans`, `VeterancyCuresSkittishness`)

---

## 1. The 21 Historical Faction Doctrines

Implemented in [`GetFactionCommandProfile`](../src/EasyRed2AI/Modules/Goap/GoapDefinitionsAndPlanner.cs) and resolved cleanly across Workshop/sub-faction prefixes (e.g., `Germany_Winter` -> `Germany`, `USA_*` -> `UnitedStates`).

### Parameter Key
* **`Radio`** (`RadioRelayRadius`): Range in meters for squad Radioman / vehicle relay propagation.
* **`Decentralized`** (`AllowDisconnectedLocalFlank`): If `true`, cut-off squads without a radio link retain NCO initiative to execute local flanks instead of falling back to cautious autonomous holds/links.
* **`Ambush`** (`PreferAmbushWhenAlone`): Cut-off lone units hold ambush cover instead of breaking contact to merge.
* **`Gyokusai`**: Unlocked **only** for `Japan` (and Pacific Bunker defense) under strict triggers — never routine daytime open-ground banzai charges.
* **`Flank Bias`** (`FlankLateralBias`): Lateral sweep width (`0.72` tighter urban envelopments to `0.90+` wide encirclements; baseline `0.83`).
* **`Garrison`** (`GarrisonSquadRatio`): Fraction of squads held back as objective garrison defenders (baseline `22%`).
* **`Empl.`** (`EmplacementSearchMult`): Weight for seeking and staffing AT/field/AA guns (baseline `1.00x`).
* **`Supp Base`** (`SuppressionThresholdBase`): Base suppression tolerance before flinch/cover pressure climbs (baseline `18`).
* **`Pivot`** (`AttritionPivotThreshold`): Decayed friendly casualties tolerated on a stalled (`< 20%` captured) objective before Team Net pivots squads to a softer objective (baseline `7.5`).
* **Cost Multipliers** (`Suppress`, `Smoke`, `Flank`, `Frag`, `Overwatch`, `Bayonet`, `EmergCov`, `Scavenge`, `BuddyAid`): `< 1.00x` **lowers** H.A.R.M. action cost (= more frequent/eager); `> 1.00x` **raises** cost (= rarer).
* **Theater Medic Rule** (`DoesFactionTargetUnarmedMedics`): By default, Western/Mediterranean factions spare unarmed medics who aren't shooting. `Japan`, `Ussr`, `China`, `Manchukuo`, and `Finland` — plus `PacificBunkerAndNightGyokusai`, `Order227NotOneStepBack`, and `KesselEncircledPocket` theaters — treat all enemy personnel as valid targets.

### Faction Matrix (21 Doctrines vs. `1.00x` Default Baseline)

| Faction | Radio | Decentr. | Ambush | Flank Bias | Garrison | Empl. | Supp Base | Pivot | Standout Tactical Multipliers (`<1` = Boosted, `>1` = Reduced) |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :--- |
| **Baseline (`Default`)** | `45m` | Off | Off | `0.83` | `22%` | `1.00x` | `18.0` | `7.5` | All cost multipliers `1.00x` |
| **Germany** | `48m` | On | Off | `0.82` | `22%` | `1.00x` | `19.5` | `6.5` | `Suppress 0.72x`, `Flank 0.78x`, `Scavenge 0.80x`, `Overwatch 0.82x`, `Aid 0.86x` |
| **Finland** | `42m` | On | On | `0.90` | `18%` | `1.00x` | `23.0` | `5.5` | `Flank 0.72x`, `Scavenge 0.72x`, `Aid 0.76x`, `Frag 0.82x` |
| **United States** | `55m` | On | Off | `0.83` | `22%` | `1.00x` | `15.5` | `6.0` | `Smoke 0.70x`, `Aid 0.74x`, `Flank/Overwatch/EmergCov/Scavenge 0.82x` |
| **US 92nd Infantry** (`UnitedStates_Afrikan`) | `52m` | On | Off | `0.83` | `22%` | `1.00x` | `20.0` | `6.0` | `Aid 0.74x`, `Smoke 0.75x`, `Flank/Frag 0.80x`, `Scavenge 0.82x`, `Overwatch 0.84x` |
| **England (UK)** | `50m` | Off | Off | `0.80` | `28%` | `1.15x` | `18.0` | `7.0` | `Smoke 0.76x`, `Overwatch 0.78x`, `Suppress 0.80x`, `Aid 0.82x`, `Scavenge 0.86x` |
| **Canada** | `48m` | On | Off | `0.83` | `22%` | `1.00x` | `20.0` | `6.5` | `Smoke 0.75x`, `Flank 0.76x`, `Frag/Aid 0.78x`, `Scavenge 0.84x` |
| **Australia (AIF)** | `46m` | On | Off | `0.86` | `22%` | `1.00x` | `21.5` | `6.5` | `Aid 0.75x`, `Flank 0.76x`, `Bayonet 0.82x`, `Scavenge 0.82x` |
| **New Zealand** | `46m` | On | Off | `0.85` | `22%` | `1.00x` | `22.0` | `6.5` | `Bayonet/Aid 0.75x`, `Flank 0.78x`, `Frag/Scavenge 0.82x` |
| **India** | `46m` | Off | Off | `0.83` | `25%` | `1.18x` | `18.0` | `7.0` | `Suppress 0.80x`, `Overwatch/Aid 0.82x`, `Scavenge 0.88x` |
| **Gurkha** | `44m` | On | On | `0.88` | `22%` | `1.00x` | `24.0` | `8.5` | `Bayonet 0.65x`, `Flank 0.75x`, `Scavenge/Aid 0.78x` *(note: does NOT unlock Gyokusai)* |
| **France (1940)** | `38m` | Off | Off | `0.78` | `28%` | `1.25x` | `18.0` | `7.5` | `Suppress 0.82x`, `Overwatch 0.84x`, `Aid 0.88x`, `Scavenge 0.94x` *(see 1943–45 Free French override below)* |
| **Poland** | `42m` | On | Off | `0.83` | `22%` | `1.15x` | `22.0` | `7.0` | `Scavenge 0.76x`, `Aid 0.78x`, `Flank 0.82x`, `Frag 0.84x` |
| **Greece** | `40m` | On | Off | `0.83` | `26%` | `1.22x` | `21.0` | `7.5` | `Scavenge 0.78x`, `Bayonet/Aid 0.80x` |
| **USSR (Red Army)** | `38m` | Off | Off | `0.86` | `16%` | `1.00x` | `20.5` | `10.5` | `Flank 0.76x`, `Frag 0.78x`, `Scavenge 0.80x`, `Bayonet 0.84x`, `Aid 1.08x` |
| **Mongolia** | `40m` | On | Off | `0.89` | `16%` | `1.00x` | `19.5` | `7.0` | `Flank 0.74x`, `Scavenge 0.84x`, `Overwatch 0.85x`, `Aid 0.90x` |
| **China (NRA)** | `38m` | On | On | `0.85` | `22%` | `1.00x` | `21.0` | `9.5` | `Frag/Scavenge 0.74x`, `Bayonet 0.78x`, `EmergCov 0.84x`, `Aid 0.92x` |
| **Japan (IJA / SNLF)** | `42m` | On | On | `0.88` | `16%` | `1.00x` | `25.0` | `12.0` | `AllowGyokusaiDesperation = true`, `Smoke/Bayonet 0.76x`, `Flank 0.78x`, `Scavenge 0.84x`, `Aid 1.22x` |
| **Manchukuo** | `36m` | Off | Off | `0.83` | `26%` | `1.00x` | `14.5` | `6.5` | `EmergCov 0.78x`, `Overwatch 0.88x`, `Scavenge 0.95x`, `Aid 1.18x` |
| **Italy** | `40m` | Off | Off | `0.83` | `28%` | `1.30x` | `16.0` | `7.0` | `Overwatch 0.84x`, `EmergCov 0.85x`, `Aid 0.90x`, `Scavenge 0.92x` *(see 1943–45 Co-Belligerent/Elite override)* |
| **Romania** | `40m` | Off | Off | `0.83` | `25%` | `1.24x` | `16.5` | `7.5` | `Suppress 0.84x`, `EmergCov 0.86x`, `Scavenge 0.90x`, `Aid 0.92x` |
| **Hungary** | `42m` | Off | Off | `0.83` | `24%` | `1.20x` | `18.5` | `7.5` | `Suppress/Frag 0.84x`, `Scavenge 0.86x`, `Aid 0.88x` |

### Sub-Faction, Era (`BattleData.year`) & Elite Battalion Overrides

* **1943–45 Free French (`2e DB`, `1re Armée`, `Goumier`) & FFI/Partisans/Resistance**: Upgrades French doctrine with `Radio 48m`, `Decentralized = On`, `Flank Bias 0.84`, `Smoke 0.76x`, `Flank/Scavenge 0.78x`.
* **1943–45 Italian Co-Belligerents (`_allies`) & Elite Battalions (`Folgore`, `Alpini`, `Bersaglieri`, `San Marco`, `Arditi`, `Partig`)**: Sets `Radio 44m`, `Decentralized = On`, `Supp Base 21.5`, `Flank 0.78x`, `Frag/Scavenge/Aid 0.80x`.
* **Stalingrad Urban Storm Groups & Late-War (1943+) Soviet `Guards` / `Shock` / `Storm`**: Upgrades `Ussr` to `Radio 44m`, `Decentralized = On`, `Smoke 0.82x`, `Aid 0.94x`, `Pivot 8.5`.
* **USMC Pacific (Jungle/Atoll maps or `Marine`/`USMC`) & US Airborne/Rangers (`Airborne`, `Parachut`, `Ranger`, `101`, `82`)**: Boosts US grit to `Supp Base 21.0`, `Frag 0.76x`, `Flank 0.78x`, `Bayonet 0.80x`, `Aid 0.72x`.
* **Late-War Pacific / Gen. Kuribayashi Defense-in-Depth (`Iwo Jima`, `Peleliu`, `Okinawa`, `1945+` Japan Defenders)** *(historic guidance credited to **`vros`**)*: Overrides `Japan` defenders (`IsLateWarPacificAttritionBattle`) AFTER battle-atmosphere rules so `PacificBunkerAndNightGyokusai` never re-enables wasteful mass banzai charges — sets `AllowGyokusaiDesperation = false`, boosts `Garrison` (`+14%`, cap `40%`), `Empl.` (`1.25x`, cap `1.55x`), `Overwatch` (`0.80x`), sets `Ambush = On`, and raises `SurrenderSuppDelta (+14)`.
* **Historical Morale & Formation Calibration**: Tunes **France (`1940`)** (`Overwatch 0.80x`, `SurrenderSuppDelta +5`, fortified grit), **Poland** (`SurrenderSuppDelta +6`, `LeaderAuraMult 1.12x`), **Manchukuo** (`SurrenderSuppDelta -4`), and **Early-War Italy (`Year <= 1942` non-elite)** (`SurrenderSuppDelta -3` while retaining strong `1.30x` emplacement staffing).

### Nation Specials (`NationSpecialKind`) & Squad Building Occupation

* **Germany (`GermanyBlitzkrieg`)**: Infantry near friendly combat armor (`<= 55m`) gain `+0.08` advance & flank momentum alongside combined-arms pincers.
* **USA / US 92nd (`UsFireSupportPrep`)**: Team Net prioritizes `ArtilleryHE` preparation slightly higher (`+0.06` score); attacking infantry hold position (`+0.14` Hold / `-0.12` Advance within `<= 85m` outside objective) while friendly HE prep fires instead of walking into friendly shells.
* **England / UK (`UkWholeSquadPush`)**: Doubles squad-cohesion scaling (`2.0x`) on `HoldAndFight` & `AdvanceObjective` so rifle sections move and fight anchored to their SL.
* **Japan (`JapanLastStandBanzai`, pre-1945 non-Kuribayashi only)**: Armed, unbleeding defenders encircled `<= 18m` under heavy suppression (`>= 74`) swap shell-shock surrender for a close last-stand bayonet/knife charge.
* **Italy (`ItalySpecialistEmplacement`)**: `+14` HVT targeting bonus vs enemy MG gunners and AT operators in `ComputeInfantryHvtScore` alongside top `1.30x` static-gun staffing.
* **France (`FranceFortifiedDefense`)**: `+0.08` defensive cover-grit hold bonus when entrenched inside cover on home ground (zero accuracy/aimbot changes).
* **USSR (`UssrRelentlessSmg`)**: `+0.08` close-quarters assault momentum (`<= 35m`) on breach and final objective push.
* **Gurkha & New Zealand (`EliteCqbGurkhaNz`)**: Bounded `-12%` CQB sight-reaction edge inside `<= 18m` (strictly floored `>= 0.12s`, zero instant-snap aimbots).
* **Squad-Level Building Occupation (`BldgGarr` / `BunkDn`)** *(inspired by **`2ndarium`**)*: Defending and nearby objective squads claim clustered multi-cover roofed buildings (`>= 3` indoor covers within `12m`), routing MGs/Marksmen/Riflemen to window seats and SMGs/Assaulters to ground-floor interior door/stair covers, and dynamically triggering an `8s` **Bunker-Down** shift off exposed windows under enemy tank (`<= 45m`) or shelling (`<= 35m`) threat.

> **Community Thanks**: Special thanks to **`2ndarium`** (*AI Rescue System* author & playtest reports/suggestions on building strongpoints, halftrack boarding, smoke, helmet FF, and nation doctrines), **`vros`** (stack compatibility stress testing & late-war Pacific/Kuribayashi historical research), and **`MeguminAura`** (AI behavior tuning feedback).

### Terrain Modifiers & Charge Mass Gating

* **Amphibious Beach Invaders**: `Smoke 0.60x` multiplier (push off the sand under heavy smoke).
* **Open Desert / Steppe Maps**: `Flank Bias +0.08` (cap `0.93`), `Smoke 0.82x`.
* **Dense Urban Maps**: `Flank Bias -0.06` (floor `0.72`), `Garrison +6%` (cap `36%`), `Frag 0.88x`.
* **Japan Gyokusai & Charge Gating** ([`IsTrueGyokusaiOrBanzaiCondition`](../src/EasyRed2AI/Modules/Goap/GoapDefinitionsAndPlanner.cs) / [`HasCoordinatedChargeWaveMass`](../src/EasyRed2AI/Modules/Goap/GoapDefinitionsAndPlanner.cs)): Disabled automatically for Late-War Pacific defenders (`1945+`, Iwo Jima, Peleliu, Okinawa — General Kuribayashi defense-in-depth). Earlier-war IJA/SNLF squads unlock desperation banzai only at night or desperate last-stand (`>=60%` lost / `<=20%` tickets) when armed, unbleeding, and massed (`>= 5` in squad or `>= 3` + `>= 5` nearby friendlies within `25m`).
  * Routine daytime IJA squads fight with stealth, bush camo, smoke, and cover. Gyokusai desperation charges unlock **only** if `sq.isChargeSquad`, OR at night (`NightDarkness01 >= 0.55`), OR on final-stand defense (`ObjectiveCaptureProgress >= 60%`), OR low attacker tickets (`TicketRatio01 <= 20%`).
  * Normal charges require a living Squad Leader and coordinated mass (`>= 5` squad members, or `>= 3` with `>= 5` friendlies within `25m`).

---

## 2. The 9 Battle Atmosphere Directives

Detected automatically from map, mission location name, factions, battalions, time of day, and terrain tags in [`ResolveBattleAtmosphere`](../src/EasyRed2AI/Core/AiCore.cs). Broadcasts a single `[HQ Dispatch]` message on spawn and applies bounded theater modifiers (clamped safely: e.g., `LeaderAuraMult` `0.75x–1.45x`, cost multipliers floored at `0.45x–0.60x`).

| Directive Archetype | Trigger Examples | Active Side Modifiers |
| :--- | :--- | :--- |
| **1. `KesselEncircledPocket`** | `gumrak`, `pocket`, `noose`, `kessel`, `encircl`, `trapped`, `budapest has fallen`, or Stalingrad 1943+ German defenders | **Defenders**: `Scavenge 0.78x`, `Garrison +8%` (cap `38%`), `Empl. 1.16x`, `Overwatch 0.88x`, `Pivot 1.15x` (cap `12.5`) |
| **2. `Order227NotOneStepBack`** | `stalingrad`, `volga`, `mamayev`, `red october`, `pavlov`, `univermag`, `barrikady`, `tractor`, `grain elevator` (w/ USSR) | **USSR**: `LeaderAura 1.35x`, `SurrenderSupp +14`, `Supp Base +3` (cap `26`), `Pivot 1.18x` (cap `13`), `Frag 0.86x`, `Bayonet 0.88x`, `Garrison +6%` (cap `34%`) |
| **3. `SiegeOfBastogne`** | `bastogne`, `foy`, `noville`, `marvie`, `nuts`, or Bulge/Ardennes 101st/Airborne siege | **Defenders**: `Garrison +8%` (cap `38%`), `Aid/Scavenge 0.82x`, `LeaderAura 1.22x`, `SurrenderSupp +10`. **Invaders**: `Flank 0.86x`, `Flank Bias +0.05` (cap `0.92`), `Smoke 0.86x` |
| **4. `NightAirborneCoupDeMain`** | `pegasus`, `sainte-m`, `st mere`, `paradrop`, `drop zone`, or night non-Pacific Airborne/Fallschirmjäger drops | **Both sides**: `Decentralized = On`, `Ambush = On`, `Flank 0.84x`, `Bayonet 0.86x`, `Frag 0.88x` |
| **5. `PacificBunkerAndNightGyokusai`** | Pacific island / jungle-atoll (`kwajalein`, `makin`, `roinamur`, `iwo jima`, `suribachi`, `motoyama`, `hill 362`) with Japan (`M`-map: `Theater: Island Garrison`) | **Japan / Defenders**: `Empl. 1.22x`, `Overwatch 0.82x`, `Ambush = On`, `Garrison +6%` (cap `34%`); Japan adds `Gyokusai`, `Bayonet 0.88x`, `SurrenderSupp +12`. **Invaders**: `Frag 0.84x`, `Smoke 0.84x` |
| **6. `AmphibiousBeachhead`** | `omaha`, `utah`, `gold`, `juno`, `sword`, `pointe du hoc`, `anzio`, `d-day`, `beach`, `landing` | **Invaders**: `Smoke 0.76x`, `Supp Base +2.5` (cap `25`), `Flank 0.86x`. **Defenders**: `Empl. 1.24x`, `Garrison +6%` (cap `36%`), `Overwatch 0.84x` |
| **7. `MountainRidgeGrind`** | `cassino`, `snakeshead`, `castle hill`, `takrouna`, `longstop`, `monte`, `ridge`, `summit`, `monastery`, `abbey` (non-urban steep ridges) | **Both sides**: `Suppress/Overwatch 0.84x`, `Smoke 0.78x`, `EmergCov 0.88x` |
| **8. `BlitzkriegSchwerpunkt`** | `stonne`, `balaton` *(German-invading only — e.g., Spring Awakening / Konrad; Soviet Vienna Offensive uses standard theater)*, `sedan`, `kasserine`, `sidi bou zid`, `frühlingswind`, `wiking`, `spearhead`, `breakthrough` (`M`-map: `Theater: Armored Spearhead`) | **Invaders**: `Flank 0.84x`, `Pivot 0.84x` (min `4.5`), `Smoke 0.86x`, `Garrison -4%` (min `12%`). **Defenders**: `Empl. 1.22x`, `Overwatch 0.88x` |
| **9. `UrbanFortress`** | Dense urban maps or `sihang`, `warehouse`, `guanghua`, `house to house`, `streets`, `factory`, `citadel`, `fortress` | **Both sides**: `Garrison +8% Def / +4% Inv` (cap `38%`), `Frag 0.82x`, `Bayonet 0.88x`, `Flank Bias -0.04` (min `0.72`). **Defenders**: `Overwatch 0.86x`, `SurrenderSupp +6` |

---

## 3. The 30 Role-Based Soldier Personalities

Rolled deterministically at spawn by unit role in [`RollPersonalityForRole`](../src/EasyRed2AI/Modules/ImmersionAndQoL/VeterancyAndPersonalities.cs) and displayed in roster/3D labels when enabled. Note:
* **Leader Promotion**: If a squad's leader dies and a subordinate steps up (`TryEvaluateRiseToTheOccasion`), their personality converts to `Leader_Spearhead`, `Leader_Tactician`, or `Leader_OldGuard`.
* **Bravery Aura** ([`ComputeLeaderBraveryAura`](../src/EasyRed2AI/Modules/ImmersionAndQoL/VeterancyAndPersonalities.cs)): Leaders project an aura (`Leader_Spearhead`: `0.09 + 0.07*vet`, `Leader_Tactician`: `0.05 + 0.05*vet`, `Leader_OldGuard`: `0.04 + 0.05*vet`, multiplied by doctrine `LeaderAuraMult`, capped at `0.22`).

| Role | Personality (Spawn Weight) | H.A.R.M. Utility Multipliers (`EmergentDecisionCore.cs`) | Specific Mechanics & Combat Behavior |
| :--- | :--- | :--- | :--- |
| **1. Squad Leader** | **`Spearhead`** (`35%`) | `Surv 0.86`, `Win 1.24`, `Risk 1.22`, `Ind 0.55`, `Flank 1.18`, `Bayo 1.25`, `Standoff 0.80` | Strongest Bravery Aura (`0.09–0.16` base); aggressive charge orders (`0.72x` cost), resists retreating (`1.18x` cost) and covert hold-fire (`1.20x`); `62/74` peek grit (`1.6s` cd); never dynamically surrenders; kicks grenades up to `78%`. |
| | **`Tactician`** (`40%`) | `Win 1.08`, `Aid 1.16`, `Smoke 1.10`, `Flank 1.12` | Seeks covert infiltration (`0.76x` cost) on offense; disciplined fallback (`0.88x` cost); never dynamically surrenders. |
| | **`Old Guard`** (`25%`) | `Surv 1.22`, `Win 0.92`, `Risk 0.82`, `Ind 0.30`, `Standoff 1.26`, `Supp 1.14`, `Bayo 0.72` | Prioritizes squad survival and rescues pinned/overwhelmed squads (`0.80x` retreat cost, `1.18x` charge cost); never dynamically surrenders. |
| **2. Assaulter / SMG** | **`Shock`** (`40%`) | `Surv 0.86`, `Win 1.24`, `Risk 1.22`, `Ind 0.55`, `Flank 1.18`, `Bayo 1.25`, `Standoff 0.80` | CQB engagement envelope (`55m–130m`); halts late in Fire & Movement (`2.8s–4.8s` bounding); `62/74` peek grit (`1.6s` cd); never dynamically surrenders; kicks grenades up to `78%`. |
| | **`Breacher`** (`35%`) | `Surv 0.90`, `Win 1.18`, `Risk 1.16`, `Frag 1.28`, `Smoke 1.15`, `Bayo 1.18` | Rapid `1.6s` auto-peek cooldown (`62/74` suppression grit); favors doorway frags & breaching; kicks grenades up to `78%`. |
| | **`Skirmisher`** (`25%`) | `Surv 0.96`, `Win 1.10`, `Risk 1.06`, `Ind 0.65`, `Flank 1.24` | Expands personal lateral spacing `1.15x` (up to `3.5m`) to avoid stacking and flank wide around CQB contacts. |
| **3. Rifleman** | **`Regular`** (`40%`, `<35%` w/ GL) | Baseline (`1.00x`, `Ind 0.42`) | Balanced fire-and-maneuver; splits 50/50 between base-of-fire halts and bounding. |
| | **`Cautious`** (`35%`) | `Surv 1.22`, `Win 0.92`, `Risk 0.82`, `Ind 0.30`, `Standoff 1.26`, `Supp 1.14`, `Bayo 0.72` | Low peek grit (`30/38`), slow `4.8s` peek cooldown, `12%` wider spread when suppressed `>28`, timid grenade kick (`<=1.85m`, `18%`); gradually cured by veterancy (`[Composed]` at Vet II+). |
| | **`Grenadier`** (`25%`, `65%` w/ GL) | `Frag 1.32`, `Smoke 1.16` | Strongly favors rifle-grenades, hand frags, and smoke screening; slightly elevated base bravery aura (`0.01–0.04`). |
| **4. Machine Gunner** | **`Anchor`** (`45%`) | `Surv 1.10`, `Win 0.96`, `Risk 0.90`, `Aid 1.18`, `Ind 0.25`, `Supp 1.35`, `Standoff 1.20`, `Flank 0.78` | Overwatches from static/elevated cover with extended hold times; quick `0.15s–0.85s` base-of-fire drop on contact; never dynamically surrenders. |
| | **`Assault MG`** (`30%`) | `Win 1.12`, `Risk 1.08`, `Supp 1.22` | Pushes with riflemen rather than lingering exclusively in static rear overwatch while keeping strong suppressive fire weight. |
| | **`Overwatch`** (`25%`) | `Surv 1.10`, `Win 0.96`, `Risk 0.90`, `Aid 1.18`, `Ind 0.25`, `Supp 1.35`, `Standoff 1.20`, `Flank 0.78` | `1.28x` stationary vision focus inside `28°` (vs `1.20x` default); prioritizes elevated/window overwatch sectors and long standoff. |
| **5. Marksman / Sniper** | **`Deadeye`** (`40%`) | `Surv 1.16`, `Risk 0.84`, `Ind 0.78`, `Standoff 1.38`, `Flank 1.14`, `Bayo 0.65` | `12%` tighter weapon accuracy (`0.88x` spread) when shooting from `Crouch` or `Prone`. |
| | **`Stalker`** (`35%`) | `Surv 1.16`, `Risk 0.84`, `Ind 0.78`, `Standoff 1.38`, `Flank 1.14`, `Bayo 0.65` | `35%` shorter firing-reveal window (`0.65x` duration) from `Crouch`/`Prone`; patient `3.6s` peek cadence; uses stealth-crouch when flanking/moving covertly. |
| | **`Spotter`** (`25%`) | `Surv 1.12`, `Aid 1.22`, `Standoff 1.24` | `+5°` wider scoped optic cone and `1.28x` stationary focus inside `28°` for counter-sniping and early spotting. |
| **6. Anti-Tank / Sapper** | **`Tank Hunter`** (`40%`) | `Win 1.14`, `Risk 1.10`, `Ind 0.58`, `Flank 1.18`, `Frag 1.20` | High individualism & flank bias to stalk armor from side/rear arcs. |
| | **`Ambusher`** (`35%`) | `Surv 1.14`, `Ind 0.70`, `Standoff 1.16` | Stealthy (`Ind 0.70`), prefers stealth-crouch flanks against unaware squads (`<=30m`). |
| | **`Demolitionist`** (`25%`) | `Win 1.14`, `Risk 1.10`, `Ind 0.58`, `Flank 1.18`, `Frag 1.20` | Always clears enemy-in-cover frag preference gate; high grenade-kick boldness (`78%/55%`). |
| **7. Field Medic** | **`Heroic`** (`35%`) | `Risk 1.14`, `Aid 1.42`, `Smoke 1.26`, `Ind 0.28` | Highest comrade-aid & rescue weight (`Aid 1.42`), screens rescues with smoke, and never dynamically surrenders. |
| | **`Combat Medic`** (`40%`) | `Aid 1.24`, `Smoke 1.12`, `Ind 0.34` | Balanced aid urgency (`Aid 1.24`); fights nearby threats aggressively alongside medic duties. |
| | **`Triage`** (`25%`) | `Surv 1.18`, `Risk 0.85`, `Aid 1.26`, `Ind 0.24` | Low `30/38` peek suppression, slow `4.8s` peek cadence, cautious grenade-kick limit (`<=1.85m`) to stay alive and patch casualties. |
| **8. Tank / Armor Crew** | **`Brawler`** (`35%`) | `Surv 0.86`, `Win 1.24`, `Risk 1.22`, `Ind 0.55`, `Flank 1.18`, `Bayo 1.25`, `Standoff 0.80` | `12%` faster Tank Commander -> Gunner intercom handoff (`0.88x` delay) and fastest post-bailout recovery (`2.1s` shock vs `2.8s`/`3.5s`). |
| | **`Sniper Crew`** (`35%`) | `Surv 1.22`, `Win 0.92`, `Risk 0.82`, `Ind 0.30`, `Standoff 1.26`, `Supp 1.14`, `Bayo 0.72` | `+5°` wider magnified turret optic cone (`TurretAI.CanSee`) and long-range standoff bias. |
| | **`Support Crew`** (`30%`) | `Win 1.08`, `Aid 1.16`, `Smoke 1.10`, `Flank 1.12` | Infantry/squad cooperation bias (`Aid 1.16`); cautious dismounted grenade-kick limit and deliberate `3.5s` bailout recovery. |
| **9. Light Vehicle / AA** | **`Outrider`** (`35%`) | `Surv 0.96`, `Win 1.10`, `Risk 1.06`, `Ind 0.65`, `Flank 1.24` | Bold reconnaissance / mobile support bias (`Flank 1.24`, `Ind 0.65`); standard `2.8s` bailout shock. |
| | **`Escort`** (`40%`) | `Win 1.08`, `Aid 1.16`, `Smoke 1.10`, `Flank 1.12` | Infantry-support focus (`Aid 1.16`), conservative dismounted grenade-kick tolerance (`18%`), `3.5s` bailout shock. |
| | **`Flak Watch`** (`25%`) | `Surv 1.22`, `Win 0.92`, `Risk 0.82`, `Ind 0.30`, `Standoff 1.26`, `Supp 1.14`, `Bayo 0.72` | `+12°` wider AA turret horizontal scan cone (`102°` half-FOV inside `125m` vs `90°` default) for spotting aircraft. |
| **10. Aircraft Pilot** | **`Ace`** (`35%`) | `Win 1.08`, `Aid 1.16`, `Smoke 1.10`, `Flank 1.12` | `22%` faster air AI tactical refresh (`0.78x` `nextUpdateCheck` wait) and `30%` crippled-plane kamikaze chance. |
| | **`Daredevil`** (`35%`) | `Surv 0.86`, `Win 1.24`, `Risk 1.22`, `Ind 0.55`, `Flank 1.18`, `Bayo 1.25`, `Standoff 0.80` | Cuts dive recovery `0.45s` tighter (`exitDiveEndTime - 0.45s`), presses through heavy AA damage in dives, and `55%` kamikaze probability when crippled. |
| | **`Disciplined`** (`30%`) | `Surv 1.22`, `Win 0.92`, `Risk 0.82`, `Ind 0.30`, `Standoff 1.26`, `Supp 1.14`, `Bayo 0.72` | Pulls out cleanly with `+0.65s` `exitDiveEndTime`, `0%` kamikaze chance (always bails out), and fast `2.1s` bailout shock recovery. |

---

## 4. Per-Soldier Micro-Variance (`BotMicroVariance`)

Generated zero-allocation via MurmurHash3 (`BotMicroVariance.FromSoldier(IntPtr)`) so two bots with the same nation, role, and personality still behave like distinct humans:

* **`AggressionCostMult`**: `0.85x – 1.15x` (boldness on flanking, grenades, smoke pushes, and CQB)
* **`CautionCostMult`**: `0.85x – 1.15x` (speed to seek emergency cover, wall shelter, and suppressive pinning)
* **`ReactionJitterSeconds`**: `0.00s – 0.38s` (desynchronizes squadmate replan ticks so squads never move in robotic lockstep)
* **`SuppressionJitter`**: `-2.2 – +2.2` (individual nerve variance around suppression thresholds)
* **Voice Pitch & Timbre**: `0.92x – 1.08x` deterministic bell-curved per-soldier pitch (`VoicePitchSpread`) paired with FMOD vocal timbre warmth/crispness, suppressed grit, and enclosed armor intercom EQ across radio/combat callouts

---

## 5. 15-Minute Linear Veterancy Progression (`VeterancyAndPersonalities.cs`)

Controlled by `EnableVeteranSystem` (`VeteranFullMaturitySeconds = 900s` default, `EnableStartingTourVeterans`, `PromoteVeteranRanks`, `VeterancyCuresSkittishness`, `VeteranMaxSpreadReduction = 0.20`).

### Progression Curve & Combat XP
* **Smooth 15-Minute Linear Scale (`0% -> 100%`):** `GetVeterancy01(soldier)` scales linearly from `0.00` at spawn to `1.00` at `900s` (`15m`) effective combat time (`elapsedAlive + StartingTourSeconds + BonusSeconds`):
  * **`Vet I`** (`>= 20%`, **~3.0 min** survival without combat XP) -> promotes `Private` -> `Corporal`.
  * **`Vet II`** (`>= 50%`, **~7.5 min**) -> promotes -> `Sergeant` (cures `Cautious` rookie label to **`[Composed]`**).
  * **`Vet III ★`** (`>= 80%`, **~12.0 min**) -> promotes -> `First Sergeant`.
  * Continues scaling smoothly up to **`100%`** at **`15.0 min`**.
* **Active-Combat Experience Accelerators (25% Maturity Cap = `225s` / `3.75m` max):** Time survived remains the primary driver so bots cannot hit `Vet III` immediately in spawn skirmishes, while active frontline fighting still pulls forward promotions meaningfully:
  * **Confirmed Enemy Kill / Incapacitation:** **`+20.0s`** (`TryAwardKillVeterancyBonus`, awarded once per casualty to locally owned non-friendly attackers).
  * **Buddy Revival (`Syringe`):** **`+30.0s`** (`CloseCombatAndSupport.cs`).
  * **Active Firefight Burst:** **`+2.0s`** per **`4.0s`** firing cooldown (`Soldier_Fire_Patch` — rate-limited so high-ROF MGs/SMGs cannot spam XP per bullet).
  * **Taking Suppressive Fire:** **`+1.5s`** per `OnSuppressed` event (`StanceAndCoverTactics.FireAndAim.cs`).
* **Starting-Tour Veterans (`EnableStartingTourVeterans`):** Weighted by role (`2.5%` Vet III / `10%` Vet II / `27.5%` Vet I for NCOs, specialists & crew; `4%` Vet II / `18%` Vet I for riflemen) plus rare **Seasoned (`8.5%`)** and **Spearhead (`2.5%`)** squads. Starting-tour soldiers keep their mission-authored uniform rank decals at spawn and gain live decal promotions when promoted further in battle.

### All 11 Gameplay Effects (Human-Capped, Zero Aimbots)
1. **Weapon Accuracy:** Up to **`20%`** spread reduction at `100%` (`VeteranMaxSpreadReduction`).
2. **Grenade Ballistics:** Tighter throw dispersion (`1.00x -> 0.62x` scale).
3. **Sight Reaction Delay:** Faster target acquisition across close, hip/ADS, and long-range tiers (`CoverAndStancePolicy`).
4. **Incoming-Fire Wake:** Snappier reflex alert when fired near/hit (`0.32s -> 0.18s` near-miss, `0.18s -> 0.10s` direct hit).
5. **Suppression Recovery:** Tighter `nextSuppressionCheckTime` cover reaction (`3.6s -> 1.9s`).
6. **Grenade Reflex Speed:** Faster live-grenade dive/kick/evade trigger (`0.38s -> 0.16s`, `GrenadeAvoidancePolicy`).
7. **Turret Reticle Settle:** Up to **`22%`** faster gun/turret target acquisition settle delay (`TurretAI_AutoPilot_Patch`).
8. **H.A.R.M. Composure & Risk Grit:** Raises threat-assessment `HarmAccuracy` (`0.35 -> 1.00`, reducing panic reactions to unconfirmed noise) and risk grit (`+12%`, `EmergentDecisionCore`).
9. **Surrender Resistance & Cured Skittishness:** Reduces overrun surrender probability (`SurrenderPolicy`) and removes `Cautious` suppression spread penalties & long peek delays (`VeterancyCuresSkittishness`).
10. **SL Bravery Aura & Succession:** Scales Squad Leader morale aura (`ComputeLeaderBraveryAura`) and boosts acting-SL succession odds when an SL falls (`20% / 30% / 45% / 60%`).
11. **Live Visuals & Co-op Sync:** Updates `[Vet I–III ★]` Squad Roster tags, 3D hover badges, and calls `Soldier.SetRank` + `UpdateRanksDecal` so even vanilla Co-op clients see promoted shoulder rank insignia.
