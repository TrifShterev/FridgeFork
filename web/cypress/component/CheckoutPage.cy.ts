// features/billing, the checkout page: the quote (net, VAT, total) from the server, the separate "start now" box (state and
// text from the quote, never hard-coded), the deferred date when unticked, the compensation sentence only when the server
// says it may apply, the prepaid group for yearly plans only, Pay sending startNow + wordingVersion, and error codes.
// Stubbed network. Owner: qa-test.
import { createElement } from 'react';
import { CheckoutPage } from '../../src/features/billing/CheckoutPage';
import { safeCheckoutRedirect } from '../../src/ui/format';
import { PLANS, problemResponse, stubPlans } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { endSession, mountConnected, USER } from '../support/mountConnected';

const QUOTE_PATH = '/api/v1/me/billing/checkout-quote';
const CHECKOUT_PATH = '/api/v1/me/billing/checkout';
const START_NOW_TEXT = 'I want my subscription to start now, before the 14-day withdrawal period ends.';

function quoteBody(over: Record<string, unknown> = {}) {
  return {
    plan: 'proYearly',
    methodGroup: 'autoRenew',
    methods: ['card', 'klarna', 'sepaDebit'],
    country: 'FI',
    currency: 'EUR',
    amountNet: 53.89,
    vat: 13.74,
    vatRatePercent: 25.5,
    amountGross: 67.63,
    period: 'year',
    renewsAutomatically: true,
    startNowDefaultTicked: true,
    compensationMayApply: false,
    wordingVersion: '2026-12-01',
    startNowText: START_NOW_TEXT,
    withdrawalDeadline: '2026-12-14T21:59:59.999Z',
    deferredStartAt: '2026-12-14T22:00:00Z',
    ...over,
  };
}

function mountCheckout(quote: Record<string, unknown> = {}, plans = { ...PLANS, checkoutEnabled: true }, entry = '/en/checkout?plan=proYearly') {
  stubPlans(plans);
  cy.intercept({ method: 'POST', pathname: QUOTE_PATH }, (req) => {
    const body = req.body as { plan: string; methodGroup: string };
    req.reply({ body: quoteBody({ plan: body.plan, methodGroup: body.methodGroup, renewsAutomatically: body.methodGroup === 'autoRenew', ...quote }) });
  }).as('quote');
  return mountConnected('en', createElement(CheckoutPage), { user: USER, route: { path: '/:lang/checkout', entry } });
}

afterEach(() => {
  endSession();
});

describe('Checkout page: the quote and the start-now box', () => {
  it('shows net, VAT and the total from the quote, and the box is ticked as the server says, with the server text', () => {
    mountCheckout();
    cy.wait('@quote');

    dc('billing-checkout-net').should('contain.text', '53.89');
    dc('billing-checkout-vat').should('contain.text', '13.74');
    dc('billing-checkout-total').should('contain.text', '67.63');
    dc('billing-checkout-start-now').should('be.checked');
    dc('billing-checkout-consent').should('contain.text', START_NOW_TEXT);
    dc('billing-checkout-starts-now').should('exist');
    dc('billing-checkout-deferred').should('not.exist');
  });

  it('an unticked default stays unticked and shows the deferred start date', () => {
    mountCheckout({ startNowDefaultTicked: false });
    cy.wait('@quote');

    dc('billing-checkout-start-now').should('not.be.checked');
    dc('billing-checkout-deferred').should('be.visible').and('contain.text', '2026');
  });

  it('unticking the box shows the deferred date; ticking it again hides it', () => {
    mountCheckout();
    cy.wait('@quote');

    dc('billing-checkout-start-now').uncheck({ force: true });
    dc('billing-checkout-deferred').should('exist');
    dc('billing-checkout-start-now').check({ force: true });
    dc('billing-checkout-deferred').should('not.exist');
  });

  it('the compensation sentence shows only when the server says it may apply (and the box is ticked)', () => {
    mountCheckout({ compensationMayApply: true, startNowDefaultTicked: false });
    cy.wait('@quote');

    dc('billing-checkout-compensation').should('not.exist');
    dc('billing-checkout-start-now').check({ force: true });
    dc('billing-checkout-compensation').should('have.text', t('en', 'billing.checkout.compensation'));
  });

  it('without compensation the sentence never shows', () => {
    mountCheckout({ compensationMayApply: false });
    cy.wait('@quote');

    dc('billing-checkout-compensation').should('not.exist');
  });
});

