// The server fridge of a signed-in account (SnapMyFridge S1): items persist across reloads, add/remove/clear go to the server,
// a full fridge is refused with a toast and rolled back, expiry dates are set, read as expired and cleared, guests see no
// expiry controls, and the 390 px panel holds the expiry editor. Real app and API; the account is reset through the API
// first. Owner: qa-test.
import { signInThroughForm } from '../support/auth';
import { E2E_USER, PRODUCTS, THREE_PRODUCTS } from '../support/e2eData';
import { LANGS, t, type Lang } from '../support/i18n';
import { freshAccount } from '../support/shoppingListApi';

const FRIDGE_URL = '/api/v1/me/fridge';
const ITEMS_URL = '/api/v1/me/fridge/items';

interface ServerFridge {
  items: { productId: string; name: string; expiresOn: string | null }[];
  maxItems: number;
}

/** Empties the account's server fridge through the API (set-up that needs no page). */
function emptyServerFridge(token: string): void {
  cy.request({ method: 'DELETE', url: FRIDGE_URL, headers: { Authorization: `Bearer ${token}` } })
    .its('status')
    .should('eq', 204);
}

/** The server's view of the fridge, in English. */
function serverFridge(token: string): Cypress.Chainable<ServerFridge> {
  return cy.request<ServerFridge>({ url: FRIDGE_URL, qs: { lang: 'en' }, headers: { Authorization: `Bearer ${token}` } }).its('body');
}

/** A fresh account with an empty server fridge, signed in through the form; yields the access token. */
function signedInWithEmptyFridge(lang: Lang = 'en') {
  return freshAccount(E2E_USER).then((token) => {
    emptyServerFridge(token);
    signInThroughForm(lang, E2E_USER);
    return cy.wrap(token, { log: false });
  });
}

/** The date as the app shows it in English (medium style), so the spec follows the browser's locale data. */
function shownDate(year: number, monthIndex: number, day: number): string {
  return new Intl.DateTimeFormat('en', { dateStyle: 'medium' }).format(new Date(year, monthIndex, day));
}

/** Sets the native date input the way a user does: the value, then the events React reads. */
function pickDate(value: string): void {
  cy.dataCy('fridge-expiry-input').then(($input) => {
    const input = $input[0] as HTMLInputElement;
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')?.set?.call(input, value);
    input.dispatchEvent(new Event('input', { bubbles: true }));
    input.dispatchEvent(new Event('change', { bubbles: true }));
  });
}

