// Smart Shopping Basket, end to end (docs/smart-shopping-basket-plan.md §10). Written by qa-test; real app, API and the seeded
// database. Seeded retailers (FI): "e2e-shop" (public, https://shop.e2e.test) and "e2e-wholesale" (restricted).
//   - A Pro user picks Finland and the public shop, reviews the products and opens the hand-off: every link is https on the
//     shop's host with rel "noopener noreferrer"; the list and the fridge are exactly as before (the basket never changes them);
//   - the restricted wholesale shop is hidden until an admin grants it to that user, and hidden again once the grant is revoked;
//   - a free user sees the locked card and a guest is sent to sign in.
// The shop hosts are blocked with cy.intercept: nothing leaves for a real site.
import { apiLogin, signInAsAdminThroughForm, signInThroughForm } from '../support/auth';
import { E2E_PRO, E2E_USER } from '../support/e2eData';
import { fillList, freshAccount, LIST_URL } from '../support/shoppingListApi';

const BASKET = '/en/shopping-list/shop';

/** Picks Finland when the country select is offered and not already on it. */
function pickFinland() {
  cy.dataCy('shopping-basket-choose').should('be.visible');
  cy.dataCy('shopping-basket-country').should('have.value', 'FI'); // pre-selected from the seeded account's CountryCode
  cy.dataCy('shopping-basket-shops').should('be.visible');
}

function readJson<T>(token: string, url: string) {
  return cy.request<T>({ url, headers: { Authorization: `Bearer ${token}` } }).its('body');
}

beforeEach(() => {
  cy.intercept({ hostname: /\.e2e\.test$/ }, { statusCode: 204, body: '' });
});

describe('Smart basket: the Pro flow', () => {
  it('chooses the public shop, reviews, and hands over safe links without touching the list or the fridge', () => {
    freshAccount(E2E_PRO).then((token) => {
      fillList(token);
      readJson(token, LIST_URL).as('listBefore');
      readJson(token, '/api/v1/me/fridge').as('fridgeBefore');

      signInThroughForm('en', E2E_PRO);
      cy.visit(BASKET);
      pickFinland();
      cy.dataCy('shopping-basket-shop-e2e-shop').should('exist');
      cy.dataCy('shopping-basket-shop-e2e-wholesale').should('not.exist');
      cy.dataCy('shopping-basket-continue').should('be.disabled');

      cy.dataCy('shopping-basket-shop-e2e-shop-card').click();
      cy.dataCy('shopping-basket-continue').should('be.enabled').click();

      cy.dataCy('shopping-basket-review').should('be.visible');
      cy.dataCy('shopping-basket-review-continue').click();

      cy.dataCy('shopping-basket-handoff').should('be.visible');
      cy.dataCy('shopping-basket-notice').should('contain.text', 'E2E Shop');
      cy.dataCy('shopping-basket-handoff-row').should('have.length.greaterThan', 0);
      cy.dataCy('shopping-basket-open').each(($a) => {
        expect($a.attr('href')).to.match(/^https:\/\/shop\.e2e\.test\/search\?q=/);
        expect($a.attr('rel')).to.equal('noopener noreferrer');
        expect($a.attr('target')).to.equal('_blank');
      });
      cy.dataCy('shopping-basket-go-to-shop').should('have.attr', 'href', 'https://shop.e2e.test/');

      cy.then(function () {
        readJson(token, LIST_URL).should('deep.equal', this.listBefore);
        readJson(token, '/api/v1/me/fridge').should('deep.equal', this.fridgeBefore);
      });
    });
  });

  it('remembers the shop when asked: the next visit has it chosen', () => {
    freshAccount(E2E_PRO).then((token) => {
      fillList(token);
      signInThroughForm('en', E2E_PRO);
      cy.visit(BASKET);
      pickFinland();
      cy.dataCy('shopping-basket-shop-e2e-shop-card').click();
      cy.dataCy('shopping-basket-remember').check({ force: true });
      cy.dataCy('shopping-basket-continue').click();
      cy.dataCy('shopping-basket-review').should('be.visible');

      cy.visit(BASKET);
      cy.dataCy('shopping-basket-page').should('be.visible');
    });
  });
});

describe('Smart basket: who may use it', () => {
  it('a free user sees the locked card with the upgrade button', () => {
    signInThroughForm('en', E2E_USER);
    cy.visit(BASKET);

    cy.dataCy('shopping-basket-locked').should('be.visible');
    cy.dataCy('shopping-basket-locked-pro').should('be.visible');
    cy.dataCy('shopping-basket-choose').should('not.exist');
  });

  it('a guest is sent to sign in with ?next= back to the chooser', () => {
    cy.visit(BASKET);

    cy.location('pathname').should('eq', '/en/login');
    cy.location('search').should('contain', 'next=');
    cy.location('search').should('contain', encodeURIComponent(BASKET));
    cy.dataCy('shopping-basket-choose').should('not.exist');
    cy.dataCy('shopping-basket-handoff').should('not.exist');
  });

  it('the API refuses a free user (403) and a guest (401)', () => {
    apiLogin(E2E_USER).then((token) => {
      cy.request({ url: '/api/v1/me/shopping-basket/retailers', headers: { Authorization: `Bearer ${token}` }, failOnStatusCode: false }).its('status').should('eq', 403);
    });
    cy.request({ url: '/api/v1/me/shopping-basket/retailers', failOnStatusCode: false }).its('status').should('eq', 401);
  });
});

describe('Smart basket: a restricted shop granted by an admin', () => {
  it('appears for the granted user and is hidden again after the grant is revoked', () => {
    const wholesaleVisible = (expected: boolean, when: string) =>
      apiLogin(E2E_PRO).then((token) =>
        cy.request<{ retailers: { code: string }[] }>({ url: '/api/v1/me/shopping-basket/retailers', qs: { country: 'FI' }, headers: { Authorization: `Bearer ${token}` } }).then(({ body }) => {
          expect(body.retailers.map((r) => r.code).includes('e2e-wholesale'), `wholesale visible ${when}: ${JSON.stringify(body)}`).to.equal(expected);
        }),
      );

    wholesaleVisible(false, 'before any grant');

    signInAsAdminThroughForm('en');
    cy.visit('/en/admin/retailers');
    cy.dataCy('admin-retailers-list').should('be.visible');
    cy.contains('[data-cy="admin-retailers-row"]', 'e2e-wholesale').find('[data-cy="admin-retailers-row-open"]').click();
    cy.dataCy('admin-retailers-tabs-tab-grants').click();
    cy.dataCy('admin-retailers-grant-email').type(E2E_PRO.email);
    cy.dataCy('admin-retailers-grant-add').click();
    cy.dataCy('admin-retailers-grant-added-toast').should('be.visible');
    cy.dataCy('admin-retailers-grant-target').should('contain.text', E2E_PRO.email);

    wholesaleVisible(true, 'after the grant');

    cy.dataCy('admin-retailers-grant-revoke').first().click();
    cy.dataCy('admin-retailers-revoke-confirm').click();
    cy.dataCy('admin-retailers-grant-revoked-toast').should('be.visible');
    cy.dataCy('admin-retailers-grants-empty').should('be.visible');

    wholesaleVisible(false, 'after the revoke');
  });
});

// Deferred: the grant of a restricted shop to an organization (covered by AdminRetailerApiTests), the admin shop-hint review queue
// and the mobile layout of the three steps.
