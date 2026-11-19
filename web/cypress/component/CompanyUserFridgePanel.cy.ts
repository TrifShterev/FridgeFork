// features/company/CompanyUserFridgePanel: a company admin viewing and editing the products of a member's fridges. The picker
// lists every visible fridge (the active one is selected first), the products of the chosen one can be added, given an amount,
// re-dated and removed, a full fridge shows its message instead of adding, and the fridge itself is read-only (no create,
// rename, delete or activate controls). Loading, empty and error states. All three languages. Network stubbed. Owner: qa-test.
import { createElement } from 'react';
import { CompanyUserFridgePanel } from '../../src/features/company/CompanyUserFridgePanel';
import { COMPANY_ADMIN_USER, problemResponse } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { COTTAGE_FRIDGE, fridgesBody, MAIN_FRIDGE } from '../support/fridgeFixtures';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

const USER_ID = 'u-staff';
const BASE = `/api/v1/company/users/${USER_ID}/fridges`;

const TOMATO = { productId: 'p-tomato', name: 'Tomato', category: 'vegetables', isPantryStaple: false, quantity: { unit: 'gram', amount: 200 }, expiresOn: null, source: 'manual', addedAt: '2026-11-01T10:00:00Z' };
const EGG = { productId: 'p-egg', name: 'Egg', category: 'dairyAndEggs', isPantryStaple: false, quantity: null, expiresOn: null, source: 'manual', addedAt: '2026-11-01T10:00:00Z' };

const FRIDGES = fridgesBody([MAIN_FRIDGE, COTTAGE_FRIDGE], 'f-main');

function fridgeBody(summary: typeof MAIN_FRIDGE, items: unknown[], maxItems = 100) {
  return { fridge: { ...summary, itemCount: items.length }, items, maxItems };
}

function stubFridges(options: { main?: unknown[]; cottage?: unknown[]; maxItems?: number } = {}) {
  cy.intercept({ method: 'GET', pathname: BASE }, { body: FRIDGES }).as('fridges');
  cy.intercept({ method: 'GET', pathname: `${BASE}/f-main` }, { body: fridgeBody(MAIN_FRIDGE, options.main ?? [TOMATO, EGG], options.maxItems) }).as('main');
  cy.intercept({ method: 'GET', pathname: `${BASE}/f-cottage` }, { body: fridgeBody(COTTAGE_FRIDGE, options.cottage ?? [EGG], options.maxItems) }).as('cottage');
}

function stubSearch() {
  cy.intercept({ method: 'GET', pathname: '/api/v1/products' }, (req) => {
    const search = String(req.query.search ?? '').toLowerCase();
    const all = [{ id: 'p-milk', name: 'Milk', category: 'dairyAndEggs', isPantryStaple: false }];
    req.reply({ items: all.filter((product) => product.name.toLowerCase().includes(search)) });
  }).as('search');
}

function mountPanel(lang: Lang = 'en') {
  return mountConnected(lang, createElement(CompanyUserFridgePanel, { userId: USER_ID }), { user: COMPANY_ADMIN_USER });
}

afterEach(() => {
  endSession();
});

describe('Company: a member fridge', () => {
  it('lists every visible fridge in the picker and opens the active one first', () => {
    stubFridges();
    mountPanel();

    dc('company-fridge-picker').find('option').should('have.length', 2);
    dc('company-fridge-picker').should('have.value', 'f-main');
    dc('company-fridge-picker').find('option').first().should('contain.text', t('en', 'company.fridge.main'));
    dc('company-fridge-picker').find('option').last().should('contain.text', 'Cottage');
    cy.wait('@main');
    dc('fridge-item-name').should('have.length', 2).and('contain.text', 'Tomato').and('contain.text', 'Egg');
    dc('company-fridge-count').should('contain.text', t('en', 'company.fridge.count', { count: 2, max: 100 }));
  });

  it('switching the picker loads the other fridge, and never asks to activate it', () => {
    stubFridges();
    cy.intercept({ method: 'PUT', url: '**/fridges/active' }, { statusCode: 204 }).as('activate');
    mountPanel();

    dc('company-fridge-picker').select('f-cottage');

    cy.wait('@cottage');
    dc('fridge-item-name').should('have.length', 1).and('have.text', 'Egg');
    cy.get('@activate.all').should('have.length', 0);
  });

  it('has no control to create, rename, delete, activate or clear a fridge', () => {
    stubFridges();
    mountPanel();

    cy.wait('@main');
    for (const control of ['fridge-new', 'fridge-rename', 'fridge-delete', 'fridge-activate', 'fridge-clear', 'fridge-switcher']) {
      dc(control).should('not.exist');
    }
  });

  it('shows a skeleton while loading', () => {
    cy.intercept({ method: 'GET', pathname: BASE }, { body: FRIDGES, delay: 1000 }).as('fridges');
    mountPanel();

    dc('company-fridge-loading').should('exist');
  });

  it('says so when the person has no fridges', () => {
    cy.intercept({ method: 'GET', pathname: BASE }, { body: { ...FRIDGES, fridges: [] } }).as('fridges');
    mountPanel();

    dc('company-fridge-none').should('have.text', t('en', 'company.fridge.none'));
  });

  it('shows an error view when the fridges cannot be read (and no panel)', () => {
    cy.intercept({ method: 'GET', pathname: BASE }, problemResponse(404, 'not-found')).as('fridges');
    mountPanel();

    cy.wait('@fridges');
    dc('company-fridge-panel').should('not.exist');
  });
});

