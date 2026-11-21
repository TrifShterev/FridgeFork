// "Spin the Fork!" on the results page and the kitchen (dashboard) greeting, in the real app. Not run in this change: the
// user runs E2E. RE-SEED BEFORE EACH RUN: the seed clears the spin ledger (SpinUses) of the E2E accounts, otherwise a Free
// account that already spent its one spin in the last 24 hours starts exhausted.
//
// The spin controls sit in their own centred row between each section heading and its cards, with one label per section
// ("Spin the Fork! Recipes" / "... Menus"). A guest who spins is sent to the plans page with the spin gate (?gate=spin).
// A Free account spins each section once in 24 hours; the next spin shows the wait line ("Upgrade for more spins or wait
// …") and the button is off. Rewind to a round already reached is free (it is charged or cached). Pro spins 5 times a day
// per section; Premium and Admin have no limit and no count. Signed-in specs use the seeded e2e accounts.
import { E2E_PREMIUM, E2E_USER, SIX_PRODUCTS, type ProductKey } from '../support/e2eData';
import { signInAsAdminThroughForm, signInThroughForm } from '../support/auth';
import { LANGS, t, type Lang } from '../support/i18n';
import { freshAccount } from '../support/shoppingListApi';
import { registerViaApi, uniqueEmail } from '../support/signupFlow';

type Section = 'recipes' | 'menus';

const SECTIONS: readonly Section[] = ['recipes', 'menus'];

/** Eight products: the seed has a second round of menus for them (six give three menus and no more). */
const EIGHT_PRODUCTS: readonly ProductKey[] = [...SIX_PRODUCTS, 'milk', 'rice'];

const RESULTS = (lang: Lang) => `/${lang}/recipes`;

/** Watches the suggestion requests: one alias per section and round, so a test waits for exactly the round it expects. */
function watchSpins() {
  cy.intercept({ method: 'POST', pathname: '/api/v1/suggestions' }, (req) => {
    const body = req.body as { recipeRound?: number; menuRound?: number };
    if ((body.recipeRound ?? 0) > 0) req.alias = `recipeRound${body.recipeRound}`;
    if ((body.menuRound ?? 0) > 0) req.alias = `menuRound${body.menuRound}`;
  });
}