describe('Checkout page: plan and method group', () => {
  it('the prepaid group is offered for a yearly plan only', () => {
    mountCheckout();
    cy.wait('@quote');
    dc('billing-checkout-group-prepaid').should('exist');

    dc('billing-plan-pro-monthly').check({ force: true });
    cy.wait('@quote');
    dc('billing-checkout-group-prepaid').should('not.exist');
  });

  it('choosing prepaid asks for a prepaid quote and shows the no-renewal note', () => {
    mountCheckout();
    cy.wait('@quote');

    dc('billing-checkout-group-prepaid').check({ force: true });
    cy.wait('@quote').its('request.body.methodGroup').should('eq', 'prepaid');
    dc('billing-checkout-prepaid-note').should('be.visible');
    dc('billing-checkout-terms').should('contain.text', t('en', 'billing.checkout.noRenewal', { period: t('en', 'billing.period.yearly') }));
  });
});

describe('Checkout page: Pay', () => {
  it('sends the box state and the quoted wording version', () => {
    mountCheckout();
    cy.intercept({ method: 'POST', pathname: CHECKOUT_PATH }, { body: { checkoutId: 'cs_1', redirectUrl: 'http://not-https.test/pay', expiresAt: '2026-12-01T00:00:00Z' } }).as('checkout');
    cy.wait('@quote');

    dc('billing-checkout-start-now').uncheck({ force: true });
    dc('billing-checkout-pay').click();

    cy.wait('@checkout').its('request.body').should('deep.include', { plan: 'proYearly', methodGroup: 'autoRenew', startNow: false, wordingVersion: '2026-12-01' });
    dc('billing-checkout-error').should('have.text', t('en', 'billing.errors.payment-provider-error'));
  });

  it('an outdated wording reloads the quote and shows the error', () => {
    mountCheckout();
    cy.intercept({ method: 'POST', pathname: CHECKOUT_PATH }, problemResponse(400, 'validation', { code: 'consent-wording-outdated' })).as('checkout');
    cy.wait('@quote');

    dc('billing-checkout-pay').click();

    cy.wait('@checkout');
    cy.wait('@quote');
    dc('billing-checkout-error').should('be.visible');
  });

  it('subscription-exists shows its message', () => {
    mountCheckout();
    cy.intercept({ method: 'POST', pathname: CHECKOUT_PATH }, problemResponse(409, 'conflict', { code: 'subscription-exists' })).as('checkout');
    cy.wait('@quote');

    dc('billing-checkout-pay').click();

    dc('billing-checkout-error').should('have.text', t('en', 'billing.errors.subscription-exists'));
  });

  it('while checkout is off the page says so and offers no Pay button', () => {
    mountCheckout({}, { ...PLANS, checkoutEnabled: false });
    cy.wait('@getPlans');

    dc('billing-checkout-disabled-account').should('be.visible');
    dc('billing-checkout-pay').should('not.exist');
  });
});

describe('Checkout page: tax not configured (503)', () => {
  it('a 503 tax-not-configured quote shows the dedicated message, keeps Pay disabled and does not retry', () => {
    stubPlans({ ...PLANS, checkoutEnabled: true });
    cy.intercept({ method: 'POST', pathname: QUOTE_PATH }, problemResponse(503, 'tax-not-configured', { code: 'tax-not-configured' })).as('quote');
    mountConnected('en', createElement(CheckoutPage), { user: USER, route: { path: '/:lang/checkout', entry: '/en/checkout?plan=proYearly' } });
    cy.wait('@quote');

    dc('billing-checkout-quote-error').should('have.text', t('en', 'billing.errors.tax-not-configured'));
    dc('billing-checkout-pay').should('be.disabled');
    // No automatic retry: still exactly one quote request after the page has settled.
    dc('billing-checkout-quote-error').should('be.visible');
    cy.get('@quote.all').should('have.length', 1);
  });
});

