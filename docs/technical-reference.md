# Easy Red 2: Battle Hardened — Technical Reference & Benchmarks (`v1.2.8`)

This document holds the engine internals, architecture diagrams, Photon (`PUN2`) network matrix, `ModCompat` plugin-ID reference, automated verification suites, and live `1920x1080` benchmark tables moved out of the player-facing [README](../README.md).

**Related Docs:** **[Player README](../README.md)** · **[Doctrines & Personalities](doctrines-and-personalities.md)** · **[Engineering Design & Justifications](design-and-justifications.md)** · **[Benchmarking Guide](PERFORMANCE_BENCHMARKING.md)** · **[Changelog](../CHANGELOG.md)**

---

## Why Vanilla Easy Red 2 Needed That Extra Push

Vanilla *Easy Red 2* puts **140+ infantry, tanks, halftracks, artillery, and aircraft** onto large destructible battlefields at 60 FPS using lightweight stateless shortcuts in `GameAssembly.dll`. Under inspection, several structural gaps appear:

| Area | What Vanilla Does Under the Hood | How *Battle Hardened* Fixes It |
| :--- | :--- | :--- |
| **Reaction & Brain Ticks** | `Creature.ProcessSequentialUpdates` ticks **only 1 unit per frame**, leaves unengaged bots waiting `1–2s+` round-robin, hides behind a `2.5s` `alertStartTime` freeze, stalls `aimingEnemy` a full cycle after turning onto target, and gates moving shots with a 2s ON/OFF parity flip. | **Single-Authority Human Reaction (`0.12s–0.65s`)**: live `aimingEnemy` refresh upon muzzle alignment, single-pass `SetAlertedFor` cold-alert unlock, close frontal (`<= 25m`, `±85°`) & acoustic (`<= 18m`) urgent wakes (leaving rear stealth crouch/prone flankers untouched), moving off-axis (`<= 10m`) halt & forward (`<= 14m`) CQB fire, and `0.12s–0.28s` point-blank human reflex floor (`<= 0.35s` CQB, `<= 0.65s` mid/long). |
| **Sight Cones, Footsteps & Stealth** | When hidden, prone visibility is `37m`. The instant *any* squadmate fires (`IsEnemyAwareOfThisSquad`), every member jumps to **`300m` detection** and alerted bots skip FOV checks completely (**360° eyes in the back of their head**, even inside buttoned tanks!). | Preserves stance stealth (`150m` Standing / `80m` Crouched / `40m` Prone), reveals **only the soldier who fired** for `4.0s`, applies a continuous human **"Squint" cone** (`<= 12m` close awareness narrowing smoothly to `±32°` long range), adds **player-parity acoustics** (`<= 17m`/`9.5m` crouch-silent footsteps, `200m` small arms / `340m` tank guns, `9.5m`/`12m` near-miss cracks, `<= 155m` enemy tank engines damped by rain & volume-scaled gunfire, grenades & artillery blasts — never hearing farther than players), and gives enclosed tank gunners narrow optical slits fed by a **`0.65s–1.48s` Commander Intercom handoff**. |
| **Self-Preservation & Pathing** | Bots holster rifles to bandage in front of shooters, throw blind smoke backward along `LookRotation()`, `<InstantiateAndThrowAfter>d__594` falls back when `aimTarget == null`, bots get trapped on 2nd-story ruined floors or inside deep trenches, stand on the *enemy-facing side* of walls, walk under rolling friendly tanks, and mag-dump rifles & frag grenades at Tiger armor. | **Survival comes first**: **H.A.R.M.** two-speed reflexes, ballistic smoke screening toward verified ground threats, gunfire-driven leeward walls, cover-before-bandaging (`CanSafelyBandageNow`), `Layer 14` (`InvisibleTrepassableWall`) vaulting + `<= 6.2m` elevated drop-off (matching `groundLeaveY`) & trench escape (+ last-resort `"stuck_trapped"` surrender), moving-tank danger corridors, threat-arc Tank Fear, and shell-shock surrender/liberation. |
| **Teamwork & Macro Play** | Squads fight with static distance checks, abandon flags the second they're captured, camp *outside* capture circles, charge blindly into doorway conga-line killzones, and never depend on a Radioman to talk to HQ or armor. | **H.A.R.M. 3-Tier Chain of Command** with radio-honest asymmetric **Danger Stamps** (`H_proj`), Squad Leader **Bravery Aura & SL-Death Shock**, strict missing-SL **Command Succession**, Radioman-gated **Command Net**, inside-circle garrisons, NCO balks & smoke pivots, 3-tier order-churn hysteresis, and combined-arms armor/air support. |

---

## H.A.R.M. Emergent Decision Engine and Personalities

Instead of static `if HP < 50 -> bandage` rule trees or blind cost tables, **H.A.R.M. (*Heuristic Action & Risk Model*)** models every agent around two drives (**`Survive`**, **`Win`**), modulated by live **Projected Harm (`H_proj`)** from radio-honest `DangerStampRing` impulses, platform lethality (**`CanHarm > 0`**), **Two-Speed Survival Reflexes**, **3-tier commitment hysteresis**, and bounded **`2–3` ply prerequisite chains** with `Safe(x, T)` gating and `IntentBoard` mutexes:

```mermaid
flowchart TD
    T3["Tier 3: HQ Command Net (SmokeBarrage, ArtilleryHE, ArmorInfantryPair, ShiftAxisFlank, SectorDesperationBias)"]
    NET{"Squad Has Live Radio Link or Vehicle Relay?"}
    CUT["Autonomous Cut-Off Mode (Local Flank or Seek Fallen Radio)"]
    T2["Tier 2: Squad Blackboard + SL Bravery Aura / SL-Death Shock / Strict Missing-SL Command Succession"]
    BALK{"Casualties or Pinned H_proj Too High?"}
    REFLEX{"Two-Speed Survival Reflex? (LiveGrenade, VehicleEvade, DoorwayCasualty, HeavyFire, HullDoom, Bleed)"}
    T1["Tier 1: H.A.R.M. 2-3 Ply Chains + Safe(x,T) + IntentBoard Mutexes"]
    MOD["30 Locked Spawn Personalities, 21 Historical Doctrines, 15-Min Veterancy & Micro-Variance"]

    T3 -->|Advisory Levers & Anvil/Hammer Pairs| NET
    NET -->|Connected| T2
    NET -->|Cut Off| CUT
    CUT --> T2
    T2 -->|Assign Roles, Danger Stamps & Aura| REFLEX
    T2 -->|Balk & Smoke Pivot if Crushed| BALK
    BALK --> REFLEX
    REFLEX -->|Instant Crisis Reflex| T1
    REFLEX -->|Deliberation w/ Hysteresis| T1
    MOD -.-> T1
```

