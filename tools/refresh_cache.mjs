#!/usr/bin/env node
/**
 * Refreshes .cache/codebase_index.md (via global repo-token-optimizer generator)
 * and .cache/shared_helpers.md (canonical C# contracts/Logic/AiCore helpers + duplicate radar).
 */
import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.resolve(__dirname, '..');
const homeDir = process.env.USERPROFILE || process.env.HOME || os.homedir();
const generatorPath = path.join(
  homeDir,
  '.gemini',
  'config',
  'skills',
  'repo-token-optimizer',
  'scripts',
  'generate_cache.mjs',
);

if (!fs.existsSync(generatorPath)) {
  console.error(`generate_cache.mjs not found at: ${generatorPath}`);
  process.exit(1);
}

const outPath = path.join(repoRoot, '.cache', 'codebase_index.md');
const res = spawnSync(
  process.execPath,
  [generatorPath, '--root', repoRoot, '--out', outPath, '--max-bytes', '8000'],
  { stdio: 'inherit' },
);
if ((res.status ?? 1) !== 0) {
  process.exit(res.status ?? 1);
}

function walkFiles(dir, exts, out = []) {
  if (!fs.existsSync(dir)) return out;
  for (const ent of fs.readdirSync(dir, { withFileTypes: true })) {
    if (ent.name === '.git' || ent.name === 'er2_cache' || ent.name === 'er2_cache_stable' || ent.name === 'er2_cache_beta' || ent.name === 'bench_instance' || ent.name === '__pycache__') {
      continue;
    }
    const full = path.join(dir, ent.name);
    if (ent.isDirectory()) {
      walkFiles(full, exts, out);
    } else if (exts.some((e) => ent.name.endsWith(e))) {
      out.push(full);
    }
  }
  return out;
}

