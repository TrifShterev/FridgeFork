/// <reference types="cypress" />
// features/admin/RecipeNutritionSection (the Nutrition block of the admin recipe edit page): shown only with
// `canReviewNutrition` and never on a deleted recipe, the not-calculated state, the hide toggle (PUT, then refetch, then the
// label and the "hidden by" line follow), the 409 `nutrition-not-calculated` banner, a 404 that renders nothing, and the
// excluded lines with their reasons. Everything is stubbed with cy.intercept. Owner: qa-test.
import { createElement } from 'react';
import type { AdminRecipeNutritionResponse } from '../../src/api/generated/model/adminRecipeNutritionResponse';
import { RecipeFormPage } from '../../src/features/admin/RecipeFormPage';
import { RecipeNutritionSection } from '../../src/features/admin/RecipeNutritionSection';
import { problemResponse } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { endSession, mountConnected, USER } from '../support/mountConnected';
import { ADMIN_ETAG, ADMIN_RECIPE_ID, adminNutrition, adminRecipe, excludedLine, HIGH } from '../support/nutritionFixtures';

const NUTRITION = `/api/v1/admin/nutrition/recipes/${ADMIN_RECIPE_ID}`;
const HIDDEN = `${NUTRITION}/hidden`;
const ROUTE = { path: '/:lang/admin/recipes/:id', entry: `/en/admin/recipes/${ADMIN_RECIPE_ID}` };

function adminUser(canReviewNutrition: boolean) {
  return {
    ...USER,
    roles: ['Admin'],
    roleLevel: 'admin',
    capabilities: { ...USER.capabilities, canManageRecipes: true, canReviewNutrition },
  } as typeof USER;
}

function stubSection(answer: AdminRecipeNutritionResponse | { statusCode: number }) {
  cy.intercept({ method: 'GET', pathname: NUTRITION }, 'statusCode' in answer ? answer : { body: answer }).as('getNutrition');
}

function mountSection(answer: AdminRecipeNutritionResponse | { statusCode: number }) {
  stubSection(answer);
  return mountConnected('en', createElement(RecipeNutritionSection, { recipeId: ADMIN_RECIPE_ID }), { user: adminUser(true), route: ROUTE });
}

function mountForm(canReviewNutrition: boolean, deleted = false) {
  cy.intercept(
    { method: 'GET', pathname: `/api/v1/admin/recipes/${ADMIN_RECIPE_ID}` },
    { body: adminRecipe(deleted ? { deletedAt: '2026-12-01T10:00:00Z' } : {}), headers: { etag: ADMIN_ETAG } },
  ).as('getRecipe');
  stubSection(adminNutrition());
  return mountConnected('en', createElement(RecipeFormPage), { user: adminUser(canReviewNutrition), route: ROUTE });
}

afterEach(endSession);

describe('Admin recipe edit page: who sees the Nutrition section', () => {
  it('shows it with canReviewNutrition', () => {
    mountForm(true);

    dc('admin-form').should('be.visible');
    dc('admin-recipe-nutrition').should('be.visible');
    cy.wait('@getNutrition');
  });

  it('hides it without canReviewNutrition and never asks for the values', () => {
    mountForm(false);

    dc('admin-form').should('be.visible');
    dc('admin-recipe-nutrition').should('not.exist');
    cy.get('@getNutrition.all').should('have.length', 0);
  });

  it('hides it on a deleted recipe', () => {
    mountForm(true, true);

    dc('admin-form-deleted').should('be.visible');
    dc('admin-recipe-nutrition').should('not.exist');
  });
});

