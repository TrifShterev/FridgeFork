// features/company/CompanyShoppingListBuilder: a company admin building a member's shopping list from the member's custom
// menus, saved menus and/or a meal-plan range, compared with ONE chosen fridge (also a non-active one). Nothing can be
// previewed before a source is picked; the preview shows coverage per product (missing, partly, covered), the totals and the
// projected list size against the limit; the build adds to the member's own list and toasts; a full list (409), a member
// without the planner (403) and a deleted member show their reason. Network stubbed. Owner: qa-test.
import { createElement } from 'react';
import { CompanyShoppingListBuilder } from '../../src/features/company/CompanyShoppingListBuilder';
import { COMPANY_ADMIN_USER, problemResponse } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { COTTAGE_FRIDGE, fridgesBody, MAIN_FRIDGE } from '../support/fridgeFixtures';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

const USER_ID = 'u-staff';
const BASE = `/api/v1/company/users/${USER_ID}`;

function menu(id: string, kind: 'custom' | 'generated', name: string | null) {
  return { id, kind, name, theme: null, items: [], totalMinutes: 60, isComplete: true, createdAt: '2026-11-01T10:00:00Z', updatedAt: '2026-11-01T10:00:00Z', missing: [] };
}

const MENUS = {
  menus: [menu('m-dinner', 'custom', 'Dinner'), menu('m-lunch', 'custom', 'Lunch'), menu('m-saved', 'generated', 'Saved by chance')],
  savedMenuCount: 1,
  savedMenuLimit: 99,
  customMenuCount: 2,
  customMenuLimit: 99,
  hiddenCustomMenuCount: 0,
};

const FRIDGES = fridgesBody([MAIN_FRIDGE, COTTAGE_FRIDGE], 'f-main');

const PREVIEW = {
  items: [
    { productId: 'p-tomato', name: 'Tomato', category: 'vegetables', isPantryStaple: false, coverage: 'partial', need: [{ unit: 'gram', amount: 350 }], fridge: { unit: 'gram', amount: 100 }, toBuy: [{ unit: 'gram', amount: 250 }], alreadyOnList: false },
    { productId: 'p-flour', name: 'Flour', category: 'pantry', isPantryStaple: false, coverage: 'missing', need: [{ unit: 'gram', amount: 300 }], fridge: null, toBuy: [{ unit: 'gram', amount: 300 }], alreadyOnList: true },
    { productId: 'p-egg', name: 'Egg', category: 'dairyAndEggs', isPantryStaple: false, coverage: 'covered', need: [{ unit: 'piece', amount: 2 }], fridge: { unit: 'piece', amount: 6 }, toBuy: [], alreadyOnList: false },
  ],
  recipeCount: 2,
  skippedCount: 0,
  toBuyCount: 2,
  inFridgeCount: 1,
  partlyInFridgeCount: 1,
  currentTotal: 4,
  projectedTotal: 6,
  limit: 200,
};

function stubMember(options: { menus?: unknown } = {}) {
  cy.intercept({ method: 'GET', pathname: `${BASE}/menus` }, { body: options.menus ?? MENUS }).as('menus');
  cy.intercept({ method: 'GET', pathname: `${BASE}/fridges` }, { body: FRIDGES }).as('fridges');
}

function mountBuilder(lang: Lang = 'en') {
  return mountConnected(lang, createElement(CompanyShoppingListBuilder, { userId: USER_ID }), { user: COMPANY_ADMIN_USER });
}

function ready() {
  cy.wait(['@menus', '@fridges']);
  dc('company-shopping-custom-menu').should('have.length', 2);
}

afterEach(() => {
  endSession();
});

describe('Company: shopping list builder, picking sources', () => {
  it('lists the custom and the saved menus apart, and the fridges with the active one chosen', () => {
    stubMember();
    mountBuilder();
    ready();

    dc('company-shopping-custom-menu').should('have.length', 2);
    dc('company-shopping-saved-menu').should('have.length', 1);
    dc('company-shopping-custom').should('contain.text', 'Dinner').and('contain.text', 'Lunch');
    dc('company-shopping-saved').should('contain.text', 'Saved by chance');
    dc('company-shopping-fridge-option').should('have.length', 2);
    dc('company-shopping-fridge-option').first().should('be.checked');
    dc('company-shopping-fridge-option').last().should('not.be.checked');
  });

  it('cannot preview before a source is picked, and says what to pick', () => {
    stubMember();
    mountBuilder();
    ready();

    dc('company-shopping-pick-source').should('have.text', t('en', 'company.shopping.pickSource'));
    dc('company-shopping-preview').should('be.disabled');

    dc('company-shopping-custom-menu-label').first().click();
    dc('company-shopping-pick-source').should('not.exist');
    dc('company-shopping-preview').should('be.enabled');
  });

  it('a meal-plan range counts as a source and shows its date fields', () => {
    stubMember();
    mountBuilder();
    ready();

    dc('company-shopping-range-from').should('not.exist');
    dc('company-shopping-use-range-label').click();

    dc('company-shopping-range-from').should('be.visible');
    dc('company-shopping-range-to').should('be.visible');
    dc('company-shopping-preview').should('be.enabled');
  });

  it('says so when the member has no menus', () => {
    stubMember({ menus: { ...MENUS, menus: [] } });
    mountBuilder();

    cy.wait(['@menus', '@fridges']);
    dc('company-shopping-custom-menu').should('not.exist');
    dc('company-shopping-custom').should('contain.text', t('en', 'company.menus.empty'));
  });
});

