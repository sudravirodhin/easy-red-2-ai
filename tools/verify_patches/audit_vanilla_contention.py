#!/usr/bin/env python3
"""
Static Vanilla Field-Contention Audit & Third-Party Shared-Field Checker.

Scans Battle Hardened C# sources for HarmonyPatch targets and writes to vanilla
ER2 AI fields, then scans Stable and Beta annotated disassembly caches for:
  1. Unpatched vanilla direct field writes (excluding .ctor/.cctor/Awake/Start).
  2. Unpatched vanilla 1-hop callers of key state-mutating vanilla methods.

Also supports --compat-dll <dll_or_zip> to inspect third-party mods via
Mono.Cecil.dll and report shared vanilla AI field writes.
"""

import argparse
import json
import os
import re
import subprocess
import sys
from collections import defaultdict
from pathlib import Path

CORE_VANILLA_TYPES = {
    "Soldier",
    "SoldierAI",
    "Squad",
    "AIVehicle",
    "VAI_Vehicle",
    "VAI_Movable",
    "VAI_MovableArtillery",
    "VAI_Static",
    "Vehicle",
    "MovableVehicle",
    "VehicleWithWheels",
    "VehicleTank",
    "VehiclePlane",
    "AIPlane",
    "Turret",
    "TurretAI",
    "TurretGun",
    "TurretWeapon",
    "GenericGun",
    "Creature",
    "CombatCover",
    "CoverPoint",
    "MissionTask",
    "MissionObjective",
    "BattleManager",
    "SpawnManager",
    "SyncSoldier",
    "SyncVehicle",
    "PlayerController",
    "VehicleRepairTask",
    "ItemGrenade",
}

IGNORED_RECEIVERS = {
    "this",
    "base",
    "vh",
    "bvh",
    "sh",
    "h",
    "ldrH",
    "sHandles",
    "board",
    "b",
    "ctx",
    "state",
    "cfg",
    "vt",
    "bt",
    "r",
    "Math",
    "Mathf",
    "Vector3",
    "Vector2",
    "Quaternion",
    "Color",
    "Time",
    "AiCore",
    "VisionConfig",
    "ModCompat",
    "Plugin",
    "EmergentEngine",
    "VehicleMotionArbiter",
    "ConquestEconomy",
    "HitchProfiler",
    "BehaviorTelemetry",
    "BotActionTrace",
}

KEY_MUTATOR_METHODS = {
    "Squad.HoldArea",
    "Squad.AttackFromSide",
    "Squad.AttackFromWaypoint",
    "Squad.FollowLeader",
    "Squad.Charge",
    "Squad.Leader_OrderAttackCurrentTask",
    "Squad.SetHoldFireOrder",
    "Squad.OrderLeaveAllVehiclesAndCovers",
    "Squad.OrderLeaveVehicle",
    "Squad.CalculateSquadTask",
    "AIVehicle.StopAndClearPath",
    "AIVehicle.UpdatePath",
    "AIVehicle.ForceRetroFor",
    "AIVehicle.RetreatCrew",
    "SoldierAI.Stop",
    "SoldierAI.UpdatePath",
    "SoldierAI.MoveDirectlyToward",
    "SoldierAI.set_MoveDestination",
    "Soldier.SetPose",
    "Soldier.set_targetDestination",
}

# Logical field associations for mutators whose side effects contend with BH-mutated
# fields even when the mutator clears an internal companion field (e.g. AIVehicle.path).
LOGICAL_MUTATOR_FIELDS = {
    "AIVehicle.StopAndClearPath": {"AIVehicle.setVehicleDestination"},
    "Squad.SetHoldFireOrder": {"Squad.order"},
}

# Cosmetic / non-AI fields whose low IL2CPP offset (+0x20) triggers false fld= annotations
# on unrelated register dereferences in disasm.
IGNORED_VANILLA_FIELDS = {
    "Creature.name_surname",
}

SKIP_VANILLA_METHOD_SUFFIXES = (
    "..ctor",
    "..cctor",
    ".Awake",
    ".Start",
)

WRITE_OPCODES = {
    "mov",
    "movss",
    "movsd",
    "movups",
    "movaps",
    "movq",
    "movd",
    "or",
    "and",
    "xor",
}

VALID_ALLOWLIST_CATEGORIES = {
    "benign_vanilla",
    "handled_by_caller",
    "handled_by_same_frame_movable_routine",
    "benign_lua_or_player",
}


def find_repo_root() -> Path:
    here = Path(__file__).resolve()
    for p in (here.parent, here.parent.parent, here.parent.parent.parent):
        if (p / "src" / "EasyRed2AI").is_dir():
            return p
    return Path.cwd()


def resolve_cache_dirs(repo_root: Path, explicit_cache_dir: str | None) -> list[tuple[str, Path]]:
    if explicit_cache_dir:
        p = Path(explicit_cache_dir)
        if not p.is_absolute():
            p = repo_root / p
        if not (p / "disasm").is_dir():
            raise FileNotFoundError(f"Cache dir has no disasm/ folder: {p}")
        return [(p.name, p)]

    caches: list[tuple[str, Path]] = []
    for label, rel in (("stable", "tools/er2_cache_stable"), ("beta", "tools/er2_cache_beta")):
        p = repo_root / rel
        if (p / "disasm").is_dir():
            caches.append((label, p))
    if not caches:
        fallback = repo_root / "tools" / "er2_cache"
        if (fallback / "disasm").is_dir():
            caches.append(("default", fallback))
    if not caches:
        raise FileNotFoundError("No er2_cache*/disasm directory found under tools/")
    return caches


