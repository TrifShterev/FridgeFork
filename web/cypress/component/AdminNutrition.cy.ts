/// <reference types="cypress" />
// NutritionPage (Admin > Nutrition review): the queue with its filters synced to the URL, the detail panel opened by
// `?product=`, the preview-before-save rule (nothing is written until "Save change"), the bulk confirm dialog with its
// cap of 100, the unit-weight editor (never offers mass units), the translated 412 / 409 / 503 messages, the nav link
// gated on `canReviewNutrition` and a 390 px layout check. Everything is stubbed with cy.intercept; no server and no
// AI are involved. No visual baselines: add one only through `tests/env/run.ps1 -Suite component -UpdateImages`.
// Owner: qa-test.
import { createElement } from 'react';
import { Route, Routes, useLocation } from 'react-router';
import type { ConfirmNutritionAllResponse } from '../../src/api/generated/model/confirmNutritionAllResponse';
import type { ConfirmNutritionBulkResponse } from '../../src/api/generated/model/confirmNutritionBulkResponse';
import type { NutritionProductDetailResponse } from '../../src/api/generated/model/nutritionProductDetailResponse';
import type { NutritionReviewPageResponse } from '../../src/api/generated/model/nutritionReviewPageResponse';
import type { NutritionReviewRowDto } from '../../src/api/generated/model/nutritionReviewRowDto';
import type { NutritionReviewStatsResponse } from '../../src/api/generated/model/nutritionReviewStatsResponse';
import type { NutritionSourcesResponse } from '../../src/api/generated/model/nutritionSourcesResponse';
import type { NutritionUnitWeightDto } from '../../src/api/generated/model/nutritionUnitWeightDto';
import { AdminLayout } from '../../src/features/admin/AdminLayout';
import { NutritionPage } from '../../src/features/admin/nutrition/NutritionPage';
import { UNIT_WEIGHT_UNITS } from '../../src/features/admin/nutrition/nutritionHelpers';
import { problemResponse } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { endSession, mountConnected, USER } from '../support/mountConnected';

const ROUTE = { path: '/:lang/admin/nutrition', entry: '/en/admin/nutrition' };
const API = '/api/v1/admin/nutrition';
const MASS_AND_NON_WEIGHABLE = ['gram', 'kilogram', 'millilitre', 'litre', 'unspecified', 'toTaste'];

const ADMIN = {
  ...USER,
  roles: ['Admin'],
  roleLevel: 'admin',
  capabilities: { ...USER.capabilities, canReviewNutrition: true, canManageRecipes: true },
} as typeof USER;

const FOOD = {
  foodId: 'food-apple',
  source: 'fineli',
  sourceFoodId: '11',
  state: 'raw',
  isDish: false,
  isEnergyFlagged: false,
  isRetired: false,
  isUsable: true,
  names: { bg: 'Ябълка', en: 'Apple', fi: 'Omena' },
  per100G: { energyKcal: 52, proteinG: 0.3, carbohydrateG: 14, fatG: 0.2, fibreG: 2.4, sugarsG: 10, saltG: 0 },
};

function row(key: string, overrides: Partial<NutritionReviewRowDto> = {}): NutritionReviewRowDto {
  return {
    productId: `p-${key}`,
    externalId: `e2e:${key}`,
    names: { bg: `Продукт ${key}`, en: `Product ${key}`, fi: `Tuote ${key}` },
    usageCount: 5,
    hasProfile: true,
    rowVersion: `rv-${key}`,
    profile: {
      status: 'suggested',
      method: 'fuzzy',
      matchScore: 70,
      aiConfidence: null,
      aiReason: null,
      isNegligible: false,
      densityGPerMl: null,
      densitySource: null,
      defaultAmountGrams: null,
      isReviewed: false,
      reviewedAt: null,
      updatedAt: null,
      yieldGroup: null,
      yieldGroupSource: null,
      yieldGroupConfidence: null,
    },
    food: FOOD,
    unitWeights: { suggested: 0, confirmed: 0 },
    needsUnitWeight: false,
    isDone: false,
    ...overrides,
  } as NutritionReviewRowDto;
}

function page(items: NutritionReviewRowDto[], totalCount = items.length): NutritionReviewPageResponse {
  return {
    items,
    status: 'pending',
    method: 'any',
    confidence: 'any',
    source: null,
    hasDensity: null,
    needsUnitWeight: null,
    q: null,
    page: 1,
    pageSize: 50,
    totalCount,
  } as NutritionReviewPageResponse;
}

const STATS = {
  top: 1000,
  products: 1000,
  productsWithLines: 1000,
  totalLines: 5000,
  productLines: 4000,
  lineShare: 0.8,
  confirmed: 300,
  noMatch: 20,
  negligible: 30,
  done: 350,
  suggested: 400,
  noMatchSuggested: 10,
  unmatched: 240,
  requiredLines: 3000,
  convertibleLines: 2400,
  convertibleShare: 0.8,
  noAmountLines: 100,
  noDensityLines: 300,
  noUnitWeightLines: 200,
  optionalLines: 50,
  gate: { requiredDone: 900, requiredConvertibleShare: 0.9, doneMet: false, convertibleMet: false, met: false },
} as NutritionReviewStatsResponse;

const SOURCES = {
  items: [{ code: 'fineli', name: 'Fineli', licence: 'CC BY 4.0', attributionText: 'Fineli attribution text', url: null, releaseLabel: 'Rel20', foodCount: 3000 }],
} as NutritionSourcesResponse;

function weight(unit: string, grams: number, status = 'suggested'): NutritionUnitWeightDto {
  return { unit, gramsPerUnit: grams, source: 'portion', status, portionDescription: 'KPL_M' } as NutritionUnitWeightDto;
}

function detail(item: NutritionReviewRowDto, overrides: Partial<NutritionProductDetailResponse> = {}): NutritionProductDetailResponse {
  return {
    product: item,
    reviewedTypicalPack: null,
    food: { food: FOOD, sourceName: 'Fineli', sourceEnergyKcal: 52, alcoholG: null, citation: 'Fineli Rel20', portions: [] },
    unitWeights: [weight('piece', 150)],
    candidates: [{ food: FOOD, score: 90, tier: 'exact', isCurrent: true }],
    units: [{ unit: 'piece', hasAmount: true, isOptional: false, lineCount: 4, conversion: { converts: true, gramsPerUnit: 150, path: null, quality: null, failure: null, costsNothing: false } }],
    recipes: [{ recipeId: 'r-1', slug: 'apple-pie', title: 'Apple pie', baseServings: 4, lines: [] }],
    ...overrides,
  } as NutritionProductDetailResponse;
}

const PREVIEW = {
  productId: 'p-a',
  calcVersion: 1,
  recipes: [
    {
      recipeId: 'r-1',
      slug: 'apple-pie',
      title: 'Apple pie',
      baseServings: 4,
      before: { status: 'partial', needsReview: false, plausibility: [], perServing: { energyKcal: 200 }, linesTotal: 5, linesCalculated: 3 },
      after: { status: 'high', needsReview: false, plausibility: [], perServing: { energyKcal: 260 }, linesTotal: 5, linesCalculated: 5 },
      lines: [],
    },
  ],
};

