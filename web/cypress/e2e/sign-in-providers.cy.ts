// Sign in with Google, Facebook and Apple against the real API and database with the fake provider
// (Auth:External:Fake, on in both E2E environments): the test cookie `ff-fake-external` answers for the provider, and
// everything else (state, correlation cookie, callback, /complete, the web pages) is the production path. No mocks.
import { apiLogin, enterCredentials } from '../support/auth';
import { t } from '../support/i18n';
import {
  confirmEmailViaApi,
  fillProfileStep,
  nextStep,
  registerViaApi,
  tickAllConsents,
  uniqueEmail,
} from '../support/signupFlow';

interface Person {
  sub: string;
  email: string;
  name: string;
}

function person(prefix: string): Person {
  return { sub: `${prefix}-${Date.now()}-${Math.floor(Math.random() * 1_000_000)}`, email: uniqueEmail(prefix), name: 'Fake Person' };
}

/** What the fake provider answers at the next round-trip. */
function providerAnswers(who: Person, outcome: 'success' | 'cancel' = 'success'): void {
  cy.setCookie(
    'ff-fake-external',
    encodeURIComponent(JSON.stringify({ outcome, sub: who.sub, email: who.email, emailVerified: true, name: who.name })),
    { path: '/' },
  );
}

/** The wizard after the provider: no e-mail or password, the name prefilled. */
function finishSignUp(who: Person, provider: 'Google' | 'Apple'): void {
  cy.location('pathname').should('eq', '/en/signup');
  cy.dataCy('signup-external-note').should('have.text', t('en', 'auth.signup.signedInWith', { provider, email: who.email }));
  cy.dataCy('signup-email').should('not.exist');
  nextStep();
  cy.dataCy('signup-name').should('have.value', who.name);
  fillProfileStep(who.name);
  nextStep();
  nextStep();
  tickAllConsents();
  cy.dataCy('signup-submit').click();
  cy.location('pathname').should('eq', '/en/dashboard');
  cy.dataCy('header-avatar').should('be.visible');
}

function logOut(): void {
  cy.intercept('POST', '/api/v1/auth/logout').as('logout');
  cy.visit('/en/account');
  cy.dataCy('account-logout').click();
  cy.wait('@logout').its('response.statusCode').should('eq', 204);
}

/** The signed-in account's e-mail, read on the account page. */
function signedInAs(email: string): void {
  cy.visit('/en/account?tab=security');
  cy.dataCy('account-email-status').should('contain.text', email);
}

describe('Sign-in with a provider', () => {
  it('Google: sign-up through the wizard, then a later sign-in opens the same account', () => {
    const who = person('google');
    providerAnswers(who);
    cy.visit('/en/signup');
    cy.dataCy('signup-google').click();

    finishSignUp(who, 'Google');
    logOut();

    providerAnswers(who);
    cy.visit('/en/login');
    cy.dataCy('auth-login-google').click();

    cy.dataCy('header-avatar').should('be.visible');
    cy.dataCy('auth-login-form').should('not.exist');
    signedInAs(who.email);
  });

  it('Apple: sign-up and sign-in from the login page', () => {
    const who = person('apple');
    providerAnswers(who);
    cy.visit('/en/login');
    cy.dataCy('auth-login-apple').click();

    finishSignUp(who, 'Apple');
    logOut();

    providerAnswers(who);
    cy.visit('/en/login');
    cy.dataCy('auth-login-apple').click();

    cy.dataCy('header-avatar').should('be.visible');
    signedInAs(who.email);
  });

  it('cancelling at the provider comes back to /login with the message', () => {
    providerAnswers(person('cancel'), 'cancel');
    cy.visit('/fi/login');

    cy.dataCy('auth-login-facebook').click();

    cy.location('pathname').should('eq', '/fi/login');
    cy.dataCy('auth-login-error').should('have.text', t('fi', 'auth.externalErrors.externalFailed'));
    cy.location('search').should('eq', '');
    cy.dataCy('auth-login-form').should('be.visible');
  });

  it('a password account is told to use its password, connects Google, signs in with it and disconnects it', () => {
    registerViaApi().then((account) => {
      confirmEmailViaApi(account.email);
      const who: Person = { sub: `link-${account.userId}`, email: account.email, name: 'Fake Person' };

      providerAnswers(who);
      cy.visit('/en/login');
      cy.dataCy('auth-login-google').click();
      cy.dataCy('auth-login-error').should('have.text', t('en', 'auth.externalErrors.externalEmailExists'));

      enterCredentials(account.email, account.password);
      cy.dataCy('auth-login-form').should('not.exist');
      cy.visit('/en/account?tab=security');
      cy.dataCy('account-logins-google-state').should('have.text', t('en', 'account.security.logins.notConnected'));

      providerAnswers(who);
      cy.dataCy('account-logins-google-connect').click();
      cy.dataCy('account-logins-dialog-password').type(account.password);
      cy.dataCy('account-logins-dialog-confirm').click();

      cy.dataCy('account-logins-result').should('have.text', t('en', 'account.security.logins.linked', { provider: 'Google' }));
      cy.location('search').should('eq', '?tab=security');
      cy.dataCy('account-logins-google-state').should('have.text', t('en', 'account.security.logins.connected'));

      logOut();
      providerAnswers(who);
      cy.visit('/en/login');
      cy.dataCy('auth-login-google').click();
      cy.dataCy('header-avatar').should('be.visible');
      signedInAs(account.email);

      cy.dataCy('account-logins-google-disconnect').click();
      cy.dataCy('account-logins-dialog-password').type(account.password);
      cy.dataCy('account-logins-dialog-confirm').click();

      cy.dataCy('account-logins-toast').should('contain.text', t('en', 'account.security.logins.disconnected', { provider: 'Google' }));
      cy.dataCy('account-logins-google-state').should('have.text', t('en', 'account.security.logins.notConnected'));

      // The session stayed, and the account still signs in with its password only.
      apiLogin({ email: account.email, password: account.password }).then((token) => {
        cy.request({ url: '/api/v1/me', headers: { Authorization: `Bearer ${token}` } }).its('body.externalLogins').should('deep.equal', []);
      });
    });
  });
});
