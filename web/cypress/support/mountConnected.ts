/// <reference types="cypress" />
/// <reference path="./mount.d.ts" />
// Mounts a component that talks to the API and the save gate: the real TanStack Query client, the toast region, the
// router, the language bundles, a signed-in (or guest) session, and a stubbed save gate. The network is stubbed with
// cy.intercept, so a spec never reaches a server. Owner: qa-test.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createElement, type ReactElement } from 'react';
import { MemoryRouter } from 'react-router';
import { setAccessToken } from '../../src/api/authToken';
import type { CurrentUserDto } from '../../src/api/generated/model/currentUserDto';
import type { ShoppingListResponse } from '../../src/api/generated/model/shoppingListResponse';
import { SaveGateContext, type SaveGateApi } from '../../src/features/auth/saveGateContext';
import { activateLanguage } from '../../src/i18n/i18n';
import { ToastProvider } from '../../src/ui/Toast/ToastProvider';
import type { Lang } from './i18n';

export const USER: CurrentUserDto = {
  id: 'u-1',
  email: 'cook@example.com',
  displayName: 'Cook',
  roles: ['User'],
  twoFactorEnabled: false,
  roleLevel: 'user',
  proExpiresAt: null,
  capabilities: {
    canSpinMenus: true,
    canSpinRecipes: false,
    canSaveRecipes: true,
    savedRecipeLimit: 20,
    canSaveMenus: false,
    canPrint: true,
    canUseShoppingList: true,
    canSearchCatalogue: false,
    canWebSearch: false,
    canManageRecipes: false,
    canManageUsers: false,
  },
};

export interface ConnectedOptions {
  /** The shopping list GET /me/shopping-list answers with. Omit for a guest (no session, no requests). */
  list?: ShoppingListResponse;
}

/** Stub callbacks of the save gate, aliased so a spec can assert on them. */
export function stubSaveGate(): SaveGateApi {
  return {
    requestSave: cy.stub().as('requestSave'),
    requestAddToList: cy.stub().as('requestAddToList').resolves(true),
    requestUnsave: cy.stub().as('requestUnsave'),
    requestLogin: cy.stub().as('requestLogin'),
    requestUpsell: cy.stub().as('requestUpsell'),
    replayPendingSave: cy.stub().as('replayPendingSave'),
  };
}

/** Ends the fake session; call it from afterEach of any spec that mounted with a list. */
export function endSession(): void {
  setAccessToken(null);
}

export function mountConnected(lang: Lang, element: ReactElement, options: ConnectedOptions = {}): Cypress.Chainable {
  const { list } = options;
  if (list) {
    cy.intercept({ method: 'GET', pathname: '/api/v1/me' }, { body: USER }).as('getMe');
    cy.intercept({ method: 'GET', pathname: '/api/v1/me/shopping-list' }, { body: list }).as('getList');
  }
  return cy
    .then(() => {
      setAccessToken(list ? 'component-test-token' : null);
      return activateLanguage(lang);
    })
    .then(() => {
      const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 60_000 }, mutations: { retry: false } } });
      return cy.mount(
        createElement(
          QueryClientProvider,
          { client },
          createElement(
            SaveGateContext.Provider,
            { value: stubSaveGate() },
            createElement(ToastProvider, null, createElement(MemoryRouter, null, element)),
          ),
        ),
      );
    });
}
