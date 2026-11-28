/// <reference types="vite/client" />
// Support file loaded before every component spec (src/**/*.cy.tsx). Owner: qa-test.
// Global styles are imported here so components render with the real design tokens.
import '../../src/ui/tokens.css';
import '../../src/app/global.css';
// The self-hosted brand fonts, like the app (src/main.tsx). Without them every component renders in the OS fallback font and the
// visual baselines depend on the machine (Segoe UI on Windows, DejaVu Sans in the Linux container).
import '../../src/ui/fonts';
import 'cypress-axe';
import '@pixsame/cypress-plugin-visual-regression-diff';
import { mount } from 'cypress/react';
// The shared custom commands (cy.dataCy, cy.checkPageA11y, ...): the same selectors the E2E specs use.
import './commands';

// `cy.mount` is typed in mount.d.ts.
Cypress.Commands.add('mount', mount);

// A visual snapshot is taken only once the web fonts the mounted component uses have loaded (font-display: swap would otherwise
// let the first frame be the fallback font). Waits on the document of the component under test.
const overwrite = Cypress.Commands.overwrite as unknown as (name: string, fn: (original: (...args: unknown[]) => unknown, ...args: unknown[]) => unknown) => void;
overwrite('matchImage', (original, ...args) => {
  // Force a style and layout pass first: a face is requested only when layout meets text that needs it, and until then
  // `fonts.status` still reads "loaded". Then wait for the pending loads. No requestAnimationFrame or timer here: specs that
  // use cy.clock freeze them.
  cy.window({ log: false }).then(
    (win) =>
      new Cypress.Promise<void>((resolve) => {
        win.document.body.getBoundingClientRect();
        void win.document.fonts.ready.then(() => {
          resolve();
        });
      }),
  );
  return original(...args);
});