function stubShell(items: NutritionReviewRowDto[], totalCount?: number) {
  cy.intercept({ method: 'GET', pathname: `${API}/stats` }, { body: STATS }).as('stats');
  cy.intercept({ method: 'GET', pathname: `${API}/sources` }, { body: SOURCES }).as('sources');
  cy.intercept({ method: 'GET', pathname: `${API}/products` }, { body: page(items, totalCount) }).as('list');
}

function stubDetail(item: NutritionReviewRowDto, overrides: Partial<NutritionProductDetailResponse> = {}) {
  cy.intercept({ method: 'GET', pathname: `${API}/products/${item.productId}` }, { body: detail(item, overrides) }).as('detail');
}

function Probe() {
  const location = useLocation();
  return createElement('output', { 'data-cy': 'probe' }, location.search);
}

function mountPage(entry = ROUTE.entry) {
  mountConnected('en', createElement('div', null, createElement(NutritionPage), createElement(Probe)), { user: ADMIN, route: { ...ROUTE, entry } });
}

const searchParams = (interception: { request: { url: string } }) => new URL(interception.request.url).searchParams;

afterEach(endSession);

// ---------------------------------------------------------------------------------------------------------------

describe('NutritionPage: the queue and its filters', () => {
  it('lists the rows with status, method, food and the count, and shows the gate progress', () => {
    stubShell([row('a'), row('b', { profile: { ...row('b').profile, status: 'confirmed', method: 'admin', isReviewed: true }, isDone: true })]);
    mountPage();

    dc('nutrition-row').should('have.length', 2);
    dc('nutrition-row').first().should('contain.text', 'Product a').and('contain.text', 'Fineli'.toLowerCase());
    dc('nutrition-row-status').first().should('have.text', t('en', 'admin.nutrition.status.suggested'));
    dc('nutrition-row-status').last().should('have.text', t('en', 'admin.nutrition.status.confirmed'));
    dc('nutrition-count').should('contain.text', t('en', 'admin.nutrition.count', { count: 2 }));
    dc('nutrition-gate-status').should('have.text', t('en', 'admin.nutrition.stats.gateOpen'));
    dc('nutrition-gate-done').should('be.visible');
    dc('nutrition-gate-convertible').should('be.visible');
  });

  it('starts on the pending status and sends the filters from the URL to the API', () => {
    stubShell([row('a')]);
    mountPage(`${ROUTE.entry}?status=suggested&method=ai&confidence=low&source=fineli&density=yes&unitWeight=no&q=apple`);

    cy.wait('@list').then((call) => {
      const query = searchParams(call);
      expect(query.get('status')).to.eq('suggested');
      expect(query.get('method')).to.eq('ai');
      expect(query.get('confidence')).to.eq('low');
      expect(query.get('source')).to.eq('fineli');
      expect(query.get('hasDensity')).to.eq('true');
      expect(query.get('needsUnitWeight')).to.eq('false');
      expect(query.get('q')).to.eq('apple');
      expect(query.get('pageSize')).to.eq('50');
    });
    dc('nutrition-filter-status').should('have.value', 'suggested');
    dc('nutrition-filter-method').should('have.value', 'ai');
    dc('nutrition-filter-confidence').should('have.value', 'low');
    dc('nutrition-filter-density').should('have.value', 'yes');
    dc('nutrition-filter-unit-weight').should('have.value', 'no');
    dc('nutrition-search').should('have.value', 'apple');
  });

  it('a default request asks for pending rows only', () => {
    stubShell([row('a')]);
    mountPage();

    cy.wait('@list').then((call) => {
      expect(searchParams(call).get('status')).to.eq('pending');
      expect(searchParams(call).has('q')).to.eq(false);
      expect(searchParams(call).has('source')).to.eq(false);
    });
  });

  it('changing a filter writes it to the URL and reloads the list; the default value is dropped again', () => {
    stubShell([row('a')]);
    mountPage();
    cy.wait('@list');

    dc('nutrition-filter-method').select('ai');
    cy.wait('@list').then((call) => {
      expect(searchParams(call).get('method')).to.eq('ai');
    });
    dc('probe').should('contain.text', 'method=ai');

    dc('nutrition-filter-status').select('suggested');
    dc('probe').should('contain.text', 'status=suggested').and('contain.text', 'method=ai');

    dc('nutrition-filter-method').select('any');
    dc('probe').should('not.contain.text', 'method=');
  });

  it('typing in the search box waits for the pause, then puts q in the URL and the request', () => {
    stubShell([row('a')]);
    mountPage();
    cy.wait('@list');

    dc('nutrition-search').type('pear');

    dc('probe').should('contain.text', 'q=pear');
    cy.wait('@list').then((call) => {
      expect(searchParams(call).get('q')).to.eq('pear');
    });
  });

  it('shows the empty state, and an error view with Try again on a failed list', () => {
    stubShell([]);
    mountPage();
    dc('nutrition-empty').should('have.text', t('en', 'admin.nutrition.empty'));
  });

  it('a failed list shows the shared error view', () => {
    cy.intercept({ method: 'GET', pathname: `${API}/stats` }, { body: STATS });
    cy.intercept({ method: 'GET', pathname: `${API}/sources` }, { body: SOURCES });
    cy.intercept({ method: 'GET', pathname: `${API}/products` }, problemResponse(500, 'server-error')).as('list');
    mountPage();

    cy.wait('@list');
    dc('nutrition-table').should('not.exist');
    cy.contains('button', t('en', 'errors.retry')).should('be.visible');
  });
});

// ---------------------------------------------------------------------------------------------------------------

describe('NutritionPage: the detail panel', () => {
  it('opening a row puts ?product= in the URL, loads the detail and Close removes it', () => {
    const a = row('a');
    stubShell([a]);
    stubDetail(a);
    mountPage();

    dc('nutrition-row-open').click();

    dc('probe').should('contain.text', `product=${a.productId}`);
    cy.wait('@detail');
    dc('nutrition-detail').should('be.visible');
    dc('nutrition-detail-title').should('have.text', 'Product a');
    dc('nutrition-detail-status').should('have.text', t('en', 'admin.nutrition.status.suggested'));
    dc('nutrition-food-credit').should('contain.text', 'Fineli');
    dc('nutrition-source-attribution').should('have.text', 'Fineli attribution text');
    dc('nutrition-candidate').should('have.length', 1);
    dc('nutrition-unit-ok').should('be.visible');
    dc('nutrition-recipe').should('have.length', 1).and('contain.text', 'Apple pie');

    dc('nutrition-detail-close').click();
    dc('nutrition-detail').should('not.exist');
    dc('probe').should('not.contain.text', 'product=');
  });

  it('?product= in the address opens the detail on arrival', () => {
    const a = row('a');
    stubShell([a]);
    stubDetail(a);
    mountPage(`${ROUTE.entry}?product=${a.productId}`);

    cy.wait('@detail');
    dc('nutrition-detail-title').should('have.text', 'Product a');
  });

  it('a product with no food says so and offers no Confirm', () => {
    const a = row('a', { food: null, profile: { ...row('a').profile, status: 'unmatched', method: null } });
    stubShell([a]);
    stubDetail(a, { food: null, candidates: [], unitWeights: [], units: [] });
    mountPage(`${ROUTE.entry}?product=${a.productId}`);

    dc('nutrition-no-food').should('have.text', t('en', 'admin.nutrition.detail.noFood'));
    dc('nutrition-action-confirm').should('be.disabled');
    dc('nutrition-unit-weights-empty').should('be.visible');
  });

  it('an AI suggestion shows its confidence and reason', () => {
    const a = row('a', { profile: { ...row('a').profile, method: 'ai', aiConfidence: 'low', aiReason: 'Only the head word matched.' } });
    stubShell([a]);
    stubDetail(a);
    mountPage(`${ROUTE.entry}?product=${a.productId}`);

    dc('nutrition-ai-reason').should('contain.text', 'Only the head word matched.');
  });
});

