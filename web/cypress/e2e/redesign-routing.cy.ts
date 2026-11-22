// Kitchen redesign: what `/:lang` shows, the old-link redirects, the noindex rule for private routes, the minimal footer of
// the auth pages and one title + one description across client navigation.
import { E2E_USER, THREE_PRODUCTS } from '../support/e2eData';
import { freshAccount, visitWithAccountFridge } from '../support/shoppingListApi';
import { signInThroughForm } from '../support/auth';
import { expectIndexable, expectNoIndex, expectOneTitleAndDescription } from '../support/head';
import { LANGS, t } from '../support/i18n';

const SESSION_HINT_KEY = 'ff.session-hint.v1';

describe('/:lang: landing for a guest, Kitchen Home when signed in', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: a guest sees the landing page and no Kitchen Home`, () => {
      cy.visit(`/${lang}`);
      cy.dataCy('landing').should('be.visible');
      cy.dataCy('home-page').should('not.exist');
      cy.dataCy('tabbar').should('not.exist');
    });
  });

  it('a signed-in user sees Kitchen Home at /:lang, with the greeting and the four cards, and no landing', () => {
    signInThroughForm('en', E2E_USER);
    cy.visit('/en');

    cy.dataCy('home-page').should('be.visible');
    cy.dataCy('home-title').should('be.visible');
    cy.dataCy('home-cards').should('be.visible');
    ['fridge', 'planner', 'shopping', 'kitchen'].forEach((card) => {
      cy.dataCy(`home-card-${card}`).should('exist');
    });
    cy.dataCy('landing').should('not.exist');
  });

  it('desktop Home with an EMPTY fridge: the invitation (with its button) shows, never the loading skeleton rail', () => {
    cy.viewport(1280, 900);
    freshAccount(E2E_USER).then(() => {
      signInThroughForm('en', E2E_USER);
      cy.visit('/en');
      cy.dataCy('home-page').should('be.visible');
      cy.dataCy('home-invite').should('be.visible');
      cy.dataCy('home-invite-cta').should('be.visible').and('have.attr', 'href', '/en/fridge');
      cy.dataCy('home-rail-loading').should('not.exist');
      cy.dataCy('home-rail').should('not.exist');
    });
  });

  it('desktop Home with products in the fridge: the rail of recipes shows and the invitation does not', () => {
    cy.viewport(1280, 900);
    cy.intercept('POST', '/api/v1/suggestions', {
      statusCode: 200,
      body: {
        gate: 'recipes',
        productCount: 3,
        source: 'local',
        recipes: [1, 2, 3].map((n) => ({
          recipeId: `00000000-0000-0000-0000-00000000000${n}`,
          slug: `stub-${n}`,
          title: `Stub recipe ${n}`,
          language: 'en',
          origin: 'catalogue',
          course: 'main',
          cuisine: 'bulgarian',
          minutes: 20 + n * 5,
          difficulty: 'easy',
          coverage: 1,
          requiredCount: 3,
          matchedCount: 3,
          usedProductIds: [],
          missing: [],
          diets: [],
        })),
        menus: [],
        ignoredProductIds: [],
        hasMoreRecipes: false,
      },
    });
    freshAccount(E2E_USER).then((token) => {
      signInThroughForm('en', E2E_USER);
      visitWithAccountFridge(token, '/en', 'en', THREE_PRODUCTS);
      cy.dataCy('home-page').should('be.visible');
      cy.dataCy('home-rail').should('be.visible');
      cy.dataCy('home-rail-loading').should('not.exist');
      cy.dataCy('home-invite').should('not.exist');
    });
  });

  it('the sidebar "Kitchen" link of a signed-in user goes to Kitchen Home (/:lang)', () => {
    signInThroughForm('en', E2E_USER);
    cy.visit('/en/account');
    cy.dataCy('header-nav-dashboard').click();
    cy.location('pathname').should('eq', '/en');
    cy.dataCy('home-page').should('be.visible');
  });

  it('with the session hint set, /:lang shows the Kitchen skeleton while the session is restored, never the landing page', () => {
    signInThroughForm('en', E2E_USER);
    // Slow the silent refresh down, so the window in which the landing page used to flash is wide.
    cy.intercept({ method: 'POST', pathname: '/api/v1/auth/refresh' }, (req) => {
      req.on('response', (res) => {
        res.setDelay(2500);
      });
    }).as('refresh');
    cy.visit('/en');

    cy.dataCy('home-skeleton').should('be.visible');
    cy.dataCy('landing').should('not.exist');
    cy.wait('@refresh');
    cy.dataCy('home-page').should('be.visible');
    cy.dataCy('home-skeleton').should('not.exist');
    cy.dataCy('landing').should('not.exist');
  });

  it('a stale session hint (no valid cookie): the skeleton gives way to the landing page once the refresh fails', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/auth/refresh' }, {
      statusCode: 401,
      delay: 1500,
      headers: { 'content-type': 'application/problem+json' },
      body: { type: 'https://fridgefork.app/problems/unauthorized', title: 'Unauthorized', status: 401 },
    }).as('refresh');
    cy.visit('/en', {
      onBeforeLoad(win) {
        win.localStorage.setItem(SESSION_HINT_KEY, '1');
      },
    });

    cy.dataCy('home-skeleton').should('be.visible');
    cy.dataCy('landing').should('not.exist');
    cy.wait('@refresh');
    cy.dataCy('landing').should('be.visible');
    cy.dataCy('home-skeleton').should('not.exist');
  });
});

describe('Redirects and the new pages', () => {
  it('/dashboard#shopping-list redirects to /shopping-list', () => {
    signInThroughForm('en', E2E_USER);
    cy.visit('/en/dashboard#shopping-list');

    cy.location('pathname').should('eq', '/en/shopping-list');
    cy.dataCy('shopping-list-page').should('be.visible');
    cy.dataCy('dashboard-title').should('not.exist');
  });

  it('/fridge/snap renders the SnapMyFridge page inside the app', () => {
    signInThroughForm('en', E2E_USER);
    cy.visit('/en/fridge/snap');

    cy.dataCy('snap-page').should('be.visible');
    cy.dataCy('snap-page-title').should('be.visible').and('contain.text', t('en', 'snapPage.title'));
  });

  it('the fridge page no longer carries the inline SnapMyFridge card', () => {
    cy.visit('/en/fridge');
    cy.dataCy('fridge-page').should('be.visible');
    cy.dataCy('snap-page').should('not.exist');
    cy.dataCy('snap-title').should('not.exist');
  });
});

describe('noindex on private routes, open pages stay indexable', () => {
  const GUEST_NOINDEX = ['recipes', 'search', 'login', 'signup', 'forgot-password', 'no-such-page'] as const;
  GUEST_NOINDEX.forEach((route) => {
    it(`/en/${route} (guest): noindex,nofollow`, () => {
      cy.visit(`/en/${route}`);
      cy.get('[data-cy="main"], main').should('exist');
      expectNoIndex();
    });
  });

  ['dashboard', 'account', 'shopping-list', 'my-recipes', 'my-recipes/new', 'fridge/snap'].forEach((route) => {
    it(`/en/${route} (signed in): noindex,nofollow`, () => {
      signInThroughForm('en', E2E_USER);
      cy.visit(`/en/${route}`);
      cy.dataCy('header-avatar').should('be.visible');
      expectNoIndex();
    });
  });

  // The E2E web build is made with VITE_SEO_INDEXABLE=true (web/cypress/scripts/e2e-local.ps1): the launch configuration.
  it('/en/about is indexable', () => {
    cy.visit('/en/about');
    cy.dataCy('about-page').should('exist');
    expectIndexable();
  });

  it('/en/pro?gate=search: the canonical has no query', () => {
    cy.visit('/en/pro?gate=search&next=%2Fen%2Fsearch');
    cy.get('link[rel="canonical"]').should('have.length', 1).and('have.attr', 'href').and('match', /\/en\/pro$/);
  });

  LANGS.forEach((lang) => {
    it(`/${lang}/fridge: the document language follows the route`, () => {
      cy.visit(`/${lang}/fridge`);
      cy.get('html').should('have.attr', 'lang', lang);
    });
  });
});

describe('Auth pages have the minimal footer', () => {
  ['login', 'signup', 'forgot-password'].forEach((page) => {
    it(`/en/${page}: copyright, Terms, Privacy and Cookie settings, with no link columns and no social links`, () => {
      cy.visit(`/en/${page}`);
      cy.dataCy('footer').should('be.visible');
      cy.dataCy('footer-legal').should('be.visible');
      cy.dataCy('footer-legal-terms').should('exist');
      cy.dataCy('footer-legal-privacy').should('exist');
      cy.dataCy('footer-cookie-settings').should('exist');
      cy.dataCy('footer-nav').should('not.exist');
      cy.dataCy('footer-social').should('not.exist');
    });
  });


  it('other public pages keep the full footer', () => {
    cy.visit('/en/about');
    cy.dataCy('footer-nav').should('be.visible');
    cy.dataCy('footer-social').should('exist');
  });
});

describe('One title and one description, also after client navigation', () => {
  it('landing, a hub, a recipe and About, by links only', () => {
    cy.visit('/en');
    cy.dataCy('landing').should('be.visible');
    expectOneTitleAndDescription();

    cy.dataCy('footer-nav-cuisine').click();
    cy.dataCy('hub-cuisine-page').should('be.visible');
    expectOneTitleAndDescription();

    cy.dataCy('hub-recipe-link').first().click();
    cy.dataCy('recipe-page').should('be.visible');
    expectOneTitleAndDescription();

    cy.dataCy('footer-nav-about').click();
    cy.location('pathname').should('eq', '/en/about');
    expectOneTitleAndDescription();
  });
});
