// The spin show on Suggestions (redesign W3/W4a): bell → fork loader → Skip → the tickets, and a spin clicked before /me has
// loaded still runs. Signed in as the seeded Premium account (no spin limit), with its server fridge set through the API.
import { E2E_PREMIUM, SIX_PRODUCTS } from '../support/e2eData';
import { signInThroughForm } from '../support/auth';
import { freshAccount, visitWithAccountFridge } from '../support/shoppingListApi';

const RESULTS = '/en/recipes';

describe('Spin show (signed in)', () => {
  beforeEach(() => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/suggestions' }).as('suggestions');
  });

  it('the first set is on screen at once; bell → loader → Skip → grid → ticket link → the recipe page', () => {
    freshAccount(E2E_PREMIUM).then((token) => {
      signInThroughForm('en', E2E_PREMIUM);
      visitWithAccountFridge(token, RESULTS, 'en', SIX_PRODUCTS);
    });
    cy.dataCy('spin-hero').should('be.visible');
    cy.dataCy('results-recipes-grid').should('be.visible');
    cy.dataCy('spin-loader').should('not.exist');

    cy.dataCy('spin-bell').should('be.enabled').click();
    cy.dataCy('spin-loader').should('be.visible');
    cy.dataCy('spin-skip').should('be.visible').click();

    cy.dataCy('spin-loader').should('not.exist');
    cy.dataCy('results-recipes-grid').should('be.visible');
    cy.dataCy('results-recipe').should('have.length', 3);
    cy.dataCy('results-recipe-title').first().invoke('text').then((title) => {
      cy.dataCy('results-recipe-link').first().click();
      cy.location('pathname').should('match', /^\/en\/recipes\/[a-z0-9-]+$/);
      cy.dataCy('recipe-page').should('be.visible');
      cy.dataCy('recipe-title').should('have.text', title.trim());
    });
  });

  it('a spin clicked before /me has loaded is kept and runs once /me resolves', () => {
    freshAccount(E2E_PREMIUM).then((token) => {
      signInThroughForm('en', E2E_PREMIUM);
      // Slow /me down only for the page under test, after the session is up.
      cy.intercept({ method: 'GET', pathname: '/api/v1/me' }, (req) => {
        req.on('response', (res) => {
          res.setDelay(3000);
        });
      }).as('slowMe');
      visitWithAccountFridge(token, RESULTS, 'en', SIX_PRODUCTS);
    });
    cy.dataCy('spin-bell').should('be.visible').click();

    cy.wait('@slowMe');
    cy.dataCy('spin-loader').should('be.visible');
    cy.dataCy('spin-skip').click();
    cy.dataCy('results-recipes-grid').should('be.visible');
    cy.dataCy('results-recipe').should('have.length', 3);
    cy.dataCy('results-spin-account-failed-recipes').should('not.exist');
  });
});

describe('Spin as a guest', () => {
  it('the first set shows on the rail at once, with no show; the bell leads a guest to the plans page with the spin gate', () => {
    cy.visitWithFridge(RESULTS, 'en', SIX_PRODUCTS);

    cy.dataCy('results-recipes-grid').should('be.visible');
    cy.dataCy('spin-loader').should('not.exist');
    cy.dataCy('spin-printer').should('not.exist');
    cy.dataCy('spin-bell').click();

    cy.location('pathname').should('eq', '/en/pro');
    cy.location('search').should('contain', 'gate=spin');
  });
});
