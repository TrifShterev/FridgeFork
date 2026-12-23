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
import { ADMIN_ETAG, ADMIN_RECIPE_ID, adminNutrition, adminRecipe, CALCULATED_AT, excludedLine, HIGH } from '../support/nutritionFixtures';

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

describe('RecipeNutritionSection: dish type and estimated weight', () => {
  const DISH_TYPE = `${NUTRITION}/dish-type`;
  const labelled = (type: 'oven' | 'bread', source: 'admin' | 'rule' | 'ai', confidence: 'low' | 'high') =>
    [
      t('en', `admin.dishType.${type}`),
      t('en', `admin.labelSource.${source}`),
      t('en', `admin.labelConfidence.${confidence}`),
    ].join(' \u00b7 ');
  const OVEN = {
    dishType: 'oven',
    dishTypeSource: 'admin',
    dishTypeConfidence: 'high',
    effectiveDishType: 'oven',
    estimatedFinalWeightGrams: 1074.4,
    estimateSkipReason: null,
    per100GSource: 'estimated',
  } as const;

  it('shows the label with its source and confidence, and the estimate in grams', () => {
    mountSection(adminNutrition(OVEN));

    dc('admin-nutrition-dish-type-current').should('have.text', labelled('oven', 'admin', 'high'));
    dc('admin-nutrition-estimate').should('have.text', t('en', 'admin.dishTypeBlock.estimate', { grams: '1,074' }));
    dc('admin-nutrition-skip-reason').should('not.exist');
    dc('admin-nutrition-dish-type-ignored').should('not.exist');
    dc('admin-nutrition-dish-type-select').should('have.value', 'oven');
  });

  it('"Not set" without a label, with the reason; also on a recipe that is not calculated yet', () => {
    mountSection(adminNutrition({ isCalculated: false, status: null, nutrition: null }));

    dc('admin-nutrition-dish-type-current').should('have.text', t('en', 'admin.dishTypeBlock.none'));
    dc('admin-nutrition-skip-reason').should('have.text', t('en', 'admin.estimateSkip.noDishType'));
    dc('admin-nutrition-dish-type-select').should('have.value', '');
    dc('admin-nutrition-dish-type-save').should('be.disabled');
  });

  it('says that a low-confidence AI label is ignored', () => {
    mountSection(
      adminNutrition({ dishType: 'oven', dishTypeSource: 'ai', dishTypeConfidence: 'low', estimateSkipReason: 'lowConfidenceDishType' }),
    );

    dc('admin-nutrition-dish-type-current').should('have.text', labelled('oven', 'ai', 'low'));
    dc('admin-nutrition-dish-type-ignored').should('have.text', t('en', 'admin.dishTypeBlock.ignored'));
    dc('admin-nutrition-skip-reason').should('have.text', t('en', 'admin.estimateSkip.lowConfidenceDishType'));
  });

  (['liquidDish', 'statusTooLow', 'missingYieldGroup', 'enteredWeight', 'mealCookedInLiquid'] as const).forEach((reason) => {
    it(`explains the skip reason ${reason}`, () => {
      mountSection(adminNutrition({ estimateSkipReason: reason }));

      dc('admin-nutrition-skip-reason').should('have.text', t('en', `admin.estimateSkip.${reason}`));
    });
  });

  it('offers "Not set" and three groups of dish types', () => {
    mountSection(adminNutrition());

    dc('admin-nutrition-dish-type-select').find('> option').should('have.length', 1).and('have.value', '');
    dc('admin-nutrition-dish-type-select')
      .find('optgroup')
      .should(($groups) => {
        expect([...$groups].map((g) => g.getAttribute('label'))).to.deep.equal(
          (['method', 'dish', 'liquid'] as const).map((key) => t('en', `admin.dishTypeBlock.group.${key}`)),
        );
        expect([...$groups].map((g) => g.children.length)).to.deep.equal([7, 19, 3]);
      });
  });

  it('save is off for an unchanged admin label and on for an unchanged rule label (to confirm it)', () => {
    mountSection(adminNutrition(OVEN));
    dc('admin-nutrition-dish-type-save').should('be.disabled');
    dc('admin-nutrition-dish-type-select').select('bread');
    dc('admin-nutrition-dish-type-save').should('be.enabled');
    dc('admin-nutrition-dish-type-select').select('oven');
    dc('admin-nutrition-dish-type-save').should('be.disabled');

    mountSection(adminNutrition({ ...OVEN, dishTypeSource: 'rule' }));
    dc('admin-nutrition-dish-type-save').should('be.enabled');
  });

  it('saving sends PUT { dishType } and the block follows the response, also for "Not set"', () => {
    stubSection(adminNutrition(OVEN));
    cy.intercept({ method: 'PUT', pathname: DISH_TYPE }, (req) => {
      const body = req.body as { dishType: string | null };
      req.reply({
        body: adminNutrition(body.dishType === null ? {} : { ...OVEN, dishType: 'bread', effectiveDishType: 'bread', estimatedFinalWeightGrams: 810 }),
      });
    }).as('putDishType');
    mountConnected('en', createElement(RecipeNutritionSection, { recipeId: ADMIN_RECIPE_ID }), { user: adminUser(true), route: ROUTE });

    dc('admin-nutrition-dish-type-select').select('bread');
    dc('admin-nutrition-dish-type-save').click();

    cy.wait('@putDishType').its('request.body').should('deep.equal', { dishType: 'bread' });
    dc('admin-nutrition-dish-type-current').should('have.text', labelled('bread', 'admin', 'high'));
    dc('admin-nutrition-estimate').should('have.text', t('en', 'admin.dishTypeBlock.estimate', { grams: '810' }));
    dc('admin-nutrition-dish-type-saved').should('have.text', t('en', 'admin.dishTypeBlock.saved'));
    dc('admin-nutrition-dish-type-save').should('be.disabled');

    dc('admin-nutrition-dish-type-select').select('');
    dc('admin-nutrition-dish-type-saved').should('not.exist');
    dc('admin-nutrition-dish-type-save').click();

    cy.wait('@putDishType').its('request.body').should('deep.equal', { dishType: null });
    dc('admin-nutrition-dish-type-current').should('have.text', t('en', 'admin.dishTypeBlock.none'));
    dc('admin-nutrition-skip-reason').should('have.text', t('en', 'admin.estimateSkip.noDishType'));
  });

  it('a failed save shows the error and keeps the choice', () => {
    stubSection(adminNutrition(OVEN));
    cy.intercept({ method: 'PUT', pathname: DISH_TYPE }, problemResponse(500, 'server-error')).as('putDishType');
    mountConnected('en', createElement(RecipeNutritionSection, { recipeId: ADMIN_RECIPE_ID }), { user: adminUser(true), route: ROUTE });

    dc('admin-nutrition-dish-type-select').select('bread');
    dc('admin-nutrition-dish-type-save').click();

    cy.wait('@putDishType');
    dc('admin-nutrition-dish-type-error').should('be.visible').and('have.attr', 'role', 'alert');
    dc('admin-nutrition-dish-type-saved').should('not.exist');
    dc('admin-nutrition-dish-type-select').should('have.value', 'bread');
    dc('admin-nutrition-dish-type-current').should('have.text', labelled('oven', 'admin', 'high'));
  });
});

