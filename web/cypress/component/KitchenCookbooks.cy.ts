/// <reference types="cypress" />
// My Kitchen cookbooks, component level: the picker that adds several recipes at once (what a cookbook already holds is not
// offered again; several can be chosen; a full cookbook stops the rest), and the "add to cookbook" dialog for one recipe or
// menu (choose a cookbook, append to its end; a target already in the chosen cookbook is not added twice). The one-step recipe
// flow (POST /me/cookbooks/recipe-entries) is in KitchenAddRecipeToCookbook.cy.ts. Requests are stubbed with cy.intercept and
// their bodies are asserted. Owner: qa-test.
import { createElement } from 'react';
import { AddToCookbookModal } from '../../src/features/kitchen/cookbooks/AddToCookbookModal';
import { CookbookPickerModal } from '../../src/features/kitchen/cookbooks/CookbookPickerModal';
import { KitchenTargetKind } from '../../src/api/generated/model/kitchenTargetKind';
import { PRO_USER, stubPlans } from '../support/accountFixtures';
import { cookbook, cookbookEntry, cookbookSummary, cookbooksResponse, dashboardWith, recipeCard, menusResponse } from '../support/kitchenFixtures';
import { endSession, mountConnected } from '../support/mountConnected';

const SOUP = recipeCard('r-soup', 'Tomato soup', 'starter');
const PASTA = recipeCard('r-pasta', 'Pasta pomodoro', 'main');
const CAKE = recipeCard('r-cake', 'Lemon cake', 'dessert');

/** The picker's own reads: the saved recipes and the menus (none), and the list of my recipes the picker also reads. */
function mountPicker(book: ReturnType<typeof cookbook>, saved = [SOUP, PASTA, CAKE]) {
  stubPlans();

  cy.intercept({ method: 'GET', pathname: '/api/v1/me/menus' }, { body: menusResponse() });
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/recipes' }, { body: { items: [], submissionsLast24h: 0, dailyLimit: 5 } });
  return mountConnected('en', createElement(CookbookPickerModal, { book, onClose: () => undefined }), { user: PRO_USER, dashboard: dashboardWith(saved) });
}

function stubUpdate(alias: string, id: string) {
  cy.intercept({ method: 'PUT', pathname: `/api/v1/me/cookbooks/${id}` }, (req) => {
    req.reply({ body: { ...cookbook(id, String(req.body.name), []), entries: [] } });
  }).as(alias);
}

afterEach(() => {
  endSession();
});

describe('Cookbook picker: adding several recipes at once', () => {
  it('does not offer what the cookbook already holds', () => {

    const book = cookbook('cb-1', 'Weeknights', [cookbookEntry(SOUP.recipeId)]);
    mountPicker(book);


    cy.dataCy('kitchen-cookbook-picker-list-item').should('have.length', 2);
    cy.dataCy('kitchen-cookbook-picker-list-list').should('not.contain.text', 'Tomato soup');
    cy.dataCy('kitchen-cookbook-picker-list-list').should('contain.text', 'Pasta pomodoro').and('contain.text', 'Lemon cake');
  });

  it('chooses several recipes, counts them, and sends the existing entries followed by the new ones', () => {

    stubUpdate('updateBook', 'cb-1');
    const book = cookbook('cb-1', 'Weeknights', [cookbookEntry(SOUP.recipeId)]);
    mountPicker(book);

    cy.dataCy('kitchen-cookbook-picker-submit').should('be.disabled');
    cy.dataCy('kitchen-cookbook-picker-list-item').eq(0).check();
    cy.dataCy('kitchen-cookbook-picker-list-item').eq(1).check();
    cy.dataCy('kitchen-cookbook-picker-count').should('contain.text', '2');
    cy.dataCy('kitchen-cookbook-picker-submit').click();

    cy.wait('@updateBook').its('request.body.entries').should('deep.equal', [
      { kind: KitchenTargetKind.recipe, id: SOUP.recipeId },
      { kind: KitchenTargetKind.recipe, id: PASTA.recipeId },
      { kind: KitchenTargetKind.recipe, id: CAKE.recipeId },
    ]);
  });

  it('a cookbook with room for one more stops the rest once one is chosen', () => {

    // 199 entries of 200: one more fits.
    const entries = Array.from({ length: 199 }, (_, index) => cookbookEntry(`filler-${index}`));
    const book = cookbook('cb-full', 'Almost full', entries);
    mountPicker(book);

    cy.dataCy('kitchen-cookbook-picker-list-item').should('have.length', 3).eq(0).check();
    cy.dataCy('kitchen-cookbook-picker-list-item').eq(1).should('be.disabled');
    cy.dataCy('kitchen-cookbook-picker-list-item').eq(2).should('be.disabled');
    cy.dataCy('kitchen-cookbook-picker-list-item').eq(0).should('not.be.disabled');
  });
});

