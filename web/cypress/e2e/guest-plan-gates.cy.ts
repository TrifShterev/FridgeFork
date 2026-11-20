// Guests and the plan gates (plan rights rework): Search, a spin and printing send a guest to the plans page with the
// log-in banner and the reason (?gate=search|spin|print), and the banner's Log in button keeps where they came from
// (next). Search is the one gate that does not redirect: /search shows a guest a teaser (search-guest) whose button opens
// the plans page with the search reason. Not run in this change: the user runs E2E. No real AI or e-mail is involved.
import { SIX_PRODUCTS } from '../support/e2eData';
import { LANGS, t, type Lang } from '../support/i18n';

function expectPlansGate(lang: Lang, gate: 'search' | 'spin' | 'print') {
  cy.location('pathname').should('eq', `/${lang}/pro`);
  cy.location('search').should('contain', `gate=${gate}`);
  cy.dataCy('pro-gate').should('be.visible');
  cy.dataCy('pro-gate-title').should('have.text', t(lang, 'proGate.title'));
  cy.dataCy('pro-gate-body').should('have.text', t(lang, `proGate.reason.${gate}`));
}

/** A guest on /search stays there and sees the search teaser, not the results and not a redirect. */
function expectSearchTeaser(lang: Lang) {
  cy.location('pathname').should('eq', `/${lang}/search`);
  cy.dataCy('search-guest').should('be.visible');
  cy.dataCy('search-guest-pro').should('be.visible');
  cy.dataCy('search-filters').should('not.exist');
}

describe('Guest plan gates', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: the catalogue search shows a guest the teaser, whose button leads to the plans page with the log-in banner`, () => {
      cy.visit(`/${lang}/search`);

      expectSearchTeaser(lang);
      cy.dataCy('search-guest-pro').click();

      expectPlansGate(lang, 'search');
      cy.dataCy('pro-gate-login').should('have.attr', 'href').and('include', `/${lang}/`);
    });
  });

  it('the header has Search for a guest too: it opens the search teaser, which leads to the plans page', () => {
    cy.visit('/en/recipes');

    cy.dataCy('header-nav-search').should('be.visible').click();

    expectSearchTeaser('en');
    cy.dataCy('search-guest-pro').click();
    expectPlansGate('en', 'search');
  });

  it('a spin on the results page sends a guest to the plans page, and the round does not change', () => {
    cy.visitWithFridge('/en/recipes', 'en', SIX_PRODUCTS);

    cy.dataCy('results-spin-recipes').should('be.enabled').click();

    expectPlansGate('en', 'spin');
    cy.dataCy('results-rewind-recipes').should('not.exist');
  });

  it('Log in on the banner keeps the page the guest came from (next)', () => {
    cy.visit('/en/search');
    expectSearchTeaser('en');
    cy.dataCy('search-guest-pro').click();
    expectPlansGate('en', 'search');

    cy.dataCy('pro-gate-login')
      .invoke('attr', 'href')
      .then((href) => {
        const login = new URL(String(href), 'http://localhost');
        expect(login.pathname).to.eq('/en/login');
        expect(login.searchParams.get('next')).to.eq('/en/search');
      });
  });
});
