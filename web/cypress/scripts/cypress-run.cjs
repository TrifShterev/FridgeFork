// Runs Cypress through its Module API and writes the outcome to a results file, then exits explicitly.
// Owner: qa-test. Called by web/cypress/scripts/e2e-local.ps1 (E2E and -Component); it can also be run by hand.
//
// Why: the CLI (`cypress run`) on Windows can stay alive after Cypress.exe has exited, so a process-based
// pass/fail is unreliable. This runner writes a complete results file (one entry per spec) before it exits, and the
// caller decides pass/fail from that file. The spec reporter output still goes to the console.
//
// Usage:
//   node cypress/scripts/cypress-run.cjs --testing-type e2e --browser electron --base-url http://localhost:4173
//        --spec "cypress/e2e/guest-smoke.cy.ts" --results <file.json>
//   (--spec is optional: without it every spec of the testing type runs. --base-url is e2e only.)
//
// Results file (written atomically, `complete: true` last):
//   { complete, testingType, spec, runs: [{ spec, relative, tests, passes, failures, pending, skipped, error, duration,
//                                           attempts: [{ title, state, attempts }] }],
//     totals: { tests, passed, failed, pending, skipped }, ok, exitCode, message }
// Exit code: 0 when every spec ran and nothing failed, 1 otherwise.

const fs = require('node:fs');
const path = require('node:path');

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

function writeResultsAtomically(file, outcome) {
  fs.mkdirSync(path.dirname(file), { recursive: true });
  const temp = `${file}.tmp`;
  fs.writeFileSync(temp, `${JSON.stringify(outcome, null, 2)}\n`, 'utf8');
  fs.renameSync(temp, file);
}

async function main() {
  const options = parseArgs(process.argv.slice(2));
  const testingType = options['testing-type'] ?? 'e2e';
  const resultsFile = options.results;
  if (!resultsFile) throw new Error('--results <file.json> is required');
  const spec = options.spec && options.spec !== '' ? options.spec : undefined;
  const webDir = path.resolve(__dirname, '..', '..');

  const outcome = {
    complete: true,
    testingType,
    spec: spec ?? null,
    runs: [],
    totals: { tests: 0, passed: 0, failed: 0, pending: 0, skipped: 0 },
    ok: false,
    exitCode: 1,
    message: null,
  };

  try {
    const cypress = require('cypress');
    const config = options['base-url'] ? { baseUrl: options['base-url'] } : {};
    // FRIDGEFORK_NO_RETRIES=1: no test retries at all (to catch a flake instead of absorbing it). Specs that set their own `retries` keep them.
    if (process.env.FRIDGEFORK_NO_RETRIES === '1') {
      const none = { runMode: 0, openMode: 0 };
      config.retries = none;
      config[testingType] = { ...(config[testingType] ?? {}), retries: none };
    }
    const result = await cypress.run({
      project: webDir,
      testingType,
      browser: options.browser ?? 'electron',
      spec,
      config,
      // FRIDGEFORK_UPDATE_IMAGES=1 rewrites the visual baselines (pluginVisualRegressionUpdateImages); set it only for a refresh.
      ...(process.env.FRIDGEFORK_UPDATE_IMAGES === '1' ? { expose: { pluginVisualRegressionUpdateImages: true } } : {}),
      quiet: false,
    });

    if (result.status === 'failed') {
      const reason = result.message ?? 'Cypress did not run the specs';
      outcome.message = spec ? `${reason} (spec pattern: ${spec})` : reason;
      outcome.totals.failed = result.failures ?? 1;
    } else {
      outcome.runs = result.runs.map((run) => ({
        spec: run.spec.name,
        relative: run.spec.relative,
        tests: run.stats.tests,
        passes: run.stats.passes,
        failures: run.stats.failures,
        pending: run.stats.pending,
        skipped: run.stats.skipped,
        error: run.error ?? null,
        // Added for the Docker runner: spec duration (ms) and, per test, its final state and how many attempts it took
        // (attempts > 1 and state "passed" = passed only on retry).
        duration: run.stats.duration ?? null,
        attempts: (run.tests ?? []).map((test) => ({
          title: Array.isArray(test.title) ? test.title.join(' > ') : String(test.title),
          state: test.state,
          attempts: Array.isArray(test.attempts) ? test.attempts.length : 1,
          // The first line of each failed attempt's error (what a retry hid).
          failedAttempts: (Array.isArray(test.attempts) ? test.attempts : []).filter((attempt) => attempt.state === 'failed').map((attempt) => String((attempt.error && attempt.error.message) || '').split(/\r?\n/)[0].slice(0, 300)),
        })),
      }));
      outcome.totals = {
        tests: result.totalTests,
        passed: result.totalPassed,
        failed: result.totalFailed,
        pending: result.totalPending,
        skipped: result.totalSkipped,
      };
      if (outcome.runs.length === 0) outcome.message = 'no spec ran';
    }

    const anyError = outcome.runs.some((run) => run.error !== null);
    outcome.ok = outcome.message === null && outcome.totals.failed === 0 && outcome.runs.length > 0 && !anyError;
    outcome.exitCode = outcome.ok ? 0 : 1;
  } catch (error) {
    outcome.message = `Cypress threw: ${error && error.message ? error.message : String(error)}`;
    outcome.exitCode = 1;
  }

  writeResultsAtomically(path.resolve(resultsFile), outcome);
  // Explicit exit: nothing the CLI or Electron left behind may keep this process alive.
  process.exit(outcome.exitCode);
}

main().catch((error) => {
  console.error(`[cypress-run] ${error && error.message ? error.message : String(error)}`);
  process.exit(1);
});
