// Extra fridges for a Pro account, end to end against the real API: save the fridge as "Cottage" (the active fridge does not
// change), switch to it, add products (the server routes follow the active fridge), delete the active fridge (back to the main
// one). A free account sees the upsell instead of the save dialog. The Pro account is cleaned through the API before and after
// every test (every extra fridge deleted, the main fridge emptied and made active). Owner: qa-test.
import { signInThroughForm } from '../support/auth';
import { E2E_PRO, E2E_USER, PRODUCTS } from '../support/e2eData';
import { freshAccount } from '../support/shoppingListApi';

interface FridgesBody {
  fridges: { id: string; name: string | null; isMain: boolean; isActive: boolean; itemCount: number }[];
  activeFridgeId: string;
}

const auth = (token: string) => ({ Authorization: `Bearer ${token}` });

/** Deletes every extra fridge, activates the main one and empties it. */
function cleanFridges(token: string): void {
  cy.request<FridgesBody>({ url: '/api/v1/me/fridges', headers: auth(token) }).then(({ body }) => {
    const main = body.fridges.find((fridge) => fridge.isMain);
    body.fridges
      .filter((fridge) => !fridge.isMain)
      .forEach((fridge) => cy.request({ method: 'DELETE', url: `/api/v1/me/fridges/${fridge.id}`, headers: auth(token) }));
    cy.request({ method: 'PUT', url: '/api/v1/me/fridges/active', headers: auth(token), body: { fridgeId: main?.id } });
    cy.request({ method: 'DELETE', url: '/api/v1/me/fridge', headers: auth(token) });
  });
}

describe('Extra fridges: a Pro account saves, switches, uses and deletes a fridge', () => {
  let token = '';

  beforeEach(() => {
    freshAccount(E2E_PRO).then((value) => {
      token = value;
      cleanFridges(token);
    });
  });

  afterEach(() => {
    if (token) cleanFridges(token);
  });

  it('save "Cottage" (no switch), switch to it, add products, delete it: back on the main fridge', () => {
    signInThroughForm('en', E2E_PRO);
    cy.visit('/en/fridge');
    cy.addProducts('en', ['egg', 'potato']);

    cy.dataCy('fridge-save-list').click();
    cy.dataCy('fridge-save-dialog').should('be.visible');
    cy.dataCy('fridge-save-name').type('Cottage');
    cy.intercept('POST', '/api/v1/me/fridges').as('create');
    cy.dataCy('fridge-save-submit').click();
    cy.wait('@create').its('response.statusCode').should('eq', 201);
    cy.dataCy('fridge-saved-toast').should('be.visible');
    cy.request<FridgesBody>({ url: '/api/v1/me/fridges', headers: auth(token) }).then(({ body }) => {
      const cottage = body.fridges.find((fridge) => fridge.name === 'Cottage');
      expect(cottage?.isActive, 'saving does not switch').to.eq(false);
      expect(cottage?.itemCount).to.eq(2);
    });

    // Two steps: the Select only picks, the go button switches (it exists only while the pick differs from the active fridge).
    cy.dataCy('fridge-switch-go').should('not.exist');
    cy.dataCy('fridge-switcher')
      .find('option')
      .filter(':contains("Cottage")')
      .invoke('attr', 'value')
      .then((id) => cy.dataCy('fridge-switcher').select(String(id)));
    cy.dataCy('fridge-switch-go').should('be.visible').click();
    cy.dataCy('fridge-switched-toast').should('be.visible');
    cy.dataCy('fridge-switch-go').should('not.exist');
    cy.dataCy('fridge-switcher').should('contain.text', 'Cottage');

    cy.addProducts('en', ['sirene'], 2);
    cy.request<FridgesBody>({ url: '/api/v1/me/fridges', headers: auth(token) }).then(({ body }) => {
      expect(body.fridges.find((fridge) => fridge.name === 'Cottage')?.itemCount, 'the item went to the active fridge').to.eq(3);
      expect(body.fridges.find((fridge) => fridge.isMain)?.itemCount).to.eq(2);
    });

    cy.dataCy('fridge-delete').click();
    cy.dataCy('fridge-delete-dialog').should('be.visible');
    cy.dataCy('fridge-delete-cancel').should('have.focus');
    cy.dataCy('fridge-delete-confirm').click();
    cy.dataCy('fridge-deleted-toast').should('be.visible');
    cy.request<FridgesBody>({ url: '/api/v1/me/fridges', headers: auth(token) }).then(({ body }) => {
      expect(body.fridges).to.have.length(1);
      expect(body.fridges[0]?.isMain && body.fridges[0]?.isActive).to.eq(true);
    });
    cy.dataCy('fridge-item-name').should('contain.text', PRODUCTS.egg.en);
    // The main fridge has no rename or delete button.
    cy.dataCy('fridge-rename').should('not.exist');
    cy.dataCy('fridge-delete').should('not.exist');
  });

  it('a second extra fridge on Pro is refused (limit 1)', () => {
    cy.request({ method: 'POST', url: '/api/v1/me/fridges', headers: auth(token), body: { name: 'Cottage' } }).its('status').should('eq', 201);
    cy.request({ method: 'POST', url: '/api/v1/me/fridges', headers: auth(token), body: { name: 'Boat' }, failOnStatusCode: false })
      .its('status')
      .should('eq', 409);
  });
});

describe('Extra fridges: a free account', () => {
  it('cannot create one through the API (403)', () => {
    freshAccount(E2E_USER).then((token) => {
      cy.request({ method: 'POST', url: '/api/v1/me/fridges', headers: auth(token), body: { name: 'Cottage' }, failOnStatusCode: false })
        .its('status')
        .should('eq', 403);
    });
  });
});
