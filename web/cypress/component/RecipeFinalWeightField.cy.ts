/// <reference types="cypress" />
// The "Final weight" field of the admin and user recipe editors: prefilled from the response, the PUT carries the value (or
// null when the field is emptied), and 0, 20001 and 1.5 block the save and show the error summary. Everything is stubbed
// with cy.intercept. Owner: qa-test.
import { createElement } from 'react';
import { RecipeFormPage } from '../../src/features/admin/RecipeFormPage';
import { UserRecipeFormPage } from '../../src/features/userRecipes/UserRecipeFormPage';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { endSession, mountConnected, USER } from '../support/mountConnected';
import { ADMIN_ETAG, ADMIN_RECIPE_ID, adminNutrition, adminRecipe, MY_RECIPE_ID, myRecipeDto } from '../support/nutritionFixtures';

const ADMIN_ROUTE = { path: '/:lang/admin/recipes/:id', entry: `/en/admin/recipes/${ADMIN_RECIPE_ID}` };
const MY_ROUTE = { path: '/:lang/my-recipes/:id/edit', entry: `/en/my-recipes/${MY_RECIPE_ID}/edit` };
const ADMIN = { ...USER, roles: ['Admin'], roleLevel: 'admin', capabilities: { ...USER.capabilities, canManageRecipes: true, canReviewNutrition: true } } as typeof USER;

function mountAdmin() {
  cy.intercept({ method: 'GET', pathname: `/api/v1/admin/recipes/${ADMIN_RECIPE_ID}` }, { body: adminRecipe(), headers: { etag: ADMIN_ETAG } }).as('getRecipe');
  cy.intercept({ method: 'GET', pathname: `/api/v1/admin/nutrition/recipes/${ADMIN_RECIPE_ID}` }, { body: adminNutrition() });
  cy.intercept({ method: 'PUT', pathname: `/api/v1/admin/recipes/${ADMIN_RECIPE_ID}` }, (req) => {
    req.reply({ body: adminRecipe({ finalWeightGrams: (req.body as { finalWeightGrams: number | null }).finalWeightGrams }), headers: { etag: '"etag-2"' } });
  }).as('putRecipe');
  mountConnected('en', createElement(RecipeFormPage), { user: ADMIN, route: ADMIN_ROUTE });
  dc('admin-recipe-final-weight').should('be.visible');
}

function mountUser() {
  cy.intercept({ method: 'GET', pathname: `/api/v1/me/recipes/${MY_RECIPE_ID}` }, { body: myRecipeDto(), headers: { etag: '"my-v1"' } }).as('getRecipe');
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/recipes' }, { body: { items: [], usage: { used: 0, limit: 5 } } });
  cy.intercept({ method: 'PUT', pathname: `/api/v1/me/recipes/${MY_RECIPE_ID}` }, (req) => {
    req.reply({ body: myRecipeDto({ finalWeightGrams: (req.body as { finalWeightGrams: number | null }).finalWeightGrams }), headers: { etag: '"my-v2"' } });
  }).as('putRecipe');
  mountConnected('en', createElement(UserRecipeFormPage), { user: USER, route: MY_ROUTE });
  dc('my-recipe-final-weight').should('be.visible');
}

const EDITORS = [
  { name: 'admin', field: 'admin-recipe-final-weight', save: 'admin-form-save', problems: 'admin-form-problems', mount: mountAdmin, prefilled: '1200', hint: 'admin.form.finalWeight' },
  { name: 'user', field: 'my-recipe-final-weight', save: 'user-recipe-form-submit', problems: 'user-recipe-form-problems', mount: mountUser, prefilled: '900', hint: 'userRecipes.form.finalWeight' },
] as const;

afterEach(endSession);

EDITORS.forEach((editor) => {
  describe(`Final weight field in the ${editor.name} recipe editor`, () => {
    it('is labelled and prefilled from the response', () => {
      editor.mount();

      dc(editor.field).should('have.value', editor.prefilled);
      cy.contains('label', t('en', editor.hint)).should('exist');
    });

    it('the PUT carries the value', () => {
      editor.mount();

      dc(editor.field).clear().type('1500');
      dc(editor.save).click();
      cy.wait('@putRecipe').its('request.body.finalWeightGrams').should('eq', 1500);
    });

    it('the PUT carries the prefilled value unchanged when nothing else is touched', () => {
      editor.mount();

      dc(editor.save).click();
      cy.wait('@putRecipe').its('request.body.finalWeightGrams').should('eq', Number(editor.prefilled));
    });

    it('an emptied field sends null', () => {
      editor.mount();

      dc(editor.field).clear();
      dc(editor.save).click();
      cy.wait('@putRecipe').its('request.body').should('have.property', 'finalWeightGrams', null);
    });

    ['1', '20000'].forEach((value) => {
      it(`${value} is accepted`, () => {
        editor.mount();

        dc(editor.field).clear().type(value);
        dc(editor.save).click();
        cy.wait('@putRecipe').its('request.body.finalWeightGrams').should('eq', Number(value));
        dc(editor.problems).should('not.exist');
      });
    });

    ['0', '20001', '1.5'].forEach((value) => {
      it(`${value} blocks the save and shows the error summary`, () => {
        editor.mount();

        dc(editor.field).clear().type(value);
        dc(editor.save).click();
        dc(editor.problems).should('be.visible').and('contain.text', t('en', editor.name === 'admin' ? 'admin.form.problem.finalWeight' : 'userRecipes.form.problem.finalWeight'));
        cy.get('@putRecipe.all').should('have.length', 0);
      });
    });
  });
});
