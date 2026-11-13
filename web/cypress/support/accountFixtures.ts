/// <reference types="cypress" />
// Fixtures and stubs for the sign-up and account specs: users in every account state, the session and the /plans answers,
// Problem Details responses, and cy.intercept helpers. The network is always stubbed in component specs, so no API runs.
// Owner: qa-test.
import type { AdminUserDto } from '../../src/api/generated/model/adminUserDto';
import type { CurrentUserDto } from '../../src/api/generated/model/currentUserDto';
import type { PlansResponse } from '../../src/api/generated/model/plansResponse';
import type { SessionResponse } from '../../src/api/generated/model/sessionResponse';
import { USER } from './mountConnected';

/** A freshly signed-up account: a free user with an unconfirmed e-mail and a Pro request. */
export const NEW_USER: CurrentUserDto = {
  ...USER,
  id: 'u-new',
  email: 'cook@example.com',
  displayName: 'Cook Tester',
  emailConfirmed: false,
  requestedPlan: 'proYearly',
  planRequestedAt: '2026-11-06T09:00:00Z',
  avatar: { kind: 'preset', presetId: 'tomato', url: null },
  capabilities: { ...USER.capabilities, canSubmitRecipes: false },
};

/** A user with no password, signed up through Google. */
export const GOOGLE_USER: CurrentUserDto = {
  ...USER,
  id: 'u-google',
  email: 'gina@example.com',
  displayName: 'Gina Google',
  emailConfirmed: true,
  hasPassword: false,
  externalLogins: ['google'],
};

/** An Admin: two-factor is on and cannot be turned off, every Pro feature is included. */
export const ADMIN_USER: CurrentUserDto = {
  ...USER,
  id: 'u-admin',
  email: 'admin@example.com',
  displayName: 'Ada Admin',
  roles: ['User', 'Pro', 'Admin'],
  roleLevel: 'admin',
  twoFactorEnabled: true,
  capabilities: {
    ...USER.capabilities,
    canSpinRecipes: true,
    canSaveMenus: true,
    canSearchCatalogue: true,
    canWebSearch: true,
    canManageRecipes: true,
    canModerateComments: true,
    savedRecipeLimit: null,
  },
};

/** A Pro member until a date. */
export const PRO_USER: CurrentUserDto = {
  ...USER,
  id: 'u-pro',
  roles: ['User', 'Pro'],
  roleLevel: 'pro',
  proExpiresAt: '2027-11-06T09:00:00Z',
  capabilities: { ...USER.capabilities, canSpinRecipes: true, canSaveMenus: true, canSearchCatalogue: true, canWebSearch: true, savedRecipeLimit: null },
};

/** A Premium member until a date: everything Pro has, plus Premium. */
export const PREMIUM_USER: CurrentUserDto = {
  ...PRO_USER,
  id: 'u-premium',
  roles: ['User', 'Pro', 'Premium'],
  roleLevel: 'premium',
  proExpiresAt: '2027-11-06T09:00:00Z',
};

/** The `GET /plans` answer with the default prices (Pro and Premium). */
export const PLANS: PlansResponse = {
  currency: 'EUR',
  proMonthly: { plan: 'proMonthly', price: 4.99, period: 'month', monthlyEquivalent: 4.99, discountPercent: 0 },
  proYearly: { plan: 'proYearly', price: 53.89, period: 'year', monthlyEquivalent: 4.49, discountPercent: 10 },
  premiumMonthly: { plan: 'premiumMonthly', price: 9.99, period: 'month', monthlyEquivalent: 9.99, discountPercent: 0 },
  premiumYearly: { plan: 'premiumYearly', price: 107.89, period: 'year', monthlyEquivalent: 8.99, discountPercent: 10 },
  snapFridgeAvailable: true,
};

/** A `GET /plans` answer from an API build without the Premium tier (the web app then shows Pro prices only). */
export const PLANS_WITHOUT_PREMIUM = {
  currency: PLANS.currency,
  proMonthly: PLANS.proMonthly,
  proYearly: PLANS.proYearly,
  snapFridgeAvailable: PLANS.snapFridgeAvailable,
} as unknown as PlansResponse;

/** What `POST /auth/register` answers: a session for `user`. */
export function sessionOf(user: CurrentUserDto): SessionResponse {
  return { accessToken: 'component-test-token', expiresAt: '2030-01-01T00:00:00Z', idleTimeoutMinutes: null, user };
}

/** An RFC 7807 answer for `cy.intercept`. `extra` adds members such as `code`, `errors` or `limit`. */
export function problemResponse(status: number, kind: string, extra: Record<string, unknown> = {}, headers: Record<string, string> = {}) {
  return {
    statusCode: status,
    headers: { 'content-type': 'application/problem+json', ...headers },
    body: { type: `https://fridgefork.app/problems/${kind}`, title: 'Problem', status, traceId: '00-test', ...extra },
  };
}

/** An admin-list row with a pending Pro request. */
export function adminRow(patch: Partial<AdminUserDto> = {}): AdminUserDto {
  return {
    id: 'u-1',
    email: 'cook@example.com',
    displayName: 'Cook',
    roleLevel: 'user',
    proExpiresAt: null,
    twoFactorEnabled: false,
    createdAt: '2026-11-01T10:00:00Z',
    lockedOut: false,
    requestedPlan: 'none',
    planRequestedAt: null,
    ...patch,
  };
}

/** Answers `GET /plans`. Pass `null` to make it fail (the cards then show no prices). */
export function stubPlans(plans: PlansResponse | null = PLANS): void {
  if (plans === null) {
    cy.intercept({ method: 'GET', pathname: '/api/v1/plans' }, problemResponse(500, 'server-error')).as('getPlans');
    return;
  }
  cy.intercept({ method: 'GET', pathname: '/api/v1/plans' }, { body: plans }).as('getPlans');
}

/** Answers `GET /auth/providers` with the providers that are "switched on". */
export function stubProviders(providers: readonly ('google' | 'facebook')[]): void {
  cy.intercept({ method: 'GET', pathname: '/api/v1/auth/providers' }, { body: { providers } }).as('getProviders');
}

/** The price text the app shows for `amount`, built the same way (Intl) so the spec follows the browser's locale data. */
export function money(lang: string, amount: number, currency = 'EUR'): string {
  return new Intl.NumberFormat(lang, { style: 'currency', currency }).format(amount);
}

/** 1x1 PNG, a valid image for upload specs. */
export const PNG_1X1_BASE64 =
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==';

export {};
