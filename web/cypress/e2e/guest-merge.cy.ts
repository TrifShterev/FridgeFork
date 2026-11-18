// The guest fridge merged into the account at sign-in (SnapMyFridge S1): exactly one upload with guestMerge = true, the browser's
// guest store emptied after it, the "merged" toast, no second upload on reload, more than 100 guest items sent in two chunks,
// and a full account fridge that refuses the merge while the guest items stay in the browser. Real app and API for the
// one-upload cases; the chunk and refusal cases stub the upload with cy.intercept. Owner: qa-test.
import { signInThroughForm } from '../support/auth';
import { E2E_USER, THREE_PRODUCTS } from '../support/e2eData';
import { t } from '../support/i18n';
import { freshAccount } from '../support/shoppingListApi';

const ITEMS_URL = '/api/v1/me/fridge/items';
const FRIDGE_URL = '/api/v1/me/fridge';

/** The guest store's stored items (localStorage `ff.fridge`, schema v1). */
function guestItems(): Cypress.Chainable<{ productId: string }[]> {
  return cy.window().then((win) => {
    const stored = JSON.parse(win.localStorage.getItem('ff.fridge') ?? 'null') as { data: { items: { productId: string }[] } } | null;
    return stored?.data.items ?? [];
  });
}

/** Signs in on a fresh account whose server fridge is empty; the browser's guest fridge must already be filled. */
function signInWithEmptyServerFridge(): void {
  freshAccount(E2E_USER).then((token) => {
    cy.request({ method: 'DELETE', url: FRIDGE_URL, headers: { Authorization: `Bearer ${token}` } }).its('status').should('eq', 204);
  });
  signInThroughForm('en', E2E_USER);
}

describe('Guest fridge merge at sign-in', () => {
  it('one upload with guestMerge = true, the guest store is emptied, and the merged toast shows', () => {
    cy.visit('/en/fridge');
    cy.addProducts('en', THREE_PRODUCTS);
    cy.intercept({ method: 'POST', pathname: ITEMS_URL }).as('merge');

    signInWithEmptyServerFridge();

    cy.wait('@merge').its('request.body').should((body) => {
      expect(body.guestMerge).to.equal(true);
      expect(body.items).to.have.length(3);
      expect(body.items.map((item: { productId: string }) => item.productId).sort()).to.have.length(3);
    });
    cy.dataCy('fridge-merged').should('contain.text', t('en', 'fridge.merged', { count: 3 }));
    guestItems().should('have.length', 0);
  });

  it('a reload after the merge sends nothing more: the guest store is empty and the server has the items', () => {
    cy.visit('/en/fridge');
    cy.addProducts('en', THREE_PRODUCTS);
    cy.intercept({ method: 'POST', pathname: ITEMS_URL }).as('merge');
    signInWithEmptyServerFridge();
    cy.dataCy('fridge-merged').should('be.visible');
    cy.wait('@merge');

    cy.visit('/en/fridge');
    cy.dataCy('fridge-item').should('have.length', 3);
    cy.reload();
    cy.dataCy('fridge-item').should('have.length', 3);
    cy.get('@merge.all').should('have.length', 1);
  });

  it('more than 100 guest items go up in two chunks of at most 100 (answered by the stub)', () => {
    const items = Array.from({ length: 120 }, (_, index) => ({
      productId: `00000000-0000-4000-8000-${String(index + 1).padStart(12, '0')}`,
      name: `Stub ${index + 1}`,
      category: 'vegetables',
      isPantryStaple: false,
    }));
    cy.visit('/en/fridge', {
      onBeforeLoad(win) {
        win.localStorage.setItem('ff.fridge', JSON.stringify({ v: 1, data: { clientId: 'e2e-chunks', items } }));
      },
    });
    cy.intercept({ method: 'POST', pathname: ITEMS_URL }, {
      statusCode: 200,
      body: { added: 100, updated: 0, unchanged: 0, totalCount: 100 },
    }).as('chunk');

    signInWithEmptyServerFridge();

    cy.wait('@chunk').its('request.body.items').should('have.length', 100);
    cy.wait('@chunk').its('request.body.items').should('have.length', 20);
    cy.get('@chunk.all').should('have.length', 2);
    cy.dataCy('fridge-merged').should('contain.text', t('en', 'fridge.merged', { count: 120 }));
  });

  it('a full account fridge refuses the merge: the guest items stay in the browser and the user is told', () => {
    cy.visit('/en/fridge');
    cy.addProducts('en', THREE_PRODUCTS);
    cy.intercept({ method: 'POST', pathname: ITEMS_URL }, {
      statusCode: 409,
      headers: { 'content-type': 'application/problem+json' },
      body: { type: 'https://fridgefork.app/problems/conflict', title: 'Your fridge is full.', status: 409, code: 'fridge-full', traceId: 'e2e' },
    }).as('full');

    signInWithEmptyServerFridge();

    cy.wait('@full').its('request.body.guestMerge').should('eq', true);
    cy.dataCy('fridge-merge-full').should('contain.text', t('en', 'fridge.mergeFull'));
    cy.dataCy('fridge-merged').should('not.exist');
    guestItems().should('have.length', 3);
  });

  it('a failed upload that moved nothing keeps the guest items and says it will be tried again', () => {
    cy.visit('/en/fridge');
    cy.addProducts('en', THREE_PRODUCTS);
    cy.intercept({ method: 'POST', pathname: ITEMS_URL }, {
      statusCode: 500,
      headers: { 'content-type': 'application/problem+json' },
      body: { type: 'https://fridgefork.app/problems/server-error', title: 'Problem', status: 500, traceId: 'e2e' },
    }).as('failed');

    signInWithEmptyServerFridge();

    cy.wait('@failed');
    cy.dataCy('fridge-merge-error').should('contain.text', t('en', 'fridge.mergeFailed'));
    guestItems().should('have.length', 3);
  });
});
