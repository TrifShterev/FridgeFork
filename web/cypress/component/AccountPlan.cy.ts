// features/account, Plan tab: what the account has now; the four cards a free account sees (Pro and Premium, monthly and
// yearly, prices from /plans); asking for a plan; changing a pending request; cancelling it; the Pro member who sees only
// the Premium cards; and the cases with nothing to ask for (Premium members and staff). Stubbed network. Owner: qa-test.
import { createElement } from 'react';
import { AccountPage } from '../../src/features/account/AccountPage';
import type { CurrentUserDto } from '../../src/api/generated/model/currentUserDto';
import {
  ADMIN_USER,
  money,
  NEW_USER,
  PLANS,
  PLANS_WITHOUT_PREMIUM,
  PRO_USER,
  PREMIUM_USER,
  problemResponse,
  stubPlans,
  stubProviders,
} from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected, USER } from '../support/mountConnected';

const PLAN_REQUEST = '/api/v1/me/plan-request';
const RADIO_SELECTOR = '[data-cy="account-plan-options"] input[type="radio"]';

function mountPlan(user: CurrentUserDto, lang: Lang = 'en', plans = PLANS) {
  stubPlans(plans);
  stubProviders([]);
  return mountConnected(lang, createElement(AccountPage), { user, route: { path: '/:lang/account', entry: `/${lang}/account?tab=plan` } });
}

const FREE_USER: CurrentUserDto = { ...USER, requestedPlan: 'none', planRequestedAt: null };

afterEach(() => {
  endSession();
});

