// Sign-in helpers shared by the E2E specs. Owner: qa-test.
//
// The access token lives in memory and the refresh token in an HttpOnly cookie (AGENTS.md rule 12), so a spec cannot
// inject a session. A signed-in test either fills the login form (`signInThroughForm`) or, for set-up and clean-up
// that never needs a page, talks to the API with a token it fetched itself (`apiLogin`).
import { E2E_USER } from './e2eData';
import type { Lang } from './i18n';

export interface Credentials {
  email: string;
  password: string;
}

/** The Turnstile value the Testing API accepts (fake Turnstile, see cypress.config.ts). */
const TURNSTILE_TEST_TOKEN = 'turnstile-not-configured';

/** Types the credentials into the login form that is on screen and submits it. */
export function enterCredentials(email: string, password: string) {
  cy.dataCy('auth-login-email').type(email);
  cy.dataCy('auth-login-password').type(password);
  cy.dataCy('auth-login-submit').click();
}

/**
 * Opens `/<lang>/login` and signs in with the form. The app lands on its default page afterwards; follow it with
 * in-app navigation or a `cy.visit` (a reload restores the session from the refresh cookie).
 */
export function signInThroughForm(lang: Lang = 'en', account: Credentials = E2E_USER) {
  cy.visit(`/${lang}/login`);
  enterCredentials(account.email, account.password);
  // The login form is gone once the session is up.
  cy.dataCy('auth-login-form').should('not.exist');
}

/** POST /auth/login for an account without 2FA; yields the access token (valid 15 minutes). */
export function apiLogin(account: Credentials = E2E_USER): Cypress.Chainable<string> {
  return cy
    .request({ method: 'POST', url: '/api/v1/auth/login', body: { email: account.email, password: account.password, turnstileToken: TURNSTILE_TEST_TOKEN } })
    .its('body.session.accessToken')
    .then((token) => token as unknown as string);
}

export {};
