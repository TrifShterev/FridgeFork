/// <reference types="vite/client" />
// Support file loaded before every component spec (src/**/*.cy.tsx). Owner: qa-test.
// Global styles are imported here so components render with the real design tokens.
import '../../src/ui/tokens.css';
import '../../src/app/global.css';
import 'cypress-axe';
import '@pixsame/cypress-plugin-visual-regression-diff';
import { mount } from 'cypress/react';
// The shared custom commands (cy.dataCy, cy.checkPageA11y, ...): the same selectors the E2E specs use.
import './commands';

// `cy.mount` is typed in mount.d.ts.
Cypress.Commands.add('mount', mount);
