/// <reference types="cypress" />
// The legal re-acceptance dialog in the running app: an account with a changed document signs in, the blocking dialog
// shows over the app, and Accept (with every box ticked) lets it on. Log out from the dialog ends the session.
//
// The seeded E2E accounts all hold the current consents, so they can never be pending. A pending account is made the clean
// way: an admin creates it through POST /admin/users, which records no consent rows (the same as an account the importer
// created), and the spec signs in as it. The accounts are created once, in `before`, and soft-deleted in `after`.
// Owner: qa-test. WRITTEN, NOT RUN (the E2E suite is not part of this change's run).
import { E2E_ADMIN, E2E_USER } from '../support/e2eData';
import { signInThroughForm, type Credentials } from '../support/auth';

const TURNSTILE_TEST_TOKEN = 'turnstile-not-configured';

/** Unique per run, so reruns against the same database never collide on e-mail. */
const RUN = Date.now().toString(36);

const ACCEPT_ACCOUNT: Credentials = { email: `legal-accept-${RUN}@e2e.fridgefork.test`, password: E2E_USER.password };
const LOGOUT_ACCOUNT: Credentials = { email: `legal-logout-${RUN}@e2e.fridgefork.test`, password: E2E_USER.password };

/** The ids of the accounts this run created (soft-deleted in `after`). */
const createdIds: string[] = [];

/** The seeded admin's access token, from the API: password, then the TOTP code of the seeded key (the `totp` task waits for a fresh step). */
function adminToken(): Cypress.Chainable<string> {
  return cy
    .request({
      method: 'POST',
      url: '/api/v1/auth/login',
      body: { email: E2E_ADMIN.email, password: E2E_ADMIN.password, turnstileToken: TURNSTILE_TEST_TOKEN },
    })
    .its('body.challenge.token')
    .then((challengeToken) =>
      cy.task<string>('totp', E2E_ADMIN.totpKey).then((code) =>
        cy.request({ method: 'POST', url: '/api/v1/auth/login/2fa', body: { challengeToken, code } }),
      ),
    )
    .its('body.accessToken');
}

/** POST /admin/users: an account with no consent rows, so every legal document is pending for it. */
function createPendingAccount(token: string, account: Credentials): Cypress.Chainable<string> {
  return cy
    .request({
      method: 'POST',
      url: '/api/v1/admin/users',
      headers: { Authorization: `Bearer ${token}` },
      body: { email: account.email, displayName: 'Legal E2E', role: 'user', password: account.password },
    })
    .then((response) => {
      expect(response.status).to.eq(201);
      const id = response.body.id as string;
      createdIds.push(id);
      return id;
    });
}

/** Ticks one document's box by clicking its label (the native input sits under the decorative box, so it cannot be `check()`ed). */
function tick(slug: string): void {
  cy.dataCy(`legal-reaccept-check-${slug}-label`).click();
  cy.dataCy(`legal-reaccept-check-${slug}`).should('be.checked');
}

describe('legal re-acceptance (E2E, en)', () => {
  before(() => {
    adminToken().then((token) => {
      createPendingAccount(token, ACCEPT_ACCOUNT);
      createPendingAccount(token, LOGOUT_ACCOUNT);
    });
  });

  after(() => {
    if (createdIds.length === 0) return;
    adminToken().then((token) => {
      createdIds.forEach((id) => {
        cy.request({ method: 'DELETE', url: `/api/v1/admin/users/${id}`, headers: { Authorization: `Bearer ${token}` }, failOnStatusCode: false });
      });
    });
  });

  it('a changed document blocks the app until every box is ticked and Accept is sent', () => {
    cy.intercept('POST', '/api/v1/me/legal-acceptance').as('accept');

    signInThroughForm('en', ACCEPT_ACCOUNT);

    cy.dataCy('legal-reaccept-dialog').should('be.visible');
    cy.dataCy('legal-reaccept-dialog-title').should('be.visible');
    cy.dataCy('legal-reaccept-accept').should('be.disabled');
    tick('terms');
    tick('conduct');
    tick('content-licence');
    tick('privacy');
    cy.dataCy('legal-reaccept-accept').should('not.be.disabled').click();

    cy.wait('@accept').its('response.statusCode').should('eq', 204);
    cy.dataCy('legal-reaccept-dialog').should('not.exist');
    cy.dataCy('header-avatar').should('be.visible');
  });

  it('Log out from the dialog ends the session', () => {
    cy.intercept('POST', '/api/v1/auth/logout').as('logout');

    signInThroughForm('en', LOGOUT_ACCOUNT);

    cy.dataCy('legal-reaccept-dialog').should('be.visible');
    cy.dataCy('legal-reaccept-logout').click();

    cy.wait('@logout').its('response.statusCode').should('eq', 204);
    cy.dataCy('legal-reaccept-dialog').should('not.exist');
    cy.dataCy('header-avatar').should('not.exist');
  });
});