// ---------------------------------------------------------------------------------------------------------------

describe('NutritionPage: preview before save', () => {
  it('Confirm shows the before/after preview and sends nothing until "Save change"', () => {
    const a = row('a');
    stubShell([a]);
    stubDetail(a);
    cy.intercept({ method: 'POST', pathname: `${API}/products/${a.productId}/preview` }, { body: PREVIEW }).as('preview');
    cy.intercept({ method: 'POST', pathname: `${API}/products/${a.productId}/confirm` }, { body: { product: row('a'), unitWeights: [], recipesMarkedStale: 2 } }).as('confirm');
    mountPage(`${ROUTE.entry}?product=${a.productId}`);
    cy.wait('@detail');

    dc('nutrition-action-confirm').click();

    cy.wait('@preview').its('request.body').should('deep.include', { confirm: true });
    dc('nutrition-preview').should('be.visible');
    dc('nutrition-preview-recipe').should('have.length', 1).and('contain.text', 'Apple pie');
    dc('nutrition-preview-apply').should('be.enabled');
    cy.get('@confirm.all').should('have.length', 0);

    dc('nutrition-preview-cancel').click();
    dc('nutrition-preview').should('not.exist');
    cy.get('@confirm.all').should('have.length', 0);

    dc('nutrition-action-confirm').click();
    cy.wait('@preview');
    dc('nutrition-preview-apply').click();

    cy.wait('@confirm').its('request.body').should('deep.equal', { rowVersion: a.rowVersion });
    dc('nutrition-preview').should('not.exist');
    cy.contains(t('en', 'admin.nutrition.saved', { count: 2 })).should('be.visible');
  });

  it('a food candidate previews the food change and saves it with the row version', () => {
    const a = row('a');
    const other = { ...FOOD, foodId: 'food-pear', sourceFoodId: '22', names: { bg: 'Круша', en: 'Pear', fi: 'Päärynä' } };
    stubShell([a]);
    stubDetail(a, { candidates: [{ food: FOOD, score: 90, tier: 'exact', isCurrent: true } as never, { food: other, score: 60, tier: 'head', isCurrent: false } as never] });
    cy.intercept({ method: 'POST', pathname: `${API}/products/${a.productId}/preview` }, { body: PREVIEW }).as('preview');
    cy.intercept({ method: 'PUT', pathname: `${API}/products/${a.productId}/food` }, { body: { product: a, unitWeights: [], recipesMarkedStale: 0 } }).as('food');
    mountPage(`${ROUTE.entry}?product=${a.productId}`);
    cy.wait('@detail');

    dc('nutrition-candidate-use').first().should('be.disabled');
    dc('nutrition-candidate-use').last().click();
    cy.wait('@preview').its('request.body').should('deep.include', { foodId: 'food-pear' });
    cy.get('@food.all').should('have.length', 0);
    dc('nutrition-preview-apply').click();

    cy.wait('@food').its('request.body').should('deep.equal', { rowVersion: a.rowVersion, foodId: 'food-pear' });
    cy.contains(t('en', 'admin.nutrition.savedPlain')).should('be.visible');
  });

  it('the density is previewed first and saved with a comma or a dot', () => {
    const a = row('a');
    stubShell([a]);
    stubDetail(a);
    cy.intercept({ method: 'POST', pathname: `${API}/products/${a.productId}/preview` }, { body: PREVIEW }).as('preview');
    cy.intercept({ method: 'PUT', pathname: `${API}/products/${a.productId}/density` }, { body: { product: a, unitWeights: [], recipesMarkedStale: 0 } }).as('density');
    mountPage(`${ROUTE.entry}?product=${a.productId}`);
    cy.wait('@detail');

    dc('nutrition-density-save').should('be.disabled');
    dc('nutrition-density-input').type('0,85');
    dc('nutrition-density-save').click();
    cy.wait('@preview').its('request.body').should('deep.include', { densityGPerMl: 0.85 });
    dc('nutrition-preview-apply').click();

    cy.wait('@density').its('request.body').should('deep.equal', { rowVersion: a.rowVersion, densityGPerMl: 0.85 });
  });

  it('Reset asks for confirmation before it sends anything', () => {
    const a = row('a');
    stubShell([a]);
    stubDetail(a);
    cy.intercept({ method: 'POST', pathname: `${API}/products/${a.productId}/reset` }, { body: { product: a, unitWeights: [], recipesMarkedStale: 1 } }).as('reset');
    mountPage(`${ROUTE.entry}?product=${a.productId}`);
    cy.wait('@detail');

    dc('nutrition-action-reset').click();
    dc('nutrition-reset-dialog').should('be.visible');
    dc('nutrition-reset-cancel').click();
    cy.get('@reset.all').should('have.length', 0);

    dc('nutrition-action-reset').click();
    dc('nutrition-reset-confirm').click();
    cy.wait('@reset').its('request.body').should('deep.equal', { rowVersion: a.rowVersion });
  });
});

// ---------------------------------------------------------------------------------------------------------------

