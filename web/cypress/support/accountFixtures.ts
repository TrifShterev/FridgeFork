/// <reference types="cypress" />
// Fixtures and stubs for the sign-up and account specs: users in every account state, the session and the /plans answers,
// Problem Details responses, and cy.intercept helpers. The network is always stubbed in component specs, so no API runs.
// Owner: qa-test.
import type { AdminUserDto } from '../../src/api/generated/model/adminUserDto';
import type { ConnectedLoginDto } from '../../src/api/generated/model/connectedLoginDto';
import type { CurrentUserDto } from '../../src/api/generated/model/currentUserDto';
import type { ExternalProvider } from '../../src/api/generated/model/externalProvider';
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
    canSpinMenus: true,
    recipeSpinLimit: null,
    menuSpinLimit: null,
    canSaveMenus: true,
    savedRecipeLimit: null,
    savedMenuLimit: null,
    recipePrint: 'any',
    canSearchCatalogue: true,
    canManageRecipes: true,
    canManageUsers: true,
    canModerateComments: true,
    canSnapFridge: true,
    snapFridgeDailyLimit: null,
  },
};

/** A SuperAdmin: an Admin who also manages Admin accounts, restores and erases. */
export const SUPER_ADMIN_USER: CurrentUserDto = {
  ...ADMIN_USER,
  id: 'u-superadmin',
  email: 'owner@example.com',
  displayName: 'Sam Super',
  roles: ['User', 'Pro', 'Admin', 'SuperAdmin'],
  roleLevel: 'superAdmin',
  capabilities: { ...ADMIN_USER.capabilities, canManageAdmins: true, canManageOrganizations: true, canManageAi: true },
};

/** The company of the company fixtures. */
export const COMPANY = { organizationId: 'org-1', name: 'E2E Company' };

/** A company admin: Premium limits, the company tools, no admin rights, no second factor. */
export const COMPANY_ADMIN_USER: CurrentUserDto = {
  ...USER,
  id: 'u-company-admin',
  email: 'boss@example.com',
  displayName: 'Cora Company',
  roles: ['User', 'Pro', 'Premium', 'CompanyAdmin'],
  roleLevel: 'premium',
  capabilities: {
    ...USER.capabilities,
    recipeSpinLimit: null,
    menuSpinLimit: null,
    savedRecipeLimit: 99,
    savedMenuLimit: 99,
    recipePrint: 'any',
    canBuildMenus: true,
    customMenuLimit: 99,
    canUseCookbooks: true,
    cookbookLimit: 99,
    canUsePlanner: true,
    plannerDaysAhead: 366,
    canSaveFridges: true,
    extraFridgeLimit: 3,
    canManageCompanyUsers: true,
    canModerateCompanyRecipes: true,
  },
  company: { ...COMPANY, isCompanyAdmin: true, isActive: true },
};

/** A company member on a chosen plan: its plan is managed by the company admin. */
export const COMPANY_MEMBER_USER: CurrentUserDto = {
  ...USER,
  id: 'u-company-member',
  email: 'staff@example.com',
  displayName: 'Sam Staff',
  roles: ['User', 'Pro'],
  roleLevel: 'pro',
  company: { ...COMPANY, isCompanyAdmin: false, isActive: true },
};

/** A Pro member until a date. */
export const PRO_USER: CurrentUserDto = {
  ...USER,
  id: 'u-pro',
  roles: ['User', 'Pro'],
  roleLevel: 'pro',
  proExpiresAt: '2027-11-06T09:00:00Z',
  capabilities: {
    ...USER.capabilities,
    canSpinRecipes: true,
    recipeSpinLimit: 5,
    menuSpinLimit: 5,
    savedRecipeLimit: 3,
    savedMenuLimit: 3,
    recipePrint: 'saved',
    canSnapFridge: true,
    snapFridgeDailyLimit: 3,
    canBuildMenus: true,
    customMenuLimit: 3,
    canUseCookbooks: true,
    cookbookLimit: 2,
    canUsePlanner: true,
    plannerDaysAhead: 14,
    canSaveFridges: true,
    extraFridgeLimit: 1,
    canRateRecipes: true,
  },
};

/** A Premium member until a date: everything Pro has, plus Premium. */
export const PREMIUM_USER: CurrentUserDto = {
  ...PRO_USER,
  id: 'u-premium',
  roles: ['User', 'Pro', 'Premium'],
  roleLevel: 'premium',
  proExpiresAt: '2027-11-06T09:00:00Z',
  capabilities: {
    ...PRO_USER.capabilities,
    recipeSpinLimit: null,
    menuSpinLimit: null,
    savedRecipeLimit: 99,
    savedMenuLimit: 99,
    recipePrint: 'any',
    snapFridgeDailyLimit: null,
    customMenuLimit: 99,
    cookbookLimit: 99,
    plannerDaysAhead: 366,
    canSaveFridges: true,
    extraFridgeLimit: 3,
    canRateRecipes: true,
  },
};

