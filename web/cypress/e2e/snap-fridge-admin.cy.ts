// SnapMyFridge statistics for an Admin (/admin/scans): the summary and the daily table render from the real API, changing
// the period asks the API again, and a non-admin gets the forbidden page and a 403 from the statistics API. A Pro account
// makes the scans first, so the table has rows. The real app and API run with the fake vision client. Owner: qa-test.
import { signInAsAdminThroughForm, signInThroughForm } from '../support/auth';
import { E2E_USER } from '../support/e2eData';
import { t } from '../support/i18n';
import { memberWithPlan, postScan, superAdminToken, tokenOf, type Member } from '../support/snapE2e';
import { pngPhoto } from '../support/testImages';

const STATS_PATH = '/api/v1/admin/fridge-scans/stats';

describe('SnapMyFridge statistics (Admin)', () => {
  before(() => {
    superAdminToken().then((token) => {
      memberWithPlan(token, 'pro', 'snap-stats').then((account: Member) => {
        tokenOf(account).then((userToken) => {
          postScan(userToken, pngPhoto(320, 240, 201), crypto.randomUUID()).its('status').should('eq', 200);
          postScan(userToken, pngPhoto(320, 240, 202), crypto.randomUUID()).its('status').should('eq', 200);
        });
      });
    });
  });

  it('an Admin sees the summary and the daily table; changing the period asks the API again', () => {
    cy.intercept({ method: 'GET', url: `**${STATS_PATH}*` }).as('stats');

    signInAsAdminThroughForm('en');
    cy.visit('/en/admin/scans');
    cy.dataCy('admin-scans-title').should('contain.text', t('en', 'admin.scans.title'));
    cy.wait('@stats').its('response.statusCode').should('eq', 200);

    cy.dataCy('admin-scans-summary').should('be.visible');
    cy.dataCy('admin-scans-summary-scans').should('be.visible');
    cy.dataCy('admin-scans-table').should('be.visible');
    cy.dataCy('admin-scans-row').should('have.length.greaterThan', 0);

    cy.dataCy('admin-scans-days').select('7');
    cy.wait('@stats').its('request.url').should('include', 'days=7');
    cy.dataCy('admin-scans-table').should('be.visible');

    cy.dataCy('admin-scans-days').select('90');
    cy.wait('@stats').its('request.url').should('include', 'days=90');
  });

  it('a non-admin gets the forbidden page, and the statistics API answers 403', () => {
    tokenOf(E2E_USER).then((token) => {
      cy.request({
        url: STATS_PATH,
        headers: { Authorization: `Bearer ${token}` },
        failOnStatusCode: false,
      })
        .its('status')
        .should('eq', 403);
    });

    signInThroughForm('en', E2E_USER);
    cy.visit('/en/admin/scans');
    cy.dataCy('admin-forbidden').should('be.visible');
    cy.dataCy('admin-scans-table').should('not.exist');
  });
});

export {};