describe('NutritionPage: unit weights', () => {
  it('the add form never offers a mass unit, "as needed" or "to taste", and offers every other unit not yet set', () => {
    const a = row('a');
    stubShell([a]);
    stubDetail(a);
    mountPage(`${ROUTE.entry}?product=${a.productId}`);
    cy.wait('@detail');

    dc('nutrition-unit-weight-add-unit')
      .find('option')
      .then((options) => {
        const values = [...options].map((option) => (option as HTMLOptionElement).value).filter((value) => value !== '');
        for (const banned of MASS_AND_NON_WEIGHABLE) expect(values, banned).not.to.include(banned);
        expect(values).not.to.include('piece'); // already has a weight
        expect(values).to.include('clove').and.to.include('tablespoon');
        expect(values.length).to.eq(UNIT_WEIGHT_UNITS.length - 1);
      });
  });

  it('adding a weight goes through the preview and saves with the unit in the path', () => {
    const a = row('a');
    stubShell([a]);
    stubDetail(a);
    cy.intercept({ method: 'POST', pathname: `${API}/products/${a.productId}/preview` }, { body: PREVIEW }).as('preview');
    cy.intercept({ method: 'PUT', pathname: `${API}/products/${a.productId}/unit-weights/clove` }, { body: { product: a, unitWeights: [], recipesMarkedStale: 0 } }).as('save');
    mountPage(`${ROUTE.entry}?product=${a.productId}`);
    cy.wait('@detail');

    dc('nutrition-unit-weight-add-submit').should('be.disabled');
    dc('nutrition-unit-weight-add-unit').select('clove');
    dc('nutrition-unit-weight-add-grams').type('5');
    dc('nutrition-unit-weight-add-submit').click();

    cy.wait('@preview').its('request.body.unitWeights').should('deep.equal', [{ unit: 'clove', gramsPerUnit: 5 }]);
    cy.get('@save.all').should('have.length', 0);
    dc('nutrition-preview-apply').click();
    cy.wait('@save').its('request.body').should('deep.equal', { rowVersion: a.rowVersion, gramsPerUnit: 5 });
  });

  it('confirming a suggested weight sends the stored value (gramsPerUnit null), editing sends the typed one', () => {
    const a = row('a');
    stubShell([a]);
    stubDetail(a);
    cy.intercept({ method: 'POST', pathname: `${API}/products/${a.productId}/preview` }, { body: PREVIEW }).as('preview');
    cy.intercept({ method: 'PUT', pathname: `${API}/products/${a.productId}/unit-weights/piece` }, { body: { product: a, unitWeights: [], recipesMarkedStale: 0 } }).as('save');
    mountPage(`${ROUTE.entry}?product=${a.productId}`);
    cy.wait('@detail');

    dc('nutrition-unit-weight-confirm').click();
    cy.wait('@preview').its('request.body.unitWeights').should('deep.equal', [{ unit: 'piece', gramsPerUnit: 150 }]);
    dc('nutrition-preview-apply').click();
    cy.wait('@save').its('request.body').should('deep.equal', { rowVersion: a.rowVersion, gramsPerUnit: null });
  });

  it('Delete asks first, then sends the row version in the query string', () => {
    const a = row('a');
    stubShell([a]);
    stubDetail(a);
    cy.intercept({ method: 'DELETE', pathname: `${API}/products/${a.productId}/unit-weights/piece` }, { body: { product: a, unitWeights: [], recipesMarkedStale: 0 } }).as('delete');
    mountPage(`${ROUTE.entry}?product=${a.productId}`);
    cy.wait('@detail');

    dc('nutrition-unit-weight-delete').click();
    dc('nutrition-weight-delete-dialog').should('be.visible');
    dc('nutrition-weight-delete-cancel').click();
    cy.get('@delete.all').should('have.length', 0);

    dc('nutrition-unit-weight-delete').click();
    dc('nutrition-weight-delete-confirm').click();
    cy.wait('@delete').its('request.url').should('contain', `rowVersion=${a.rowVersion}`);
  });
});

// ---------------------------------------------------------------------------------------------------------------

describe('NutritionPage: server errors are translated', () => {
  function applyConfirmWith(response: ReturnType<typeof problemResponse>) {
    const a = row('a');
    stubShell([a]);
    stubDetail(a);
    cy.intercept({ method: 'POST', pathname: `${API}/products/${a.productId}/preview` }, { body: PREVIEW }).as('preview');
    cy.intercept({ method: 'POST', pathname: `${API}/products/${a.productId}/confirm` }, response).as('confirm');
    mountPage(`${ROUTE.entry}?product=${a.productId}`);
    cy.wait('@detail');
    dc('nutrition-action-confirm').click();
    cy.wait('@preview');
    dc('nutrition-preview-apply').click();
    cy.wait('@confirm');
  }

  it('412: says someone else changed the product, closes the preview and reloads the current state', () => {
    applyConfirmWith(problemResponse(412, 'precondition-failed'));

    dc('nutrition-error').should('have.text', t('en', 'admin.nutrition.errors.stale')).and('have.attr', 'role', 'alert');
    dc('nutrition-preview').should('not.exist');
    cy.get('@detail.all').should('have.length.greaterThan', 1);
  });

  it('409 nutrition-nothing-to-confirm', () => {
    applyConfirmWith(problemResponse(409, 'conflict', { code: 'nutrition-nothing-to-confirm' }));

    dc('nutrition-preview-error').should('have.text', t('en', 'admin.nutrition.errors.nothingToConfirm'));
  });

  it('409 nutrition-food-unusable', () => {
    applyConfirmWith(problemResponse(409, 'conflict', { code: 'nutrition-food-unusable' }));

    dc('nutrition-preview-error').should('have.text', t('en', 'admin.nutrition.errors.foodUnusable'));
  });

  it('503 nutrition-review-unavailable', () => {
    applyConfirmWith(problemResponse(503, 'service-unavailable', { code: 'nutrition-review-unavailable' }));

    dc('nutrition-preview-error').should('have.text', t('en', 'admin.nutrition.errors.unavailable'));
  });

  it('the stats failing shows its own message and leaves the queue usable', () => {
    cy.intercept({ method: 'GET', pathname: `${API}/stats` }, problemResponse(503, 'service-unavailable', { code: 'nutrition-review-unavailable' })).as('stats');
    cy.intercept({ method: 'GET', pathname: `${API}/sources` }, { body: SOURCES });
    cy.intercept({ method: 'GET', pathname: `${API}/products` }, { body: page([row('a')]) });
    mountPage();

    dc('nutrition-stats-error').should('have.text', t('en', 'admin.nutrition.errors.unavailable'));
    dc('nutrition-row').should('have.length', 1);
  });
});

// ---------------------------------------------------------------------------------------------------------------