describe('Spin the Fork! row on the results page (guest)', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: each section has its own label`, () => {
      cy.visitWithFridge(RESULTS(lang), lang, SIX_PRODUCTS);
      cy.dataCy('results-spin-recipes').should('have.text', t(lang, 'results.spinRecipes'));
      cy.dataCy('results-spin-menus').should('have.text', t(lang, 'results.spinMenus'));
    });
  });

  SECTIONS.forEach((section) => {
    it(`${section}: the controls row sits between the heading and the cards, centred, and not inside the heading row`, () => {
      cy.visitWithFridge(RESULTS('en'), 'en', SIX_PRODUCTS);
      cy.dataCy(`results-${section}`).within(() => {
        cy.get('h2').then(($heading) => {
          cy.dataCy(`results-spin-controls-${section}`).then(($controls) => {
            cy.get('ul').first().then(($grid) => {
              const heading = $heading[0]!.getBoundingClientRect();
              const controls = $controls[0]!.getBoundingClientRect();
              const grid = $grid[0]!.getBoundingClientRect();
              expect(heading.bottom, 'heading ends above the controls').to.be.at.most(controls.top + 1);
              expect(controls.bottom, 'controls end above the cards').to.be.at.most(grid.top + 1);
              expect($heading.parent()[0]!.contains($controls[0]!), 'controls are outside the heading row').to.eq(false);
              // The big button is centred over the grid.
              const button = $controls.find(`[data-cy="results-spin-${section}"]`)[0]!.getBoundingClientRect();
              const buttonCentre = button.left + button.width / 2;
              const gridCentre = grid.left + grid.width / 2;
              expect(Math.abs(buttonCentre - gridCentre), 'button centre vs grid centre (px)').to.be.at.most(3);
            });
          });
        });
      });
    });
  });

  it('on a 390 px phone the spin button fills the row and the page does not scroll sideways', () => {
    cy.viewport(390, 844);
    cy.visitWithFridge(RESULTS('en'), 'en', SIX_PRODUCTS);
    cy.dataCy('results-spin-recipes').should('be.visible').then(($button) => {
      const rect = $button[0]!.getBoundingClientRect();
      expect(rect.left, 'left edge on screen').to.be.at.least(0);
      expect(rect.right, 'right edge on screen').to.be.at.most(390);
      expect(rect.width, 'a wide tap target').to.be.greaterThan(220);
    });
    cy.document().then((doc) => {
      expect(doc.documentElement.scrollWidth, 'no horizontal scroll').to.be.at.most(390);
    });
  });

  SECTIONS.forEach((section) => {
    it(`${section}: a guest who spins goes to the plans page with the spin gate, and no further round is requested`, () => {
      let advanced = 0;
      cy.intercept({ method: 'POST', pathname: '/api/v1/suggestions' }, (req) => {
        const body = req.body as { recipeRound?: number; menuRound?: number };
        if ((body.recipeRound ?? 0) > 0 || (body.menuRound ?? 0) > 0) advanced += 1;
      });
      cy.visitWithFridge(RESULTS('en'), 'en', SIX_PRODUCTS);
      cy.dataCy(`results-spin-${section}`).should('be.enabled').click();
      cy.location('pathname').should('eq', '/en/pro');
      cy.location('search').should('contain', 'gate=spin');
      cy.dataCy('pro-gate').should('be.visible');
      cy.dataCy('save-gate').should('not.exist');
      cy.then(() => {
        expect(advanced, 'requests for a later round').to.eq(0);
      });
    });
  });
});

/** After a sign-in: opens the results with the fridge and waits until the account and its capabilities are loaded. */
function openResultsSignedIn(keys: readonly ProductKey[]) {
  cy.intercept({ method: 'GET', pathname: '/api/v1/me' }).as('me');
  cy.visitWithFridge(RESULTS('en'), 'en', keys);
  cy.wait('@me').its('response.statusCode').should('eq', 200);
  cy.dataCy('header-avatar').should('be.visible');
  cy.dataCy('results-guest-banner').should('not.exist');
}

describe('Spin the Fork! for a free account (a fresh Free account per test)', () => {
  beforeEach(() => {
    watchSpins();
    // The 24 h spin quota cannot be reset through the API, so it outlasts a test: one spin in the first test would leave
    // the next test's first spin blocked. Each test therefore gets its own new Free account (no products, no spins yet).
    registerViaApi(uniqueEmail('spin')).then((account) => {
      signInThroughForm('en', account);
    });
  });

  it('recipes: the first spin is free; the second shows the wait line and the button is off', () => {
    openResultsSignedIn(SIX_PRODUCTS);
    cy.dataCy('results-spin-recipes').should('be.enabled').click();
    cy.wait('@recipeRound1').its('response.statusCode').should('eq', 200);
    cy.dataCy('results-recipes-quota').should('be.visible').and('contain.text', t('en', 'quota.upgrade.spins'));
    cy.dataCy('results-recipes-quota-upgrade').should('have.attr', 'href', '/en/pro?plan=pro');
    cy.dataCy('results-spin-recipes').should('be.disabled');
    cy.dataCy('pro-upsell').should('not.exist');
  });

  it('recipes: Rewind to round 0 and spin again to the reached round stays free and is not refused', () => {
    openResultsSignedIn(SIX_PRODUCTS);
    cy.dataCy('results-spin-recipes').click();
    cy.wait('@recipeRound1');
    cy.dataCy('results-rewind-recipes').should('be.enabled').click();
    cy.dataCy('results-spin-recipes').should('be.enabled').click();
    // Round 1 was already reached in this scope, so the re-spin to it is free and needs no new request (it is cached).
    // Rewind is back, and round 1 is the highest reached round: the NEXT new round is the one the quota charges, so the
    // wait line shows and the spin is off again.
    cy.dataCy('results-rewind-recipes').should('be.visible');
    cy.dataCy('results-recipes-quota').should('be.visible');
    cy.dataCy('results-spin-recipes').should('be.disabled');
  });

  it('menus: the spin asks for round 1, Rewind appears, and Rewind goes back', () => {
    openResultsSignedIn(EIGHT_PRODUCTS);
    cy.dataCy('results-rewind-menus').should('not.exist');
    cy.dataCy('results-spin-menus').should('be.enabled').click();
    cy.wait('@menuRound1').its('response.statusCode').should('eq', 200);
    cy.dataCy('results-rewind-menus').should('be.visible').and('have.text', t('en', 'results.rewind'));
    cy.dataCy('results-rewind-recipes').should('not.exist');
    cy.dataCy('pro-upsell').should('not.exist');
    cy.dataCy('results-rewind-menus').click();
    cy.dataCy('results-rewind-menus').should('not.exist');
  });

  it('menus: with only six products the API has no more menus, so the spin is disabled and says why', () => {
    openResultsSignedIn(SIX_PRODUCTS);
    cy.dataCy('results-spin-menus').should('be.disabled');
    cy.dataCy('results-spin-hint').should('contain.text', t('en', 'results.spinExhausted'));
    cy.dataCy('results-rewind-menus').should('not.exist');
  });

  it('menus: after the one free menu spin the quota blocks the next, and Rewind to round 0 brings the spin back', () => {
    openResultsSignedIn(EIGHT_PRODUCTS);
    cy.dataCy('results-spin-menus').click();
    cy.wait('@menuRound1');
    cy.dataCy('results-menus-quota').should('be.visible');
    cy.dataCy('results-spin-menus').should('be.disabled');
    cy.dataCy('results-rewind-menus').should('be.enabled').click();
    cy.dataCy('results-spin-menus').should('be.enabled');
  });
});

describe('Spin the Fork! for Premium (no limit, no count)', () => {
  it('Premium spins as often as it likes and sees no count or wait line', () => {
    watchSpins();
    freshAccount(E2E_PREMIUM);
    signInThroughForm('en', E2E_PREMIUM);
    openResultsSignedIn(EIGHT_PRODUCTS);
    cy.dataCy('results-spin-recipes').click();
    cy.wait('@recipeRound1').its('response.statusCode').should('eq', 200);
    cy.dataCy('results-spin-recipes').should('be.enabled').click();
    cy.wait('@recipeRound2').its('response.statusCode').should('eq', 200);
    cy.dataCy('results-recipes-quota-left').should('not.exist');
    cy.dataCy('results-recipes-quota').should('not.exist');
  });
});

describe('Spin the Fork! for Pro and above (the seeded e2e admin)', () => {
  it('recipes: the spin asks for round 1 and advances; Rewind appears and goes back', { retries: 0 }, () => {
    watchSpins();
    signInAsAdminThroughForm('en');
    openResultsSignedIn(SIX_PRODUCTS);
    cy.dataCy('results-rewind-recipes').should('not.exist');
    cy.dataCy('results-spin-recipes').should('be.enabled').click();
    cy.wait('@recipeRound1').its('response.statusCode').should('eq', 200);
    cy.dataCy('pro-upsell').should('not.exist');
    cy.dataCy('results-rewind-recipes').should('be.visible');
    cy.dataCy('results-rewind-recipes').click();
    cy.dataCy('results-rewind-recipes').should('not.exist');
    cy.dataCy('results-recipe').should('have.length', 3);
  });
});

describe('The kitchen (dashboard) for the seeded e2e user', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: greets by name, and the navigation says "kitchen"`, () => {
      signInThroughForm(lang, E2E_USER);
      cy.visit(`/${lang}/dashboard`);
      cy.dataCy('dashboard-title').should('have.text', t(lang, 'dashboard.title', { name: 'E2E User' }));
      cy.dataCy('header-nav-dashboard').should('have.text', t(lang, 'nav.dashboard'));
    });
  });

  it('on a 390 px phone the More sheet lists "Kitchen" first and the More tab is current', () => {
    cy.viewport(390, 844);
    signInThroughForm('en', E2E_USER);
    cy.visit('/en/dashboard');
    cy.dataCy('tabbar-more').should('have.attr', 'aria-current', 'page').click();
    cy.dataCy('more-list').find('a').first().should('have.attr', 'data-cy', 'more-dashboard').and('have.attr', 'href', '/en/dashboard').and('have.text', t('en', 'nav.dashboard'));
  });

  it('the admin is greeted by the display name too', { retries: 0 }, () => {
    signInAsAdminThroughForm('en');
    cy.visit('/en/dashboard');
    cy.dataCy('dashboard-title').should('have.text', t('en', 'dashboard.title', { name: 'E2E Admin' }));
  });
});
