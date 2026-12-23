/// <reference types="cypress" />
// Admin > Nutrition > Recipes (`?tab=recipes`, docs/nutrition-recipe-review-plan.md): the flagged-recipe list with its
// filters in the URL (kept apart from the Products tab), the reasons in words, Accept / Undo (the PUT body, one pending
// row, focus and announcement after a row leaves), the error codes and the empty / loading / error states. Everything is
// stubbed with cy.intercept. No visual baselines. Owner: qa-test.
import { createElement } from 'react';
import { useLocation } from 'react-router';
import type { AdminRecipeReviewRowDto } from '../../src/api/generated/model/adminRecipeReviewRowDto';
import type { RecipeNutritionReviewPageResponse } from '../../src/api/generated/model/recipeNutritionReviewPageResponse';
import { NutritionPage } from '../../src/features/admin/nutrition/NutritionPage';
import { problemResponse } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { endSession, mountConnected, USER } from '../support/mountConnected';
import { adminNutrition, CALCULATED_AT } from '../support/nutritionFixtures';

const ROUTE = { path: '/:lang/admin/nutrition', entry: '/en/admin/nutrition?tab=recipes' };
const API = '/api/v1/admin/nutrition';

const ADMIN = {
  ...USER,
  roles: ['Admin'],
  roleLevel: 'admin',
  capabilities: { ...USER.capabilities, canReviewNutrition: true, canManageRecipes: true },
} as typeof USER;

const DOMINANT = { rule: 'dominantLine' as const, value: 0.8612, productId: 'p-oil', productName: 'Olive oil' };

function row(key: string, patch: Partial<AdminRecipeReviewRowDto> = {}): AdminRecipeReviewRowDto {
  return {
    recipeId: `r-${key}`,
    slug: `recipe-${key}`,
    title: `Recipe ${key}`,
    status: 'high',
    kcalPerServing: 612.4,
    baseServings: 4,
    needsReview: true,
    canAccept: true,
    hiddenByAdmin: false,
    isStale: false,
    calculatedAt: CALCULATED_AT,
    acceptedAt: null,
    reasons: [DOMINANT],
    ...patch,
  };
}

function page(items: AdminRecipeReviewRowDto[], totalCount = items.length, number = 1): RecipeNutritionReviewPageResponse {
  return {
    items,
    status: 'highAndMedium',
    reason: 'any',
    review: 'needsReview',
    q: null,
    page: number,
    pageSize: 50,
    totalCount,
  };
}

/** The list answers with whatever `rows.current` holds at the time of the request. */
function stubList(rows: { current: AdminRecipeReviewRowDto[] }) {
  cy.intercept({ method: 'GET', pathname: `${API}/recipes` }, (req) => {
    req.reply({ body: page(rows.current) });
  }).as('list');
}

function stubProducts() {
  cy.intercept({ method: 'GET', pathname: `${API}/stats` }, { statusCode: 500, body: {} });
  cy.intercept({ method: 'GET', pathname: `${API}/sources` }, { body: { items: [] } });
  cy.intercept(
    { method: 'GET', pathname: `${API}/products` },
    { body: { items: [], status: 'pending', method: 'any', confidence: 'any', source: null, hasDensity: null, needsUnitWeight: null, q: null, page: 1, pageSize: 50, totalCount: 0 } },
  ).as('products');
}

function Probe() {
  const location = useLocation();
  return createElement('output', { 'data-cy': 'probe' }, location.search);
}

function mountPage(query = '', lang: 'en' | 'bg' | 'fi' = 'en') {
  return mountConnected(lang, createElement('div', null, createElement(NutritionPage), createElement(Probe)), {
    user: ADMIN,
    route: { ...ROUTE, entry: `/${lang}/admin/nutrition?tab=recipes${query}` },
  });
}

const params = (interception: { request: { url: string } }) => new URL(interception.request.url).searchParams;

const rowOf = (key: string) => cy.get(`[data-cy="nutrition-recipe-row"][data-recipe-id="r-${key}"]`);

afterEach(endSession);