describe('NutritionPage: bulk confirm', () => {
  const rows = (count: number) => Array.from({ length: count }, (_, index) => row(String(index)));

  it('only suggested rows can be ticked, and the button counts the selection', () => {
    stubShell([row('a'), row('b', { profile: { ...row('b').profile, status: 'confirmed' } })]);
    mountPage();

    dc('nutrition-bulk-confirm').should('be.disabled');
    dc('nutrition-row-select').last().should('be.disabled');
    dc('nutrition-row-select').first().check({ force: true });
    dc('nutrition-bulk-confirm').should('be.enabled').and('contain.text', t('en', 'admin.nutrition.bulk.button', { count: 1, max: 100 }));
  });

  it('the dialog asks first; Cancel sends nothing; Confirm posts the ticked rows with their versions and shows the result', () => {
    const items = rows(3) as [NutritionReviewRowDto, NutritionReviewRowDto, NutritionReviewRowDto];
    const response: ConfirmNutritionBulkResponse = {
      confirmed: [
        { productId: items[0].productId, rowVersion: 'n0', status: 'confirmed' },
        { productId: items[1].productId, rowVersion: 'n1', status: 'confirmed' },
      ],
      notFound: [],
      skipped: [{ productId: items[2].productId, reason: 'conflict' }],
      recipesMarkedStale: 4,
    } as ConfirmNutritionBulkResponse;
    stubShell(items);
    cy.intercept({ method: 'POST', pathname: `${API}/products/confirm` }, { body: response }).as('bulk');
    mountPage();

    dc('nutrition-select-suggested').click();
    dc('nutrition-bulk-confirm').click();
    dc('nutrition-bulk-dialog').should('be.visible');
    dc('nutrition-bulk-cancel').click();
    cy.get('@bulk.all').should('have.length', 0);

    dc('nutrition-bulk-confirm').click();
    dc('nutrition-bulk-confirm-yes').click();

    cy.wait('@bulk').its('request.body.items').should('deep.equal', items.map((item) => ({ productId: item.productId, rowVersion: item.rowVersion })));
    dc('nutrition-bulk-result')
      .should('contain.text', t('en', 'admin.nutrition.bulk.confirmed', { count: 2 }))
      .and('contain.text', t('en', 'admin.nutrition.bulk.reason.conflict'));
    dc('nutrition-bulk-confirm').should('be.disabled');
  });

  it('"Select suggested" stops at 100 rows; the 101st checkbox stays off and the request carries exactly 100', () => {
    const items = rows(120);
    stubShell(items);
    cy.intercept({ method: 'POST', pathname: `${API}/products/confirm` }, { body: { confirmed: [], notFound: [], skipped: [], recipesMarkedStale: 0 } }).as('bulk');
    mountPage();

    dc('nutrition-select-suggested').click();

    dc('nutrition-bulk-confirm').should('contain.text', t('en', 'admin.nutrition.bulk.button', { count: 100, max: 100 }));
    dc('nutrition-row-select').eq(100).should('be.disabled').and('not.be.checked');
    dc('nutrition-row-select').eq(99).should('be.checked');
    dc('nutrition-bulk-confirm').click();
    dc('nutrition-bulk-confirm-yes').click();
    cy.wait('@bulk').its('request.body.items').should('have.length', 100);
  });

  it('a failed bulk call shows its translated message and closes the dialog', () => {
    stubShell([row('a')]);
    cy.intercept({ method: 'POST', pathname: `${API}/products/confirm` }, problemResponse(503, 'service-unavailable', { code: 'nutrition-review-unavailable' })).as('bulk');
    mountPage();

    dc('nutrition-select-suggested').click();
    dc('nutrition-bulk-confirm').click();
    dc('nutrition-bulk-confirm-yes').click();

    cy.wait('@bulk');
    dc('nutrition-bulk-error').should('have.text', t('en', 'admin.nutrition.errors.unavailable'));
    dc('nutrition-bulk-dialog').should('not.have.attr', 'open');
  });
});

// ---------------------------------------------------------------------------------------------------------------

describe('Admin navigation: the Nutrition link', () => {
  function mountLayout(canReviewNutrition: boolean) {
    const user = { ...ADMIN, capabilities: { ...ADMIN.capabilities, canReviewNutrition } } as typeof USER;
    cy.intercept({ method: 'GET', pathname: `${API}/stats` }, { body: STATS });
    cy.intercept({ method: 'GET', pathname: `${API}/sources` }, { body: SOURCES });
    cy.intercept({ method: 'GET', pathname: `${API}/products` }, { body: page([row('a')]) });
    const layout = createElement(
      Routes,
      null,
      createElement(Route, { element: createElement(AdminLayout) }, createElement(Route, { path: 'nutrition', element: createElement(NutritionPage) })),
    );
    mountConnected('en', layout, { user, route: { path: '/:lang/admin/*', entry: '/en/admin/nutrition' } });
  }

  it('is shown when the account has canReviewNutrition', () => {
    mountLayout(true);

    dc('admin-nav').should('be.visible');
    dc('nutrition-nav-link').scrollIntoView().should('be.visible').and('have.text', t('en', 'admin.nav.nutrition')).and('have.attr', 'href', '/en/admin/nutrition');
  });

  it('is absent without canReviewNutrition', () => {
    mountLayout(false);

    dc('admin-nav').should('be.visible');
    dc('nutrition-nav-link').should('not.exist');
  });
});

// ---------------------------------------------------------------------------------------------------------------

describe('NutritionPage: phone layout', () => {
  it('at 390 px the page does not scroll sideways, with the queue and the detail open', () => {
    cy.viewport(390, 844);
    const a = row('a', { unitWeights: { suggested: 1, confirmed: 1 }, needsUnitWeight: true });
    stubShell([a, row('b')]);
    stubDetail(a);
    mountPage(`${ROUTE.entry}?product=${a.productId}`);

    cy.wait('@detail');
    dc('nutrition-detail').should('be.visible');
    dc('nutrition-table').should('exist');
    cy.document().then((doc) => {
      expect(doc.documentElement.scrollWidth).to.be.lte(doc.documentElement.clientWidth + 1);
    });
  });
});

// ---------------------------------------------------------------------------------------------------------------