describe('Account Plan tab: asking for Pro or Premium', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: a free account sees its plan, four cards (Pro and Premium, monthly and yearly) with the API's prices, and Pro yearly chosen`, () => {
      mountPlan(FREE_USER, lang);
      cy.wait('@getPlans');

      dc('account-plan-status').should('have.text', t(lang, 'account.plan.currentFree'));
      dc('account-plan-requested').should('not.exist');
      dc('account-plan-request-cancel').should('not.exist');
      cy.get(RADIO_SELECTOR).should('have.length', 4);
      dc('account-plan-pro-yearly').should('be.checked');
      dc('account-plan-pro-monthly-price').should('have.text', t(lang, 'plans.proMonthly.price', { price: money(lang, PLANS.proMonthly.price) }));
      // The yearly card shows only the per-month price, never the yearly total.
      dc('account-plan-pro-yearly-price').should('have.text', t(lang, 'plans.proYearly.price', { price: money(lang, PLANS.proYearly.monthlyEquivalent) }));
      dc('account-plan-pro-yearly-description').should('have.text', t(lang, 'plans.save', { percent: PLANS.proYearly.discountPercent }));
      dc('account-plan-pro-yearly-badge').should('have.text', t(lang, 'plans.bestValue'));
      dc('account-plan-premium-monthly-price').should('have.text', t(lang, 'plans.premiumMonthly.price', { price: money(lang, PLANS.premiumMonthly.price) }));
      dc('account-plan-premium-yearly-price').should('have.text', t(lang, 'plans.premiumYearly.price', { price: money(lang, PLANS.premiumYearly.monthlyEquivalent) }));
      dc('account-plan-premium-yearly-description').should('have.text', t(lang, 'plans.save', { percent: PLANS.premiumYearly.discountPercent }));
      dc('account-plan-request').should('have.text', t(lang, 'account.plan.request')).and('be.enabled');
    });

    it(`/${lang}: the plan tab has no yearly total, no "per year" price and no VAT note`, () => {
      mountPlan(FREE_USER, lang);
      cy.wait('@getPlans');
      dc('account-plan-pro-yearly-price').should('be.visible');

      dc('account-plan-choose').invoke('text').should('not.match', /(53[.,]89|1\s?069[.,]20)/);
      dc('account-plan-choose').invoke('text').should('not.match', /\/\s?(year|vuosi|година)/i);
      cy.get('[data-cy="account-plan"]').invoke('text').should('not.match', /(53[.,]89|1\s?069[.,]20)/);
      dc('signup-plan-vat-note').should('not.exist');
      cy.contains(t(lang, 'plans.vatNote')).should('not.exist');
    });
  });

  it('Request Pro sends the chosen period and then shows the pending request with a Cancel button', () => {
    cy.intercept({ method: 'PUT', pathname: PLAN_REQUEST }, { body: { ...FREE_USER, requestedPlan: 'proMonthly', planRequestedAt: '2026-11-06T09:00:00Z' } }).as('request');
    mountPlan(FREE_USER);

    dc('account-plan-pro-monthly-card').click();
    dc('account-plan-request').click();

    cy.wait('@request').its('request.body').should('deep.equal', { plan: 'proMonthly' });
    dc('account-plan-toast').should('contain.text', t('en', 'account.plan.savedToast'));
    dc('account-plan-requested').should('contain.text', t('en', 'plans.proMonthly.title'));
    dc('account-plan-request-cancel').should('be.visible');
    dc('account-plan-status').should('have.text', t('en', 'account.plan.currentFree'));
  });

  it('Request Premium monthly sends premiumMonthly and shows it as the pending request', () => {
    cy.intercept({ method: 'PUT', pathname: PLAN_REQUEST }, { body: { ...FREE_USER, requestedPlan: 'premiumMonthly', planRequestedAt: '2026-11-06T09:00:00Z' } }).as('request');
    mountPlan(FREE_USER);

    dc('account-plan-premium-monthly-card').click();
    dc('account-plan-request').click();

    cy.wait('@request').its('request.body').should('deep.equal', { plan: 'premiumMonthly' });
    dc('account-plan-requested').should('contain.text', t('en', 'plans.premiumMonthly.title'));
  });

  it('Request Premium yearly sends premiumYearly and shows it as the pending request', () => {
    cy.intercept({ method: 'PUT', pathname: PLAN_REQUEST }, { body: { ...FREE_USER, requestedPlan: 'premiumYearly', planRequestedAt: '2026-11-06T09:00:00Z' } }).as('request');
    mountPlan(FREE_USER);

    dc('account-plan-premium-yearly-card').click();
    dc('account-plan-request').click();

    cy.wait('@request').its('request.body').should('deep.equal', { plan: 'premiumYearly' });
    dc('account-plan-requested').should('contain.text', t('en', 'plans.premiumYearly.title'));
  });

  it('a pending request: Request is off for the same period and on for the other; changing it sends the new one', () => {
    cy.intercept({ method: 'PUT', pathname: PLAN_REQUEST }, { body: { ...NEW_USER, requestedPlan: 'proMonthly' } }).as('request');
    mountPlan(NEW_USER); // pending: proYearly

    dc('account-plan-requested').should('contain.text', t('en', 'plans.proYearly.title'));
    dc('account-plan-pro-yearly').should('be.checked');
    dc('account-plan-request').should('be.disabled');
    dc('account-plan-pro-monthly-card').click();
    dc('account-plan-request').should('be.enabled').click();

    cy.wait('@request').its('request.body').should('deep.equal', { plan: 'proMonthly' });
    dc('account-plan-requested').should('contain.text', t('en', 'plans.proMonthly.title'));
  });

  it('Cancel sends "free", removes the pending request and says it was cancelled', () => {
    cy.intercept({ method: 'PUT', pathname: PLAN_REQUEST }, { body: { ...NEW_USER, requestedPlan: 'none', planRequestedAt: null } }).as('request');
    mountPlan(NEW_USER);

    dc('account-plan-request-cancel').click();

    cy.wait('@request').its('request.body').should('deep.equal', { plan: 'free' });
    dc('account-plan-toast').should('contain.text', t('en', 'account.plan.cancelled'));
    dc('account-plan-requested').should('not.exist');
    dc('account-plan-request-cancel').should('not.exist');
    dc('account-plan-request').should('be.enabled');
  });

  it('the server refusing a request (not applicable) shows its message and keeps the page as it was', () => {
    cy.intercept({ method: 'PUT', pathname: PLAN_REQUEST }, problemResponse(403, 'forbidden', { code: 'plan-not-applicable' })).as('request');
    mountPlan(FREE_USER);

    dc('account-plan-request').click();

    cy.wait('@request');
    dc('account-plan-error').should('have.text', t('en', 'account.plan.notApplicable'));
    dc('account-plan-requested').should('not.exist');
  });

  it('any other failure shows the general message; a network failure says so', () => {
    cy.intercept({ method: 'PUT', pathname: PLAN_REQUEST }, problemResponse(500, 'server-error')).as('request');
    mountPlan(FREE_USER);
    dc('account-plan-request').click();
    cy.wait('@request');
    dc('account-plan-error').should('have.text', t('en', 'account.plan.error'));
  });

  it('a network failure says so', () => {
    cy.intercept({ method: 'PUT', pathname: PLAN_REQUEST }, { forceNetworkError: true }).as('request');
    mountPlan(FREE_USER);
    dc('account-plan-request').click();
    dc('account-plan-error').should('have.text', t('en', 'errors.network'));
  });

  it('a /plans answer without the Premium tier still shows the Pro prices, and the Premium cards without prices', () => {
    mountPlan(FREE_USER, 'en', PLANS_WITHOUT_PREMIUM);
    cy.wait('@getPlans');

    dc('account-plan-pro-monthly-price').should('have.text', t('en', 'plans.proMonthly.price', { price: money('en', PLANS.proMonthly.price) }));
    dc('account-plan-premium-monthly').should('exist');
    dc('account-plan-premium-monthly-price').should('not.exist');
    dc('account-plan-premium-yearly-price').should('not.exist');
  });
});

