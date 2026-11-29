/// <reference types="cypress" />
// "Add to cookbook" for a recipe, component level: the one-step endpoint POST /me/cookbooks/recipe-entries (the recipe is
// saved on the way, a cookbook can be created in the same call). No cookbook yet: the new-cookbook fields show at once and
// the button says "Create and add". With cookbooks: a "New cookbook" radio sits after them (hidden at the plan's cookbook
// cap, where a limit upsell shows instead). The name is required (trimmed), capped at 80 characters, the description at
// 300. The answers: added toast, "already in" toast (no cookbook changes), 409 saved-limit-reached of kind recipe opens the
// saved-recipes upsell, of kind cookbook (or a 403) the cookbooks upsell. Requests are stubbed and their bodies asserted.
// Owner: qa-test.
import { createElement } from 'react';
import { KitchenTargetKind } from '../../src/api/generated/model/kitchenTargetKind';
import { AddToCookbookModal } from '../../src/features/kitchen/cookbooks/AddToCookbookModal';
import { PRO_USER, problemResponse, stubPlans } from '../support/accountFixtures';
import { cookbookSummary, cookbooksResponse } from '../support/kitchenFixtures';
import { endSession, mountConnected } from '../support/mountConnected';

const TARGET = { kind: KitchenTargetKind.recipe, id: 'r-pasta', title: 'Pasta pomodoro' };
const URL = '/api/v1/me/cookbooks/recipe-entries';

function stubBooks(books = [cookbookSummary('cb-1', 'Weeknights', 1), cookbookSummary('cb-2', 'Soups', 0)], limit: number | null = 2) {
  stubPlans();
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/cookbooks' }, { body: cookbooksResponse(books, limit) });
}

function stubAdd(body: Record<string, unknown>, statusCode = 200) {
  cy.intercept({ method: 'POST', pathname: URL }, { statusCode, body }).as('addRecipe');
}

function mountModal() {
  return mountConnected('en', createElement(AddToCookbookModal, { target: TARGET, onClose: cy.stub().as('onClose') }), { user: PRO_USER });
}

afterEach(() => {
  endSession();
});

describe('Add a recipe to a cookbook: with no cookbook yet', () => {
  it('shows the new-cookbook fields at once and the button says Create and add', () => {
    stubBooks([], 2);
    mountModal();

    cy.dataCy('kitchen-add-to-cookbook-empty').should('be.visible');
    cy.dataCy('kitchen-add-to-cookbook-new-fields').should('be.visible');
    cy.dataCy('kitchen-add-to-cookbook-list').should('not.exist');
    cy.dataCy('kitchen-add-to-cookbook-new').should('not.exist');
    cy.dataCy('kitchen-add-to-cookbook-submit').should('contain.text', 'Create and add').and('be.disabled');
  });

  it('the name is required: blank or spaces keep the button off, a name enables it', () => {
    stubBooks([], 2);
    mountModal();

    cy.dataCy('kitchen-add-to-cookbook-new-name').type('   ');
    cy.dataCy('kitchen-add-to-cookbook-submit').should('be.disabled');
    cy.dataCy('kitchen-add-to-cookbook-new-name').clear().type('Sunday');
    cy.dataCy('kitchen-add-to-cookbook-submit').should('not.be.disabled');
  });

  it('limits the name to 80 and the description to 300 characters', () => {
    stubBooks([], 2);
    mountModal();

    cy.dataCy('kitchen-add-to-cookbook-new-name').should('have.attr', 'maxlength', '80');
    cy.dataCy('kitchen-add-to-cookbook-new-description').should('have.attr', 'maxlength', '300');
  });

  it('creates and adds in one request: the trimmed name, no description when blank, a toast, and the dialog closes', () => {
    stubBooks([], 2);
    stubAdd({ cookbookId: 'cb-new', cookbookName: 'Sunday', alreadyInCookbook: false, savedNow: true }, 201);
    mountModal();

    cy.dataCy('kitchen-add-to-cookbook-new-name').type('  Sunday  ');
    cy.dataCy('kitchen-add-to-cookbook-submit').click();

    cy.wait('@addRecipe').its('request.body').should('deep.equal', { recipeId: 'r-pasta', newCookbook: { name: 'Sunday' } });
    cy.dataCy('kitchen-cookbook-added-toast').should('contain.text', 'Sunday');
    cy.get('@onClose').should('have.been.called');
  });

  it('sends the description when one is typed', () => {
    stubBooks([], 2);
    stubAdd({ cookbookId: 'cb-new', cookbookName: 'Sunday', alreadyInCookbook: false, savedNow: false }, 201);
    mountModal();

    cy.dataCy('kitchen-add-to-cookbook-new-name').type('Sunday');
    cy.dataCy('kitchen-add-to-cookbook-new-description').type('Slow food');
    cy.dataCy('kitchen-add-to-cookbook-submit').click();

    cy.wait('@addRecipe').its('request.body.newCookbook').should('deep.equal', { name: 'Sunday', description: 'Slow food' });
  });
});