describe('NutritionPage: select the page, confirm all', () => {
  const CONFIRM_ALL = `${API}/products/confirm-all`;

  const suggested = (key: string) => row(key);
  const aiNoMatch = (key: string, reviewed = false) =>
    row(key, { profile: { ...row(key).profile, status: 'noMatch', method: 'ai', aiConfidence: 'low' }, food: null, isDone: reviewed } as Partial<NutritionReviewRowDto>);
  const confirmed = (key: string) =>
    row(key, { profile: { ...row(key).profile, status: 'confirmed', method: 'admin', isReviewed: true }, isDone: true });

  function response(over: Partial<ConfirmNutritionAllResponse> = {}): ConfirmNutritionAllResponse {
    return {
      scope: 'suggested',
      dryRun: false,
      matched: 0,
      lowConfidence: 0,
      unusableFood: 0,
      confirmed: 0,
      skipped: { notSuggested: 0, alreadyReviewed: 0, foodUnusable: 0, conflict: 0 },
      notFound: 0,
      recipesMarkedStale: 0,
      remaining: 0,
      ...over,
    };
  }

  /** Answers a dry run with `dry` and the real calls one by one with `calls` (the last one repeats). */
  function stubConfirmAll(dry: ConfirmNutritionAllResponse, calls: ConfirmNutritionAllResponse[], delayMs = 0) {
    const counter = { real: 0 };
    cy.intercept({ method: 'POST', pathname: CONFIRM_ALL }, (req) => {
      if ((req.body as { dryRun?: boolean }).dryRun === true) {
        req.alias = 'dry';
        req.reply({ body: dry });
        return Promise.resolve();
      }
      req.alias = 'confirmAll';
      const body = calls[Math.min(counter.real, calls.length - 1)];
      counter.real += 1;
      const wait = counter.real === 1 ? delayMs : 0;
      return new Promise<void>((resolve) => {
        setTimeout(() => {
          req.reply({ body });
          resolve();
        }, wait);
      });
    });
    return counter;
  }

  it('the header tick selects every suggested and unreviewed AI no-match row, and only those', () => {
    stubShell([suggested('a'), aiNoMatch('b'), aiNoMatch('c', true), confirmed('d')]);
    mountPage();

    dc('nutrition-select-page').should('not.be.checked').and('be.enabled');
    dc('nutrition-select-page').check({ force: true });

    dc('nutrition-row-select').eq(0).should('be.checked');
    dc('nutrition-row-select').eq(1).should('be.checked');
    dc('nutrition-row-select').eq(2).should('not.be.checked').and('be.disabled');
    dc('nutrition-row-select').eq(3).should('not.be.checked').and('be.disabled');
    dc('nutrition-select-page').should('be.checked');
    dc('nutrition-bulk-confirm').should('contain.text', t('en', 'admin.nutrition.bulk.button', { count: 2, max: 100 }));

    dc('nutrition-select-page').uncheck({ force: true });
    dc('nutrition-row-select').eq(0).should('not.be.checked');
    dc('nutrition-row-select').eq(1).should('not.be.checked');
    dc('nutrition-bulk-confirm').should('be.disabled');
  });

  it('a partial selection leaves the header tick indeterminate; ticking it then selects the page', () => {
    stubShell([suggested('a'), suggested('b')]);
    mountPage();

    dc('nutrition-row-select').first().check({ force: true });

    dc('nutrition-select-page').should('not.be.checked').and('have.prop', 'indeterminate', true);
    dc('nutrition-select-page').check({ force: true });
    dc('nutrition-select-page').should('be.checked').and('have.prop', 'indeterminate', false);
    dc('nutrition-row-select').each(($box) => {
      expect($box.prop('checked')).to.eq(true);
    });
  });

  it('the header tick is disabled when no row on the page can be confirmed', () => {
    stubShell([confirmed('a'), aiNoMatch('b', true)]);
    mountPage();

    dc('nutrition-select-page').should('be.disabled');
  });

  it('changing the page or a filter clears the ticks', () => {
    stubShell([suggested('a'), suggested('b')], 120);
    mountPage();

    dc('nutrition-select-page').check({ force: true });
    dc('nutrition-bulk-confirm').should('be.enabled');
    dc('nutrition-pagination-next').click();
    dc('nutrition-pagination-page').should('contain.text', '2');
    dc('nutrition-select-page').should('not.be.checked');
    dc('nutrition-bulk-confirm').should('be.disabled');

    dc('nutrition-select-page').check({ force: true });
    dc('nutrition-filter-method').select('ai');
    dc('nutrition-row-select').first().should('not.be.checked');
    dc('nutrition-bulk-confirm').should('be.disabled');
  });

  it('"Confirm all suggested" dry-runs with the current filters (no page), counts, warns about low confidence; Cancel sends no real call', () => {
    stubShell([suggested('a')]);
    const counter = stubConfirmAll(response({ dryRun: true, matched: 7, lowConfidence: 3, remaining: 7 }), [response()]);
    mountPage(`${ROUTE.entry}?status=suggested&method=ai&confidence=low&source=fineli&density=yes&unitWeight=no&q=apple`);

    dc('nutrition-confirm-all-suggested').click();

    cy.wait('@dry').its('request.body').should('deep.equal', {
      status: 'suggested',
      method: 'ai',
      confidence: 'low',
      source: 'fineli',
      hasDensity: true,
      needsUnitWeight: false,
      q: 'apple',
      scope: 'suggested',
      dryRun: true,
    });
    dc('nutrition-confirm-all-dialog').should('be.visible');
    dc('nutrition-confirm-all-count').should('contain.text', '7');
    dc('nutrition-confirm-all-low-confidence').should('contain.text', '3');
    dc('nutrition-confirm-all-yes').should('contain.text', t('en', 'admin.nutrition.bulkAll.confirmYes', { count: 7 }));

    dc('nutrition-confirm-all-cancel').click();

    dc('nutrition-confirm-all-dialog').should('not.have.attr', 'open');
    cy.wrap(counter).its('real').should('eq', 0);
  });

  it('no low-confidence warning when none of the matches is a low pick', () => {
    stubShell([suggested('a')]);
    stubConfirmAll(response({ dryRun: true, matched: 4, lowConfidence: 0, remaining: 4 }), [response()]);
    mountPage();

    dc('nutrition-confirm-all-suggested').click();

    dc('nutrition-confirm-all-count').should('be.visible');
    dc('nutrition-confirm-all-low-confidence').should('not.exist');
  });

  it('Confirm loops until remaining is 0, shows the progress and the result, and reloads the queue', () => {
    stubShell([suggested('a')]);
    stubConfirmAll(
      response({ dryRun: true, matched: 5, remaining: 5 }),
      [response({ matched: 5, confirmed: 3, remaining: 2, recipesMarkedStale: 6 }), response({ matched: 2, confirmed: 2, remaining: 0, recipesMarkedStale: 4 })],
      400,
    );
    mountPage();
    cy.wait('@list');

    dc('nutrition-confirm-all-suggested').click();
    dc('nutrition-confirm-all-yes').click();

    dc('nutrition-confirm-all-progress').should('be.visible');
    dc('nutrition-confirm-all-stop').should('be.visible');
    cy.wait('@confirmAll').its('request.body').should('deep.equal', { status: 'pending', method: 'any', confidence: 'any', scope: 'suggested', dryRun: false });
    cy.wait('@confirmAll');
    dc('nutrition-bulk-result')
      .should('contain.text', t('en', 'admin.nutrition.bulk.confirmed', { count: 5 }))
      .and('contain.text', t('en', 'admin.nutrition.bulkAll.recipesStale', { count: 10 }));
    dc('nutrition-confirm-all-dialog').should('not.have.attr', 'open');
    cy.get('@confirmAll.all').should('have.length', 2);
    cy.get('@list.all').should('have.length.greaterThan', 1);
  });

  it('"Confirm all" sends scope all', () => {
    stubShell([suggested('a')]);
    stubConfirmAll(response({ scope: 'all', dryRun: true, matched: 2, remaining: 2 }), [response({ scope: 'all', matched: 2, confirmed: 2, remaining: 0 })]);
    mountPage();

    dc('nutrition-confirm-all').click();

    cy.wait('@dry').its('request.body.scope').should('eq', 'all');
    dc('nutrition-confirm-all-yes').click();
    cy.wait('@confirmAll').its('request.body').should('include', { scope: 'all', dryRun: false });
    dc('nutrition-bulk-result').should('contain.text', t('en', 'admin.nutrition.bulk.confirmed', { count: 2 }));
  });

  it('nothing to confirm shows the message and only a Close button', () => {
    stubShell([suggested('a')]);
    const counter = stubConfirmAll(response({ dryRun: true, matched: 0, remaining: 0 }), [response()]);
    mountPage();

    dc('nutrition-confirm-all').click();

    dc('nutrition-confirm-all-nothing').should('contain.text', t('en', 'admin.nutrition.bulkAll.nothing'));
    dc('nutrition-confirm-all-yes').should('not.exist');
    dc('nutrition-confirm-all-cancel').should('contain.text', t('en', 'common.close')).click();
    dc('nutrition-confirm-all-dialog').should('not.have.attr', 'open');
    cy.wrap(counter).its('real').should('eq', 0);
  });

  it('Stop ends the loop after the current call', () => {
    stubShell([suggested('a')]);
    stubConfirmAll(
      response({ dryRun: true, matched: 9, remaining: 9 }),
      [response({ matched: 9, confirmed: 3, remaining: 6 }), response({ matched: 6, confirmed: 3, remaining: 3 })],
      500,
    );
    mountPage();

    dc('nutrition-confirm-all-suggested').click();
    dc('nutrition-confirm-all-yes').click();
    dc('nutrition-confirm-all-stop').click();

    dc('nutrition-bulk-result').should('contain.text', t('en', 'admin.nutrition.bulk.confirmed', { count: 3 }));
    cy.get('@confirmAll.all').should('have.length', 1);
  });

  it('a failed confirm call shows the translated bulk error and closes the dialog', () => {
    stubShell([suggested('a')]);
    cy.intercept({ method: 'POST', pathname: CONFIRM_ALL }, (req) => {
      if ((req.body as { dryRun?: boolean }).dryRun === true) {
        req.alias = 'dry';
        req.reply({ body: response({ dryRun: true, matched: 2, remaining: 2 }) });
        return;
      }
      req.alias = 'confirmAll';
      req.reply(problemResponse(503, 'service-unavailable', { code: 'nutrition-review-unavailable' }));
    });
    mountPage();

    dc('nutrition-confirm-all-suggested').click();
    dc('nutrition-confirm-all-yes').click();

    cy.wait('@confirmAll');
    dc('nutrition-bulk-error').should('contain.text', t('en', 'admin.nutrition.errors.unavailable'));
    dc('nutrition-confirm-all-dialog').should('not.have.attr', 'open');
  });

  it('an API error on the dry run is shown in the dialog and nothing can be confirmed', () => {
    stubShell([suggested('a')]);
    cy.intercept({ method: 'POST', pathname: CONFIRM_ALL }, problemResponse(503, 'service-unavailable', { code: 'nutrition-review-unavailable' })).as('dry');
    mountPage();

    dc('nutrition-confirm-all').click();

    cy.wait('@dry');
    dc('nutrition-confirm-all-error').should('contain.text', t('en', 'admin.nutrition.errors.unavailable'));
    dc('nutrition-confirm-all-yes').should('not.exist');
  });
});

