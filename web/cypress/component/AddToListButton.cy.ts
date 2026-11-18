// features/shoppingList/AddToListButton in missing mode (a recipe card, a menu card, "Add all missing"): it reads "On your
// list" only when EVERY recipe in recipeIds already has an item on the list sourced from it. A menu with two of its three
// courses listed still offers the add. The list is stubbed (cy.intercept) and the add goes to the stub save gate, so
// nothing reaches a server. Owner: qa-test.
import { createElement } from 'react';
import { AddToListButton, type AddToListButtonProps } from '../../src/features/shoppingList/AddToListButton';
import { LANGS, t } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';
import { item, listOf, source, toTaste } from '../support/shoppingListFixtures';
import { ProductCategory } from '../../src/api/generated/model/productCategory';

const MENU_COURSES = ['r-starter', 'r-main', 'r-dessert'];
const BUTTON = 'menu-card-add-to-list';

function menuButton(props: Partial<AddToListButtonProps> = {}) {
  return createElement(AddToListButton, {
    recipeIds: MENU_COURSES,
    title: 'Bulgarian menu',
    'data-cy': BUTTON,
    ...props,
  });
}

/** An item on the list that the given recipes are the sources of (one product per recipe, as the server adds them). */
function sourcedBy(recipeIds: readonly string[]) {
  return recipeIds.map((recipeId, index) =>
    item(`p-${recipeId}-${index}`, `Product ${index}`, ProductCategory.pantry, { sources: [source(recipeId, recipeId, toTaste)] }),
  );
}

describe('AddToListButton (missing mode): "On your list" needs every recipe to be listed', () => {
  afterEach(endSession);

  it('an empty list → the add button, and no "On your list" link', () => {
    mountConnected('en', menuButton(), { list: listOf([]) });

    cy.dataCy(BUTTON).should('contain.text', t('en', 'shoppingList.addMissingToList'));
    cy.dataCy(`${BUTTON}-on-list`).should('not.exist');
  });

  it('two of the three courses are sourced → still the add button (a menu is not "On your list" yet)', () => {
    mountConnected('en', menuButton(), { list: listOf(sourcedBy(['r-starter', 'r-main'])) });

    cy.dataCy(BUTTON).should('contain.text', t('en', 'shoppingList.addMissingToList'));
    cy.dataCy(`${BUTTON}-on-list`).should('not.exist');
  });

  it('a course sourced from ANOTHER recipe does not count towards this menu', () => {
    mountConnected('en', menuButton(), { list: listOf(sourcedBy(['r-starter', 'r-main', 'r-other'])) });

    cy.dataCy(BUTTON).should('contain.text', t('en', 'shoppingList.addMissingToList'));
    cy.dataCy(`${BUTTON}-on-list`).should('not.exist');
  });

  it('all three courses are sourced → "On your list", a link to the shopping list, and no add button', () => {
    mountConnected('en', menuButton(), { list: listOf(sourcedBy(MENU_COURSES)) });

    cy.dataCy(`${BUTTON}-on-list`)
      .should('have.text', t('en', 'shoppingList.onList'))
      .and('have.attr', 'href', '/en/dashboard#shopping-list');
    cy.dataCy(BUTTON).should('not.exist');
  });

  it('a recipe card (one recipe) is "On your list" as soon as that recipe is sourced', () => {
    mountConnected('en', menuButton({ recipeIds: ['r-starter'], 'data-cy': 'results-recipe-add-to-list' }), {
      list: listOf(sourcedBy(['r-starter'])),
    });

    cy.dataCy('results-recipe-add-to-list-on-list').should('have.text', t('en', 'shoppingList.onList'));
  });

  it('the add names the recipes only (missing mode: no product list, no servings) and the server decides the products', () => {
    mountConnected('en', menuButton(), { list: listOf(sourcedBy(['r-starter'])) });

    cy.dataCy(BUTTON).should('contain.text', t('en', 'shoppingList.addMissingToList')).click();

    cy.get('@requestAddToList').should('have.been.calledOnce');
    cy.get('@requestAddToList')
      .its('firstCall.args.0')
      .should('deep.equal', { recipeIds: MENU_COURSES });
  });

  LANGS.forEach((lang) => {
    it(`${lang}: the "On your list" link is localized`, () => {
      mountConnected(lang, menuButton(), { list: listOf(sourcedBy(MENU_COURSES)) });

      cy.dataCy(`${BUTTON}-on-list`).should('have.text', t(lang, 'shoppingList.onList'));
    });
  });
});