No two soldiers of the same nation fight identically: MurmurHash3 bit-mixing generates per-soldier continuous micro-variance (`RiskThreshold`, `Individualism`, bell-curved voice pitch via `VoicePitchSpread`, FMOD vocal timbre warmth/crispness, suppressed grit, enclosed armor intercom EQ, coherent take selection, and subtle projection) layered beneath locked **Spawn Role Personalities**, **21 Historical Doctrines**, **9 Battle Atmosphere Directives**, and **15-Minute Veterancy**.

> **Full Reference Guide:** See **[`docs/doctrines-and-personalities.md`](doctrines-and-personalities.md)** for exact stats across all **21 Faction Doctrines**, **4 Era/Elite overrides**, **9 Battle Atmosphere Directives**, and **30 Role Personalities** (including H.A.R.M. utility weights & combat/optic modifiers).

<details>
<summary><b>Click to expand the 30 Role-Based AI Personalities reference table</b></summary>

| Role | Personality 1 | Personality 2 | Personality 3 |
| :--- | :--- | :--- | :--- |
| **1. Squad Leader** | **`[Spearhead]`**: Strongest forward Bravery Aura & suppression grit. | **`[Tactician]`**: Faster artillery/radio support checks and tight cover discipline. | **`[Old Guard]`**: Defensive anchor; prioritizes squad survival and rescues pinned comrades. |
| **2. Assaulter / SMG** | **`[Shock]`**: Resists dropping `Prone` until extreme suppression (`>= 68`) and bounds aggressively. | **`[Breacher]`**: Rapid `2.0s` peek cooldown (`<= 38` suppression) and eagerly tosses frag grenades. | **`[Skirmisher]`**: Expands lateral spacing (`1.45x`) to flank wide into CQB. |
| **3. Rifleman** | **`[Regular]`**: Balanced baseline fire-and-maneuver (`35` suppression threshold). | **`[Cautious]`**: Drops low at light suppression (`>= 18`), stays ducked longer, sheds jitter as `[Composed]` Vet. | **`[Grenadier]`**: Prioritizes rifle-grenades and hand grenades within throwing range. |
| **4. Machine Gunner** | **`[Anchor]`**: Prioritizes wall/parapet bipods and holds under heavy fire (`>= 60` suppression). | **`[Assault MG]`**: Advances with the rifle squad and deploys ground bipods in `Crouch`/`Prone`. | **`[Overwatch]`**: Holds medium-long range (`50m–160m`) overwatch cover to pin threats. |
| **5. Marksman / Sniper** | **`[Deadeye]`**: `12%` tighter accuracy when firing from `Crouch` or `Prone`. | **`[Stalker]`**: `35%` shorter firing-reveal duration from concealed cover. | **`[Spotter]`**: `+5°` wider scoped optic cone for counter-sniping. |
| **6. Anti-Tank / Sapper** | **`[Tank Hunter]`**: Stalks armor in crouch stealth and aims for tracks/weak spots. | **`[Ambusher]`**: Holds fire behind cover until armor enters kill range (`< 68m`). | **`[Demo]`**: High suppression grit (`>= 60`) when closing for AT/satchel/grenade attacks. |
| **7. Field Medic** | **`[Heroic]`**: Braver under fire (`<= 52` suppression) and searches `1.5x` wider (`45m`) to rescue/liberate. | **`[Combat Medic]`**: Balanced combat-first medic (`35` suppression); clears close threats before treating. | **`[Triage]`**: High self-preservation (`20` suppression, longer cover-seek) to stay alive for the squad. |
| **8. Tank / Armor Crew** | **`[Brawler Crew]`**: `20%` faster turret target switching, higher H.A.R.M. close-support risk tolerance & fastest bailout recovery. | **`[Sniper Crew]`**: `+5°` wider long-range turret optic cone & standoff-weighted fire discipline. | **`[Support Crew]`**: Faster radio-request target switching & infantry-support repair/bailout discipline. |
| **9. Light Vehicle / AA** | **`[Outrider]`**: Fast-reacting mobile gunner/driver (`20%` faster turret refresh). | **`[Escort]`**: Cautious standoff support and higher self-preservation when repairing. | **`[Flak Watch]`**: `+12°` wider scan sector in `TurretAI.CanSee` for tracking aircraft. |
| **10. Aircraft Pilot** | **`[Ace]`**: Extended dogfight pursuit leash (`fighterDogfightExtraLeash = 450m`). | **`[Daredevil]`**: Commits closer on CAS dive-bombing runs (`0.90x diveAlignDistance`). | **`[Disciplined]`**: Pulls out of dives earlier (`1.08x diveAlignDistance`) for safer bomb releases. |

</details>

For native `GameAssembly.dll` RVAs, architecture notes, and settled invariants across all **61 C# files**, see **[`docs/design-and-justifications.md`](design-and-justifications.md)** and **[`CHANGELOG.md`](../CHANGELOG.md)**.

---

## Full Multiplayer Compatibility Matrix (Photon `PUN2`)

Whether you are **joining a 100% vanilla server as a modded client**, **hosting a server for vanilla friends**, or running the mod on **both Host and Clients**, here is how every system behaves over Photon (`PUN2`):