describe('Recipes tab: filters and search', () => {
  it('opening the tab → High and Estimated, any reason, needs review, page 1', () => {
    stubList({ current: [row('a')] });
    mountPage();

    cy.wait('@list').then((call) => {
      expect(Object.fromEntries(params(call))).to.deep.equal({
        status: 'highAndMedium',
        reason: 'any',
        review: 'needsReview',
        page: '1',
        lang: 'en',
      });
    });
    dc('nutrition-recipe-tabs-tab-recipes').should('have.attr', 'aria-selected', 'true');
    dc('nutrition-recipe-filter-status').should('have.value', 'highAndMedium');
    dc('nutrition-recipe-filter-reason').should('have.value', 'any');
    dc('nutrition-recipe-filter-review').should('have.value', 'needsReview');
    dc('nutrition-recipe-search').should('have.value', '');
    dc('nutrition-recipe-count').should('have.text', t('en', 'admin.nutrition.review.count', { count: 1 }));
  });

  it('the URL already has filters → the controls and the request follow it', () => {
    stubList({ current: [row('a')] });
    mountPage('&rStatus=low&rReason=energyPerServing&rReview=all&rQ=soup');

    cy.wait('@list').then((call) => {
      const query = params(call);
      expect(query.get('status')).to.eq('low');
      expect(query.get('reason')).to.eq('energyPerServing');
      expect(query.get('review')).to.eq('all');
      expect(query.get('q')).to.eq('soup');
    });
    dc('nutrition-recipe-filter-status').should('have.value', 'low');
    dc('nutrition-recipe-filter-reason').should('have.value', 'energyPerServing');
    dc('nutrition-recipe-filter-review').should('have.value', 'all');
    dc('nutrition-recipe-search').should('have.value', 'soup');
  });

  it('changing filters and typing → URL and request follow; default values leave the URL', () => {
    stubList({ current: [row('a')] });
    mountPage();
    cy.wait('@list');

    dc('nutrition-recipe-filter-status').select('low');
    dc('probe').should('contain.text', 'rStatus=low');
    dc('nutrition-recipe-filter-reason').select('dominantLine');
    dc('probe').should('contain.text', 'rReason=dominantLine');
    dc('nutrition-recipe-filter-review').select('accepted');
    dc('probe').should('contain.text', 'rReview=accepted');
    dc('nutrition-recipe-search').type('pie');
    dc('probe').should('contain.text', 'rQ=pie');
    cy.get('@list.all').should((calls) => {
      const last = params((calls as unknown as { request: { url: string } }[]).at(-1)!);
      expect(last.get('status')).to.eq('low');
      expect(last.get('reason')).to.eq('dominantLine');
      expect(last.get('review')).to.eq('accepted');
      expect(last.get('q')).to.eq('pie');
    });

    dc('nutrition-recipe-filter-status').select('highAndMedium');
    dc('nutrition-recipe-filter-reason').select('any');
    dc('nutrition-recipe-filter-review').select('needsReview');
    dc('nutrition-recipe-search').clear();
    dc('probe').should('have.text', '?tab=recipes');
  });

  it('a filter change goes back to page 1; the pager asks for the next page', () => {
    cy.intercept({ method: 'GET', pathname: `${API}/recipes` }, (req) => {
      const number = Number(new URL(req.url).searchParams.get('page'));
      req.reply({ body: page([row(`p${number}`)], 120, number) });
    }).as('list');
    mountPage();

    dc('nutrition-recipe-pagination-page').should('have.text', t('en', 'admin.queue.pageOf', { page: 1, total: 3 }));
    dc('nutrition-recipe-pagination-next').click();
    dc('probe').should('contain.text', 'rPage=2');
    rowOf('p2').should('exist');

    dc('nutrition-recipe-filter-status').select('low');
    dc('probe').should('contain.text', 'rStatus=low').and('not.contain.text', 'rPage');
    rowOf('p1').should('exist');
  });

  it('the two tabs keep their own filters and do not send each other\'s', () => {
    stubList({ current: [row('a')] });
    stubProducts();
    mountPage('&rStatus=low&rQ=soup&rPage=1');
    cy.wait('@list');

    dc('nutrition-recipe-tabs-tab-products').click();
    cy.wait('@products').then((call) => {
      const query = params(call);
      expect(query.get('status')).to.eq('pending');
      expect(query.has('q')).to.eq(false);
      expect(query.has('reason')).to.eq(false);
    });
    dc('nutrition-recipe-tab').should('not.exist');
    dc('nutrition-filter-status').select('suggested');
    dc('nutrition-search').type('pear');
    dc('probe').should('contain.text', 'status=suggested').and('contain.text', 'q=pear').and('contain.text', 'rQ=soup');

    dc('nutrition-recipe-tabs-tab-recipes').click();
    dc('nutrition-recipe-search').should('have.value', 'soup');
    dc('nutrition-recipe-filter-status').should('have.value', 'low');
    cy.get('@list.all').should((calls) => {
      for (const call of calls as unknown as { request: { url: string } }[]) {
        expect(params(call).get('status')).to.eq('low');
        expect(params(call).get('q')).to.eq('soup');
      }
    });
  });
});