/** The limits of each plan, as `GET /plans` reports them (null = unlimited). */
export const PLAN_LIMITS = {
  free: { recipeSpins: 1, menuSpins: 1, savedRecipes: 1, savedMenus: 1, snapPhotos: 0, customMenus: 0, cookbooks: 0, plannerDaysAhead: 0, extraFridges: 0 },
  pro: { recipeSpins: 9, menuSpins: 9, savedRecipes: 49, savedMenus: 49, snapPhotos: 9, customMenus: 19, cookbooks: 19, plannerDaysAhead: 14, extraFridges: 1 },
  premium: {
    recipeSpins: null,
    menuSpins: null,
    savedRecipes: 99,
    savedMenus: 99,
    snapPhotos: null,
    customMenus: 99,
    cookbooks: 99,
    plannerDaysAhead: 366,
    extraFridges: 3,
  },
  business: {
    recipeSpins: null,
    menuSpins: null,
    savedRecipes: null,
    savedMenus: null,
    snapPhotos: null,
    customMenus: null,
    cookbooks: null,
    plannerDaysAhead: 366,
    extraFridges: null,
  },
};

/** The `GET /plans` answer with the Europe prices (gross, VAT included). */
export const PLANS: PlansResponse = {
  currency: 'EUR',
  region: 'europe',
  pricesIncludeVat: true,
  trialDays: 7,
  proMonthly: { plan: 'proMonthly', price: 4.99, period: 'month', monthlyEquivalent: 4.99, savePercent: 0, taxInclusive: true },
  proYearly: { plan: 'proYearly', price: 49.99, period: 'year', monthlyEquivalent: 4.17, savePercent: 17, taxInclusive: true },
  premiumMonthly: { plan: 'premiumMonthly', price: 8.99, period: 'month', monthlyEquivalent: 8.99, savePercent: 0, taxInclusive: true },
  premiumYearly: { plan: 'premiumYearly', price: 89.99, period: 'year', monthlyEquivalent: 7.5, savePercent: 17, taxInclusive: true },
  businessMonthly: { plan: 'businessMonthly', price: 99.99, period: 'month', monthlyEquivalent: 99.99, savePercent: 0, taxInclusive: false },
  businessYearly: { plan: 'businessYearly', price: 999, period: 'year', monthlyEquivalent: 83.25, savePercent: 17, taxInclusive: false },
  snapFridgeAvailable: true,
  checkoutEnabled: false,
  shopTheForkEnabled: false,
  limits: PLAN_LIMITS,
};

/** The `GET /plans` answer for a Bulgarian guest or account (Bulgaria prices). */
export const PLANS_BG: PlansResponse = {
  ...PLANS,
  region: 'bulgaria',
  proMonthly: { plan: 'proMonthly', price: 2.99, period: 'month', monthlyEquivalent: 2.99, savePercent: 0, taxInclusive: true },
  proYearly: { plan: 'proYearly', price: 29.99, period: 'year', monthlyEquivalent: 2.5, savePercent: 16, taxInclusive: true },
  premiumMonthly: { plan: 'premiumMonthly', price: 5.99, period: 'month', monthlyEquivalent: 5.99, savePercent: 0, taxInclusive: true },
  premiumYearly: { plan: 'premiumYearly', price: 59.99, period: 'year', monthlyEquivalent: 5, savePercent: 17, taxInclusive: true },
  businessMonthly: { plan: 'businessMonthly', price: 59.99, period: 'month', monthlyEquivalent: 59.99, savePercent: 0, taxInclusive: false },
  businessYearly: { plan: 'businessYearly', price: 599, period: 'year', monthlyEquivalent: 49.92, savePercent: 17, taxInclusive: false },
};