| Feature / System | Category | Joining a Vanilla Server (Client-Only Mod) | Hosting for Vanilla Friends (Host-Only Mod) | Host + Clients Both Modded |
| :--- | :--- | :--- | :--- | :--- |
| **Plane Engine Loop De-Throbber** (`EnablePlaneAudioSmoothing`) & **Individualistic Voices** (`EnableDynamicSoldierVoicePitch` / `VoicePitchSpread`) | **100% Client-Side Audio** | **Works 100%** for you | Host hears smoothed plane audio & full vocal personas; vanilla clients hear consistent Co-op `SyncSay` takes with vanilla pitch | **Everyone** hears smoothed plane audio & full vocal personas |
| **Death Screen Kill Attribution (`Bled out` on delayed bleed-outs, clean weapon/hit-zone cause on direct kills) + Age & `F7` Dogtag Archive** | **100% Client-Side** | **Works 100%** for you | Host sees full obituary & archive; vanilla clients see vanilla death screen | **Everyone** sees full obituary & archive |
| **Quick-Tap `Tab` Spotting & 64-Char Room Names** | **Client UI / Host Room Name** | **Works 100%** for you | Vanilla clients see your full 64-char server name! | **Works 100%** for everyone |
| **3D Veteran Badges, Revived Roster Fix, `[RALLIED SL]`/`[SL SHOCK]`, Spectator HUD (`F`), Free-Cam Stabilization, 4K UI Scale & `F5`–`F10`** | **100% Client-Side UI / Camera** | **Works 100%** on your HUD | Host only (vanilla clients see **3D uniform shoulder rank decals** synced by Host) | **Everyone** sees HUD tags, 3D badges & decals |
| **HQ Objective Command, Garrisons, Attrition Pivots, Emplacements & Smart APCs** | **Host-Driven (Synced to All)** | Inactive (Host controls autonomous squads) | **Vanilla clients experience 100%!** Host assigns squad tasks and Photon syncs movements & dismounts to vanilla players. | **Works 100%** for everyone |
| **All Autonomous AI Squads (H.A.R.M. Engine, Vision, Footsteps, Radios, Ballistic Smoke, SL Bravery Aura/Shock, Voice Callouts, CQB & Tank Bailouts)** | **Host-Driven (Synced to All)** | Inactive for host-owned bots | **Vanilla clients experience 100%!** Even a vanilla client's **own on-foot AI squadmates** remain simulated by the Host (`0x180A71EE2`) and emit native Photon `SyncSay` voice lines! | **Works 100%** for everyone |
| **Vehicle & Aircraft Physics / Flight & Photon Sync** | **Vanilla Sync + Anti-Desync Safety** | Pure vanilla network sync | **100% wire-compatible ~8.3 Hz pilot sync & remote anti-ground-smash fix!** Remote client planes glide smoothly on Host without false ground-locks or crash desyncs. | **100% synchronized** on Host & Clients |
| **AI Crewmates Inside a Client-Driven Tank/Vehicle** | **Client-Owned Vehicle Crew** | **Works 100%** for your vehicle's AI gunners/repair crew! | Vanilla client's own tank crew uses vanilla AI while that client drives | **Works 100%** for everyone |
| **Thin-Cover Wood Penetration, Human Over-Penetration & Aircraft Top-Attack AP (`"bh_ver"` Host-Assist)** | **Per-Shooter + Host-Assist** | Works for you & locally owned units | **Vanilla clients experience 100%!** Host applies thin-wood, human over-penetration & top-attack penetrations for unmodded teammates without double-damage. | **Works 100%** for everyone |
| **Multiplayer Scoreboard (`Kills`/`Deaths`/`Score`), Client Roadkills, Targeted Host MOTD & Battle Stat Sync** | **Host-Authoritative / Synced** | Scoreboard fix works for your kills/deaths; Roadkills & match stats sync when Host runs mod | **Vanilla clients experience 100%!** Unmodded friends can roadkill enemy bots, see sorted scoreboards, and receive faction-language welcome briefings & targeted WWII radio chat. | **100% synchronized** on Host & Clients |
| **Enclosed Tank Crew Blast & Airplane Canopy/Belly Armor** | **Per-Victim Owner** | Protects you & locally owned crew | Protects Host + **all Host-owned AI tank crews & pilots** | **Works 100%** for all players and AI |

---

## Automatic Multi-Mod Compatibility (`ModCompat`) Plugin-ID Reference

*Battle Hardened* defers initial scanning onto `IL2CPPChainloader.Finished` via [`ModCompat.cs`](../src/EasyRed2AI/Core/ModCompat.cs) so late-loading plugins are caught and overlapping hooks **non-destructively yield** without modifying your `.cfg` file:

* **Gameplay Companions (Auto-Yield + Live Delegation Bridges):**
  * **`AI Rescue System`** (`2ndarium.Rescue.System`): Auto-yields *Buddy Casualty Dragging* & *Anti-Dogpile Medic Triage* toggles AND connects a zero-allocation live delegation bridge (`ByRescuer`, `ByEscort`, `MedicCalls`) so *Battle Hardened* hands full locomotion/stance control of active rescuers, escorts, and dispatched medics to *AI Rescue System*.
  * ***Stix's UngodlyBallistics*** (`com.stixsworldhd.easyred2.ungodlyballistics`): Auto-yields *Realistic Vehicle Armor & Top-Attack AP* so its penetration, armor, and spall math has full priority.
  * ***Cochonnes Dynamic ER2 — Immersive HUD*** (`cochonnes.er2.immersivehud`): Auto-yields overlapping human reload-cancel while preserving `20/20 NativeDetours`, and connects a zero-alloc live bridge so the *HQ Radio Net* command overlay projects onto the Topographic / Atlas Map (`FullMap` + `TacticalMapApi.MapRect`) with live pan/zoom clipping.
  * ***Artillery Cooldown*** (`easyred2.artillerycooldown`): Auto-yields *AI Artillery Faction Cooldown* so external player/friendly/enemy team cooldowns take priority without dual-timer drift, while `[HarmonyPriority(Priority.High)]` on `Squad_GiveRadioRequest_Patch.Prefix` runs danger-close & target-value checks *before* `Artillery Cooldown` starts its 120s team timer.
* **Clean Companions (`0` yields needed):** *Gunplay Overhaul*, *Official BloodWorks v2.0.0* (*ImpactFX*, *Flesh Wounds*, *Gore*, *Death Animations*, *Reactive Ragdoll*, *Remove Stains* — with automatic smoke/water blood occlusion & render-queue normalization), *Realistic Effects*, *Cinematic Bleedout*, *Lights-Out Death Effect* (`ER2DeathScreenEffect` blackout `< 1s` death vanish guard + clean respawn release), *SSM v2.0.0*, *Cochonnes Dynamic ER2* modules (*Dynamic Weather*, *Immersive Effects*, *Advanced Medic*, *Enhanced Actions*, *Enhanced TPS*, *ER2 Rebuild*, *Score Tracker*), *Better Scopes*, *Turret Traverse Speeds*, *UngodlyGFX*, *Killstreak Announcer*, *CustomAudio*, *Audio Workbench*, and *ER2 Mod Manager*.
* **Heavy Overhauls** (*ER2 Realism Overhaul* `ca.antoi.er2.tacticalai` + `"Easy Red 2 Realism Overhaul"` fallback, *UngodlyAI*, *Advanced Combat Movement*, *ER-V 2.0 / ER2 Battle HUD* `local.er2.battlehud`): `ModCompat` inspects each `INativeDetour` target individually via `Harmony.GetPatchInfo()` (and yields `CompatYieldFlags.NativeDetours` + `PlaneAudioSmoothing` upfront for deferred-patching suites like `ER2 Battle HUD`), keeping Win64 native detours active on all uncontested methods (`20/20` when untouched) while falling back to HarmonyX on shared or deferred-patch stacks, skipping managed A\* node Harmony wrappers when pathing hooks yield, and yielding overlapping AI/vehicle hooks cleanly (`[YIELDED: <Mod>]` indicators + click-to-override in `F6` — including `27` `CompatYieldFlags` such as `BoundingOverwatch`, `ThinCoverPenetration`, `SmartApcDismount`, `ParachuteWindDrift`, `SpectatorHudRetention`, `ProceduralMicroCover`, and `AutoPeekOverCover` for *ER2 Realism Overhaul*). Clean companion entries also cover *ER V Company Gun Audio*, *ER V Map Color Grading*, *ER V Decal Drag Import* (`local.erv.decaldrop`), *ER2 Rock Traversal*, and *Operation Underground*.

---

## Automated Verification and Performance Profiling

Every edit compiles through a two-stage verification pipeline and is soak-tested in multi-hour live playtests (`0` mod errors):

