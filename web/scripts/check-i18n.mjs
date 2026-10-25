// i18n key-parity check, run by `npm run lint`.
// Fails when bg.json, en.json and fi.json differ in keys, when a value is empty or not a string,
// or when the {{interpolation}} variables of a key differ between languages.
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';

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

if (errors.length > 0) {
  console.error(`i18n parity check failed (${errors.length}):`);
  for (const error of errors) console.error(`  - ${error}`);
  process.exit(1);
}
console.log(`i18n parity OK: ${ref.size} keys in ${languages.join(', ')}.`);
