/// <reference types="cypress" />
// SnapMyFridge E2E helpers: accounts with a plan (the SuperAdmin grants Pro or Premium through the API), the scan
// history and the fridge reset between tests, the quota and fridge reads, and the set-up scans (a Node task posts the
// photo, the way the browser does). Everything is API or task work: the specs drive the UI only where it is the thing
// under test. Owner: qa-test.
import { apiLogin, type Credentials } from './auth';
import { E2E_SUPER_ADMIN, type ProductKey } from './e2eData';
import { registerViaApi, uniqueEmail, type RegisteredAccount } from './signupFlow';
import { bearer, productIdOf } from './userRecipesApi';
import { toBase64 } from './testImages';

/** The Turnstile value the Testing API accepts (fake verifier). */
const TURNSTILE_TEST_TOKEN = 'turnstile-not-configured';

export const SCAN_PATH = '/api/v1/me/fridge/scans';
export const QUOTA_PATH = '/api/v1/me/fridge/scans/quota';
export const FRIDGE_PATH = '/api/v1/me/fridge';

/** The problem type of a failed scan call (the Problem Details `code` carries the machine code). */
export function problemBody(status: number, code: string, title: string, extra: Record<string, unknown> = {}) {
  return {
    type: `https://fridgefork.app/problems/${code}`,
    title,
    status,
    code,
    ...extra,
  };
}

export const PROBLEM_HEADERS = { 'content-type': 'application/problem+json' } as const;

export interface Member extends RegisteredAccount {
  role: 'pro' | 'premium';
}

interface LoginStep {
  status: string;
  session: { accessToken: string } | null;
  challenge: { token: string } | null;
}

/**
 * Signs the SuperAdmin in through the API (password, then the TOTP code of the seeded key). The `totp` task hands out
 * a code once per 30-second step, so one login can wait up to ~30 s. Yields the access token.
 */
export function superAdminToken(): Cypress.Chainable<string> {
  return cy
    .request<LoginStep>({
      method: 'POST',
      url: '/api/v1/auth/login',
      body: { email: E2E_SUPER_ADMIN.email, password: E2E_SUPER_ADMIN.password, turnstileToken: TURNSTILE_TEST_TOKEN },
    })
    .then((first) => {
      expect(first.body.status, 'SuperAdmin sign-in step').to.equal('twoFactorRequired');
      const challengeToken = first.body.challenge?.token ?? '';
      return cy.task<string>('totp', E2E_SUPER_ADMIN.totpKey).then((code) =>
        cy.request<{ accessToken: string }>({ method: 'POST', url: '/api/v1/auth/login/2fa', body: { challengeToken, code } }),
      );
    })
    .then((second) => {
      // The second step answers the session itself (SessionResponse), not a LoginResponse.
      const token = second.body.accessToken;
      expect(token, 'SuperAdmin access token').to.be.a('string');
      // The API answer sets the refresh cookie in this browser: clear it so the page stays a guest until a spec signs in.
      cy.clearCookies();
      return cy.wrap(token as string, { log: false });
    });
}

/** A new account on the given plan: registered through the API, then the role granted by the SuperAdmin. */
export function memberWithPlan(superToken: string, role: Member['role'], prefix: string): Cypress.Chainable<Member> {
  return registerViaApi(uniqueEmail(prefix)).then((account) =>
    cy
      .request({
        method: 'PUT',
        url: `/api/v1/admin/users/${account.userId}/role`,
        headers: bearer(superToken),
        body: { role, proExpiresAt: null },
      })
      .its('status')
      .should('eq', 200)
      .then(() => cy.wrap({ ...account, role } as Member, { log: false })),
  );
}

/** The access token of an account (set-up only; the browser signs in through the form). */
export function tokenOf(account: Credentials): Cypress.Chainable<string> {
  return apiLogin(account);
}

/** Deletes every scan of the account (history and quota). Deleting a scan frees its daily slot and its duplicate photo. */
export function clearScanHistory(token: string): void {
  cy.request({ url: SCAN_PATH, qs: { page: 1, pageSize: 50 }, headers: bearer(token) })
    .its('body.items')
    .then((items: { id: string }[]) => {
      items.forEach((item) => {
        cy.request({ method: 'DELETE', url: `${SCAN_PATH}/${item.id}`, headers: bearer(token) }).its('status').should('eq', 204);
      });
    });
}

/** Empties the server fridge of the account. */
export function clearFridge(token: string): void {
  cy.request({ method: 'DELETE', url: FRIDGE_PATH, headers: bearer(token) }).its('status').should('eq', 204);
}

/** The per-test reset: no scans, an empty fridge. */
export function resetMember(token: string): void {
  clearScanHistory(token);
  clearFridge(token);
}

export interface Quota {
  dailyLimit: number | null;
  usedToday: number;
  remaining: number | null;
}

export function quotaOf(token: string): Cypress.Chainable<Quota> {
  return cy.request<Quota>({ url: QUOTA_PATH, headers: bearer(token) }).its('body');
}

export interface FridgeLine {
  productId: string;
  name: string;
}

/** The server fridge in English: product ids and names. */
export function fridgeOf(token: string): Cypress.Chainable<FridgeLine[]> {
  return cy
    .request<{ items: FridgeLine[] }>({ url: FRIDGE_PATH, qs: { lang: 'en' }, headers: bearer(token) })
    .its('body.items');
}

/** Puts catalogue products (by English key) into the server fridge, the way a user adds them. */
export function addToFridge(token: string, keys: readonly ProductKey[]): void {
  keys.forEach((key) => {
    productIdOf(key).then((productId) => {
      cy.request({
        method: 'POST',
        url: `${FRIDGE_PATH}/items`,
        headers: bearer(token),
        body: { items: [{ productId, quantity: null, expiresOn: null }] },
      })
        .its('status')
        .should('eq', 200);
    });
  });
}

export interface PostedScan {
  status: number;
  body: ScanBody;
}

export interface ScanBody {
  id: string;
  status: string;
  detections: { id: string; label: string; review: string }[];
  repeated: boolean;
  quota: Quota;
  [key: string]: unknown;
}

/**
 * Posts one photo to `POST /me/fridge/scans` from a Node task (multipart, with an Idempotency-Key). For set-up scans only
 * (a quota of three to spend before the UI test, a history row). The task never retries. Yields the status and body.
 */
export function postScan(token: string, photo: Uint8Array, key: string, fileName = 'fridge.png'): Cypress.Chainable<PostedScan> {
  return cy.task<PostedScan>('snapScanPost', {
    baseUrl: Cypress.config('baseUrl') ?? 'http://localhost:4173',
    token,
    key,
    fileName,
    pngBase64: toBase64(photo),
  });
}

/** A confirm call from the API (the "another device confirmed first" case). */
export function confirmScan(token: string, scanId: string, items: { detectionId: string | null; productId: string }[]) {
  return cy.request({
    method: 'POST',
    url: `${SCAN_PATH}/${scanId}/confirm`,
    headers: bearer(token),
    body: { items: items.map((item) => ({ ...item, quantity: null, expiresOn: null })) },
    failOnStatusCode: false,
  });
}

export {};
