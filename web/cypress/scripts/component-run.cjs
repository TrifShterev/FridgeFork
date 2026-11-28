// Runs the Cypress component specs in two passes, from Node (so it works in the Linux Cypress container, where PowerShell is
// not installed). Same batching as web/cypress/scripts/component.ps1, which stays the Windows entry point. Owner: qa-test.
//
//   pass 1  every functional spec in one process
//   pass 2  the visual specs (those that call cy.matchImage) in batches of --batch-size, one fresh process per batch
//
// Each process goes through cypress-run.cjs (the Module API), which writes a results file; the verdict comes from those files.
//
// Usage (from web/):
//   node cypress/scripts/component-run.cjs [--only functional|visual] [--batch-size 6] [--spec "src/ui/*,Snap*"]
//        [--results-dir <dir>] [--timeout-minutes 40]
// --spec: comma-separated wildcard patterns (*), matched against the path relative to web/ or the file name.
// Prints `[component] RESULT <spec>: N passed, M failed[, P pending] (exit n)` per spec and `[component] FLAKY <spec>: <test>`
// for a test that passed only on a retry. Writes <results-dir>/component-summary.json. Exit 0 only when everything passed.

const fs = require('node:fs');
const path = require('node:path');
const { spawn } = require('node:child_process');

function parseArgs(argv) {
  const options = {};
  for (let i = 0; i < argv.length; i += 1) {
    const key = argv[i];
    if (!key.startsWith('--')) throw new Error(`Unexpected argument: ${key}`);
    const value = argv[i + 1];
    if (value === undefined || value.startsWith('--')) throw new Error(`Missing value for ${key}`);
    options[key.slice(2)] = value;
    i += 1;
  }
  return options;
}

const webDir = path.resolve(__dirname, '..', '..');

function walk(dir, found) {
  if (!fs.existsSync(dir)) return;
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      if (entry.name === 'node_modules' || entry.name === '__image_snapshots__' || entry.name === 'screenshots') continue;
      walk(full, found);
    } else if (/\.cy\.tsx?$/.test(entry.name)) {
      found.push(full);
    }
  }
}

function wildcardToRegExp(pattern) {
  const escaped = pattern.replace(/[.+^${}()|[\]\\]/g, '\\$&').replace(/\*/g, '.*').replace(/\?/g, '.');
  return new RegExp(`^${escaped}$`, 'i');
}

function discover(patterns) {
  const files = [];
  walk(path.join(webDir, 'src'), files);
  walk(path.join(webDir, 'cypress', 'component'), files);
  const filters = patterns.map(wildcardToRegExp);
  return files
    .map((file) => ({ relative: path.relative(webDir, file).split(path.sep).join('/'), name: path.basename(file), full: file }))
    .filter((spec) => filters.length === 0 || filters.some((re) => re.test(spec.relative) || re.test(spec.name)))
    .sort((a, b) => a.relative.localeCompare(b.relative))
    .map((spec) => ({ ...spec, visual: fs.readFileSync(spec.full, 'utf8').includes('matchImage') }));
}

function runProcess(specs, resultsFile, timeoutMinutes) {
  return new Promise((resolve) => {
    const runner = path.join(__dirname, 'cypress-run.cjs');
    const env = { ...process.env };
    delete env.ELECTRON_RUN_AS_NODE; // Electron-based terminals export it; Cypress must not inherit it.
    const child = spawn(process.execPath, [runner, '--testing-type', 'component', '--spec', specs.join(','), '--results', resultsFile], {
      cwd: webDir,
      stdio: 'inherit',
      env,
    });
    const timer = setTimeout(() => {
      console.error(`[component] process exceeded ${timeoutMinutes} min; killing it`);
      child.kill('SIGKILL');
    }, timeoutMinutes * 60_000);
    child.on('exit', (code) => {
      clearTimeout(timer);
      resolve(code ?? 1);
    });
  });
}

function readResults(file) {
  try {
    const outcome = JSON.parse(fs.readFileSync(file, 'utf8'));
    return outcome.complete === true ? outcome : null;
  } catch {
    return null;
  }
}