def parse_types_index(types_index_path: Path):
    """
    Returns:
      base_map: dict[type_name, base_type_name]
      fields_by_type: dict[type_name, dict[field_name, field_type_short]]
      props_by_type: dict[type_name, dict[prop_name, prop_type_short]]
      setters_by_type: dict[type_name, set[prop_name]]
    """
    base_map: dict[str, str] = {}
    fields_by_type: dict[str, dict[str, str]] = defaultdict(dict)
    props_by_type: dict[str, dict[str, str]] = defaultdict(dict)
    setters_by_type: dict[str, set[str]] = defaultdict(set)

    if not types_index_path.is_file():
        return base_map, fields_by_type, props_by_type, setters_by_type

    header_re = re.compile(r"^## `([^`]+)` \(.*?Base: `([^`]+)`")
    field_re = re.compile(r"^- `\[F \+0x[0-9A-Fa-f]+\]` `([^`]+)` `([^`]+)`(?:\s+\((?:Interop|Prop): `([^`]+)`\))?")
    prop_re = re.compile(r"^- `\[P\]` `([^`]+)` `([^`]+)`")
    method_re = re.compile(r"^- `\[M [^\]]+\]` `[^`]*?\b(set_[A-Za-z0-9_]+)\(")

    cur_type: str | None = None
    keep = False

    with types_index_path.open("r", encoding="utf-8", errors="replace") as f:
        for line in f:
            if line.startswith("## `"):
                m = header_re.match(line)
                if m:
                    tname = m.group(1)
                    bname = m.group(2).split(".")[-1]
                    if tname in CORE_VANILLA_TYPES:
                        cur_type = tname
                        keep = True
                        base_map[tname] = bname
                    else:
                        cur_type = None
                        keep = False
                else:
                    cur_type = None
                    keep = False
                continue

            if not keep or cur_type is None:
                continue

            fm = field_re.match(line)
            if fm:
                ftype = fm.group(1).split(".")[-1].replace("[]", "")
                fname = fm.group(2)
                interop_name = fm.group(3)
                fields_by_type[cur_type][fname] = ftype
                if interop_name:
                    fields_by_type[cur_type][interop_name] = ftype
                continue

            pm = prop_re.match(line)
            if pm:
                ptype = pm.group(1).split(".")[-1].replace("[]", "")
                pname = pm.group(2)
                props_by_type[cur_type][pname] = ptype
                continue

            mm = method_re.match(line)
            if mm:
                setters_by_type[cur_type].add(mm.group(1)[4:])

    return base_map, fields_by_type, props_by_type, setters_by_type


def resolve_member_on_type(type_name: str, member: str, base_map, fields_by_type, props_by_type, setters_by_type):
    """
    Walks type_name -> base classes in CORE_VANILLA_TYPES to find the declaring
    type and whether member is a field or setter property.
    Returns (declaring_type, member_kind, member_name, value_type) or None.
    """
    cur = type_name
    visited = set()
    while cur and cur in CORE_VANILLA_TYPES and cur not in visited:
        visited.add(cur)
        if member in fields_by_type.get(cur, {}):
            return (cur, "field", member, fields_by_type[cur][member])
        if member in setters_by_type.get(cur, set()):
            return (cur, "prop", member, props_by_type.get(cur, {}).get(member, ""))
        if member in props_by_type.get(cur, {}):
            return (cur, "prop_ro", member, props_by_type[cur][member])
        cur = base_map.get(cur)
    return None


def strip_comments_preserve_lines(src: str) -> str:
    """Replaces // and /* */ comments with spaces while keeping newlines."""
    out = []
    i = 0
    n = len(src)
    in_str = False
    in_char = False
    verbatim = False
    while i < n:
        c = src[i]
        nxt = src[i + 1] if i + 1 < n else ""
        if in_str:
            out.append(c)
            if verbatim:
                if c == '"' and nxt == '"':
                    out.append(nxt)
                    i += 2
                    continue
                if c == '"':
                    in_str = False
                    verbatim = False
            else:
                if c == "\\" and i + 1 < n:
                    out.append(nxt)
                    i += 2
                    continue
                if c == '"':
                    in_str = False
            i += 1
            continue
        if in_char:
            out.append(c)
            if c == "\\" and i + 1 < n:
                out.append(nxt)
                i += 2
                continue
            if c == "'":
                in_char = False
            i += 1
            continue

        if c == "/" and nxt == "/":
            while i < n and src[i] != "\n":
                out.append(" ")
                i += 1
            continue
        if c == "/" and nxt == "*":
            out.append("  ")
            i += 2
            while i < n:
                if src[i] == "*" and i + 1 < n and src[i + 1] == "/":
                    out.append("  ")
                    i += 2
                    break
                out.append("\n" if src[i] == "\n" else " ")
                i += 1
            continue
        if c == "@" and nxt == '"':
            in_str = True
            verbatim = True
            out.append(c)
            out.append(nxt)
            i += 2
            continue
        if c == '"':
            in_str = True
            verbatim = False
            out.append(c)
            i += 1
            continue
        if c == "'":
            in_char = True
            out.append(c)
            i += 1
            continue
        out.append(c)
        i += 1
    return "".join(out)


