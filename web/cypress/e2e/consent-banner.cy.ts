// The analytics consent banner (W7a). Every other spec starts with `ff.consent` = denied (support/e2e.ts); this one opts out
// with cy.withConsentBanner(). No Google tag is loaded in any state: there is no analytics script, no `gtag`, no request.
import { LANGS, t } from '../support/i18n';

const STORAGE_KEY = 'ff.consent';

function storedConsent() {
  return cy.window().then((win) => win.localStorage.getItem(STORAGE_KEY));
}

function expectNoAnalytics() {
  cy.get('@analytics.all').should('have.length', 0);
  cy.window().its('gtag').should('be.undefined');
  // The default build has no GA id: the analytics module is a no-op, so not even the data layer exists (even after Accept).
  cy.window().its('dataLayer').should('be.undefined');
  cy.document().then((doc) => {
    expect(doc.querySelectorAll('script[src*="googletagmanager"], script[src*="google-analytics"]').length, 'analytics scripts').to.eq(0);
  });
}

describe('Consent banner', () => {
  beforeEach(() => {
    cy.withConsentBanner();
    cy.intercept({ hostname: /(googletagmanager|google-analytics|analytics\.google)\.com$/ }, { statusCode: 204, body: '' }).as('analytics');
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: shows on a first visit with Accept and Reject, in the page's language`, () => {
      cy.visit(`/${lang}`);

      cy.dataCy('consent-banner').should('be.visible');
      cy.dataCy('consent-title').should('have.text', t(lang, 'consent.title'));
      cy.dataCy('consent-accept').should('have.text', t(lang, 'consent.accept'));
      cy.dataCy('consent-reject').should('have.text', t(lang, 'consent.reject'));
      expectNoAnalytics();
    });
  });

  it('Accept stores "granted", hides the banner and the choice survives a reload; still no gtag', () => {
    cy.visit('/en');
    cy.dataCy('consent-accept').click();

    cy.dataCy('consent-banner').should('not.exist');
    storedConsent().should('eq', JSON.stringify({ v: 1, data: 'granted' }));
    cy.reload();
    cy.dataCy('landing').should('be.visible');
    cy.dataCy('consent-banner').should('not.exist');
    expectNoAnalytics();
  });

  it('Reject stores "denied", hides the banner and the choice survives a reload', () => {
    cy.visit('/en');
    cy.dataCy('consent-reject').click();

    cy.dataCy('consent-banner').should('not.exist');
    storedConsent().should('eq', JSON.stringify({ v: 1, data: 'denied' }));
    cy.reload();
    cy.dataCy('landing').should('be.visible');
    cy.dataCy('consent-banner').should('not.exist');
    expectNoAnalytics();
  });

  it('Cookie settings in the footer reopens the banner after a choice, and a new choice replaces the old one', () => {
    cy.visit('/en');
    cy.dataCy('consent-accept').click();
    cy.dataCy('consent-banner').should('not.exist');

    cy.dataCy('footer-cookie-settings').click();
    cy.dataCy('consent-banner').should('be.visible');
    cy.dataCy('consent-reject').click();

    cy.dataCy('consent-banner').should('not.exist');
    storedConsent().should('eq', JSON.stringify({ v: 1, data: 'denied' }));
    expectNoAnalytics();
  });

  it('the privacy link of the banner opens the privacy page', () => {
    cy.visit('/en');
    cy.dataCy('consent-more').click();
    cy.location('pathname').should('eq', '/en/privacy');
  });

  it('on a 390 px phone the banner sits above the tab bar of an app page and covers neither', () => {
    cy.viewport(390, 844);
    cy.visit('/en/fridge');

    cy.dataCy('consent-banner').should('be.visible');
    cy.dataCy('tabbar').should('be.visible');
    cy.dataCy('consent-banner').then(($banner) => {
      cy.dataCy('tabbar').then(($tabbar) => {
        expect($banner[0]!.getBoundingClientRect().bottom, 'banner bottom vs tab bar top').to.be.at.most($tabbar[0]!.getBoundingClientRect().top + 1);
      });
    });
  });
});

describe('Without the opt-out (the default of every spec)', () => {
  it('the global pre-seed keeps the banner away', () => {
    cy.visit('/en');
    cy.dataCy('landing').should('be.visible');
    cy.dataCy('consent-banner').should('not.exist');
  });
});