describe('Company: shopping list builder, preview and build', () => {
  it('previews against the CHOSEN fridge: the picked menus and the non-active fridge go in the request', () => {
    stubMember();
    cy.intercept({ method: 'POST', pathname: `${BASE}/shopping-list/preview` }, { body: PREVIEW }).as('preview');
    mountBuilder();
    ready();

    dc('company-shopping-custom-menu-label').first().click();
    dc('company-shopping-saved-menu-label').first().click();
    dc('company-shopping-fridge-option').last().check();
    dc('company-shopping-preview').click();

    cy.wait('@preview').its('request.body').should('deep.equal', {
      fridgeId: 'f-cottage',
      customMenuIds: ['m-dinner'],
      savedMenuIds: ['m-saved'],
      mealPlan: null,
    });
  });

  it('shows the summary, the coverage of each product and the projected total', () => {
    stubMember();
    cy.intercept({ method: 'POST', pathname: `${BASE}/shopping-list/preview` }, { body: PREVIEW }).as('preview');
    mountBuilder();
    ready();

    dc('company-shopping-custom-menu-label').first().click();
    dc('company-shopping-preview').click();

    cy.wait('@preview');
    dc('company-shopping-recipes').should('have.text', t('en', 'company.shopping.recipeCount', { count: 2 }));
    dc('company-shopping-to-buy').should('have.text', t('en', 'company.shopping.toBuyCount', { count: 2 }));
    dc('company-shopping-in-fridge').should('have.text', t('en', 'company.shopping.inFridgeCount', { count: 1 }));
    dc('company-shopping-partly').should('have.text', t('en', 'company.shopping.partlyCount', { count: 1 }));
    dc('company-shopping-skipped').should('not.exist');
    dc('company-shopping-row').should('have.length', 3);
    cy.get('[data-cy="company-shopping-row"][data-coverage="partial"]').should('contain.text', 'Tomato').and('contain.text', '250');
    cy.get('[data-cy="company-shopping-row"][data-coverage="missing"]').should('contain.text', t('en', 'company.shopping.alreadyOnList'));
    cy.get('[data-cy="company-shopping-row"][data-coverage="covered"]').should('contain.text', 'Egg');
    dc('company-shopping-projected').should('contain.text', t('en', 'company.shopping.projected', { projected: 6, limit: 200, current: 4 }));
  });

  it('shows the skipped count only when something was skipped', () => {
    stubMember();
    cy.intercept({ method: 'POST', pathname: `${BASE}/shopping-list/preview` }, { body: { ...PREVIEW, skippedCount: 3 } }).as('preview');
    mountBuilder();
    ready();

    dc('company-shopping-custom-menu-label').first().click();
    dc('company-shopping-preview').click();

    cy.wait('@preview');
    dc('company-shopping-skipped').should('have.text', t('en', 'company.shopping.skipped', { count: 3 }));
  });

  it('says when nothing is missing', () => {
    stubMember();
    cy.intercept({ method: 'POST', pathname: `${BASE}/shopping-list/preview` }, { body: { ...PREVIEW, items: [], toBuyCount: 0 } }).as('preview');
    mountBuilder();
    ready();

    dc('company-shopping-custom-menu-label').first().click();
    dc('company-shopping-preview').click();

    cy.wait('@preview');
    dc('company-shopping-nothing').should('have.text', t('en', 'company.shopping.nothing'));
    dc('company-shopping-table').should('not.exist');
  });

  it('warns when the projected total passes the limit', () => {
    stubMember();
    cy.intercept({ method: 'POST', pathname: `${BASE}/shopping-list/preview` }, { body: { ...PREVIEW, projectedTotal: 205, currentTotal: 199 } }).as('preview');
    mountBuilder();
    ready();

    dc('company-shopping-custom-menu-label').first().click();
    dc('company-shopping-preview').click();

    cy.wait('@preview');
    dc('company-shopping-projected').should('have.attr', 'role', 'alert').and('contain.text', t('en', 'company.shopping.full'));
  });

  it('a changed selection drops the stale preview', () => {
    stubMember();
    cy.intercept({ method: 'POST', pathname: `${BASE}/shopping-list/preview` }, { body: PREVIEW }).as('preview');
    mountBuilder();
    ready();

    dc('company-shopping-custom-menu-label').first().click();
    dc('company-shopping-preview').click();
    cy.wait('@preview');
    dc('company-shopping-result').should('be.visible');

    dc('company-shopping-custom-menu-label').last().click();

    dc('company-shopping-result').should('not.exist');
  });

  it('builds with the same request, toasts the counts and clears the preview', () => {
    stubMember();
    cy.intercept({ method: 'POST', pathname: `${BASE}/shopping-list/preview` }, { body: PREVIEW }).as('preview');
    cy.intercept(
      { method: 'POST', pathname: `${BASE}/shopping-list` },
      { body: { recipeCount: 2, skippedCount: 1, added: 2, updated: 1, alreadyOnList: 0, totalCount: 7, limit: 200, inFridgeCount: 1, partlyInFridgeCount: 1 } },
    ).as('build');
    mountBuilder();
    ready();

    dc('company-shopping-custom-menu-label').first().click();
    dc('company-shopping-fridge-option').last().check();
    dc('company-shopping-preview').click();
    cy.wait('@preview');
    dc('company-shopping-build').click();

    cy.wait('@build').its('request.body').should('deep.equal', { fridgeId: 'f-cottage', customMenuIds: ['m-dinner'], savedMenuIds: null, mealPlan: null });
    dc('company-shopping-built-toast').should('contain.text', t('en', 'company.shopping.done', { added: 2, updated: 1, skipped: 1 }));
    dc('company-shopping-result').should('not.exist');
  });

  it('a full list (409 shopping-list-full) is shown and the preview stays', () => {
    stubMember();
    cy.intercept({ method: 'POST', pathname: `${BASE}/shopping-list/preview` }, { body: PREVIEW }).as('preview');
    cy.intercept({ method: 'POST', pathname: `${BASE}/shopping-list` }, problemResponse(409, 'conflict', { code: 'shopping-list-full' })).as('build');
    mountBuilder();
    ready();

    dc('company-shopping-custom-menu-label').first().click();
    dc('company-shopping-preview').click();
    cy.wait('@preview');
    dc('company-shopping-build').click();

    cy.wait('@build');
    dc('company-shopping-error').should('have.text', t('en', 'company.errors.shopping-list-full'));
    dc('company-shopping-built-toast').should('not.exist');
  });

  it('a member without the planner (403 feature-requires-pro) shows the reason', () => {
    stubMember();
    cy.intercept({ method: 'POST', pathname: `${BASE}/shopping-list/preview` }, problemResponse(403, 'forbidden', { code: 'feature-requires-pro' })).as('preview');
    mountBuilder();
    ready();

    dc('company-shopping-use-range-label').click();
    dc('company-shopping-preview').click();

    cy.wait('@preview');
    dc('company-shopping-error').should('have.text', t('en', 'company.errors.feature-requires-pro'));
    dc('company-shopping-result').should('not.exist');
  });

  it('a member that was deleted meanwhile shows the reason', () => {
    stubMember();
    cy.intercept({ method: 'POST', pathname: `${BASE}/shopping-list/preview` }, problemResponse(409, 'conflict', { code: 'user-deleted' })).as('preview');
    mountBuilder();
    ready();

    dc('company-shopping-custom-menu-label').first().click();
    dc('company-shopping-preview').click();

    cy.wait('@preview');
    dc('company-shopping-error').should('have.text', t('en', 'company.errors.user-deleted'));
  });

  for (const lang of LANGS) {
    it(`${lang}: the legends, the coverage words and the buttons are localized`, () => {
      stubMember();
      cy.intercept({ method: 'POST', pathname: `${BASE}/shopping-list/preview` }, { body: PREVIEW }).as('preview');
      mountBuilder(lang);
      ready();

      dc('company-shopping-builder').should('contain.text', t(lang, 'company.shopping.chooseMenus'));
      dc('company-shopping-preview').should('have.text', t(lang, 'company.shopping.preview'));
      dc('company-shopping-custom-menu-label').first().click();
      dc('company-shopping-preview').click();
      cy.wait('@preview');
      dc('company-shopping-build').should('have.text', t(lang, 'company.shopping.build'));
      dc('company-shopping-table').should('contain.text', t(lang, 'company.shopping.coverage.partial'));
    });
  }
});