### 1. Static Signature Checks, Memory-Leak Audit & Headless Simulations (`.\build.ps1 -Test`)
| Verification Stage | Scope | Verified Result |
| :--- | :--- | :--- |
| **IL2CPP Harmony, Native Detours & Animator Verifier** ([`VerifyPatches.cs`](../tools/verify_patches/VerifyPatches.cs)) | All `[HarmonyPatch]` classes, `Plugin.Load` duplicate/registration audit, `Win64` pure-AI `INativeDetour` targets (`shared=1`), `9` `_d__` coroutine targets (incl. `DeathPanel._RespawnAfter_d__6` & Lee-Enfield reload cancel), dual-branch `stable_interop` + `beta_interop` signature/TypeRef/MemberRef & `37` cross-branch enum drift checks, `[LOGIC CORE ERROR]` / `[STATIC STATE CONTRACT ERROR]` / `[COOP PLAYER CONTRACT ERROR]` / `[COMPAT CONTRACT ERROR]` / `[UTF8 MOJIBAKE CONTRACT ERROR]` / `[FACTION CONTRACT ERROR]` / `[VEHICLE HEALTH CONTRACT]` / `143` `FeatureDescriptor` gates, and Animator parameter/state literals vs. native `Soldier.asm` | **`252` HarmonyPatch signatures (`stable_interop` + `beta_interop`) + `20` native `INativeDetour` hooks + `392` TypeRefs / `2,178` MemberRefs + `37` enums verified (`0` mismatches)**; **`10` Animator string literals verified (`0` mismatches)** |
| **Static Memory-Leak & IL2CPP Safety Audit** ([`VerifyPatches.cs`](../tools/verify_patches/VerifyPatches.cs)) | All static `Dictionary<IntPtr, ...>` / `HashSet<IntPtr>` caches + `190` guarded static collections checked for `BattleStateRegistry` scene reset / eviction paths + forbidden stripped/generic IL2CPP traps | **`67` dictionaries & `32` sets verified (`0` leaks)**; **`190` guarded static collections**; **`46` `[CompatDomain]` patches**; **`15` Co-op bot-RPC call sites (`0` unthrottled)**; **`0` IL2CPP footguns** |
| **Pure Logic Core Contract Suite** ([`VerifyLogicCore.ps1`](../tools/verify_patches/VerifyLogicCore.ps1)) | `16` pure `System`-only `Logic/*.cs` policy modules covering vehicle seat priority, transport swaps, hull-damage ratios & sheltered repair hysteresis / reboard arbitration, tiered non-omniscient transport dismount & standoff scale (`Close`/`Balanced`/`Cautious`), tank hull facing / pillbox bailout / reverse-into-wall escape / tank unstick nudges, non-omniscient grenade avoidance / mission blast scaling / held-in-hand & first-impact friendly grace / kick tracking / cower ramp / committed escape lockout, biplane dive scaling & strafe pull-up floors, field casualty stabilization, anti-clip thresholds, historical faction surrender tiers & match-end ceasefires, vision/acoustics/voice-persona, order-bark repeat cooldowns, defender/night FOV preservation, under-fire wakes & engagement-cluster callout dedupe curves, cover/material/window dwell, trench & bluff beachhead anchoring, cover-seek radii & street-hazard diversion, bare-ground under-fire break, `Cautious` quiet attacker pacing, crouch-to-stand recovery, vaulting, trench step-off & unstick detours, combat/support hysteresis, player fire-lane hold-short, friendly-fire sidesteps & defensive/fire-lane smoke discipline & `220m` open attacker screening, true indirect artillery vs. direct-fire armor & MG belt resupply, AT/MG gun choice & open-mount ducking, HQ/Command Net, map side isolation, stale-snapshot macro director guard, defender counterattack & cap-contest release, Classic Operation retake/spread, geometric shoreline & Kuribayashi retake gating, defender straggler retake guard, leader-routine conquer retention & invader flag garrisons, mid-FPS adaptive tick floor, Bug Report Dumper duration/sanitization, Lights-Out / overlay-lock / hotkey protection, fail-closed DLC entitlement gating, and NativeDetours compat / raw-detour prologue guard & RO filename detection | **`192 passed, 0 failed`** |
| **Emergent H.A.R.M. Core Suite** ([`VerifyEmergentEngine.ps1`](../tools/verify_patches/VerifyEmergentEngine.ps1)) | `30` test groups covering doorway conga-line reflexes, `DangerStamp` harm relief, `CanHarm` armor immunity, `Safe(x,T)` gating, 2–3 ply chains, `IntentBoard`, `CanAid`, SL Bravery Aura & SL-death shock, doctrines (late-war Kuribayashi & 11 nation specials), `AiIndividualismScale` & roadside mid-route overwatch guards, CQB lock, `<= 16m` close-ambush fight-back & street cover priority, air CAS/CAP, crew weapon upgrades, scavenging, Co-op squadmate parity, human SL orders, bleed-out urgency, armor evasion, `CoverDiscipline` presets & `Cautious` attacker progression, cover settling / post-kill holds, outer-ring cap contesting, defensive vs. offensive tactical smoke discipline, anti-solo-charge cohesion, 3-tier drag-to-cover defensive medics & Tier 3/2/1 churn hysteresis stress gates | **`99 passed, 0 failed`** |
| **Slimmed Unity Engine Physics, Geometry, Vision & Armor Suite** ([`VerifyPhysicsAndAcoustics.ps1`](../tools/verify_patches/VerifyPhysicsAndAcoustics.ps1)) | `17` Unity/Engine-coupled slices paired with `Logic/*.cs`: zero-allocation acoustic ring buffer, player-parity gunfire/turret/near-miss & enemy vehicle engine acoustics + rain masking, ground probes, CQB standoff capsules, 9 Battle Atmosphere profiles, `1.5m–180m` over-wall & auto-peek geometry, vision/camo curves, Night Light difficulty slider, Enemy Uniform Disguise state machine, armor/FF/throwable arcs, adaptive ballistic throw solver & barrier anti-clip guards, `M`-map viewport clip & HQ payload, turret sandbag parapet vs. masonry clip, `v1.1.14` DLC entitlement & Cochonnes HeavyOverhaul guards, plus `v1.2.0` Stage 1–7 contracts | **`1,107 assertions passed (0 failures)`** |
| **Deterministic Battle Loss & Emergence Model + Emergent Path Auditor** ([`Run-BattleLossModel.ps1`](../tools/verify_patches/Run-BattleLossModel.ps1), [`Run-EmergentPathAudit.ps1`](../tools/verify_patches/Run-EmergentPathAudit.ps1)) | **`756` battles** (`252` scenarios × `3` seeds across **`237` real `StreamingAssets` missions** + `15` synthetics on `public` `buildid 27471949`, incl. full **17-mission `Iwo Jima` `1945` campaign & `Kuribayashi` scenario**; **`21/21` doctrines**, **`9` atmosphere directives**) + 5-pass contract/convergence & churn auditor | **`0` across all `8` zero-tolerance loss counters**; **`8/8` determinism (`100%`)**; **Path Audit: `CRITICAL:0 HIGH:0 MEDIUM:0 INFO:0`** |