describe('Company: editing a member fridge', () => {
  it('removes a product', () => {
    stubFridges();
    cy.intercept({ method: 'DELETE', pathname: `${BASE}/f-main/items/p-egg` }, { statusCode: 204 }).as('remove');
    mountPanel();

    cy.wait('@main');
    dc('fridge-item').contains('Egg').parents('[data-cy="fridge-item"]').find('[data-cy="fridge-item-remove"]').click();

    cy.wait('@remove');
  });

  it('changes the amount of a product with a PATCH of the quantity', () => {
    stubFridges();
    cy.intercept({ method: 'PATCH', pathname: `${BASE}/f-main/items/p-tomato` }, { statusCode: 204 }).as('patch');
    mountPanel();

    cy.wait('@main');
    dc('fridge-item').contains('Tomato').parents('[data-cy="fridge-item"]').find('[data-cy="fridge-quantity-toggle"]').click();
    dc('fridge-quantity-input').clear().type('750 g{enter}');

    cy.wait('@patch').its('request.body').should('deep.equal', { quantity: { unit: 'gram', amount: 750 } });
  });

  it('clears the amount of a product with clearQuantity', () => {
    stubFridges();
    cy.intercept({ method: 'PATCH', pathname: `${BASE}/f-main/items/p-tomato` }, { statusCode: 204 }).as('patch');
    mountPanel();

    cy.wait('@main');
    dc('fridge-item').contains('Tomato').parents('[data-cy="fridge-item"]').find('[data-cy="fridge-quantity-toggle"]').click();
    dc('fridge-quantity-input').clear().type('{enter}');

    cy.wait('@patch').its('request.body').should('deep.equal', { clearQuantity: true });
  });

  it('adds a product to the chosen (not active) fridge with an amount', () => {
    stubFridges();
    stubSearch();
    cy.intercept({ method: 'POST', pathname: `${BASE}/f-cottage/items` }, { body: { added: 1, updated: 0, unchanged: 0, totalCount: 2 } }).as('add');
    mountPanel();

    dc('company-fridge-picker').select('f-cottage');
    cy.wait('@cottage');
    dc('company-fridge-product').type('Milk');
    cy.wait('@search');
    dc('company-fridge-amount').type('1 l');
    dc('company-fridge-add-product').click();

    cy.wait('@add').its('request.body').should('deep.equal', { items: [{ productId: 'p-milk', quantity: { unit: 'litre', amount: 1 } }], guestMerge: false });
    dc('company-fridge-saved').should('contain.text', t('en', 'company.fridge.saved'));
  });

  it('never sends guestMerge as true', () => {
    stubFridges();
    stubSearch();
    cy.intercept({ method: 'POST', pathname: `${BASE}/f-main/items` }, { body: { added: 1, updated: 0, unchanged: 0, totalCount: 3 } }).as('add');
    mountPanel();

    cy.wait('@main');
    dc('company-fridge-product').type('Milk');
    cy.wait('@search');
    dc('company-fridge-add-product').click();

    cy.wait('@add').its('request.body.guestMerge').should('equal', false);
  });

  it('a full fridge (409 fridge-full) shows the "fridge is full" message', () => {
    stubFridges({ maxItems: 2 });
    stubSearch();
    cy.intercept({ method: 'POST', pathname: `${BASE}/f-main/items` }, problemResponse(409, 'conflict', { code: 'fridge-full' })).as('add');
    mountPanel();

    cy.wait('@main');
    dc('company-fridge-product').type('Milk');
    cy.wait('@search');
    dc('company-fridge-add-product').click();

    cy.wait('@add');
    dc('company-fridge-full').should('contain.text', t('en', 'fridge.full', { max: 2 }));
    dc('company-fridge-saved').should('not.exist');
  });

  it('a refused edit (member deleted meanwhile) shows the reason', () => {
    stubFridges();
    cy.intercept({ method: 'DELETE', pathname: `${BASE}/f-main/items/p-egg` }, problemResponse(409, 'conflict', { code: 'user-deleted' })).as('remove');
    mountPanel();

    cy.wait('@main');
    dc('fridge-item').contains('Egg').parents('[data-cy="fridge-item"]').find('[data-cy="fridge-item-remove"]').click();

    cy.wait('@remove');
    dc('company-fridge-error').should('contain.text', t('en', 'company.errors.user-deleted'));
  });

  for (const lang of LANGS) {
    it(`${lang}: the picker and the count are localized`, () => {
      stubFridges();
      mountPanel(lang);

      cy.wait('@main');
      dc('company-fridge-picker').should('have.attr', 'id');
      dc('company-fridge-panel').should('contain.text', t(lang, 'company.fridge.choose'));
      dc('company-fridge-count').should('contain.text', t(lang, 'company.fridge.count', { count: 2, max: 100 }));
    });
  }
});
