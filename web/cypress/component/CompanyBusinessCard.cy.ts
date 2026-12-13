// features/company, the Business plan card of the company admin: none / active / trialing / canceling states from GET
// /company/business, the amounts incl. VAT, no cancel or change button, and the ?business= notices (with dismiss) that the
// Business checkout link sends the company admin back with. Stubbed network. Owner: qa-test.
import { createElement } from 'react';
import { CompanyBusinessCard } from '../../src/features/company/CompanyBusinessCard';
import { problemResponse } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t } from '../support/i18n';
import { endSession, mountConnected, USER } from '../support/mountConnected';

const BUSINESS = '/api/v1/company/business';

const ACTIVE = {
  organizationId: '11111111-1111-1111-1111-111111111111',
  plan: 'business',
  kitchens: 3,
  businessExpiresAt: '2027-01-20T00:00:00Z',
  active: true,
  subscriptionId: '22222222-2222-2222-2222-222222222222',
  status: 'active',
  period: 'monthly',
  trialEndsAt: null,
  currentPeriodEnd: '2027-01-13T00:00:00Z',
  nextAmount: 299.97,
  currency: 'EUR',
  cancelAtPeriodEnd: false,
};

function mountCard(body: unknown, entry = '/en/company') {
  cy.intercept({ method: 'GET', pathname: BUSINESS }, { body }).as('business');
  mountConnected('en', createElement(CompanyBusinessCard), { user: USER, route: { path: '/:lang/company', entry } });
}

afterEach(() => {
  endSession();
});

describe('Company Business card', () => {
  it('an active Business plan shows the kitchens, the status, the amounts incl. VAT and the managed note, with no action button', () => {
    mountCard(ACTIVE);
    cy.wait('@business');

    dc('company-business-active').should('contain.text', t('en', 'company.business.active'));
    dc('company-business-kitchens').should('have.text', '3');
    dc('company-business-next-amount').should('contain.text', '299.97').and('contain.text', t('en', 'company.business.inclVat'));
    dc('company-business-period-end').should('exist');
    dc('company-business-trial-ends').should('not.exist');
    dc('company-business-managed').should('have.text', t('en', 'company.business.managed'));
    dc('company-business').find('button').should('have.length', 0);
  });

  it('a trialing subscription shows the trial end', () => {
    mountCard({ ...ACTIVE, status: 'trialing', trialEndsAt: '2026-12-20T00:00:00Z' });
    cy.wait('@business');

    dc('company-business-trial-ends').should('contain.text', '2026');
    dc('company-business-status').should('have.text', t('en', 'billing.subscription.statuses.trialing'));
  });

  it('a subscription that ends at the period end says so', () => {
    mountCard({ ...ACTIVE, cancelAtPeriodEnd: true });
    cy.wait('@business');

    dc('company-business-canceling').should('have.text', t('en', 'company.business.canceling'));
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: an organization without Business shows the "none" text and a link to the partners form`, () => {
      cy.intercept({ method: 'GET', pathname: BUSINESS }, { body: { ...ACTIVE, plan: 'none', kitchens: null, active: false, subscriptionId: null, status: null } }).as('business');
      mountConnected(lang, createElement(CompanyBusinessCard), { user: USER, route: { path: '/:lang/company', entry: `/${lang}/company` } });
      cy.wait('@business');

      dc('company-business-none').should('have.text', t(lang, 'company.business.none'));
      dc('company-business-talk').should('have.attr', 'href').and('match', /\/contact#partners$/);
    });
  });

  it('a failed read shows the error', () => {
    cy.intercept({ method: 'GET', pathname: BUSINESS }, problemResponse(500, 'server-error')).as('business');
    mountConnected('en', createElement(CompanyBusinessCard), { user: USER, route: { path: '/:lang/company', entry: '/en/company' } });
    cy.wait('@business');

    dc('company-business-error').should('have.text', t('en', 'company.business.error'));
  });
});

describe('Company Business card: the ?business= notices', () => {
  (['started', 'invalid', 'unavailable', 'already-subscribed', 'canceled'] as const).forEach((code) => {
    it(`?business=${code} shows its notice, and Dismiss removes it`, () => {
      mountCard(ACTIVE, `/en/company?business=${code}`);
      cy.wait('@business');

      dc('company-business-notice').should('contain.text', t('en', `company.business.notice.${code}`));
      dc('company-business-notice-dismiss').click();
      dc('company-business-notice').should('not.exist');
    });
  });

  it('an unknown ?business= value shows no notice', () => {
    mountCard(ACTIVE, '/en/company?business=whatever');
    cy.wait('@business');

    dc('company-business-notice').should('not.exist');
  });
});
