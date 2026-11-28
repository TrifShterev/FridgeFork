// Sign-in helpers shared by the E2E specs. Owner: qa-test.
//
// The access token lives in memory and the refresh token in an HttpOnly cookie (AGENTS.md rule 12), so a spec cannot
// inject a session. A signed-in test either fills the login form (`signInThroughForm`) or, for set-up and clean-up
// that never needs a page, talks to the API with a token it fetched itself (`apiLogin`).
import { E2E_ADMIN, E2E_USER } from './e2eData';
import type { Lang } from './i18n';
import { typeStable } from './typeStable';

export interface Credentials {
  email: string;
  password: string;
}

/** An account with two-factor authentication: the base32 TOTP key is used by the `totp` task. */
export interface TwoFactorCredentials extends Credentials {
  totpKey: string;
}

/** The Turnstile value the Testing API accepts (fake Turnstile, see cypress.config.ts). */
export const TURNSTILE_TEST_TOKEN = 'turnstile-not-configured';

/** Types the credentials into the login form that is on screen and submits it. */
export function enterCredentials(email: string, password: string) {
  // The login form re-renders when the providers answer (GET /auth/providers); keystrokes typed just before that are lost (seen in CI:
  // an empty e-mail field with a typed password). typeStable types again until the field holds the whole text.
  typeStable('[data-cy="auth-login-email"]', email);
  typeStable('[data-cy="auth-login-password"]', password);
  cy.dataCy('auth-login-email').should('have.value', email);
  cy.dataCy('auth-login-submit').click();
}

/**
 * Opens `/<lang>/login` and signs in with the form. The app lands on its default page afterwards; follow it with
 * in-app navigation or a `cy.visit` (a reload restores the session from the refresh cookie).
 */
export function signInThroughForm(lang: Lang = 'en', account: Credentials = E2E_USER) {
  // A session left by an earlier step (or a failed test in an ordered story) would send /login straight to the app and
  // detach the form under the typing: start from no refresh cookie.
  cy.clearCookies();
  cy.visit(`/${lang}/login`);
  enterCredentials(account.email, account.password);
  // The login form is gone once the session is up.
  cy.dataCy('auth-login-form').should('not.exist');
}

/**
 * Opens `/<lang>/login` and signs in as the e2e admin: password, then the TOTP code of the seeded key (the `totp` task waits
 * for a fresh 30-second step, so this can take up to ~30 s). An admin is Pro and above. Lands on the app's default page.
 */
export function signInAsAdminThroughForm(lang: Lang = 'en', account: TwoFactorCredentials = E2E_ADMIN) {
  cy.intercept({ method: 'POST', pathname: '/api/v1/auth/login/2fa' }).as('adminTwoFactor');
  cy.clearCookies();
  cy.visit(`/${lang}/login`);
  cy.dataCy('auth-login-email').type(account.email);
  cy.dataCy('auth-login-password').type(account.password);
  cy.dataCy('auth-login-submit').click();
  cy.dataCy('auth-code-step').should('be.visible');
  cy.task<string>('totp', account.totpKey).then((code) => {
    cy.dataCy('auth-code-code').type(code);
  });
  cy.dataCy('auth-code-submit').click();
  // The session is up once the second step is accepted (the login form is already gone while the code step shows).
  cy.wait('@adminTwoFactor').its('response.statusCode').should('eq', 200);
  cy.dataCy('header-avatar').should('be.visible');
}

/** POST /auth/login for an account without 2FA; yields the access token (valid 15 minutes). */
export function apiLogin(account: Credentials = E2E_USER): Cypress.Chainable<string> {
  return cy
    .request({ method: 'POST', url: '/api/v1/auth/login', body: { email: account.email, password: account.password, turnstileToken: TURNSTILE_TEST_TOKEN } })
    .its('body.session.accessToken')
    .then((token) => token as unknown as string);
}

export {};
