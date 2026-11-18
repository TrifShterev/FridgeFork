// SnapMyFridge closed beta in the browser. Needs an API started with `SnapFridge__MinLevel=Admin` (the beta setting), so
// it runs on its own, not in the default E2E run where a Pro account scans:
//   $env:SnapFridge__MinLevel = 'Admin'
//   powershell -File web/cypress/scripts/e2e-local.ps1 -Configuration QA -ApiPort 5190 -Spec cypress/e2e/snap-beta.cy.ts
//   Remove-Item Env:SnapFridge__MinLevel
// A Pro account (in the plan, held back by the beta) sees the beta note on the fridge page and on the history page: no
// photo flow, no Get Pro or Go Premium button, no list request. An Admin (the beta's opened level) sees the real flow.
// Accounts are registered and granted their role through the API; the real app and API use the fake vision client, so the
// run makes zero AI calls. Owner: qa-test.
import { signInAsAdminThroughForm, signInThroughForm } from '../support/auth';
import { t } from '../support/i18n';
import { memberWithPlan, superAdminToken, type Member } from '../support/snapE2e';

let pro: Member;

describe('SnapMyFridge closed beta (SnapFridge:MinLevel = Admin)', () => {
  before(function (this: Mocha.Context) {
    // The beta runs on an API started with SnapFridge__MinLevel=Admin, which answers snapFridgeAvailable=false. On the
    // default E2E API the feature is open, so this spec does not apply there and is skipped instead of failing.
    cy.request('/api/v1/plans').then(({ body }) => {
      if (body.snapFridgeAvailable !== false) this.skip();
    });
    superAdminToken().then((token) => {
      memberWithPlan(token, 'pro', 'snap-beta-pro').then((account) => {
        pro = account;
      });
    });
  });

  it('a Pro account sees the beta note on the fridge page, with no photo flow and no purchase button', () => {
    signInThroughForm('en', pro);
    cy.visit('/en/fridge');

    cy.dataCy('snap-beta').should('be.visible');
    cy.dataCy('snap-beta-title').should('contain.text', t('en', 'snap.beta.title'));
    cy.dataCy('snap-beta').find('a, button').should('not.exist');
    cy.dataCy('snap-locked').should('not.exist');
    cy.dataCy('snap-card').should('not.exist');
    cy.dataCy('snap-file-input').should('not.exist');
    cy.dataCy('snap-gallery-input').should('not.exist');
  });

  it('a Pro account sees the beta note on the history page, and the history API is not asked', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/me/fridge/scans' }).as('history');
    signInThroughForm('en', pro);
    cy.visit('/en/fridge/scans');

    cy.dataCy('snap-beta').should('be.visible');
    cy.dataCy('snap-history-locked').should('not.exist');
    cy.dataCy('snap-history-list').should('not.exist');
    cy.get('@history.all').should('have.length', 0);
  });

  it('a Pro account sees the scanner line on /pro as coming soon, not as open', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/plans' }).as('plans');
    signInThroughForm('en', pro);
    cy.visit('/en/pro');
    cy.wait('@plans').its('response.body.snapFridgeAvailable').should('eq', false);

    cy.dataCy('pro-premium-soon').should('be.visible');
    cy.dataCy('pro-benefit-snap').should('contain.text', t('en', 'pro.benefit.snap'));
  });

  it('an Admin sees the real flow on the fridge page: the privacy notice, then the drop zone', () => {
    signInAsAdminThroughForm('en');
    cy.visit('/en/fridge');

    cy.dataCy('snap-card').should('be.visible');
    cy.dataCy('snap-beta').should('not.exist');
    cy.dataCy('snap-privacy-accept').click();
    cy.dataCy('snap-drop-zone').should('be.visible');
  });
});
