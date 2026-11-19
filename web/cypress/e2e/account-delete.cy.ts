// Self-service account deletion (DELETE /api/v1/me, the "Delete account" section of the Privacy tab).
//
// The account is one this spec creates through the API, so no seeded account is deleted and the other specs keep theirs.
// It is confirmed through the pickup folder first (the same set-up the sign-up specs use), then signed in through the form.
//
//   1. the wrong password is refused in the dialog, and the account is still there
//   2. the right password deletes it: the browser lands on the home page, the login form refuses the account afterwards
//   3. an Admin does not see the section at all (the admin account is the seeded E2E admin: 2FA, no deletion)
import { enterCredentials, signInAsAdminThroughForm, signInThroughForm, TURNSTILE_TEST_TOKEN } from '../support/auth';
import { t } from '../support/i18n';
import { registerViaApi, confirmEmailViaApi, uniqueEmail, SIGNUP_PASSWORD, type RegisteredAccount } from '../support/signupFlow';

const WRONG_PASSWORD = 'Not-the-right-passw0rd!';
/** The lockout copy up to the countdown ("Too many attempts. Try again in ..."); the time itself is not asserted. */
const LOCKED_OUT_PREFIX = t('en', 'auth.errors.lockedOutCountdown', { time: '@@' }).split('@@')[0];

describe('Account deletion', { testIsolation: false, retries: 0 }, () => {
  let account: RegisteredAccount;

  before(() => {
    registerViaApi(uniqueEmail('delete')).then((created) => {
      account = created;
      confirmEmailViaApi(created.email);
    });
  });

  it('the account opens the Privacy tab and sees the Delete account section with a password field', () => {
    signInThroughForm('en', { email: account.email, password: account.password });
    cy.visit('/en/account?tab=privacy');

    cy.dataCy('account-delete-section').should('be.visible');
    cy.dataCy('account-delete').should('have.text', t('en', 'account.delete.button'));
    cy.dataCy('account-delete').click();
    cy.dataCy('account-delete-dialog').should('be.visible');
    cy.dataCy('account-delete-dialog').should('contain.text', t('en', 'account.delete.dialogTitle'));
    cy.dataCy('account-delete-loses').should('be.visible');
    cy.dataCy('account-delete-cancel').should('have.focus');
    cy.dataCy('account-delete-password').should('be.visible');
  });

  it('a wrong password is refused in the dialog; the dialog stays open and the account is still there', () => {
    cy.intercept({ method: 'DELETE', url: '**/api/v1/me' }).as('deleteMe');
    cy.dataCy('account-delete-password').type(WRONG_PASSWORD, { delay: 0 });
    cy.dataCy('account-delete-confirm').click();

    cy.wait('@deleteMe').its('response.statusCode').should('eq', 400);
    cy.dataCy('account-delete-password').should('have.attr', 'aria-invalid', 'true');
    cy.dataCy('account-delete-dialog').should('contain.text', t('en', 'account.delete.errors.wrongPassword'));
    cy.dataCy('account-delete-dialog').should('be.visible');

    cy.request({ url: '/api/v1/me', headers: { Authorization: `Bearer ${account.accessToken}` } }).its('status').should('eq', 200);
  });

  it('the right password deletes the account: the browser lands on the home page and the login is refused afterwards', () => {
    cy.intercept({ method: 'DELETE', url: '**/api/v1/me' }).as('deleteMeOk');
    cy.dataCy('account-delete-password').clear();
    cy.dataCy('account-delete-password').type(SIGNUP_PASSWORD, { delay: 0 });
    cy.dataCy('account-delete-confirm').click();

    cy.wait('@deleteMeOk').its('response.statusCode').should('eq', 204);
    cy.location('pathname').should('eq', '/en');
    cy.dataCy('account-delete-toast').should('contain.text', t('en', 'account.delete.done'));
    cy.dataCy('header-login').should('be.visible');

    // A soft-deleted account is locked until the longest throttle (LockoutEnd = MaxValue), so the API answers 429 `locked-out`
    // by design: the same answer as a throttled account, which does not reveal the deletion. The proof of refusal is the
    // problem type, the missing session and the login form that shows the lockout countdown.
    cy.request({
      method: 'POST',
      url: '/api/v1/auth/login',
      body: { email: account.email, password: account.password, turnstileToken: TURNSTILE_TEST_TOKEN },
      failOnStatusCode: false,
    }).then((response) => {
      expect(response.status, 'login of the deleted account').to.equal(429);
      expect(response.headers['retry-after'], 'Retry-After').to.be.a('string');
      const problem = typeof response.body === 'string' ? JSON.parse(response.body) : response.body;
      expect(problem.type, 'problem type').to.match(/\/locked-out$/);
      expect(problem.session, 'no session is issued').to.be.undefined;
    });

    cy.clearCookies();
    cy.visit('/en/login');
    enterCredentials(account.email, account.password);
    cy.dataCy('auth-login-countdown').should('be.visible').and('contain.text', LOCKED_OUT_PREFIX);
    cy.dataCy('auth-login-form').should('be.visible');
    cy.dataCy('header-avatar').should('not.exist');
  });

  it('an Admin does not see the Delete account section on the Privacy tab', () => {
    signInAsAdminThroughForm('en');
    cy.visit('/en/account?tab=privacy');

    cy.dataCy('account-privacy-tab').should('be.visible');
    cy.dataCy('account-delete-section').should('not.exist');
    cy.dataCy('account-delete').should('not.exist');
  });
});
