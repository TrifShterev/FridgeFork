// Page-level visual baselines of the "Cooking time" feature (visual-regression-cypress skill), taken in the real app:
// the landing hero, the fridge panel, the results page with and without the time empty state (the suggestions answer is
// stubbed so the cards are deterministic), and both admin filter cards on a desktop and a phone viewport.
//
// Baselines live in cypress/e2e/__image_snapshots__ and depend on the OS font rendering: create or refresh them only
// on purpose, on the machine that CI uses for the visual specs:
//   npm --prefix web exec cypress -- run --e2e --spec cypress/e2e/visual-cooking-time.cy.ts --expose "pluginVisualRegressionUpdateImages=true"
import { E2E_ADMIN, THREE_PRODUCTS } from '../support/e2eData';
import { freezeAnimations } from '../support/freezeAnimations';

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  diffConfig: { includeAA: false },
} as const;

const DESKTOP = [1280, 1000] as const;
const PHONE = [390, 1800] as const;

type Bucket = 'any' | '15' | '30' | '60' | '120' | 'over120';

function pick(group: string, bucket: Bucket) {
  cy.dataCy(group).find(`[data-cy="cooking-time-option-${bucket}"]`).check({ force: true });
}

/** One fixed recipe card: no photo, no random data. */
const STUB_RECIPE = {
  recipeId: '00000000-0000-0000-0000-000000000001',
  slug: 'stub-soup',
  title: 'Stub soup',
  language: 'en',
  origin: 'catalogue',
  course: 'main',
  cuisine: 'bulgarian',
  minutes: 25,
  difficulty: 'easy',
  coverage: 1,
  requiredCount: 3,
  matchedCount: 3,
  usedProductIds: [],
  missing: [],
};

function stubSuggestions(recipes: unknown[]) {
  cy.intercept('POST', '/api/v1/suggestions', {
    statusCode: 200,
    body: { gate: 'recipes', productCount: 3, source: 'local', recipes, menus: [], ignoredProductIds: [] },
  }).as('suggest');
}

/**
 * Waits for web fonts (a snapshot must never catch a fallback face) and hides the sticky header, the phone tab bar and
 * the toast region: they would overlap the element being photographed (a toast such as "3 products from this browser
 * were added to your fridge" appears at sign-in and is transient, so it is not part of any baseline).
 * `visibility: hidden` keeps the layout unchanged.
 */
function fontsReady() {
  cy.document().its('fonts.status').should('eq', 'loaded');
  cy.document().then((doc) => {
    const style = doc.createElement('style');
    style.textContent = '[data-cy="header"], [data-cy="tabbar"], [data-cy="toast-region"] { visibility: hidden !important; }';
    doc.head.appendChild(style);
  });
}

describe('Cooking time: visual baselines (guest pages)', () => {
  it('the landing hero with the filter', () => {
    cy.viewport(...DESKTOP);
    cy.visit('/en');
    cy.dataCy('landing-cooking-time').find('input:checked').should('have.length', 1);
    fontsReady();

    // The hero is the first section of the landing page.
    freezeAnimations();
    cy.dataCy('landing').find('section').first().matchImage(MATCH);
  });

  it('the landing hero on a phone, with "Up to 30 min" chosen', () => {
    cy.viewport(...PHONE);
    cy.visit('/en', {
      onBeforeLoad(win) {
        win.localStorage.setItem('ff.cookingTime', JSON.stringify({ v: 1, data: '30' }));
      },
    });
    cy.dataCy('landing-cooking-time').find('[data-cy="cooking-time-option-30"]').should('be.checked');
    fontsReady();

    freezeAnimations();
    cy.dataCy('landing').find('section').first().matchImage(MATCH);
  });

  it('the fridge panel with three products and "Up to 30 min"', () => {
    cy.viewport(...DESKTOP);
    cy.visitWithFridge('/en/fridge', 'en', THREE_PRODUCTS);
    pick('fridge-cooking-time', '30');
    cy.dataCy('fridge-cooking-time').find('[data-cy="cooking-time-option-30"]').should('be.checked');
    fontsReady();

    cy.dataCy('fridge-panel').matchImage(MATCH);
  });

  it('results with a recipe, "Up to 1 hour" chosen', () => {
    stubSuggestions([STUB_RECIPE]);
    cy.viewport(...DESKTOP);
    cy.visitWithFridge('/en/recipes', 'en', THREE_PRODUCTS);
    cy.wait('@suggest');
    pick('results-cooking-time', '60');
    cy.wait('@suggest');
    cy.dataCy('results-recipe').should('have.length', 1);
    fontsReady();

    cy.dataCy('results-page').matchImage(MATCH);
  });

  it('results with the time empty state (Widen and Show any time)', () => {
    stubSuggestions([]);
    cy.viewport(...DESKTOP);
    cy.visitWithFridge('/en/recipes', 'en', THREE_PRODUCTS);
    cy.wait('@suggest');
    pick('results-cooking-time', '30');
    cy.dataCy('results-time-empty').should('be.visible');
    fontsReady();

    cy.dataCy('results-page').matchImage(MATCH);
  });

  it('results with the time empty state on a phone, "More than 2 hours" (no Widen button)', () => {
    stubSuggestions([]);
    cy.viewport(...PHONE);
    cy.visitWithFridge('/en/recipes', 'en', THREE_PRODUCTS);
    cy.wait('@suggest');
    pick('results-cooking-time', 'over120');
    cy.dataCy('results-time-empty').should('be.visible');
    cy.dataCy('results-time-widen').should('not.exist');
    fontsReady();

    cy.dataCy('results-page').matchImage(MATCH);
  });
});

describe('Cooking time: visual baselines (admin filter cards)', { testIsolation: false, retries: 0 }, () => {
  before(() => {
    cy.visit('/en/admin/recipes');
    cy.location('pathname').should('eq', '/en/login');
    cy.dataCy('auth-login-email').type(E2E_ADMIN.email);
    cy.dataCy('auth-login-password').type(E2E_ADMIN.password);
    cy.dataCy('auth-login-submit').click();
    cy.dataCy('auth-code-step').should('be.visible');
    cy.task<string>('totp', E2E_ADMIN.totpKey).then((code) => {
      cy.dataCy('auth-code-code').type(code);
    });
    cy.dataCy('auth-code-submit').click();
    cy.location('pathname').should('eq', '/en/admin/recipes');
    cy.dataCy('admin-recipes-filters').should('be.visible');
  });

  it('the recipe list filter card on a desktop', () => {
    cy.viewport(...DESKTOP);
    cy.dataCy('admin-recipes-filter-time').should('have.value', 'any');
    fontsReady();

    cy.dataCy('admin-recipes-filters').matchImage(MATCH);
  });

  it('the recipe list filter card on a phone', () => {
    cy.viewport(...PHONE);
    cy.dataCy('admin-recipes-filters').should('be.visible');
    fontsReady();

    cy.dataCy('admin-recipes-filters').matchImage(MATCH);
  });

  it('the review queue filter card on a desktop', () => {
    cy.viewport(...DESKTOP);
    cy.dataCy('admin-nav-review').click();
    cy.dataCy('admin-queue-filters').should('be.visible');
    cy.dataCy('admin-queue-filter-time').should('have.value', 'any');
    fontsReady();

    cy.dataCy('admin-queue-filters').matchImage(MATCH);
  });

  it('the review queue filter card on a phone', () => {
    cy.viewport(...PHONE);
    cy.dataCy('admin-queue-filters').should('be.visible');
    fontsReady();

    cy.dataCy('admin-queue-filters').matchImage(MATCH);
  });
});
