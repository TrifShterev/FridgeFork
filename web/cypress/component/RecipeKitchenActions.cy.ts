/// <reference types="cypress" />
// "Add to cookbook" and "Plan it" on the recipe page (features/kitchen/RecipeKitchenActions, `page` variant): both buttons are
// always there, for a guest and for every plan. A guest is sent to log in (requestLogin), a plan without the feature gets the
// upgrade prompt (requestUpsell cookbooks / planner), a Pro account opens the dialogs. The compact variant (dashboard rows)
// shows only the features the plan includes. The save gate is stubbed; its calls are asserted. Network stubbed. Owner: qa-test.
import { createElement } from 'react';
import { RecipeKitchenActions } from '../../src/features/kitchen/RecipeKitchenActions';
import { PRO_USER, stubPlans } from '../support/accountFixtures';
import { cookbookSummary, cookbooksResponse, menusResponse, dashboardWith, PINNED_NOW, recipeCard } from '../support/kitchenFixtures';
import { endSession, mountConnected, USER } from '../support/mountConnected';

const RECIPE = recipeCard('r-soup', 'Tomato soup', 'starter');

function stubReads() {
  stubPlans();
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/cookbooks' }, { body: cookbooksResponse([cookbookSummary('cb-1', 'Weeknights', 1)]) });
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/menus' }, { body: menusResponse() });
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/recipes' }, { body: { items: [], submissionsLast24h: 0, dailyLimit: 5 } });
}

function mountActions(variant: 'page' | 'compact', user?: typeof USER, meDelayMs?: number) {
  cy.clock(Date.parse(PINNED_NOW), ['Date']);
  stubReads();
  return mountConnected('en', createElement(RecipeKitchenActions, { recipeId: RECIPE.recipeId, title: RECIPE.title, variant }), {
    ...(user ? { user, dashboard: dashboardWith([RECIPE]) } : {}),
    ...(meDelayMs ? { meDelayMs } : {}),
  });
}

afterEach(() => {
  endSession();
});

describe('Recipe page kitchen actions', () => {
  it('a guest sees both buttons, and each sends them to log in', () => {
    mountActions('page');

    cy.dataCy('kitchen-recipe-add-to-cookbook').should('be.visible').click();
    cy.get('@requestLogin').should('have.been.calledWith', 'save');
    cy.dataCy('kitchen-recipe-plan').should('be.visible').click();
    cy.get('@requestLogin').should('have.been.calledTwice');
    cy.dataCy('kitchen-add-to-cookbook').should('not.exist');
    cy.dataCy('kitchen-planner-add').should('not.exist');
  });

  it('a Free account sees both buttons, and each opens the upgrade prompt for its own feature', () => {
    mountActions('page', USER);

    cy.dataCy('kitchen-recipe-add-to-cookbook').should('be.visible').click();
    cy.get('@requestUpsell').should('have.been.calledWith', 'cookbooks');
    cy.dataCy('kitchen-recipe-plan').should('be.visible').click();
    cy.get('@requestUpsell').should('have.been.calledWith', 'planner');
    cy.dataCy('kitchen-add-to-cookbook').should('not.exist');
    cy.dataCy('kitchen-planner-add').should('not.exist');
  });

  it('a Pro account opens the add-to-cookbook dialog for this recipe', () => {
    mountActions('page', PRO_USER);

    cy.dataCy('kitchen-recipe-add-to-cookbook').click();

    cy.dataCy('kitchen-add-to-cookbook').should('be.visible').and('contain.text', 'Tomato soup');
    cy.get('@requestUpsell').should('not.have.been.called');
    cy.dataCy('kitchen-add-to-cookbook-cancel').click();
    cy.dataCy('kitchen-add-to-cookbook').should('not.exist');
  });

  it('a Pro account opens the plan dialog for this recipe, with the date starting today and dinner chosen', () => {
    mountActions('page', PRO_USER);

    cy.dataCy('kitchen-recipe-plan').click();

    cy.dataCy('kitchen-planner-add').should('be.visible');
    cy.dataCy('kitchen-planner-add-date').should('have.value', '2026-11-15');
    cy.dataCy('kitchen-planner-add-slot').should('have.value', 'dinner');
    cy.dataCy('kitchen-planner-add-picker-item').should('not.exist');
    cy.get('@requestUpsell').should('not.have.been.called');
  });

  it('while GET /me is pending both buttons are disabled; a Pro click after it loads opens the dialog, not the upsell', () => {
    mountActions('page', PRO_USER, 1500);

    cy.dataCy('kitchen-recipe-plan').should('be.disabled').and('have.attr', 'aria-busy', 'true');
    cy.dataCy('kitchen-recipe-add-to-cookbook').should('be.disabled').and('have.attr', 'aria-busy', 'true');
    cy.get('@requestUpsell').should('not.have.been.called');

    cy.wait('@getMe');
    cy.dataCy('kitchen-recipe-add-to-cookbook').should('not.be.disabled').and('not.have.attr', 'aria-busy');
    cy.dataCy('kitchen-recipe-plan').should('not.be.disabled').and('not.have.attr', 'aria-busy');
    cy.dataCy('kitchen-recipe-plan').click();
    cy.dataCy('kitchen-planner-add').should('be.visible');
    cy.dataCy('kitchen-planner-add-cancel').click();
    cy.dataCy('kitchen-recipe-add-to-cookbook').click();
    cy.dataCy('kitchen-add-to-cookbook').should('be.visible');
    cy.get('@requestUpsell').should('not.have.been.called');
  });

  it('a Free click after GET /me loaded opens the upsell', () => {
    mountActions('page', USER, 500);

    cy.dataCy('kitchen-recipe-plan').should('be.disabled');
    cy.wait('@getMe');
    cy.dataCy('kitchen-recipe-plan').should('not.be.disabled').click();
    cy.get('@requestUpsell').should('have.been.calledWith', 'planner');
  });

  it('a guest is never disabled: the click asks to log in at once', () => {
    mountActions('page');

    cy.dataCy('kitchen-recipe-plan').should('not.be.disabled').click();
    cy.get('@requestLogin').should('have.been.calledWith', 'save');
  });

  it('the compact variant shows nothing for a Free account and both buttons for a Pro account', () => {
    mountActions('compact', USER);
    cy.dataCy('kitchen-recipe-add-to-cookbook').should('not.exist');
    cy.dataCy('kitchen-recipe-plan').should('not.exist');
  });

  it('the compact variant of a Pro account shows both buttons', () => {
    mountActions('compact', PRO_USER);

    cy.dataCy('kitchen-recipe-add-to-cookbook').should('be.visible');
    cy.dataCy('kitchen-recipe-plan').should('be.visible');
  });
});
