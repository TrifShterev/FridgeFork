/// <reference types="cypress" />
// Helpers of the sign-up E2E specs: unique accounts, registering through the API (set-up that is not the thing under test),
// confirming an e-mail through the pickup folder, and driving the wizard through the UI. Owner: qa-test.
//
// Careful: `cy.request` to /auth/register stores the refresh cookie in the browser, which would turn the next page load into
// a signed-in one. `registerViaApi` clears the cookies again, so the browser stays a guest until the spec signs in itself.
/** A public test value (like the other e2e accounts' passwords): not a secret. */
export const SIGNUP_PASSWORD = 'E2e-Signup-Passw0rd!';

/** The Turnstile value the Testing API accepts (fake verifier). */
const TURNSTILE_TEST_TOKEN = 'turnstile-not-configured';

// The version the web app shows and sends (mirrors LegalDocuments.CurrentVersion on the server).
import { LEGAL_VERSION } from '../../src/features/legal/legalVersion';

export { LEGAL_VERSION };

/** A new, never used e-mail address. */
export function uniqueEmail(prefix = 'signup'): string {
  return `${prefix}-${Date.now()}-${Math.floor(Math.random() * 1_000_000)}@e2e.fridgefork.test`;
}

export interface RegisteredAccount {
  email: string;
  password: string;
  accessToken: string;
  userId: string;
}

/** The body of a valid `POST /auth/register`; `overrides` change single fields. */
export function registerBody(email: string, overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    email,
    password: SIGNUP_PASSWORD,
    displayName: 'E2E Sign Up',
    phone: '+359 88 123 4567',
    addressLine: null,
    city: null,
    postCode: null,
    countryCode: 'BG',
    avatarPresetId: null,
    plan: 'free',
    consents: { terms: true, conduct: true, contentLicence: true, privacy: true, version: LEGAL_VERSION },
    language: 'en',
    turnstileToken: TURNSTILE_TEST_TOKEN,
    ...overrides,
  };
}

/** Signs a new account up through the API and leaves the browser a guest. Yields the account. */
export function registerViaApi(email: string = uniqueEmail(), overrides: Record<string, unknown> = {}): Cypress.Chainable<RegisteredAccount> {
  const body = registerBody(email, overrides);
  return cy
    .request<{ accessToken: string; user: { id: string } }>({ method: 'POST', url: '/api/v1/auth/register', body })
    .then((response) => {
      expect(response.status, 'register').to.equal(200);
      const account: RegisteredAccount = { email, password: String(body.password), accessToken: response.body.accessToken, userId: response.body.user.id };
      cy.clearCookies();
      return cy.wrap(account, { log: false });
    });
}

/** Opens the confirmation link of the newest e-mail to `email` from the pickup folder. Yields the link's parts. */
export function readConfirmationMail(email: string): Cypress.Chainable<{ path: string; uid: string; token: string; subject: string }> {
  return cy.task<{ path: string; uid: string; token: string; subject: string }>('mailLink', email, { timeout: 30_000 });
}

/** Confirms the e-mail through the API (the link of the pickup folder), for specs where the click is not the point. */
export function confirmEmailViaApi(email: string): void {
  readConfirmationMail(email).then((link) => {
    cy.request({ method: 'POST', url: '/api/v1/auth/email/confirm', body: { userId: link.uid, token: link.token } })
      .its('status')
      .should('equal', 204);
    cy.clearCookies();
  });
}

// ---------------------------------------------------------------- the wizard through the UI

export function fillAccountStep(email: string, password: string = SIGNUP_PASSWORD): void {
  cy.dataCy('signup-step-account').should('be.visible');
  cy.dataCy('signup-email').clear();
  cy.dataCy('signup-email').type(email);
  cy.dataCy('signup-password').clear();
  cy.dataCy('signup-password').type(password);
}

/** Fills the profile step. The country is required; `country` null leaves it on the placeholder (to test the refusal). */
export function fillProfileStep(name = 'E2E Sign Up', phone = '+359 88 123 4567', city = '', country: string | null = 'BG'): void {
  cy.dataCy('signup-step-profile').should('be.visible');
  cy.dataCy('signup-name').clear();
  cy.dataCy('signup-name').type(name);
  cy.dataCy('signup-phone').clear();
  cy.dataCy('signup-phone').type(phone);
  if (city !== '') cy.dataCy('signup-city').type(city);
  if (country !== null) cy.dataCy('signup-country').select(country);
}

export function nextStep(): void {
  cy.dataCy('signup-next').click();
}

export const CONSENT_SELECTORS = ['signup-consent-terms', 'signup-consent-conduct', 'signup-consent-content-licence', 'signup-consent-privacy'] as const;

export function tickAllConsents(): void {
  CONSENT_SELECTORS.forEach((selector) => {
    cy.dataCy(selector).check({ force: true });
  });
}

export {};