### 2. Live `1920x1080` Benchmarks (`v1.2.8`, `v1.2.7`, `v1.2.6`, `v1.2.3`, `v1.2.2`, `v1.2.1`, `v1.2.0`, `v1.1.14` & `F8` A/B Baselines)

* **`v1.2.8` Live Verification Suite (`Iwo Jima` Steam `public` `buildid 27471949`, `1920x1080`, `PatchErrs=0`, `0` mod exceptions, `0` `[RED FLAG]`s across all A/B maps):**
  * **Realism Overhaul `v1.33.217` 3-Way Proof:** Default RO (`120s`, `12,366` frames, `106 FPS`, `Patches: 250/250 OK`, `ExtDetourSkips:0`, RO `HARMONY_RETAINED=2`), renamed RO DLL (`60s`, `10,340` frames, `180 FPS`, `Patches: 248/248 OK`, `ExtDetourSkips:2`), and clean standalone BH (`45s`, `4,102` frames, `150.2 FPS`, `0.29 ms/f`, **`NativeDetours: 20`**, `ExtDetourSkips:0`).
  * **Pillar A/B & `OvernightSuite`:** *Nettuno* `360s` (`173.5 FPS`, `0.34 ms/f`, `HvtSwitch 0->79`, `CqbNoTgt 81.8%->54.8%`), *Omaha Beach* `360s` (`202.7 FPS`, `0.30 ms/f`, `HvtSwitch 3->38`, `InCover 31.3%->41.6%`, `0` shoreline retakes), *Blackest Sands* `480s` (`250.6 FPS`, `0.30 ms/f`, `HvtSwitch 0->197`, `InCover 22.4%->36.6%`, `0` shoreline retakes), *French Fields* (`280.3 FPS` vs `243.3` Vanilla), *Kwajalein* (`277.3 FPS`, `0.28 ms/f`), *Tunisia South* (`304.9 FPS`, `0.26 ms/f`, `Stuck 8.4%` vs `25.9%`), *Stalingrad* (`236.6 FPS`, `0.27 ms/f`, `AI FF 1.00` vs `29.49`), *Anzio Cisterna* (`226.9 FPS`, `0.28 ms/f`, `Armor Muted 16.9%` vs `45.3%`).
  * **`1.5x` Stress, `ER2VehicleRealism v1.9.11`, Private Co-op/MP & `UiBannerQA`:** *Carentan* `1.5x` (`186.6 FPS`, `0.41 ms/f`, Path Audit `CRITICAL:0 HIGH:0 MEDIUM:0`), `DynER2_BH` (`224.4` / `116.8 FPS`, `NativeDetours=19`, `SmartFallbacks=1`, `DetourFails=0`), **Private Co-op/MP *Nettuno* (`180s`)** (`180.8 FPS`, `0.31 ms/f`, `NetSync[Flush:27,Sup:44,BotRPC:184/0]`), and **`UiBannerQA` (*Kwajalein*)** (`267 FPS`, `0.31 ms/f`, F6 Tab 5 Bug Report Dumper & 4-button bottom bar verified clean).

* **`v1.2.7` Live Overnight Verification Suite (`Iwo Jima` Steam `public` `buildid 27471949`, `1920x1080`, `PatchErrs=0`, `0` mod exceptions, `0` `[RED FLAG]`s across all A/B maps):**
  * **Iwo Jima (`Blackest Sands` `480s` A/B + `735s` full-match soak, `Airfield's Edge`, `Motoyama Killing Grounds`):** `239.3 FPS` (`0.31 ms/f` Mod CPU, `104,204` frames) & `259.6 FPS` (`0.29 ms/f`, `170,571` frames to natural `735s` match end, `BotRPC:166/0`), **`0` secured-shoreline retakes**, live Path Audit `CRITICAL:0 HIGH:0 MEDIUM:0`.
  * **4-Theater `OvernightSuite` + Beachhead/Conquest A/B (`300s–360s`):** **Kwajalein** `243.3 FPS` (`0.30 ms/f`, `Armor Muted 4.2%` vs `12.5%`, `Stuck 13.1%` vs `29.0%`), **Tunisia South** `336.3 FPS` (`0.25 ms/f`, `AI FF 0.79` vs `32.70`), **Stalingrad** `247.4 FPS` (`0.26 ms/f`, `Stuck 9.8%` vs `28.9%`), **Anzio: Cisterna** `222.3 FPS` (`0.28 ms/f`, `Armor Muted 13.6%` vs `25.9%`, `Stuck 10.7%` vs `23.5%`), **Omaha Beach** `209.2 FPS` (`0.31 ms/f`, `Stuck 16.0%` vs `41.6%`), **Anzio: Nettuno** `174.3 FPS` (`0.34 ms/f`), **Normandy: French Fields** `348.0 FPS` (`0.26 ms/f`, `Rapid AT 0.00` vs `1.19`).
  * **`1.5x` Stress, Private Co-op/MP & `ER2VehicleRealism v1.9.11` Compat Matrix:** **Normandy: Carentan (`1.5x`, `300s`)** `210.7 FPS` (`0.36 ms/f`, Path Audit `CRITICAL:0 HIGH:0 MEDIUM:0`), **Private Co-op/MP Nettuno (`180s`)** `205.6 FPS` (`0.31 ms/f`, `BotRPC:150/0`), **UiBannerQA** `307.6 FPS` (`0.25 ms/f`), and **`DynER2_BH` (`ER2VehicleRealism v1.9.11`)** `285.8 FPS` / `282.0 FPS` (`0.10–0.11 ms/f`, **`NativeDetours=19`**, **`SmartFallbacks=1`**, **`DetourFails=0`**, plus `300s` *Nettuno* `125.1 FPS` & *Cisterna* `167.6 FPS`).

* **`v1.2.6` Live Steam `public` (`Iwo Jima`, `buildid 27471949`, `1920x1080`, `1.0x` Bot Scale, `232/232` patches OK, `20/20` NativeDetours, `fastOffsets=16/16`, `PatchErrs=0`, `0` mod errors):**
  * **Iwo Jima — `Blackest Sands` (`sp_ME_Iwo Jima_a2jem0bj`, `29,580` frames):** **`395.1 FPS`** (`2.53ms` avg, `P99 205 FPS / 4.9ms`, Max `62.3ms`, `4` hitches `>28ms`, **`0.17 ms/f` Mod CPU** / `1.0%` of 60 FPS, `Net6 1.14 KB/f`, `IL2CPP 26.6 KB/f`, live Path Audit `CRITICAL:0 HIGH:0 MEDIUM:0`).
  * **Anzio — `Shores East of Nettuno` (`sp_ME_Anzio Rework_ib0rhfg6`, `1,713` frames):** **`117.6 FPS`** (`8.50ms` avg, `P99 61 FPS / 16.4ms`, Max `41.8ms`, `3` hitches `>28ms`, **`0.33 ms/f` Mod CPU** / `2.0%` of 60 FPS, `Net6 3.23 KB/f`, `IL2CPP 34.8 KB/f`, live Path Audit `CRITICAL:0 HIGH:0 MEDIUM:0` across `1,772` trace lines).

