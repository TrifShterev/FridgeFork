/// <reference types="cypress" />
/// <reference path="./mount.d.ts" />
// Mounts a component the way the app renders it: real i18n bundles (bg/en/fi) and a router. Owner: qa-test.
// Written with createElement so this file needs no JSX setting in cypress/tsconfig.json.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createElement, type ReactElement } from 'react';
import { MemoryRouter } from 'react-router';
import { activateLanguage } from '../../src/i18n/i18n';
import type { Lang } from './i18n';

/**
 * Loads the language bundle, makes it active, then mounts `element` inside a MemoryRouter and a TanStack Query client
 * (the app's root provides both: a component that reads the query client, such as the "add to list" buttons, needs
 * it). The language switch runs as a queued command (not when `mountApp` is called), so a test that mounts twice in two
 * languages sees each mount in its own language. `path` is the router's first entry (for example
 * '/en/contact?ref=x#partners'); default '/'. The network is not stubbed here: a component that queries needs its own
 * cy.intercept.
 */
export function mountApp(lang: Lang, element: ReactElement, options: { path?: string } = {}): Cypress.Chainable {
  const routerProps = options.path === undefined ? null : { initialEntries: [options.path] };
  return cy
    .then(() => activateLanguage(lang))
    .then(() => {
      const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
      return cy.mount(createElement(QueryClientProvider, { client }, createElement(MemoryRouter, routerProps, element)));
    });
}