describe('RecipeNutritionSection states', () => {
  it('not calculated yet: the hint, no toggle, no panel', () => {
    mountSection(adminNutrition({ isCalculated: false, status: null, isShownToPublic: false, nutrition: null, linesTotal: 0, linesCalculated: 0 }));

    dc('admin-recipe-nutrition-not-calculated').should('have.text', t('en', 'admin.form.nutrition.notCalculated'));
    dc('admin-recipe-nutrition-hidden-toggle').should('not.exist');
    dc('nutrition-panel').should('not.exist');
  });

  it('calculated and shown: status tag, "Shown to the public", the lines done, the panel and "Hide values"', () => {
    mountSection(adminNutrition());

    dc('admin-recipe-nutrition-status').should('have.text', t('en', 'admin.nutrition.preview.status.high'));
    dc('admin-recipe-nutrition-public').should('have.text', t('en', 'admin.form.nutrition.shown'));
    dc('admin-recipe-nutrition-lines').should('have.text', t('en', 'admin.nutrition.preview.lines', { done: 6, total: 6 }));
    dc('admin-recipe-nutrition-hidden-info').should('not.exist');
    dc('nutrition-panel').should('be.visible');
    dc('admin-recipe-nutrition-hidden-toggle').should('have.text', t('en', 'admin.form.nutrition.hide')).and('have.attr', 'aria-pressed', 'false');
  });

  it('needs review and stale tags show when set', () => {
    mountSection(adminNutrition({ needsReview: true, isStale: true, isShownToPublic: false }));

    dc('admin-recipe-nutrition-needs-review').should('have.text', t('en', 'admin.form.nutrition.needsReview'));
    dc('admin-recipe-nutrition-stale').should('have.text', t('en', 'admin.form.nutrition.stale'));
    dc('admin-recipe-nutrition-public').should('have.text', t('en', 'admin.form.nutrition.notShown'));
  });

  it('a 404 renders nothing', () => {
    mountSection({ statusCode: 404 });

    cy.wait('@getNutrition');
    dc('admin-recipe-nutrition').should('not.exist');
  });

  it('another failure shows the error alert', () => {
    mountSection({ statusCode: 500 });

    dc('admin-recipe-nutrition-error').should('be.visible');
  });

  it('excluded lines list their position, name and reason', () => {
    const nutrition = {
      ...HIGH,
      status: 'low' as const,
      excludedCount: 2,
      excluded: [excludedLine(2, 'Butter', 'noMatch'), excludedLine(5, 'Flour', 'noUnitWeight')],
    };
    mountSection(adminNutrition({ status: 'low', nutrition }));

    dc('admin-recipe-nutrition-excluded-line').should('have.length', 2);
    dc('admin-recipe-nutrition-excluded-line')
      .first()
      .should('have.text', t('en', 'admin.form.nutrition.excludedLine', { position: 2, name: 'Butter', reason: t('en', 'admin.form.nutrition.reason.noMatch') }));
    dc('admin-recipe-nutrition-excluded-line')
      .last()
      .should('contain.text', t('en', 'admin.form.nutrition.reason.noUnitWeight'));
  });

  it('an unknown reason falls back to "other"', () => {
    const nutrition = { ...HIGH, excludedCount: 1, excluded: [{ ...excludedLine(1, 'Butter'), reason: 'somethingNew' as never }] };
    mountSection(adminNutrition({ nutrition }));

    dc('admin-recipe-nutrition-excluded-line').should('contain.text', t('en', 'admin.form.nutrition.reason.other'));
  });

  it('no excluded block when nothing was left out', () => {
    mountSection(adminNutrition());

    dc('admin-recipe-nutrition-excluded').should('not.exist');
  });
});

describe('RecipeNutritionSection hide toggle', () => {
  it('Hide sends PUT { hidden: true }, refetches, and the label and the "hidden by" line update', () => {
    let hidden = false;
    cy.intercept({ method: 'GET', pathname: NUTRITION }, (req) => {
      req.reply({
        body: adminNutrition(
          hidden
            ? { hiddenByAdmin: true, isShownToPublic: false, hiddenBy: 'Ana Admin', hiddenAt: '2026-12-20T10:00:00Z' }
            : {},
        ),
      });
    }).as('getNutrition');
    cy.intercept({ method: 'PUT', pathname: HIDDEN }, (req) => {
      hidden = true;
      req.reply({ body: adminNutrition({ hiddenByAdmin: true, isShownToPublic: false, hiddenBy: 'Ana Admin', hiddenAt: '2026-12-20T10:00:00Z' }) });
    }).as('putHidden');
    mountConnected('en', createElement(RecipeNutritionSection, { recipeId: ADMIN_RECIPE_ID }), { user: adminUser(true), route: ROUTE });

    dc('admin-recipe-nutrition-hidden-toggle').should('have.text', t('en', 'admin.form.nutrition.hide')).click();
    cy.wait('@putHidden').its('request.body').should('deep.equal', { hidden: true });
    cy.get('@getNutrition.all').should('have.length', 2);
    dc('admin-recipe-nutrition-hidden-toggle').should('have.text', t('en', 'admin.form.nutrition.show')).and('have.attr', 'aria-pressed', 'true');
    dc('admin-recipe-nutrition-hidden-info').should('contain.text', 'Ana Admin');
    dc('admin-recipe-nutrition-public').should('have.text', t('en', 'admin.form.nutrition.notShown'));
  });

  it('Show sends PUT { hidden: false } and the "hidden by" line goes away', () => {
    let hidden = true;
    cy.intercept({ method: 'GET', pathname: NUTRITION }, (req) => {
      req.reply({ body: adminNutrition(hidden ? { hiddenByAdmin: true, isShownToPublic: false, hiddenBy: 'Ana Admin', hiddenAt: '2026-12-20T10:00:00Z' } : {}) });
    }).as('getNutrition');
    cy.intercept({ method: 'PUT', pathname: HIDDEN }, (req) => {
      hidden = false;
      req.reply({ body: adminNutrition() });
    }).as('putHidden');
    mountConnected('en', createElement(RecipeNutritionSection, { recipeId: ADMIN_RECIPE_ID }), { user: adminUser(true), route: ROUTE });

    dc('admin-recipe-nutrition-hidden-info').should('be.visible');
    dc('admin-recipe-nutrition-hidden-toggle').should('have.text', t('en', 'admin.form.nutrition.show')).click();
    cy.wait('@putHidden').its('request.body').should('deep.equal', { hidden: false });
    dc('admin-recipe-nutrition-hidden-toggle').should('have.text', t('en', 'admin.form.nutrition.hide'));
    dc('admin-recipe-nutrition-hidden-info').should('not.exist');
  });

  it('a 409 nutrition-not-calculated shows the banner', () => {
    stubSection(adminNutrition());
    cy.intercept({ method: 'PUT', pathname: HIDDEN }, problemResponse(409, 'conflict', { code: 'nutrition-not-calculated', detail: 'Not calculated' })).as('putHidden');
    mountConnected('en', createElement(RecipeNutritionSection, { recipeId: ADMIN_RECIPE_ID }), { user: adminUser(true), route: ROUTE });

    dc('admin-recipe-nutrition-hidden-toggle').click();
    cy.wait('@putHidden');
    dc('admin-recipe-nutrition-hide-not-calculated').should('have.text', t('en', 'admin.form.nutrition.notCalculated'));
    dc('admin-recipe-nutrition-hide-error').should('not.exist');
  });

  it('another failure shows the error alert instead', () => {
    stubSection(adminNutrition());
    cy.intercept({ method: 'PUT', pathname: HIDDEN }, problemResponse(500, 'server-error')).as('putHidden');
    mountConnected('en', createElement(RecipeNutritionSection, { recipeId: ADMIN_RECIPE_ID }), { user: adminUser(true), route: ROUTE });

    dc('admin-recipe-nutrition-hidden-toggle').click();
    cy.wait('@putHidden');
    dc('admin-recipe-nutrition-hide-error').should('be.visible');
    dc('admin-recipe-nutrition-hide-not-calculated').should('not.exist');
  });
});

