// features/account, Plan tab: what the account has now; the four cards a free account sees (Pro and Premium, monthly and
// yearly, prices from /plans); asking for a plan; changing a pending request; cancelling it; the Pro member who sees only
// the Premium cards; and the cases with nothing to ask for (Premium members and staff). Stubbed network. Owner: qa-test.
import { createElement } from 'react';
import { AccountPage } from '../../src/features/account/AccountPage';
import type { CurrentUserDto } from '../../src/api/generated/model/currentUserDto';
import {
  ADMIN_USER,
  COMPANY_ADMIN_USER,
  COMPANY_MEMBER_USER,
  heldReply,
  money,
  NEW_USER,
  PLANS,
  PRO_USER,
  PREMIUM_USER,
  PRO_SUBSCRIPTION,
  problemResponse,
  stubPlans,
  stubProviders,
  stubSubscriptionAnswers,
  type SubscriptionAnswer,
} from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected, USER } from '../support/mountConnected';

const PLAN_REQUEST = '/api/v1/me/plan-request';
const RADIO_SELECTOR = '[data-cy="account-plan-options"] input[type="radio"]';

function mountPlan(user: CurrentUserDto, lang: Lang = 'en', plans = PLANS, query = '') {
  stubPlans(plans);
  stubProviders([]);
  return mountConnected(lang, createElement(AccountPage), { user, route: { path: '/:lang/account', entry: `/${lang}/account?tab=plan${query}` } });
}

const FREE_USER: CurrentUserDto = { ...USER, requestedPlan: 'none', planRequestedAt: null };