def mask_strings(src: str) -> str:
    """Masks string/char literal contents with spaces so regexes don't match inside strings."""
    out = []
    i = 0
    n = len(src)
    in_str = False
    in_char = False
    verbatim = False
    while i < n:
        c = src[i]
        nxt = src[i + 1] if i + 1 < n else ""
        if in_str:
            if verbatim:
                if c == '"' and nxt == '"':
                    out.append("  ")
                    i += 2
                    continue
                if c == '"':
                    out.append('"')
                    in_str = False
                    verbatim = False
                else:
                    out.append("\n" if c == "\n" else " ")
            else:
                if c == "\\" and i + 1 < n:
                    out.append("  ")
                    i += 2
                    continue
                if c == '"':
                    out.append('"')
                    in_str = False
                else:
                    out.append("\n" if c == "\n" else " ")
            i += 1
            continue
        if in_char:
            if c == "\\" and i + 1 < n:
                out.append("  ")
                i += 2
                continue
            if c == "'":
                out.append("'")
                in_char = False
            else:
                out.append(" ")
            i += 1
            continue
        if c == "@" and nxt == '"':
            in_str = True
            verbatim = True
            out.append(' "')
            i += 2
            continue
        if c == '"':
            in_str = True
            verbatim = False
            out.append('"')
            i += 1
            continue
        if c == "'":
            in_char = True
            out.append("'")
            i += 1
            continue
        out.append(c)
        i += 1
    return "".join(out)


def extract_harmony_patches(cs_files: list[Path]) -> set[str]:
    """Extracts all patched vanilla Type.Method targets from [HarmonyPatch(...)] attributes."""
    patched: set[str] = set()
    attr_re = re.compile(r"\[HarmonyPatch\(([^]]+)\)\]")
    typeof_re = re.compile(r"typeof\(\s*(?:[A-Za-z0-9_]+\.)*([A-Za-z0-9_]+)\s*\)")
    nameof_re = re.compile(r"nameof\(\s*(?:[A-Za-z0-9_]+\.)*([A-Za-z0-9_]+)\s*\)")
    str_re = re.compile(r'"([A-Za-z0-9_<>`]+)"')
    mtype_re = re.compile(r"MethodType\.([A-Za-z0-9_]+)")

    for path in cs_files:
        raw = path.read_text(encoding="utf-8", errors="replace")
        clean = strip_comments_preserve_lines(raw)
        lines = clean.splitlines()

        # Group consecutive [HarmonyPatch(...)] attributes before a class/method declaration
        pending_type: str | None = None
        pending_methods: list[tuple[str, str | None]] = []

        for line in lines:
            stripped = line.strip()
            attrs = list(attr_re.finditer(stripped))
            if attrs:
                for am in attrs:
                    body = am.group(1)
                    tm = typeof_re.search(body)
                    if tm:
                        pending_type = tm.group(1)
                    mt = mtype_re.search(body)
                    method_type = mt.group(1) if mt else None

                    nm = nameof_re.search(body)
                    sm = str_re.search(body)
                    mname = nm.group(1) if nm else (sm.group(1) if sm else None)
                    if mname:
                        pending_methods.append((mname, method_type))
                    elif method_type == "Constructor":
                        pending_methods.append((".ctor", None))
                continue

            if stripped.startswith("[") or not stripped:
                continue

            # Declaration reached — flush pending patch attributes
            if pending_type and pending_methods:
                for mname, mtype in pending_methods:
                    if mtype == "Setter":
                        patched.add(f"{pending_type}.set_{mname}")
                    elif mtype == "Getter":
                        patched.add(f"{pending_type}.get_{mname}")
                    else:
                        patched.add(f"{pending_type}.{mname}")
            pending_type = None
            pending_methods = []

    return patched


