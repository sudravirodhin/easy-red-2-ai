![Easy Red 2: Battle Hardened v1.3.21](docs/images/hero-banner.jpg)

# Easy Red 2: Battle Hardened (`v1.3.21`)
*Tactical AI, human sight and hearing, squad radio teamwork, vehicle tactics, and Host-Only Co-op QoL for Easy Red 2*

> **Compatibility:** Built and tested on **Easy Red 2 Steam Public** (`Iwo Jima` `buildid 27471949`) and **`publicbeta`** from the same single DLL.

**Find it on:** **[Nexus Mods](https://www.nexusmods.com/easyred2/mods/180)** · **[Steam Community Guide](https://steamcommunity.com/sharedfiles/filedetails/?id=3852152723)** · **[Steam Discussions](https://steamcommunity.com/app/1324780/discussions/0/564801369037487413/)** · **[Official ER2 Discord (`||mod-sharing`)](https://discord.com/channels/778000642932211752/1579279784632918086)**

**[What Is Battle Hardened](#what-is-battle-hardened)** · **[Screenshots](#screenshots-and-live-ab-showcase)** · **[How to Install](#how-to-install-and-uninstall)** · **[What Changes In-Game](#what-changes-on-the-battlefield)** · **[Co-op & Mods](#co-op-and-mod-compatibility)** · **[Hotkeys](#in-game-hotkeys)** · **[FAQ](#frequently-asked-questions-faq)** · **[Bug Reports](#reporting-bugs)** · **[Under the Hood](#under-the-hood-technical-docs-and-benchmarks)** · **[Credits](#update-cadence-ai-note-and-credits)**

> **Before Posting / Support Policy**
> 1. Press **`F6`** in-game (**Quick Setup** + **Advanced: All 5 Tabs**) or check the FAQ below before asking how to disable a feature or tweak sight ranges / death screen text.
> 2. Bug reports require your **mod version**, **map name**, and an **`F6` "Bug Snapshot (Copy)"** paste (plus `LogOutput.log` for crashes); reports missing those details will be skipped.
> 3. Updates are batched on a **weekly or biweekly** cadence rather than daily hotfixes. Feedback is still read, but not every comment gets a reply.
> 4. Older releases stay on **GitHub Releases** — no custom downgrader scripts or per-ISP troubleshooting are maintained.

---

## What Is Battle Hardened

**Battle Hardened** is a tactical AI, Co-op, and battlefield immersion mod for *Easy Red 2*.

Instead of "soldier go and kill," bots try to stay alive first and win second. Three layers of AI run with inverted priorities:
* **HQ:** Win > Survive
* **Squad Leader:** Win & Survive
* **Individual:** Win < Survive

Under the hood, every bot runs on the **H.A.R.M. (*Heuristic Action & Risk Model*)** decision engine, which weighs survival risk against objective progress in real time instead of following rigid scripts.

There are no aimbots, no 360-degree vision, and no HP bloat. Both teams deal with blind spots, reaction delays, hearing, and cover, so flanking, smoke, and knocking out enemy officers or radiomen actually matter.

* **Auto-Compatibility + Live Overrides:** Automatically detects 181 Nexus & community plugins at startup (including *ACM*, *ER2 Realism Overhaul*, *ER-V / Battle HUD*, *BloodWorks*, *BlastFX*, *Gore Enhanced*, *AI Rescue System*, *Lights-Out*, *Cochonnes*, *SSM*, *Advanced Weapon Handling*, *Magfix*, *Easy Red Gate*, *HDRI Lighting*, *Modern UI Overhaul*, *Asset Streaming Overhaul*, *Grenade Avoidance*, and *FieldKit V2*) and yields overlapping features without touching your config file. See the full [`tested mod list`](docs/mod-compatibility-matrix.md) or flip overrides live in `F6`.
* **1-Click Auto-Updater:** Run [`Launch-BattleHardened.bat`](Launch-BattleHardened.bat) on Windows to install or update in under a second and launch via Steam, so you do not have to swap `EasyRed2HumanAI.dll` by hand every patch.
* **Host-Only Co-op Friendly:** Host a match and unmodded friends automatically fight with and against the upgraded AI with nothing installed on their PC. Low-level vehicle steering and plane flight physics stay vanilla so terrain pathing stays reliable, while tactical armor, transport, crew, and air AI are heavily upgraded.
* **Light CPU Footprint & Instant Vanilla Toggle:** All debug tools ship OFF by default. Press **`F6`** to land on the streamlined **Quick Setup** view (curated everyday dials plus UI Scale and a 2-click Reset All Defaults button), or flip to **Advanced: All 5 Tabs** anytime for all **151 options** (including an opt-in **Tactical Intensity** cycle: `Standard` / `Hardened` / `Ruthless` / `Elite Enemy`). Press **`F8`** mid-match (`Ctrl+F8` when another mod uses `F8`) to switch back to pure vanilla AI without restarting.

---

## Screenshots and Live A/B Showcase

**[Watch the 65s 1440p60 Gameplay & Live `F8` A/B Showcase on YouTube](https://youtu.be/rWWX91Y6pnE)**

**Community Test Showcase:** [Human-Like CQB & MOUT AI Mod, Finally! — Test Run by Animal Xavier: Black Box](https://www.youtube.com/watch?v=C3fh-knFEB0)

**Community Full Stream:** [Iwo Jima is FINALLY Here! | Easy Red 2 No HUD Realistic Gameplay | Battle Hardened Mod — Animal Xavier](https://www.youtube.com/watch?v=XsNMPN4lvPs)

**Community Feature:** [Easy Red 2 - The Only Mods You Need PT.2 [Nexus Mods] — CyberShotgun](https://www.youtube.com/watch?v=_okx6XlawC4)

**Community Gameplay:** [Suribachi Fortress - Easy Red 2 w/mods (Iwo Jima) — Tomofdahook17](https://www.youtube.com/watch?v=4HCUNgHW-y4)

**Community Showcase:** [Easy Red 2: Redux Modpack + Battle Hardened Mod — AFisShortOnWater](https://www.youtube.com/watch?v=iqPvUJ8VRoI)

**Community Showcase:** [Easy Red 2: Redux Modpack + Battle Hardened - Clip 2 — AFisShortOnWater](https://www.youtube.com/watch?v=LuvlalgQZUc)

**Community Gameplay:** ["The Meat Grinder" - Easy Red 2 w/mods — Tomofdahook17](https://www.youtube.com/watch?v=Hct4JUGx5Jo)

**Community Gameplay:** [Iwo Jima Like a Sergio Leone Western | Easy Red 2 No HUD | Blackest Sands — Animal Xavier: Black Box](https://www.youtube.com/watch?v=J1qBmCvwAzA)

| Live `F8` Performance & Mod CPU Proof | Ground H.A.R.M. Inspector (Hard Cover + Smoke) |
| :---: | :---: |
| ![Live F8 Perf Proof](docs/images/perf-ab-proof.jpg) | ![Ground H.A.R.M. Inspector](docs/images/ground-harm-inspector.jpg) |
| **`F6` 5-Tab Live Feature Menu** | **`F5` Playlist & Bot-Scale Picker + `F10` Telemetry** |
| ![F6 Config Menu](docs/images/ui-f6-config-menu.jpg) | ![F5 & F10 QoL Suite](docs/images/ui-f5-f10-qol.jpg) |
| **Radio-Gated `M`-Map HQ Command Net & Artillery Status** | **Normandy Urban Courtyard & Pacific Beachhead Assault** |
| ![M-Map HQ Command Net](docs/images/ui-hq-command-map.jpg) | ![Combined-Arms Action](docs/images/action-tunisia-combat.jpg) |

---

## How to Install and Uninstall

| Requirement | Details |
| :--- | :--- |
| **Game Version** | **Easy Red 2** on Steam `public` (`Iwo Jima` `buildid 27471949`) + Steam `publicbeta` from the same DLL |
| **Mod Loader** | **BepInEx 6 Bleeding Edge (`Unity.IL2CPP-win-x64`, build `#791+` recommended)** (included in the full zip) |
| **Last Confirmed** | **December 31, 2026** (`2026-12-31`) |

Download from **[GitHub Releases](https://github.com/sudravirodhin/easy-red-2-ai/releases)** or **[Nexus Mods](https://www.nexusmods.com/easyred2/mods/180)**:

### Option 1: 1-Click Auto-Updating Launcher (`Launch-BattleHardened.bat`) *(Easiest on Windows)*
Download **[`Launch-BattleHardened.bat`](Launch-BattleHardened.bat)** and run it from anywhere on Windows:
* Automatically locates your Steam *Easy Red 2* folder, checks GitHub for updates (with checksum verification), installs or updates the mod, and launches *Easy Red 2* via Steam.
* Want to update without launching? Run **[`Update-BattleHardened.bat`](Update-BattleHardened.bat)** instead. No need to drag and replace `EasyRed2HumanAI.dll` manually on each patch.

### Option 2: Quartermaster Mod Manager or Existing BepInEx (`EasyRed2HumanAI-v1.3.21-Plugin-Only.zip`)
* **Using [Quartermaster - ER2 Mod Manager](https://www.nexusmods.com/easyred2/mods/107):** Let Quartermaster set up BepInEx 6 IL2CPP, download **`EasyRed2HumanAI-v1.3.21-Plugin-Only.zip`**, and import it directly in Quartermaster's Mods tab (*do not* import the `with-BepInEx` zip).
* **Already have BepInEx 6 BE (`Unity.IL2CPP-win-x64`) installed manually?** Extract the plugin so it lands at:
  ```text
  Easy Red 2\BepInEx\plugins\EasyRed2HumanAI.dll
  ```

### Option 3: Manual Fresh Install (`EasyRed2HumanAI-v1.3.21-with-BepInEx.zip`)
1. Open your **Easy Red 2** folder (next to `Easy Red 2.exe`).
2. Extract **`EasyRed2HumanAI-v1.3.21-with-BepInEx.zip`** directly into that folder.
3. Launch the game via Steam or `Launch-BattleHardened.bat`.

<details>
<summary><b>Linux &amp; Steam Deck (Proton) + Experimental macOS Setup</b></summary>

1. In Steam: right-click **Easy Red 2** -> **Properties** -> **Compatibility** -> check **Force the use of a specific Steam Play compatibility tool** -> select **Proton Experimental** or **Proton 9.0+**.
2. Open **Manage** -> **Browse local files** and extract **`EasyRed2HumanAI-v1.3.21-with-BepInEx.zip`** directly into that folder.
3. Under **Properties** -> **General** -> **Launch Options**, paste:
   ```bash
   WINEDLLOVERRIDES="winhttp=n,b" %command%
   ```
4. Launch via Steam. Windows and Linux/Proton players can host or join each other cleanly. *(For Apple Silicon macOS testing, see [docs/MACOS_EXPERIMENTAL.md](docs/MACOS_EXPERIMENTAL.md).)*

</details>

### Switching Back to Vanilla or Uninstalling
* **Mid-match:** Press **`F8`** at any time to switch back to pure vanilla AI without restarting.
* **Clean disable or removal:** Run **[`Uninstall-BepInEx-Mod.bat`](Uninstall-BepInEx-Mod.bat)** inside your *Easy Red 2* folder to temporarily disable the mod (`[1]` / `[2]`) or uninstall it (`[3]`).

---

## What Changes on the Battlefield

### 1. Vision, Hearing & Stealth
* **Stance Spotting & Night Light Scaling:** Bots spot farther or closer based on your stance (`150m` standing / `80m` crouched / `40m` prone), use narrow long-range sight cones instead of 360-degree eyes, and scale stealth with the **Night Light** difficulty slider.
* **Human Reaction Times & Shooter-Only Reveals:** Soldiers react after `0.12s-0.65s` delays rather than instant snap-aiming, and firing exposes only the shooter (with directional muzzle-flash spotting through bushes) rather than exposing the whole squad.
* **Player-Parity Hearing:** Soldiers turn toward close footsteps (`<= 17m` sprint / `<= 9.5m` walk) and nearby enemy voice callouts (`<= 16-19m`, enclosed vehicle crew excluded), crouch silently, and track gunfire and tank engines, with hearing reduced by rain and heavy Artillery blasts.
* **Enemy Uniform Disguise & Gunfire Glances:** Optional **Enemy Uniform Disguise** lets you slip past foes until you attack one (resets after `20s` out of sight beyond `35m`). Non-squad friendlies shoot at enemy clothes on sight until you strip them via `"Take off uniform"`.

### 2. Infantry, Cover & Survival
* **Hard Cover, Micro-Terrain & Doorway Caution:** Soldiers tell hard walls, metal, and terrain cover apart from thin bushes under incoming fire, tuck into reverse slopes and craters on open maps, route around unbroken walls through side doors, stay ducked longer at suppressed windows, pause follower conga-lines after fresh doorway casualties, and turn cleanly before throwing grenades.
* **Grenade Evasion, Blind Room Frags & Blast Shielding:** Soldiers scale evasion to actual mission blast radii (including burning white phosphorus), ignore grenades held in hand and airborne friendly throws until first bounce/impact, kick close-feet grenades back (`<= 2.0m`), sprint for reachable hard cover or corners instead of stopping early, and brace prone at the last moment. Occasionally bots toss a restrained blind frag into a room where they just saw an enemy vanish (`<= 18m`), while trenches and solid walls shield blast damage.
* **Drag-to-Cover Medics, Field Stabilization & Surrender Tiers:** Medics hold under heavy killzone fire, drag casualties out of light exterior fire behind cover before reviving, finish short hops into cover before reloading or bandaging, and follow historical surrender doctrine tiers across Pacific, Eastern Front, Sino-Japanese, and Western theaters (canceling melee/bursts on visible surrenders). Players (`"Stabilize Bleeding (+45s)"`) and nearby AI buddies can also use a casualty's bandage once to extend bleed-out.
* **Ballistic Smoke & Strongpoint Bounding:** Squads leapfrog between building strongpoints, throw crossing smoke once per lane along threat lines, keep defensive smoke off friendly firing positions and cross-squad MG, AT, artillery, or player fire lanes unless covering a retreat or wounded rescue, step behind cover before bandaging, and never treat white phosphorus as cover smoke.
* **Ammo-First Scavenging, CQB Reload Cover & Weapon Handling:** Low-ammo bots borrow from teammates (`18m`), ammo crates, and corpses before picking up dropped guns (**Full-Auto SMG/AR > MG > Semi-Auto > Bolt-Action**, plus picking up fallen squadmates' MGs). Exposed infantry caught empty/reloading `5-22m` from a visible enemy duck behind nearby cover or pull back instead of marching straight ahead while reloading (point-blank melee inside `<= 4.8m` and in-cover defenders stay unchanged). Pre-mounted mission and loadout bayonets stay fixed while situational bayonets mount for charges, close quarters, or empty mags, plus cleaner **Lee-Enfield** reloads and smart reload canceling.
* **Flamethrower Fuel-Tank Detonations:** Direct rear-chest hits on AI or human flamethrower carriers can ignite their backpack fuel tank into a tight flash-fire burst and brief burning patch (rare on standard ball rounds, high on tracers, heavy MGs, fire, and explosives; toggleable in `F6` and off in Vanilla PvP Mode).
* **Squadmate Vengeance & Return Fire:** Soldiers who see or closely hear a squadmate get killed turn toward the gunfire and prioritize firing back once they have line of sight (below immediate self-defense and close-quarters threats; treats AI and human killers identically).

### 3. Armor, Transports, Air & Emplacements
* **Full Tactical Armor & Crew AI (Vanilla Steering/Flight Physics):** Low-level steering and plane flight physics stay vanilla so vehicles do not break on bridges or terrain, while tank combat AI is heavily rebuilt: buttoned tank gunners peer through narrow gun slits fed by a 360° sweeping Commander periscope (`0.65s-1.48s` intercom handoff, no more 360° tank vision), tanks hold tactical standoff (`48-92m` with infantry screens, `74-122m` alone, rolling onto clear caps or in overtime; indirect artillery like `M8 Scott` and `Katyusha` holds `150-255m`), and crews select `AP`/`APHE` vs. `HE`/coax intelligently with danger-close safety.
* **Smart Armor Facing, Corner Holds & Wall Escape:** Tracked tanks angle frontal armor toward tank and AT threats when halted (with casemate TD deadbands, brief corner holds when targets duck behind buildings, and clean aborts instead of reversing endlessly into walls), while rear-AA / cab-obstructed halftracks (like the M15 CGMC) angle `+/-90°` broadsides on ground threats.
* **Open-Mount Ducking, Smart AT/MG Choice & Biplanes:** Suppressed open-mount gunners crouch down when the seat allows it, crews pick AT guns when enemy armor threatens and switch to HE or coax on infantry once AP reserves get low (or resume interrupted gun runs when clear), tripod MGs clear sandbag parapets cleanly with safe friendly-fire clearance, and slower biplanes scale dive alignment and urban CAS sightlines.
* **Repairs, Seat Promotion & Slow-Vehicle Takeover:** Field repairs restore broken tracks and wheels cleanly after a `4.5-6.5s` combat lull, crews promptly reboard, revived vehicle crew walk back to remount their active combat vehicle (no teleporting), an optional off-by-default `F6` toggle lets bailed tank crews scavenge nearby weapons and keep fighting instead of retreating, surviving crew promote into vacant driver/gunner seats while honoring player seat orders, and players can take over slow or halted (`<= 12 km/h`) full friendly ground vehicles.
* **Tiered Transport Dismounts, Landings & Tank Lanes:** Soft-skinned trucks and armored halftracks drop infantry earlier behind cover using realistic sight, gunfire, and radio cues (`F6` standoff preset: **Close / Balanced / Cautious**), while armed halftracks keep their driver and gunner aboard to support dismounts. Landing craft wait for shallow/dry shore before unloading (putting junior riflemen on driver/gun seats ahead of Squad Leaders and Radiomen), nose-blocked tanks apply bounded reverse nudges + repaths, and infantry step out of rolling friendly tank paths automatically.

### 4. Squads, Radiomen & HQ Command Net
* **Radio-Gated `M` Map Command Net, Retakes & Spread:** Open **`M`** in solo or multiplayer to see HQ orders, squad flank arrows, Defensive Lines, and Artillery readiness (`READY` / `BUSY` / `UNAVAILABLE`) when your squad has a working radio or stays within `22m` of a linked radio/vehicle (falling back to `"NO SIGNAL"` when cut off, or Runner Net on zero-radioman missions). Defenders counterattack to retake lost flags while another point in the phase remains open, Classic Operation attackers spread cleanly across multi-flag phases, and `F6` **Invader Flag Garrison Mode** (`Auto / Off / 1 / 2 Squads`) controls post-capture holds.
* **Artillery Discipline, Callouts, Individualism & Ceasefires:** AI explosive artillery follows a configurable faction cooldown (`75s` default, `0` disables for external cooldown mods), shorter `~28s` barrages, `45m/55m` danger-close safety, `+8s` splash-down hold tails, and recognizes crewed static guns/emplacements as valid HE targets. AI smoke artillery runs its own `60s` cooldown and yields when HQ wants HE on a valid target so batteries stop looping smoke over exposed guns and bunkers. Spotting voice callouts deduplicate per multi-squad engagement while urgent grenade/medic/hit warnings stay instant, `F6` **AI Individualism** (`0% / 50% / 100%`) + soft squad-leader cover tethers govern solo flanking, witness reactions make wingmen hesitate when a buddy drops, player-led Hold-Fire ambushes stay covert, and losing forces enforce a full match-end ceasefire.
* **Native HQ & Order Banners, Doctrines & Personalities:** Native ER2 HQ and squad radio order banners alert you to key shifts (`Balanced (Key Orders)` default in `F6` Tab 5, switchable to `Urgent Only` or `All Radio`). The `M`-map header shows **your side's own doctrine** separately from **the map's theater atmosphere** (e.g., `US Firepower | Theater: Island Garrison`), drawing from **21 National Doctrines** (including Iwo Jima coastal/inland defense), **9 Historical Battle Atmospheres**, **30 Role Personalities**, SL bravery auras, and 15-minute uniform-rank veterancy.

### Doctrines, Theaters & Personalities (Plain-English Overview)
Every battle stacks **two plain-English layers** so different armies and maps actually feel distinct — with zero aimbots or extra HP:
* **Your Nation's Doctrine (left side of `|` on the `M` map):** How your army fights (e.g., *Wehrmacht Schwerpunkt* uses independent NCO flanking and heavy MG pinning; *US Firepower* leans on long radios, smoke, and holding briefly under HE prep; *British Combined Push* advances in tight SL-led "Bite & Hold" sections; *Red Army Deep Battle* favors wide pincers and relentless SMG/grenade shock; *IJA Infiltration* uses early-war stealth while 1945 Iwo Jima/Peleliu/Okinawa defenders switch to *IJA Defense-in-Depth* with banzai disabled; *France* and *Italy* evolve historically in 1943–45; *Finland* fights wide *Motti* encirclements).
* **The Map's Theater Atmosphere (right side: `Theater: ...` on the `M` map):** Shared mission conditions (*Order No. 227*, *Kessel Pocket*, *Urban Fortress*, *Beachhead*, *Bastogne*, *Island Garrison*, *Mountain Ridge*, *Armored Spearhead* [German-invading Balaton only, never Soviet *Vienna Offensive*], *Night Airborne*).
* **30 Soldier Personalities & 15-Minute Veterancy:** Each soldier rolls a role personality (*Spearhead* vs *Old Guard* SL, *Anchor* vs *Assault* MG, *Cautious* rookies settling into *Composed* veterans, *Brawler* vs *Sniper* tank crews, *Ace* vs *Disciplined* pilots) and gradually earns steadier nerves and uniform rank promotions (`Private` -> `First Sergeant`) just by surviving and fighting.

> **Review all 21 doctrines & 9 theaters without reading code:** See **Part 1 (Plain-English Player Guide)** at the top of **[`docs/doctrines-and-personalities.md`](docs/doctrines-and-personalities.md)** — exact multipliers and programmer notes live separately in **Part 2** right below it.

### 5. Immersion, QoL & Companion Mods
* **`F5` Map Picker & Instant Action:** Launch straight into a random owned vanilla mission (`Instant Action`), queue the rest of that campaign (`Queue Instant Action`), build multi-map playlists, and scale Allies/Axis bots (`25%-300%`).
* **Obituary, `F7` Dogtags, Spectator & Vocal Personas:** Detailed Cause-of-Death cards (`Bled out`, weapon, caliber, distance, soldier age), searchable `F7` Dogtag Archive, stabilized Free-Cam & 4-mode Spectator HUD (`F`), 492 restored vanilla voice lines with tunable bell-curved per-soldier pitch (`VoicePitchSpread` in `F6`), subtle FMOD timbre/combat grit/armored-intercom EQ, consistent per-soldier take selection, and smoothed plane engine audio.

---

## Co-op and Mod Compatibility

| Mode | What Happens |
| :--- | :--- |
| **Hosting for Vanilla Friends *(Host-Only)*** | Unmodded friends fight with and against full Battle Hardened AI, hear native voice callouts, see Artillery/HQ dispatches, and get Co-op penetration and smooth pilot sync with zero install on their PC. |
| **Joining a Vanilla Server *(Client-Only)*** | Local HUD and QoL tools work right away: Cause-of-Death obituary, `F7` Dogtags, Quick-Tap `Tab` spotting, Tactical Reload/Bipod Cancel, plane audio smoothing, and your own AI crew behavior. |
| **Host + Clients Both Modded** | Everything stays synced cleanly, including Co-op scoreboard attribution, remote death cards, and 3D uniform rank badges. |

**Automatic Multi-Mod Compatibility (Zero Manual Config Edits):**
* **Clean Companions:** *BloodWorks v2.0.0*, *Gore Enhanced*, *Lights-Out Death Effect*, *SSM v2.0.0*, *Post Scriptum Sound Mod*, *Gunplay Overhaul*, *Better Scopes*, *HDRI Lighting*, *Asset Streaming Overhaul*, *Modern UI Overhaul*, *Cochonnes Dynamic ER2*, *FieldKit V2*, *ER2 Mod Manager*, plus **100+ additional verified BepInEx 6 QoL, audio, weapon, HUD, and weather plugins**.
* **Gameplay Companions & Live Bridges (Full `NativeDetours` Kept ON):** *AI Rescue System* (`v0.2` & `v2.0` live rescue/medic cooperation bridge), *Cochonnes Immersive HUD* (projects HQ Command Net onto its Topographic Map), *Advanced Weapon Handling*, *Magfix*, *Easy Red Gate*, *Artillery Cooldown* (keeps BH danger-close safety), *Stix's UngodlyBallistics*, *AI Grenade Avoidance*, *ER2 Tank AI Overhaul* (yields overlapping tank/crew/APC hooks), *Unit Animation Overhaul* (yields auto-peek when its CoverAim is enabled), and *ER2 Explosive Flamethrower Tank*.
* **Major Overhauls (*ACM*, *ER2 Realism Overhaul*, *sfg1145 Realism Overhaul*, *ER-V 2.5 / ER2 Battle HUD*, *UngodlyAI*, *Cochonnes Enhanced AI / Vehicle Realism*):** Automatically yields overlapping hooks at startup without changing your config file (`BepInEx 6.0.0-be.791+` recommended for *ER-V*; all 29 *ER-V 2.5.36* plugins covered). Any yielded feature is marked `[YIELDED]` in `F6`, and you can flip manual overrides live whenever you want.

See the complete **[Tested Mod Compatibility Matrix (`181` Plugins)](docs/mod-compatibility-matrix.md)** (and [`docs/technical-reference.md`](docs/technical-reference.md) for Co-op sync details).

---

## In-Game Hotkeys

| Key | Action |
| :--- | :--- |
| **`F5`** | Open Campaign / Workshop Playlist, Difficulty, **Instant Action**, & Bot Scale (`25%-300%`) Menu |
| **`F6` / `Shift+F6`** | Open **Live Config Menu** (defaults to **Quick Setup**, switches to **Advanced: All 5 Tabs** for all `151` options, 2-click Reset All Defaults, click-to-rebind hotkeys & Single-Hotkey Mode) / **Welcome Field Guide** |
| **`F7`** | Open Searchable **Dogtag Collection Archive** |
| **`F8`** | **Master ON / OFF Switch** to toggle cleanly back to 100% Vanilla AI mid-match |
| **`F9`** | Reload `.cfg` config file from disk |
| **`F10`** | Toggle Live Tactical Telemetry Card (all debug toggles ship **OFF** by default) |
| **`M`** | Open Tactical Map + Radio-Gated **HQ Command Net** & Artillery status |
| **`F` *(Free Cam)*** | Cycle Spectator View (`Full Tactical` -> `Objectives Only` -> `Clean Cinema` -> `Command Net Overhead`) |

---

## Frequently Asked Questions (FAQ)

<details open>
<summary><b>Common Questions from Steam, Nexus &amp; Discord</b></summary>

1. **Why is this on Nexus Mods / GitHub instead of Steam Workshop?**  
   Easy Red 2's Steam Workshop only hosts maps, missions, campaigns, assets, and Lua scripts, not BepInEx 6 IL2CPP code plugins. We don't put up non-working Workshop placeholders just to redirect people; *Battle Hardened* lives on Nexus Mods and GitHub and applies to every vanilla campaign, DLC, and Workshop map automatically.
2. **Does it work on the Steam Beta branch?**  
   Yes. The same universal DLL works on both **Steam `public` (`Iwo Jima`, `buildid 27471949`)** and **Steam `publicbeta`**, with a startup check that flags if a future Beta hotfix changes game internals.
3. **Should I download `Plugin-Only.zip`, `with-BepInEx.zip`, or `Launch-BattleHardened.bat`?**  
   * Run **`Launch-BattleHardened.bat`** on Windows if you want automatic install, one-click updates, and Steam launch with zero manual DLL copying.
   * Use **`Plugin-Only.zip`** with **Quartermaster Mod Manager** (or an existing BepInEx 6 BE install).
   * Use **`with-BepInEx.zip`** for a manual all-in-one install.
4. **Do my friends need to install it for Co-op?**  
   No. **Host-only works out of the box.** Unmodded friends get the smarter AI, voice callouts, and briefings automatically with nothing installed on their PC.
5. **Does it work with *ACM*, *ER2 Realism Overhaul*, *ER-V*, *BloodWorks*, *AI Rescue System*, *Cochonnes*, *SSM*, or other Nexus mods?**  
   Yes. Startup Auto-Compat detects 181 audited Nexus and GitHub plugins and yields overlapping hooks cleanly without editing your config file (marked `[YIELDED]` in `F6`), and you can override individual toggles live in `F6`. Check the [full tested compatibility list](docs/mod-compatibility-matrix.md).
6. **Why does my `M` Map say `"NO SIGNAL"` or hide some squads?**  
   Radio-Net realism: HQ orders and friendly squad routes only show when your squad has a live radioman or you are within `22m` of another linked radio or crewed vehicle. Cut-off squads stay hidden until reconnected (missions with zero radiomen automatically switch to Runner Net).
7. **Is this a "hardcore laser-bot" mod? Will it hurt my FPS?**  
   No to both. Bots have zero aimbots, zero wallhacks, and zero extra HP, so sneaking, smoke, and flanking work better than vanilla. All debug tools ship OFF by default, and you can press **`F8`** mid-match any time to A/B test FPS live.
8. **Does it work with Realistic difficulty?**  
   Yes. Native HQ command banners still show on Realistic (they only hide if you manually turn off **Enable GUI** or **Objective UI** in game settings), the `M` Map Radio Net still works, and *Battle Hardened* scales AI night sight directly off Realistic's `50%` **Night Light** slider alongside mission explosion radii.
9. **Does it work on Steam Workshop custom maps and Dynamic Operations?**  
   Yes on custom maps with a valid navmesh/cover setup from the map author (you can also add optional `battle_hardened.json` mission overrides). `F5` **Instant Action** filters to owned normal campaign missions and skips Dynamic Operations and Training ranges.
10. **Enemy soldiers ignore me in their coat, or friendly soldiers keep shooting me!**  
    That is **Enemy Uniform Disguise** (`F6 -> Tab 3`): captured enemy coats let you slip past foes until you attack one (resets after `20s > 35m` out of sight), **but non-squad friendlies mistake you for the enemy until you strip it off** via `"Take off uniform"` in your inventory (or toggle it off in `F6`).
11. **How do I turn off Cause-of-Death text or change AI spotting distances (e.g., on desert maps)?**  
    Press **`F6`** and turn off **Death Screen Kill Attribution + Age** directly on **Quick Setup**. For longer desert firefights (like Faid Pass), raise `StandingSightRange` and `CrouchingSightRange` in `BepInEx/config/com.easyred2.humanai.cfg`, or turn off **Preserve Stance Stealth in Combat** in `F6` -> Advanced Tab 3.
12. **Why does the `M` Map card say `US Firepower | Theater: Island Garrison` (or another Theater name)?**  
    The left side is **your army's own national doctrine**; the right side (`Theater: ...`) is the **map-wide battle atmosphere** affecting both sides according to their role. See the plain-English breakdown in **[`docs/doctrines-and-personalities.md`](docs/doctrines-and-personalities.md)** (Part 1).
13. **How do I test Vanilla vs. Modded or uninstall?**  
    Press **`F8`** in-game at any time to toggle pure vanilla AI without restarting, or run `Uninstall-BepInEx-Mod.bat` between sessions. *(Debug keys `F8`/`F9`/`F10` can also be disabled in `F6`.)*

</details>

---

## Reporting Bugs

Hit a bug, crash, Co-op desync, or stutter? The easiest way to share diagnostics is the **One-Click `F6` Bug Report Dumper**:
* **Instant snapshot:** Click **`Bug Snapshot (Copy)`** on the bottom bar of **`F6`** (from any tab) to save a sanitized `.txt` snapshot to `Easy Red 2\BepInEx\BugReports\` and copy the full text to your clipboard for instant pasting.
* **Timed full-battle bundle:** Under **`F6 -> Tab 5`**, pick **`30s` / `60s` / `90s` / `5m`** and click **`Record <dur> Report (.zip)`** to capture start/end snapshots, hitch summaries, and `BotActionTrace.jsonl` into one `.zip` inside `BepInEx\BugReports\` (with early **Stop Report** and auto-save on mission end/exit).

Open a report using the **[GitHub Bug Report Template](https://github.com/sudravirodhin/easy-red-2-ai/issues/new?template=bug_report.md)** (or the **[Nexus Mods Bugs tab](https://www.nexusmods.com/easyred2/mods/180?tab=bugs)**) and paste/attach the snapshot or `.zip`, plus for crashes:

1. **`Easy Red 2\BepInEx\LogOutput.log`** *(startup mod list and any errors)*
2. **`%USERPROFILE%\AppData\LocalLow\Corvostudio\Easy Red 2\Player.log`** *(Unity engine/crash log)*

Include the map name, Solo vs. Co-op Host/Client, other installed mods, and whether pressing **`F8`** stops the issue.

---

## Documentation (Plain-English & Technical)

**Plain-English Player Guides (no code or formulas required):**
* **[`docs/doctrines-and-personalities.md` — Part 1](docs/doctrines-and-personalities.md#part-1-plain-english-player-guide)** - Every nation's doctrine, all 9 map theaters (`Doctrine | Theater` on the `M` map), role personalities, and 15-minute veterancy in plain English
* **[`README.md` FAQ](#frequently-asked-questions-faq)** & **[`CHANGELOG.md`](CHANGELOG.md)** - Everyday toggles, support policy, and plain-English TL;DR summaries for every release

**Programmer & Modder Technical Docs:**
* **[`docs/technical-reference.md`](docs/technical-reference.md)** - Engine hooks, 3-layer H.A.R.M. architecture, Photon Co-op matrix, companion plugin IDs, automated QA receipts, and 1080p benchmarks
* **[`docs/doctrines-and-personalities.md` — Part 2](docs/doctrines-and-personalities.md#part-2-programmer--modder-technical-reference)** - Exact doctrine multipliers, era/elite overrides, theater clamps, and H.A.R.M. utility weights
* **[`docs/design-and-justifications.md`](docs/design-and-justifications.md)** - Design invariants, `GameAssembly.dll` root causes, and source module map
* **[`docs/mod-compatibility-matrix.md`](docs/mod-compatibility-matrix.md)** - Full `181`-plugin auto-compatibility audit and yield rules
* **[`docs/PERFORMANCE_BENCHMARKING.md`](docs/PERFORMANCE_BENCHMARKING.md)** - How to run your own `F8` A/B FPS and trace checks

---

## Update Cadence, AI Note, and Credits

**Update Cadence:** Batched weekly or biweekly maintenance releases (with game-update hotfixes when Steam patches break internals).

> **Transparency Note:**  
> I use AI/LLMs to help write code alongside my own dev work and testing. All source code, tests, and benchmarks are open on GitHub.

**Inspiration & Loader:**  
Credit to **[AtlasActual (`Easy-Red-2-Realism-Overhaul`)](https://github.com/AtlasActual/Easy-Red-2-Realism-Overhaul)** for inspiring parts of the combined-arms roadmap, and the **[BepInEx Team](https://github.com/BepInEx/BepInEx)** for the IL2CPP loader.

**Community Testers & Contributors (`v1.1.0-v1.3.21`):**  
Thanks to **`sysuah` / `naruto6440752`**, **`Muruyamaliangshu`**, **`BerenOneHand`**, **`Animal Xavier`**, **`YouMoMCallME` / `YouMoMCallMee` / `YOUMOMCALLMEE`**, **`Placeholder`**, **`2ndarium` / `2ndary`** (*AI Rescue System* and tactical map symbol pack), **`vros`**, **`NeptuneTheGreat`**, **`TheCalcMan`**, **`Monsieur`**, **`Ineloquent Reverie`**, **`maggotnum`**, **`Se7enupMustang`**, **`lovlxshed`** (*ACM* continuation, *Lights-Out Death Effect*, and *ER2 Grenade Avoidance*), **`Biarchus Longpretzel Misholder`**, **`MainQuestish`**, **`qin666yy`**, **`BobCranesTripod`**, **`kijin13`**, **`MeguminAura`**, **`Disconnect`**, **`Quentin | Jagdpanzer IV`**, **`CaptainFrostty`**, **`afc1915`**, **`Kismakkasz`**, **`BB15NYC`**, **`Tiny42069`**, **`Prince.ofPride`**, **`chenxiang6666`**, **`anthony1098`**, **`ZoneBandit69`**, **`Alysson2314`**, **`Hanagawa46`**, **`PanzerDragon45`**, **`ElvasPL` / `DJ Azbest`**, **`Indy409`**, **`Tomofdahook17`**, **`Dxdd❀xy`**, **`KasamatsuNoFatty`**, **`TheLiberator`**, **`Zhaashi`**, **`AF is short on Water`**, **`mp44mg42`**, **`VeteranOxygenInhaler`**, **`Trapezdy`**, and **`ChefSuperEvilDerek`** for the bug reports, diagnostics, and feedback.
