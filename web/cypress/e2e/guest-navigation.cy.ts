// Language prefixes, the language switcher, the 404 page, the "Coming soon" page while the site is closed,
// and the header/footer navigation a guest sees.
import { THREE_PRODUCTS } from '../support/e2eData';
import { stubFeatured } from '../support/featuredFixtures';
import { LANGS, t } from '../support/i18n';
import { stubPhotoLoads } from '../support/recipePhotos';

describe('Language prefixes and switcher', () => {
  it('/ → redirects to a language prefix', () => {
    cy.visit('/');

    cy.location('pathname').should('match', /^\/(bg|en|fi)$/);
    cy.dataCy('landing').should('be.visible');
  });

  it('an unprefixed path → /{language}/path', () => {
    cy.visit('/fridge');

    cy.location('pathname').should('match', /^\/(bg|en|fi)\/fridge$/);
    cy.dataCy('fridge-page').should('be.visible');
  });

  it('an upper-case prefix → the lower-case one', () => {
    cy.visit('/FI/fridge');

    cy.location('pathname').should('eq', '/fi/fridge');
  });

  LANGS.forEach((from) => {
    LANGS.filter((to) => to !== from).forEach((to) => {
      it(`/${from}/recipes/... → the header switcher goes to /${to} on the same page and translates it`, () => {
        cy.visit(`/${from}/fridge`);
        cy.dataCy('fridge-title').should('have.text', t(from, 'fridge.title'));

        cy.dataCy(`header-lang-${to}`).click();

        cy.location('pathname').should('eq', `/${to}/fridge`);
        cy.get('html').should('have.attr', 'lang', to);
        cy.dataCy('fridge-title').should('have.text', t(to, 'fridge.title'));
        cy.dataCy(`header-lang-${to}`).should('have.attr', 'aria-current', 'true');
      });
    });
  });

  it('switching language on a recipe keeps the recipe and its servings choice out of the URL', () => {
    cy.visit('/en/recipes/potatoes-eggs-cheese');
    cy.dataCy('recipe-title').should('have.text', 'Potatoes with eggs and cheese');

    cy.dataCy('header-lang-bg').click();

    cy.location('pathname').should('eq', '/bg/recipes/potatoes-eggs-cheese');
    cy.dataCy('recipe-title').should('have.text', 'Картофи с яйца и сирене');
  });

  it('the fridge survives a language switch', () => {
    cy.visit('/en/fridge');
    cy.addProducts('en', ['egg', 'potato', 'sirene']);

    cy.dataCy('header-lang-fi').click();

    cy.location('pathname').should('eq', '/fi/fridge');
    cy.dataCy('fridge-item').should('have.length', 3);
    cy.dataCy('fridge-count').should('have.text', t('fi', 'common.productCount', { count: 3 }));
  });

  it('the footer switcher on the landing page uses full language names', () => {
    cy.visit('/en');

    cy.dataCy('footer-lang-fi').should('have.text', t('en', 'language.fi')).click();

    cy.location('pathname').should('eq', '/fi');
  });
});

describe('Navigation', () => {
  it('desktop header → Fridge and Recipes links; Log in and Sign up for guests', () => {
    cy.visit('/en');

    cy.dataCy('header-nav').should('be.visible');
    cy.dataCy('header-nav-fridge').click();
    cy.location('pathname').should('eq', '/en/fridge');
    cy.dataCy('header-nav-recipes').click();
    cy.location('pathname').should('eq', '/en/recipes');
    cy.dataCy('header-login').should('have.attr', 'href', '/en/login');
    cy.dataCy('header-signup').should('have.attr', 'href', '/en/signup');
    cy.dataCy('header-logo').click();
    cy.location('pathname').should('eq', '/en');
  });

  it('a page that does not exist → the 404 page with a way home', () => {
    cy.visit('/en/no-such-page');

    cy.dataCy('not-found').should('be.visible');
    cy.dataCy('not-found-title').should('have.text', t('en', 'notFound.title'));
    cy.dataCy('not-found-home').click();
    cy.location('pathname').should('eq', '/en');
  });

  it('landing examples and the member plan call to action', () => {
    stubFeatured('featured');
    stubPhotoLoads();
    cy.visit('/bg');

    cy.wait('@featured');
    cy.dataCy('landing-example').should('have.length', 3);
    cy.dataCy('landing-signup').should('have.attr', 'href', '/bg/signup');
    cy.dataCy('landing-guest').should('be.visible');
    cy.dataCy('landing-member').should('be.visible');
  });
});