describe('Recipes tab: rows', () => {
  it('a row → title, status, kcal and servings, the reason with its ingredient and share, and the links', () => {
    stubList({ current: [row('a'), row('b', { status: 'medium', baseServings: 1, kcalPerServing: 3324.4, reasons: [{ rule: 'energyPerServing', value: 3324.4, productId: null, productName: null }] })] });
    mountPage();

    rowOf('a').within(() => {
      dc('nutrition-recipe-row-title').should('have.text', 'Recipe a');
      dc('nutrition-recipe-row-status').should('have.text', t('en', 'admin.nutrition.preview.status.high'));
      dc('nutrition-recipe-row-values').should('have.text', '612 kcal per serving \u00b7 4 servings');
      dc('nutrition-recipe-row-reasons-item').should('have.text', 'Olive oil gives 86% of the energy');
      dc('nutrition-recipe-edit').should('have.attr', 'href', '/en/admin/recipes/r-a');
      dc('nutrition-recipe-open').should('have.attr', 'href', '/en/recipes/recipe-a');
      dc('nutrition-recipe-accept').should('have.text', t('en', 'admin.nutrition.review.accept'));
    });
    rowOf('b').within(() => {
      dc('nutrition-recipe-row-values').should('have.text', '3,324 kcal per serving \u00b7 1 serving');
      dc('nutrition-recipe-row-reasons-item').should('have.text', '3,324 kcal per serving (1 serving)');
    });
    dc('nutrition-recipe-count').should('have.text', '2 recipes');
  });

  it('several reasons, plural servings and reasons without details → sentences without numbers', () => {
    stubList({
      current: [
        row('a', {
          reasons: [
            { rule: 'energyPerServing', value: 12, productId: null, productName: null },
            { rule: 'energyDensity', value: 950, productId: null, productName: null },
            { rule: 'dominantLine', value: 0.9, productId: null, productName: null },
          ],
        }),
        row('b', {
          reasons: [
            { rule: 'energyPerServing', value: null, productId: null, productName: null },
            { rule: 'energyDensity', value: null, productId: null, productName: null },
            { rule: 'dominantLine', value: null, productId: null, productName: null },
          ],
        }),
      ],
    });
    mountPage();

    rowOf('a').find('[data-cy="nutrition-recipe-row-reasons-item"]').then(($items) => {
      expect([...$items].map((i) => i.textContent)).to.deep.equal([
        '12 kcal per serving (4 servings)',
        '950 kcal per 100 g of ingredients',
        'One ingredient gives 90% of the energy',
      ]);
    });
    rowOf('b').find('[data-cy="nutrition-recipe-row-reasons-item"]').then(($items) => {
      expect([...$items].map((i) => i.textContent)).to.deep.equal([
        t('en', 'admin.nutrition.review.reason.perServingUnknown'),
        t('en', 'admin.nutrition.review.reason.densityUnknown'),
        t('en', 'admin.nutrition.review.reason.dominantUnknown'),
      ]);
    });
  });

  it('accepted, hidden, stale, lapsed and not acceptable rows → their tags, texts and buttons', () => {
    stubList({
      current: [
        row('accepted', { needsReview: false, canAccept: false, acceptedAt: '2026-12-21T09:00:00Z', hiddenByAdmin: true }),
        row('stale', { canAccept: false, isStale: true }),
        row('lapsed', { acceptedAt: '2026-12-21T09:00:00Z' }),
        row('broken', { status: 'unavailable', kcalPerServing: null, canAccept: false, reasons: [{ rule: 'outOfRange', value: 3420000, productId: null, productName: null }] }),
      ],
    });
    mountPage('&rReview=all&rStatus=all');

    rowOf('accepted').within(() => {
      dc('nutrition-recipe-row-accepted').should('have.text', t('en', 'admin.nutrition.review.accepted'));
      dc('nutrition-recipe-row-hidden').should('have.text', t('en', 'admin.nutrition.review.hidden'));
      dc('nutrition-recipe-undo').should('have.text', t('en', 'admin.nutrition.review.undo'));
      dc('nutrition-recipe-accept').should('not.exist');
    });
    rowOf('stale').within(() => {
      dc('nutrition-recipe-row-stale').should('have.text', t('en', 'admin.nutrition.review.recalculating'));
      dc('nutrition-recipe-accept').should('not.exist');
      dc('nutrition-recipe-row-not-acceptable').should('not.exist');
    });
    rowOf('lapsed').within(() => {
      dc('nutrition-recipe-row-lapsed').should('have.text', t('en', 'admin.nutrition.review.lapsed'));
      dc('nutrition-recipe-row-accepted').should('not.exist');
      dc('nutrition-recipe-accept').should('exist');
    });
    rowOf('broken').within(() => {
      dc('nutrition-recipe-row-values').should('contain.text', t('en', 'admin.nutrition.review.noEnergy'));
      dc('nutrition-recipe-row-reasons-item').should('have.text', 'The whole recipe comes to 3,420,000 kcal, which is too large to store');
      dc('nutrition-recipe-row-not-acceptable').should('have.text', t('en', 'admin.nutrition.review.notAcceptable'));
      dc('nutrition-recipe-accept').should('not.exist');
    });
  });
});

