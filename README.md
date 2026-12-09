# Easy Red 2: Battle Hardened (`v1.1.8`)
*H.A.R.M. 3-Tier Emergent Decision Engine, Humanized Vision & Footstep Hearing, 9 Battle Atmosphere Directives, Asymmetric Danger Stamps, Radioman Intel Nets, 15-Minute Veterancy, 30 Personalities & Combined-Arms Overhaul*

**COMPATIBILITY: Built & Tested on Easy Red 2 Steam Public (Stable) Only**

**Also shared on:** **[Nexus Mods](https://www.nexusmods.com/easyred2/mods/180)** · **[Steam Community Guide](https://steamcommunity.com/sharedfiles/filedetails/?id=3852152723)** · **[Steam Discussions](https://steamcommunity.com/app/1324780/discussions/0/564801369037487413/)** · **[Official ER2 Discord (`||mod-sharing`)](https://discord.com/channels/778000642932211752/1579279784632918086)**

**[What Is Battle Hardened](#what-is-battle-hardened)** · **[Screenshots & Live A/B](#screenshots-and-live-ab-showcase)** · **[Why Vanilla Needed That Push](#why-vanilla-easy-red-2-needed-that-extra-push)** · **[Install & Mod Compatibility](#installation-and-mod-compatibility)** · **[Multiplayer Matrix](#multiplayer-compatibility-matrix)** · **[What Changes In-Game](#what-changes-on-the-battlefield)** · **[H.A.R.M. Architecture & Personalities](#harm-emergent-decision-engine-and-personalities)** · **[Doctrines & Personalities Guide](docs/doctrines-and-personalities.md)** · **[Hotkeys](#in-game-hotkeys-and-menus)** · **[Verification & Performance](#automated-verification-and-performance-profiling)** · **[Reporting Bugs](#reporting-bugs-and-diagnostic-logs)** · **[Engineering Deep-Dive](docs/design-and-justifications.md)** · **[Changelog](CHANGELOG.md)**

---

## What Is Battle Hardened

***Battle Hardened*** is a **tactical AI realism, Co-op, and combat immersion overhaul** for *Easy Red 2* (BepInEx 6 IL2CPP).

**Built for realism, not artificial difficulty — zero aimbots, zero 360° ESP, zero HP bloat.**  
*Battle Hardened* is not a "hardcore laser-bot" mod. Powered by **H.A.R.M. (*Heuristic Action & Risk Model*)**, our custom 3-Tier Emergent Decision Engine gives bots real human sight cones, footstep acoustics, reaction delays, fear, and self-preservation—so sneaking, flanking armor, and knocking out enemy Radiomen or Officers genuinely pay off while your own teammates fight smarter beside you (the previous legacy GOAP architecture is archived on the `GOAP` git tag).

* **Co-op Host-Only Friendly**: Host for **unmodded vanilla friends** (they experience the upgraded AI, resurrected vanilla voice lines, Host-Assist wood/top-attack penetration, and targeted radio/welcome briefings with zero install) or play **100% client-side** on vanilla servers.
* **Built for `140+` Bot Battles (`60 FPS` Target + Live Self-Verification)**: Zero-allocation bit-packed stimulus & world structs, `20` Win64 pure-AI/pathing/vehicle-AI native `INativeDetour` hot-path hooks (`EnableNativeDetours` toggle; shared FX, ballistics, audio, and HUD hooks use 100% HarmonyX chaining for multi-mod safety), chunked world/inventory snapshots, `43`-bucket `Stopwatch` flight recording, `68` static `IntPtr` dictionaries & `28` sets verified leak-free, automatic `< 40 FPS` brain-tick backoff, and an opt-in **Live Performance & Mod CPU Overlay** (`F6 -> Tab 5`) so you can verify exact `ms/frame` cost (`0.41–1.18ms/f`, `0` `.NET 6` GCs) mid-battle against `F8` Vanilla.
* **100% Live-Configurable (`F6`, Main Menu & In-Battle) & Toggleable (`F8`)**: Tune or disable **`129` options** across **5 tabs** from the Main Menu or mid-match via `F6` (`BepInEx\config\com.antigravity.easyred2.humanai.cfg`), or press **`F8`** at any moment to switch cleanly back to 100% vanilla behavior without restarting. Includes **Automatic Multi-Mod Compatibility** (re-evaluated automatically after `IL2CPPChainloader.Finished` so late-loading plugins are always caught) with `[YIELDED: <Mod>]` indicators and session overrides.

---

## Screenshots and Live A/B Showcase

| Overhead Command Net A/B (`F8 OFF` vs `F8 ON`) | Live `F8` Performance & Mod CPU Proof |
| :---: | :---: |
| ![Overhead Command Net A/B](docs/images/ab-beach-comparison.jpg) | ![Live F8 Perf Proof](docs/images/perf-ab-proof.jpg) |
| **Ground H.A.R.M. Inspector (`AdvanceBound` + Smoke)** | **Command Net + Live `8/8` Cyan A\* Hedgerow Paths** |
| ![Ground H.A.R.M. Inspector](docs/images/ground-harm-inspector.jpg) | ![Command Net A* Paths](docs/images/command-net-astar.jpg) |
| **`F6` 5-Tab Live Feature Menu (`124` Options)** | **`F5` Playlist & Bot-Scale Picker + `F10` Telemetry** |
| ![F6 Config Menu](docs/images/ui-f6-config-menu.jpg) | ![F5 & F10 QoL Suite](docs/images/ui-f5-f10-qol.jpg) |

---

## Why Vanilla Easy Red 2 Needed That Extra Push

Vanilla *Easy Red 2* puts **140+ infantry, tanks, halftracks, artillery, and aircraft** onto large destructible battlefields at 60 FPS using lightweight stateless shortcuts in `GameAssembly.dll`. Once you slow down and watch individual squads in a firefight, several structural gaps appear:

| Area | What Vanilla Does Under the Hood | How *Battle Hardened* Fixes It |
| :--- | :--- | :--- |
| **Reaction & Brain Ticks** | `Creature.ProcessSequentialUpdates` ticks **only 1 unit per frame**, leaves unengaged bots waiting `1–2s+` round-robin, hides behind a `2.5s` `alertStartTime` freeze, stalls `aimingEnemy` a full cycle after turning onto target, and gates moving shots with a 2s ON/OFF parity flip. | **Single-Authority Human Reaction (`0.12s–0.65s`)**: live `aimingEnemy` refresh upon muzzle alignment, single-pass `SetAlertedFor` cold-alert unlock, close frontal (`<= 25m`, `±85°`) & acoustic (`<= 18m`) urgent wakes (leaving rear stealth crouch/prone flankers untouched), moving off-axis (`<= 10m`) halt & forward (`<= 14m`) CQB fire, and `0.12s–0.28s` point-blank human reflex floor (`<= 0.35s` CQB, `<= 0.65s` mid/long). |
| **Sight Cones, Footsteps & Stealth** | When hidden, prone visibility is `37m`. The instant *any* squadmate fires (`IsEnemyAwareOfThisSquad`), every member jumps to **`300m` detection** and alerted bots skip FOV checks completely (**360° eyes in the back of their head**, even inside buttoned tanks!). | Preserves stance stealth (`150m` Standing / `80m` Crouched / `40m` Prone), reveals **only the soldier who fired** for `4.0s`, applies a continuous human **"Squint" cone** (`<= 12m` close awareness narrowing smoothly to `±32°` long range), adds **player-parity acoustics** (`<= 17m`/`9.5m` crouch-silent footsteps, `200m` small arms / `340m` tank guns, `9.5m`/`12m` near-miss cracks, `<= 155m` enemy tank engines damped by rain & volume-scaled gunfire, grenades & artillery blasts — never hearing farther than players), and gives enclosed tank gunners narrow optical slits fed by a **`0.65s–1.48s` Commander Intercom handoff**. |
| **Self-Preservation & Pathing** | Bots holster rifles to bandage in front of shooters, throw blind smoke backward along `LookRotation()`, get trapped on 2nd-story ruined floors or inside deep trenches, stand on the *enemy-facing side* of walls, walk under rolling friendly tanks, and mag-dump rifles & frag grenades at Tiger armor. | **Survival comes first**: **H.A.R.M.** two-speed reflexes, ballistic smoke screening toward real ground threats, gunfire-driven leeward walls, cover-before-bandaging (`CanSafelyBandageNow`), `Layer 14` vaulting + `<= 6.2m` elevated drop-off & trench escape (+ last-resort stuck surrender), moving-tank danger corridors, threat-arc Tank Fear, and shell-shock surrender/liberation. |
| **Teamwork & Macro Play** | Squads fight with static distance checks, abandon flags the second they're captured, camp *outside* capture circles, charge blindly into doorway conga-line killzones, and never depend on a Radioman to talk to HQ or armor. | **H.A.R.M. 3-Tier Chain of Command** with radio-honest asymmetric **Danger Stamps** (`H_proj`), Squad Leader **Bravery Aura & SL-Death Shock**, strict missing-SL **Command Succession**, Radioman-gated **Command Net**, inside-circle garrisons, NCO balks & smoke pivots, and combined-arms armor/air support. |

---

## Installation and Mod Compatibility

| Property | Details |
| :--- | :--- |
| **Target Branch** | Steam `public` (Default Stable Branch; Beta branch YMMV) |
| **Confirmed Game Version** | **Easy Red 2 — Game Build `921`** (Steam Build ID `26375879`, Unity `2022.3.62f3` IL2CPP x64) |
| **Mod Loader** | **[BepInEx 6 Bleeding Edge (`BepInEx-Unity.IL2CPP-win-x64`, build `#791`+)](https://builds.bepinex.dev/projects/bepinex_be)** *(Windows, Linux/Steam Deck via Proton, & Experimental macOS)* |
| **Last Confirmed Build & Suite Date** | **December 8, 2026** (`2026-12-08`) |

Download your preferred package from the **[Releases](https://github.com/sudravirodhin/easy-red-2-ai/releases)** page (or **[Nexus Mods](https://www.nexusmods.com/easyred2/mods/180)** for Quartermaster / `Plugin-Only.zip` installs):

### 1-Click Auto-Updating Launcher (`Launch-BattleHardened.bat`) — *Recommended*
Download **[`Launch-BattleHardened.bat`](Launch-BattleHardened.bat)** (run it from anywhere on Windows, or create a Desktop shortcut to it):
* Automatically locates your Steam `Easy Red 2` folder, checks GitHub Releases for the latest version (`SHA-256` & version verified in `< 1s`), updates `EasyRed2HumanAI.dll` only when a newer release is available (or installs the full `*-with-BepInEx.zip` bundle on a fresh vanilla install), and **launches *Easy Red 2* via Steam automatically**.
* If you only want to update without launching the game, run **[`Update-BattleHardened.bat`](Update-BattleHardened.bat)** instead.

### Option A: With BepInEx Included (`EasyRed2HumanAI-v1.1.8-with-BepInEx.zip`) — *For Manual Fresh Installs*
Includes **[BepInEx 6.0.0-be.791 (Unity.IL2CPP-win-x64)](https://builds.bepinex.dev/projects/bepinex_be)**, the `.NET 6` runtime, Unity `2022.3.62` base libraries, pre-generated IL2CPP `interop` assemblies for Easy Red 2 Build `921`, `EasyRed2HumanAI.dll`, and `Launch-BattleHardened.bat` / `Update-BattleHardened.bat` (with no other third-party mods).
1. Open your **Easy Red 2** installation folder (e.g. `Steam\steamapps\common\Easy Red 2`, where `Easy Red 2.exe` is located).
2. Extract all contents of `EasyRed2HumanAI-v1.1.8-with-BepInEx.zip` directly into the `Easy Red 2` folder.
3. Launch the game via Steam or `Launch-BattleHardened.bat`!

### Option B: Without BepInEx / Plugin Only (`EasyRed2HumanAI-v1.1.8-Plugin-Only.zip` or `EasyRed2HumanAI.dll`)
For users who already have **[BepInEx 6 Bleeding Edge (`BepInEx-Unity.IL2CPP-win-x64`)](https://builds.bepinex.dev/projects/bepinex_be)** installed:
1. Download `EasyRed2HumanAI-v1.1.8-Plugin-Only.zip` (or `EasyRed2HumanAI.dll` directly).
2. Place `EasyRed2HumanAI.dll` into:
   ```text
   Easy Red 2\BepInEx\plugins\EasyRed2HumanAI.dll
   ```
   *(Using **[Quartermaster - ER2 Mod Manager](https://www.nexusmods.com/easyred2/mods/107)**? Import `EasyRed2HumanAI-v1.1.8-Plugin-Only.zip` directly in Quartermaster's Mods tab—do not import `with-BepInEx.zip`.)*

### Linux & Steam Deck Setup (via Steam Proton)
`EasyRed2HumanAI` works out of the box on **Linux Desktop** and **SteamOS / Steam Deck** with 100% Windows Co-op cross-play compatibility by running the Windows IL2CPP build under **Proton**:
1. **Force Proton in Steam** *(do not use the native Linux runtime, as BepInEx IL2CPP hooks `Easy Red 2.exe` / `GameAssembly.dll`)*:
   * Right-click **Easy Red 2** in Steam → **Properties** → **Compatibility**.
   * Check **"Force the use of a specific Steam Play compatibility tool"** and select **Proton Experimental** or **Proton 9.0+**. Let Steam finish downloading `Easy Red 2.exe`.
2. **Extract the Mod**:
   * Right-click **Easy Red 2** → **Manage** → **Browse local files** (`~/.steam/steam/steamapps/common/Easy Red 2/`).
   * Extract **`EasyRed2HumanAI-v1.1.8-with-BepInEx.zip`** directly into that folder (`winhttp.dll`, `doorstop_config.ini`, `dotnet/`, and `BepInEx/` next to `Easy Red 2.exe`).
3. **Add the Wine DLL Override Launch Option** *(Required on Linux/Proton so Wine loads BepInEx's `winhttp.dll` proxy)*:
   * In Steam → **Easy Red 2** → **Properties** → **General** → **Launch Options**, paste:
     ```bash
     WINEDLLOVERRIDES="winhttp=n,b" %command%
     ```
4. Launch the game! Verify `BepInEx/LogOutput.log` shows `Easy Red 2 - Battle Hardened v1.1.8 loaded!`. Both Windows and Linux/Proton players can Host or Join each other's Co-op lobbies. *(Also see [docs/MACOS_EXPERIMENTAL.md](docs/MACOS_EXPERIMENTAL.md) for Apple Silicon macOS testing.)*

### Switching to Vanilla or Uninstalling (`Uninstall-BepInEx-Mod.bat`)
Included in `EasyRed2HumanAI-v1.1.8-with-BepInEx.zip` (and in the root of this repository) is **[`Uninstall-BepInEx-Mod.bat`](Uninstall-BepInEx-Mod.bat)**. Run it inside your `Easy Red 2` folder when the game is closed to:
* **`[1] Play Vanilla Temporarily`**: Backs up `BepInEx`, `dotnet`, and `winhttp.dll` into `_BepInEx_Disabled_Backup\` so the game runs 100% vanilla without losing configs or plugins.
* **`[2] Restore Modded Game`**: Restores everything from `_BepInEx_Disabled_Backup\` in one click.
* **`[3] Uninstall Completely`**: Permanently deletes BepInEx and installed files.
*(Tip: Press **`F8`** in-game to disable the AI mod mid-match without restarting!)*

### Automatic Multi-Mod Compatibility (`ModCompat`)
*Battle Hardened* automatically scans loaded BepInEx plugins at startup via [`ModCompat.cs`](src/EasyRed2AI/Core/ModCompat.cs) and **non-destructively yields** overlapping hooks without modifying your `.cfg` file:
* **Gameplay Companions (Auto-Yield + Coexist Cleanly)**:
  * **`AI Rescue System`** (`2ndarium.Rescue.System`): Auto-yields our *Buddy Casualty Dragging* & *Anti-Dogpile Medic Triage* toggles AND connects a zero-allocation live delegation bridge (`ByRescuer`, `ByEscort`, `MedicCalls`) so *Battle Hardened* hands full locomotion/stance control of active rescuers, escorts, and dispatched medics to *AI Rescue System*.
  * ***Stix's UngodlyBallistics*** (`com.stixsworldhd.easyred2.ungodlyballistics`): Auto-yields our *Realistic Vehicle Armor & Top-Attack AP* hook so its penetration, armor, and spall math has full priority.
  * ***Cochonnes Dynamic ER2 — Immersive HUD*** (`cochonnes.er2.immersivehud`): Auto-yields overlapping human reload-cancel while preserving `20/20 NativeDetours`, and connects a zero-alloc live bridge so the *HQ Radio Net* command overlay projects onto the Topographic / Atlas Map with live pan/zoom clipping.
* **Clean Companions (`0` yields needed)**: *Gunplay Overhaul*, *BloodWorks* (*ImpactFX*, *Flesh Wounds*, *Gore*, *Death Animations*, *Reactive Ragdoll*, *Remove Stains*), *Realistic Effects*, *Cinematic Bleedout*, *Lights-Out Death Effect* (live blackout sync keeps kill attribution crisp with zero IMGUI bleed), *Cochonnes Dynamic ER2* modules (*Dynamic Weather*, *Immersive Effects*, *Advanced Medic*, *Enhanced Actions*, *Enhanced TPS*, *ER2 Rebuild*, *Score Tracker*), *Better Scopes*, *Turret Traverse Speeds*, *UngodlyGFX*, *Killstreak Announcer*, *CustomAudio*, *Audio Workbench*, and *ER2 Mod Manager*.
* **Heavy Overhauls** (*Realism Overhaul*, *UngodlyAI*, *Advanced Combat Movement*): Auto-Mod Compatibility inspects every `INativeDetour` method individually via `Harmony.GetPatchInfo()`, keeping Win64 native detours active on all uncontested methods (`(20/20 NativeDetours)` when untouched) while automatically falling back to HarmonyX only on methods shared with another mod, skipping managed A* node Harmony wrappers when pathing hooks yield, and yielding overlapping AI/vehicle hooks cleanly. *(You can still view/override yielded toggles or turn OFF `Auto-Mod Compatibility` in `F6`.)*

---

## Multiplayer Compatibility Matrix

Whether you are **joining a 100% vanilla server as a modded client**, **hosting a server for vanilla friends**, or running the mod on **both Host and Clients**, here is how every feature behaves over Photon (`PUN2`):

| Feature / System | Category | Joining a Vanilla Server (Client-Only Mod) | Hosting for Vanilla Friends (Host-Only Mod) | Host + Clients Both Modded |
| :--- | :--- | :--- | :--- | :--- |
| **Plane Engine Loop De-Throbber** (`EnablePlaneAudioSmoothing`) & **Individualistic Voice Pitch** (`EnableDynamicSoldierVoicePitch`) | **100% Client-Side Audio** | **Works 100%** for you | Host hears smoothed plane audio & deterministic soldier voice pitch; vanilla clients hear vanilla audio | **Everyone** hears smoothed plane audio & per-bot pitch |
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

## What Changes on the Battlefield

### 1. H.A.R.M. Single-Authority AI & Asymmetric Squad Dynamics ([`Modules/Emergent/`](src/EasyRed2AI/Modules/Emergent/) & [`Modules/Goap/`](src/EasyRed2AI/Modules/Goap/))
* **Unified 3-Tier Emergent Decision Engine ([`EmergentDecisionCore.cs`](src/EasyRed2AI/Modules/Emergent/EmergentDecisionCore.cs), [`EmergentRuntimeBridge.cs`](src/EasyRed2AI/Modules/Emergent/EmergentRuntimeBridge.cs))**: Replaces separate legacy pre-GOAP movement interceptors with **one single tactical authority** per soldier, tank, and aircraft driven by two terminal goals (**`Survive`**, **`Win`**), one platform-gated lethality lever (**`CanHarm > 0`** so riflemen facing heavy tanks evade or smoke instead of suiciding), **two-speed survival reflexes**, **commitment hysteresis** (zero flip-flop thrashing), **bounded `2–3` ply chains**, **`Safe(x, T)` duration gating**, **`IntentBoard` exclusive mutexes / `CanAid` helper caps**, and **`v1.1.0` Nation Specials & Late-War Kuribayashi Defense-in-Depth** (disabling wasteful late-war IJA banzai charges in favor of emplacements & ambushes).
* **Radio-Honest Asymmetric Danger Stamps & Doorway Reflex**: Real friendly casualties and heavy penetrations write directional/weapon-classified danger impulses (`SmallArms`, `ExplosionHE`, `AntiTank`, `Artillery`) into each side's `DangerStampRing`. Fresh (`4m`) doorway casualties immediately halt follower conga-lines (`DoorwayFreshCasualty -> SeekCover` or `PopSmoke`), while enemy casualty stamps emit **Enemy Harm Relief** surges inviting local suppression & flanking pushes—both strictly visible only inside radio range until squad runners or HQ relays connect.
* **Squad Leader Bravery Aura, SL-Death Shock & Command Succession**: Alive officers and aggressive acting leaders project a proximity-scaled **Bravery Aura** tightening squad grit and pushing borderlines forward (`ComputeLeaderBraveryAura`). When an SL is killed, downed, or surrenders, survivors suffer a decaying **`20s` SL-Death Morale Shock** (`LeaderShockPeak` / `LeaderShockUntil`). When a squad's SL is actually missing/lost (never at vehicle/APC/plane spawn and locked out after one succession attempt until another SL goes missing), the next acting leader—**player or AI identically**—has a veterancy-scaled chance (`20%` Recruit / `30%` Vet I / `45%` Vet II / `60%` Vet III ★) via **Command Succession** to step up into `[Spearhead]`, `[Tactician]`, or `[Old Guard]`, softening morale shock and notifying the player.
* **Emergent Field Radios, Medic Kits, Primary Upgrades & Bailed Crew Scavenge**: Surviving squadmates inherit fallen **friendly or captured enemy field radios** (`Soldier.SetWerable` + retuned freq) and atomic **3-of-3 syringe kits**, drag wounded buddies out of projected killzones (`pHarm < 0.35`), deploy AT mines / satchel charges safely (`9m` clear step-back), and let **pistol/SMG-disarmed or bailed vehicle crews** urgently upgrade to dropped rifles/SMGs from corpses both before and after joining infantry squads (`NeedsPrimaryWeaponUpgrade`).
* **Player-Parity Footsteps, Gunfire/Turrets & Enemy Tank Engine Hearing (`<= 155m`) + 4 Resurrected Vanilla Voice Lines**: Zero-allocation acoustic ring buffers and `10 Hz` cached engine listeners detect standing sprints (`<= 17m`), walks (`<= 9.5m`), small arms (`200m`), turret cannons (`200m–340m`), explosions (`235m/290m`), near-miss bullet cracks (`9.5m/12m`), and enemy tank/vehicle engines (`<= 155m` moving, `<= 55m` idling) while staying strictly below player hearing caps, keeping crouch-walk/prone stealth quiet, and scaling acoustic ear-ringing/masking smoothly across rain, local weapons fire, grenades (`<= 45m`), and heavy artillery blasts (`<= 75m`). Wires **`492` unused universal vanilla voice clips (`48/48` sets)** (`iVeBeenHit`, `attackThatTank`, `attackThatVehicle`, `yes` + safe fallback) over Photon `SyncSay` with deterministic per-soldier **Voice Pitch Personality** (`0.92x–1.08x`).

### 2. Infantry Self-Preservation, Ballistic Smoke & Obstacle Escape ([`Modules/Infantry/`](src/EasyRed2AI/Modules/Infantry/))
* **Committed Fire-and-Movement, Calmer Cover Commitment, Leeward Cover, Crossfire & Squad Building Strongpoints**: Alternates locked **upright sprints (`4.8s–6.8s`)** with **kneeling firing halts (`3.7s–5.35s`)**, holds intact cover through minimum attacker dwells (`4.0–7.0s`) and long defender/vantage watches (`15–40s`) breaking only on local directional threats (`<= 24m` acoustics / flankers / fire) rather than map-wide heat, yields Euclidean canal bounds to vanilla A\* bridge paths (`DoesStraightLineCrossDeepWater`), claims **multi-node indoor Building Strongpoints (`BldgGarr` / `BunkDn`)**, yields friendly helmet/torso fire cones, and deduplicates squad smoke throws spatially.
* **Unified Ballistic Smoke Intercept (Fixes Opposite-Direction Smoke)**: Fixes native `Soldier.Throw` -> `<InstantiateAndThrowAfter>d__594` falling back to `Soldier.LookRotation()` whenever `aimTarget == null` or `CalculateBallisticThrow` exceeded max range. Both mod (`ExecuteGoapThrowSmokeScreen`, retreat smoke) and vanilla (`SoldierAI.SequentialUpdate`) smoke throws are intercepted and clamped inside exact ballistic arc range along the line between the thrower and a verified ground threat (filtering out aircraft and blocking blind indoor/backward throws).
* **Upper-Floor Cliff Step-Off (`<= 6.2m`), Trench Escape, Vaulting & Last-Resort Surrender**: Combines `Layer 14` (`InvisibleTrepassableWall`) parapet vaulting with safe trench drop-in (`TryStepOffIntoTrench`), wide `6.5m` room/trench entrapment tracking (so small-room pacing doesn't reset unstick counters), survivability-aware **2nd-story ledge drops & window drop-vaults** (`<= 6.2m` matching native ER2 `groundLeaveY` fall physics, `3.2m` if bleeding), widened stuck trench-parapet slope tolerances, bridge drop-off guards (`GetSpacingFromSquad`), and clean **last-resort `"stuck_trapped"` surrender** after `>= 45s` entombed (excluded from AI liberation dogpiles).
* **Decisive Melee & Dynamic Surrender**: Mounts integrated bayonets cleanly without RPC bursts, extends un-bayoneted AI `MeleeDamageCR` reach (`0.37m -> 0.95m`, `1.45m` over tripods), stops CQB spin/whiff loops, fixes downed-casualty vs. surrender standing-zombie bugs, and enables dynamic shell-shock surrender & liberation for isolated overwhelmed troops.

### 3. Relentless Objective Play, HQ Command Net & Spawn Rescue ([`Modules/MacroAndVehicles/`](src/EasyRed2AI/Modules/MacroAndVehicles/))
* **Both Armies Play to Win, Coordinated Counterattacks & 9 Battle Atmosphere Directives (`Per-Mission JSON Overrides`)**: Retains doctrinal rear garrisons (`16%–28%`) with instant Back-Cap Alarms, supports **Coordinated Counterattacks** (`F6 -> Tab 1`: probes empty lost flags with 1 squad or stages briefly `<= 15s` to link up with inbound reinforcements while keeping threatened points defended, and rallies AI squads onto one reachable objective if all points are lost), centralizes a Defender **Defensive Line** + breach replanning + retake/counter-flank interceptors + active **`HQ RUNNER NET`** on no-radioman missions, reads optional custom-map `battle_hardened.json` / `BepInEx\config\BattleHardened_Missions\<id>.json` overrides, applies **9 historical Battle Atmosphere Directives** (**Order No. 227**, **Kessel Pocket**, **Urban Fortress**, **Amphibious Beachhead**, **Siege of Bastogne**, **Pacific Bunker & Night Gyokusai**, **Mountain Ridge Grind**, **Blitzkrieg Schwerpunkt**, **Night Airborne Op**) with a single **`[HQ Dispatch]`** chat broadcast on spawn (Solo & Co-op), fights inside capture zones (`0.80 * radius`, sweeping contesters when cap progress ticks down), orchestrates `SmokeBarrage` / `ArtilleryHE` / `TankDispatch` / `ArmorInfantryPair` / `CasVector` / `ShiftAxisFlank` / `SectorDesperationBias` Command Net levers across all `215+` missions (`ME_*`, `sp_ME_` V2, Dynamic Conquest, Wave Defense, Demolition), pairs pinned human squads (**Anvil**) with AI flanking squads (**Hammer**), preserves `ConquestEconomy` strictly for human players, and rescues coastal/boat-overflow spawns onto dry walkable terrain.

### 4. Fair Human Vision, Tank Commander Periscope & Realistic Ballistics ([`Modules/Vision/`](src/EasyRed2AI/Modules/Vision/) & [`Modules/ImmersionAndQoL/`](src/EasyRed2AI/Modules/ImmersionAndQoL/))
* **Fair Vision, Vanilla Night Light Slider, Enemy Uniform Disguise & Window Alignment**: Preserves `150m` Standing / `80m` Crouched / `40m` Prone stealth with `4.0s` individual shooter reveals, scales night silent-stealth floor directly from vanilla's **Night Light** difficulty slider (`0.17x–0.42x`), adds optional player-only **Enemy Uniform Disguise & Blue-on-Blue Stealth** (enemies ignore you unless you harm/kill one, resetting after `20s > 35m` zero-LOS, while non-squad friendlies open fire until you `"Take off uniform"` or swap clothes), enforces continuous human "squint" cones (`<= 12m` -> `±32°`), native `AngleToDirection` `90°` gaze fix, window-opening alignment, and `15m` vocal callouts.
* **360° Tank Periscope, Intercoms & Armor Realism**: `TurretCommander` sweeps (`55°/s`) or tracks gunfire (`<= 185m`) with `11.5m` hull dead zones and **`0.65s–1.48s` Commander & infantry-escort intercom handoffs** into narrow gunner slits (`±15°–34°`); shields buttoned crew against external frags and collider clips; filters `0`-armor tent/soft-prop tank collisions; grants Molotov track immunity; adds diving aircraft **top-attack AP roof normalization** + armored plane bellies; adds thin-cover wood penetration (`Host-Assist` included); and occludes smoke/water blood impacts and corpse/ground decals across both vanilla and **BloodWorks v2.0.0** (`ER2_ImpactFX` / `ER2_Gore`).

### 5. Combined Arms: Armor, Emplacements, Moving-Tank Corridors & Bailouts ([`Modules/MacroAndVehicles/`](src/EasyRed2AI/Modules/MacroAndVehicles/))
* **Moving-Vehicle Forward Danger Corridors**: Refreshes up to `32` moving vehicle danger corridors at `10 Hz` so friendly infantry step sideways out of rolling tank tracks (`VehicleEvade` fast reflex, undeploying bipods/cover cleanly) and never pick `CombatCover` inside a moving friendly tank's forward lane.
* **Tank Frontal Hull Facing, Screen-Aware / SPA Standoff, `RepairStation` Health Fix & Pure Vanilla Driving/Flight**: Keeps vanilla driving (`UpdatePath`), flight physics (`FlightModel`), and Photon vehicle sync 100% pure while layering tracked tank frontal armor facing toward active threats when halted, unsupported (`74–122m`) vs. infantry-screened (`48–92m`) armor standoff, deep indirect SPA/rocket artillery (`M8 Scott`, `Katyusha`, `150–255m`) standoff, amphibious (`LVT`) & dense-pack widening, facade shelling, coax MG vs. true `APHE`/`HE`/`Flak` selection (`TurretGun.SelectBestAmmo` + `TurretWeapon.Reload`), hull/blast displacement, and accurate remaining-health `RepairStation` routing (`1.0 - MovableVehicle.GetPercentageDamageFor()`, resolving inverted `dmg:100%` flip-flops with `Order.defend` + `24s` stalled-route watchdog).
* **Emplacements, Universal Crew Priority, Anti-Armor & Air/Crew Bailouts**: Enforces `Driver/Pilot > Main Gunner > Machine Gunner / Secondary Turret > Commander / Observer > Loader / Passenger` seat priority across tanks, wheeled vehicles, and planes; proactively crews 2-seat static guns (and assists player guns within `32m`) while bailing gunners when flanked/rushed; keeps stowed AT launchers ready against halftracks/armored cars; enforces threat-arc Tank Fear + blind-side stalking; restores `2200m`/`4000m` air detection, carrier `NeedRefill` rescue, and H.A.R.M. CAS/CAP air tasking; restricts *Tokkōtai* dives to crippled planes; and runs staggered crew bailouts (`0.15s–0.45s` hatch queue + shock scramble + sea-ditching retreat).

### 6. Immersion, Camera Stability, Live Map Icons, Obituary & 60 FPS Co-op Polish ([`Modules/ImmersionAndQoL/`](src/EasyRed2AI/Modules/ImmersionAndQoL/) & [`UI/`](src/EasyRed2AI/UI/))
* **Audio, Calm Auto Camera, Free Cam & HUD Clarity**: Individualistic deterministic **Soldier Voice Pitch**; **Plane Engine Loop De-Throbber**; **Calm Auto Battle Camera** (`3.5s` minimum shot hold, no `0`-grace `0.8s` lookahead chain-cuts, `10–16s` shots, softer damping/handheld jitter, smooth `LateUpdate` vehicle/plane tracking); **Free-Cam Plane/Vehicle Stabilization** (disables jittery `TrackingRigidbody`, cancels `ShakeCameraRoutine` in cinematic cam, normalizes lock-on targets to root vehicle transforms, zeroes camera roll); **One-Time Welcome Field Guide & Radio-Gated `M`-Map HQ Net** (live Tier-3 directives, squad route arrows/role pills, Co-op `bh_hq0`/`bh_hq1` & `[HQ Radio]` vanilla-client chat relay); **Live Vehicle-Aware Squad Map & 3D Marker Icons** (`mkr_plane`, `mkr_tank`, `mkr_mechanized` for friendly & enemy squads); **Revived Squadmate HUD Sync** (fixes red downed name colors & cleans `SquadSoldierLabel` states); **Death Screen Obituary** (`"Bled out"` on delayed bleed-outs, clean weapon/hit-zone cause on direct kills, remote PvP/Co-op weapon/FF attribution, `[team]` chat label fix, caliber, Age, Event `197` MP sync) & searchable **`F7` Dogtag Archive**; Bottom-left Squad Roster (`[RALLIED SL]`, `[SL SHOCK]` / `[RALLIED]` / `[BRAVERY +X%]`) & Gold/White squad letters; **Tactical Reload/Bipod Canceling**; **64-char room names**, quick-tap `Tab` spot, localized Welcome MOTD, `16s` MP anthem fade, **4K UI scaling**, Spectator **`F` Command Net Overhead (`Mode 4`)** & **`F8` Vanilla A/B Observer**, standalone **`F5` Campaign/Playlist/Difficulty Picker**, **`45 FPS` unfocused Host cap**, and **Median-RTT Host Ping Governor**.

---

## H.A.R.M. Emergent Decision Engine and Personalities

Instead of static `if HP < 50 -> bandage` rule trees or blind cost tables, **H.A.R.M. (*Heuristic Action & Risk Model*)** models every agent around two drives (**`Survive`**, **`Win`**), modulated by live **Projected Harm (`H_proj`)** from radio-honest `DangerStamp`s, platform lethality (**`CanHarm > 0`**), **Two-Speed Survival Reflexes**, and bounded **`2–3` ply prerequisite chains**:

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

No two soldiers of the same nation fight identically: MurmurHash3 bit-mixing generates per-soldier continuous micro-variance (`RiskThreshold`, `Individualism`, voice pitch, suppressed grit) layered beneath locked **Spawn Role Personalities**, **21 Historical Doctrines**, **9 Battle Atmosphere Directives**, and **15-Minute Veterancy**.

> **Full Reference Guide:** See **[`docs/doctrines-and-personalities.md`](docs/doctrines-and-personalities.md)** for exact stats across all **21 Faction Doctrines**, **4 Era/Elite overrides**, **9 Battle Atmosphere Directives**, and **30 Role Personalities** (including H.A.R.M. utility weights & combat/optic modifiers).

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

For native `GameAssembly.dll` RVAs, architecture notes, and settled invariants across all **36 C# files**, see **[`docs/design-and-justifications.md`](docs/design-and-justifications.md)** and **[`CHANGELOG.md`](CHANGELOG.md)**.

---

## In-Game Hotkeys and Menus

Every feature is organized into **5 Tabs** (`1. H.A.R.M. & Tactics`, `2. Vanilla Fixes`, `3. Vision & Realism`, `4. Vets & Roles`, `5. Optimizations & QoL`) with an **Auto-Compat banner**, `[YIELDED: <Mod>]` click-to-override indicators, and one-click **`[ALL]` / `[OFF]`** section buttons in **`F6`** (`BepInEx\config\com.antigravity.easyred2.humanai.cfg`):

* **`F` (in Free Camera / Auto-Spectator)**: Cycle Spectator Tactical View (**`Full Tactical`** $\rightarrow$ **`Objectives Only`** $\rightarrow$ **`Clean Cinema`** $\rightarrow$ **`Command Net Overhead`** + live **`F8`** Vanilla A/B Observer), independent of Photo Mode's camera UI toggle.
* **`F5`**: Open/Close the standalone **2-Tab Campaign, Multi-Map Playlist & Match Settings Picker** (SP & MP Host: one-click **`Instant Action`** & **`Queue Instant Action`** across owned vanilla campaigns, `[+]`/`[#N]` playlists, **`Campaign From Here`**, synced vanilla `Difficulty` & `Match` settings, `25%–300%` Allies/Axis Bot Scale, and `???` unlock masking).
* **`F6` / `Shift+F6`**: Open/Close the **5-Tab Modular Feature Menu** (`F6`) or **Welcome & Field Guide** (`Shift+F6`) on **Main Menu & in-battle** via dedicated `DontDestroyOnLoad` UI Host + 3-layer input fallback (live-toggle all `129` config options, Auto-Mod Compatibility overrides, `Cover Seek Radius` & `Cover Discipline` presets, & 1440p/4K UI scaling; rebindable via `ConfigMenuHotkey` / `FieldGuideHotkey`).
* **`F7`**: Open/Close the **Searchable Dogtag Collection Archive** (`Brought Home` vs. `Enemy Trophy`, `My Kills`, Age, rarity, and battle filter).
* **`F8`**: Master Toggle Mod **ENABLED / DISABLED** live in-game.
* **`F9`**: **Hot-Reload** `.cfg` from disk without restarting.
* **`F10`**: Display the **6-Line Live Tactical Telemetry Card** (`MaxFrame`, `Hitches`, `Vet`, `HARM`, `Retreat`, `Smoke`, `WepUp`, `RadioLoot`, `RoadkillSaved`, `FFSaved`, `Surr/Lib`, `PatchErrs`, `Anoms`, etc.). All **5** runtime diagnostic toggles (**`Live Performance & Mod CPU Overlay`**, **`Hitch Flight Recorder`**, **`Per-Bot Action Trace`** [`BepInEx/BotActionTrace.jsonl`], **`Emergent Signal Debug Telemetry`**, and **`Diagnostic Debug Logs`**) ship **`OFF` by default** under `F6 -> 5. Optimizations & QoL -> Performance & Diagnostics (Default OFF)` for zero runtime overhead.
* **`M`**: Open the Tactical Map (SP & Multiplayer) with the **Radio-Gated HQ Command Net** (`HQ Situation Card`, Tier-3 directive, connected callsign, **live Artillery `READY`/`BUSY`/`UNAVAILABLE` battery status** also echoed inside `RadioMenu`, squad route arrows & role pills `PUSH`/`ANVIL`/`FLANK`/`GARR`/`BLDG`/`WDRW`, or `"NO SIGNAL"` when radio links are down).

---

## Automated Verification and Performance Profiling

Every edit compiles through a two-stage verification pipeline and has been tested in multi-hour live playtests (`0` mod errors):

### 1. Static Signature Checks, Memory-Leak Audit & Headless Simulations (`.\build.ps1 -Test`)
| Verification Stage | Scope | Verified Result |
| :--- | :--- | :--- |
| **IL2CPP Harmony, Native Detours & Animator Verifier** ([`VerifyPatches.cs`](tools/verify_patches/VerifyPatches.cs)) | All `[HarmonyPatch]` classes, `Plugin.Load` duplicate/registration audit, `Win64` pure-AI `INativeDetour` targets (`shared=1`), `8` `_d__` coroutine targets (incl. Lee-Enfield / stripper-clip reload cancel), and Animator parameter/state literals vs. native `Soldier.asm` | **`237` HarmonyPatch signatures (`237` SafePatch classes) + `20` native `INativeDetour` hooks verified (`0` mismatches)**; **`9` Animator string literals verified (`0` mismatches)** |
| **Static Memory-Leak & IL2CPP Safety Audit** ([`VerifyPatches.cs`](tools/verify_patches/VerifyPatches.cs)) | All static `Dictionary<IntPtr, ...>` / `HashSet<IntPtr>` caches checked for `Clear`/`Remove`/`Prune` eviction paths + forbidden stripped/generic IL2CPP traps | **`68` dictionaries & `28` sets verified (`0` leaks)**; **`14` Co-op bot-RPC call sites (`0` unthrottled)**; **`0` IL2CPP footguns** |
| **Emergent H.A.R.M. Core Suite** ([`VerifyEmergentEngine.ps1`](tools/verify_patches/VerifyEmergentEngine.ps1)) | `28` test groups covering doorway conga-line reflexes, `DangerStamp` harm relief, `CanHarm` armor immunity, `Safe(x,T)` gating, 2–3 ply chains, `IntentBoard`, `CanAid`, SL Bravery Aura & SL-death shock, doctrines (late-war Kuribayashi & 11 nation specials), CQB lock, `<= 16m` close-ambush fight-back & open-field resistance, air CAS/CAP, crew weapon upgrades, scavenging, Co-op squadmate parity, human SL orders, bleed-out urgency, armor evasion, `CoverDiscipline` presets, cover settling / post-kill holds, anti-solo-charge cohesion & Tier 3/2/1 churn hysteresis stress gates | **`93 passed, 0 failed`** |
| **11-Suite Physics, Geometry, Vision & Armor Matrix** ([`VerifyPhysicsAndAcoustics.ps1`](tools/verify_patches/VerifyPhysicsAndAcoustics.ps1)) | Zero-allocation acoustic ring buffer, player-parity gunfire/turret/near-miss & enemy vehicle engine acoustics + rain masking, ground probes, CQB standoff capsules, 9 Battle Atmosphere profiles, human bullet over-penetration, stealth-crouch & prone-for-safety, medic enemy-heal safety, blind-smoke traversal risk, `1.5m–180m` over-wall & auto-peek geometry, vision/camo curves, Night Light difficulty slider (`0.17x–0.42x`), Enemy Uniform Disguise state machine (`20s > 35m` cooldown), armor scoring, large-group/Co-op/satchel/helmet-cone FF clearance, WP/parabolic throwable arc checks, adaptive ballistic throw solver & barrier anti-clip vertical-pop guards, `M`-map viewport clip & macro clustering, HQ Map Net `v1` payload (incl. Defensive Line) & Artillery status formatting, Lee-Enfield clip clamp, calmer cover dwell & local threat gate, tracked tank hull facing, screen-aware & SPA indirect standoff bands, custom mission JSON overrides & bounds clamping, HQ Defensive Line breach / frontline alertness, Coordinated Counterattacks staging / single-target rally, 3-layer hotkey dedup & canal A* detour yield, `v1.1.8` Suite `11AI` (tank track repair & crew protection, 3D defender spread, flank corridor persistence, Radio-Net HQ counterattack/transition hardening, emplacement role protection & 32m shout, forward-cone CQB chain / FF fast-recovery / post-dismount readiness, and knee-mortar/AT-grenade/abort re-eval), plus Suite `11AJ` (`11AJ-A`..`I`: ammo-first & Full-Auto SMG > Semi-Auto > Bolt-Action scavenging, situational bayonets, `1080p`/`1440p`/`4K` scaled IMGUI M-map rotation invariance, friendly gunfire bearing glance, strict M-map radio link / cut-off squad filtering, BloodWorks smoke queue sorting & medic syringe anti-stuck, `#47` Lights-Out `< 1s` guard, and `#46` `Instant Action` pool filtering) | **`860 assertions passed (0 failures)`** |
| **Deterministic Battle Loss & Emergence Model + Emergent Path Auditor** ([`Run-BattleLossModel.ps1`](tools/verify_patches/Run-BattleLossModel.ps1), [`Run-EmergentPathAudit.ps1`](tools/verify_patches/Run-EmergentPathAudit.ps1)) | **`687` battles** (`229` scenarios × `3` seeds across **`215` real campaign missions**, **`21/21` doctrines**, **`9` atmosphere directives**) + 5-pass contract/convergence & churn auditor | **`5,738,143` Emergent plans**; **`0` across all `8` zero-tolerance loss counters** (`5,737` live-state audits); **`8/8` determinism**; **`229/229` cross-seed emergence**; `InvaderWins=408`, `DefenderWins=214`, `65` stalemates (`9.5%`); **`99.1%` plausible combat deaths** (`374,030` deaths, Tier 3 levers `1.81/side-min`); **Path Audit: `CRITICAL:0 HIGH:0 MEDIUM:0`** |

### 2. Live Uncapped `1920x1080` `F8` Mid-Match A/B Benchmarks (VSync OFF)
Automated full-focus benchmarks captured on `v1.0.0` via `EasyRed2BenchRunner` (`NativeDetours: 28`, `PatchErrs: 0`, `aiCoreFocused=1`) across `1.0x` standard scale (`90s ON -> 90s OFF`) and `2.0x` heavy stress (`120s ON -> 120s OFF`):

| Map & Bot Scale | Pure Vanilla (`F8 OFF`) | Battle Hardened (`F8 ON`) | Mod CPU / `.NET 6` GC (`F8 ON`) |
| :--- | :---: | :---: | :---: |
| **Omaha Beach** (`1.0x`) | `217.5 FPS` (`4.60ms`, `P99 108 FPS`) | `208.9 FPS` (`4.79ms`, **`P99 109 FPS`**) | `0.48 ms/f` / `1.40 KB/f` (**`0` GCs**) |
| **Cutting off Bastogne** (`1.0x`) | `172.3 FPS` (`5.80ms`, `P99 102 FPS`) | `195.3 FPS` (`5.12ms`, **`P99 112 FPS`**) | `0.46 ms/f` / `1.20 KB/f` (**`0` GCs**) |
| **Struggle for Mamayev** (`1.0x`) | `219.2 FPS` (`4.56ms`, `P99 126 FPS`) | `256.0 FPS` (`3.91ms`, **`P99 135 FPS`**) | `0.41 ms/f` / `1.02 KB/f` (**`0` GCs**) |
| **Cutting off Bastogne** (`2.0x`, `171–253` bots) | `136.3 FPS` (`7.34ms`, `P99 78 FPS`) | `185.1 FPS` (`5.40ms`, **`P99 95 FPS`**) | `0.56 ms/f` / `1.53 KB/f` (**`0` GCs**) |
| **Struggle for Mamayev** (`2.0x`, `146–261` bots) | `138.4 FPS` (`7.22ms`, `P99 80 FPS`) | `206.9 FPS` (`4.83ms`, **`P99 101 FPS`**) | `0.56 ms/f` / `1.36 KB/f` (**`0` GCs**) |

### 3. In-Game Flight Recorder Telemetry (`HitchAutopsy` & `BotActionTrace`)
Profiled across long live matches (`~35`-minute full-battle `HitchAutopsy` + `BotActionTrace.jsonl` traces with `32,063` recorded events and `89,120` HARM decisions):
* **Sustained `60 FPS` (`16.7ms` avg)** with **`0` mod exceptions** and tiny per-frame hook cost (`MovementRoutine ~0.5–1.1ms` across ~200 calls, `CanSeeMod ~0.04–0.10ms`).
* **Runtime Diagnostics**: Opt-in `43`-bucket [`HitchProfiler`](src/EasyRed2AI/Core/HitchProfiler.cs) (`HitchAutopsy` + `15s` `[HitchSummary]`), **Live Performance & Mod CPU Overlay**, lock-free [`BotActionTrace`](src/EasyRed2AI/Core/BotActionTrace.cs) (`InspectInterop.dll --trace <BotId|sq:SqId|ev:Kind>`), `[MatchSummary]`, `PatchErrs`, and a `6`-detector runtime `AnomalyWatchdog`.

### 4. Verify Performance Yourself (Zero-Trust Guarantee)
* **Live `F8` A/B & Mod CPU Pill**: Enable **`Live Performance & Mod CPU Overlay (F8 A/B)`** under `F6 -> 5. Optimizations & QoL`, turn VSync OFF, and press **`F8`** mid-battle to watch all AI/tactics hooks bypass live while Mod CPU stays `0.41–0.56ms/f` with `0` `.NET 6` GCs and `0` `PatchErrs`.
* **Two-Minute Reproducible Benchmark + Trace/Log CLI**: Run `dotnet tools/gen_interop/InspectInterop.dll --hitch-compare` to output a frame-weighted Markdown/BBCode `F8 OFF` vs. `F8 ON` comparison from `LogOutput.log`, or `--trace` to inspect any bot/squad in `BotActionTrace.jsonl`. Full guide in **[`docs/PERFORMANCE_BENCHMARKING.md`](docs/PERFORMANCE_BENCHMARKING.md)**.

### 5. Test Hardware Transparency & Tuning
Live profiling runs were captured on:
* **CPU**: AMD Ryzen 7 9800X3D (8-Core) · **GPU**: AMD Radeon RX 7900 XTX · **RAM**: 64 GB · **OS**: Windows 11 Pro

Optimization targets hardware-independent bottlenecks that help mid-range and lower-spec CPUs as well: primitive `IntPtr` handle caches (`AiCore.SoldierFastHandles` / `VehicleFastHandles`), stride-capped cover scans & octant-cached cover probes (`<= 16` uncached/frame), background JIT prewarming, progressive vault slope backoff (`0.85s -> 1.50s -> 2.35s`), automatic `< 40 FPS` brain-tick backoff, RPC rate-limiting, and `45 FPS` unfocused Co-op Host cap.  
**Honest tradeoff note:** Cranking **Bot Scale (`200%–300%`)** in `F5` multiplies *vanilla* Unity physics, pathfinding, and ragdolls regardless of AI settings; keep Bot Scale near `100%` on older CPUs.

---

## Reporting Bugs and Diagnostic Logs

Found a gameplay quirk, Co-op desync, crash, or frame stutter? Bug reports with logs are genuinely appreciated—please submit them using the **[GitHub Bug Report Template](https://github.com/sudravirodhin/easy-red-2-ai/issues/new?template=bug_report.md)** (or the **[Nexus Mods Bugs tab](https://www.nexusmods.com/easyred2/mods/180?tab=bugs)**) so nothing important gets missed!

* **Debug & Profiler Overhead Is `OFF` by Default:** All 5 diagnostic toggles (`Live Performance & Mod CPU Overlay`, `Hitch Flight Recorder`, `Per-Bot Action Trace`, `Emergent Signal Debug Telemetry`, and `Diagnostic Debug Logs`) ship disabled (`false`) out of the box.
* **Attach Your Session Logs** *(drag & drop directly onto the GitHub issue)*:
  1. **`Easy Red 2\BepInEx\LogOutput.log`** *(most important — includes mod version, OS, `Patches` / `NativeDetours` banner, and any runtime exceptions)*
  2. **`%USERPROFILE%\AppData\LocalLow\Corvostudio\Easy Red 2\Player.log`** *(Unity engine & crash log — especially valuable for freezes or crashes)*
* **For Reproducible Hitches or AI Decision Bugs (Optional):** Open **`F6` -> `5. Optimizations & QoL` -> `Performance & Diagnostics (Default OFF)`**, temporarily toggle **`Hitch Flight Recorder`**, **`Per-Bot Action Trace`** (`Easy Red 2\BepInEx\BotActionTrace.jsonl`), and/or **`Emergent Signal Debug Telemetry`**, reproduce briefly (note whether pressing **`F8`** returns behavior to vanilla), attach `LogOutput.log` + `BotActionTrace.jsonl`, and toggle those diagnostics back `OFF` afterward.

---

## Building From Source

Run [`build.ps1`](build.ps1) from PowerShell (auto-discovers your Steam `Easy Red 2` installation and `.NET 6` Roslyn compiler, compiles all **36 files** under [`src/EasyRed2AI/`](src/EasyRed2AI/), runs [`VerifyPatches.cs`](tools/verify_patches/VerifyPatches.cs), and refreshes `tools/er2_cache/mod_index.md`). Add `-Test` to run `VerifyEmergentEngine.ps1`, `VerifyPhysicsAndAcoustics.ps1`, and the **687-battle Deterministic Battle Loss & Emergence Model**:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Test -Deploy
```

---

## Development Methodology, AI Disclosure, and Credits

> **Disclosure — AI-Assisted Development:**  
> AI / LLMs were used in the development of this mod. I'm a developer by trade and worked on this with an LLM in my free time alongside hours of testing and polish. Included here for transparency — the full source, tests, and benchmarks are open to inspect.

**Credit & Inspiration:**  
Special credit and thanks to **[AtlasActual (`Easy-Red-2-Realism-Overhaul`)](https://github.com/AtlasActual/Easy-Red-2-Realism-Overhaul)** for pioneering several of the combined-arms, objective-coordination, and tactical realism concepts that inspired parts of this project's roadmap and feature sets.

**`v1.1.8` Live Metrics (`1920x1080`, Steam Public Build `921`, `PatchErrs=0`, `0` pre-quit errors):** Private MP `Anzio` `UiShowcase` **`307.9 FPS`** (`3.25ms` avg, `P99 151 FPS / 6.6ms`, `0.41ms/f` Mod CPU over `1,523` focused frames, `0` focused hitches, `REAL_F6_OPEN=True`) · Unlocked `Anzio` (`-EnableTrace`, `90s`, `1,859` events) live `#48` churn audit: Tier 3 **`1.96/side-min`** (vs `~10/min`), Tier 2 rapid `<= 6s` **`0.36/sq-min`** (vs `0.85`), Tier 1 **`4.85/bot-min`** / rapid `<= 2.5s` **`2.76/bot-min`** (vs `12.8` / `10.5`, `CloseAcousticAlert` min gap `10.51s`) · Locked 30 FPS `Shanghai #1` **`30.0 FPS`** (`33.32ms`, `P99 29 FPS`, `0.93ms/f` Mod CPU, `0` .NET 6 GCs, `0` hitches).

**`v1.1.7` Live Metrics (`1920x1080`, Build `921`, `PatchErrs=0`, `0` pre-quit errors):** Locked 30 FPS `Shanghai` **`29.3 FPS`** (`881` frames, settling to **`30.0 FPS`** / `33.32ms`, `P99 30 FPS`, `1.18ms/f` Mod CPU, `0` .NET 6 GCs) · Uncapped `Anzio` **`154.6 FPS`** (`5,138` frames, `P99 67 FPS`, `0.86ms/f` Mod CPU, `REAL_F6_OPEN=True`) · Private MP `Anzio` **`198.3 FPS`** (`1,246` frames, `P99 113 FPS`, `0.47ms/f` Mod CPU, `REAL_F6_OPEN=True`, verified `HQ RADIO NET` clear of `playerList` + `Easy:FLANK` + `Artillery: BUSY`) · `Roi Namur` (`Landing at Namur`: `AmphibiousBeachhead`, `0` pre-quit errors, shoreline LVT fanning visually verified) · Official BloodWorks v2.0.0 6-Mod Stack `Anzio` **`172.2 FPS`** (`5,157` frames, `P99 96 FPS`, `0.43ms/f` Mod CPU, `0` .NET 6 GCs, `6 Clean Companions / 0 yields`, `7` occlusion bridge hooks armed).

**Community Contributors & Testers (`v1.1.0–v1.1.8`):**
Warm thanks to **`sysuah` / `naruto6440752`** (GitHub Issue `#1` post-chainloader ModCompat report & version-in-filename suggestion), **`BerenOneHand`** (Steam Discussions `v1.1.7` + BloodWorks immersion feedback), **`Animal Xavier`** (Shanghai & Budapest playtesting — grenade accuracy, barrier teleport-pop, frame pacing, and doorway-peek aim feedback), **`YouMoMCallME` / `YouMoMCallMee` / `YOUMOMCALLMEE`** (CQB cap-point reaction, tracked tank frontal hull facing, unsupported vs. infantry-screened standoff, `M8 Scott` / `Katyusha` indirect artillery standoff, and **Coordinated Counterattacks** proposal), **`Placeholder`** (combined-arms vehicle combat feedback), **`2ndarium`** (author of *AI Rescue System*, hand-drawn WWII frontline & route map symbol pack, zoomed `M`-map arrow/pill feedback, Tank MG sweeping / infantry-tank escort ideas, HQ Defensive Line, no-radioman runner net / mission JSON override architecture, and generous playtesting on halftracks, WP/smoke arcs, helmet FF, building strongpoints, and nation doctrines), **`vros`** (multi-mod compatibility stress-testing, `F6` / Field Guide Main Menu & hotkey catch, semantic `M`-map zoom LOD suggestion, historical Kuribayashi doctrine research, cover commitment / multi-vehicle fanning feedback, plus `v1.1.8` ammo-first scavenging & situational-only bayonet suggestions), **`TheCalcMan`** (close-ambush fight-back, reload-audio cutoff, Spacebar death-skip cursor lock, and 1P grenade hand reports), **`Monsieur`** (broken-wheel vehicle crew repair catch), **`Ineloquent Reverie`** (custom Workshop map frame-pacing testing & Cochonnes Dynamic ER2 / Topographic Map compatibility feedback), **`maggotnum`** (ammo carrier under-fire drop & bolt-action sprint-cancel feedback), **`Se7enupMustang`** (MG42 barrel-swap reload-cancel catch), **`lovlxshed`** (maintainer of *Advanced Combat Movement* (continuation), *Lights-Out Death Effect*, ACM + Battle Hardened multi-mod FPS benchmarking & sub-50 FPS feedback), and **`MeguminAura`**, **`kijin13`** (`v1.1.8` Full-Auto/SMG > Semi-Auto > Bolt-Action weapon scavenging priority), **`Disconnect`**, and **`Quentin | Jagdpanzer IV`** (community testing & profiling).