// No subscription unless a test says otherwise (a later intercept wins): the "Choose a plan" section needs that answer.
beforeEach(() => {
  stubSubscriptionAnswers({ subscription: null });
});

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
      dc('account-plan-pro-yearly-price').should('have.text', t(lang, 'plans.proYearly.price', { price: money(lang, PLANS.proYearly.monthlyEquivalent) }));
      // The yearly card also shows the yearly total in its description.
      dc('account-plan-pro-yearly-description').should('contain.text', t(lang, 'plans.yearlyTotal', { total: money(lang, PLANS.proYearly.price), percent: PLANS.proYearly.savePercent }));
      dc('account-plan-pro-yearly-badge').should('have.text', t(lang, 'plans.bestValue'));
      dc('account-plan-premium-monthly-price').should('have.text', t(lang, 'plans.premiumMonthly.price', { price: money(lang, PLANS.premiumMonthly.price) }));
      dc('account-plan-premium-yearly-description').should('contain.text', t(lang, 'plans.yearlyTotal', { total: money(lang, PLANS.premiumYearly.price), percent: PLANS.premiumYearly.savePercent }));
      dc('account-plan-premium-yearly-description').should('contain.text', t(lang, 'plans.yearlyTotal', { total: money(lang, PLANS.premiumYearly.price), percent: PLANS.premiumYearly.savePercent }));
      dc('account-plan-request').should('have.text', t(lang, 'account.plan.request', { plan: t(lang, 'pro.compare.planName.pro') })).and('be.enabled');
    });

    it(`/${lang}: the four paid cards carry the Shop the Fork line while the switch is on`, () => {
      mountPlan(FREE_USER, lang, { ...PLANS, shopTheForkEnabled: true });
      cy.wait('@getPlans');

      (['pro-monthly', 'pro-yearly', 'premium-monthly', 'premium-yearly'] as const).forEach((card) => {
        dc(`account-plan-${card}-shop`).should('have.text', t(lang, 'plans.shopLine'));
      });
    });

    it(`/${lang}: no card carries the Shop the Fork line while the switch is off`, () => {
      mountPlan(FREE_USER, lang, { ...PLANS, shopTheForkEnabled: false });
      cy.wait('@getPlans');

      dc('account-plan-pro-yearly-price').should('be.visible');
      cy.get('[data-cy$="-shop"]').should('not.exist');
    });

    it(`/${lang}: the plan tab says the prices include VAT, and the yearly total is in the yearly card only`, () => {
      mountPlan(FREE_USER, lang);
      cy.wait('@getPlans');
      dc('account-plan-pro-yearly-price').should('be.visible');
      dc('account-plan-pro-yearly-description').should('contain.text', money(lang, PLANS.proYearly.price));
      dc('account-plan-vat-note').should('have.text', t(lang, 'plans.vatNote', {}));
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

describe('Account Plan tab: a plan managed by the company', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: a company member sees who manages the plan, and no cards, no switch and no cancel`, () => {
      mountPlan({ ...COMPANY_MEMBER_USER, roleLevel: 'pro', proExpiresAt: null }, lang);

      dc('account-plan-managed').should('have.text', t(lang, 'account.plan.managedByCompany', { company: 'E2E Company' }));
      dc('account-plan-choose').should('not.exist');
      dc('account-plan-request').should('not.exist');
      dc('account-plan-switch-pro').should('not.exist');
      dc('account-plan-cancel').should('not.exist');
    });
  });

  it('a free company member has no plan cards either', () => {
    mountPlan({ ...COMPANY_MEMBER_USER, roleLevel: 'user', roles: ['User'] });

    dc('account-plan-status').should('have.text', t('en', 'account.plan.currentFree'));
    dc('account-plan-managed').should('be.visible');
    dc('account-plan-choose').should('not.exist');
  });

  it('a company admin (Premium limits) sees the same note and no cards', () => {
    mountPlan(COMPANY_ADMIN_USER);

    dc('account-plan-managed').should('contain.text', 'E2E Company');
    dc('account-plan-choose').should('not.exist');
    dc('account-plan-cancel').should('not.exist');
  });

  it('an account outside any company has no such note', () => {
    mountPlan(FREE_USER);
    cy.wait('@getPlans');

    dc('account-plan-managed').should('not.exist');
    dc('account-plan-choose').should('exist');
  });

  it('a Pro account outside any company keeps its cancel button', () => {
    mountPlan(PRO_USER);
    cy.wait('@getPlans');

    dc('account-plan-managed').should('not.exist');
    dc('account-plan-cancel').should('exist');
  });
});

describe('Account Plan tab: checkout wording, the trial notes and the "active until" line', () => {
  const stubSubscription = (subscription: Record<string, unknown> | null) =>
    cy.intercept({ method: 'GET', pathname: '/api/v1/me/subscription' }, { body: { subscription, payments: [], refunds: [], checkoutEnabled: true } }).as('mySubscription');

  it('checkout on: the section says "Choose a plan" with the pay-securely lead (trial sentence while unused) and links to checkout', () => {
    stubSubscription(null);
    mountPlan(FREE_USER, 'en', { ...PLANS, checkoutEnabled: true });
    cy.wait('@getPlans');

    dc('account-plan-choose').should('contain.text', t('en', 'account.plan.chooseCheckout')).and('contain.text', t('en', 'account.plan.chooseCheckoutLeadTrial'));
    dc('account-plan-choose').should('not.contain.text', t('en', 'account.plan.chooseLead'));
    dc('account-plan-subscribe').should('have.attr', 'href').and('include', '/en/checkout');
    dc('account-plan-request').should('not.exist');
  });

  it('checkout on and the trial already used: the lead drops the trial sentence and the cards show no trial note', () => {
    stubSubscription(null);
    mountPlan({ ...FREE_USER, trialUsedAt: '2026-12-01T10:00:00Z' }, 'en', { ...PLANS, checkoutEnabled: true });
    cy.wait('@getPlans');

    dc('account-plan-choose').should('contain.text', t('en', 'account.plan.chooseCheckoutLead')).and('not.contain.text', t('en', 'account.plan.chooseCheckoutLeadTrial'));
    dc('account-plan-pro-yearly-price').should('be.visible');
    dc('account-plan-trial').should('not.exist');
  });

  it('checkout off: "Request a plan", the manual lead and the request button', () => {
    stubSubscription(null);
    mountPlan(FREE_USER, 'en', { ...PLANS, checkoutEnabled: false });
    cy.wait('@getPlans');

    dc('account-plan-choose').should('contain.text', t('en', 'account.plan.choose')).and('contain.text', t('en', 'account.plan.chooseLead'));
    dc('account-plan-request').should('be.visible');
    dc('account-plan-subscribe').should('not.exist');
  });

  it('trialUsedAt null and no subscription: the trial notes are shown on the cards', () => {
    stubSubscription(null);
    mountPlan(FREE_USER, 'en', { ...PLANS, checkoutEnabled: true });
    cy.wait('@getPlans');
    cy.wait('@mySubscription');

    dc('account-plan-trial').should('have.length.greaterThan', 0).first().should('have.text', t('en', 'plans.trialNote', { count: 7 }));
  });

  it('trialUsedAt set: the trial notes are hidden', () => {
    stubSubscription(null);
    mountPlan({ ...FREE_USER, trialUsedAt: '2026-12-01T10:00:00Z' }, 'en', { ...PLANS, checkoutEnabled: true });
    cy.wait('@getPlans');
    cy.wait('@mySubscription');

    dc('account-plan-pro-yearly-price').should('be.visible');
    dc('account-plan-trial').should('not.exist');
  });

  it('a Premium member reads "Your plan is active until ..."', () => {
    stubSubscription(null);
    mountPlan(PREMIUM_USER);

    dc('account-plan-until').should('be.visible').and('contain.text', '2027');
    dc('account-plan-until').invoke('text').should('match', /^Your plan is active until .*2027\.$/);
    dc('account-plan-until').should('not.contain.text', 'Pro is active');
  });
});

// Whether to offer plans depends on GET /me/subscription: a subscriber must never be offered one, not even while it loads.
describe('Account Plan tab: "Choose a plan" waits for the subscription', () => {
  /** True once the section has been in the page at any moment, however briefly. Call before mounting. */
  function watchSection() {
    const seen = { shown: false };
    cy.document().then((doc) => {
      new MutationObserver(() => {
        if (doc.querySelector('[data-cy="account-plan-choose"]')) seen.shown = true;
      }).observe(doc.body, { subtree: true, childList: true });
    });
    return seen;
  }

  function mountWith(user: CurrentUserDto, ...answers: SubscriptionAnswer[]) {
    const gets = stubSubscriptionAnswers(...answers);
    mountPlan(user);
    return gets;
  }

  const sent = (gets: { count: number }, count: number) =>
    cy.wrap(gets, { log: false }).should((value) => expect(value.count, 'GET /me/subscription count').to.equal(count));

  /** The rest of the tab is on screen, plans loaded, while the subscription is still on its way. */
  function assertLoading(gets: { count: number }) {
    sent(gets, 1);
    cy.wait('@getPlans');
    dc('account-plan-status').should('be.visible');
    // Read at once, not retried: the section renders with the status line, and a retry would outlast the held request.
    cy.document().then((doc) => {
      expect(doc.querySelector('[data-cy="account-plan-choose"]'), '"Choose a plan" while the subscription loads').to.equal(null);
      expect(doc.querySelector('[data-cy="account-plan-load-error"]'), 'load error while loading').to.equal(null);
    });
  }

  it('a Pro subscriber never sees the section, not while the answer is on its way and not after', () => {
    const first = heldReply();
    const seen = watchSection();
    const gets = mountWith(PRO_USER, { subscription: PRO_SUBSCRIPTION, after: first.after });

    assertLoading(gets);
    first.release();
    dc('billing-subscription').should('exist');

    dc('account-plan-choose').should('not.exist');
    cy.wrap(seen).should((value) => expect(value.shown, 'the section was shown at some moment').to.equal(false));
  });

  (
    [
      ['a Pro account', PRO_USER, 2],
      ['a Free account', FREE_USER, 4],
    ] as const
  ).forEach(([name, user, cards]) => {
    it(`${name} without a subscription gets the section after the answer, not before`, () => {
      const first = heldReply();
      const gets = mountWith(user, { subscription: null, after: first.after });

      assertLoading(gets);
      first.release();

      dc('account-plan-choose').should('be.visible');
      cy.get(RADIO_SELECTOR).should('have.length', cards);
      dc('account-plan-load-error').should('not.exist');
      sent(gets, 1);
    });
  });

  (
    [
      ['a 4xx', 'refused', 'errors.generic'],
      ['a network failure', 'offline', 'errors.network'],
    ] as const
  ).forEach(([name, answer, key]) => {
    it(`${name}: no section, an error line and a retry button`, () => {
      mountWith(PRO_USER, answer);

      dc('account-plan-load-error').should('have.attr', 'role', 'alert');
      dc('account-plan-load-error').should('contain.text', t('en', key));
      dc('account-plan-load-retry').should('be.visible').and('have.text', t('en', 'errors.retry'));
      dc('account-plan-choose').should('not.exist');
    });
  });

  it('a retry that fails again is busy meanwhile with the error line kept, and can be tried once more', () => {
    const second = heldReply();
    const gets = mountWith(PRO_USER, 'refused', { refusedAfter: second.after });
    dc('account-plan-load-error').should('contain.text', t('en', 'errors.generic'));

    dc('account-plan-load-retry').click();

    dc('account-plan-load-retry').should('have.attr', 'aria-busy', 'true');
    dc('account-plan-load-error').should('contain.text', t('en', 'errors.generic'));
    sent(gets, 2);
    second.release();

    dc('account-plan-load-retry').should('not.have.attr', 'aria-busy');
    dc('account-plan-load-error').should('contain.text', t('en', 'errors.generic'));
    dc('account-plan-choose').should('not.exist');
    sent(gets, 2);
  });

  it('retry that finds a subscriber replaces the error with the subscription, without the section', () => {
    const seen = watchSection();
    const gets = mountWith(PRO_USER, 'refused', { subscription: PRO_SUBSCRIPTION });

    dc('account-plan-load-retry').click();

    dc('billing-subscription').should('exist');
    dc('account-plan-load-error').should('not.exist');
    dc('account-plan-load-retry').should('not.exist');
    dc('account-plan-choose').should('not.exist');
    cy.wrap(seen).should((value) => expect(value.shown, 'the section was shown at some moment').to.equal(false));
    sent(gets, 2);
  });

  it('retry that finds no subscription replaces the error with the section', () => {
    const gets = mountWith(FREE_USER, 'refused', { subscription: null });

    dc('account-plan-load-retry').click();

    dc('account-plan-choose').should('be.visible');
    dc('account-plan-load-error').should('not.exist');
    dc('account-plan-load-retry').should('not.exist');
    sent(gets, 2);
  });
});

// `?renew=` comes from a renewal link: its notice shows at once, but "no subscription" may be said only when that is known.
describe('Account Plan tab: the renewal notice does not claim there is no subscription before it is known', () => {
  const RENEW = '&renew=invalid';

  function assertNoticeOnly() {
    dc('billing-subscription-renew-notice').should('be.visible').and('have.text', t('en', 'billing.subscription.renewNotice.invalid'));
    // Read at once: the panel renders the notice and this line together, and a retry would outlast a held request.
    cy.document().then((doc) => {
      expect(doc.querySelector('[data-cy="billing-subscription-none"]'), '"no subscription" while it is not known').to.equal(null);
    });
  }

  it('while loading: the notice only; after the answer "no subscription" too', () => {
    const first = heldReply();
    stubSubscriptionAnswers({ subscription: null, after: first.after });
    mountPlan(FREE_USER, 'en', PLANS, RENEW);

    assertNoticeOnly();
    first.release();

    dc('billing-subscription-none').should('be.visible');
    dc('billing-subscription-renew-notice').should('be.visible');
  });

  it('after a failed load: the notice and the load error, not "no subscription"', () => {
    stubSubscriptionAnswers('refused');
    mountPlan(FREE_USER, 'en', PLANS, RENEW);

    dc('account-plan-load-error').should('be.visible');
    assertNoticeOnly();
  });
});
