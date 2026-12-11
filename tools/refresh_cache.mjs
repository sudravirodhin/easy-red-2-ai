#!/usr/bin/env node
/**
 * Refreshes .cache/codebase_index.md using the global repo-token-optimizer generator.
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
process.exit(res.status ?? 1);