describe('Add a recipe to a cookbook: with cookbooks', () => {
  it('lists them with a New cookbook option after them, and the fields stay hidden until it is chosen', () => {
    stubBooks();
    mountConnected('en', createElement(AddToCookbookModal, { target: TARGET, onClose: () => undefined }), {
      user: { ...PRO_USER, capabilities: { ...PRO_USER.capabilities, cookbookLimit: 3 } },
    });

    cy.dataCy('kitchen-add-to-cookbook-item').should('have.length', 2);
    cy.dataCy('kitchen-add-to-cookbook-new').should('be.visible').and('not.be.checked');
    cy.dataCy('kitchen-add-to-cookbook-new-fields').should('not.exist');
    cy.dataCy('kitchen-add-to-cookbook-submit').should('contain.text', 'Add').and('not.contain.text', 'Create').and('be.disabled');

    cy.dataCy('kitchen-add-to-cookbook-new').check();

    cy.dataCy('kitchen-add-to-cookbook-new-fields').should('be.visible');
    cy.dataCy('kitchen-add-to-cookbook-submit').should('contain.text', 'Create and add').and('be.disabled');
  });

  it('adds to the chosen cookbook with its id (no newCookbook) and says so', () => {
    stubBooks();
    stubAdd({ cookbookId: 'cb-2', cookbookName: 'Soups', alreadyInCookbook: false, savedNow: true });
    mountModal();

    cy.dataCy('kitchen-add-to-cookbook-item').eq(1).check();
    cy.dataCy('kitchen-add-to-cookbook-submit').click();

    cy.wait('@addRecipe').its('request.body').should('deep.equal', { recipeId: 'r-pasta', cookbookId: 'cb-2' });
    cy.dataCy('kitchen-cookbook-added-toast').should('contain.text', 'Soups');
    cy.get('@onClose').should('have.been.called');
  });

  it('a New cookbook next to existing ones creates it inline', () => {
    stubBooks([cookbookSummary('cb-1', 'Weeknights', 1)], 3);
    stubAdd({ cookbookId: 'cb-new', cookbookName: 'Brunch', alreadyInCookbook: false, savedNow: false }, 201);
    mountConnected('en', createElement(AddToCookbookModal, { target: TARGET, onClose: cy.stub().as('onClose') }), {
      user: { ...PRO_USER, capabilities: { ...PRO_USER.capabilities, cookbookLimit: 3 } },
    });

    cy.dataCy('kitchen-add-to-cookbook-new').check();
    cy.dataCy('kitchen-add-to-cookbook-new-name').type('Brunch');
    cy.dataCy('kitchen-add-to-cookbook-submit').should('contain.text', 'Create and add').click();

    cy.wait('@addRecipe').its('request.body').should('deep.equal', { recipeId: 'r-pasta', newCookbook: { name: 'Brunch' } });
  });

  it('at the plan cap the New cookbook option is gone and a limit upsell shows; an existing cookbook still works', () => {
    stubBooks();
    stubAdd({ cookbookId: 'cb-1', cookbookName: 'Weeknights', alreadyInCookbook: false, savedNow: false });
    mountModal();

    cy.dataCy('kitchen-add-to-cookbook-new').should('not.exist');
    cy.dataCy('kitchen-add-to-cookbook-limit-upsell').should('be.visible').and('contain.text', '2');
    cy.dataCy('kitchen-add-to-cookbook-limit-upsell-cta').should('be.visible');
    cy.dataCy('kitchen-add-to-cookbook-item').eq(0).check();
    cy.dataCy('kitchen-add-to-cookbook-submit').click();

    cy.wait('@addRecipe').its('request.body').should('deep.equal', { recipeId: 'r-pasta', cookbookId: 'cb-1' });
  });

  it('before GET /me answers the limit upsell is not shown; once it confirms the cap, the upsell shows and New cookbook is gone', () => {
    stubBooks();
    mountConnected('en', createElement(AddToCookbookModal, { target: TARGET, onClose: () => undefined }), { user: PRO_USER, meDelayMs: 1500 });

    cy.dataCy('kitchen-add-to-cookbook-item').should('have.length', 2);
    cy.dataCy('kitchen-add-to-cookbook-limit-upsell').should('not.exist');

    cy.wait('@getMe');
    cy.dataCy('kitchen-add-to-cookbook-limit-upsell').should('be.visible');
    cy.dataCy('kitchen-add-to-cookbook-new').should('not.exist');
  });

  it('a recipe the cookbook already holds shows the already-in toast and the dialog closes', () => {
    stubBooks();
    stubAdd({ cookbookId: 'cb-1', cookbookName: 'Weeknights', alreadyInCookbook: true, savedNow: false });
    mountModal();

    cy.dataCy('kitchen-add-to-cookbook-item').eq(0).check();
    cy.dataCy('kitchen-add-to-cookbook-submit').click();

    cy.wait('@addRecipe');
    cy.dataCy('kitchen-cookbook-already-toast').should('contain.text', 'Weeknights');
    cy.dataCy('kitchen-cookbook-added-toast').should('not.exist');
    cy.get('@onClose').should('have.been.called');
  });
});

