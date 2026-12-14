// The spin counter of a Pro account ("N of 9 menu spins left"), in the real app. The bug it guards: the results page lost the
// rounds it had reached when it was remounted or reloaded, asked for rounds 1..n again (the server replays those for free) and
// the counter stuck. The rounds are now kept per owner in localStorage (features/results/spinRounds.ts).
//
// Each test registers its own Pro account (the 24 h spin ledger cannot be reset through the API). The small E2E catalogue
// has fewer than nine menu or recipe rounds, so the response flag "has more" is forced on: the server still charges every
// round (an empty round counts too), which is what the counter shows. Pro: 9 menu and 9 recipe spins per 24 hours.
import { signInThroughForm } from '../support/auth';
import { SIX_PRODUCTS, type ProductKey } from '../support/e2eData';
import { t } from '../support/i18n';
import { memberWithPlan, superAdminToken } from '../support/snapE2e';

type Section = 'recipes' | 'menus';

const RESULTS = '/en/recipes';
const LIMIT = 9;

/** Eight products: the seed has a second round of menus for them, so the menu spin is on at round 0. */
const EIGHT_PRODUCTS: readonly ProductKey[] = [...SIX_PRODUCTS, 'milk', 'rice'];

/** One alias per section and round, so a test waits for exactly the round it expects; the "has more" flags are forced on. */
function watchSpins() {
  cy.intercept({ method: 'POST', pathname: '/api/v1/suggestions' }, (req) => {
    const body = req.body as { recipeRound?: number; menuRound?: number };
    if ((body.recipeRound ?? 0) > 0) req.alias = `recipeRound${body.recipeRound}`;
    if ((body.menuRound ?? 0) > 0) req.alias = `menuRound${body.menuRound}`;
    // Round 0 (the page load) is left alone: rewriting it breaks when the page navigates under the request.
    if ((body.recipeRound ?? 0) === 0 && (body.menuRound ?? 0) === 0) return;
    req.continue((res) => {
      const payload = res.body as Record<string, unknown>;
      if (res.statusCode === 200 && payload) {
        payload.hasMoreMenus = true;
        payload.hasMoreRecipes = true;
      }
    });
  });
}

function openResults() {
  cy.intercept({ method: 'GET', pathname: '/api/v1/me' }).as('me');
  cy.visitWithFridge(RESULTS, 'en', EIGHT_PRODUCTS);
  cy.wait('@me').its('response.statusCode').should('eq', 200);
  cy.dataCy('header-avatar').should('be.visible');
}

function left(section: Section, count: number) {
  cy.dataCy(`results-${section}-quota-left`).should('contain.text', t('en', `spin.left.${section}`, { left: count, limit: LIMIT }));
}

function spin(section: Section, round: number) {
  cy.dataCy(`results-spin-${section}`).should('be.enabled').click();
  cy.wait(`@${section === 'menus' ? 'menu' : 'recipe'}Round${round}`).its('response.statusCode').should('eq', 200);
}

function spinTimes(section: Section, times: number) {
  for (let round = 1; round <= times; round++) {
    spin(section, round);
    left(section, LIMIT - round);
  }
}

/** Leaves the results page through the header (the page unmounts) and comes back with the browser's Back (it mounts again). */
function leaveAndComeBack() {
  cy.dataCy('header-nav-dashboard').click();
  cy.location('pathname').should('not.eq', RESULTS);
  cy.go('back');
  cy.location('pathname').should('eq', RESULTS);
}

describe('The spin counter of a Pro account', () => {
  beforeEach(() => {
    watchSpins();
    superAdminToken().then((token) => memberWithPlan(token, 'pro', 'spin-counter')).then((account) => {
      signInThroughForm('en', account);
    });
    openResults();
  });

  it('menus: nine spins count 8..0 of 9, then the spin is off and the wait line shows', () => {
    left('menus', LIMIT);
    spinTimes('menus', LIMIT);

    cy.dataCy('results-spin-menus').should('be.disabled');
    cy.dataCy('results-menus-quota').should('be.visible');
    left('menus', 0);
  });

  it('menus: after 4 spins, leaving the page and coming back keeps the rounds, and the next spin counts 4 left (no replay)', () => {
    spinTimes('menus', 4);

    leaveAndComeBack();
    cy.dataCy('results-spin-menus').should('be.enabled');
    left('menus', 5);

    spin('menus', 5);
    left('menus', 4);
  });

  it('menus: after 4 spins, a reload keeps the rounds, and the next spin counts 4 left', () => {
    spinTimes('menus', 4);

    cy.reload();
    cy.dataCy('header-avatar').should('be.visible');
    cy.dataCy('results-spin-menus').should('be.enabled');
    left('menus', 5);

    spin('menus', 5);
    left('menus', 4);
  });

  it('recipes: the same, kept short: 3 spins, a reload, one more spin counts 5 left', () => {
    spinTimes('recipes', 3);

    cy.reload();
    cy.dataCy('header-avatar').should('be.visible');
    cy.dataCy('results-spin-recipes').should('be.enabled');
    left('recipes', 6);

    spin('recipes', 4);
    left('recipes', 5);
    // The menu counter is its own: it is untouched.
    left('menus', LIMIT);
  });

  it('recipes: leaving the page and coming back keeps the rounds', () => {
    spinTimes('recipes', 2);

    leaveAndComeBack();
    left('recipes', 7);

    spin('recipes', 3);
    left('recipes', 6);
  });
});