def extract_bh_vanilla_writes(cs_files: list[Path], base_map, fields_by_type, props_by_type, setters_by_type):
    """
    Scans BH C# files for assignments to vanilla AI fields/properties on core game types.
    Uses local/parameter/field type inference + receiver chain resolution to eliminate false positives.

    Returns:
      bh_writes: dict[canonical_target, list[str]]  (e.g. "Squad.moveOrderPosition" -> ["GroundVehicleTactics.cs:2912", ...])
    """
    bh_writes: dict[str, list[str]] = defaultdict(list)

    core_types_alt = "|".join(sorted(CORE_VANILLA_TYPES, key=len, reverse=True))
    # Explicit typed declarations: `SoldierAI ai`, `ref Soldier s`, `out Squad sq`, `(Vehicle veh)`
    typed_var_re = re.compile(
        rf"\b({core_types_alt})\s+([A-Za-z_][A-Za-z0-9_]*)\b"
    )
    # `var x = expr as CoreType` or `var x = ...TryCast<CoreType>()` or `var x = ...GetComponent<CoreType>()`
    var_cast_re = re.compile(
        rf"\bvar\s+([A-Za-z_][A-Za-z0-9_]*)\s*=\s*.*?(?:\bas\s+({core_types_alt})\b|TryCast<\s*({core_types_alt})\s*>|GetComponent<\s*({core_types_alt})\s*>)"
    )
    # `var x = knownVar.member`
    var_prop_re = re.compile(
        r"\bvar\s+([A-Za-z_][A-Za-z0-9_]*)\s*=\s*([A-Za-z_][A-Za-z0-9_]*)\.([A-Za-z_][A-Za-z0-9_]*)\b"
    )
    # Assignment pattern: chain.member = / += / -= (not ==, !=, <=, >=, =>)
    assign_re = re.compile(
        r"(?<![=!<>])((?:[A-Za-z_][A-Za-z0-9_]*\.)+)([A-Za-z_][A-Za-z0-9_]*)\s*(?:\+|-)?=(?![=>])"
    )

    for path in cs_files:
        raw = path.read_text(encoding="utf-8", errors="replace")
        clean = mask_strings(strip_comments_preserve_lines(raw))
        lines = clean.splitlines()
        rel_name = path.name

        # Build file-wide variable -> CoreType map (with per-method scoping via simple brace-resetting
        # for common names like `ai`, `s`, `v`, `sq`, `veh`, while keeping class-level fields).
        # Even simpler and very accurate: track most recent typed declaration per variable name as we scan top-to-bottom,
        # resetting local names on method signature lines, plus file-level fallback.
        file_var_types: dict[str, set[str]] = defaultdict(set)
        for line in lines:
            for tm in typed_var_re.finditer(line):
                tname, vname = tm.group(1), tm.group(2)
                if vname not in IGNORED_RECEIVERS:
                    file_var_types[vname].add(tname)
            for cm in var_cast_re.finditer(line):
                vname = cm.group(1)
                tname = cm.group(2) or cm.group(3) or cm.group(4)
                if vname not in IGNORED_RECEIVERS and tname:
                    file_var_types[vname].add(tname)

        cur_var_type: dict[str, str] = {}

        for lineno, line in enumerate(lines, 1):
            # Update current typed variable bindings
            for tm in typed_var_re.finditer(line):
                tname, vname = tm.group(1), tm.group(2)
                if vname not in IGNORED_RECEIVERS:
                    cur_var_type[vname] = tname
            for cm in var_cast_re.finditer(line):
                vname = cm.group(1)
                tname = cm.group(2) or cm.group(3) or cm.group(4)
                if vname not in IGNORED_RECEIVERS and tname:
                    cur_var_type[vname] = tname
            for pm in var_prop_re.finditer(line):
                vname, base_v, prop_m = pm.group(1), pm.group(2), pm.group(3)
                bt = cur_var_type.get(base_v)
                if bt and vname not in IGNORED_RECEIVERS:
                    res = resolve_member_on_type(bt, prop_m, base_map, fields_by_type, props_by_type, setters_by_type)
                    if res and res[3] in CORE_VANILLA_TYPES:
                        cur_var_type[vname] = res[3]

            # Check assignments on this line
            for am in assign_re.finditer(line):
                chain_str = am.group(1).rstrip(".")
                member = am.group(2)
                parts = chain_str.split(".")
                root = parts[0]

                if root in IGNORED_RECEIVERS:
                    continue

                # Determine root type
                if root in CORE_VANILLA_TYPES:
                    cur_type = root
                elif root in cur_var_type:
                    cur_type = cur_var_type[root]
                elif root in file_var_types and len(file_var_types[root]) == 1:
                    cur_type = next(iter(file_var_types[root]))
                else:
                    continue

                # Walk intermediate chain parts (e.g. `aiVeh.squadInside`)
                ok = True
                for seg in parts[1:]:
                    res = resolve_member_on_type(cur_type, seg, base_map, fields_by_type, props_by_type, setters_by_type)
                    if res and res[3] in CORE_VANILLA_TYPES:
                        cur_type = res[3]
                    else:
                        ok = False
                        break
                if not ok:
                    continue

                # Resolve final assigned member on cur_type
                res = resolve_member_on_type(cur_type, member, base_map, fields_by_type, props_by_type, setters_by_type)
                if not res:
                    continue
                decl_type, kind, mname, _ = res
                if kind == "field":
                    key = f"{decl_type}.{mname}"
                    if key not in IGNORED_VANILLA_FIELDS:
                        bh_writes[key].append(f"{rel_name}:{lineno}")
                elif kind == "prop":
                    key = f"{decl_type}.set_{mname}"
                    if key not in IGNORED_VANILLA_FIELDS:
                        bh_writes[key].append(f"{rel_name}:{lineno}")

    return bh_writes


def scan_disasm_files(asm_paths: list[Path], fast_filter_re: re.Pattern | None = None):
    """
    Scans given .asm files for:
      - direct_writers: dict[field_key, set[method_key]]
      - mutator_callers: dict[mutator_key, set[caller_method_key]]
      - method_direct_writes: dict[method_key, set[field_key]]
      - method_direct_calls: dict[method_key, set[callee_key]]
    """
    direct_writers: dict[str, set[str]] = defaultdict(set)
    mutator_callers: dict[str, set[str]] = defaultdict(set)
    method_direct_writes: dict[str, set[str]] = defaultdict(set)
    method_direct_calls: dict[str, set[str]] = defaultdict(set)

    header_re = re.compile(r"^=== ([^ ]+) @ 0x[0-9A-Fa-f]+")
    # Instruction line: `  0x1803A318F: movss dword ptr [rdi+3Ch],xmm0  ; fld=+0x3C(AIVehicle.stopPhase)`
    fld_re = re.compile(
        r"^\s+0x[0-9A-Fa-f]+:\s+([a-z0-9]+)\s+([^;]+?)\s*;\s*fld=\+0x[0-9A-Fa-f]+\(([^)]+)\)"
    )
    call_re = re.compile(
        r"^\s+0x[0-9A-Fa-f]+:\s+(?:call|jmp)\s+[^;]+;\s*->\s*([^\s(]+)"
    )

    for asm_path in asm_paths:
        text = asm_path.read_text(encoding="utf-8", errors="replace")
        if fast_filter_re is not None and not fast_filter_re.search(text):
            continue
        cur_method: str | None = None
        skip_method = False
        for line in text.splitlines():
            if line.startswith("=== "):
                hm = header_re.match(line)
                if hm:
                    cur_method = hm.group(1)
                    skip_method = cur_method.endswith(SKIP_VANILLA_METHOD_SUFFIXES)
                else:
                    cur_method = None
                    skip_method = True
                continue

            if not cur_method:
                continue

            if "; fld=" in line:
                fm = fld_re.match(line)
                if fm:
                    opcode = fm.group(1)
                    operands = fm.group(2)
                    fld_key = fm.group(3)
                    if opcode in WRITE_OPCODES:
                        dest = operands.split(",", 1)[0]
                        if "[" in dest:
                            method_direct_writes[cur_method].add(fld_key)
                            if not skip_method:
                                direct_writers[fld_key].add(cur_method)
            elif "; -> " in line:
                cm = call_re.match(line)
                if cm:
                    callee = cm.group(1)
                    method_direct_calls[cur_method].add(callee)
                    if not skip_method and callee in KEY_MUTATOR_METHODS:
                        mutator_callers[callee].add(cur_method)

    return direct_writers, mutator_callers, method_direct_writes, method_direct_calls


