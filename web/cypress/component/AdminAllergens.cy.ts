/// <reference types="cypress" />
// AllergensPage (admin allergen review): the chip editor rules (a detail chip ticks its category, clearing a category
// clears its details, gluten or nuts without a detail blocks Approve), the "Approve: none" state, pre-ticking from the
// stored set, one PUT per approval, a server 400 on the allergens key, the filters in the query string and the pager.
// Everything is stubbed with cy.intercept; no server is involved. Owner: qa-test.
import { createElement } from 'react';
import type { AllergenCodesResponse } from '../../src/api/generated/model/allergenCodesResponse';
import type { AllergenReviewPageResponse } from '../../src/api/generated/model/allergenReviewPageResponse';
import type { AllergenReviewRowDto } from '../../src/api/generated/model/allergenReviewRowDto';
import { AllergensPage } from '../../src/features/admin/allergens/AllergensPage';
import { CATEGORY_CODES, CEREAL_CODES, missingDetail, NUT_CODES, toggleAllergen } from '../../src/features/admin/allergens/allergenRules';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

const ROUTE = { path: '/:lang/admin/allergens', entry: '/en/admin/allergens' };
const CODES: AllergenCodesResponse = { categories: [...CATEGORY_CODES], cereals: [...CEREAL_CODES], nuts: [...NUT_CODES] };

function row(key: string, overrides: Partial<AllergenReviewRowDto> = {}): AllergenReviewRowDto {
  return {
    productId: `id-${key}`,
    externalId: `e2e:${key}`,
    names: { bg: `Име ${key}`, en: `Name ${key}`, fi: `Nimi ${key}` },
    usageCount: 3,
    allergens: [],
    status: 'unclassified',
    draftConfidence: null,
    draftReason: null,
    reviewedAt: null,
    ...overrides,
  } as AllergenReviewRowDto;
}

function page(items: AllergenReviewRowDto[], totalCount = items.length): AllergenReviewPageResponse {
  return { items, status: 'pending', confidence: 'any', q: null, sort: 'usage', page: 1, pageSize: 25, totalCount } as AllergenReviewPageResponse;
}

function mountPage(items: AllergenReviewRowDto[], totalCount?: number, entry = ROUTE.entry) {
  cy.intercept({ method: 'GET', pathname: '/api/v1/admin/allergens/codes' }, { body: CODES }).as('codes');
  cy.intercept({ method: 'GET', pathname: '/api/v1/admin/allergens' }, { body: page(items, totalCount) }).as('list');
  mountConnected('en', createElement(AllergensPage), { route: { ...ROUTE, entry } });
  cy.wait('@list');
}

const chip = (code: string) => dc(`admin-allergens-chip-${code}`);
const approve = () => dc('admin-allergens-approve');

afterEach(endSession);

describe('allergenRules (pure helpers)', () => {
  it('a cereal ticks gluten and a nut ticks nuts', () => {
    expect(toggleAllergen([], 'oats').sort()).to.deep.equal(['gluten', 'oats']);
    expect(toggleAllergen([], 'almond').sort()).to.deep.equal(['almond', 'nuts']);
    expect(toggleAllergen(['milk'], 'wheat').sort()).to.deep.equal(['gluten', 'milk', 'wheat']);
  });

  it('clearing a category clears its details and nothing else', () => {
    expect(toggleAllergen(['gluten', 'wheat', 'rye', 'milk'], 'gluten')).to.deep.equal(['milk']);
    expect(toggleAllergen(['nuts', 'almond', 'walnut', 'eggs'], 'nuts')).to.deep.equal(['eggs']);
  });

  it('clearing one detail keeps the category', () => {
    expect(toggleAllergen(['gluten', 'wheat', 'rye'], 'rye').sort()).to.deep.equal(['gluten', 'wheat']);
  });

  it('missingDetail names the category ticked without a detail', () => {
    expect(missingDetail([])).to.eq(null);
    expect(missingDetail(['milk'])).to.eq(null);
    expect(missingDetail(['gluten'])).to.eq('gluten');
    expect(missingDetail(['nuts'])).to.eq('nuts');
    expect(missingDetail(['gluten', 'rye', 'nuts'])).to.eq('nuts');
    expect(missingDetail(['gluten', 'rye', 'nuts', 'cashew'])).to.eq(null);
  });

  it('the code lists have 14, 6 and 8 entries', () => {
    expect(CATEGORY_CODES).to.have.length(14);
    expect(CEREAL_CODES).to.have.length(6);
    expect(NUT_CODES).to.have.length(8);
  });
});