describe('Add a recipe to a cookbook: refusals', () => {
  function submitExisting() {
    cy.dataCy('kitchen-add-to-cookbook-item').eq(0).check();
    cy.dataCy('kitchen-add-to-cookbook-submit').click();
    cy.wait('@addRecipe');
  }

  it('409 saved-limit-reached of kind recipe closes the dialog and opens the saved-recipes upsell', () => {
    stubBooks();
    cy.intercept({ method: 'POST', pathname: URL }, problemResponse(409, 'conflict', { code: 'saved-limit-reached', kind: 'recipe', limit: 3 })).as('addRecipe');
    mountModal();

    submitExisting();

    cy.get('@onClose').should('have.been.called');
    cy.get('@requestUpsell').should('have.been.calledWith', 'savedRecipes');
  });

  it('409 saved-limit-reached of kind cookbook opens the cookbooks upsell', () => {
    stubBooks([], 2);
    cy.intercept({ method: 'POST', pathname: URL }, problemResponse(409, 'conflict', { code: 'saved-limit-reached', kind: 'cookbook', limit: 2 })).as('addRecipe');
    mountModal();

    cy.dataCy('kitchen-add-to-cookbook-new-name').type('One more');
    cy.dataCy('kitchen-add-to-cookbook-submit').click();
    cy.wait('@addRecipe');

    cy.get('@onClose').should('have.been.called');
    cy.get('@requestUpsell').should('have.been.calledWith', 'cookbooks');
  });

  it('a 403 (the plan lost the feature while the dialog was open) opens the cookbooks upsell', () => {
    stubBooks();
    cy.intercept({ method: 'POST', pathname: URL }, problemResponse(403, 'forbidden', { code: 'feature-requires-pro' })).as('addRecipe');
    mountModal();

    submitExisting();

    cy.get('@onClose').should('have.been.called');
    cy.get('@requestUpsell').should('have.been.calledWith', 'cookbooks');
  });
});
