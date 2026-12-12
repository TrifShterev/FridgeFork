// ShopHintsPage: every product of the page as an editable card (per-language name + search word), one save call to
// PUT /admin/products/{id}/catalogue-hints, approve rules, 409 mapped to the name field, client-side length checks, the
// phone layout. Owner: qa-test.
import { createElement } from 'react';
import { Language } from '../../src/api/generated/model/language';
import type { ShopHintDto } from '../../src/api/generated/model/shopHintDto';
import type { ShopHintPageResponse } from '../../src/api/generated/model/shopHintPageResponse';
import { Unit } from '../../src/api/generated/model/unit';
import { ShopHintsPage } from '../../src/features/admin/retailers/ShopHintsPage';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

const LIST = '**/api/v1/admin/shop-hints*';
const ROUTE = { path: '/:lang/admin/shop-hints', entry: '/en/admin/shop-hints' };

function hint(id: string, overrides: Partial<ShopHintDto> = {}): ShopHintDto {
  return {
    productId: id,
    name: `Name ${id}`,
    names: { bg: `Име ${id}`, en: `Name ${id}`, fi: `Nimi ${id}` },
    category: null,
    shopSearchTerm: null,
    shopSearchTermStatus: null,
    typicalPack: null,
    typicalPackStatus: null,
    listCount: 2,
    terms: { bg: null, en: null, fi: null },
    ...overrides,
  };
}

function page(items: ShopHintDto[], totalCount = items.length): ShopHintPageResponse {
  return { items, status: 'draft', lang: Language.en, page: 1, pageSize: 20, totalCount } as ShopHintPageResponse;
}

const draftEn = { term: 'tomato', status: 'draft' } as const;

function mountPage(items: ShopHintDto[], totalCount?: number) {
  cy.intercept('GET', LIST, { body: page(items, totalCount) }).as('list');
  mountConnected('en', createElement(ShopHintsPage), { user: undefined, route: ROUTE });
  cy.wait('@list');
}

function putSpy() {
  cy.intercept('PUT', '**/api/v1/admin/products/*/catalogue-hints*', { body: hint('p-1') }).as('put');
}

const card = () => dc('admin-shop-hints-card');

afterEach(endSession);

describe('ShopHintsPage: the list', () => {
  it('lists all 20 cards of the page, each with three language rows, and no Skip or position', () => {
    const items = Array.from({ length: 20 }, (_unused, index) => hint(`p-${index + 1}`));
    mountPage(items, 45);

    card().should('have.length', 20);
    dc('admin-shop-hints-lang-bg').should('have.length', 20);
    dc('admin-shop-hints-lang-en').should('have.length', 20);
    dc('admin-shop-hints-lang-fi').should('have.length', 20);
    dc('admin-shop-hints-skip').should('not.exist');
    dc('admin-shop-hints-position').should('not.exist');
    dc('admin-shop-hints-names').should('not.exist');
    card().first().find('[data-cy="admin-shop-hints-product-name"]').should('contain.text', 'Name p-1');
    card().first().should('have.attr', 'data-product-id', 'p-1');
  });

  it('prefills the names, the terms and the status tags from the product', () => {
    mountPage([hint('p-1', { terms: { bg: null, en: { ...draftEn, status: 'reviewed' }, fi: { term: 'tomaatti', status: 'draft' } } as ShopHintDto['terms'] })]);

    dc('admin-shop-hints-name-bg').should('have.value', 'Име p-1');
    dc('admin-shop-hints-name-fi').should('have.value', 'Nimi p-1');
    dc('admin-shop-hints-term-en').should('have.value', 'tomato');
    dc('admin-shop-hints-term-status-en').should('contain.text', t('en', 'admin.shopHints.status.reviewed'));
    dc('admin-shop-hints-term-status-fi').should('contain.text', t('en', 'admin.shopHints.status.draft'));
    dc('admin-shop-hints-term-status-bg').should('not.exist');
  });
});

