/// <reference types="cypress" />
/// <reference path="./mount.d.ts" />
// Mounts a component that talks to the API and the save gate: the real TanStack Query client, the toast region, the
// router, the language bundles, a signed-in (or guest) session, and a stubbed save gate. The network is stubbed with
// cy.intercept, so a spec never reaches a server. Owner: qa-test.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createElement, type ReactElement } from 'react';
import { MemoryRouter, Route, Routes } from 'react-router';
import { setAccessToken } from '../../src/api/authToken';
import type { CurrentUserDto } from '../../src/api/generated/model/currentUserDto';
import type { ShoppingListResponse } from '../../src/api/generated/model/shoppingListResponse';
import { LEGAL_VERSION } from '../../src/features/legal/legalVersion';
import { SaveGateProvider } from '../../src/features/auth/SaveGateProvider';
import { SaveGateContext, type SaveGateApi } from '../../src/features/auth/saveGateContext';
import { activateLanguage } from '../../src/i18n/i18n';
import { ToastProvider } from '../../src/ui/Toast/ToastProvider';
import type { Lang } from './i18n';

export const USER: CurrentUserDto = {
  id: 'u-1',
  email: 'cook@example.com',
  displayName: 'Cook',
  roles: ['User'],
  createdAt: '2026-01-15T09:00:00Z',
  twoFactorEnabled: false,
  roleLevel: 'user',
  proExpiresAt: null,
  // A Free account (the target plan table): one recipe and one menu spin a day, one saved recipe and one saved menu,
  // no printing but the shopping list, search open, no SnapMyFridge.
  capabilities: {
    canSpinMenus: true,
    canSpinRecipes: true,
    recipeSpinLimit: 1,
    menuSpinLimit: 1,
    canSaveRecipes: true,
    savedRecipeLimit: 1,
    canSaveMenus: true,
    savedMenuLimit: 1,
    recipePrint: 'none',
    canPrintShoppingList: true,
    canUseShoppingList: true,
    canSubmitRecipes: true,
    canSearchCatalogue: true,
    canManageRecipes: false,
    canManageUsers: false,
    canManageAdmins: false,
    canComment: true,
    canModerateComments: false,
    canSnapFridge: false,
    snapFridgeDailyLimit: 0,
    snapFridgeInBeta: false,
    // My Kitchen: no custom menus, cookbooks or planner on Free (the tabs show their locked cards).
    canBuildMenus: false,
    customMenuLimit: 0,
    canUseCookbooks: false,
    cookbookLimit: 0,
    canUsePlanner: false,
    plannerDaysAhead: 0,
    canSaveFridges: false,
    extraFridgeLimit: 0,
    canRateRecipes: true,
    // The company tools: only a company admin of an active organization (and a SuperAdmin for organizations) has them.
    canManageCompanyUsers: false,
    canModerateCompanyRecipes: false,
    canManageOrganizations: false,
    canUseSmartBasket: false,
    smartBasketEnabled: true,
    canManageAi: false,
    canReviewNutrition: false,
  },
  commentEmails: true,
  emailConfirmed: true,
  avatar: { kind: 'none', presetId: null, url: null },
  requestedPlan: 'none',
  planRequestedAt: null,
  hasPassword: true,
  externalLogins: [],
  legalVersion: LEGAL_VERSION,
  acceptedLegalVersion: LEGAL_VERSION,
  // Up to date: no changed legal document waits for an acceptance (the re-accept dialog stays closed).
  pendingLegal: null,
  // Not a company member (the company fixtures set it).
  company: null,
  // Never had the free trial (a date hides the "Try it free" notes).
  trialUsedAt: null,
  // No failed charge (a date shows the app-wide payment-failed strip).
  paymentFailedAt: null,
  priceRegion: 'europe',
};

export interface ConnectedOptions {
  /** The shopping list GET /me/shopping-list answers with. Omit for a guest (no session, no requests). */
  list?: ShoppingListResponse;
  /** The account GET /me answers with. Giving it signs the session in (the list is stubbed only when `list` is given too). */
  user?: CurrentUserDto;
  /** Mounts the element at a route, for pages that read `useParams`: `path` like `/:lang/recipes/:slug`, `entry` the URL. */
  route?: { path: string; entry: string };
  /** The saved-items dashboard GET /me/dashboard answers with (an empty Free account by default). */
  dashboard?: unknown;
  /** `real` mounts the app's SaveGateProvider (its dialogs render); the default stubs the save-gate callbacks. */
  saveGate?: 'stub' | 'real';
  /** Holds the GET /me answer back this many ms (the signed-in session is there, its capabilities are not yet). */
  meDelayMs?: number;
  /** The query client to mount with, for a spec that reads query state (a private one without retries by default). */
  client?: QueryClient;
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

/** An empty saved-items dashboard with the Free caps (one recipe, one menu), nothing hidden. */
export const EMPTY_DASHBOARD = {
  recipes: [],
  unavailableRecipeIds: [],
  menus: [],
  savedRecipeCount: 0,
  savedRecipeLimit: 1,
  savedMenuCount: 0,
  savedMenuLimit: 1,
  hiddenCount: { recipes: 0, menus: 0, total: 0 },
};

/** Ends the fake session; call it from afterEach of any spec that mounted with a list. */
export function endSession(): void {
  setAccessToken(null);
}

export function mountConnected(lang: Lang, element: ReactElement, options: ConnectedOptions = {}): Cypress.Chainable {
  const { list, user, route, dashboard, saveGate, meDelayMs, client: given } = options;
  const signedIn = list !== undefined || user !== undefined;
  if (signedIn) {
    cy.intercept({ method: 'GET', pathname: '/api/v1/me' }, { body: user ?? USER, ...(meDelayMs ? { delay: meDelayMs } : {}) }).as('getMe');
    // The saved-items dashboard (used by the saved-id lookup of signed-in pages): an empty account by default.
    cy.intercept({ method: 'GET', pathname: '/api/v1/me/dashboard' }, { body: dashboard ?? EMPTY_DASHBOARD }).as('getDashboard');
  }
  if (list) {
    cy.intercept({ method: 'GET', pathname: '/api/v1/me/shopping-list' }, { body: list }).as('getList');
  }
  const page = route ? createElement(Routes, null, createElement(Route, { path: route.path, element })) : element;
  return cy
    .then(() => {
      setAccessToken(signedIn ? 'component-test-token' : null);
      return activateLanguage(lang);
    })
    .then(() => {
      const client = given ?? new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 60_000 }, mutations: { retry: false } } });
      const routerProps = route ? { initialEntries: [route.entry] } : null;
      if (saveGate === 'real') {
        // The app's own save gate: its dialogs (login, upsell) render and the spec drives them through useSaveGate().
        // The router wraps the toasts, as in the app (AppShell): a toast action is a Link.
        const routed = createElement(ToastProvider, null, createElement(SaveGateProvider, null, page));
        return cy.mount(createElement(QueryClientProvider, { client }, createElement(MemoryRouter, routerProps, routed)));
      }
      return cy.mount(
        createElement(
          QueryClientProvider,
          { client },
          createElement(
            SaveGateContext.Provider,
            { value: stubSaveGate() },
            createElement(MemoryRouter, routerProps, createElement(ToastProvider, null, page)),
          ),
        ),
      );
    });
}
