// Moving bought shopping-list products into a signed-in account's fridge (SnapMyFridge S1): the server replaces the amount it is
// given, so the client sends the sum of what the fridge holds and what was bought. Real app, API and seeded database. Owner: qa-test.
import { signInThroughForm } from '../support/auth';
import { E2E_USER } from '../support/e2eData';
import { checkProduct, fillList, freshAccount, REFERENCE_LIST } from '../support/shoppingListApi';

const ITEMS_URL = '/api/v1/me/fridge/items';
const FRIDGE_URL = '/api/v1/me/fridge';

describe('Shopping list: move bought products to the account fridge', () => {
  it('the milk already in the fridge (200 ml) and the bought milk (900 ml) are sent as one amount of 1100 ml', () => {
    freshAccount(E2E_USER).then((token) => {
      const headers = { Authorization: `Bearer ${token}` };
      cy.request({ method: 'DELETE', url: FRIDGE_URL, headers }).its('status').should('eq', 204);

      // The shopping list needs 900 ml of milk (three recipes); the fridge already holds 200 ml; the milk is ticked as bought.
      fillList(token, REFERENCE_LIST).then((productIds) => {
        cy.request({
          method: 'POST',
          url: ITEMS_URL,
          headers,
          body: { items: [{ productId: productIds.Milk, quantity: { unit: 'millilitre', amount: 200 } }] },
        })
          .its('status')
          .should('eq', 200);
        checkProduct(token, productIds.Milk!, true);
      });
    });

    signInThroughForm('en', E2E_USER);
    cy.intercept({ method: 'GET', pathname: FRIDGE_URL }).as('fridge');
    cy.intercept({ method: 'POST', pathname: ITEMS_URL }).as('move');

    cy.visit('/en/dashboard#shopping-list');
    cy.wait('@fridge');
    cy.dataCy('shopping-list-move').should('be.visible').click();

    cy.wait('@move')
      .its('request.body.items')
      .should((items: { productId: string; quantity?: { unit: string; amount: number } }[]) => {
        const milk = items.find((item) => item.quantity?.unit === 'millilitre');
        expect(milk, 'the bought milk is sent').to.exist;
        expect(milk?.quantity?.amount, 'the fridge amount plus the bought amount').to.equal(1100);
      });
  });
});