describe('AllergensPage: pre-ticking and status', () => {
  it('a suggested draft is pre-ticked, with its confidence tag and reason', () => {
    mountPage([row('oats', { status: 'suggested', allergens: ['gluten', 'oats'], draftConfidence: 'low', draftReason: 'May hold wheat traces.' })]);

    chip('gluten').should('have.attr', 'aria-pressed', 'true');
    chip('oats').should('have.attr', 'aria-pressed', 'true');
    chip('milk').should('have.attr', 'aria-pressed', 'false');
    dc('admin-allergens-cereals').should('be.visible');
    dc('admin-allergens-nuts').should('not.exist');
    dc('admin-allergens-status').should('contain.text', t('en', 'admin.allergens.rowStatus.suggested'));
    dc('admin-allergens-confidence').should('be.visible');
    dc('admin-allergens-reason').should('have.text', 'May hold wheat traces.');
    approve().should('be.enabled').and('contain.text', t('en', 'admin.allergens.approve'));
  });

  it('a confirmed row is pre-ticked with its stored set and shows the reviewed date', () => {
    mountPage([row('milk', { status: 'confirmed', allergens: ['milk'], reviewedAt: '2026-12-01T08:30:00Z' })]);

    chip('milk').should('have.attr', 'aria-pressed', 'true');
    dc('admin-allergens-status').should('contain.text', t('en', 'admin.allergens.rowStatus.confirmed'));
    dc('admin-allergens-reviewed-at').should('be.visible');
    dc('admin-allergens-none').should('not.exist');
  });

  it('an unclassified row starts empty, shows the none note and offers "Approve: none"', () => {
    mountPage([row('plain')]);

    cy.get('[data-cy^="admin-allergens-chip-"][aria-pressed="true"]').should('not.exist');
    dc('admin-allergens-none').should('be.visible');
    approve().should('be.enabled').and('contain.text', t('en', 'admin.allergens.approveNone'));
    dc('admin-allergens-reviewed-at').should('not.exist');
    dc('admin-allergens-confidence').should('not.exist');
  });

  it('the row key is the external id, or the product id without one', () => {
    mountPage([row('a'), row('b', { externalId: null })]);

    dc('admin-allergens-row-e2e:a').should('have.attr', 'data-product-id', 'id-a');
    dc('admin-allergens-row-id-b').should('exist');
  });
});

describe('AllergensPage: the chip editor', () => {
  it('ticking a cereal chip keeps gluten ticked and unticking gluten clears the cereals', () => {
    mountPage([row('oats', { status: 'suggested', allergens: ['gluten', 'oats'], draftConfidence: 'low' })]);

    chip('wheat').click();
    chip('wheat').should('have.attr', 'aria-pressed', 'true');
    chip('gluten').should('have.attr', 'aria-pressed', 'true');

    chip('gluten').click();
    chip('gluten').should('have.attr', 'aria-pressed', 'false');
    dc('admin-allergens-cereals').should('not.exist');
    chip('oats').should('not.exist');
    chip('gluten').click();
    chip('oats').should('have.attr', 'aria-pressed', 'false');
    chip('wheat').should('have.attr', 'aria-pressed', 'false');
  });

  it('ticking nuts shows the nut chips, and a nut chip keeps nuts ticked', () => {
    mountPage([row('x')]);

    dc('admin-allergens-nuts').should('not.exist');
    chip('nuts').click();
    dc('admin-allergens-nuts').should('be.visible');
    chip('almond').click();
    chip('almond').should('have.attr', 'aria-pressed', 'true');
    chip('nuts').should('have.attr', 'aria-pressed', 'true');
    chip('nuts').click();
    dc('admin-allergens-nuts').should('not.exist');
  });

  it('gluten or nuts without a detail disables Approve and shows the hint; a detail enables it', () => {
    mountPage([row('x')]);

    chip('gluten').click();
    approve().should('be.disabled');
    dc('admin-allergens-detail-hint').should('have.text', t('en', 'admin.allergens.needCereal'));
    chip('rye').click();
    dc('admin-allergens-detail-hint').should('not.exist');
    approve().should('be.enabled');

    chip('nuts').click();
    approve().should('be.disabled');
    dc('admin-allergens-detail-hint').should('have.text', t('en', 'admin.allergens.needNut'));
    chip('pecan').click();
    approve().should('be.enabled');
  });

  it('clearing every chip turns the button into "Approve: none" and shows the note', () => {
    mountPage([row('x', { status: 'suggested', allergens: ['milk'] })]);

    approve().should('contain.text', t('en', 'admin.allergens.approve'));
    chip('milk').click();
    dc('admin-allergens-none').should('be.visible');
    approve().should('contain.text', t('en', 'admin.allergens.approveNone'));
  });
});