describe('Recipes tab: accept and undo', () => {
  it('Accept → PUT with the calculatedAt byte for byte, only that row busy, one request, then focus and announcement on', () => {
    const rows = { current: [row('a'), row('b'), row('c')] };
    stubList(rows);
    cy.intercept({ method: 'PUT', pathname: `${API}/recipes/r-b/review` }, (req) => {
      rows.current = [row('a'), row('c')];
      req.reply({ body: adminNutrition(), delay: 600 });
    }).as('put');
    mountPage();

    rowOf('b').find('[data-cy="nutrition-recipe-accept"]').focus().click();
    rowOf('b').find('[data-cy="nutrition-recipe-accept"]').should('have.attr', 'aria-busy', 'true').click({ force: true }).click({ force: true });
    rowOf('a').find('[data-cy="nutrition-recipe-accept"]').should('not.have.attr', 'aria-busy');
    rowOf('c').find('[data-cy="nutrition-recipe-accept"]').should('not.have.attr', 'aria-busy');

    cy.wait('@put').then(({ request }) => {
      expect(request.body).to.deep.equal({ accepted: true, calculatedAt: '2026-12-20T08:00:00.1234567Z' });
      expect(new URL(request.url).searchParams.get('lang')).to.eq('en');
    });
    rowOf('b').should('not.exist');
    cy.get('@put.all').should('have.length', 1);
    // The row now in its place has the focus.
    rowOf('c').should('have.focus');
    dc('nutrition-recipe-result')
      .should('have.attr', 'role', 'status')
      .and('have.text', t('en', 'admin.nutrition.review.acceptedResult', { title: 'Recipe b' }));
  });

  it('accepting the last row → the list is empty and the count has the focus', () => {
    const rows = { current: [row('a')] };
    stubList(rows);
    cy.intercept({ method: 'PUT', pathname: `${API}/recipes/r-a/review` }, (req) => {
      rows.current = [];
      req.reply({ body: adminNutrition() });
    }).as('put');
    mountPage();

    rowOf('a').find('[data-cy="nutrition-recipe-accept"]').focus().click();

    dc('nutrition-recipe-empty').should('have.text', t('en', 'admin.nutrition.review.empty'));
    dc('nutrition-recipe-count').should('have.focus').and('have.text', '0 recipes');
    dc('nutrition-recipe-result').should('contain.text', 'Recipe a');
  });

  it('Undo in the accepted view → PUT accepted false and the undone announcement', () => {
    const rows = { current: [row('a', { needsReview: false, canAccept: false, acceptedAt: '2026-12-21T09:00:00Z' })] };
    stubList(rows);
    cy.intercept({ method: 'PUT', pathname: `${API}/recipes/r-a/review` }, (req) => {
      rows.current = [];
      req.reply({ body: adminNutrition() });
    }).as('put');
    mountPage('&rReview=accepted');

    dc('nutrition-recipe-undo').click();

    cy.wait('@put').its('request.body').should('deep.equal', { accepted: false, calculatedAt: CALCULATED_AT });
    dc('nutrition-recipe-result').should('have.text', t('en', 'admin.nutrition.review.undoneResult', { title: 'Recipe a' }));
  });

  (
    [
      [409, 'conflict', 'nutrition-changed', 'admin.nutrition.review.errors.changed'],
      [409, 'conflict', 'nutrition-not-acceptable', 'admin.nutrition.review.errors.notAcceptable'],
      [409, 'conflict', 'nutrition-nothing-to-accept', 'admin.nutrition.review.errors.nothingToAccept'],
      [409, 'conflict', 'nutrition-not-calculated', 'admin.nutrition.review.errors.notCalculated'],
      [503, 'unavailable', 'nutrition-review-unavailable', 'admin.nutrition.errors.unavailable'],
    ] as const
  ).forEach(([status, kind, code, key]) => {
    it(`${code} → the message on the row, and the list is reloaded`, () => {
      stubList({ current: [row('a'), row('b')] });
      cy.intercept({ method: 'PUT', pathname: `${API}/recipes/r-a/review` }, problemResponse(status, kind, { code })).as('put');
      mountPage();
      cy.wait('@list');

      rowOf('a').find('[data-cy="nutrition-recipe-accept"]').click();

      cy.wait('@put');
      cy.wait('@list');
      rowOf('a').find('[data-cy="nutrition-recipe-row-error"]').should('have.text', t('en', key)).and('have.attr', 'role', 'alert');
      dc('nutrition-recipe-row-error').should('have.length', 1);
      dc('nutrition-recipe-result').should('have.text', '');
    });
  });

  it('a failed accept of a row that then leaves the list → the message above the list with its title', () => {
    const rows = { current: [row('a'), row('b')] };
    stubList(rows);
    cy.intercept({ method: 'PUT', pathname: `${API}/recipes/r-a/review` }, (req) => {
      rows.current = [row('b')];
      req.reply(problemResponse(409, 'conflict', { code: 'nutrition-nothing-to-accept' }));
    }).as('put');
    mountPage();

    rowOf('a').find('[data-cy="nutrition-recipe-accept"]').click();

    dc('nutrition-recipe-error')
      .should('have.text', `Recipe a: ${t('en', 'admin.nutrition.review.errors.nothingToAccept')}`)
      .and('have.attr', 'role', 'alert');
    dc('nutrition-recipe-row-error').should('not.exist');
    dc('nutrition-recipe-filter-status').select('low');
    dc('nutrition-recipe-error').should('not.exist');
  });
});

