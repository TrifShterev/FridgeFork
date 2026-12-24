// Admin shop hints: search the catalogue for a product (with or without hints) and correct a name. Written by qa-test;
// real app, API and the seeded database. The seeded tomato has no shop hints. The name is changed and then restored
// through the same screen, so the seed stays as it was (checked through the API: later specs look it up by name).
import { signInAsAdminThroughForm } from '../support/auth';
import { PRODUCTS } from '../support/e2eData';
import { productIdOf } from '../support/userRecipesApi';

const ORIGINAL = PRODUCTS.tomato.fi;
const CORRECTED = `${ORIGINAL} korjattu`;

/** The id of the card whose heading is exactly `name`. The heading renders from the list data, not the form. */
function cardIdOf(name: string) {
  const named = ($headings: JQuery<HTMLElement>) => $headings.toArray().find((element) => element.textContent === name);
  return cy
    .get('[data-cy="admin-shop-hints-product-name"]')
    .should(($headings) => {
      expect(named($headings), `a card headed "${name}"`).to.not.equal(undefined);
    })
    .then(($headings) => named($headings)!.closest('[data-cy="admin-shop-hints-card"]')!.getAttribute('data-product-id')!);
}

/** Needs the `saveHints` intercept. Each save is proved by its own request and toast. */
function rename(from: string, to: string) {
  cy.dataCy('admin-shop-hints-search').clear().type(from);
  cy.dataCy('admin-shop-hints-search-hint').should('be.visible');
  cy.dataCy('admin-shop-hints-filter-status').should('be.disabled');
  // Waiting for the heading matters: a card with stale data would see no change on restore and send nothing.
  cardIdOf(from).then((id) => {
    const card = `[data-cy="admin-shop-hints-card"][data-product-id="${id}"]`;
    cy.get(`${card} [data-cy="admin-shop-hints-name-fi"]`).clear().type(to);
    cy.get(`${card} [data-cy="admin-shop-hints-save"]`).click();
  });
  cy.wait('@saveHints').then(({ request, response }) => {
    expect(request.body.fi.name).to.equal(to);
    expect(response?.statusCode).to.equal(200);
  });
  cy.dataCy('admin-shop-hints-saved-toast').should('be.visible');
  cy.dataCy('admin-shop-hints-saved-toast-dismiss').click();
  cy.dataCy('admin-shop-hints-saved-toast').should('not.exist');
}

describe('Admin shop hints: search', () => {
  it('finds a product that has no hints, corrects its Finnish name and restores it', () => {
    signInAsAdminThroughForm('en');
    cy.visit('/en/admin/shop-hints?lang=fi');
    cy.dataCy('admin-shop-hints-title').should('be.visible');

    cy.intercept('PUT', '**/api/v1/admin/products/*/catalogue-hints*').as('saveHints');

    rename(ORIGINAL, CORRECTED);
    rename(CORRECTED, ORIGINAL);
    productIdOf('tomato', 'fi');
  });

  it('says so when nothing matches', () => {
    signInAsAdminThroughForm('en');
    cy.visit('/en/admin/shop-hints');

    cy.dataCy('admin-shop-hints-search').type('zzzqqqnomatch');

    cy.dataCy('admin-shop-hints-empty').should('be.visible');
  });
});