describe('Add to cookbook: a menu into one of my cookbooks (appended through PUT)', () => {
  const target = { kind: KitchenTargetKind.customMenu, id: 'menu-1', title: 'Family dinner' };

  it('appends the menu to the end of the chosen cookbook and says so', () => {
    stubPlans();
    cy.intercept({ method: 'GET', pathname: '/api/v1/me/cookbooks' }, {
      body: cookbooksResponse([cookbookSummary('cb-1', 'Weeknights', 1), cookbookSummary('cb-2', 'Soups', 0)]),
    });
    cy.intercept({ method: 'GET', pathname: '/api/v1/me/cookbooks/cb-2' }, { body: cookbook('cb-2', 'Soups', []) });
    stubUpdate('updateBook', 'cb-2');
    const onClose = cy.stub().as('onClose');
    mountConnected('en', createElement(AddToCookbookModal, { target, onClose }), { user: PRO_USER });

    cy.dataCy('kitchen-add-to-cookbook-item').should('have.length', 2);
    cy.dataCy('kitchen-add-to-cookbook-new').should('not.exist');
    cy.dataCy('kitchen-add-to-cookbook-item').eq(1).check();
    cy.dataCy('kitchen-add-to-cookbook-submit').click();

    cy.wait('@updateBook').its('request.body.entries').should('deep.equal', [{ kind: KitchenTargetKind.customMenu, id: 'menu-1' }]);
    cy.dataCy('kitchen-cookbook-added-toast').should('contain.text', 'Soups');
    cy.get('@onClose').should('have.been.called');
  });

  it('a menu that the chosen cookbook already holds is not added twice', () => {
    stubPlans();
    cy.intercept({ method: 'GET', pathname: '/api/v1/me/cookbooks' }, {
      body: cookbooksResponse([cookbookSummary('cb-1', 'Weeknights', 1)]),
    });
    cy.intercept({ method: 'GET', pathname: '/api/v1/me/cookbooks/cb-1' }, {
      body: cookbook('cb-1', 'Weeknights', [{ kind: KitchenTargetKind.customMenu, id: 'menu-1', isAvailable: true, recipe: null, menu: null }]),
    });
    stubUpdate('updateBook', 'cb-1');
    const onClose = cy.stub().as('onClose');
    mountConnected('en', createElement(AddToCookbookModal, { target, onClose }), { user: PRO_USER });

    cy.dataCy('kitchen-add-to-cookbook-item').eq(0).check();
    cy.dataCy('kitchen-add-to-cookbook-submit').click();

    cy.dataCy('kitchen-cookbook-already-toast').should('exist');
    cy.get('@updateBook.all').should('have.length', 0);
    cy.get('@onClose').should('have.been.called');
  });

  it('with no cookbook yet, a menu has no create form (only recipes can start a cookbook) and nothing to submit', () => {
    stubPlans();
    cy.intercept({ method: 'GET', pathname: '/api/v1/me/cookbooks' }, { body: cookbooksResponse([]) });
    mountConnected('en', createElement(AddToCookbookModal, { target, onClose: () => undefined }), { user: PRO_USER });

    cy.dataCy('kitchen-add-to-cookbook-empty').should('be.visible');
    cy.dataCy('kitchen-add-to-cookbook-new-fields').should('not.exist');
    cy.dataCy('kitchen-add-to-cookbook-list').should('not.exist');
    cy.dataCy('kitchen-add-to-cookbook-submit').should('be.disabled');
  });
});
