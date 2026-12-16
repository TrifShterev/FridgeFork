// features/admin, the price-region editor of an account: the select shows the account's region, Save is enabled only after a
// change and sends the chosen region, the saved toast names the account, and the server's refusal (a rule of the role ladder)
// is shown as an alert. Stubbed network. Owner: qa-test.
import { createElement } from 'react';
import { PriceRegionEditor } from '../../src/features/admin/PriceRegionEditor';
import { ADMIN_USER, adminRow, problemResponse } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

const USER_ID = '33333333-3333-3333-3333-333333333333';
const PATH = `/api/v1/admin/users/${USER_ID}/price-region`;

function mountEditor(lang: 'bg' | 'en' | 'fi' = 'en', region: 'europe' | 'bulgaria' = 'europe') {
  mountConnected(lang, createElement(PriceRegionEditor, { user: adminRow({ id: USER_ID, priceRegion: region }) }), { user: ADMIN_USER });
}

afterEach(() => {
  endSession();
});

describe('Admin price-region editor', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: shows the title, the account's region, and Save is disabled until the region changes`, () => {
      mountEditor(lang, 'bulgaria');

      dc('admin-price-region').should('contain.text', t(lang, 'admin.priceRegion.title'));
      dc('admin-price-region-select').should('have.value', 'bulgaria');
      dc('admin-price-region-save').should('be.disabled').and('contain.text', t(lang, 'admin.priceRegion.save'));
    });
  });

  it('Save sends the chosen region and shows the toast, then disables Save again', () => {
    cy.intercept({ method: 'PUT', pathname: PATH }, (req) => {
      req.reply({ body: adminRow({ id: USER_ID, priceRegion: (req.body as { region: 'europe' | 'bulgaria' }).region }) });
    }).as('save');
    mountEditor();

    dc('admin-price-region-select').select('bulgaria');
    dc('admin-price-region-save').should('be.enabled').click();

    cy.wait('@save').its('request.body').should('deep.equal', { region: 'bulgaria' });
    dc('admin-price-region-toast').should('contain.text', 'cook@example.com');
    dc('admin-price-region-save').should('be.disabled');
  });

  it('a refusal from the server (403) is shown as an alert and Save stays available', () => {
    cy.intercept({ method: 'PUT', pathname: PATH }, problemResponse(403, 'forbidden')).as('save');
    mountEditor();

    dc('admin-price-region-select').select('bulgaria');
    dc('admin-price-region-save').click();

    cy.wait('@save');
    dc('admin-price-region-error').should('be.visible');
    dc('admin-price-region-save').should('be.enabled');
  });
});