* **`v1.2.3` Live Steam `publicbeta` (`27387985`, `1920x1080`, `1.0x` Bot Scale, `230/230` patches OK, `20/20` NativeDetours, `PatchErrs=0`, `0` mod exceptions):**
  * **`Clearing Villeroux's Hills` (`sp_ME_Belgian Ardennes_7p6mo6v7`, `13,816` frames):** **`279.6 FPS`** (`3.58ms` avg, `P99 135 FPS / 7.4ms`, Max `360.6ms`, `2` hitches `>28ms`, **`0.31 ms/f` Mod CPU** / `1.9%` of 60 FPS, `Net6 1.58 KB/f`, `IL2CPP 27.5 KB/f`, live Path Audit `CRITICAL:0 HIGH:0 MEDIUM:0` across `2,541` trace lines).

* **`v1.2.2` Live Steam `public` (`1920x1080`, `1.0x` Bot Scale, `230/230` patches OK, `20/20` NativeDetours, `PatchErrs=0`, `0` mod exceptions):**
  * **`Anzio` (`Shores East of Nettuno`, `8,519` frames):** **`246.5 FPS`** (`4.06ms` avg, `P99 138 FPS / 7.2ms`, Max `53.0ms`, `1` hitch `>28ms`, **`0.26 ms/f` Mod CPU** / `1.6%` of 60 FPS, `Net6 1.49 KB/f`, `IL2CPP 47.2 KB/f`, live Path Audit `CRITICAL:0 HIGH:0 MEDIUM:0` across `978` trace lines).
  * **`Push to Aprilia` (`6,741` frames):** **`226.4 FPS`** (`4.42ms` avg, `P99 135 FPS / 7.4ms`, Max `62.6ms`, `3` hitches `>28ms`, **`0.32 ms/f` Mod CPU** / `1.9%` of 60 FPS, `Net6 1.96 KB/f`, `IL2CPP 52.2 KB/f`, live Path Audit `CRITICAL:0 HIGH:0 MEDIUM:0` across `1,220` trace lines).

* **`v1.2.1` Live Steam `public` (`1920x1080`, `1.0x` Bot Scale, `230/230` patches OK, `20/20` NativeDetours, `PatchErrs=0`, `0` exceptions):**
  * **`Anzio` (`Shores East of Nettuno`, `4,697` frames):** **`167.5 FPS`** (`5.97ms` avg, `P99 114 FPS / 8.7ms`, Max `58.6ms`, `2` hitches `>28ms`, **`0.26 ms/f` Mod CPU** / `1.6%` of 60 FPS, `Net6 2.44 KB/f`, `IL2CPP 46.9 KB/f`, live Path Audit `CRITICAL:0 HIGH:0 MEDIUM:0` across `935` trace lines).
  * **`Push to Aprilia` (`5,863` frames):** **`197.0 FPS`** (`5.08ms` avg, `P99 127 FPS / 7.9ms`, Max `67.8ms`, `3` hitches `>28ms`, **`0.33 ms/f` Mod CPU** / `2.0%` of 60 FPS, `Net6 2.52 KB/f`, `IL2CPP 54.5 KB/f`, live Path Audit `CRITICAL:0 HIGH:0 MEDIUM:0` across `925` trace lines).

* **`v1.2.0` Live `1920x1080` Verification (`BepInEx: 6.0.0-be.791`, `250` HarmonyPatch signatures across `60` files, `PatchErrs=0`, `0` BH errors):**
  * **Sword Beach `F8` Mid-Match A/B (`1.5x` Bot Scale, `AB_MID`):** **Pure Vanilla (`F8 OFF`)** `109.0 FPS` (`9.17ms` avg, `P99 94 FPS / 10.7ms`, Max `41.7ms`, `2` hitches, `Sol:181, Veh:65`, `11,446` frames) vs. **Battle Hardened (`F8 ON`)** **`174.4 FPS`** (`5.74ms` avg, **`P99 119 FPS / 8.4ms`**, Max `55.5ms`, `8` hitches, `Sol:116, Veh:65`, **`0.38 ms/f` Mod CPU** / `2.3%` of 60 FPS, `2.32 KB/f` Net6 / `1` GC, `18,301` frames).
  * **42.5m & 38m Public US East Stable Multiplayer Soaks (`BotScale 1.0`, `PatchErrs: 0`):** *Breakout: Clearing Cisterna* (`493,214` frames, **`194.7 FPS`**, **`0.29 ms/f` Mod CPU**, live Stable joiner, live 5-pass Path Audit `CRITICAL:0 HIGH:0 MEDIUM:0` across `39,147` trace lines) alongside *Shores East of Nettuno* -> *Push to Aprilia* (`390,246` focused frames, **`178.3 FPS`** steady / `190.3 FPS` raw, `P99 106 FPS / 9.4ms`, **`0.28 ms/f` Mod CPU**, `2.22 KB/f` Net6, `BotRPC:983/0` & `801/0`, graceful round-end exit `ExitCode=0`).
  * **Post-Fix `457eb53` Heavy Stress (`1.5x` Bots):** **Battle of Carentan** (`19,976` frames, **`148.1 FPS`** steady / `152.2` raw, `P99 81 FPS / 12.4ms`, **`0.41 ms/f` Mod CPU**) and **Cutting off Bastogne Private MP** (`13,862` frames, **`132.2 FPS`** steady / `139.5` raw, `P99 82 FPS / 12.2ms`, **`0.43 ms/f` Mod CPU**).
  * **7-Plugin Companion Stack (`Anzio`, `1.0x`, `20/20 NativeDetours`, `226/226` patches OK, `5,254` frames):** `AI Rescue System v2.0.0` (`Treating=True, Defending=True`), `Immersive HUD v1.6.8` (Topo/Atlas bridge + `Ctrl+F9`), `Advanced Weapon Handling v0.10.0`, `Easy Red Gate v1.4.62` (`Ctrl+F8`), `ER2 Survivability v1.12.0`, `ER2 Gore Enhanced v1.4.1`, `Modern UI Overhaul v1.0.2` — **`117.1 FPS`** steady (`8.54ms` avg, `P99 65 FPS / 15.5ms`, **`0.33 ms/f` Mod CPU**, `0` `[UnknownThirdParty]`).
  * **Cochonnes Heavy Overhaul Crash-Guard Stack (`Anzio`, `1.0x`, `244/244` HarmonyX patches OK, `6,356` frames):** `ER2 Enhanced AI v0.3.7` + `ER2 Vehicle Realism v1.9.11` — `NativeDetours: 0 (cfg:auto-yielded)`, **`141.3 FPS`** steady (`7.08ms` avg, `P99 89 FPS / 11.3ms`, **`0.27 ms/f` Mod CPU**, `0` crashes).
  * **Locked `30 FPS` Frame-Budget Check (`Shanghai`, `1.0x`, `898` frames):** **`29.9 FPS`** steady (`33.39ms` avg, `P99 29 FPS / 34.0ms`, **`0.74 ms/f` Mod CPU**).

