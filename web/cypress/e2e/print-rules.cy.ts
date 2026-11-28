// Printing a recipe follows the plan (plan rights rework): a Free account's Print button opens the Pro upsell; a Pro
// account prints saved recipes only (an unsaved one opens the upsell); Premium and Admin print any recipe. Each account
// starts from a fresh set (its saves are removed), so the saved and unsaved cases do not depend on earlier runs.
// Not run in this change: the user runs E2E. Re-seed before the run (the seed clears the SpinUses of the E2E accounts).
import { E2E_PREMIUM, E2E_PRO, E2E_USER, SIX_PRODUCTS } from '../support/e2eData';
import { signInAsAdminThroughForm, signInThroughForm, type Credentials } from '../support/auth';
import { freshAccount, saveRecipes, visitWithAccountFridge } from '../support/shoppingListApi';

/**
 * Replaces window.print with a stub. The Print button calls the native print dialog, which blocks the Electron renderer
 * (and so the whole run) until it is closed; the rule under test is whether the button prints, which the stub records.
 */
function stubPrint(): void {
  cy.window().then((win) => {
    cy.stub(win, 'print').as('print');
  });
}

/** Opens the results for the six products signed in, opens the first recipe, and yields its slug. */
function openFirstRecipe(token: string): Cypress.Chainable<string> {
  visitWithAccountFridge(token, '/en/recipes', 'en', SIX_PRODUCTS);
  cy.dataCy('results-recipe').first().find('a').first().invoke('attr', 'href').then((href) => {
    cy.wrap(String(href).split('/').pop() ?? '').as('slug');
  });
  return cy.get<string>('@slug').then((slug) => {
    cy.visit(`/en/recipes/${slug}`);
    cy.dataCy('recipe-print').should('be.visible');
    stubPrint();
    return cy.wrap(slug);
  });
}

/** A signed-in session of the account with a fresh set (no saves, the six products on the fridge). */
function signedInFresh(account: Credentials): Cypress.Chainable<string> {
  return freshAccount(account).then((token) => {
    signInThroughForm('en', account);
    return cy.wrap(token);
  });
}

describe('Print rules for a Free account', () => {
  it('the Print button stays visible and opens the Pro upsell instead of printing', () => {
    signedInFresh(E2E_USER).then((token) => {
      openFirstRecipe(token);
      cy.dataCy('recipe-print').click();
      cy.dataCy('pro-upsell').should('be.visible');
      cy.get('@print.all').should('have.length', 0);
      cy.dataCy('pro-upsell-link')
        .invoke('attr', 'href')
        .then((href) => {
          const target = new URL(String(href), 'http://localhost');
          expect(target.pathname).to.eq('/en/pro');
          expect(target.searchParams.get('plan')).to.eq('pro');
        });
    });
  });
});

describe('Print rules for a Pro account (saved recipes only)', () => {
  it('an unsaved recipe opens the upsell; once saved, the same recipe prints with no upsell', () => {
    signedInFresh(E2E_PRO).then((token) => {
      openFirstRecipe(token).then((slug) => {
        cy.dataCy('recipe-print').click();
        cy.dataCy('pro-upsell').should('be.visible');
        cy.dataCy('pro-upsell-dismiss').click();

        saveRecipes(token, [slug]);
        cy.reload();
        stubPrint();
        // Print decides from the saved list, which arrives after the page: click only once the page knows the recipe is saved.
        cy.dataCy('recipe-save').should('have.attr', 'aria-pressed', 'true');
        cy.dataCy('recipe-print').should('be.visible').click();
        cy.dataCy('pro-upsell').should('not.exist');
        cy.get('@print').should('have.been.calledOnce');
      });
    });
  });
});

describe('Print rules for a Premium account (any recipe)', () => {
  it('an unsaved recipe prints with no upsell', () => {
    signedInFresh(E2E_PREMIUM).then((token) => {
      openFirstRecipe(token);
      cy.dataCy('recipe-print').click();
      cy.dataCy('pro-upsell').should('not.exist');
      cy.get('@print').should('have.been.calledOnce');
    });
  });
});

describe('Print rules for an Admin account (every recipe)', () => {
  it('Print on a recipe does not show the upsell', () => {
    signInAsAdminThroughForm('en');
    cy.visitWithFridge('/en/recipes', 'en', SIX_PRODUCTS);
    // The card's own link opens the recipe (a click on the card body does not navigate).
    cy.dataCy('results-recipe-link').first().click();
    cy.dataCy('recipe-print').should('be.visible');
    stubPrint();
    cy.dataCy('recipe-print').click();
    cy.dataCy('pro-upsell').should('not.exist');
    cy.get('@print').should('have.been.calledOnce');
  });
});

