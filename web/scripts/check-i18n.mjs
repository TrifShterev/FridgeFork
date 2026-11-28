// i18n key-parity check, run by `npm run lint`.
// Fails when bg.json, en.json and fi.json differ in keys, when a value is empty or not a string,
// or when the {{interpolation}} variables of a key differ between languages.
import { readdirSync, readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join, relative, sep } from 'node:path';

const dir = join(dirname(fileURLToPath(import.meta.url)), '..', 'src', 'i18n');
const languages = ['en', 'bg', 'fi'];
const reference = 'en';

/** @param {unknown} node @param {string} prefix @param {Map<string, unknown>} out */
function flatten(node, prefix, out) {
  if (node !== null && typeof node === 'object' && !Array.isArray(node)) {
    for (const [key, value] of Object.entries(node)) {
      flatten(value, prefix ? `${prefix}.${key}` : key, out);
    }
  } else {
    out.set(prefix, node);
  }
  return out;
}

/** @param {string} text */
function variables(text) {
  return [...text.matchAll(/\{\{\s*([\w.]+)[^}]*\}\}/g)].map((m) => m[1]).sort().join(',');
}

const maps = new Map();
for (const lang of languages) {
  const raw = readFileSync(join(dir, `${lang}.json`), 'utf8');
  maps.set(lang, flatten(JSON.parse(raw), '', new Map()));
}

const errors = [];
const ref = maps.get(reference);
for (const lang of languages) {
  const map = maps.get(lang);
  for (const key of ref.keys()) {
    if (!map.has(key)) errors.push(`${lang}.json is missing "${key}"`);
  }
  for (const [key, value] of map) {
    if (!ref.has(key)) errors.push(`${lang}.json has extra key "${key}" (not in ${reference}.json)`);
    if (typeof value !== 'string') errors.push(`${lang}.json "${key}" must be a string`);
    else if (value.trim() === '') errors.push(`${lang}.json "${key}" is empty`);
    else if (ref.has(key) && typeof ref.get(key) === 'string' && variables(value) !== variables(ref.get(key))) {
      errors.push(`${lang}.json "${key}" uses variables [${variables(value)}] but ${reference}.json uses [${variables(ref.get(key))}]`);
    }
  }
}

// Groups (src/i18n/groups.json): the translations load as a small core plus per-feature groups (scripts/i18nBundles.ts).
// 1. Every grouped key exists, and no key is in two groups.
const config = JSON.parse(readFileSync(join(dir, 'groups.json'), 'utf8'));
const groups = config.groups ?? {};
const coreExtra = config.coreExtra ?? [];
const owner = new Map();
const referenceTree = JSON.parse(readFileSync(join(dir, `${reference}.json`), 'utf8'));
const topKeys = new Set(Object.keys(referenceTree));
for (const [group, keys] of Object.entries(groups)) {
  for (const key of keys) {
    if (!topKeys.has(key)) errors.push(`groups.json: "${key}" (group "${group}") is not a top-level key of ${reference}.json`);
    if (owner.has(key)) errors.push(`groups.json: "${key}" is in both "${owner.get(key)}" and "${group}"`);
    owner.set(key, group);
  }
}
// coreExtra: dotted paths inside a group that always-loaded code uses; they load with the core.
for (const path of coreExtra) {
  const found = path.split('.').reduce((node, part) => (node !== null && typeof node === 'object' ? node[part] : undefined), referenceTree);
  if (found === undefined) errors.push(`groups.json: coreExtra path "${path}" does not exist in ${reference}.json`);
  if (!owner.has(path.split('.')[0])) errors.push(`groups.json: coreExtra path "${path}" is not inside a group (its top-level key is core already)`);
}

// The loaders in i18n.ts (one import.meta.glob per group) must list exactly "core" and the groups of groups.json.
const loaderSource = readFileSync(join(dir, 'i18n.ts'), 'utf8');
const loaderGroups = new Set([...loaderSource.matchAll(/query: '\?raw&i18n=(\w+)'/g)].map((m) => m[1]));
for (const group of ['core', ...Object.keys(groups)]) {
  if (!loaderGroups.has(group)) errors.push(`i18n.ts has no loader for "${group}": add "${group}: import.meta.glob(...)" next to the others`);
}
for (const group of loaderGroups) {
  if (group !== 'core' && !(group in groups)) errors.push(`i18n.ts has a loader for "${group}", which is not in groups.json`);
}

// 2. Code that is always loaded (the shell, shared UI, helpers, the entry) must not mention a grouped key: the group
//    would load on every page. Move the key out of groups.json (it becomes core), list the path in coreExtra, or move the code into a feature.
const srcDir = join(dir, '..');
const alwaysLoaded = ['app', 'ui', 'lib', 'api', 'seo', 'edge', 'prerender', 'main.tsx'];
const pattern = owner.size === 0 ? null : new RegExp(`['"\`](\\b(${[...owner.keys()].join('|')})\\.[\\w.]*)`, 'g');
const isCore = (/** @type {string} */ literal) => coreExtra.some((path) => literal === path || literal.startsWith(`${path}.`) || path.startsWith(`${literal}_`));

/** @param {string} path @returns {Generator<string>} */
function* sourceFiles(path) {
  for (const entry of readdirSync(path, { withFileTypes: true })) {
    const full = join(path, entry.name);
    if (entry.isDirectory()) {
      if (entry.name !== 'generated') yield* sourceFiles(full);
    } else if (/\.(?:tsx?|jsx?)$/.test(entry.name) && !/\.cy\.tsx?$/.test(entry.name)) {
      yield full;
    }
  }
}

if (pattern) {
  for (const area of alwaysLoaded) {
    const start = join(srcDir, area);
    const files = area.includes('.') ? [start] : [...sourceFiles(start)];
    for (const file of files) {
      const hits = new Set([...readFileSync(file, 'utf8').matchAll(pattern)].filter((m) => !isCore(m[1])).map((m) => m[2]));
      for (const key of hits) {
        const shown = relative(join(srcDir, '..'), file).split(sep).join('/');
        errors.push(`${shown} uses "${key}.*", which is in the "${owner.get(key)}" group: always-loaded code may only use core keys (see src/i18n/groups.json)`);
      }
    }
  }
}

if (errors.length > 0) {
  console.error(`i18n parity check failed (${errors.length}):`);
  for (const error of errors) console.error(`  - ${error}`);
  process.exit(1);
}
console.log(`i18n parity OK: ${ref.size} keys in ${languages.join(', ')}; ${Object.keys(groups).length} lazy groups.`);