describe('Account Plan tab: a Pro member asks for Premium', () => {
  it('a Pro member sees Pro and the date it runs until, and only the two Premium cards', () => {
    mountPlan(PRO_USER);
    cy.wait('@getPlans');

    dc('account-plan-status').should('have.text', t('en', 'account.plan.currentPro'));
    dc('account-plan-until').should('be.visible').and('contain.text', '2027');
    dc('account-plan-choose').should('exist');
    cy.get(RADIO_SELECTOR).should('have.length', 2);
    dc('account-plan-pro-monthly').should('not.exist');
    dc('account-plan-pro-yearly').should('not.exist');
    dc('account-plan-premium-monthly').should('exist');
    dc('account-plan-premium-yearly').should('exist');
    dc('account-plan-premium-yearly').should('be.checked');
    dc('account-plan-request').should('be.enabled');
  });

  it('a Pro member requests Premium yearly: sends premiumYearly', () => {
    cy.intercept({ method: 'PUT', pathname: PLAN_REQUEST }, { body: { ...PRO_USER, requestedPlan: 'premiumYearly', planRequestedAt: '2026-11-06T09:00:00Z' } }).as('request');
    mountPlan(PRO_USER);

    dc('account-plan-request').click();

    cy.wait('@request').its('request.body').should('deep.equal', { plan: 'premiumYearly' });
    dc('account-plan-requested').should('contain.text', t('en', 'plans.premiumYearly.title'));
  });
});

describe('Account Plan tab: nothing to ask for', () => {
  it('a Premium member sees Premium and the date it runs until, and no cards', () => {
    mountPlan(PREMIUM_USER);
    cy.wait('@getPlans');

    dc('account-plan-status').should('have.text', t('en', 'account.plan.currentPremium'));
    dc('account-plan-until').should('be.visible').and('contain.text', '2027');
    dc('account-plan-choose').should('not.exist');
    dc('account-plan-request').should('not.exist');
  });

  it('staff already have every Pro feature: no cards, no Request button', () => {
    mountPlan(ADMIN_USER);

    dc('account-plan-status').should('have.text', t('en', 'account.plan.staff'));
    dc('account-plan-choose').should('not.exist');
    dc('account-plan-until').should('not.exist');
  });
});