describe('RecipeNutritionSection: assumed amounts', () => {
  it('lists the assumed lines with their grams and kcal', () => {
    mountSection(
      adminNutrition({
        assumedLines: [
          { position: 3, productId: 'p-oil', name: 'Sunflower oil', grams: 25, quality: 'assumed', outcome: 'calculated', energyKcal: 225, path: 'defaultAmount' },
          { position: 5, productId: 'p-salt', name: 'Salt', grams: 2, quality: 'assumed', outcome: 'excluded', energyKcal: null, path: 'defaultAmount' },
        ],
      }),
    );

    dc('admin-recipe-nutrition-assumed').should('be.visible').and('contain.text', t('en', 'admin.form.nutrition.assumed'));
    dc('admin-recipe-nutrition-assumed-line').should('have.length', 2);
    dc('admin-recipe-nutrition-assumed-line').eq(0).should('contain.text', 'Line 3').and('contain.text', 'Sunflower oil').and('contain.text', '25').and('contain.text', '225');
    dc('admin-recipe-nutrition-assumed-line').eq(1).should('contain.text', 'Salt').and('contain.text', '\u2014');
  });

  it('labels each assumed line with the rule that produced its amount', () => {
    mountSection(
      adminNutrition({
        assumedLines: [
          { position: 2, productId: 'p-oil', name: 'Sunflower oil', grams: 46, quality: 'assumed', outcome: 'calculated', energyKcal: 414, path: 'fryingOilPerServing' },
          { position: 4, productId: 'p-fish', name: 'Salmon', grams: 700, quality: 'assumed', outcome: 'calculated', energyKcal: 1400, path: 'portionPerServing' },
          { position: 6, productId: 'p-pepper', name: 'Pepper', grams: 2, quality: 'assumed', outcome: 'calculated', energyKcal: 5, path: 'defaultAmount' },
        ],
      }),
    );

    dc('admin-recipe-nutrition-assumed-line').should('have.length', 3);
    dc('admin-recipe-nutrition-assumed-path').should('have.length', 3);
    dc('admin-recipe-nutrition-assumed-path').eq(0).should('contain.text', t('en', 'admin.nutrition.units.path.fryingOilPerServing'));
    dc('admin-recipe-nutrition-assumed-path').eq(1).should('contain.text', t('en', 'admin.nutrition.units.path.portionPerServing'));
    dc('admin-recipe-nutrition-assumed-path').eq(2).should('contain.text', t('en', 'admin.nutrition.units.path.defaultAmount'));
    dc('admin-recipe-nutrition-assumed-line').eq(1).should('contain.text', 'Salmon').and('contain.text', '700');
  });

  it('shows no assumed block when there are none', () => {
    mountSection(adminNutrition());

    dc('admin-recipe-nutrition-status').should('be.visible');
    dc('admin-recipe-nutrition-assumed').should('not.exist');
  });
});