// ---------------------------------------------------------------------------------------------------------------

describe('NutritionPage: the default amount per line', () => {
  const withAmount = (grams: number | null) => {
    const a = row('a');
    return { ...a, profile: { ...a.profile, defaultAmountGrams: grams } } as NutritionReviewRowDto;
  };

  function openDetail(stored: number | null) {
    const a = withAmount(stored);
    stubShell([a]);
    stubDetail(a);
    cy.intercept({ method: 'POST', pathname: `${API}/products/${a.productId}/preview` }, { body: PREVIEW }).as('preview');
    return a;
  }

  it('Clear is disabled when nothing is stored, Review until a value is typed', () => {
    const a = openDetail(null);
    mountPage(`${ROUTE.entry}?product=${a.productId}`);
    cy.wait('@detail');

    dc('nutrition-default-amount').should('be.visible');
    dc('nutrition-default-amount-input').should('have.value', '');
    dc('nutrition-default-amount-save').should('be.disabled');
    dc('nutrition-default-amount-clear').should('be.disabled');
  });

  it('a typed value is previewed first; Apply sends the row version and the saved value is shown', () => {
    const a = withAmount(null);
    let saved = false;
    stubShell([a]);
    cy.intercept({ method: 'GET', pathname: `${API}/products/${a.productId}` }, (req) => {
      req.reply({ body: detail(saved ? withAmount(25.5) : a) });
    }).as('detail');
    cy.intercept({ method: 'POST', pathname: `${API}/products/${a.productId}/preview` }, { body: PREVIEW }).as('preview');
    cy.intercept({ method: 'PUT', pathname: `${API}/products/${a.productId}/default-amount` }, (req) => {
      saved = true;
      req.reply({ body: { product: withAmount(25.5), unitWeights: [], recipesMarkedStale: 3 } });
    }).as('amount');
    mountPage(`${ROUTE.entry}?product=${a.productId}`);
    cy.wait('@detail');

    dc('nutrition-default-amount-input').type('25.5');
    dc('nutrition-default-amount-save').should('be.enabled').click();
    cy.wait('@preview').its('request.body').should('deep.include', { defaultAmountGrams: 25.5 });
    dc('nutrition-preview').should('be.visible');
    cy.get('@amount.all').should('have.length', 0);
    dc('nutrition-preview-apply').click();

    cy.wait('@amount').its('request.body').should('deep.equal', { rowVersion: a.rowVersion, defaultAmountGrams: 25.5 });
    dc('nutrition-toast-saved').should('be.visible');
    dc('nutrition-default-amount-input').should('have.value', '25.5');
    dc('nutrition-default-amount-clear').should('be.enabled');
    dc('nutrition-default-amount-save').should('be.disabled');
  });

  it('Clear previews and sends null', () => {
    const a = openDetail(25);
    cy.intercept({ method: 'PUT', pathname: `${API}/products/${a.productId}/default-amount` }, { body: { product: withAmount(null), unitWeights: [], recipesMarkedStale: 0 } }).as('amount');
    mountPage(`${ROUTE.entry}?product=${a.productId}`);
    cy.wait('@detail');

    dc('nutrition-default-amount-input').should('have.value', '25');
    dc('nutrition-default-amount-clear').should('be.enabled').click();
    cy.wait('@preview').its('request.body').should('deep.include', { defaultAmountGrams: null });
    dc('nutrition-preview-apply').click();

    cy.wait('@amount').its('request.body').should('deep.equal', { rowVersion: a.rowVersion, defaultAmountGrams: null });
  });

  ['0', '1001', 'abc', '-3'].forEach((text) => {
    it(`"${text}" shows the error and disables Review`, () => {
      const a = openDetail(null);
      mountPage(`${ROUTE.entry}?product=${a.productId}`);
      cy.wait('@detail');

      dc('nutrition-default-amount-input').type(text);
      dc('nutrition-default-amount').should('contain.text', t('en', 'admin.nutrition.defaultAmount.invalid'));
      dc('nutrition-default-amount-save').should('be.disabled');
      cy.get('@preview.all').should('have.length', 0);
    });
  });

  it('the limits 0.1 and 1000 are accepted', () => {
    const a = openDetail(null);
    mountPage(`${ROUTE.entry}?product=${a.productId}`);
    cy.wait('@detail');

    dc('nutrition-default-amount-input').type('0.1');
    dc('nutrition-default-amount-save').should('be.enabled');
    dc('nutrition-default-amount-input').clear().type('1000');
    dc('nutrition-default-amount').should('not.contain.text', t('en', 'admin.nutrition.defaultAmount.invalid'));
    dc('nutrition-default-amount-save').should('be.enabled');
  });

  it('412: says someone else changed the product', () => {
    const a = openDetail(null);
    cy.intercept({ method: 'PUT', pathname: `${API}/products/${a.productId}/default-amount` }, problemResponse(412, 'precondition-failed')).as('amount');
    mountPage(`${ROUTE.entry}?product=${a.productId}`);
    cy.wait('@detail');

    dc('nutrition-default-amount-input').type('20');
    dc('nutrition-default-amount-save').click();
    cy.wait('@preview');
    dc('nutrition-preview-apply').click();
    cy.wait('@amount');

    dc('nutrition-error').should('have.text', t('en', 'admin.nutrition.errors.stale'));
    dc('nutrition-preview').should('not.exist');
  });

  it('the units table labels the defaultAmount path "assumed amount"', () => {
    const a = withAmount(25);
    stubShell([a]);
    stubDetail(a, {
      units: [{ unit: 'toTaste', hasAmount: false, isOptional: false, lineCount: 7, conversion: { converts: true, gramsPerUnit: 25, path: 'defaultAmount', quality: 'assumed', failure: null, costsNothing: false } }],
    } as Partial<NutritionProductDetailResponse>);
    mountPage(`${ROUTE.entry}?product=${a.productId}`);
    cy.wait('@detail');

    dc('nutrition-unit-ok').should('contain.text', t('en', 'admin.nutrition.units.path.defaultAmount'));
  });
});

