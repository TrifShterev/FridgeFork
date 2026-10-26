/// <reference types="cypress" />
/// <reference path="./mount.d.ts" />
// Mounts a component the way the app renders it: real i18n bundles (bg/en/fi) and a router. Owner: qa-test.
// Written with createElement so this file needs no JSX setting in cypress/tsconfig.json.
import { createElement, type ReactElement } from 'react';
import { MemoryRouter } from 'react-router';
import { activateLanguage } from '../../src/i18n/i18n';
import type { Lang } from './i18n';

/** Loads the language bundle, makes it active, then mounts `element` inside a MemoryRouter. */
export function mountApp(lang: Lang, element: ReactElement): Cypress.Chainable {
  return cy
    .wrap(activateLanguage(lang), { log: false })
    .then(() => cy.mount(createElement(MemoryRouter, null, element)));
}
