#!/usr/bin/env node
// Deterministic split of the default-variant Cypress E2E specs into N shards (one complete Docker environment each).
// Owner: qa-test.
//
//   node tests/env/e2e/shards.mjs --shards 4 --list              print the plan (specs and weights per shard)
//   node tests/env/e2e/shards.mjs --shards 4 --shard 2           the specs of shard 2 as a comma list (for --spec)
//   node tests/env/e2e/shards.mjs --shards 4 --shard 2 --format lines|json
//   node tests/env/e2e/shards.mjs --variant analytics|edge       the one spec of a variant leg
//
// Rules
//   - The default variant excludes the two variant specs by name (analytics-consent, seo-edge): they run as their own legs.
//     prod-smoke runs in no leg at all (it needs a deployed environment).
//   - PINNED groups always share a shard (they depend on each other's data or on the order of one database).
//   - Weights are seconds from spec-weights.json (seeded from the native full run). A spec without a weight gets the median.
//   - Longest-processing-time packing: heaviest unit first into the lightest shard; among shards within 10% of the lightest
//     it prefers the one holding fewer admin-login specs (each admin login can wait up to 30 s for a fresh TOTP step).
//   - Inside a shard the specs are in alphabetical order, which is Cypress's own order.
import { readFileSync, readdirSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const e2eDir = path.resolve(here, '..', '..', '..', 'web', 'cypress', 'e2e');

export const VARIANT_SPECS = { analytics: 'analytics-consent.cy.ts', edge: 'seo-edge.cy.ts' };

/** Never run by any leg: it targets a deployed environment (SMOKE=1, see the top of the spec). */
export const NOT_IN_CI = ['prod-smoke.cy.ts'];

/** Specs that must run in one shard. A group may name specs that do not exist (ignored). */
export const PINNED_GROUPS = [
  // The user-recipe story: admin edits feed user-recipes and the visibility checks; the review queue and comments share the same recipes.
  ['admin-review', 'admin-recipe-management', 'admin-user-recipe-edit', 'user-recipe-visibility', 'user-recipes', 'comments'],
  // The seeded Pro member: account cancels and restores the plan, the Pro specs around it expect it back.
  ['account', 'account-extra-fridges', 'kitchen-plan-gates', 'kitchen-pro-flow', 'pantry-staples', 'print-rules', 'ui-review-w12'],
  // Spin / scan quota specs share the seeded accounts' counters.
  ['results-spin', 'spin-show', 'snap-beta', 'snap-fridge', 'snap-fridge-admin'],
  // Visual baselines: one machine state, one shard.
  ['visual-blog', 'visual-cooking-time', 'visual-redesign'],
];

const ADMIN_SPEC = /^(admin-|company-admin|signup)/;

function loadWeights() {
  const file = path.join(here, 'spec-weights.json');
  return JSON.parse(readFileSync(file, 'utf8')).weights;
}

function allSpecs() {
  return readdirSync(e2eDir).filter((name) => name.endsWith('.cy.ts')).sort();
}

export function defaultSpecs() {
  const excluded = new Set([...Object.values(VARIANT_SPECS), ...NOT_IN_CI]);
  return allSpecs().filter((name) => !excluded.has(name));
}

function median(values) {
  const sorted = [...values].sort((a, b) => a - b);
  return sorted.length === 0 ? 30 : sorted[Math.floor(sorted.length / 2)];
}

/** Units: each pinned group (restricted to existing specs) and each remaining spec on its own. Overlapping groups merge. */
function buildUnits(specs) {
  const stem = (name) => name.replace(/\.cy\.ts$/, '');
  const byStem = new Map(specs.map((name) => [stem(name), name]));
  const parent = new Map(specs.map((name) => [name, name]));
  const find = (x) => (parent.get(x) === x ? x : (parent.set(x, find(parent.get(x))), parent.get(x)));
  const union = (a, b) => parent.set(find(a), find(b));
  for (const group of PINNED_GROUPS) {
    const members = group.map((s) => byStem.get(s)).filter(Boolean);
    for (let i = 1; i < members.length; i += 1) union(members[0], members[i]);
  }
  const units = new Map();
  for (const name of specs) {
    const root = find(name);
    if (!units.has(root)) units.set(root, []);
    units.get(root).push(name);
  }
  return [...units.values()].map((members) => members.sort());
}

export function plan(shardCount) {
  const specs = defaultSpecs();
  const weights = loadWeights();
  const fallback = median(Object.values(weights));
  const weightOf = (name) => weights[name] ?? fallback;
  const units = buildUnits(specs)
    .map((members) => ({
      members,
      weight: members.reduce((sum, name) => sum + weightOf(name), 0),
      admins: members.filter((name) => ADMIN_SPEC.test(name)).length,
    }))
    .sort((a, b) => b.weight - a.weight || a.members[0].localeCompare(b.members[0]));

  const shards = Array.from({ length: shardCount }, () => ({ specs: [], weight: 0, admins: 0 }));
  for (const unit of units) {
    const lightest = Math.min(...shards.map((s) => s.weight));
    const candidates = shards.filter((s) => s.weight <= lightest * 1.1 + 1);
    candidates.sort((a, b) => a.admins - b.admins || a.weight - b.weight || shards.indexOf(a) - shards.indexOf(b));
    const target = candidates[0];
    target.specs.push(...unit.members);
    target.weight += unit.weight;
    target.admins += unit.admins;
  }
  for (const shard of shards) shard.specs.sort();
  return { shards, weightOf };
}

function parseArgs(argv) {
  const options = { shards: 1, shard: undefined, list: false, format: 'csv', variant: undefined };
  for (let i = 0; i < argv.length; i += 1) {
    const key = argv[i];
    if (key === '--list') options.list = true;
    else if (key === '--shards') options.shards = Number(argv[++i]);
    else if (key === '--shard') options.shard = Number(argv[++i]);
    else if (key === '--format') options.format = argv[++i];
    else if (key === '--variant') options.variant = argv[++i];
    else throw new Error(`Unknown argument: ${key}`);
  }
  if (!Number.isInteger(options.shards) || options.shards < 1) throw new Error('--shards must be an integer >= 1');
  return options;
}

function main() {
  const options = parseArgs(process.argv.slice(2));
  const rel = (name) => `cypress/e2e/${name}`;

  if (options.variant !== undefined && options.variant !== 'default') {
    const spec = VARIANT_SPECS[options.variant];
    if (!spec) throw new Error(`Unknown variant: ${options.variant}`);
    process.stdout.write(`${rel(spec)}\n`);
    return;
  }

  const { shards, weightOf } = plan(options.shards);
  if (options.list) {
    shards.forEach((shard, index) => {
      console.log(`shard ${index + 1}/${options.shards}: ${shard.specs.length} specs, ~${Math.round(shard.weight)} s, ${shard.admins} admin-login specs`);
      for (const name of shard.specs) console.log(`  ${String(weightOf(name)).padStart(4)} s  ${name}`);
    });
    const total = shards.reduce((sum, s) => sum + s.specs.length, 0);
    console.log(`total ${total} default-variant specs (excluded: ${[...Object.values(VARIANT_SPECS), ...NOT_IN_CI].join(', ')})`);
    return;
  }

  const index = options.shard ?? 1;
  if (!Number.isInteger(index) || index < 1 || index > options.shards) throw new Error(`--shard must be 1..${options.shards}`);
  const list = shards[index - 1].specs.map(rel);
  if (options.format === 'json') console.log(JSON.stringify(list));
  else if (options.format === 'lines') console.log(list.join('\n'));
  else console.log(list.join(','));
}

try {
  main();
} catch (error) {
  console.error(`[shards] ${error.message}`);
  process.exit(1);
}