// ---------------------------------------------------------------------------------------------------------------

describe('NutritionPage: yield group', () => {
  const labelled = (group: 'redMeat' | 'eggs' | 'meal', source: 'admin' | 'rule') =>
    [t('en', `admin.yieldGroup.${group}`), t('en', `admin.labelSource.${source}`), t('en', 'admin.labelConfidence.high')].join(' \u00b7 ');

  const withGroup = (yieldGroup: 'redMeat' | 'eggs' | 'meal' | null, source: 'admin' | 'rule' = 'admin', rowVersion = 'rv-a') =>
    row('a', {
      rowVersion,
      profile: {
        ...row('a').profile,
        yieldGroup,
        yieldGroupSource: yieldGroup === null ? null : source,
        yieldGroupConfidence: yieldGroup === null ? null : 'high',
      },
    });

  function open(item: NutritionReviewRowDto) {
    stubShell([item]);
    stubDetail(item);
    mountPage(`${ROUTE.entry}?product=${item.productId}`);
    cy.wait('@detail');
  }

  const PUT = { method: 'PUT', pathname: `${API}/products/p-a/yield-group` };

  it('the queue row names a set group and shows nothing without one', () => {
    stubShell([withGroup('eggs', 'rule'), row('b')]);
    mountPage();

    dc('nutrition-row').should('have.length', 2);
    dc('nutrition-row-yield-group').should('have.length', 1).and('have.text', t('en', 'admin.nutrition.yieldGroup.row', { label: labelled('eggs', 'rule') }));
  });

  it('offers "Not set" and grouped food groups; nothing to save without a change', () => {
    open(withGroup(null));

    dc('nutrition-review-yield-group-current').should('have.text', t('en', 'admin.nutrition.yieldGroup.none'));
    dc('nutrition-review-yield-group-select').find('> option').should('have.length', 1).and('have.value', '');
    dc('nutrition-review-yield-group-select')
      .find('optgroup')
      .should(($groups) => {
        expect([...$groups].map((g) => g.getAttribute('label'))).to.deep.equal(
          (['meatFish', 'eggs', 'vegetables', 'dryStarches', 'fruit', 'other'] as const).map((key) => t('en', `admin.nutrition.yieldGroup.group.${key}`)),
        );
        expect([...$groups].map((g) => g.children.length)).to.deep.equal([6, 1, 4, 13, 1, 2]);
      });
    dc('nutrition-review-yield-group-save').should('be.disabled');
  });

  it('save is off for an unchanged admin group and on for an unchanged rule group', () => {
    open(withGroup('eggs', 'admin'));
    dc('nutrition-review-yield-group-save').should('be.disabled');

    open(withGroup('eggs', 'rule'));
    dc('nutrition-review-yield-group-save').should('be.enabled');
  });

  it('saving sends PUT { yieldGroup }, and the next review action sends the new rowVersion', () => {
    const before = withGroup(null);
    const after = withGroup('redMeat', 'admin', 'rv-new');
    let saved = false;
    stubShell([before]);
    cy.intercept({ method: 'GET', pathname: `${API}/products/p-a` }, (req) => {
      // The refetch after the save is held back, so only the PUT's answer can supply the new rowVersion.
      req.reply(saved ? { body: detail(after), delay: 15000 } : { body: detail(before) });
    }).as('detail');
    cy.intercept(PUT, (req) => {
      saved = true;
      req.reply({ body: { product: after, unitWeights: [], recipesMarkedStale: 3 } });
    }).as('putYield');
    cy.intercept({ method: 'POST', pathname: `${API}/products/p-a/preview` }, { body: PREVIEW }).as('preview');
    cy.intercept({ method: 'POST', pathname: `${API}/products/p-a/confirm` }, { body: { product: after, unitWeights: [], recipesMarkedStale: 0 } }).as('confirm');
    mountPage(`${ROUTE.entry}?product=p-a`);
    cy.wait('@detail');

    dc('nutrition-review-yield-group-select').select('redMeat');
    dc('nutrition-review-yield-group-save').click();

    cy.wait('@putYield').its('request.body').should('deep.equal', { yieldGroup: 'redMeat' });
    dc('nutrition-review-yield-group-current').should('have.text', labelled('redMeat', 'admin'));
    cy.contains(t('en', 'admin.nutrition.saved', { count: 3 })).should('be.visible');

    dc('nutrition-action-confirm').click();
    cy.wait('@preview');
    dc('nutrition-preview-apply').click();
    cy.wait('@confirm').its('request.body').should('deep.equal', { rowVersion: 'rv-new' });
  });

  it('offers meal among the dry starches, saves { yieldGroup: "meal" } and shows its label', () => {
    const before = withGroup(null);
    stubShell([before]);
    let saved = false;
    cy.intercept({ method: 'GET', pathname: `${API}/products/p-a` }, (req) => {
      req.reply({ body: detail(saved ? withGroup('meal') : before) });
    }).as('detail');
    cy.intercept(PUT, (req) => {
      saved = true;
      req.reply({ body: { product: withGroup('meal'), unitWeights: [], recipesMarkedStale: 0 } });
    }).as('putYield');
    mountPage(`${ROUTE.entry}?product=p-a`);
    cy.wait('@detail');

    dc('nutrition-review-yield-group-select')
      .find(`optgroup[label="${t('en', 'admin.nutrition.yieldGroup.group.dryStarches')}"] option[value="meal"]`)
      .should('have.text', t('en', 'admin.yieldGroup.meal'));
    dc('nutrition-review-yield-group-select').select('meal');
    dc('nutrition-review-yield-group-save').click();

    cy.wait('@putYield').its('request.body').should('deep.equal', { yieldGroup: 'meal' });
    dc('nutrition-review-yield-group-current').should('have.text', labelled('meal', 'admin'));
  });

  it('"Not set" sends { yieldGroup: null }', () => {
    cy.intercept(PUT, { body: { product: withGroup(null), unitWeights: [], recipesMarkedStale: 0 } }).as('putYield');
    open(withGroup('eggs'));

    dc('nutrition-review-yield-group-select').select('');
    dc('nutrition-review-yield-group-save').click();

    cy.wait('@putYield').its('request.body').should('deep.equal', { yieldGroup: null });
  });

  it('409 nutrition-no-profile is explained next to the control', () => {
    cy.intercept(PUT, problemResponse(409, 'conflict', { code: 'nutrition-no-profile' })).as('putYield');
    open(withGroup(null));

    dc('nutrition-review-yield-group-select').select('eggs');
    dc('nutrition-review-yield-group-save').click();

    cy.wait('@putYield');
    dc('nutrition-review-yield-group-error').should('have.text', t('en', 'admin.nutrition.errors.noProfile')).and('have.attr', 'role', 'alert');
    dc('nutrition-review-yield-group-select').should('have.value', 'eggs');
  });
});