def scan_disasm_cache(cache_dir: Path, bh_writes: dict[str, list[str]]):
    """
    Two-pass fast scan:
      Pass 1: scan only the core type .asm files to resolve mutator_fields & setter backing fields.
      Pass 2: scan all disasm/*.asm files using a compiled C-level substring regex filter.
    """
    disasm_dir = cache_dir / "disasm"
    seed_types = {m.split(".", 1)[0] for m in KEY_MUTATOR_METHODS} | {
        k.split(".", 1)[0] for k in bh_writes if ".set_" in k
    }
    seed_paths = [disasm_dir / f"{t}.asm" for t in sorted(seed_types) if (disasm_dir / f"{t}.asm").is_file()]
    _, _, seed_writes, seed_calls = scan_disasm_files(seed_paths, fast_filter_re=None)
    # Also scan 1-hop core callees of mutators if they live in another core type
    extra_types = {
        sub.split(".", 1)[0]
        for mut in KEY_MUTATOR_METHODS
        for sub in seed_calls.get(mut, set())
        if sub.split(".", 1)[0] in CORE_VANILLA_TYPES and sub.split(".", 1)[0] not in seed_types
    }
    if extra_types:
        extra_paths = [disasm_dir / f"{t}.asm" for t in sorted(extra_types) if (disasm_dir / f"{t}.asm").is_file()]
        _, _, ex_writes, ex_calls = scan_disasm_files(extra_paths, fast_filter_re=None)
        for k, v in ex_writes.items():
            seed_writes[k].update(v)
        for k, v in ex_calls.items():
            seed_calls[k].update(v)

    mutator_fields = map_mutators_to_fields(seed_writes, seed_calls)
    expanded_bh = expand_bh_setter_writes(bh_writes, seed_writes)

    bh_field_set = set(expanded_bh.keys())
    relevant_mutators = {m for m, mflds in mutator_fields.items() if mflds & bh_field_set}
    filter_tokens = sorted(
        {f"({fld})" for fld in bh_field_set if ".set_" not in fld}
        | {f"-> {m}" for m in relevant_mutators}
    )
    fast_re = re.compile("|".join(re.escape(tok) for tok in filter_tokens)) if filter_tokens else None

    all_asm = sorted(disasm_dir.glob("*.asm"))
    direct_writers, mutator_callers, _, _ = scan_disasm_files(all_asm, fast_filter_re=fast_re)
    return direct_writers, mutator_callers, mutator_fields, expanded_bh


def map_mutators_to_fields(method_direct_writes, method_direct_calls) -> dict[str, set[str]]:
    """
    Determines which vanilla fields each KEY_MUTATOR_METHODS entry mutates
    (direct writes inside the mutator + 1-hop writes into helper methods on the same/core types).
    """
    mutator_fields: dict[str, set[str]] = {}
    for mut in KEY_MUTATOR_METHODS:
        flds = set(method_direct_writes.get(mut, set())) - IGNORED_VANILLA_FIELDS
        flds.update(LOGICAL_MUTATOR_FIELDS.get(mut, set()))
        # Also include setter target itself as a virtual key so BH writes to `set_MoveDestination` match!
        if ".set_" in mut:
            flds.add(mut)
        for sub in method_direct_calls.get(mut, set()):
            if sub.split(".")[0] in CORE_VANILLA_TYPES:
                flds.update(method_direct_writes.get(sub, set()) - IGNORED_VANILLA_FIELDS)
        mutator_fields[mut] = flds
    return mutator_fields


def expand_bh_setter_writes(bh_writes: dict[str, list[str]], method_direct_writes) -> dict[str, list[str]]:
    """
    If BH writes a property setter like `SoldierAI.set_MoveDestination`, also map
    the backing field(s) written by that setter in disassembly so direct writers
    of the backing field are audited too.
    """
    expanded = {k: list(v) for k, v in bh_writes.items()}
    for key, locs in list(bh_writes.items()):
        if ".set_" in key:
            for backing_fld in method_direct_writes.get(key, set()):
                if backing_fld.split(".")[0] in CORE_VANILLA_TYPES:
                    expanded.setdefault(backing_fld, []).extend(locs)
    return expanded


def load_allowlist(allowlist_path: Path) -> tuple[dict[str, dict], dict[str, dict]]:
    """
    Loads vanilla_field_allowlist.json.
    Returns:
      writer_entries: dict[writer_method, {category, rationale, fields}]
      edge_entries: dict["caller -> callee", {category, rationale}]
    """
    if not allowlist_path.is_file():
        return {}, {}
    data = json.loads(allowlist_path.read_text(encoding="utf-8"))
    writers = data.get("writers", {})
    edges = data.get("mutator_callers", {})
    for k, entry in writers.items():
        cat = entry.get("category")
        if cat not in VALID_ALLOWLIST_CATEGORIES:
            raise ValueError(
                f"Invalid allowlist category '{cat}' for writers['{k}']. "
                f"Must be one of {sorted(VALID_ALLOWLIST_CATEGORIES)}"
            )
        fields = entry.get("fields")
        if not isinstance(fields, list) or not fields or not all(isinstance(f, str) and f.strip() for f in fields):
            raise ValueError(
                f"Allowlist entry writers['{k}'] must specify a non-empty 'fields' list of strings."
            )
    for k, entry in edges.items():
        cat = entry.get("category")
        if cat not in VALID_ALLOWLIST_CATEGORIES:
            raise ValueError(
                f"Invalid allowlist category '{cat}' for mutator_callers['{k}']. "
                f"Must be one of {sorted(VALID_ALLOWLIST_CATEGORIES)}"
            )
    return writers, edges