function extractCSharpStaticMethods(filePath) {
  const lines = fs.readFileSync(filePath, 'utf8').split(/\r?\n/);
  const hits = [];
  let pendingClass = '';
  const classRe = /^\s*(?:public|internal|private)\s+(?:static\s+)?(?:sealed\s+)?(?:partial\s+)?class\s+([A-Za-z0-9_]+)/;
  const methRe = /^\s*(public|internal)\s+static\s+(?:[A-Za-z0-9_<>\[\]\.\?,]+\s+)+([A-Za-z0-9_]+)\s*(?:<[^>]+>)?\s*\(/;
  for (let i = 0; i < lines.length; i++) {
    const ln = lines[i];
    const cm = ln.match(classRe);
    if (cm) pendingClass = cm[1];
    const mm = ln.match(methRe);
    if (mm) {
      const name = mm[2];
      if (name === 'if' || name === 'for' || name === 'while' || name === 'switch') continue;
      hits.push({ cls: pendingClass, name, line: i + 1 });
    }
  }
  return hits;
}

function collectDuplicateMethods() {
  const skipNames = new Set([
    'Prefix', 'Postfix', 'Transpiler', 'Finalizer', 'TargetMethod', 'Prepare',
    'Cleanup', 'InstallNativeDetour', 'Main', 'Reset', 'Clear', 'Init',
    // Intentional pure-Logic vs AiCore forwarders & math shims
    'Clamp01', 'ClampInt', 'InverseLerp', 'MinInt', 'MaxInt',
    'IsVehicleHullDoomed', 'ShouldAllowDefenderRetakeOnSecuredConquerArea',
    'IsDefenderAnchoredInFortifiedPosition', 'IsLateWarPacificAttritionBattle',
    'GetVanillaPvpEntries',
  ]);
  const map = new Map();

  // C# duplicates across src/
  const csFiles = walkFiles(path.join(repoRoot, 'src'), ['.cs']);
  const anyMethRe = /^\s*(?:public|internal|private)\s+static\s+(?:[A-Za-z0-9_<>\[\]\.\?,]+\s+)+([A-Za-z0-9_]+)\s*(?:<[^>]+>)?\s*\(/;
  for (const f of csFiles) {
    const rel = path.relative(repoRoot, f).replace(/\\/g, '/');
    const lines = fs.readFileSync(f, 'utf8').split(/\r?\n/);
    for (let i = 0; i < lines.length; i++) {
      const m = lines[i].match(anyMethRe);
      if (!m) continue;
      const sym = m[1];
      if (sym.length < 6 || skipNames.has(sym)) continue;
      if (!map.has(sym)) map.set(sym, []);
      map.get(sym).push(`${rel}:${i + 1}`);
    }
  }

  // PS1 / Py tool duplicates
  const toolFiles = walkFiles(path.join(repoRoot, 'tools'), ['.ps1', '.py'])
    .concat([path.join(repoRoot, 'build.ps1')].filter((p) => fs.existsSync(p)));
  const psPyRe = /^\s*(?:function\s+([A-Za-z0-9_-]+)|def\s+([A-Za-z0-9_]+)\s*\()/;
  for (const f of toolFiles) {
    const rel = path.relative(repoRoot, f).replace(/\\/g, '/');
    const lines = fs.readFileSync(f, 'utf8').split(/\r?\n/);
    for (let i = 0; i < lines.length; i++) {
      const m = lines[i].match(psPyRe);
      if (!m) continue;
      const sym = m[1] || m[2];
      if (!sym || sym.length < 6 || skipNames.has(sym)) continue;
      if (!map.has(sym)) map.set(sym, []);
      map.get(sym).push(`${rel}:${i + 1}`);
    }
  }

  const dups = [];
  for (const [sym, locs] of map.entries()) {
    const distinctFiles = new Set(locs.map((l) => l.split(':')[0]));
    if (distinctFiles.size >= 2) {
      dups.push({ sym, count: distinctFiles.size, locs: locs.slice(0, 4) });
    }
  }
  dups.sort((a, b) => (b.count - a.count) || a.sym.localeCompare(b.sym));
  return dups;
}

const CANONICAL_AICORE = new Set([
  'IsUnityAlive', 'IsUnityNativePtrAlive', 'FastActiveSelf', 'FastActiveAndEnabled',
  'FastGetPosition', 'FastGetRotation', 'IsTerrainCollider', 'IsAliveFast', 'IsInjuredFast',
  'IsDeadFast', 'HasSurrendedFast', 'IsOnCoverFast', 'GetOrCreateSoldierHandles',
  'GetOrCreateVehicleHandles', 'TryGetSoldierHandles', 'TryGetVehicleHandles',
  'IsLocallyOwnedBot', 'IsLocallyOwnedSoldier', 'IsLocallyOwnedVehicle',
  'IsAnyHumanPlayerSoldier', 'IsAnyHumanPlayerDriving', 'IsAnyHumanPlayerInsideVehicle',
  'IsLocalPlayerFast', 'IsSoldierInVehicleOrTransition', 'IsSoldierNonCombatantOrSurrendered',
  'AreSameSideFactions', 'AreEnemyFactions', 'IsNeutralFaction', 'TryConsumeBotRpcBudget',
  'SetBotMoveOverride', 'MoveBotTowardPosition', 'GetCachedFaction', 'GetDeterministicHash',
  'GetBattleTheaterSnapshot', 'EnsureWorldSnapshot', 'RaycastEnvironment', 'ShouldAllowDefenderRetakeOnSecuredConquerArea',
  'LinecastEnvironment', 'IsExposedStaticEmplacementGunner', 'IsHitOnVehicleRoot',
  'GetTacticalIntensityModifiersForFaction', 'IsDefenderAnchoredInFortifiedPosition',
  'GetCachedSoldierSyncher', 'IsOwnSyncherFast', 'IsNativeDetourSafeToInstall', 'IsHotEnabled',
  'GetColliderEnvMetaFromHit', 'IsPointInsideSmoke', 'ReserveCoverNode', 'LogDebug',
  'ReportPatchException', 'TryResolveSpottableByPtr', 'GetRawVisibleTargetPtr',
]);

const MODCOMPAT_PUBLIC = new Set([
  'IsEnabled', 'IsYielded', 'HasEnabledLightsOutMod', 'IsDeathScreenEffectActive',
  'IsImmersiveHudMapOpen', 'IsExternalRescueBot', 'TryGetYieldStatus',
  'RequiresCtrlModifierForDebugKey', 'BuildActiveHotkeyConflictsBanner',
]);

function formatCompactLine(rel, entries, maxEntries = 10) {
  if (entries.length === 0) return null;
  const shown = entries.slice(0, maxEntries).map((e) => `\`${e.name}:${e.line}\``).join(', ');
  const extra = entries.length > maxEntries ? ` *(+${entries.length - maxEntries})*` : '';
  return `- \`${rel}\`: ${shown}${extra}`;
}

function buildSharedHelpersMd() {
  const out = [
    '# Shared Helpers & Canonical Contracts',
    'Auto-generated by `tools/refresh_cache.mjs`. Reuse existing helpers before writing new ones.',
    '',
    '## 1. Contracts, Arbiters & Compat (`Core/`)',
  ];

  const contractsFile = path.join(repoRoot, 'src/EasyRed2AI/Core/BattleContracts.cs');
  if (fs.existsSync(contractsFile)) {
    const hits = extractCSharpStaticMethods(contractsFile);
    const byCls = new Map();
    for (const h of hits) {
      if (!byCls.has(h.cls)) byCls.set(h.cls, []);
      byCls.get(h.cls).push(h);
    }
    for (const [cls, list] of byCls.entries()) {
      out.push(`- \`BattleContracts.cs\` **${cls}**: ${list.map((e) => `\`${e.name}:${e.line}\``).join(', ')}`);
    }
  }

  const modCompatFile = path.join(repoRoot, 'src/EasyRed2AI/Core/ModCompat.cs');
  if (fs.existsSync(modCompatFile)) {
    const mcHits = extractCSharpStaticMethods(modCompatFile).filter((h) => MODCOMPAT_PUBLIC.has(h.name));
    const line = formatCompactLine('src/EasyRed2AI/Core/ModCompat.cs', mcHits, 12);
    if (line) out.push(line);
  }

  const aiCoreDir = path.join(repoRoot, 'src/EasyRed2AI/Core');
  const aiFiles = walkFiles(aiCoreDir, ['.cs'])
    .filter((f) => path.basename(f).startsWith('AiCore'))
    .sort();
  for (const f of aiFiles) {
    const rel = path.relative(repoRoot, f).replace(/\\/g, '/');
    const hits = extractCSharpStaticMethods(f).filter((h) => CANONICAL_AICORE.has(h.name));
    const line = formatCompactLine(rel, hits, 20);
    if (line) out.push(line);
  }

  out.push('');
  out.push('## 2. Pure Logic Policies (`src/EasyRed2AI/Logic/`)');
  const LOGIC_MATH_FORWARDERS = new Set([
    'Abs', 'Min', 'Max', 'MinInt', 'MaxInt', 'Sqrt', 'Clamp', 'ClampInt', 'Clamp01', 'Lerp',
  ]);
  const logicDir = path.join(repoRoot, 'src/EasyRed2AI/Logic');
  const logicFiles = walkFiles(logicDir, ['.cs']).sort();
  for (const f of logicFiles) {
    const rel = path.relative(repoRoot, f).replace(/\\/g, '/');
    const hits = extractCSharpStaticMethods(f).filter((h) => !LOGIC_MATH_FORWARDERS.has(h.name));
    const line = formatCompactLine(rel, hits, 4);
    if (line) out.push(line);
  }

  out.push('');
  out.push('## 3. Cross-File Duplicate Method Radar');
  const dups = collectDuplicateMethods();
  if (dups.length === 0) {
    out.push('- *(none)*');
  } else {
    for (const d of dups.slice(0, 14)) {
      out.push(`- \`${d.sym}\` (${d.count} files): ${d.locs.join(', ')}`);
    }
  }

  const MAX_BYTES = 7200;
  let text = out.join('\n') + '\n';
  if (Buffer.byteLength(text, 'utf8') > MAX_BYTES) {
    const trimmed = [];
    let bytes = 0;
    for (const l of out) {
      const b = Buffer.byteLength(l + '\n', 'utf8');
      if (bytes + b > MAX_BYTES - 60) {
        trimmed.push('- *(truncated to fit 7.2 KB budget)*');
        break;
      }
      trimmed.push(l);
      bytes += b;
    }
    text = trimmed.join('\n') + '\n';
  }
  const helperOutPath = path.join(repoRoot, '.cache', 'shared_helpers.md');
  fs.writeFileSync(helperOutPath, text, 'utf8');
  console.log(`Generated ${path.relative(repoRoot, helperOutPath)} (${Buffer.byteLength(text, 'utf8')} B)`);
}

buildSharedHelpersMd();
