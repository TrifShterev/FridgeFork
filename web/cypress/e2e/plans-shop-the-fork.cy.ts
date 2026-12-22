// "Shop the Fork" on the paid plan cards, against the real API (plans + pricing update): the line shows on Pro, Premium and
// Business (never on Free) while GET /plans says shopTheForkEnabled, and it goes away without a reload when an Admin turns the
// switch off. appsettings.Testing.json has ShoppingBasket:Enabled true. The global switch is put back after the test, whatever
// happens.
import { signInAsAdminThroughForm, signInThroughForm } from '../support/auth';
import { E2E_USER } from '../support/e2eData';
import { t } from '../support/i18n';
import { superAdminToken } from '../support/snapE2e';

const FEATURE = '/api/v1/admin/features/smart-basket';

function setGlobalSwitch(enabled: boolean) {
  superAdminToken().then((token) => {
    cy.request({ method: 'PUT', url: FEATURE, headers: { Authorization: `Bearer ${token}` }, body: { enabled } })
      .its('status')
      .should('eq', 200);
  });
}

/** SPA navigation without a page load (the route is matched by the router's popstate listener). */
function goInApp(path: string) {
  cy.window().then((win) => {
    win.history.pushState({}, '', path);
    win.dispatchEvent(new win.PopStateEvent('popstate'));
  });
}

describe('Plans: the Shop the Fork line', () => {
  after(() => {
    setGlobalSwitch(true);
  });

  it('a guest sees it on the Pro, Premium and Business cards, and not on Free', () => {
    cy.visit('/en/pro');
    cy.dataCy('pro-prices').should('be.visible');
    (['pro', 'premium', 'business'] as const).forEach((plan) => {
      cy.dataCy(`pro-${plan}-shop`).should('be.visible').and('have.text', t('en', 'plans.shopLine'));
      cy.dataCy(`pro-${plan}-row-shop`).should('not.exist');
    });
    cy.dataCy('pro-free-shop').should('not.exist');
    cy.dataCy('pro-compare-row-shop').should('exist');
  });

  it('the account plan tab of a Free account shows it on the four paid choices', () => {
    signInThroughForm('en', E2E_USER);
    cy.visit('/en/account?tab=plan');
    (['pro-monthly', 'pro-yearly', 'premium-monthly', 'premium-yearly'] as const).forEach((card) => {
      cy.dataCy(`account-plan-${card}-shop`).should('be.visible').and('have.text', t('en', 'plans.shopLine'));
    });
  });

  it('turning the switch off in Admin hides the line on the plans page without a reload, and turning it on brings it back', () => {
    setGlobalSwitch(true);
    signInAsAdminThroughForm('en');
    cy.visit('/en/pro');
    cy.dataCy('pro-pro-shop').should('be.visible');

    goInApp('/en/admin/features');
    cy.dataCy('admin-features-smart-basket').find('[data-cy="admin-features-global-toggle"]').should('have.attr', 'aria-checked', 'true').click();
    cy.dataCy('admin-features-saved-toast').should('be.visible');
    cy.dataCy('admin-features-smart-basket').find('[data-cy="admin-features-global-toggle"]').should('have.attr', 'aria-checked', 'false');

    goInApp('/en/pro');
    cy.dataCy('pro-prices').should('be.visible');
    cy.dataCy('pro-pro-shop').should('not.exist');
    cy.dataCy('pro-premium-shop').should('not.exist');
    cy.dataCy('pro-compare-row-shop').should('not.exist');

    goInApp('/en/admin/features');
    cy.dataCy('admin-features-smart-basket').find('[data-cy="admin-features-global-toggle"]').should('have.attr', 'aria-checked', 'false').click();
    cy.dataCy('admin-features-smart-basket').find('[data-cy="admin-features-global-toggle"]').should('have.attr', 'aria-checked', 'true');

    goInApp('/en/pro');
    cy.dataCy('pro-pro-shop').should('be.visible');
  });
});