* **`v1.1.14` Steam `publicbeta` (`2.1.2` / `buildid 27322365`) Live Smoke Benchmarks (`1920x1080`, `BepInEx: 6.0.0-be.791`, `225/225` patches + `20` NativeDetours OK, `PatchErrs=0`, `0` mod errors):**
  * **Anzio — `Shores East of Nettuno` (`1.0x` Uncapped, `7,407` focused frames):** **`171.0 FPS`** (`164.7 FPS` summary / `6.07ms` avg, `P99 106 FPS / 9.4ms`, Max `67.5ms`, **`0.27 ms/f` Mod CPU** / `1.6%` of 60 FPS, `34.0 KB/f` IL2CPP, `2.25 KB/f` Net6 / `0` GCs).
  * **Iwo Jima — `Blackest Sands` (`1.0x` Uncapped, `18,349` focused frames):** **`428.3 FPS`** (`408.2 FPS` summary / `2.45ms` avg, `P99 256 FPS / 3.9ms`, Max `60.3ms`, **`0.13 ms/f` Mod CPU** / `0.8%` of 60 FPS, `23.4 KB/f` IL2CPP, `1.09 KB/f` Net6 / `4` GCs).
  * **Pure HarmonyX `get_IsMoveTime` Repro (`Anzio`, `45s`, `EnableNativeDetours=false` + `EnableBoundingOverwatch=false`):** `243/243` HarmonyX patches OK, `NativeDetours: 0 (cfg:OFF)`, `0` crashes (`ExitCode: 0`).

* **`v1.1.13` Steam `publicbeta` (`2.1.2` / `buildid 27322365`) Live Smoke Benchmarks (`1920x1080`, `225/225` patches + `20` NativeDetours OK, `PatchErrs=0`, `0` mod errors):**
  * **Anzio — `Shores East of Nettuno` (`1.0x` Uncapped, `6,355` focused frames):** **`214.7 FPS`** (`212.1 FPS` summary / `4.71ms` avg, `P99 107 FPS / 9.4ms`, Max `63.3ms`, **`0.21 ms/f` Mod CPU** / `1.3%` of 60 FPS, `25.5 KB/f` IL2CPP, `1.90 KB/f` Net6 / `0` GCs).
  * **Iwo Jima — `Blackest Sands` (`1.0x` Uncapped, `8,925` focused frames):** **`386.7 FPS`** (`386.6 FPS` summary / `2.59ms` avg, `P99 229 FPS / 4.4ms`, Max `57.5ms`, **`0.13 ms/f` Mod CPU** / `0.8%` of 60 FPS, `25.7 KB/f` IL2CPP, `1.19 KB/f` Net6 / `3` GCs).

* **`v1.1.12` Steam `publicbeta` (`2.1.2` / `buildid 27322365`) Live Benchmarks (`1920x1080`, `PatchErrs=0`, `0` mod errors):**
  * **Iwo Jima — `Blackest Sands` (`1.0x` Uncapped, `12,089` focused frames):** **`403.7 FPS`** (`2.48ms` avg, `P99 219 FPS / 4.6ms`, Max `57.8ms`, **`0.13 ms/f` Mod CPU**, `25.1 KB/f` IL2CPP, `0.98 KB/f` Net6 / `0` GCs).
  * **Iwo Jima — `Blackest Sands` (`1.0x` Locked `30 FPS`, `899` focused frames):** **`30.0 FPS`** (`33.35ms` avg, `P99 30 FPS / 33.7ms`, **`0.42 ms/f` Mod CPU**, `0` Net6 GCs).
  * **Shanghai — `Towards the SNLF Barracks` (`1.0x` Locked `30 FPS`, `900` focused frames):** **`30.0 FPS`** (`33.36ms` avg, `P99 29 FPS / 33.9ms`, **`0.76 ms/f` Mod CPU**).

* **`v1.1.11` 24-Run Multi-Map A/B Battery (`1920x1080`, `PatchErrs=0`, `0` trace anomalies):**
  * **Uncapped `1.0x` (`0.14–0.30 ms/f` Mod CPU):** **Anzio** `221.0` vs `155.6 FPS` (`P99 116` vs `74 FPS`) | **Bastogne** `287.2` vs `177.3 FPS` (`P99 136` vs `95 FPS`) | **Omaha Beach** `185.7` vs `193.0 FPS` (`P99 122` vs `123 FPS`) | **Stalingrad** `291.5` vs `319.7 FPS` (`P99 153` vs `169 FPS`) | **Iwo Jima** `322.2` vs `392.2 FPS` (`P99 185` vs `265 FPS`).
  * **Heavy `2.0x` (~158–159 bots, Uncapped, `0.34–0.37 ms/f` Mod CPU):** **Cutting off Bastogne (`2.0x`):** `230.9` vs `231.3 FPS` (**`P99 118` vs `81 FPS`**) | **Omaha Beach (`2.0x`):** `176.7` vs `160.4 FPS` (**`P99 106` vs `104 FPS`**).
  * **Locked `30 FPS` (`1.0x` & `2.0x` on Bastogne, Stalingrad, Iwo Jima):** Held **`29.9–30.0 FPS`** (`P99 29–30 FPS / 33.4–34.0ms`, matching Vanilla) at **`0.29–0.58 ms/f` Mod CPU** across all `5` locked-30 runs.
* **`v1.1.9` Phase 2 Live Soak Metrics (`1920x1080`, `PatchErrs=0`, `0` trace anomalies):**
  * **Cutting off Bastogne (`1.0x` Uncapped):** **`185.6 FPS`** (`169.6` summary / `5.9ms`, `P99 16.4ms`, **`0.32ms/f` Mod CPU** vs `0.48ms/f` Phase 1; `F8 OFF` `236.5 FPS` / `0.10ms/f` vs `0.28ms/f` Phase 1).
  * **Cutting off Bastogne (`1.0x` Locked `30 FPS`):** **`29.7 FPS`** (`P99 29 FPS / 34.1ms`, **`0.57ms/f` Mod CPU**; `F8 OFF` `0.14ms/f`).
  * **Cutting off Bastogne (`2.03x` 140+ bots, Uncapped + Trace):** **`202.7 FPS`** (`201.2` summary / `4.97ms`, `P99 13.5ms`, **`0.37ms/f` Mod CPU**, **`0` trace anomalies**; `F8 OFF` `170.5 FPS` / `0.12ms/f`).
  * **Cutting off Bastogne (`2.03x` Locked `30 FPS`, `90s` Final Watchdog Soak):** **`29.9 FPS`** (`2,244` frames, `0.56ms/f` Mod CPU, `0` `.NET 6` GCs, **`0` trace anomalies**).
  * **Omaha Beach (`2.42x` ~173 bots, Uncapped + Trace):** **`204 FPS`** (`191.8` summary / `5.21ms`, `P99 10.7ms`, **`0.35ms/f` Mod CPU**, **`0` trace anomalies**).
