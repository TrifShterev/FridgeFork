import { defineConfig } from 'cypress';
import { generate } from 'otplib';
import { initPlugin as initVisualRegressionPlugin } from '@pixsame/cypress-plugin-visual-regression-diff/plugins';

const usedTotpCodes = new Set<string>();

// Cypress is the only UI test tool (AGENTS.md). Owner: qa-test.
//
// E2E runs against `vite preview` (port 4173), which proxies /api to the API started in the Testing environment
// (web/cypress/scripts/e2e-local.ps1 does all of it). The API runs with the fake Gemini and fake Turnstile, so a
// run makes zero real external calls. Override the origin with CYPRESS_BASE_URL or `--config baseUrl=...`.
export default defineConfig({
  allowCypressEnv: false,
  e2e: {
    baseUrl: process.env.CYPRESS_BASE_URL ?? 'http://localhost:4173',
    specPattern: 'cypress/e2e/**/*.cy.ts',
    supportFile: 'cypress/support/e2e.ts',
    fixturesFolder: false,
    viewportWidth: 1280,
    viewportHeight: 800,
    video: false,
    trashAssetsBeforeRuns: false,
    screenshotOnRunFailure: true,
    defaultCommandTimeout: 8000,
    requestTimeout: 10000,
    retries: { runMode: 1, openMode: 0 },
    setupNodeEvents(on) {
      on('task', {
        // Prints accessibility violations (and other diagnostics) to the terminal.
        log(messages: string | string[]) {
          for (const message of Array.isArray(messages) ? messages : [messages]) {
            console.log(message);
          }
          return null;
        },

        // A TOTP code for the seeded admin's base32 key. The API accepts each code once (replay guard, 2 minutes) and
        // tolerates one step either side, so hand out the first code of {now, previous, next} not yet used in this
        // run, and wait for the next step when all three are spent.
        async totp(secret: string): Promise<string> {
          for (;;) {
            const now = Math.floor(Date.now() / 1000);
            for (const shift of [0, -30, 30]) {
              const code = await generate({ secret, strategy: 'totp', epoch: now + shift });
              const key = `${secret}:${code}`;
              if (!usedTotpCodes.has(key)) {
                usedTotpCodes.add(key);
                return code;
              }
            }
            await new Promise((resolve) => setTimeout(resolve, 1000 * (31 - (now % 30))));
          }
        },
      });
    },
  },
  component: {
    devServer: { framework: 'react', bundler: 'vite' },
    specPattern: 'src/**/*.cy.{ts,tsx}',
    supportFile: 'cypress/support/component.ts',
    indexHtmlFile: 'cypress/support/component-index.html',
    setupNodeEvents(on, config) {
      initVisualRegressionPlugin(on, config);
    },
    viewportWidth: 800,
    viewportHeight: 600,
    video: false,
  },
});
