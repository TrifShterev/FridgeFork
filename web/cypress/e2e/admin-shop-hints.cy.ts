// Admin shop hints: search the catalogue for a product (with or without hints) and correct a name. Written by qa-test;
// real app, API and the seeded database. The seeded tomato has no shop hints. The name is changed and then restored
// through the same screen, so the seed stays as it was.
import { signInAsAdminThroughForm } from '../support/auth';
import { PRODUCTS } from '../support/e2eData';

const ORIGINAL = PRODUCTS.tomato.fi;
const CORRECTED = `${ORIGINAL} korjattu`;

/** Resolves the product id of the first card whose Finnish name field holds exactly `value`. */
function productIdOf(value: string) {
  return cy
    .get('[data-cy="admin-shop-hints-name-fi"]')
    .should(($inputs) => {
      const match = $inputs.toArray().some((element) => (element as HTMLInputElement).value === value);
      expect(match, `a card named "${value}"`).to.equal(true);
    })
    .then(($inputs) => {
      const input = $inputs.toArray().find((element) => (element as HTMLInputElement).value === value)!;
      return input.closest('[data-cy="admin-shop-hints-card"]')!.getAttribute('data-product-id')!;
    });
}

function rename(from: string, to: string) {
  cy.dataCy('admin-shop-hints-search').clear().type(from);
  cy.dataCy('admin-shop-hints-search-hint').should('be.visible');
  cy.dataCy('admin-shop-hints-filter-status').should('be.disabled');
  productIdOf(from).then((id) => {
    const card = `[data-cy="admin-shop-hints-card"][data-product-id="${id}"]`;
    cy.get(`${card} [data-cy="admin-shop-hints-name-fi"]`).clear().type(to);
    cy.get(`${card} [data-cy="admin-shop-hints-save"]`).click();
  });
  cy.dataCy('admin-shop-hints-saved-toast').should('be.visible');
}

describe('Admin shop hints: search', () => {
  it('finds a product that has no hints, corrects its Finnish name and restores it', () => {
    signInAsAdminThroughForm('en');
    cy.visit('/en/admin/shop-hints?lang=fi');
    cy.dataCy('admin-shop-hints-title').should('be.visible');

    rename(ORIGINAL, CORRECTED);
    rename(CORRECTED, ORIGINAL);
  });

  it('says so when nothing matches', () => {
    signInAsAdminThroughForm('en');
    cy.visit('/en/admin/shop-hints');

    cy.dataCy('admin-shop-hints-search').type('zzzqqqnomatch');

    cy.dataCy('admin-shop-hints-empty').should('be.visible');
  });
});