describe('ShopHintsPage: saving', () => {
  beforeEach(putSpy);

  it('Save as draft after editing a name and a term in one language sends ONE PUT with only that language', () => {
    mountPage([hint('p-1')]);

    dc('admin-shop-hints-name-fi').clear().type('Tomaatti');
    dc('admin-shop-hints-term-fi').type('luomutomaatti');
    dc('admin-shop-hints-save').click();

    cy.wait('@put').then(({ request }) => {
      expect(request.url).to.contain('/api/v1/admin/products/p-1/catalogue-hints');
      expect(request.body).to.deep.equal({
        bg: null,
        en: null,
        fi: { name: 'Tomaatti', shopSearchTerm: 'luomutomaatti', removeShopSearchTerm: false },
        typicalPack: null,
        removeTypicalPack: false,
        approve: false,
      });
    });
    cy.get('@put.all').should('have.length', 1);
    dc('admin-shop-hints-saved-toast').should('contain.text', t('en', 'admin.shopHints.saved'));
  });

  it('Save with nothing changed shows "nothing changed" and sends nothing', () => {
    mountPage([hint('p-1')]);

    dc('admin-shop-hints-save').click();

    dc('admin-shop-hints-error').should('contain.text', t('en', 'admin.shopHints.errors.nothing'));
    cy.get('@put.all').should('have.length', 0);
  });

  it('Approve keeps an unchanged language that has a term as an empty entry, so the server approves its term', () => {
    mountPage([hint('p-1', { terms: { bg: null, en: draftEn, fi: null } as ShopHintDto['terms'] })]);

    dc('admin-shop-hints-approve').click();

    cy.wait('@put').its('request.body').should('deep.equal', {
      bg: null,
      en: { name: null, shopSearchTerm: null, removeShopSearchTerm: false },
      fi: null,
      typicalPack: null,
      removeTypicalPack: false,
      approve: true,
    });
  });

  it('emptying a term and approving sends removeShopSearchTerm for that language', () => {
    mountPage([hint('p-1', { terms: { bg: null, en: draftEn, fi: null } as ShopHintDto['terms'] })]);

    dc('admin-shop-hints-term-en').clear();
    dc('admin-shop-hints-approve').click();

    cy.wait('@put').its('request.body.en').should('deep.equal', { name: null, shopSearchTerm: null, removeShopSearchTerm: true });
  });

  it('a pack amount and unit go into typicalPack', () => {
    mountPage([hint('p-1')]);

    dc('admin-shop-hints-pack-amount').type('500');
    dc('admin-shop-hints-pack-unit').select(Unit.gram);
    dc('admin-shop-hints-save').click();

    cy.wait('@put').its('request.body.typicalPack').should('deep.equal', { unit: 'gram', amount: 500 });
  });

  it('after approving in the Draft view the card is gone once the list is refetched, and the toast says approved', () => {
    let calls = 0;
    cy.intercept('GET', LIST, (req) => {
      calls += 1;
      req.reply({ body: page(calls === 1 ? [hint('p-1', { terms: { bg: null, en: draftEn, fi: null } as ShopHintDto['terms'] }), hint('p-2')] : [hint('p-2')]) });
    }).as('list');
    mountConnected('en', createElement(ShopHintsPage), { route: ROUTE });
    card().should('have.length', 2);

    card().first().find('[data-cy="admin-shop-hints-approve"]').click();

    cy.wait('@put');
    dc('admin-shop-hints-saved-toast').should('contain.text', t('en', 'admin.shopHints.approved'));
    card().should('have.length', 1);
    card().should('have.attr', 'data-product-id', 'p-2');
  });
});

describe('ShopHintsPage: search', () => {
  it('typing sends q (debounced), disables the status filter and shows the hint', () => {
    mountPage([hint('p-1')]);
    dc('admin-shop-hints-search-hint').should('not.exist');
    dc('admin-shop-hints-filter-status').should('not.be.disabled');

    dc('admin-shop-hints-search').type('  tomato ');

    cy.wait('@list').its('request.url').should('match', /[?&]q=tomato(&|$)/);
    dc('admin-shop-hints-search-hint').should('contain.text', t('en', 'admin.shopHints.searchHint'));
    dc('admin-shop-hints-filter-status').should('be.disabled');
  });

  it('the search box takes at most 100 characters', () => {
    mountPage([hint('p-1')]);

    dc('admin-shop-hints-search').should('have.attr', 'maxlength', '100').and('have.attr', 'type', 'search');
  });

  it('a hint-less card has an empty term and pack, no status tags, and name-only Save sends no term and no removeTypicalPack', () => {
    cy.intercept('PUT', '**/api/v1/admin/products/*/catalogue-hints*', { body: hint('p-1') }).as('put');
    mountPage([hint('p-1')]);

    dc('admin-shop-hints-term-bg').should('have.value', '');
    dc('admin-shop-hints-term-en').should('have.value', '');
    dc('admin-shop-hints-term-fi').should('have.value', '');
    dc('admin-shop-hints-pack-amount').should('have.value', '');
    dc('admin-shop-hints-term-status-bg').should('not.exist');
    dc('admin-shop-hints-term-status-en').should('not.exist');
    dc('admin-shop-hints-term-status-fi').should('not.exist');

    dc('admin-shop-hints-name-fi').clear().type('Tomaatti');
    dc('admin-shop-hints-save').click();

    cy.wait('@put').its('request.body').should('deep.equal', {
      bg: null,
      en: null,
      fi: { name: 'Tomaatti', shopSearchTerm: null, removeShopSearchTerm: false },
      typicalPack: null,
      removeTypicalPack: false,
      approve: false,
    });
    dc('admin-shop-hints-saved-toast').should('contain.text', t('en', 'admin.shopHints.saved'));
  });

  it('shows the "no product matches" text when a search finds nothing', () => {
    mountPage([hint('p-1')]);
    cy.intercept('GET', LIST, { body: page([]) }).as('empty');

    dc('admin-shop-hints-search').type('zzz');

    cy.wait('@empty');
    dc('admin-shop-hints-empty').should('contain.text', t('en', 'admin.shopHints.searchEmpty'));
  });
});