describe('AllergensPage: approving', () => {
  it('sends ONE PUT with the ticked codes and updates the row in place', () => {
    mountPage([row('oats', { status: 'suggested', allergens: ['gluten', 'oats'], draftConfidence: 'low', draftReason: 'r' })]);
    cy.intercept({ method: 'PUT', pathname: '/api/v1/admin/products/id-oats/allergens' }, (req) => {
      req.reply({
        body: row('oats', { status: 'confirmed', allergens: req.body.allergens, draftConfidence: 'low', draftReason: 'r', reviewedAt: '2026-12-07T10:00:00Z' }),
      });
    }).as('put');

    chip('milk').click();
    approve().click();

    cy.wait('@put').its('request.body').should('deep.equal', { allergens: ['gluten', 'oats', 'milk'] });
    dc('admin-allergens-status').should('contain.text', t('en', 'admin.allergens.rowStatus.confirmed'));
    dc('admin-allergens-reviewed-at').should('be.visible');
    cy.get('@put.all').should('have.length', 1);
    dc('admin-allergens-row-e2e:oats').should('exist');
  });

  it('nothing ticked sends an empty list and confirms "none"', () => {
    mountPage([row('plain')]);
    cy.intercept({ method: 'PUT', pathname: '/api/v1/admin/products/id-plain/allergens' }, (req) => {
      req.reply({ body: row('plain', { status: 'confirmed', allergens: [], reviewedAt: '2026-12-07T10:00:00Z' }) });
    }).as('put');

    approve().click();

    cy.wait('@put').its('request.body').should('deep.equal', { allergens: [] });
    dc('admin-allergens-status').should('contain.text', t('en', 'admin.allergens.rowStatus.confirmed'));
    dc('admin-allergens-none').should('be.visible');
  });

  it('a 400 on the allergens key shows its message in the row, and Approve works again', () => {
    mountPage([row('x', { allergens: ['milk'] })]);
    cy.intercept({ method: 'PUT', pathname: '/api/v1/admin/products/id-x/allergens' }, {
      statusCode: 400,
      headers: { 'content-type': 'application/problem+json' },
      body: {
        type: 'https://fridgefork.app/problems/validation',
        title: 'Validation failed',
        status: 400,
        errors: { allergens: ["'bogus' is not an allergen code."] },
      },
    }).as('put');

    approve().click();

    cy.wait('@put');
    dc('admin-allergens-error').should('be.visible').and('contain.text', "'bogus' is not an allergen code.");
    approve().should('be.enabled');
  });

  it('a server failure without a field error shows a generic message', () => {
    mountPage([row('x', { allergens: ['milk'] })]);
    cy.intercept({ method: 'PUT', pathname: '/api/v1/admin/products/id-x/allergens' }, { statusCode: 500, body: { title: 'Boom', status: 500 } }).as('put');

    approve().click();

    cy.wait('@put');
    dc('admin-allergens-error').should('be.visible').and('not.be.empty');
  });
});

