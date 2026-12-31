# Battle Hardened — Mod Compatibility Matrix (`181` Tested Plugins)

Battle Hardened automatically inspects loaded BepInEx 6 IL2CPP plugins at startup (after `Chainloader.Finished`), detects `181` known plugins without editing their or your `.cfg` files, yields any genuinely contested subsystems cleanly, bridges live tactical state where helpful, and leaves uncontested tactical/AI features + Win64 `NativeDetours` running at full speed.

> **Safety Net for New Mods:** Any unlisted plugin defaults conservatively to `UnknownThirdParty`, keeping managed HarmonyX hooks active while stepping back on native detours so it never crashes your stack. Personal or unlisted clean-companion plugins can optionally be whitelisted via `CompatTrustedCompanionGuids` in `.cfg` to retain Win64 `NativeDetours` while keeping per-method Smart NativeDetour fallback active. Drop a Nexus link or `BepInEx\LogOutput.log` in Discord or [GitHub Issues](https://github.com/sudravirodhin/easy-red-2-ai/issues) and we'll binary-audit it into the verified list.

---

## 1. How Auto-Compat & Hotkey Coexistence Work

* **Zero Config Mutation:** Detected yields are runtime-only and marked `[YIELDED: <Mod>]` inside the **`F6`** 5-tab config menu. You can still manually toggle individual overrides live in `F6`.
* **Smart Win64 NativeDetours Preserved:** Across our Nexus binary audit (`87` newly audited plugins + previous ecosystem stack), **zero** clean companion mods conflict with Battle Hardened's 23 hot native detours, and `ER2 Vehicle Realism` overlaps **only 1** (`TurretAI.AutoPilot`)—auto-chaining that method via HarmonyX while leaving `22/23` (`23/23` without TankRealism) native detours active.
* **Shared Hotkey Guard:** When a loaded mod binds **`F8`**, **`F9`**, or **`F10`**, Battle Hardened's corresponding debug hotkey automatically shifts to **`Ctrl+F8` / `Ctrl+F9` / `Ctrl+F10`** and notes shared **`F5` / `F6` / `F7` / `M`** bindings in `LogOutput.log` and the `F6` banner. All BH hotkeys can also be rebound live in `F6`.

---

## 2. Heavy Overhauls (Full Multi-System Yield)

| Mod | Nexus / Source | GUID | Auto-Yielded BH Subsystems | Shared Hotkeys |
| :--- | :--- | :--- | :--- | :--- |
| **ACM** (incl. 2.1.1/Beta Patch) | `#62` / `#141` | `AdvancedCombatMovement` | `NativeDetours`, `FriendlyVehicleRightOfWay`, `LiveGrenadeReflexes`, `SmartTankCrewRepair`, `TacticalReloadAndBipodCancel`, `QuickTapSpot`, `VehicleRoadAndClearPathing`, `UrgentVehicleCruiseSpeed`, `SmartApcDismount`, `CombinedArmsPrioritySupport`, `MacroObjectiveDirector` | `F9` (Restart Mission) |
| **ER2 Realism Overhaul** *(AtlasActual)* | GitHub | `ca.antoi.er2.tacticalai` | `NativeDetours`, `BoundingOverwatch`, `MacroObjectiveDirector`, `AntiStacking`, `ProactiveEmplacementStaffing`, `CombinedArmsPrioritySupport`, `ThinCoverPenetration`, `SmartApcDismount`, `ParachuteWindDrift`, `SpectatorHudRetention`, `ProceduralMicroCover`, `AutoPeekOverCover` | — |
| **Realism Overhaul** *(sfg1145)* | `#123` (`1.33.217`) | `er2realismfixesnoverhaul` | `NativeDetours`, `RealisticVehicleArmor`, `SmartTankCrewRepair`, `CombinedArmsPrioritySupport`, `SmartVehicleAmmoSelection`, `VehicleRoadAndClearPathing`, `UrgentVehicleCruiseSpeed`, `ProactiveEmplacementStaffing` (BH loads first & pre-patches `TurretAI.CanSee` / `TurretAI.AutoPilot` via HarmonyX so RO `HotNativeHooks` cleanly retains Harmony chaining; universal raw-detour prologue guard also skips double-detouring via `ExtDetourSkips` regardless of DLL load order) | `F7` (Dogtag Archive) |
| **UngodlyAI** *(StixsworldHD)* | `#20` | `com.stixsworldhd.easyred2.ungodlyai` | `NativeDetours`, `AdaptiveAiTickScaling`, `MacroObjectiveDirector`, `AntiStacking`, `TacticalRetreatsAndRegroup`, `CombinedArmsPrioritySupport` | `F6` (Feature Menu) |
| **ER2 Enhanced AI** *(Cochonnes)* | `#72` (`0.3.7`) | `cochonnes.er2.enhancedai` | `NativeDetours`, `LiveGrenadeReflexes`, `SmartTankCrewRepair`, `CombinedArmsPrioritySupport` | — |
| **ER-V 2.5 Battle HUD** (`2.5.36`) | Workshop `3841336941` / `#116` | `local.er2.battlehud` | `NativeDetours`, `RealisticVehicleArmor`, `SmartTankCrewRepair`, `TacticalReloadAndBipodCancel`, `QuickTapSpot`, `PlaneAudioSmoothing` *(all `29` ER-V `2.5.36` plugins verified live on `BepInEx 6.0.0-be.755` with `DOTNET_TieredCompilation=0` / `ERV.CoreCLRBridge.dll` and on `be.791`; `be.791+` recommended)* | `F7` / `F8` / `F10` |

---

## 3. Gameplay Companions & Live Bridges (Smart `NativeDetours` Kept ON)

| Mod | Nexus # | Audited Ver | GUID | Yielded Feature / Live Bridge | Shared Hotkeys |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **AI Rescue System** *(2ndarium)* | `#155` | `0.2` / `2.0.0` | `2ndarium.Rescue.System` | Yields `BuddyCasualtyDragging` + `AntiDogpileMedicTriage`. **Live Bridge:** reads `ByRescuer`, `ByEscort`, `MedicCalls`, `Treating`, and `Defending` dictionaries so BH respects active rescues/medics in real time. | — |
| **Immersive HUD** *(Cochonnes)* | `#72` | `1.6.8` | `cochonnes.er2.immersivehud` | Yields `TacticalReloadAndBipodCancel`. **Live Bridge:** projects BH's HQ Command Net onto the Immersive HUD Topographic Map (`FullMap` / `TacticalMapApi`). | `M`, `F9` |
| **Advanced Weapon Handling** | `#127` | `0.10.0` | `er2.advancedweaponhandling` | Yields `TacticalReloadAndBipodCancel` so AWH owns reload/bolt/magazine state cleanly. | — |
| **Magfix** *(Empty Mag & Reload Fix)* | `#130` | `0.3.161` | `local.er2.magfix` | Yields `TacticalReloadAndBipodCancel`. | — |
| **Easy Red Gate** *(Battlefield Commander)* | `#98` | `1.4.62` | `er2.squadcommand` | Yields `MacroObjectiveDirector` during player RTS commander control. | `F8` (God View), `M` (Rally) |
| **Easy Red Command View** *(RTS & Wargame Mode)* | `#222` | `1.7.1` | `com.mainquestish.er2commandview` | Yields `MacroObjectiveDirector` & `TacticalRetreatsAndRegroup` so RTS commander orders, morale, and stage routs stay cleanly owned; Smart `NativeDetours` auto-chains `TurretAI.CanSee` & `AIVehicle.MovableVehicleRoutine` via HarmonyX while keeping `21/23` Win64 `NativeDetours`. | `F2` (Command View), `M` (Map in RTS) |
| **UngodlyBallistics** | `#56` | `3.0.0` | `com.stixsworldhd.easyred2.ungodlyballistics` | Yields `RealisticVehicleArmor`. | `F7` |
| **Artillery Cooldown** | `#133` | `1.x` | `easyred2.artillerycooldown` | Yields `AiArtilleryFactionCooldown` while keeping BH danger-close safety. | — |
| **AI Grenade Avoidance** | `#102` | `1.7.6` | `er2.grenade_avoidance` | Yields `LiveGrenadeReflexes`. | — |
| **ER2 Vehicle Realism** *(Cochonnes)* | `#72` | `1.9.26` | `cochonnes.er2.vehiclerealism` | Yields `RealisticVehicleArmor`, `SmartTankCrewRepair`, `PlaneAudioSmoothing`. Smart NativeDetours auto-chains `TurretAI.AutoPilot` via HarmonyX while keeping `22/23` Win64 `NativeDetours` active (`23/23` if TankRealism is disabled). | — |
| **ER2 — Tank AI Overhaul** *(Draxemir)* | `#202` | `1.1.0` | `ER2_TankAIOverhaul` | Yields `SmartTankCrewRepair`, `CombinedArmsPrioritySupport`, `SmartVehicleAmmoSelection`, `VehicleRoadAndClearPathing` (incl. tank rock-unstick assist), `UrgentVehicleCruiseSpeed`, `SmartApcDismount`. Smart NativeDetours auto-chains 3 shared targets (`TurretAI.AutoPilot`, `AIVehicle.MovableVehicleRoutine`, `VehicleTank.FixedUpdate`) via HarmonyX, skips 2 A* hot hooks cleanly, and keeps `18/23` Win64 `NativeDetours` active (`0` `DetourFails`, `0` `PatchErrs`). *Note: `ER2_TankAIOverhaul.dll` v1.1.0 itself allocates ~`98.5–165.1 KB/f` IL2CPP / ~`12.7–23.0 KB/f` .NET 6 in tank-heavy battles (verified even with BH `F8 OFF`), which can cause periodic ~10–15s .NET Gen1 GC hitches on mid-range CPUs.* | — |
| **Unit Animation Overhaul** *(Zhaashi)* | `#208` | `1.18.0` | `er2.unitdynamics` | Yields `AutoPeekOverCover` when `[Animation] Enabled = true` and `CoverAim = true` (auto-keeps BH auto-peek if either is `false`). Live-verified on *Stalingrad* (`90s`, `307.0 FPS` steady, `P99 160 FPS`, `0.23 ms/f` ModCPU, `17.4 KB/f` IL2CPP, `2.43 KB/f` Net6, `23/23` Win64 `NativeDetours`, `0` fallbacks/errors, `0` shared hotkeys; SP only — mod disables itself online). | — |
| **ER2 Explosive Flamethrower Tank** | — | `1.0.0` | `com.er2mods.FlamethrowerExplode` | Yields `FlamethrowerTankRupture` cleanly while keeping `23/23` Win64 `NativeDetours` active so both mods coexist without double-detonation. | — |

---

## 4. Clean Companions (`0` Yields, Full `23/23 NativeDetours`)

All plugins below are binary-verified `BepInEx 6 IL2CPP` plugins with clean HarmonyX chaining (`CompatYieldFlags.None`):

### Gore, Wounds, Ragdolls & Visual FX
* **BloodWorks v2.1.0** (`#59`, `ER2_BloodWorks` Manager `1.0.0` [default `Home`, live `ER2_BloodWorks.cfg` hotkey check], `ER2_Gore`, `ER2_ImpactFX`, `ER2_FleshWounds`, `ER2_DeathAnimations`, `ER2_ReactiveRagdoll`, `ER2_RemoveStains`) + **Live Bridge** for smoke/water decal occlusion & body settle pooling (`SprayPatches` surface/drop, `CrawlTrail`, and `ER2_Gore`)
* **BloodWorks Legacy Addon**: `ER2_RealisticEffects`
* **BlastFX** (`#213`, `1.01` / assembly `0.25.0`, `er2.blastfx`, `F10` test key auto-shifts BH `F10` -> `Ctrl+F10`, live `er2.blastfx.cfg` check, `23/23 NativeDetours`; compiled against `Il2CppInterop 1.5.3.0` / `BepInEx 6.0.0-be.791+`) — live-verified on `be.791` alongside BloodWorks `2.1.0` (`6/6 OK`, `17` occlusion hooks armed, `BloodWorks ImpactFX 2.1.0 found: soldier hits are left to it.`) on *Blitz on Stonne* (`60s`, `261.2 FPS` / `259.9` steady, `P99 111 FPS`, `0.34 ms/f` ModCPU, `IL2CPP 59.4 KB/f`, `Net6 26.79 KB/f`, `0` PatchErrs/crashes) & *Huangpu River Crossing* (Shanghai, `60s`, `283.4 FPS` / `277.7` steady, `P99 139 FPS`, `0.35 ms/f` ModCPU, `IL2CPP 49.2 KB/f`, `Net6 10.45 KB/f`, `0` PatchErrs/crashes; `impactFX_water` did not trigger in that 60s window)
* **Cinematic Warfare FX (`Cinematic Bleedout` v1.2)** (`#163`, `0.1.8`, `er2.community.cinematicbleedout`) + optional **Cinematic Bleedout – Lights-Out Compat Patch** (`#163`, `0.1.0`, `er2.community.cinematicbleedout.lightsoutcompat`, `F8` checkbox auto-shifts BH `F8` to `Ctrl+F8`, `23/23 NativeDetours`)
* **Gore Enhanced** (`#128`, `1.4.1`, `er2.gore`)
* **Lights-Out Death Effect** (`#40`, `2.0.2`, `er2.deathscreen.effect`, `F8` toggle) + **Live Bridge** preserving blackout state
* **Realistic Limb Injuries & Dismemberment** (`#81`, `2.13.101`, `er2.limbtweaks`)
* **ER2 Death Throes** (`#118`, `2.5.1`, `er2.deaththroes`)
* **ER2 Ragdoll Down** (`#117`, `1.0.0`, `er2.ragdolldown`)
* **ER2 Survivability** (`#155` bundle, `1.12.0`, `ER2_Survivability`)
* **Less Incapacitation Chance** (`#66`, `1.5.0`, `local.easyred2.downedchance`)
* **Bigger AT Explosions** (`#146`, `2.1.1`, `easyred2.biggeratexplosions`)
* **Bigger Explosive Radius (ER2 Boom)** (`#157`, `3.2.0`, `ER2_Boom`)
* **ER-V Decal Drop** (`local.erv.decaldrop`)
* **Cochonnes Immersive Effects** (`#72`, `1.13.18`, `cochonnes.er2.immersiveeffects`)

### Weapons, Gunplay, Combat & AI Tweaks
* **ER2 Gunplay Overhaul** (`#158`, `drax.ER2_GunplayOverhaul` — **Warning on `v1.20.0`:** obfuscated patch parameters (`<NULL NAME>`) crash HarmonyX `EmitCallParameter` on load and poison shared `Bullet.BulletDamage`, `GenericGun.Shoot`, `TurretGun.Shoot`, and `FPSGunManager.RecoilEffect` hooks for Battle Hardened (`Bullet_BulletDamage_Patch`) and other mods loading after it; older non-obfuscated builds were clean)
* **ER2 Better Scopes** (`#134`, `ER2_BetterScopes`)
* **ER2 Better Zoom** (`#74`, `1.0.0`, `ER2_Aim_Zoom`)
* **ER2 Free Aim** (`#131`, `1.1.0`, `ER2_FreeAim`)
* **ER2 Recoil Overhaul (Dynamic Curve)** (`#80`, `1.3.0`, `UniversalRecoilControl`, `F5` Menu)
* **Zoom Anywhere** (`#87`, `1.0.1`, `er2.zoomanywhere`)
* **Easy Red 2 Zoom-In (Arma Style)** (`#64`, `1.0.0`, `com.yourname.easyred2.alwayszoom`)
* **ER2 Realistic Free Look** (`#151`, `1.0.0`, `ER2freelook`)
* **ER2 FOV Unlock** (`#150`, `1.0.0`, `com.wenyi.er2.fovunlock`, `F7`/`F8`)
* **Natural Vision Definitive** (`#21`, `1.9.8`, `er2.naturalvision`)
* **Smart Automatic Reload** (`#119`, `0.2.1`, `com.kenbb.er2.smartautomaticreload`)
* **ER2 Combat Tweaks** (`#92`, `1.2.2`, `er2.combattweaks`)
* **Disable Infantry (except AT) from Shooting at Tanks** (`#137`, `1.1.0`, `easyred2.aitankignore`)
* **AI Auto-Eat and Heal (`AI Food`)** (`#84`, `1.4.0`, `er2.aifood`)
* **Health Regen** (`#136`, `0.1.0`, `eb.easyred2.healthregen`)
* **Running on Empty (Stamina Overhaul)** (`#139`, `1.0.3`, `com.dsh.er2.staminaoverhaul`)
* **More Physics** (`#88`, `0.1.49`, `er2.morephysics`) & **Unit Collision** (`#88`, `1.0.8`, `er2.morephysics.unitcollision`)
* **Throwable Wheel** (`#86`, `1.3.6`, `er2.throwablewheel`)
* **Veteran HVT** (`#94`, `1.2.3`, `er2.highvaluetarget`)
* **Ghost Army** (`#135`, `0.1.30`, `jaiden.er2.ghostarmy`)
* **ER2 Rock Traversal** (`ER2 Rock Traversal`)
* **Cochonnes Advanced Medic / Enhanced Actions / Enhanced TPS / Rebuild** (`#72`)
* **Animal Xavier Tactical Command (`AX Tactical Formations`)** (`#219`, `1.1.0`, `com.animalxavier.er2.formations`, player-squad formation postfixes on `GetPositionInsideFormation` / `SquadOrdersRoutine`, `23/23 NativeDetours`)
* **ER2 - Surrender Ambush** (`#199`, `1.0.0`, `com.er2mods.SurrenderAmbush`, proximity prisoner ambush via `PlayerController.Update`/`OnGUI`, `BattleManager.Awake`, and `Squad.SquadLeaderRoutine` skip for ambushers, `23/23 NativeDetours`; **Upstream `v1.0.0` note:** throws `MissingMethodException` on `Soldier.DropItemNow(Int32)` under current ER2 `Iwo Jima`/`publicbeta` until recompiled upstream; also singleplayer-oriented without Co-op sync, and its optional off-by-default debug surrender hotkey defaults to `F6`)
* **Mission Checkpoints** (`#215`, `0.1.0-beta.1`, `er2.mission.checkpoints`, single-player checkpoint save/retry hooks on mission phase/win/cleanup, `23/23 NativeDetours`)
* **Bayonet Charge** (`#221`, `0.2.2`, `er2.bayonet.charge`, solo player bayonet-charge sprint/stamina/steering hooks, `23/23 NativeDetours`; note: uses `Ctrl+F9`/`Ctrl+F10` for hit-sound preview/save)
* **ER2 Tactical Suite** (`#218`, `v1.0.1`, 5 bundled plugins, all `23/23 NativeDetours`): **ER2 Artillery Range** (`0.7.25`, `qhy.er2.artilleryrange`), **ER2 DWM Overlay** (`0.6.3`, `dwm.er2.overlay`), **ER2 Map Ruler** (`0.12.8`, `ER2MapRuler`), **ER2 MiniMap** (`0.3.2`, `qhy.er2.minimap`), and **ER2 Shell Chase Camera** (`0.7.4`, `qhy.er2.shellchase`)

### Vehicles, Armor & Aviation QoL
* **AT Rock Fix (`rockfix`)** (`#140`, `0.1.20`, `rockfix`)
* **Turret Traverse Speeds** (`#166`, `0.2.0`, `er2.turrettraversespeeds`, `F6`/`F8`)
* **Compass & Turret Traverse Indicator** (`#143`, `0.2.6`, `er2.compass_and_traverse_indicator`)
* **Better Crew Icons (`CrewDials`)** (`#145`, `0.2.3`, `er2.crewdials`)
* **HVAP Ammo** (`#126`, `0.3.5`, `com.kenbb.er2.hvapammo`)
* **Ammo & Weapon Names — US** (`#129`, `0.2.0`) & **German** (`#164`, `0.2.1`)
* **Coax MG Button** (`#121`, `0.3.3`, `com.kenbb.er2.coaxmgbutton`)
* **ER2 Coax MG Hotkey** (`#95`, `0.1.0`, `ER2_Coax_MG_Hotkey`)
* **Hull MG On-Off** (`#122`, `0.1.3`, `com.kenbb.er2.hullmg_onoff`)
* **ER2 Forward Air Support** (`#114`, `0.4.0-beta`, `com.404nosleepfound.er2.forwardairsupport`, `F6`–`F9`)
* **Soviet Tank Desant** (`#124`, `0.1.65.0`, `com.404nosleepfound.er2.soviettankdesant`, probe keys `F5`–`F10`)
* **FPV Kamikaze Drone** (`#77`, `0.2.0`, `er2.kamikazedrone`)

### HUD, Maps, Scoreboards & UI
* **Modern UI Overhaul** (`#171`, `1.0.2`, `com.er2.modernuioverhaul`)
* **ER2 Kill Feed** (`#75`, `1.17.9`, `com.lwb.er2.killfeed`, `F8`/`F9`/`F10`) & **Squad Order Minimap** (`com.you.er2.squadorderminimap`)
* **ER2 Kill Feed Lite** (`#110`, `1.0.0`, `com.hugojansen.er2.killfeed`)
* **Live Scoreboard** (`#115`, `0.6.8`, `com.kenbb.er2scoreboard`, `F9`)
* **Cochonnes Score Tracker** (`#72`, `cochonnes.er2.scoretracker`)
* **Better Squad List** (`#132`, `0.2.0`, `er2.better_squad_list`)
* **Map Navigation with Waypoints** (`#169`, `0.2.3`, `er2.bettermapnavigation`, `M`)
* **Simple Rangefinder** (`#60`, `1.5.2`, `er2.rangefinder`)
* **Infantry Weapons HUD (`iHUD`)** (`#177`, `0.2.0`, `er2.ihud`)
* **Squad Members Only (`ER2 World HUD`)** (`#69`, `1.0.0`, `com.ryan.easyred2.worldhud`)
* **Marker Opacity Adjust** (`#41`, `1.5.4`, `er2.markeropacityadjust`)
* **ER2 Hide Anything** (`#79`, `5.0.0`, `com.ryan.er2.nointeractionhints`)
* **Unit Inspector** (`#93`, `1.0.5`, `er2.unitinfooverlay`, `F10`)
* **WhoAmI** (`#142`, `0.2.1`, `er2.whoami`)
* **Faction Completion Indicators** (`#108`, `1.1.0`, `com.hugojansen.er2.sidecompletion`)
* **Faction Flags** (`#149`, `1.0.2`, `br.er2.factionflags`)
* **Remove End-Of-Match Screen Blur** (`#61`, `2.0.0`, `lovlxshed.er2.removeendscreenblur`)

### Weather, Lighting, Rendering & Audio
* **Easy Red 2 HDRI Lighting** (`#159`, `0.17.0`, `com.easyred2.hdri`, `F6`–`F10`)
* **Dynamic Weather Compat Pack**: `HDRI Dynamic Weather Sync` & `Snow & Rain Wind Sync` (`#175`, `1.1.0`)
* **Cochonnes Dynamic Weather** (`#72`, `cochonnes.er2.dynamicweather`)
* **Battlefield Sky Control** (`#83`, `1.7.2`, `er2.weathercontrol`)
* **ER2 Realistic Snowfall** (`#172`, `0.2.0`) & **ER2 Realistic Rainfall** (`#173`, `0.1.0`)
* **ER2 Temporal AA** (`#174`, `1.0.1`, `ER2_TemporalAA`)
* **ER2 FSR 3** (`#170`, `0.1.1`, `rungrit.er2.fsr3` — debug `F5`–`F10` disabled by default)
* **Asset Streaming Overhaul** (`#58`, `2.9.8` / `2.10.2`, `er2.streaming.overhaul`)
* **Rendering Tweaks** (`#82`, `1.0`, `er2.renderingtweaks`) & **Disable FPS Shadow** (`#144`, `2.6.1`, `er2.disablefpsshadow`)
* **UngodlyGFX** (`com.stixsworldhd.easyred2.ungodlygfx`, `F8`)
* **Sgoti68's Sound Mod (`SSM v2.0.0`)** (`#65`, uses `easyred2.customaudio`) & **SSM v2 Async Optimizer** (`local.ssm.asyncoptimizer`)
* **Post Scriptum Sound Mod** (`#120`, uses `easyred2.customaudio` `1.3.1`, `Audio Workbench` `0.1.16`, `Custom Kill Sound Framework` `1.0.0`)
* **ER2 Audio Workbench** (`liam.easyred2.audio.workbench`, `F11`/`F12`) & **Custom Kill Sound Framework** (`#154`)
* **Killstreak Announcer** (`com.stixsworldhd.easyred2.killstreakannouncer`)
* **Stalingrad Loudspeakers** (`#190`, `1.0.0`, `ER2_stalingradloudspeakers`)
* **Faction & Voice Changer** (`#44`, `1.0`, `er2.voiceChanger`, `F8`)
* **Additive Voice Mixer** (`#188`, `1.3.0`, `com.er2mods.AdditiveVoices`)

### ER-V 2.5.36 Companion Suite (28 Clean Companions, Workshop `3841336941`)
Verified live alongside `local.er2.battlehud` (`347` deferred hooks active, `0` `[UnknownThirdParty]`) on both `BepInEx 6.0.0-be.755` (with `DOTNET_TieredCompilation=0`, matching ER-V's `ERV.CoreCLRBridge.dll`) and `be.791` (`be.791+` recommended so `Il2CppInterop 1.5.3.0` keeps all `ref Spottable` and `Nullable<T>` hooks active without tiered-JIT issues):
* `erv.bf1.death` (*BF1 Death* `1.5.3`), `erv.campaign.gallery` (`1.2.0`), `erv.company.gun-audio` (`1.8.0`), `erv.public.armory` (`2.5.35`), `erv.shanghai.briefing` (`1.12.0`), `erv.iwo.operations` (`1.10.3`), `erv.company.tiers` (`1.0.2`), `erv.field.motion` (`0.6.0`), `erv.front.hud` (`2.5.19`), `erv.landing` (`2.5.20`), `erv.laststand` (`1.0.0`), `erv.local.quickheal` (`1.0.0`), `erv.local.riflecup` (`0.1.8`), `erv.map.colorgrading` (`1.2.0`), `erv.map.underground` (`1.0.0`), `erv.menu.continuity` (`1.0.3`), `erv.typography` (`1.0.2`), `erv.operations.invite` (`1.0.1`), `erv.private-room-search` (`2.0.77`), `erv.private.warehouse-collapse` (`1.0.2`), `erv.sandbox.entry` (`2.5.16`), `erv.tank.sight.wheel` (`1.0.0`), `erv.training.ui` (`1.1.0`), `erv.transport.return` (`1.0.0`), `erv.underground.localmedia` (`1.0.0`), `erv.underground.workshop.media` (`1.0.0`), `erv.vehicle.damage.fx` (`1.1.0`), `local.erv.decaldrop` (`1.0.0`).

### Sandbox, Loaders, Campaigns & QoL
* **ER2 Mod Manager** (`#85` `com.er2.modmanager` / `#167` `er2.modmanager`)
* **ER2 Spawner** (`#63`, `2.3.0`, `ER2_Spawner`, `F6`)
* **ER2 Cheat Menu** (`#103`, `1.4.0`, `ER2_CheatMenu`)
* **Universal Generation** (`#101`, `2.5.54`, `er2.universalgeneration`)
* **Reinforcement Easy Red 2** (`#161`, `2.0.4`, `alkern.reinforcement`, `F10` / `Insert`)
* **Custom Loadout** (`#168`, `0.2.0`, `er2.customloadout`)
* **Clothes Anywhere** (`#78`, `0.1.0`, `com.juan.er2clothesanywhere`, `F6`)
* **Max Units & Invader Tickets** (`#68`, `1.1.0`, `com.ryan.easyred2.maxunitsandtickets`)
* **Leave & Redeploy** (`#111`, `2.1.0`, `er2.leave-redeploy`)
* **Inventory Pause** (`#96`, `1.0.5`, `er2.inventorypause`)
* **Post-Battle Free Roam** (`#70`, `1.3.1`, `local.easyred2.postbattlefreeroam`)
* **Push The Frontline Tweaks** (`#73`, `1.1`, `er2.pushthefrontlinetweaks`)
* **Cannon Time Camera** (`#152`, `0.1.5`, `er2.cannontime`)
* **Foot IK** (`#125`, `0.2.8`, `er2.footik`) & **Foot Planting** (`#125`, `1.0.0`, `er2.footplant`)
* **HeadTrackER2** (`#106`, `1.0.2`, `se.headtracker.er2`)
* **Speed Boost** (`#76`, `1.0.0`, `er2.speedboost`)
* **Unlock All Dog Tags** (`#97`, `1.0.0.0`, `com.zai.unlockalldogtags`)
* **Custom Campaign Order** (`#184`, `5.4.0`, `com.er2mods.missionorder`)
* **Local Workshop Loader** (`#185`, `1.0.0`, `com.er2mods.LocalWorkshop`)
* **Better Rich Presence** (`#176`, `3.3.0`, `com.custom.easyred2rpc`)

### Easy Red 2 Field Kit & Redux Modpack (`#187`)
* **ER2 Historical IR** (`0.5.0`, `er2.historicalir`, `F7`/`F8` ZG 1229 IR probe keys in `RuntimeTick` auto-shift BH `F8` to `Ctrl+F8` and flag `F7`, `23/23 NativeDetours`)
* **FieldKit QoL (`ER2_PersonalModpack_QoL`)** (`0.1.20`, `er2.personalmodpack.qol`, Smart NativeDetours auto-chains `TurretAI.CanSee` via HarmonyX while keeping `22/23` Win64 `NativeDetours`, 0 BH yields needed across Infantry/Rockfix/Vehicle MG)
* **ER2 Redux CombatFeed** (`0.2.2`, `er2.reduxcombatfeed`, 13 read-only HarmonyX observers, `23/23 NativeDetours`)
* **ER2 Redux Minimap** (`0.6.10`, `er2.reduxminimap`, by *AF is short on Water*, [Easy-Red-2-Redux](https://github.com/AFisoW/Easy-Red-2-Redux), standalone `ER2_ReduxMinimap_Canvas` overlay with optional Battle Hardened HQ tactical overlay & `v1.3.16` two-leg flank waypoint mirroring, `23/23 NativeDetours`)
* **Redux Mod Configurator** (`0.6.10`, `er2.reduxconfigurator`, *GobbyLab – Universal Mod Configuration & Control Center* by *AF is short on Water*, [Easy-Red-2-Redux](https://github.com/AFisoW/Easy-Red-2-Redux), default `F11`, live `.cfg`-aware hotkey lookup in `er2.reduxconfigurator.cfg`, `23/23 NativeDetours`)

---

## 5. Non-Plugin & Unavailable Archives (Checked)

* **`#17` No-HUD-No-Effects (`ER2No-HUD-No-EffectsFix-v.0.5`)**: Native ReShade add-on (`dxgi.dll` + `ShaderToggler.addon64`), not a BepInEx plugin — compatible independently of BepInEx chainloading.
* **`#214` AnimalXavier's Cinematic War LUT Pack (`[WIP]`)**: 19 pure `.png` Color Correction LUT presets for `%USERPROFILE%\AppData\LocalLow\CorvoStudio\Easy Red 2\lut`, not a BepInEx plugin — 100% compatible with zero hooks or `ModCompat` rules needed.
* **`#220` Grey Tides — Sound Overhaul Mod (`BETA 1.0`)**: 463 MB standalone total-overhaul profile launched via its own **ECHO Launcher** & isolated mod folder (bundling its own ECHO Dynamics 3D sound engine, suppression, gore, and AI overhaul) rather than a drop-in `BepInEx\plugins\` companion.
* **`#116` ER V UI (`file_id=493`, `v1.5`)**: Currently locked on Nexus Mods behind virus scanning (`"not yet available for download"`). The core ER-V plugin (`local.er2.battlehud`) is already wired under Heavy Overhauls above.
* **Older 2025 / Early-2026 Pre-2.1 Plugins**: Mods outside active 2.1.x maintenance trigger Battle Hardened's `UnknownThirdParty` safety rule automatically (yielding `NativeDetours` while keeping Harmony hooks alive).