_RE_COMPILER_CORO = re.compile(r">d__\d+\b")
_RE_COMPILER_DISP = re.compile(r"<>c__DisplayClass\d+_\d+\b")


def canonicalize_compiler_symbol(name: str) -> str:
    s = _RE_COMPILER_CORO.sub(">d__*", name)
    return _RE_COMPILER_DISP.sub("<>c__DisplayClass*", s)


def is_writer_field_allowlisted(
    allow_writers: dict[str, dict],
    writer: str,
    fld_key: str,
    allow_writers_canonical: dict[str, set[str]] | None = None,
) -> bool:
    entry = allow_writers.get(writer)
    if entry is not None:
        return fld_key in entry["fields"]
    if allow_writers_canonical is not None:
        ck = canonicalize_compiler_symbol(writer)
        if ck != writer:
            return fld_key in allow_writers_canonical.get(ck, ())
    return False


def is_edge_allowlisted(
    allow_edges: dict[str, dict],
    edge_key: str,
    allow_edges_canonical: set[str],
) -> bool:
    return edge_key in allow_edges or canonicalize_compiler_symbol(edge_key) in allow_edges_canonical


def run_compat_dll_check(repo_root: Path, compat_target: str, bh_writes: dict[str, list[str]], base_map, fields_by_type, props_by_type, setters_by_type) -> int:
    """
    Uses PowerShell + tools/gen_interop/Mono.Cecil.dll to inspect a third-party mod DLL or ZIP
    and report stfld / set_* writes on core vanilla AI types, cross-checked against BH writes.
    """
    target_path = Path(compat_target)
    if not target_path.is_absolute():
        target_path = repo_root / target_path
    if not target_path.is_file():
        print(f"[ERROR] --compat-dll target not found: {target_path}", file=sys.stderr)
        return 2

    cecil_dll = repo_root / "tools" / "gen_interop" / "Mono.Cecil.dll"
    if not cecil_dll.is_file():
        print(f"[ERROR] Mono.Cecil.dll not found at {cecil_dll}", file=sys.stderr)
        return 2

    core_types_ps = ",".join(f"'{t}'" for t in sorted(CORE_VANILLA_TYPES))
    ps_script = f"""
$ErrorActionPreference = 'Stop'
Add-Type -Path '{str(cecil_dll).replace("'", "''")}'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$coreTypes = [System.Collections.Generic.HashSet[string]]::new([string[]]@({core_types_ps}))
$skipDlls = @('0Harmony.dll','BepInEx.Core.dll','BepInEx.Unity.IL2CPP.dll','BepInEx.Unity.Common.dll','Mono.Cecil.dll','MonoMod.RuntimeDetour.dll','Il2CppInterop.Runtime.dll','Assembly-CSharp.dll')

function Inspect-AssemblyBytes([byte[]]$bytes, [string]$dllName) {{
    $ms = New-Object System.IO.MemoryStream(,$bytes)
    try {{
        $rp = New-Object Mono.Cecil.ReaderParameters
        $asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($ms, $rp)
        foreach ($mod in $asm.Modules) {{
            foreach ($t in $mod.Types) {{
                $queue = New-Object System.Collections.Generic.Queue[Mono.Cecil.TypeDefinition]
                $queue.Enqueue($t)
                while ($queue.Count -gt 0) {{
                    $cur = $queue.Dequeue()
                    foreach ($nt in $cur.NestedTypes) {{ $queue.Enqueue($nt) }}
                    foreach ($m in $cur.Methods) {{
                        if (-not $m.HasBody) {{ continue }}
                        foreach ($ins in $m.Body.Instructions) {{
                            $op = $ins.OpCode.Name
                            if ($op -eq 'stfld' -or $op -eq 'stsfld') {{
                                $fref = $ins.Operand
                                if ($fref -ne $null -and $fref.DeclaringType -ne $null) {{
                                    $dt = $fref.DeclaringType.Name
                                    if ($coreTypes.Contains($dt)) {{
                                        Write-Output ("WRITE|`$dllName|`$($cur.Name).`$($m.Name)|`$dt.`$($fref.Name)")
                                    }}
                                }}
                            }} elseif ($op -eq 'call' -or $op -eq 'callvirt') {{
                                $mref = $ins.Operand
                                if ($mref -ne $null -and $mref.DeclaringType -ne $null -and $mref.Name.StartsWith('set_')) {{
                                    $dt = $mref.DeclaringType.Name
                                    if ($coreTypes.Contains($dt)) {{
                                        Write-Output ("WRITE|`$dllName|`$($cur.Name).`$($m.Name)|`$dt.`$($mref.Name)")
                                    }}
                                }}
                            }}
                        }}
                    }}
                }}
            }}
        }}
    }} finally {{
        $ms.Dispose()
    }}
}}

$target = '{str(target_path).replace("'", "''")}'
if ($target.EndsWith('.zip', [System.StringComparison]::OrdinalIgnoreCase)) {{
    $zip = [System.IO.Compression.ZipFile]::OpenRead($target)
    try {{
        foreach ($entry in $zip.Entries) {{
            if (-not $entry.Name.EndsWith('.dll', [System.StringComparison]::OrdinalIgnoreCase)) {{ continue }}
            if ($skipDlls -contains $entry.Name) {{ continue }}
            $es = $entry.Open()
            $ms = New-Object System.IO.MemoryStream
            $es.CopyTo($ms)
            $es.Dispose()
            Inspect-AssemblyBytes $ms.ToArray() $entry.FullName
            $ms.Dispose()
        }}
    }} finally {{
        $zip.Dispose()
    }}
}} else {{
    $bytes = [System.IO.File]::ReadAllBytes($target)
    Inspect-AssemblyBytes $bytes ([System.IO.Path]::GetFileName($target))
}}
"""
    # Fix accidental escaped $ in f-string
    ps_script = ps_script.replace("`$", "$")

    proc = subprocess.run(
        ["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", ps_script],
        capture_output=True,
        text=True,
    )
    if proc.returncode != 0:
        print(f"[ERROR] Mono.Cecil inspection failed:\n{proc.stderr}", file=sys.stderr)
        return 2

    third_party_writes: dict[str, set[str]] = defaultdict(set)
    for line in proc.stdout.splitlines():
        if not line.startswith("WRITE|"):
            continue
        _, dll_name, caller, target_fld = line.split("|", 3)
        # Normalize target_fld (handle set_Prop vs Prop and inherited fields)
        tname, mname = target_fld.split(".", 1)
        canonical = target_fld
        if mname.startswith("set_"):
            prop = mname[4:]
            res = resolve_member_on_type(tname, prop, base_map, fields_by_type, props_by_type, setters_by_type)
            if res:
                canonical = f"{res[0]}.set_{res[2]}"
        else:
            res = resolve_member_on_type(tname, mname, base_map, fields_by_type, props_by_type, setters_by_type)
            if res:
                canonical = f"{res[0]}.{res[2]}" if res[1] == "field" else f"{res[0]}.set_{res[2]}"
        third_party_writes[canonical].add(f"{dll_name}::{caller}")

    # Match against BH writes (compare both exact canonical key and property/field base name)
    bh_keys = set(bh_writes.keys())
    shared: list[tuple[str, set[str], list[str]]] = []
    other: list[tuple[str, set[str]]] = []

    for key in sorted(third_party_writes.keys()):
        if key in bh_keys:
            shared.append((key, third_party_writes[key], bh_writes[key]))
        else:
            # Also check if third-party calls `T.set_X` and BH writes `T.X` or vice-versa
            t, m = key.split(".", 1)
            alt = f"{t}.{m[4:]}" if m.startswith("set_") else f"{t}.set_{m}"
            if alt in bh_keys:
                shared.append((key, third_party_writes[key], bh_writes[alt]))
            else:
                other.append((key, third_party_writes[key]))

    print(f"=== Third-Party Compat Field-Write Report: {target_path.name} ===")
    print(f"Total vanilla AI fields written by third-party mod: {len(third_party_writes)}")
    print(f"Shared vanilla AI fields also written by Battle Hardened: {len(shared)}")
    if shared:
        print("\n[SHARED FIELD WRITES]")
        for key, callers, bh_locs in shared:
            sample_callers = ", ".join(sorted(callers)[:4])
            if len(callers) > 4:
                sample_callers += f" (+{len(callers) - 4} more)"
            sample_bh = ", ".join(sorted(set(bh_locs))[:4])
            if len(set(bh_locs)) > 4:
                sample_bh += f" (+{len(set(bh_locs)) - 4} more)"
            print(f"  - {key}")
            print(f"      3P writers: {sample_callers}")
            print(f"      BH writers: {sample_bh}")
    if other:
        print("\n[THIRD-PARTY-ONLY VANILLA WRITES]")
        for key, callers in other:
            sample_callers = ", ".join(sorted(callers)[:3])
            print(f"  - {key} ({sample_callers})")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="Static Vanilla Field-Contention Audit for Battle Hardened")
    parser.add_argument("--warn-only", action="store_true", help="Print warnings and exit 0 instead of failing.")
    parser.add_argument("--cache-dir", type=str, default=None, help="Override single ER2 cache directory.")
    parser.add_argument("--compat-dll", type=str, default=None, help="Inspect a third-party mod DLL or ZIP for shared vanilla field writes.")
    parser.add_argument("--dump-all", action="store_true", help="Dump all discovered BH writes and unpatched vanilla writers (diagnostic).")
    args = parser.parse_args()

    repo_root = find_repo_root()
    cs_files = sorted((repo_root / "src" / "EasyRed2AI").rglob("*.cs"))
    caches = resolve_cache_dirs(repo_root, args.cache_dir)

    # Parse types_index.md from first available cache
    base_map, fields_by_type, props_by_type, setters_by_type = parse_types_index(caches[0][1] / "types_index.md")

    patched_methods = extract_harmony_patches(cs_files)
    bh_writes = extract_bh_vanilla_writes(cs_files, base_map, fields_by_type, props_by_type, setters_by_type)

    if args.compat_dll:
        return run_compat_dll_check(repo_root, args.compat_dll, bh_writes, base_map, fields_by_type, props_by_type, setters_by_type)

    allowlist_path = repo_root / "tools" / "verify_patches" / "vanilla_field_allowlist.json"
    allow_writers, allow_edges = load_allowlist(allowlist_path)
    allow_writers_canonical: dict[str, set[str]] = defaultdict(set)
    for k, v in allow_writers.items():
        ck = canonicalize_compiler_symbol(k)
        if ck != k:
            allow_writers_canonical[ck].update(v["fields"])
    allow_edges_canonical = {canonicalize_compiler_symbol(k) for k in allow_edges}

    # Aggregate across all configured caches (Stable + Beta)
    unaccounted_direct: dict[str, dict[str, set[str]]] = defaultdict(lambda: defaultdict(set))
    unaccounted_edges: dict[str, dict[str, set[str]]] = defaultdict(lambda: defaultdict(set))
    all_direct_hits: dict[str, set[str]] = defaultdict(set)
    all_edge_hits: dict[str, set[str]] = defaultdict(set)
    allowlisted_direct_count = 0
    allowlisted_edge_count = 0

    for cache_label, cache_dir in caches:
        direct_writers, mutator_callers, mutator_fields, expanded_bh = scan_disasm_cache(cache_dir, bh_writes)

        # 1. Direct field writers (strictly field-scoped per writer method)
        for fld_key in sorted(expanded_bh.keys()):
            if ".set_" in fld_key:
                continue
            for writer in sorted(direct_writers.get(fld_key, set())):
                if writer in patched_methods:
                    continue
                all_direct_hits[writer].add(fld_key)
                if is_writer_field_allowlisted(allow_writers, writer, fld_key, allow_writers_canonical):
                    continue
                unaccounted_direct[writer][fld_key].add(cache_label)

        # 2. 1-hop mutator callers (explicit edge allowlist only; no writer bypass)
        bh_field_set = set(expanded_bh.keys())
        for mut, mflds in sorted(mutator_fields.items()):
            overlapping = sorted(mflds & bh_field_set)
            if not overlapping:
                continue
            for caller in sorted(mutator_callers.get(mut, set())):
                if caller in patched_methods:
                    continue
                edge_key = f"{caller} -> {mut}"
                for fld_key in overlapping:
                    all_edge_hits[edge_key].add(fld_key)
                if is_edge_allowlisted(allow_edges, edge_key, allow_edges_canonical):
                    continue
                for fld_key in overlapping:
                    unaccounted_edges[edge_key][fld_key].add(cache_label)

    allowlisted_direct_count = sum(
        1
        for w, flds in all_direct_hits.items()
        if all(is_writer_field_allowlisted(allow_writers, w, f, allow_writers_canonical) for f in flds)
    )
    allowlisted_direct_pair_count = sum(
        1
        for w, flds in all_direct_hits.items()
        for f in flds
        if is_writer_field_allowlisted(allow_writers, w, f, allow_writers_canonical)
    )
    allowlisted_edge_count = sum(1 for e in all_edge_hits if is_edge_allowlisted(allow_edges, e, allow_edges_canonical))

    if args.dump_all:
        print(f"Patched methods ({len(patched_methods)}): {', '.join(sorted(patched_methods)[:10])} ...")
        print(f"\nBH-mutated vanilla fields ({len(bh_writes)}):")
        for k in sorted(bh_writes):
            print(f"  {k} ({len(bh_writes[k])} sites, e.g. {bh_writes[k][0]})")
        print(f"\nAll unpatched direct writers ({len(all_direct_hits)}):")
        for w in sorted(all_direct_hits):
            flds = sorted(all_direct_hits[w])
            unacc = [f for f in flds if not is_writer_field_allowlisted(allow_writers, w, f, allow_writers_canonical)]
            tag = " [ALLOW]" if not unacc else f" [UNACCOUNTED: {', '.join(unacc)}]"
            print(f"  {w}{tag}: {', '.join(flds)}")
        print(f"\nAll unpatched 1-hop mutator callers ({len(all_edge_hits)}):")
        for e in sorted(all_edge_hits):
            tag = " [ALLOW]" if is_edge_allowlisted(allow_edges, e, allow_edges_canonical) else " [UNACCOUNTED]"
            print(f"  {e}{tag}: {', '.join(sorted(all_edge_hits[e]))}")
        return 0

    total_conflicts = len(unaccounted_direct) + len(unaccounted_edges)
    cache_names = "+".join(label for label, _ in caches)
    print(
        f"[ContentionAudit] Scanned {len(cs_files)} C# files ({len(patched_methods)} HarmonyPatches, "
        f"{len(bh_writes)} BH-mutated vanilla fields) against {cache_names} disasm caches."
    )
    print(
        f"[ContentionAudit] Allowlisted: {allowlisted_direct_count} direct writers "
        f"({allowlisted_direct_pair_count} writer+field pairs), "
        f"{allowlisted_edge_count} 1-hop mutator edges | Unaccounted conflicts: {total_conflicts}"
    )

    if total_conflicts == 0:
        print("[ContentionAudit] PASS: 0 unaccounted vanilla field-contention writers.")
        return 0

    prefix = "[ContentionAudit] WARN" if args.warn_only else "[ContentionAudit] FAIL"
    if unaccounted_direct:
        print(f"{prefix}: Unaccounted direct vanilla field writers ({len(unaccounted_direct)}):")
        for writer in sorted(unaccounted_direct):
            flds = ", ".join(
                f"{fld} [{','.join(sorted(lbls))}]"
                for fld, lbls in sorted(unaccounted_direct[writer].items())
            )
            print(f"  - {writer} writes: {flds}")
    if unaccounted_edges:
        print(f"{prefix}: Unaccounted 1-hop mutator callers ({len(unaccounted_edges)}):")
        for edge in sorted(unaccounted_edges):
            flds = ", ".join(
                f"{fld} [{','.join(sorted(lbls))}]"
                for fld, lbls in sorted(unaccounted_edges[edge].items())
            )
            print(f"  - {edge} mutates: {flds}")

    return 0 if args.warn_only else 1


if __name__ == "__main__":
    sys.exit(main())