describe('AllergensPage: list, filters and pager', () => {
  it('the default query asks for pending, any confidence, usage order, 25 per page', () => {
    mountPage([row('a')]);

    cy.get('@list.all').its('length').should('be.gte', 1);
    cy.get('@list').its('request.url').then((url) => {
      const query = new URL(String(url)).searchParams;
      expect(query.get('status')).to.eq('pending');
      expect(query.get('confidence')).to.eq('any');
      expect(query.get('sort')).to.eq('usage');
      expect(query.get('pageSize')).to.eq('25');
      expect(query.get('page')).to.eq('1');
      expect(query.has('q')).to.eq(false);
    });
    dc('admin-allergens-count').should('be.visible');
  });

  it('the URL parameters drive the request (status, confidence, sort, q, page)', () => {
    mountPage([row('a')], 80, '/en/admin/allergens?status=suggested&confidence=low&sort=lowFirst&q=oat&page=2');

    cy.get('@list').its('request.url').then((url) => {
      const query = new URL(String(url)).searchParams;
      expect(query.get('status')).to.eq('suggested');
      expect(query.get('confidence')).to.eq('low');
      expect(query.get('sort')).to.eq('lowFirst');
      expect(query.get('q')).to.eq('oat');
      expect(query.get('page')).to.eq('2');
    });
  });

  it('changing the status filter asks again with the new value', () => {
    mountPage([row('a')]);

    cy.intercept({ method: 'GET', pathname: '/api/v1/admin/allergens' }, { body: page([], 0) }).as('confirmedList');
    dc('admin-allergens-filter-status').select('confirmed');

    cy.wait('@confirmedList').its('request.url').should('contain', 'status=confirmed');
    dc('admin-allergens-empty').should('be.visible');
  });

  it('typing a search term asks with q after the debounce', () => {
    mountPage([row('a')]);
    cy.intercept({ method: 'GET', pathname: '/api/v1/admin/allergens' }, { body: page([row('oats')], 1) }).as('searched');

    dc('admin-allergens-search').type('oat');

    cy.wait('@searched').its('request.url').should('contain', 'q=oat');
  });

  it('more than one page enables Next and shows the page number', () => {
    mountPage([row('a')], 80);

    dc('admin-allergens-pagination-pager').should('exist');
    dc('admin-allergens-pagination-next').should('be.visible');
    dc('admin-allergens-pagination-page').should('be.visible');
  });

  it('an empty page shows the empty state and no list', () => {
    mountPage([]);

    dc('admin-allergens-empty').should('contain.text', t('en', 'admin.allergens.empty'));
    dc('admin-allergens-list').should('not.exist');
  });

  it('a failed list shows the error view with a retry', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/admin/allergens/codes' }, { body: CODES });
    cy.intercept({ method: 'GET', pathname: '/api/v1/admin/allergens' }, { statusCode: 500, body: { title: 'Boom', status: 500 } }).as('list');
    mountConnected('en', createElement(AllergensPage), { route: ROUTE });

    cy.wait('@list');
    dc('admin-allergens-list').should('not.exist');
    dc('query-error').should('be.visible');
    dc('query-error-retry').should('be.visible');
  });
});

describe('AllergensPage: names and phone layout', () => {
  it('lists the UI language name first, then the others', () => {
    mountPage([row('a')]);

    dc('admin-allergens-names').find('span').first().should('contain.text', 'EN · Name a');
    dc('admin-allergens-names').find('span').should('have.length', 3);
  });

  it('is usable at 390 px: chips and Approve are visible without horizontal scroll', () => {
    cy.viewport(390, 844);
    mountPage([row('a', { allergens: ['gluten', 'wheat'], status: 'suggested' })]);

    approve().scrollIntoView().should('be.visible');
    chip('gluten').should('be.visible');
    cy.document().then((doc) => {
      expect(doc.documentElement.scrollWidth).to.be.lte(doc.documentElement.clientWidth + 1);
    });
  });
});

describe('AllergensPage: a single page', () => {
  it('everything fits on one page: Previous and Next are both disabled', () => {
    mountPage([row('a')], 25);

    dc('admin-allergens-list').should('be.visible');
    dc('admin-allergens-pagination-prev').should('be.disabled');
    dc('admin-allergens-pagination-next').should('be.disabled');
  });
});
