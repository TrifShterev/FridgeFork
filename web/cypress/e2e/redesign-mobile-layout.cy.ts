// No horizontal scroll at 390 px on the redesigned pages: Fridge, Suggestions, Recipe, Shopping list and Planner.
import { E2E_PREMIUM, POTATO_EGG_RECIPE, SIX_PRODUCTS } from '../support/e2eData';
import { signInThroughForm } from '../support/auth';
import { expectNoHorizontalScroll } from '../support/head';
import { LANGS } from '../support/i18n';
import { freshAccount, visitWithAccountFridge } from '../support/shoppingListApi';

const WIDTH = 390;

describe('390 px: the page does not scroll sideways', () => {
  beforeEach(() => {
    cy.viewport(WIDTH, 844);
  });

  LANGS.forEach((lang) => {
    it(`/${lang}/fridge with six products`, () => {
      cy.visitWithFridge(`/${lang}/fridge`, lang, SIX_PRODUCTS);
      cy.dataCy('fridge-item').should('have.length.greaterThan', 0);
      expectNoHorizontalScroll(WIDTH);
    });

    it(`/${lang}/recipes (Suggestions) with six products`, () => {
      cy.visitWithFridge(`/${lang}/recipes`, lang, SIX_PRODUCTS);
      cy.dataCy('results-recipes-grid').should('be.visible');
      expectNoHorizontalScroll(WIDTH);
    });
  });

  it('a recipe page', () => {
    cy.visit(`/en/recipes/${POTATO_EGG_RECIPE.slug}`);
    cy.dataCy('recipe-page').should('be.visible');
    cy.dataCy('recipe-related-rail').should('exist');
    expectNoHorizontalScroll(WIDTH);
  });

  it('the landing page', () => {
    cy.visit('/en');
    cy.dataCy('landing').should('be.visible');
    expectNoHorizontalScroll(WIDTH);
  });

  it('the shopping list page and the planner (signed in)', () => {
    freshAccount(E2E_PREMIUM).then((token) => {
      signInThroughForm('en', E2E_PREMIUM);
      visitWithAccountFridge(token, '/en/shopping-list', 'en', SIX_PRODUCTS);
    });
    cy.dataCy('shopping-list-page').should('be.visible');
    expectNoHorizontalScroll(WIDTH);

    cy.visit('/en/dashboard?tab=planner');
    cy.dataCy('kitchen-planner-day-strip').should('be.visible');
    expectNoHorizontalScroll(WIDTH);
  });
});