describe('Checkout page: MobilePay is visible', () => {
  it('the prepaid card title names MobilePay and bank transfer', () => {
    mountCheckout();
    cy.wait('@quote');
    dc('billing-checkout-group-prepaid').should('exist');
    cy.contains('[data-cy="billing-checkout-group"]', t('en', 'billing.checkout.prepaid.title')).should('exist');
    expect(t('en', 'billing.checkout.prepaid.title')).to.equal('Pay once for a year — MobilePay or bank transfer');
  });

  ['proYearly', 'premiumYearly'].forEach((plan) => {
    it(`${plan}: the auto-renew card carries the prepaid hint`, () => {
      mountCheckout({}, undefined, `/en/checkout?plan=${plan}`);
      cy.wait('@quote');
      dc('billing-checkout-prepaid-hint').should('have.text', t('en', 'billing.checkout.autoRenew.prepaidHint'));
      dc('billing-checkout-monthly-prepaid-note').should('not.exist');
    });
  });

  [
    ['proMonthly', 'billing-plan-pro-yearly', 'proYearly'],
    ['premiumMonthly', 'billing-plan-premium-yearly', 'premiumYearly'],
  ].forEach(([plan, yearlyCy, yearlyPlan]) => {
    it(`${plan}: no hint, a note and a button that switch to ${yearlyPlan} with prepaid selected`, () => {
      mountCheckout({}, undefined, `/en/checkout?plan=${plan}`);
      cy.wait('@quote');
      dc('billing-checkout-prepaid-hint').should('not.exist');
      dc('billing-checkout-group-prepaid').should('not.exist');
      dc('billing-checkout-monthly-prepaid-note').should('contain.text', t('en', 'billing.checkout.monthlyPrepaidNote'));
      dc('billing-checkout-switch-yearly-prepaid').should('have.text', t('en', 'billing.checkout.switchYearlyPrepaid')).click();

      cy.wait('@quote').its('request.body').should('deep.include', { plan: yearlyPlan, methodGroup: 'prepaid' });
      dc(yearlyCy).should('be.checked');
      dc('billing-checkout-group-prepaid').should('be.checked');
      dc('billing-checkout-monthly-prepaid-note').should('not.exist');
    });
  });
});

// Last: the same-origin redirect test navigates the page, so nothing may mount after it.
describe('Checkout page: the redirect is followed only when it is safe', () => {
  const payWith = (redirectUrl: string) => {
    mountCheckout();
    cy.intercept({ method: 'POST', pathname: CHECKOUT_PATH }, { body: { checkoutId: 'cs_1', redirectUrl, expiresAt: '2026-12-01T00:00:00Z' } }).as('checkout');
    cy.wait('@quote');
    dc('billing-checkout-pay').click();
    cy.wait('@checkout');
  };

  it('a cross-origin http redirect is refused and shows the provider error', () => {
    payWith('http://evil.example/pay');
    dc('billing-checkout-error').should('have.text', t('en', 'billing.errors.payment-provider-error'));
    cy.location('hostname').should('not.eq', 'evil.example');
  });

  it('a javascript: redirect is refused and shows the provider error', () => {
    payWith('javascript:alert(1)');
    dc('billing-checkout-error').should('have.text', t('en', 'billing.errors.payment-provider-error'));
  });

  it('safeCheckoutRedirect: https passes; http only on the same origin; junk and other schemes are null', () => {
    expect(safeCheckoutRedirect('https://pay.example/session')).to.eq('https://pay.example/session');
    expect(safeCheckoutRedirect(`${window.location.origin}/x`)).to.eq(`${window.location.origin}/x`);
    expect(safeCheckoutRedirect('http://other.example/x')).to.eq(null);
    expect(safeCheckoutRedirect('data:text/html,hi')).to.eq(null);
    expect(safeCheckoutRedirect('not a url')).to.eq(null);
    expect(safeCheckoutRedirect(null)).to.eq(null);
  });

  it('a same-origin http redirect is followed (the Fake provider return page)', () => {
    cy.location('origin').then((origin) => {
      payWith(`${origin}/en/checkout/return?session_id=cs_1#followed`);
    });
    cy.location('hash').should('eq', '#followed');
  });
});
