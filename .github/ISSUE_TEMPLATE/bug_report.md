---
name: Bug Report
about: Report a bug, Co-op sync issue, or hitch in Easy Red 2 - Battle Hardened
title: "[Bug]: "
labels: bug
---

## Environment
- **Battle Hardened Version:** *(e.g. `v1.1.10`)*
- **Easy Red 2 Steam Build / Branch:** *(e.g. Build `921` Public, or experimental `publicbeta` / Iwo Jima)*
- **BepInEx Version:** *(e.g. `6.0.0-be.791+`, Quartermaster default, or older bundle like `be.755`)*
- **OS / Runtime:** *(e.g. Windows 11 / Linux Steam Deck Proton Experimental / macOS)*
- **Mode:** *(Singleplayer / Co-op Host / Co-op Client — note whether teammates are modded or vanilla)*
- **Other Installed BepInEx / Workshop Mods:** *(e.g. ER-V 2.0 / ER2 Battle HUD, BloodWorks v2.0.0, Artillery Cooldown, AI Rescue System, ACM, Realism Overhaul, Workshop map)*

## What Happened
<!-- Clear description of what occurred vs. what you expected -->

## Steps to Reproduce
1. Map / Mission / Game Mode:
2. Squad / Vehicle / Situation:
3. Does toggling the mod OFF via **`F8`** immediately return behavior to vanilla? *(Yes / No / Not tested)*

## Logs & Diagnostics (Please Attach!)
All debug logging and flight recorders ship **OFF by default** for zero runtime overhead. Please attach the logs from the session so we can diagnose the exact root cause:
- **`Easy Red 2\BepInEx\LogOutput.log`** *(most important — drag & drop directly onto this GitHub issue; captures the startup banner, Harmony/`NativeDetour` patch status, and any runtime errors)*
- **`%USERPROFILE%\AppData\LocalLow\Corvostudio\Easy Red 2\Player.log`** *(Unity engine & crash log — especially helpful for freezes or CTDs)*
- **Optional Reproduction Diagnostics (All OFF by default):** If a frame hitch, stutter, or AI decision bug is reproducible, temporarily enable **`Hitch Flight Recorder`**, **`Per-Bot Action Trace`** (`Easy Red 2\BepInEx\BotActionTrace.jsonl`), and/or **`Emergent Signal Debug Telemetry`** under **`F6 -> 5. Optimizations & QoL -> Performance & Diagnostics (Default OFF)`**, reproduce briefly, attach the resulting `LogOutput.log` and `BotActionTrace.jsonl`, and toggle them back OFF when finished.
