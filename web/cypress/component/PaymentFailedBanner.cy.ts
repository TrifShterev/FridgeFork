// features/billing, the app-wide "your last payment failed" strip (decision E of 2026-12-15): shown by the shell banners when GET /me
// carries paymentFailedAt, never for a guest or when it is null; the link leads to the Plan tab (a user) or the company page (a company
// admin); Hide removes it for the rest of the browser session, also after a remount; it sits beside the e-mail-confirm strip.
// Stubbed network. Owner: qa-test.
import { createElement } from 'react';
import { ShellBanners } from '../../src/app/ShellBanners';
import { COMPANY_ADMIN_USER, COMPANY_MEMBER_USER } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t } from '../support/i18n';
import { endSession, mountConnected, USER } from '../support/mountConnected';

const DISMISS_KEY = 'ff.paymentFailedBanner.dismissed';
const FAILED_AT = '2026-12-14T10:00:00Z';

const FAILED_USER = { ...USER, paymentFailedAt: FAILED_AT };
const FAILED_COMPANY_ADMIN = { ...COMPANY_ADMIN_USER, paymentFailedAt: FAILED_AT };

beforeEach(() => {
  cy.window().then((win) => win.sessionStorage.removeItem(DISMISS_KEY));
});

afterEach(() => {
  endSession();
});

describe('Payment-failed banner: when it shows', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: a signed-in account with paymentFailedAt sees the strip, its text, the link and Hide`, () => {
      mountConnected(lang, createElement(ShellBanners), { user: FAILED_USER });

      dc('app-payment-failed-banner').should('be.visible').and('have.attr', 'role', 'status');
      dc('app-payment-failed-text').should('have.text', t(lang, 'paymentBanner.text'));
      dc('app-payment-failed-link').should('have.text', t(lang, 'paymentBanner.link'));
      dc('app-payment-failed-dismiss').should('have.text', t(lang, 'paymentBanner.dismiss'));
    });
  });

  it('paymentFailedAt null: no strip', () => {
    mountConnected('en', createElement(ShellBanners), { user: { ...USER, paymentFailedAt: null } });
    cy.wait('@getMe');

    dc('app-payment-failed-banner').should('not.exist');
  });

  it('paymentFailedAt missing from the answer: no strip', () => {
    mountConnected('en', createElement(ShellBanners), { user: USER });
    cy.wait('@getMe');

    dc('app-payment-failed-banner').should('not.exist');
  });

  it('a guest sees no strip and makes no account request', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/me' }).as('me');
    mountConnected('en', createElement(ShellBanners));

    dc('app-payment-failed-banner').should('not.exist');
    cy.get('@me.all').should('have.length', 0);
  });

  it('a company member whose account carries no failure sees no strip', () => {
    mountConnected('en', createElement(ShellBanners), { user: { ...COMPANY_MEMBER_USER, paymentFailedAt: null } });
    cy.wait('@getMe');

    dc('app-payment-failed-banner').should('not.exist');
  });
});

describe('Payment-failed banner: the link', () => {
  it('a user is sent to the Plan tab of the account', () => {
    mountConnected('en', createElement(ShellBanners), { user: FAILED_USER });

    dc('app-payment-failed-link').should('have.attr', 'href', '/en/account?tab=plan');
  });

  it('a company admin is sent to the company page', () => {
    mountConnected('en', createElement(ShellBanners), { user: FAILED_COMPANY_ADMIN });

    dc('app-payment-failed-link').should('have.attr', 'href', '/en/company');
  });

  it('the link follows the page language', () => {
    mountConnected('fi', createElement(ShellBanners), { user: FAILED_USER });

    dc('app-payment-failed-link').should('have.attr', 'href', '/fi/account?tab=plan');
  });
});

describe('Payment-failed banner: Hide', () => {
  it('hides the strip and keeps it hidden after a remount in the same session', () => {
    mountConnected('en', createElement(ShellBanners), { user: FAILED_USER });

    dc('app-payment-failed-dismiss').click();

    dc('app-payment-failed-banner').should('not.exist');
    cy.window().then((win) => expect(win.sessionStorage.getItem(DISMISS_KEY)).to.eq('1'));

    mountConnected('en', createElement(ShellBanners), { user: FAILED_USER });
    cy.wait('@getMe');

    dc('app-payment-failed-banner').should('not.exist');
  });

  it('a new session (storage cleared) shows it again', () => {
    mountConnected('en', createElement(ShellBanners), { user: FAILED_USER });
    dc('app-payment-failed-dismiss').click();
    dc('app-payment-failed-banner').should('not.exist');

    cy.window().then((win) => win.sessionStorage.removeItem(DISMISS_KEY));
    mountConnected('en', createElement(ShellBanners), { user: FAILED_USER });

    dc('app-payment-failed-banner').should('be.visible');
  });
});

describe('Payment-failed banner: beside the e-mail-confirm strip', () => {
  it('both strips show, and hiding one leaves the other', () => {
    mountConnected('en', createElement(ShellBanners), { user: { ...FAILED_USER, emailConfirmed: false } });

    dc('email-banner').should('be.visible');
    dc('app-payment-failed-banner').should('be.visible');

    dc('app-payment-failed-dismiss').click();

    dc('app-payment-failed-banner').should('not.exist');
    dc('email-banner').should('be.visible');
  });

  it('a confirmed e-mail shows the payment strip alone', () => {
    mountConnected('en', createElement(ShellBanners), { user: { ...FAILED_USER, emailConfirmed: true } });

    dc('app-payment-failed-banner').should('be.visible');
    dc('email-banner').should('not.exist');
  });
});