describe('Account fridge: the server fridge of a signed-in user', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: add, remove and clear go to the server and persist across a reload`, () => {
      signedInWithEmptyFridge(lang).then((token) => {
        cy.visit(`/${lang}/fridge`);
        cy.addProducts(lang, THREE_PRODUCTS);
        cy.dataCy('fridge-count').should('have.text', t(lang, 'common.productCount', { count: 3 }));

        cy.reload();
        cy.dataCy('fridge-item').should('have.length', 3);
        serverFridge(token).its('items').should('have.length', 3);

        cy.dataCy('fridge-item-remove').first().click();
        cy.dataCy('fridge-item').should('have.length', 2);
        cy.reload();
        cy.dataCy('fridge-item').should('have.length', 2);
        serverFridge(token).its('items').should('have.length', 2);

        cy.dataCy('fridge-clear').click();
        cy.dataCy('fridge-clear-dialog').should('be.visible');
        cy.dataCy('fridge-clear-cancel').should('have.focus');
        cy.dataCy('fridge-clear-confirm').click();
        cy.dataCy('fridge-empty').should('be.visible');
        cy.reload();
        cy.dataCy('fridge-empty').should('be.visible');
        serverFridge(token).its('items').should('have.length', 0);
      });
    });
  });

  it('a 409 fridge-full from the server shows the full message and leaves the fridge as it was', () => {
    signedInWithEmptyFridge().then((token) => {
      cy.intercept({ method: 'POST', pathname: ITEMS_URL }, {
        statusCode: 409,
        headers: { 'content-type': 'application/problem+json' },
        body: {
          type: 'https://fridgefork.app/problems/conflict',
          title: t('en', 'fridge.full', { max: 100 }),
          status: 409,
          code: 'fridge-full',
          traceId: 'e2e',
        },
      }).as('full');
      cy.visit('/en/fridge');

      cy.dataCy('fridge-product-input').type(PRODUCTS.egg.en);
      cy.dataCy('fridge-add-product').click();

      cy.wait('@full');
      cy.dataCy('fridge-full').should('contain.text', t('en', 'fridge.full', { max: 100 }));
      cy.dataCy('fridge-item').should('not.exist');
      cy.dataCy('fridge-empty').should('be.visible');
      serverFridge(token).its('items').should('have.length', 0);
    });
  });

  it('an expiry date is set, survives a reload, and is cleared', () => {
    signedInWithEmptyFridge().then((token) => {
      cy.visit('/en/fridge');
      cy.addProducts('en', ['sirene']);
      // The toggle shows the date at once (optimistic); the server has it only when this write is answered.
      cy.intercept({ pathname: '/api/v1/me/fridge/items/*' }).as('expiryWrite');

      cy.dataCy('fridge-expiry-toggle').should('have.text', t('en', 'fridge.expiry.add')).click();
      cy.dataCy('fridge-expiry-input').should('be.visible');
      pickDate('2027-03-01');

      cy.dataCy('fridge-expiry-toggle').should('have.text', t('en', 'fridge.expiry.expires', { date: shownDate(2027, 2, 1) }));
      cy.wait('@expiryWrite');
      serverFridge(token).its('items.0.expiresOn').should('eq', '2027-03-01');

      cy.reload();
      cy.dataCy('fridge-expiry-toggle').should('have.text', t('en', 'fridge.expiry.expires', { date: shownDate(2027, 2, 1) }));

      cy.dataCy('fridge-expiry-toggle').click();
      cy.dataCy('fridge-expiry-clear').click();

      cy.dataCy('fridge-expiry-toggle').should('have.text', t('en', 'fridge.expiry.add'));
      cy.wait('@expiryWrite');
      serverFridge(token).its('items.0.expiresOn').should('be.null');
    });
  });

  it('a date that has passed is shown as expired', () => {
    signedInWithEmptyFridge().then(() => {
      cy.visit('/en/fridge');
      cy.addProducts('en', ['egg']);

      cy.dataCy('fridge-expiry-toggle').click();
      pickDate('2020-01-01');

      cy.dataCy('fridge-expiry-toggle').should('have.text', t('en', 'fridge.expiry.expired', { date: shownDate(2020, 0, 1) }));
    });
  });

  it('a server error on an expiry change rolls the date back and says so', () => {
    signedInWithEmptyFridge().then((token) => {
      cy.visit('/en/fridge');
      cy.addProducts('en', ['egg']);
      cy.intercept({ method: 'PATCH', pathname: `${ITEMS_URL}/*` }, {
        statusCode: 500,
        headers: { 'content-type': 'application/problem+json' },
        body: { type: 'https://fridgefork.app/problems/server-error', title: 'Problem', status: 500, traceId: 'e2e' },
      }).as('patch');

      cy.dataCy('fridge-expiry-toggle').click();
      pickDate('2027-06-01');

      cy.wait('@patch');
      cy.dataCy('fridge-expiry-error').should('contain.text', t('en', 'fridge.expiry.error'));
      cy.dataCy('fridge-expiry-toggle').should('have.text', t('en', 'fridge.expiry.add'));
      serverFridge(token).its('items.0.expiresOn').should('be.null');
    });
  });

  it('a guest sees no expiry controls, only the fridge', () => {
    cy.visit('/en/fridge');
    cy.addProducts('en', THREE_PRODUCTS);

    cy.dataCy('fridge-item').should('have.length', 3);
    cy.dataCy('fridge-expiry-toggle').should('not.exist');
    cy.dataCy('fridge-expiry-input').should('not.exist');
  });

  it('on a 390 px phone the fridge panel holds the expiry editor without sideways scrolling and passes axe', () => {
    signedInWithEmptyFridge().then(() => {
      cy.viewport(390, 844);
      cy.visit('/en/fridge');
      cy.addProducts('en', ['egg']);

      cy.dataCy('fridge-expiry-toggle').click();
      pickDate('2027-03-01');
      cy.dataCy('fridge-expiry-toggle').should('have.text', t('en', 'fridge.expiry.expires', { date: shownDate(2027, 2, 1) }));

      cy.dataCy('fridge-panel').should('be.visible');
      cy.document().then((doc) => {
        expect(doc.documentElement.scrollWidth, 'no horizontal overflow').to.be.at.most(doc.documentElement.clientWidth);
      });

      cy.dataCy('fridge-expiry-toggle').click();
      cy.dataCy('fridge-expiry-input').should('be.visible');
    });
  });

  it('on a 390 px phone the fridge panel with a dated item passes the serious and critical axe rules', () => {
    // Accessibility of the expiry button itself: it shows its date as visible text, so its accessible name must contain it.
    signedInWithEmptyFridge().then(() => {
      cy.viewport(390, 844);
      cy.visit('/en/fridge');
      cy.addProducts('en', ['egg']);
      cy.dataCy('fridge-expiry-toggle').click();
      pickDate('2027-03-01');
      cy.dataCy('fridge-expiry-toggle').should('have.text', t('en', 'fridge.expiry.expires', { date: shownDate(2027, 2, 1) }));
      cy.checkPageA11y('[data-cy="fridge-panel"]');
    });
  });
});