describe('Recipes tab: states', () => {
  it('loading → skeleton, then nothing found → the empty text', () => {
    cy.intercept({ method: 'GET', pathname: `${API}/recipes` }, { body: page([]), delay: 500 }).as('list');
    mountPage();

    dc('nutrition-recipe-loading').should('be.visible');
    dc('nutrition-recipe-empty').should('have.text', t('en', 'admin.nutrition.review.empty'));
    dc('nutrition-recipe-loading').should('not.exist');
    dc('nutrition-recipe-pagination-pager').should('not.exist');
  });

  it('the list fails → an error with retry, which loads it', () => {
    let fail = true;
    cy.intercept({ method: 'GET', pathname: `${API}/recipes` }, (req) => {
      if (fail) req.reply(problemResponse(500, 'server-error'));
      else req.reply({ body: page([row('a')]) });
    }).as('list');
    mountPage();

    cy.wait('@list');
    dc('nutrition-recipe-list').should('not.exist');
    dc('query-error-retry')
      .should('be.visible')
      .then(($retry) => {
        fail = false;
        $retry[0]!.click();
      });
    rowOf('a').should('be.visible');
  });
});

describe('Recipes tab: layout', () => {
  const rows = () => ({
    current: [
      row('a', { title: 'Roasted vegetables with olive oil, garlic and a very long title that has to wrap on a phone' }),
      row('b', {
        status: 'medium',
        baseServings: 1,
        kcalPerServing: 3324,
        hiddenByAdmin: true,
        acceptedAt: '2026-12-21T09:00:00Z',
        reasons: [{ rule: 'energyPerServing', value: 3324, productId: null, productName: null }, DOMINANT],
      }),
      row('c', { needsReview: false, canAccept: false, acceptedAt: '2026-12-21T09:00:00Z', status: 'low' }),
      row('d', { canAccept: false, isStale: true, title: 'Supercalifragilisticexpialidocious_no_spaces_in_this_title_at_all_0123456789' }),
    ],
  });

  ([
    [1280, 900, 'desktop', 'en'],
    [390, 844, 'mobile', 'en'],
    [390, 844, 'mobile', 'fi'],
    [390, 844, 'mobile', 'bg'],
  ] as const).forEach(([width, height, name, lang]) => {
    it(`${name} ${lang}: no sideways scroll and no overflowing row`, () => {
      cy.viewport(width, height);
      stubList(rows());
      mountPage('&rReview=all&rStatus=all', lang);

      dc('nutrition-recipe-row').should('have.length', 4);
      cy.document().its('documentElement').should((root) => {
        expect(root.scrollWidth).to.be.at.most(root.clientWidth);
      });
      dc('nutrition-recipe-row').each(($row) => {
        expect($row[0]!.scrollWidth).to.be.at.most($row[0]!.clientWidth);
      });
      cy.screenshot(`review-tab-${name}-${lang}`, { capture: 'fullPage', overwrite: true });
    });
  });
});