describe('While the site is closed', () => {
  beforeEach(() => {
    // The pre-launch environment answers isPublic=false; only the account pages stay open.
    cy.intercept('GET', '/api/v1/site-status', { body: { isPublic: false, catalogueReady: true } }).as('siteStatus');
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: every page shows Coming soon, with a team log in link`, () => {
      cy.visit(`/${lang}`);
      cy.wait('@siteStatus');

      cy.dataCy('coming-soon').should('be.visible');
      cy.dataCy('coming-soon-title').should('have.text', t(lang, 'comingSoon.title'));
      cy.dataCy('landing').should('not.exist');
      cy.dataCy('coming-soon-login').should('have.attr', 'href', `/${lang}/login`);
    });
  });

  it('the fridge and recipe pages are closed too, the login page is not', () => {
    cy.visit('/en/fridge');
    cy.dataCy('coming-soon').should('be.visible');
    cy.dataCy('fridge-page').should('not.exist');

    cy.visit('/en/recipes/potatoes-eggs-cheese');
    cy.dataCy('coming-soon').should('be.visible');

    cy.visit('/en/login');
    cy.dataCy('coming-soon').should('not.exist');
  });

  it('Team log in → the login route, no Coming soon page', () => {
    cy.visit('/en');

    cy.dataCy('coming-soon-login').click();

    cy.location('pathname').should('eq', '/en/login');
    cy.dataCy('coming-soon').should('not.exist');
  });
});

describe('When the API cannot answer the suggestions request', () => {
  const problem = (status: number, slug: string, title: string) => ({
    statusCode: status,
    headers: { 'content-type': 'application/problem+json', 'retry-after': '1' },
    body: { type: `https://fridgefork.app/problems/${slug}`, title, status, traceId: 'e2e' },
  });

  it('a 403 prelaunch answer → the Coming soon page, not a blank page', () => {
    cy.intercept('POST', '/api/v1/suggestions', problem(403, 'prelaunch', 'Not open yet')).as('suggestions');

    cy.visitWithFridge('/en/recipes', 'en', THREE_PRODUCTS);
    cy.wait('@suggestions');

    cy.dataCy('coming-soon').should('be.visible');
    cy.dataCy('results-recipe').should('not.exist');
  });

  it('503 catalogue-not-ready (the API is still loading) → the page retries by itself and then shows the recipes', () => {
    cy.intercept({ method: 'POST', url: '/api/v1/suggestions', times: 1 }, problem(503, 'catalogue-not-ready', 'Catalogue loading')).as('notReady');

    cy.visitWithFridge('/en/recipes', 'en', THREE_PRODUCTS);
    cy.wait('@notReady');

    cy.dataCy('results-recipe', { timeout: 15000 }).should('have.length', 3);
    cy.dataCy('query-error').should('not.exist');
  });

  it('server errors → an error view; Try again fetches the recipes', () => {
    // Three failures use up the automatic retries; the fourth request goes to the real API.
    cy.intercept({ method: 'POST', url: '/api/v1/suggestions', times: 3 }, problem(500, 'server-error', 'Server error')).as('broken');

    cy.visitWithFridge('/en/recipes', 'en', THREE_PRODUCTS);

    cy.dataCy('query-error', { timeout: 15000 }).should('be.visible');
    cy.dataCy('query-error-message').should('have.text', t('en', 'errors.generic'));
    cy.dataCy('query-error-home').should('have.attr', 'href', '/en');
    cy.dataCy('query-error-retry').click();
    cy.dataCy('results-recipe').should('have.length', 3);
  });

  it('429 → says the limit is reached', () => {
    cy.intercept('POST', '/api/v1/suggestions', problem(429, 'too-many-requests', 'Slow down')).as('limited');

    cy.visitWithFridge('/en/recipes', 'en', THREE_PRODUCTS);

    cy.dataCy('query-error-message').should('have.text', t('en', 'errors.rateLimited'));
  });
});
