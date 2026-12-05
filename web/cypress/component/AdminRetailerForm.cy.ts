// RetailerForm: inline validation mirrors the server's URL rules, the request body, 409 code taken, the test link. Owner: qa-test.
import { createElement } from 'react';
import { RetailerForm } from '../../src/features/admin/retailers/RetailerForm';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { mountConnected } from '../support/mountConnected';
import { adminRetailer } from '../support/shoppingBasketFixtures';

const ENDPOINT = '**/api/v1/admin/retailers';

function mountForm(retailer?: ReturnType<typeof adminRetailer>) {
  const onSaved = cy.stub().as('onSaved');
  mountConnected('en', createElement(RetailerForm, { ...(retailer ? { retailer } : {}), onSaved }));
  dc('admin-retailers-form').should('be.visible');
}

function fillValid() {
  dc('admin-retailers-code').type('new-shop');
  dc('admin-retailers-name').type('New Shop');
  dc('admin-retailers-country').select('FI');
  dc('admin-retailers-home-url').type('https://new-shop.e2e.test/');
  dc('admin-retailers-search-template').type('https://new-shop.e2e.test/s?q={q}', { parseSpecialCharSequences: false });
}

describe('RetailerForm: validation without a request', () => {
  beforeEach(() => {
    cy.intercept('POST', ENDPOINT, cy.spy().as('post'));
  });

  it('an empty form shows the field errors and sends nothing', () => {
    mountForm();

    dc('admin-retailers-submit').click();

    dc('admin-retailers-form').should('contain.text', t('en', 'admin.retailers.errors.code'));
    dc('admin-retailers-form').should('contain.text', t('en', 'admin.retailers.errors.name'));
    dc('admin-retailers-form').should('contain.text', t('en', 'admin.retailers.errors.country'));
    cy.get('@post').should('not.have.been.called');
  });

  [
    ['http home', 'http://new-shop.e2e.test/', 'notHttps'],
    ['credentials', 'https://u:p@new-shop.e2e.test/', 'credentials'],
    ['fragment', 'https://new-shop.e2e.test/#x', 'fragment'],
  ].forEach(([name, url, key]) => {
    it(`${name}: the home URL is refused`, () => {
      mountForm();
      fillValid();
      dc('admin-retailers-home-url').clear().type(url as string);

      dc('admin-retailers-submit').click();

      dc('admin-retailers-form').should('contain.text', t('en', `admin.retailers.errors.url.${key}`));
      cy.get('@post').should('not.have.been.called');
    });
  });

  it('a search template on another host or without {q} is refused', () => {
    mountForm();
    fillValid();
    dc('admin-retailers-search-template').clear().type('https://other.e2e.test/s?q={q}', { parseSpecialCharSequences: false });
    dc('admin-retailers-submit').click();
    dc('admin-retailers-form').should('contain.text', t('en', 'admin.retailers.errors.url.otherHost'));

    dc('admin-retailers-search-template').clear().type('https://new-shop.e2e.test/s?q=x');
    dc('admin-retailers-submit').click();
    dc('admin-retailers-form').should('contain.text', t('en', 'admin.retailers.errors.url.placeholder'));
    cy.get('@post').should('not.have.been.called');
  });

  it('a code with spaces or an out-of-range sort order is refused', () => {
    mountForm();
    fillValid();
    dc('admin-retailers-code').clear().type('bad code');
    dc('admin-retailers-sort-order').type('99999');

    dc('admin-retailers-submit').click();

    dc('admin-retailers-form').should('contain.text', t('en', 'admin.retailers.errors.code'));
    dc('admin-retailers-form').should('contain.text', t('en', 'admin.retailers.errors.sortOrder', { max: 10000 }));
    cy.get('@post').should('not.have.been.called');
  });
});

describe('RetailerForm: saving', () => {
  it('a valid form posts the trimmed body and reports the saved retailer', () => {
    cy.intercept('POST', ENDPOINT, { statusCode: 201, body: adminRetailer({ id: 'r-9', code: 'new-shop' }) }).as('create');
    mountForm();
    fillValid();

    dc('admin-retailers-submit').click();

    cy.wait('@create').its('request.body').should('deep.include', {
      code: 'new-shop',
      name: 'New Shop',
      countryCode: 'FI',
      homeUrl: 'https://new-shop.e2e.test/',
      searchUrlTemplate: 'https://new-shop.e2e.test/s?q={q}',
      productUrlTemplate: null,
      sortOrder: null,
    });
    cy.get('@onSaved').should('have.been.calledOnce');
    dc('admin-retailers-saved-toast').should('contain.text', t('en', 'admin.retailers.created'));
  });

  it('a taken code (409 retailer-code-taken) is shown on the code field', () => {
    cy.intercept('POST', ENDPOINT, {
      statusCode: 409,
      headers: { 'content-type': 'application/problem+json' },
      body: { type: 'about:blank', title: 'Conflict', status: 409, code: 'retailer-code-taken' },
    }).as('create');
    mountForm();
    fillValid();

    dc('admin-retailers-submit').click();

    cy.wait('@create');
    dc('admin-retailers-form').should('contain.text', t('en', 'admin.retailers.errors.codeTaken'));
    cy.get('@onSaved').should('not.have.been.called');
  });

  it('editing prefills the fields and sends a PUT', () => {
    cy.intercept('PUT', `${ENDPOINT}/r-1`, { statusCode: 200, body: adminRetailer({ name: 'Renamed' }) }).as('update');
    mountForm(adminRetailer());
    dc('admin-retailers-code').should('have.value', 'shop-a');
    dc('admin-retailers-name').clear().type('Renamed');

    dc('admin-retailers-submit').click();

    cy.wait('@update').its('request.body.name').should('eq', 'Renamed');
    dc('admin-retailers-saved-toast').should('contain.text', t('en', 'admin.retailers.updated'));
  });

  it('the test link appears only for a valid template and carries the sample term', () => {
    mountForm();
    dc('admin-retailers-test-link').should('be.disabled');
    fillValid();

    dc('admin-retailers-test-link').should('have.attr', 'href').and('match', /^https:\/\/new-shop\.e2e\.test\/s\?q=/);
    dc('admin-retailers-test-link').should('have.attr', 'rel', 'noopener noreferrer');
  });
});
