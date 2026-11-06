/// <reference types="cypress" />
// features/products/ProductPicker (shared by the admin recipe form and the user recipe form): search the catalogue
// through GET /products, pick one product, see its name with a Change button, change it, three languages, the
// `dataCyPrefix` hooks, and axe. The network is stubbed (cy.intercept), so a spec never reaches a server.
import { createElement, useState } from 'react';
import type { ProductDto } from '../../src/api/generated/model/productDto';
import { ProductPicker } from '../../src/features/products/ProductPicker';
import { dc } from '../support/dc';
import { t, type Lang } from '../support/i18n';
import { mountConnected } from '../support/mountConnected';

const PREFIX = 'user-recipe-form-ingredient-3';

const product = (id: string, name: string, rest: Partial<ProductDto> = {}): ProductDto => ({
  id,
  name,
  category: 'meatAndFish',
  isPantryStaple: false,
  matchedSynonym: null,
  ...rest,
});

const NAMES: Record<Lang, { salmon: string; smoked: string; rice: string }> = {
  en: { salmon: 'Salmon', smoked: 'Smoked salmon', rice: 'Rice' },
  bg: { salmon: 'Сьомга', smoked: 'Пушена сьомга', rice: 'Ориз' },
  fi: { salmon: 'Lohi', smoked: 'Savulohi', rice: 'Riisi' },
};

/** Answers GET /products with the products whose name contains the search text (so a second search narrows the list). */
function stubProducts(lang: Lang) {
  const all = [
    product('p-salmon', NAMES[lang].salmon),
    product('p-smoked', NAMES[lang].smoked, { matchedSynonym: 'lox' }),
    product('p-rice', NAMES[lang].rice, { category: 'pantry' }),
  ];
  cy.intercept({ method: 'GET', pathname: '/api/v1/products' }, (req) => {
    const search = String(req.query.search ?? '').toLowerCase();
    req.reply({ items: all.filter((item) => item.name.toLowerCase().includes(search)) });
  }).as('products');
}

/** The picker with the state a form gives it: the chosen product name, and a stub that records what was picked. */
function Harness({ position, onPicked }: { position: number; onPicked: (product: { id: string; name: string }) => void }) {
  const [name, setName] = useState('');
  return createElement(ProductPicker, {
    position,
    productName: name,
    dataCyPrefix: PREFIX,
    onPick: (picked: { id: string; name: string }) => {
      setName(picked.name);
      onPicked(picked);
    },
  });
}

function mountPicker(lang: Lang = 'en', position = 3) {
  stubProducts(lang);
  return mountConnected(lang, createElement(Harness, { position, onPicked: cy.stub().as('onPick') }));
}