* **`v1.1.8` Live Metrics (`1920x1080`, Steam Public Build `921`, `PatchErrs=0`, `0` pre-quit errors):**
  * **Private MP `Anzio` `UiShowcase`:** **`307.9 FPS`** (`3.25ms` avg, `P99 151 FPS / 6.6ms`, `0.41ms/f` Mod CPU over `1,523` focused frames, `0` focused hitches, `REAL_F6_OPEN=True`, visually verified `F5 Instant Action` + `HQ Radio Net` beside `PlayerList`).
  * **Unlocked `Anzio` (`-EnableTrace`, `90s`, `1,859` trace events):** Live `#48` churn audit — Tier 3 **`1.96/side-min`** (`6` events across 2 sides vs `~10/min` baseline), Tier 2 rapid `<= 6s` **`0.36/sq-min`** (vs `0.85/sq-min`), Tier 1 **`4.85/bot-min`** / rapid `<= 2.5s` **`2.76/bot-min`** (vs `12.8` / `10.5`, `CloseAcousticAlert` min gap `10.51s`).
  * **Locked 30 FPS `Shanghai #1`:** **`30.0 FPS`** (`33.32ms`, `P99 29 FPS / 34.4ms`, `0.93ms/f` Mod CPU, `0` `.NET 6` GCs, `0` hitches).
* **`v1.1.7` Live Metrics (`1920x1080`, Build `921`, `PatchErrs=0`, `0` pre-quit errors):** Locked 30 FPS `Shanghai` **`29.3 FPS`** (settling to **`30.0 FPS`** / `33.32ms`, `1.18ms/f` Mod CPU, `0` `.NET 6` GCs) · Uncapped `Anzio` **`154.6 FPS`** (`0.86ms/f`) · Private MP `Anzio` **`198.3 FPS`** (`0.47ms/f`) · `Roi Namur` (`Landing at Namur`, `0` pre-quit errors) · Official BloodWorks v2.0.0 6-Mod Stack `Anzio` **`172.2 FPS`** (`0.43ms/f`, `0` `.NET 6` GCs, `6 Clean Companions / 0 yields`, `7` occlusion bridge hooks armed).

Live uncapped `F8` Mid-Match A/B benchmarks captured via `EasyRed2BenchRunner` (`NativeDetours: 28`, `PatchErrs: 0`, `aiCoreFocused=1`) across `1.0x` standard scale (`90s ON -> 90s OFF`) and `2.0x` heavy stress (`120s ON -> 120s OFF`):

| Map & Bot Scale | Pure Vanilla (`F8 OFF`) | Battle Hardened (`F8 ON`) | Mod CPU / `.NET 6` GC (`F8 ON`) |
| :--- | :---: | :---: | :---: |
| **Omaha Beach** (`1.0x`) | `217.5 FPS` (`4.60ms`, `P99 108 FPS`) | `208.9 FPS` (`4.79ms`, **`P99 109 FPS`**) | `0.48 ms/f` / `1.40 KB/f` (**`0` GCs**) |
| **Cutting off Bastogne** (`1.0x`) | `172.3 FPS` (`5.80ms`, `P99 102 FPS`) | `195.3 FPS` (`5.12ms`, **`P99 112 FPS`**) | `0.46 ms/f` / `1.20 KB/f` (**`0` GCs**) |
| **Struggle for Mamayev** (`1.0x`) | `219.2 FPS` (`4.56ms`, `P99 126 FPS`) | `256.0 FPS` (`3.91ms`, **`P99 135 FPS`**) | `0.41 ms/f` / `1.02 KB/f` (**`0` GCs**) |
| **Cutting off Bastogne** (`2.0x`, `171–253` bots) | `136.3 FPS` (`7.34ms`, `P99 78 FPS`) | `185.1 FPS` (`5.40ms`, **`P99 95 FPS`**) | `0.56 ms/f` / `1.53 KB/f` (**`0` GCs**) |
| **Struggle for Mamayev** (`2.0x`, `146–261` bots) | `138.4 FPS` (`7.22ms`, `P99 80 FPS`) | `206.9 FPS` (`4.83ms`, **`P99 101 FPS`**) | `0.56 ms/f` / `1.36 KB/f` (**`0` GCs**) |

### 3. In-Game Flight Recorder Telemetry & Zero-Trust Verification
* **Opt-In Diagnostics:** `43`-bucket [`HitchProfiler`](../src/EasyRed2AI/Core/HitchProfiler.cs) (`HitchAutopsy` + `15s` `[HitchSummary]`), **Live Performance & Mod CPU Overlay**, lock-free [`BotActionTrace`](../src/EasyRed2AI/Core/BotActionTrace.cs) (`InspectInterop.dll --trace <BotId|sq:SqId|ev:Kind>`), `[MatchSummary]`, `PatchErrs`, and a `6`-detector runtime `AnomalyWatchdog` — all **`OFF` by default**.
* **Reproducible CLI Compare:** Run `dotnet tools/gen_interop/InspectInterop.dll --hitch-compare` to output a Markdown/BBCode `F8 OFF` vs. `F8 ON` comparison from `LogOutput.log`. Full guide in **[`docs/PERFORMANCE_BENCHMARKING.md`](PERFORMANCE_BENCHMARKING.md)**.
* **Test Hardware Transparency:** Live profiling runs captured on **AMD Ryzen 7 9800X3D, Radeon RX 7900 XTX, 64 GB RAM, Windows 11 Pro**. Engine optimizations use primitive `IntPtr` handle caches (`SoldierFastHandles` / `VehicleFastHandles`), stride-capped cover scans & octant-cached cover probes (`<= 16` uncached/frame), background JIT prewarming, progressive vault slope backoff, automatic `< 40 FPS` brain-tick backoff, RPC rate-limiting, and `45 FPS` unfocused Co-op Host cap. Keep `F5` **Bot Scale** near `100%` on older CPUs.

---

## Building From Source

Run [`build.ps1`](../build.ps1) from PowerShell (auto-discovers your Steam `Easy Red 2` installation and `.NET 6` Roslyn compiler, compiles all **60 files** under [`src/EasyRed2AI/`](../src/EasyRed2AI/), runs [`VerifyPatches.cs`](../tools/verify_patches/VerifyPatches.cs), and refreshes `tools/er2_cache/mod_index.md`). Add `-Test` to run `VerifyLogicCore.ps1`, `VerifyEmergentEngine.ps1`, `VerifyPhysicsAndAcoustics.ps1`, `Run-EmergentPathAudit.ps1`, and the **756-battle (`public` incl. Iwo Jima) Deterministic Battle Loss & Emergence Model**:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Test -Deploy
```