/** A `GET /plans` answer from an API build without the Premium tier (the web app then shows Pro prices only). */
export const PLANS_WITHOUT_PREMIUM = {
  currency: PLANS.currency,
  proMonthly: PLANS.proMonthly,
  proYearly: PLANS.proYearly,
  snapFridgeAvailable: PLANS.snapFridgeAvailable,
  limits: PLAN_LIMITS,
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
    deletedAt: null,
    organizationId: null,
    organizationName: null,
    isCompanyAdmin: false,
    priceRegion: 'europe',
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

/**
 * Answers `GET /plans` (alias `getPlans`) with the plans only after `ms`, so a spec can look at the copy while the limits
 * are loading. The delay is long enough for the pending-state assertions (they finish in well under a second); the spec
 * then waits on the alias (`cy.wait('@getPlans')`) for the answer. Do not add a static /plans stub in the same test: a
 * static answer is not held by this delay.
 */
export function holdPlans(ms = 5_000): void {
  cy.intercept({ method: 'GET', pathname: '/api/v1/plans' }, { body: PLANS, delay: ms }).as('getPlans');
}

/** Answers `GET /auth/providers` with the providers that are "switched on". */
export function stubProviders(providers: readonly ExternalProvider[]): void {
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

// ---- GET /me/subscription ----

export const PRO_SUBSCRIPTION = {
  id: '11111111-1111-1111-1111-111111111111',
  contractRef: '11111111-1111-1111-1111-111111111111',
  plan: 'proYearly',
  tier: 'pro',
  period: 'yearly',
  renewalMode: 'autoRenew',
  paymentMethod: 'card',
  status: 'active',
  contractConcludedAt: '2026-12-01T10:00:00Z',
  serviceStartsAt: null,
  serviceStartedAt: '2026-12-01T10:00:00Z',
  currentPeriodStart: '2026-12-01T10:00:00Z',
  currentPeriodEnd: '2027-12-01T10:00:00Z',
  renewsAt: '2027-12-01T10:00:00Z',
  endsAt: null,
  canceledAt: null,
  withdrawalDeadline: '2026-12-15T21:59:59Z',
  canWithdraw: false,
  canCancel: true,
  canResume: false,
};
export const PREMIUM_SUBSCRIPTION = { ...PRO_SUBSCRIPTION, plan: 'premiumYearly', tier: 'premium' };
/** A Premium subscription the member has cancelled: it runs to the period end and does not renew. */
export const CANCELLED_PREMIUM_SUBSCRIPTION = {
  ...PREMIUM_SUBSCRIPTION,
  status: 'cancelAtPeriodEnd',
  renewsAt: null,
  endsAt: '2027-12-01T10:00:00Z',
  canceledAt: '2026-12-20T10:00:00Z',
  canCancel: false,
  canResume: true,
};

/** How one GET /me/subscription is answered: a subscription (or none), a 403 problem (at once or held), or a network failure. */
export type SubscriptionAnswer = { subscription: unknown; after?: Promise<void> } | { refusedAfter: Promise<void> } | 'refused' | 'offline';

/**
 * Stubs GET /me/subscription, answering the calls in the order of `answers` (the last one repeats). Returns the number of
 * GETs that have arrived.
 */
export function stubSubscriptionAnswers(...answers: SubscriptionAnswer[]) {
  const gets = { count: 0 };
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/subscription' }, (req) => {
    const answer = answers[Math.min(gets.count, answers.length - 1)];
    gets.count += 1;
    if (answer === 'offline') req.reply({ forceNetworkError: true });
    else if (answer === 'refused' || answer === undefined) req.reply(problemResponse(403, 'forbidden'));
    else if ('refusedAfter' in answer) return answer.refusedAfter.then(() => req.reply(problemResponse(403, 'forbidden')));
    else {
      const reply = () => req.reply({ body: { subscription: answer.subscription, payments: [], refunds: [], checkoutEnabled: true } });
      if (answer.after) return answer.after.then(reply);
      reply();
    }
    return undefined;
  });
  return gets;
}

/** A reply the test lets out by hand. */
export function heldReply() {
  let release: () => void = () => undefined;
  const after = new Promise<void>((resolve) => {
    release = resolve;
  });
  return { after, release: () => cy.then(() => release()) };
}

/** One row of `GET /me/logins`: switched on, not connected, can be connected, unless `over` says otherwise. */
export function loginMethod(provider: ExternalProvider, over: Partial<ConnectedLoginDto> = {}): ConnectedLoginDto {
  return { provider, linked: false, canLink: true, canUnlink: false, ...over };
}

/** A connected provider; `canUnlink` false is the last way to sign in. */
export function linkedMethod(provider: ExternalProvider, canUnlink = true): ConnectedLoginDto {
  return loginMethod(provider, { linked: true, canLink: false, canUnlink });
}

/** Answers `GET /me/logins` (alias `getLogins`). */
export function stubLogins(methods: readonly ConnectedLoginDto[] = [], hasPassword = true): void {
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/logins' }, { body: { hasPassword, methods } }).as('getLogins');
}