describe('ProductPicker: search and pick', () => {
  it('starts as a search field labelled with the ingredient position and asks nothing until something is typed', () => {
    mountPicker('en', 3);

    dc(`${PREFIX}-picker-input`).should('be.visible');
    cy.contains('label', t('en', 'productPicker.search', { position: 3 })).should('be.visible');
    dc(`${PREFIX}-product`).should('not.exist');
    dc(`${PREFIX}-change-product`).should('not.exist');
    cy.get('@products.all').should('have.length', 0);
  });

  it('typing searches the catalogue (limit 8, the UI language) and lists the matches with their synonym hint', () => {
    mountPicker('en');
    dc(`${PREFIX}-picker-input`).type('salmon');

    cy.wait('@products').then((interception) => {
      expect(interception.request.query.search).to.equal('salmon');
      expect(interception.request.query.limit).to.equal('8');
      expect(interception.request.headers['accept-language']).to.equal('en');
    });
    dc(`${PREFIX}-picker-option`).should('have.length', 2);
    dc(`${PREFIX}-picker-option`).first().should('contain.text', 'Salmon');
    dc(`${PREFIX}-picker-option`).last().should('contain.text', 'Smoked salmon').and('contain.text', 'lox');
  });

  it('clicking an option reports the product id and name, and shows the name with a Change button', () => {
    mountPicker('en');
    dc(`${PREFIX}-picker-input`).type('smoked');
    cy.contains(`[data-cy="${PREFIX}-picker-option"]`, 'Smoked salmon').click();

    cy.get('@onPick').should('have.been.calledOnceWith', { id: 'p-smoked', name: 'Smoked salmon' });
    dc(`${PREFIX}-product`).should('have.text', 'Smoked salmon');
    dc(`${PREFIX}-change-product`).should('have.text', t('en', 'productPicker.change'));
    dc(`${PREFIX}-picker-input`).should('not.exist');
  });

  it('the keyboard works: arrow down to an option, Enter picks it', () => {
    mountPicker('en');
    dc(`${PREFIX}-picker-input`).type('salmon');
    dc(`${PREFIX}-picker-option`).should('have.length', 2);
    dc(`${PREFIX}-picker-input`).type('{downarrow}{downarrow}{enter}');

    cy.get('@onPick').should('have.been.calledOnceWith', { id: 'p-smoked', name: 'Smoked salmon' });
    dc(`${PREFIX}-product`).should('have.text', 'Smoked salmon');
  });

  it('Change opens the search again and a second pick replaces the first', () => {
    mountPicker('en');
    dc(`${PREFIX}-picker-input`).type('rice');
    cy.contains(`[data-cy="${PREFIX}-picker-option"]`, 'Rice').click();
    dc(`${PREFIX}-product`).should('have.text', 'Rice');

    dc(`${PREFIX}-change-product`).click();
    dc(`${PREFIX}-picker-input`).should('be.visible').and('have.value', '');
    dc(`${PREFIX}-product`).should('not.exist');
    dc(`${PREFIX}-picker-input`).type('salmon');
    cy.contains(`[data-cy="${PREFIX}-picker-option"]`, /^Salmon$/).click();

    dc(`${PREFIX}-product`).should('have.text', 'Salmon');
    cy.get('@onPick').should('have.been.calledTwice');
  });

  it('a search with no match says so and picks nothing', () => {
    mountPicker('en');
    dc(`${PREFIX}-picker-input`).type('zzzz');

    dc(`${PREFIX}-picker-status`).should('contain.text', t('en', 'autocomplete.noResults'));
    dc(`${PREFIX}-picker-option`).should('not.exist');
    cy.get('@onPick').should('not.have.been.called');
  });

  it('the hooks follow the prefix: another prefix gives other selectors', () => {
    stubProducts('en');
    mountConnected(
      'en',
      createElement(ProductPicker, { position: 1, productName: 'Rice', onPick: () => undefined, dataCyPrefix: 'admin-form-ingredient-1' }),
    );

    dc('admin-form-ingredient-1-product').should('have.text', 'Rice');
    dc('admin-form-ingredient-1-change-product').should('be.visible');
    dc(`${PREFIX}-product`).should('not.exist');
  });
});

describe('ProductPicker: languages and accessibility', () => {
  (['bg', 'fi'] as const).forEach((lang) => {
    it(`${lang}: the label, the request language and the names follow the UI language`, () => {
      mountPicker(lang, 2);
      cy.contains('label', t(lang, 'productPicker.search', { position: 2 })).should('be.visible');
      dc(`${PREFIX}-picker-input`).type(NAMES[lang].salmon.slice(0, 3));

      cy.wait('@products').its('request.headers.accept-language').should('equal', lang);
      cy.contains(`[data-cy="${PREFIX}-picker-option"]`, NAMES[lang].salmon).click();
      dc(`${PREFIX}-product`).should('have.text', NAMES[lang].salmon);
      dc(`${PREFIX}-change-product`).should('have.text', t(lang, 'productPicker.change'));
    });
  });

  it('the search field, the open list and the chosen state pass axe', () => {
    mountPicker('en');
    dc(`${PREFIX}-picker-input`).type('salmon');
    dc(`${PREFIX}-picker-option`).should('have.length', 2);
    cy.injectAxe();
    cy.checkA11y(`[data-cy="${PREFIX}-picker"]`, { includedImpacts: ['serious', 'critical'] });

    cy.contains(`[data-cy="${PREFIX}-picker-option"]`, /^Salmon$/).click();
    dc(`${PREFIX}-product`).should('be.visible');
    cy.checkA11y(undefined, { includedImpacts: ['serious', 'critical'] });
  });
});
