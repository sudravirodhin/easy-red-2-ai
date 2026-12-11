# Easy Red 2: Battle Hardened (`v1.1.12`)
*Tactical AI realism, human sight & hearing, squad radio teamwork, vehicle tactics, and Co-op QoL for Easy Red 2*

> **Compatibility:** Built & tested on **Easy Red 2 Steam Public (Stable)** (`Build 921`), with **experimental Steam `publicbeta` (`Iwo Jima`) compatibility** from the same universal DLL via dual-interop verification and dynamic coroutine/path resolution.

**Find it on:** **[Nexus Mods](https://www.nexusmods.com/easyred2/mods/180)** · **[Steam Community Guide](https://steamcommunity.com/sharedfiles/filedetails/?id=3852152723)** · **[Steam Discussions](https://steamcommunity.com/app/1324780/discussions/0/564801369037487413/)** · **[Official ER2 Discord (`||mod-sharing`)](https://discord.com/channels/778000642932211752/1579279784632918086)**

**[What Is Battle Hardened](#what-is-battle-hardened)** · **[Screenshots](#screenshots-and-live-ab-showcase)** · **[How to Install](#how-to-install-and-uninstall)** · **[What Changes In-Game](#what-changes-on-the-battlefield)** · **[Co-op & Mods](#co-op-and-mod-compatibility)** · **[Hotkeys](#in-game-hotkeys)** · **[FAQ](#frequently-asked-questions-faq)** · **[Bug Reports](#reporting-bugs)** · **[Under the Hood](#under-the-hood-technical-docs-and-benchmarks)** · **[Credits](#update-cadence-ai-disclosure-and-credits)**

---

## What Is Battle Hardened

***Battle Hardened*** is a **tactical AI, Co-op, and battlefield immersion mod** for *Easy Red 2*.

**Realism, not artificial difficulty — zero aimbots, zero 360-degree wallhacks, zero HP bloat.**  
Instead of turning bots into laser-accurate terminators, soldiers, tank crews, and pilots fight like real people: they check blind spots, react to footsteps and gunfire, take cover behind walls, throw smoke toward real threats, stay in radio contact with HQ, and try to stay alive alongside your own squad.

* **Host-Only Co-op Friendly:** Host a match and your unmodded friends automatically play with the upgraded AI, callouts, and briefings—or use it client-side on vanilla servers. Vehicle driving and plane flight physics stay 100% vanilla.
* **Built for 140+ Bot Battles:** Tuned to keep frame pacing smooth in large battles (`0.14–0.58 ms/frame` mod CPU overhead across 24 live `1920x1080` A/B runs), with automatic slow-FPS protection.
* **Live Config (`F6`) & Instant Off Switch (`F8`):** Customize or turn off any of **136 options** across **5 menu tabs** in `F6` (from the Main Menu or mid-match), or press **`F8`** at any time to switch back to pure vanilla AI without restarting (or toggle `F8`/`F9`/`F10` debug keys off cleanly via `EnableDebugHotkeys`).

---

## Screenshots and Live A/B Showcase

| Overhead Command Net A/B (`F8 OFF` vs `F8 ON`) | Live `F8` Performance & Mod CPU Proof |
| :---: | :---: |
| ![Overhead Command Net A/B](docs/images/ab-beach-comparison.jpg) | ![Live F8 Perf Proof](docs/images/perf-ab-proof.jpg) |
| **Ground H.A.R.M. Inspector (`AdvanceBound` + Smoke)** | **Command Net + Live `8/8` Cyan A\* Hedgerow Paths** |
| ![Ground H.A.R.M. Inspector](docs/images/ground-harm-inspector.jpg) | ![Command Net A* Paths](docs/images/command-net-astar.jpg) |
| **`F6` 5-Tab Live Feature Menu** | **`F5` Playlist & Bot-Scale Picker + `F10` Telemetry** |
| ![F6 Config Menu](docs/images/ui-f6-config-menu.jpg) | ![F5 & F10 QoL Suite](docs/images/ui-f5-f10-qol.jpg) |

---

## How to Install and Uninstall

| Requirement | Details |
| :--- | :--- |
| **Game Version** | **Easy Red 2 — Steam `public` (Stable, Build `921`)** + experimental **`publicbeta` (`Iwo Jima`)** |
| **Mod Loader** | **BepInEx 6 Bleeding Edge (`Unity.IL2CPP-win-x64`, build `#791+` recommended)** — included in the full zip below |
| **Last Confirmed Date** | **December 11, 2026** (`2026-12-11`) |

Download from **[GitHub Releases](https://github.com/sudravirodhin/easy-red-2-ai/releases)** or **[Nexus Mods](https://www.nexusmods.com/easyred2/mods/180)**:

### Option 1 — 1-Click Auto-Updating Launcher (`Launch-BattleHardened.bat`) *(Easiest on Windows)*
Download **[`Launch-BattleHardened.bat`](Launch-BattleHardened.bat)** and run it from anywhere on Windows:
* Automatically finds your Steam *Easy Red 2* folder, checks GitHub for updates (`< 1s` with checksum verification), installs or updates the mod cleanly, and **launches *Easy Red 2* via Steam**.
* Want to update without launching? Run **[`Update-BattleHardened.bat`](Update-BattleHardened.bat)** instead.

### Option 2 — Quartermaster Mod Manager or Existing BepInEx (`EasyRed2HumanAI-v1.1.12-Plugin-Only.zip`)
* **Using [Quartermaster - ER2 Mod Manager](https://www.nexusmods.com/easyred2/mods/107):** Let Quartermaster set up BepInEx 6 IL2CPP, download **`EasyRed2HumanAI-v1.1.12-Plugin-Only.zip`**, and import it directly in Quartermaster's Mods tab (*do not* import the `with-BepInEx` zip).
* **Already have BepInEx 6 BE (`Unity.IL2CPP-win-x64`) installed manually?** Place `EasyRed2HumanAI.dll` at:
  ```text
  Easy Red 2\BepInEx\plugins\EasyRed2HumanAI.dll
  ```

### Option 3 — Manual Fresh Install (`EasyRed2HumanAI-v1.1.12-with-BepInEx.zip`)
1. Open your **Easy Red 2** folder (e.g., `Steam\steamapps\common\Easy Red 2`, next to `Easy Red 2.exe`).
2. Extract **`EasyRed2HumanAI-v1.1.12-with-BepInEx.zip`** directly into that folder.
3. Launch the game via Steam or `Launch-BattleHardened.bat`.

<details>
<summary><b>Linux &amp; Steam Deck (Proton) + Experimental macOS Setup</b></summary>

1. In Steam: right-click **Easy Red 2** -> **Properties** -> **Compatibility** -> check **Force the use of a specific Steam Play compatibility tool** -> select **Proton Experimental** or **Proton 9.0+**.
2. Open **Manage** -> **Browse local files** and extract **`EasyRed2HumanAI-v1.1.12-with-BepInEx.zip`** directly into that folder.
3. Under **Properties** -> **General** -> **Launch Options**, paste:
   ```bash
   WINEDLLOVERRIDES="winhttp=n,b" %command%
   ```
4. Launch normally via Steam! Both Windows and Linux/Proton players can host or join each other cleanly. *(For Apple Silicon macOS testing, see [docs/MACOS_EXPERIMENTAL.md](docs/MACOS_EXPERIMENTAL.md).)*

</details>

### Switching Back to Vanilla or Uninstalling
* **Mid-match:** Press **`F8`** at any time to switch cleanly back to 100% vanilla behavior without restarting.
* **Clean disable / removal:** Run **[`Uninstall-BepInEx-Mod.bat`](Uninstall-BepInEx-Mod.bat)** inside your *Easy Red 2* folder to temporarily toggle vanilla (`[1]` / `[2]`) or permanently uninstall (`[3]`).

---

## What Changes on the Battlefield

### 1. Fair Human Vision, Hearing & Stealth
* **Realistic Sight Cones & Night Light Scaling:** Bots use stance-aware spotting (`150m` Standing / `80m` Crouched / `40m` Prone), narrow long-range sight cones instead of 360-degree vision, and natural `0.12s–0.65s` human reaction delays. Firing reveals *only* the shooter rather than exposing the whole squad, and darkness stealth scales directly with the game's **Night Light** difficulty slider.
* **Player-Parity Hearing:** Soldiers orient toward nearby footsteps (`<= 17m` sprint / `<= 9.5m` walk), crouch quietly without alerting enemies, track gunfire and tank engines (`<= 155m`), and lose hearing range in rain or heavy Artillery blasts—never hearing farther than a human player.
* **Enemy Uniform Disguise & Gunfire Glances:** Put on an enemy uniform to slip past foes until you harm or kill one (friendlies outside your squad will shoot you until you strip it via `"Take off uniform"`). Nearby idle teammates also briefly glance toward your firing direction without cheating.

### 2. Smarter Infantry, Cover & Survival
* **Doorway & Cover Discipline:** Fresh doorway casualties halt reckless follower conga-lines; bots pick cover on the safe side of walls, commit smoothly without stance-bouncing or musical-cover swapping, turn smoothly with rate-clamped rotation and watch-sector hysteresis (`>= 32°`), spread across both ground and upper building floors (`>= 2.20m` vertical floor separation), cycle bolt-action rifles naturally at windows without duck-locking, absorb solid-cover blast shielding behind trenches/walls, scatter urgently from live grenades (non-omniscient FOV/clink/ally-shout awareness, cower-cancel smoothing, and close-feet kick-backs `<= 2.0m`) with 2-leg corner/doorway escape routes, turn cleanly before throwing grenades, and hold solid vantage spots calmly (with tighter anti-clip recovery, `3–6s` local doorway/incoming-bearing memory, extended firing bipod MG muzzle-flash reveal, stationary-MG suppress bursts, and `<= 18m`/`30m` CQB target survival priority).
* **3-Tier Drag-to-Cover Medics, Field Stabilization & Ballistic Smoke:** Defensive medics hold under heavy killzone fire, drag casualties out of light exterior fire behind cover before reviving, or revive directly under smoke/lulls; players (`"Stabilize Bleeding (+45s)"`) and nearby AI buddies can apply a casualty's bandage (or their own) once to extend bleed-out time until a medic arrives; and soldiers throw defensive smoke accurately along ground threat lines, bandage/use carried medkits safely behind cover, keep clear of friendly helmets/fire lanes, and never use white phosphorus as defensive cover smoke.
* **Ammo-First Scavenging, MG Inheritance, Situational Bayonets & Weapon QoL:** Dry or low-ammo soldiers prioritize borrowing from buddies (`18m`), crates, and compatible corpses before picking up dropped guns (**Full-Auto SMG/AR > MG > Semi-Auto > Bolt-Action**, plus mid-urgency pickup of fallen squadmates' MGs), only swapping to enemy rifles as a last resort. Bayonets mount strictly for charges, close quarters, or empty-gun emergencies and fold/stow cleanly when calm—plus fixes for **Lee-Enfield** stripper-clip reloads, conservative semi-auto follow-up shots, smart reload canceling, and faster post-dismount readiness.

### 3. Armor, Vehicles, Aircraft & Emplacements
* **Smart Tank Positioning, Range-Gated AT, Biplanes & Hull Facing:** Pure tank driving and plane flight stay 100% vanilla, while tracked tanks angle frontal armor toward active tank/AT threats when halted (with casemate TD deadbands, pivot watchdogs & `5s` threat-bearing holds), rear-AA / cab-obstructed halftracks (like the M15 CGMC) angle `±90°` broadsides against ground threats (holding steady on aircraft), tanks fight closer (`48–92m`) with infantry support or match approaching infantry pace while holding back (`74–122m`) when exposed, direct-sight close threats bypass turret radioman delays, slower biplanes scale dive alignment and urban CAS street LOS, and indirect SPG / rocket artillery (`M8 Scott`, `Katyusha`) keep deep range (`150–255m`), while non-AT infantry urgently evade armor and hold rifles ready against `<= 18m` close enemies until armor closes into AT range.
* **Field Track & Wheel Repairs + Crew Retention & Full-Vehicle Takeover:** Repairing mobility-killed tanks cleanly restores broken tracks and wheels; AI crews promote cleanly into vacant driver/gunner seats while honoring player seat orders, wait through a `4.5–6.5s` lull before field-repairing and promptly reboard afterward, keep running operational tanks after spending their last repair kit, remount partially-crewed tanks when revived, shield dismounted player pistol crew nearby on `"Get Out"`, and allow players to take over fully crewed slow/halted (`<= 12 km/h`) ground vehicles by displacing a junior AI crewman.
* **Amphibious Landings, Moving-Tank Lanes & Tripod MGs / Static Guns:** Amphibious transports wait for dry/shallow landing shores before unloading (and dismount early behind cover when armor is reported ahead along Radio-Net, swapping SL/Radioman into passenger seats ahead of junior riflemen); infantry step out of rolling friendly tank paths automatically; tank commanders sweep 360-degree periscopes with intercom delays to gunners; tripod MGs clear sandbag parapets cleanly with natural open-mount FOV and tight small-arms FF corridors; and medics, radiomen, and lone AT gunners stay off non-AT static guns unless needed (yielding immediately to players).

### 4. Squads, Radiomen, HQ Command Net & Historical Doctrines
* **WWII AI Artillery Discipline & Player Ambush Protection:** AI explosive artillery obeys a configurable faction-wide cooldown (`75s` default, `0` disables for external cooldown mods, `Mageret` on-map guns included), shorter `~28s` fire missions, `45m/55m` danger-close safety, `+8s` splash-down hold tails before post-barrage surges, and target-value gates—while keeping player-led `HoldFire` ambushes covert until spotted or fired upon and finishing player flank waypoints through the objective.
* **Radio-Gated `M` Map HQ Command Net & Compact Corner Dispatch:** Open the **`M`** map in solo or multiplayer to see live HQ orders, squad flank arrows, Artillery readiness (`READY` / `BUSY` / `UNAVAILABLE`), and Defensive Lines—only when you actually have a working radio or nearby relay (`<= 22m`), dropping immediately to `"NO SIGNAL"` when alone and cut off—with zoomed-out `CMD VIEW` decluttering, `26px` badge clearance, and a topmost gold compass ring + chevron locating your player. Tactical notices default to a muted top-left **Compact Corner Dispatch** pill (`F6` Tab 5 -> *HQ & Order Notices*).
* **Calm 3-Tier Command & Living Squads:** HQ levers, squad directives (`Push`, `Flank`, `Pin`, `Defend`, `Balk`), and individual bot actions use hysteresis damping so squads commit smoothly instead of flip-flopping (including committed shelling escape paths). Squad Leaders project a bravery aura; losing an SL shocks survivors while veteran NCOs can rally and step up into command.
* **Doctrines, Personalities & Battle Atmospheres:** **9 Historical Battle Atmospheres** (*Order No. 227*, *Siege of Bastogne*, *Amphibious Beachhead*, *Pacific Night Gyokusai*, etc.), **21 National Doctrines** (including late-war Kuribayashi defense-in-depth on coastal & inland Iwo Jima), **30 Role Personalities**, and **15-minute uniform-rank veterancy**.

### 5. Immersion, QoL & Companion Mods
* **`F5` Map Picker with Instant Action & Queue Instant Action:** Launch straight into a random owned vanilla mission (`Instant Action`), queue the rest of that campaign sequentially (`Queue Instant Action`), build multi-map playlists, or scale Allies/Axis bot counts (`25%–300%`) using your active match difficulty.
* **Obituary, `F7` Dogtags, Spectator & Voice Variety:** Detailed Cause-of-Death cards (`Bled out`, caliber, weapon, distance, soldier age), searchable `F7` Dogtag Archive, stabilized Free-Cam & 4-mode Spectator HUD (`F`), 492 resurrected vanilla voice lines with per-soldier voice pitches, and de-throbbed plane engine audio.
* **Works With Your Companion Mods:** Automatically detects 35+ mods at startup and plays nicely alongside **Official *BloodWorks v2.0.0*** (including smoke/water decal occlusion & render sorting), ***ER-V 2.0` (`ER2 Battle HUD`)* ** (auto-yielding `NativeDetours` upfront so deferred hooks stack cleanly), ***ER2 Realism Overhaul*** (`ca.antoi.er2.tacticalai`, auto-yielding overlapping micro-cover, auto-peek, bounding overwatch, spacing, penetration, APC dismount, parachute drift, and spectator HUD hooks), *AI Rescue System*, *Cochonnes Dynamic ER2*, *Lights-Out Death Effect* (including the `< 1s` death-blackout protection guard), *SSM v2.0.0*, *Artillery Cooldown*, *Gunplay Overhaul*, *Better Scopes*, and *Advanced Combat Movement*.

---

## Co-op and Mod Compatibility

| Mode | What Happens |
| :--- | :--- |
| **Hosting for Vanilla Friends *(Host-Only)*** | Unmodded friends automatically fight with/against full Battle Hardened AI, hear native voice callouts, see Artillery/HQ dispatches, and benefit from Co-op bullet penetration & pilot sync—with **zero install required on their PC**. |
| **Joining a Vanilla Server *(Client-Only)*** | Your local HUD & QoL upgrades work immediately: Cause-of-Death obituary, `F7` Dogtags, Quick-Tap `Tab` spot, Tactical Reload/Bipod Cancel, plane audio smoothing, and your own AI vehicle crew hooks. |
| **Host + Clients Both Modded** | Everything stays synchronized cleanly, including Co-op scoreboard/kill attribution and remote death cards. |

*(For the full 11-row Photon feature table and companion plugin IDs, see [`docs/technical-reference.md`](docs/technical-reference.md).)*

---

## In-Game Hotkeys

| Key | Action |
| :--- | :--- |
| **`F5`** | Open Campaign / Workshop Playlist, Difficulty, **Instant Action**, & Bot Scale (`25%–300%`) Menu |
| **`F6` / `Shift+F6`** | Open **5-Tab Live Config Menu** (`136` options, Main Menu & in-battle) / **Welcome Field Guide** |
| **`F7`** | Open Searchable **Dogtag Collection Archive** |
| **`F8`** | **Master ON / OFF Switch** — toggle cleanly back to 100% Vanilla AI mid-match *(gated by `EnableDebugHotkeys`)* |
| **`F9`** | Reload `.cfg` config file from disk *(gated by `EnableDebugHotkeys`)* |
| **`F10`** | Toggle Live Tactical Telemetry Card *(all 5 debug/log tools ship **OFF** by default; gated by `EnableDebugHotkeys`)* |
| **`M`** | Open Tactical Map + Radio-Gated **HQ Command Net** & Artillery status |
| **`F` *(Free Cam)*** | Cycle Spectator View (`Full Tactical` -> `Objectives Only` -> `Clean Cinema` -> `Command Net Overhead`) |

---

## Frequently Asked Questions (FAQ)

<details open>
<summary><b>Common Questions from Steam, Nexus &amp; Discord</b></summary>

1. **Why is this on Nexus Mods / GitHub instead of Steam Workshop?**  
   Easy Red 2's Steam Workshop only hosts maps, missions, campaigns, and SDK assets. Because *Battle Hardened* is a code plugin (`BepInEx 6 IL2CPP`) that upgrades AI, vision, acoustics, and Co-op QoL across **every vanilla campaign, DLC, and Steam Workshop map automatically**, it distributes on Nexus Mods and GitHub.
2. **Does it work on the Easy Red 2 Steam Beta branch?**  
   Builds primarily target **Easy Red 2 Steam `public` (Stable)** (Build `921`), and `v1.1.9+` also includes **experimental Steam `publicbeta` (`Iwo Jima`) compatibility** from the same universal DLL (verified against both branch binaries at build time, with a startup health warning if a future Beta hotfix shifts internals).
3. **Should I download `Plugin-Only.zip` or `with-BepInEx.zip`?**  
   * Use **`Plugin-Only.zip`** if you use **Quartermaster Mod Manager** (import directly in the Mods tab) or already have BepInEx 6 BE installed.
   * Use **`with-BepInEx.zip`** (or run `Launch-BattleHardened.bat`) if you want a complete all-in-one install into a clean Easy Red 2 folder.
4. **Do all my friends need to install it for Co-op Multiplayer?**  
   No! **Host-only works out of the box** — only the lobby Host needs *Battle Hardened* for vanilla friends to experience the smarter AI, tactics, and briefings (having both Host and Clients install it just adds local HUD/obituary extras for everyone).
5. **Does it work with *BloodWorks*, *ER-V*, *AI Rescue System*, *Cochonnes Dynamic ER2*, *Lights-Out Death Effect*, *SSM*, *ACM*, or *Realism Overhaul*?**  
   Yes. At startup, *Battle Hardened* detects installed companion mods and automatically yields any overlapping hooks without touching your config file (shown as `[YIELDED]` in `F6`): *BloodWorks v2.0.0* (with smoke/water blood fixes), *ER-V 2.0* (`ER2 Battle HUD` — automatically yields `NativeDetours` + `PlaneAudioSmoothing` upfront so deferred HUD/combat hooks coexist cleanly; `BepInEx 6.0.0-be.791+` recommended), *Artillery Cooldown* (auto-yields BH's AI artillery timer while keeping danger-close safety ordering), *AI Rescue System* (with live rescuer handoff), *Cochonnes Dynamic ER2* (including live Topographic Map overlay), *Lights-Out Death Effect* (preserving full death blackouts), *SSM*, *Gunplay Overhaul*, *Better Scopes*, *Realism Overhaul*, and *ACM*.
6. **Why does my `M` Map say `"NO SIGNAL"` or hide some squads?**  
   That's intentional Radio-Net Realism: you only see HQ Command Net orders and live friendly routes when your squad has a live radioman/radio link or you are within `22m` of another linked friendly radio or crewed vehicle. When you're cut off alone, your map switches cleanly to `"NO SIGNAL"`, and AI squads without radio links are hidden from HQ until reconnected (missions with zero radiomen automatically switch to `HQ RUNNER NET`).
7. **Is this a "hardcore laser-bot" mod? Will it kill my FPS?**  
   No to both. Bots have zero aimbots, zero wallhacks, and zero extra HP — sneaking, smoke, flanking, and suppressing them works better than in vanilla. Every runtime diagnostic ships **OFF** by default, and desktop benchmarks measure ~`0.4–0.9 ms/frame` mod CPU overhead (you can press **`F8`** mid-match to compare live FPS against pure vanilla).
8. **Does it work on Steam Workshop custom maps and Dynamic Operations?**  
   Yes! All AI, vision, acoustics, cover, and Command Net overlays work dynamically on custom maps (custom maps still need a valid navmesh/cover setup from the map author; you can also drop in optional `battle_hardened.json` mission overrides). `F5` **Instant Action** intentionally filters to owned normal campaign missions and skips Dynamic Operations and Training ranges.
9. **Enemy soldiers ignore me while I wear their uniform — or friendly soldiers keep shooting me!**  
   That's **Enemy Uniform Disguise** (`F6 -> Tab 3`): wearing a captured enemy coat lets you slip past foes until you attack one (it resets after `20s > 35m` out of sight), **but non-squad friendlies will mistake you for the enemy until you strip it off** using the `"Take off uniform"` action in your inventory (or toggle the setting off live in `F6`).
10. **How do I quickly test Vanilla vs. Modded or uninstall?**  
    Press **`F8`** in-game at any moment to flip between *Battle Hardened* and pure Vanilla AI without restarting. To disable or remove files cleanly between sessions, run `Uninstall-BepInEx-Mod.bat`. *(Press **`F6`** on Main Menu or in-battle to customize hotkeys or disable any individual feature.)*

</details>

---

## Reporting Bugs

Found a bug, crash, Co-op desync, or stutter? Please open a report using the **[GitHub Bug Report Template](https://github.com/sudravirodhin/easy-red-2-ai/issues/new?template=bug_report.md)** (or the **[Nexus Mods Bugs tab](https://www.nexusmods.com/easyred2/mods/180?tab=bugs)**) and drag-and-drop these two files:

1. **`Easy Red 2\BepInEx\LogOutput.log`** *(startup status and any errors)*
2. **`%USERPROFILE%\AppData\LocalLow\Corvostudio\Easy Red 2\Player.log`** *(Unity crash/engine log)*

Also mention the map name, Solo vs. Co-op Host/Client, any other mods installed, and whether pressing **`F8`** immediately stops the issue. *(For reproducible hitches or AI quirks, you can temporarily toggle `Hitch Flight Recorder` and `Per-Bot Action Trace` on under `F6 -> Tab 5 -> Performance & Diagnostics (Default OFF)`, attach `BepInEx\BotActionTrace.jsonl`, and switch them back off afterward.)*

---

## Under the Hood (Technical Docs and Benchmarks)

Looking for `GameAssembly.dll` internals, the H.A.R.M. flowchart, the 11-row Photon Co-op table, full `ModCompat` plugin IDs, doctrine weights, or automated QA & FPS benchmark receipts?

* **[`docs/technical-reference.md`](docs/technical-reference.md)** — Engine internals table, H.A.R.M. architecture & 30 Personalities, full Photon Co-op matrix, `ModCompat` plugin IDs, `27` + `94` + `917` automated test assertions, `729`-battle loss model, and live `1920x1080` benchmarks (`0.13–0.76ms/f` Mod CPU, `0` errors)
* **[`docs/doctrines-and-personalities.md`](docs/doctrines-and-personalities.md)** — Complete stats for all 21 Faction Doctrines, 9 Battle Atmospheres, and 30 Role Personalities
* **[`docs/design-and-justifications.md`](docs/design-and-justifications.md)** — Design invariants and source module map
* **[`docs/PERFORMANCE_BENCHMARKING.md`](docs/PERFORMANCE_BENCHMARKING.md)** — How to run your own `F8` A/B FPS & trace checks
* **[`CHANGELOG.md`](CHANGELOG.md)** — Full version-by-version release notes

---

## Update Cadence, AI Disclosure, and Credits

**Update Cadence:** *Battle Hardened* ships on an **overnight patches with occasional preview multiplayer sessions and morning publishes** cadence—keeping each release verified cleanly through automated QA, live soak tests, and real Co-op checks.

> **Disclosure — AI-Assisted Development:**  
> AI / LLMs were used in the development of this mod. I'm a developer by trade and worked on this with an LLM in my free time alongside hours of testing and polish. Included here for transparency — the full source, tests, and benchmarks are open to inspect.

**Credit & Inspiration:**  
Special credit and thanks to **[AtlasActual (`Easy-Red-2-Realism-Overhaul`)](https://github.com/AtlasActual/Easy-Red-2-Realism-Overhaul)** for pioneering several of the combined-arms, objective-coordination, and tactical realism concepts that inspired parts of this project's roadmap, and the **[BepInEx Team](https://github.com/BepInEx/BepInEx)** for the IL2CPP mod loader.

**Community Contributors & Testers (`v1.1.0–v1.1.12`):**  
Warm thanks to **`sysuah` / `naruto6440752`** (GitHub Issue `#1` post-chainloader ModCompat report, version-in-filename suggestion & `v1.1.12` startup cell-probe feedback), **`Muruyamaliangshu`** (`ER-V` / `ER2 Battle HUD` multi-mod compatibility & `BepInEx be.755` log diagnostics), **`BerenOneHand`** (Steam Discussions `v1.1.7` + BloodWorks immersion feedback), **`Animal Xavier`** (Shanghai & Budapest playtesting — grenade accuracy, barrier teleport-pop, frame pacing, and doorway-peek aim feedback), **`YouMoMCallME` / `YouMoMCallMee` / `YOUMOMCALLMEE`** (CQB cap-point reaction, tracked tank frontal hull facing, unsupported vs. infantry-screened standoff, `M8 Scott` / `Katyusha` indirect artillery standoff, **Coordinated Counterattacks**, plus `v1.1.9–v1.1.12` tank crew seats, repair remounting, full-vehicle takeover, TD/hull orientation, death screen cap, biplane dives & grenade-throw facing feedback), **`Placeholder`** (combined-arms vehicle combat, CQB engagement, target priority, artillery spam & `Mageret Assault` cooldown feedback), **`2ndarium` / `2ndary`** (author of *AI Rescue System*, hand-drawn WWII frontline & route map symbol pack, zoomed `M`-map arrow/pill feedback, Tank MG sweeping / infantry-tank escort ideas, HQ Defensive Line, no-radioman runner net / mission JSON override architecture, artillery barrage surge timing, and generous playtesting on halftracks, WP/smoke arcs, helmet FF, building strongpoints, and nation doctrines), **`vros`** (multi-mod compatibility stress-testing, `F6` / Field Guide Main Menu & hotkey catch, semantic `M`-map zoom LOD suggestion, historical Kuribayashi doctrine research, cover commitment / multi-vehicle standoff fanning feedback, `v1.1.8` ammo-first scavenging & situational-only bayonet suggestions, `v1.1.9` artillery splash-down safety, plus `v1.1.11` cover indecision & snap-turn feedback), **`TheCalcMan`** (close-ambush fight-back, reload-audio cutoff, Spacebar death-skip cursor lock, and 1P grenade hand reports), **`Monsieur`** (broken-wheel vehicle crew repair catch), **`Ineloquent Reverie`** (custom Workshop map frame-pacing testing & Cochonnes Dynamic ER2 / Topographic Map compatibility feedback), **`maggotnum`** (ammo carrier under-fire drop & bolt-action sprint-cancel feedback), **`Se7enupMustang`** (MG42 barrel-swap reload-cancel catch), **`lovlxshed`** (maintainer of *Advanced Combat Movement* (continuation), *Lights-Out Death Effect*, & *ER2 Grenade Avoidance* — multi-mod FPS benchmarking, sub-50 FPS feedback, Steam `publicbeta` `Iwo Jima` diagnostics, plus `v1.1.11–v1.1.12` corner dispatch notices, grenade scatter/cower ramp, transport crew seat swap & M15 CGMC broadside flank feedback), **`Biarchus Longpretzel Misholder`** (`v1.1.11–v1.1.12` *ER2 Realism Overhaul* `ModCompat` compatibility, stance/cover/anti-clip/tripod MG firing, field casualty stabilization & squad MG inheritance feedback), **`MainQuestish`** (`v1.1.10–v1.1.12` community playtesting & `publicbeta` `Iwo Jima` bug diagnostics), **`qin666yy`** (`v1.1.12` tank driver casualty seat-promotion bug report), **`BobCranesTripod`** (`40v40` Steam Beta stability & `M`-map clutter / player locator feedback), and **`MeguminAura`**, **`kijin13`** (`v1.1.8` weapon scavenging priority & `v1.1.12` tank crew repair/mechanic casualty seat-promotion feedback), **`Disconnect`**, and **`Quentin | Jagdpanzer IV`** (community testing & profiling).