describe('ShopHintsPage: errors', () => {
  it('a 409 product-translation-missing marks the name field of the language that has a term but no name', () => {
    cy.intercept('PUT', '**/api/v1/admin/products/*/catalogue-hints*', {
      statusCode: 409,
      body: { type: 'about:blank', title: 'Conflict', status: 409, code: 'product-translation-missing' },
    }).as('put');
    mountPage([hint('p-1', { names: { bg: 'Име', en: 'Name', fi: null } })]);

    dc('admin-shop-hints-term-fi').type('tomaatti');
    dc('admin-shop-hints-save').click();

    cy.wait('@put').its('request.body.fi').should('deep.equal', { name: null, shopSearchTerm: 'tomaatti', removeShopSearchTerm: false });
    dc('admin-shop-hints-name-fi-error').should('contain.text', t('en', 'admin.shopHints.errors.nameFirst'));
  });

  it('a name over 100 characters or an emptied name is refused before any request', () => {
    cy.intercept('PUT', '**/api/v1/admin/products/*/catalogue-hints*', cy.spy().as('put'));
    mountPage([hint('p-1')]);

    dc('admin-shop-hints-name-en').clear().type('a'.repeat(101), { delay: 0 });
    dc('admin-shop-hints-name-bg').clear();
    dc('admin-shop-hints-save').click();

    dc('admin-shop-hints-name-en-error').should('contain.text', t('en', 'admin.shopHints.errors.name', { max: 100 }));
    dc('admin-shop-hints-name-bg-error').should('exist');
    cy.get('@put').should('not.have.been.called');
  });

  it('a name of exactly 100 characters is accepted', () => {
    putSpy();
    mountPage([hint('p-1')]);

    dc('admin-shop-hints-name-en').clear().type('a'.repeat(100), { delay: 0 });
    dc('admin-shop-hints-save').click();

    cy.wait('@put').its('request.body.en.name').should('have.length', 100);
  });

  it('a term over 80 characters is refused before any request', () => {
    cy.intercept('PUT', '**/api/v1/admin/products/*/catalogue-hints*', cy.spy().as('put'));
    mountPage([hint('p-1')]);

    dc('admin-shop-hints-term-fi').type('t'.repeat(81), { delay: 0 });
    dc('admin-shop-hints-save').click();

    dc('admin-shop-hints-term-fi-error').should('contain.text', t('en', 'admin.shopHints.errors.term', { max: 80 }));
    cy.get('@put').should('not.have.been.called');
  });

  it('a non-positive pack amount is refused before any request', () => {
    cy.intercept('PUT', '**/api/v1/admin/products/*/catalogue-hints*', cy.spy().as('put'));
    mountPage([hint('p-1')]);

    dc('admin-shop-hints-pack-amount').type('0');
    dc('admin-shop-hints-save').click();

    dc('admin-shop-hints-pack-amount-error').should('contain.text', t('en', 'admin.shopHints.errors.pack'));
    cy.get('@put').should('not.have.been.called');
  });
});

describe('ShopHintsPage: a phone', () => {
  it('the name and the search word of a language stack, and the languages stack under each other', () => {
    cy.viewport(390, 844);
    mountPage([hint('p-1')]);

    dc('admin-shop-hints-name-bg').then(($name) => {
      dc('admin-shop-hints-term-bg').then(($term) => {
        expect($term[0]!.getBoundingClientRect().top, 'term below name').to.be.at.least($name[0]!.getBoundingClientRect().bottom - 1);
      });
    });
    dc('admin-shop-hints-lang-bg').then(($bg) => {
      dc('admin-shop-hints-lang-en').then(($en) => {
        expect($en[0]!.getBoundingClientRect().top, 'en row below bg row').to.be.at.least($bg[0]!.getBoundingClientRect().bottom - 1);
      });
    });
    cy.document().then((doc) => {
      expect(doc.documentElement.scrollWidth, 'no sideways scroll').to.be.at.most(390);
    });
  });
});
