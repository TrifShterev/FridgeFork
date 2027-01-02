// No horizontal scroll at 390 px on the redesigned pages: Fridge, Suggestions, Recipe, Shopping list and Planner. On the
// narrowest phones (320 px) the whole public header stays on the screen in every language.
import { E2E_PREMIUM, POTATO_EGG_RECIPE, SIX_PRODUCTS } from '../support/e2eData';
import { signInThroughForm } from '../support/auth';
import { expectNoHorizontalScroll } from '../support/head';
import { LANGS } from '../support/i18n';
import { freshAccount, visitWithAccountFridge } from '../support/shoppingListApi';

const WIDTH = 390;
const NARROWEST = 320;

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

describe('320 px: the public header fits', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: the logo, Log in and the menu button are on the screen, side by side`, () => {
      cy.viewport(NARROWEST, 700);
      cy.visit(`/${lang}`);
      cy.dataCy('landing').should('be.visible');
      cy.document().its('fonts.status').should('eq', 'loaded');

      cy.dataCy('header').then(($header) => {
        const boxes = ['header-logo', 'header-login', 'public-menu-open'].map((name) => {
          const element = $header.find(`[data-cy="${name}"]`)[0];
          if (!element) throw new Error(`${name} is missing`);
          return { name, box: element.getBoundingClientRect() };
        });
        let previousEnd = 0;
        boxes.forEach(({ name, box }) => {
          expect(box.width, `${name} is shown`).to.be.greaterThan(0);
          expect(box.left, `${name} starts after the item before it`).to.be.at.least(previousEnd);
          expect(box.right, `${name} ends on the screen`).to.be.at.most(NARROWEST);
          previousEnd = box.right;
        });
      });
      expectNoHorizontalScroll(NARROWEST);
    });
  });
});
