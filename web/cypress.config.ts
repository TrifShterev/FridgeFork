import { defineConfig } from 'cypress';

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
      });
    },
  },
  component: {
    devServer: { framework: 'react', bundler: 'vite' },
    specPattern: 'src/**/*.cy.{ts,tsx}',
    supportFile: 'cypress/support/component.ts',
    indexHtmlFile: 'cypress/support/component-index.html',
    viewportWidth: 800,
    viewportHeight: 600,
    video: false,
  },
});