async function main() {
  const options = parseArgs(process.argv.slice(2));
  const only = options.only;
  const batchSize = Number(options['batch-size'] ?? 6);
  const timeoutMinutes = Number(options['timeout-minutes'] ?? 40);
  const patterns = (options.spec ?? '').split(',').map((s) => s.trim()).filter(Boolean);
  const resultsDir = path.resolve(options['results-dir'] ?? path.join(webDir, '..', '.local', 'component', new Date().toISOString().replace(/[:.]/g, '-')));
  fs.mkdirSync(resultsDir, { recursive: true });

  const specs = discover(patterns);
  const functional = specs.filter((s) => !s.visual).map((s) => s.relative);
  const visual = specs.filter((s) => s.visual).map((s) => s.relative);
  console.log(`[component] ${specs.length} component specs found: ${functional.length} functional, ${visual.length} visual (matchImage).`);
  if (specs.length === 0) {
    console.log('[component] RESULT all specs: no spec matched (exit 1)');
    process.exit(1);
  }

  const passes = [];
  if (only !== 'visual' && functional.length > 0) passes.push({ pass: 'functional', batch: '1/1', specs: functional, file: 'functional.json' });
  if (only !== 'functional' && visual.length > 0) {
    const count = Math.ceil(visual.length / batchSize);
    for (let b = 0; b < count; b += 1) {
      passes.push({
        pass: 'visual',
        batch: `${b + 1}/${count}`,
        specs: visual.slice(b * batchSize, (b + 1) * batchSize),
        file: `visual-${String(b + 1).padStart(2, '0')}.json`,
      });
    }
  }

  const summary = { startedAt: new Date().toISOString(), passes: [], ok: true };
  const clock = Date.now();
  for (const item of passes) {
    const started = Date.now();
    console.log(`[component] pass ${item.pass} batch ${item.batch}: ${item.specs.length} spec(s)`);
    const resultsFile = path.join(resultsDir, item.file);
    const exitCode = await runProcess(item.specs, resultsFile, timeoutMinutes);
    const outcome = readResults(resultsFile);
    const seconds = Math.round((Date.now() - started) / 1000);
    let ok = outcome?.ok === true;
    if (outcome === null) {
      console.log(`[component] RESULT ${item.pass} ${item.batch}: runner exited without results (exit ${exitCode})`);
      ok = false;
    } else {
      if (outcome.runs.length === 0) console.log(`[component] RESULT ${item.pass} ${item.batch}: ${outcome.message ?? 'no spec ran'} (exit 1)`);
      for (const run of outcome.runs) {
        const failed = run.failures > 0 || run.error !== null;
        let text = `${run.passes} passed, ${run.failures} failed`;
        if (run.pending > 0) text += `, ${run.pending} pending`;
        if (run.skipped > 0) text += `, ${run.skipped} skipped`;
        console.log(`[component] RESULT ${run.spec}: ${text} (exit ${failed ? 1 : 0})`);
        for (const test of run.attempts ?? []) {
          if (test.state === 'passed' && test.attempts > 1) console.log(`[component] FLAKY ${run.spec}: ${test.title}${test.failedAttempts && test.failedAttempts[0] ? ` (first attempt: ${test.failedAttempts[0]})` : ''}`);
        }
      }
    }
    summary.passes.push({ pass: item.pass, batch: item.batch, specs: item.specs.length, ok, seconds, results: path.basename(resultsFile) });
    if (!ok) summary.ok = false;
  }
  summary.seconds = Math.round((Date.now() - clock) / 1000);
  fs.writeFileSync(path.join(resultsDir, 'component-summary.json'), `${JSON.stringify(summary, null, 2)}\n`);

  if (summary.ok) {
    // The visual plugin leaves <name>.actual.png beside every screenshot; they are only needed for a failed diff.
    let removed = 0;
    for (const root of [path.join(webDir, 'cypress'), path.join(webDir, 'src')]) {
      const stack = [root];
      while (stack.length > 0) {
        const dir = stack.pop();
        if (!fs.existsSync(dir)) continue;
        for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
          const full = path.join(dir, entry.name);
          if (entry.isDirectory()) stack.push(full);
          else if (entry.name.endsWith('.actual.png')) {
            fs.rmSync(full, { force: true });
            removed += 1;
          }
        }
      }
    }
    console.log(`[component] removed ${removed} leftover *.actual.png file(s)`);
  }
  console.log(`[component] ${summary.ok ? 'PASS' : 'FAIL'}: ${passes.length} process(es), ${summary.seconds} s`);
  process.exit(summary.ok ? 0 : 1);
}

main().catch((error) => {
  console.error(`[component-run] ${error && error.message ? error.message : String(error)}`);
  process.exit(1);
});