describe('RecipeNutritionSection: why it is flagged, accept and undo', () => {
  const REVIEW = `${NUTRITION}/review`;
  const DOMINANT = { rule: 'dominantLine' as const, value: 0.86, productId: 'p-oil', productName: 'Olive oil' };
  const flagged = (patch: Partial<AdminRecipeNutritionResponse> = {}) =>
    adminNutrition({ needsReview: true, isShownToPublic: false, canAccept: true, reasons: [DOMINANT], ...patch });
  const accepted = () => adminNutrition({ reasons: [DOMINANT], acceptedAt: '2026-12-21T09:00:00Z' });
  const mount = () =>
    mountConnected('en', createElement(RecipeNutritionSection, { recipeId: ADMIN_RECIPE_ID }), { user: adminUser(true), route: ROUTE });
  const reason = () => t('en', 'admin.nutrition.review.reason.dominant', { name: 'Olive oil', share: '86%' });

  it('a recipe no rule flagged → no reason block and no accept button', () => {
    mountSection(adminNutrition());

    dc('admin-recipe-nutrition-status').should('be.visible');
    dc('nutrition-recipe-section').should('not.exist');
    dc('nutrition-recipe-section-accept').should('not.exist');
  });

  it('a flagged recipe → the reason in words and Accept', () => {
    mountSection(flagged());

    dc('nutrition-recipe-section').should('contain.text', t('en', 'admin.nutrition.review.why'));
    dc('nutrition-recipe-section-reasons-item').should('have.length', 1).and('have.text', reason());
    dc('nutrition-recipe-section-accept').should('have.text', t('en', 'admin.nutrition.review.accept'));
    dc('nutrition-recipe-section-accepted').should('not.exist');
    dc('nutrition-recipe-section-lapsed').should('not.exist');
  });

  it('Accept → PUT with calculatedAt unchanged, "Accepted" with Undo on the same button; Undo → flagged again', () => {
    let isAccepted = false;
    cy.intercept({ method: 'GET', pathname: NUTRITION }, (req) => {
      req.reply({ body: isAccepted ? accepted() : flagged() });
    }).as('getNutrition');
    cy.intercept({ method: 'PUT', pathname: REVIEW }, (req) => {
      isAccepted = (req.body as { accepted: boolean }).accepted;
      req.reply({ body: isAccepted ? accepted() : flagged() });
    }).as('putReview');
    mount();

    dc('nutrition-recipe-section-accept').focus().click();
    cy.wait('@putReview').then(({ request }) => {
      expect(request.body).to.deep.equal({ accepted: true, calculatedAt: CALCULATED_AT });
      expect(new URL(request.url).searchParams.get('lang')).to.eq('en');
    });
    dc('nutrition-recipe-section-accepted').should('have.text', t('en', 'admin.nutrition.review.accepted'));
    dc('nutrition-recipe-section-result').should('have.text', t('en', 'admin.nutrition.review.sectionAccepted')).and('have.attr', 'role', 'status');
    dc('admin-recipe-nutrition-needs-review').should('not.exist');
    dc('admin-recipe-nutrition-public').should('have.text', t('en', 'admin.form.nutrition.shown'));
    dc('nutrition-recipe-section-undo').should('have.text', t('en', 'admin.nutrition.review.undo')).and('have.focus').click();

    cy.wait('@putReview').its('request.body').should('deep.equal', { accepted: false, calculatedAt: CALCULATED_AT });
    dc('nutrition-recipe-section-result').should('have.text', t('en', 'admin.nutrition.review.sectionUndone'));
    dc('admin-recipe-nutrition-needs-review').should('be.visible');
    dc('nutrition-recipe-section-accept').should('be.visible').and('have.focus');
  });

  it('a lapsed acceptance → says the values changed and offers Accept again', () => {
    mountSection(flagged({ acceptedAt: '2026-12-21T09:00:00Z' }));

    dc('nutrition-recipe-section-lapsed').should('have.text', t('en', 'admin.nutrition.review.lapsed'));
    dc('nutrition-recipe-section-accept').should('be.visible');
    dc('nutrition-recipe-section-accepted').should('not.exist');
  });

  it('values that cannot be accepted → the hint and no button', () => {
    mountSection(flagged({ canAccept: false, reasons: [{ rule: 'outOfRange', value: null, productId: null, productName: null }] }));

    dc('nutrition-recipe-section-reasons-item').should('have.text', t('en', 'admin.nutrition.review.reason.outOfRangeUnknown'));
    dc('nutrition-recipe-section-not-acceptable').should('have.text', t('en', 'admin.nutrition.review.notAcceptable'));
    dc('nutrition-recipe-section-accept').should('not.exist');
  });

  it('a stale recipe → neither the button nor "cannot be accepted"', () => {
    mountSection(flagged({ canAccept: false, isStale: true }));

    dc('nutrition-recipe-section-reasons').should('be.visible');
    dc('nutrition-recipe-section-accept').should('not.exist');
    dc('nutrition-recipe-section-not-acceptable').should('not.exist');
  });

  it('409 nutrition-changed → reloads and shows the message', () => {
    stubSection(flagged());
    cy.intercept({ method: 'PUT', pathname: REVIEW }, problemResponse(409, 'conflict', { code: 'nutrition-changed' })).as('putReview');
    mount();

    dc('nutrition-recipe-section-accept').click();

    cy.wait('@putReview');
    cy.get('@getNutrition.all').should('have.length', 2);
    dc('nutrition-recipe-section-error').should('have.text', t('en', 'admin.nutrition.review.errors.changed')).and('have.attr', 'role', 'alert');
    dc('nutrition-recipe-section-result').should('have.text', '');
  });
});

describe('RecipeNutritionSection: layout of the review block', () => {
  ([
    [1280, 900, 'desktop'],
    [390, 844, 'mobile'],
  ] as const).forEach(([width, height, name]) => {
    it(`${name}: a lapsed, flagged recipe with several reasons fits`, () => {
      cy.viewport(width, height);
      mountSection(
        adminNutrition({
          needsReview: true,
          isShownToPublic: false,
          canAccept: true,
          acceptedAt: '2026-12-21T09:00:00Z',
          reasons: [
            { rule: 'dominantLine', value: 0.86, productId: 'p-oil', productName: 'Extra virgin olive oil with a very long product name' },
            { rule: 'energyPerServing', value: 3324, productId: null, productName: null },
          ],
        }),
      );

      dc('nutrition-recipe-section-accept').should('be.visible');
      cy.document().its('documentElement').should((root) => {
        expect(root.scrollWidth).to.be.at.most(root.clientWidth);
      });
      cy.screenshot(`review-section-${name}`, { capture: 'fullPage', overwrite: true });
    });
  });
});
