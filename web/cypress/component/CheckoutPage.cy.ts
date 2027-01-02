// features/billing, the checkout page: the quote (net, VAT, total incl. VAT) from the server, the free trial text and button with no
// start-now checkbox, the compensation sentence only when the server says it may apply, the prepaid group for yearly plans only,
// Pay sending the plan + wordingVersion (no startNow), and error codes. Stubbed network. Owner: qa-test.
import { createElement } from 'react';
import { CheckoutPage } from '../../src/features/billing/CheckoutPage';
import { formatDate, safeCheckoutRedirect } from '../../src/ui/format';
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
    amountNet: 41.49,
    vat: 8.5,
    vatRatePercent: 25.5,
    amountGross: 49.99,
    period: 'year',
    renewsAutomatically: true,
    compensationMayApply: false,
    wordingVersion: '2026-12-13',
    startNowText: START_NOW_TEXT,
    withdrawalDeadline: '2026-12-14T21:59:59.999Z',
    trialDays: 7,
    trialEndsAt: '2026-12-20T12:00:00Z',
    ...over,
  };
}

const PROFILE_PATH = '/api/v1/me/profile';
const SUBSCRIPTION_PATH = '/api/v1/me/subscription';

/** The account's profile; `countryCode` null = none given. A later stub beats the default one of `beforeEach`. */
function stubProfile(countryCode: string | null, delay = 0): void {
  cy.intercept({ method: 'GET', pathname: PROFILE_PATH }, { body: { displayName: 'Cook', countryCode }, delay }).as('profile');
}

function stubSubscription(subscription: Record<string, unknown> | null): void {
  cy.intercept({ method: 'GET', pathname: SUBSCRIPTION_PATH }, { body: { subscription, payments: [], refunds: [], checkoutEnabled: true } }).as('mySubscription');
}

function mountCheckout(quote: Record<string, unknown> = {}, plans = { ...PLANS, checkoutEnabled: true }, entry = '/en/checkout?plan=proYearly', user = USER) {
  stubPlans(plans);
  cy.intercept({ method: 'POST', pathname: QUOTE_PATH }, (req) => {
    const body = req.body as { plan: string; methodGroup: string };
    req.reply({ body: quoteBody({ plan: body.plan, methodGroup: body.methodGroup, renewsAutomatically: body.methodGroup === 'autoRenew', ...quote }) });
  }).as('quote');
  return mountConnected('en', createElement(CheckoutPage), { user, route: { path: '/:lang/checkout', entry } });
}

beforeEach(() => {
  stubProfile(null);
});

afterEach(() => {
  endSession();
});

describe('Checkout page: the quote and the free trial', () => {
  it('shows net, VAT and the total from the quote, and the server text; there is no start-now checkbox', () => {
    mountCheckout();
    cy.wait('@quote');

    dc('billing-checkout-net').should('contain.text', '41.49');
    dc('billing-checkout-vat').should('contain.text', '8.50');
    dc('billing-checkout-total').should('contain.text', '49.99');
    dc('billing-checkout-consent').should('contain.text', START_NOW_TEXT);
    cy.get('[data-cy="billing-checkout-start-now"], [data-cy="billing-checkout-starts-now"], [data-cy="billing-checkout-deferred"]').should('not.exist');
    cy.get('[data-cy="billing-checkout-quote"] input[type="checkbox"]').should('not.exist');
  });

  it('the trial text names the end date and the price incl. VAT, and the button reads "Start free trial"', () => {
    mountCheckout();
    cy.wait('@quote');

    dc('billing-checkout-trial').should('contain.text', 'Free until');
    dc('billing-checkout-trial').should('contain.text', '49.99').and('contain.text', 'incl. VAT').and('contain.text', 'year');
    dc('billing-checkout-pay').should('have.text', t('en', 'billing.checkout.startTrial'));
  });

  it('a prepaid quote with a trial says the pay link is in the confirmation e-mail, with the same button', () => {
    mountCheckout({ methodGroup: 'prepaid', renewsAutomatically: false });
    cy.wait('@quote');

    dc('billing-checkout-trial').should('have.text', t('en', 'billing.checkout.trialPrepaid', { trialEndsAt: formatDate('en', '2026-12-20T12:00:00Z') }));
    dc('billing-checkout-pay').should('have.text', t('en', 'billing.checkout.startTrial'));
  });

  it('a second checkout (no trial in the quote) shows no trial text and a Pay button with the amount', () => {
    mountCheckout({ trialDays: 0, trialEndsAt: null });
    cy.wait('@quote');

    dc('billing-checkout-trial').should('not.exist');
    dc('billing-checkout-pay').should('contain.text', '49.99');
    dc('billing-checkout-pay').should('not.have.text', t('en', 'billing.checkout.startTrial'));
  });

  it('the server text is shown verbatim, and there is no separate compensation sentence', () => {
    mountCheckout({ compensationMayApply: true, startNowText: 'Server wording with a proportionate amount.' });
    cy.wait('@quote');

    dc('billing-checkout-consent').should('contain.text', 'Server wording with a proportionate amount.');
    dc('billing-checkout-compensation').should('not.exist');
  });
});

describe('Checkout page: the billing country starts as the profile country', () => {
  [
    ['FI', 'FI'],
    ['BG', 'BG'],
  ].forEach(([profileCountry, expected]) => {
    it(`a profile country ${profileCountry} is the first quoted country, whatever the browser language`, () => {
      stubProfile(profileCountry);
      mountCheckout();

      cy.wait('@quote').its('request.body.country').should('eq', expected);
      dc('billing-checkout-country').should('have.value', expected);
    });
  });

  it('a lower-case profile country is upper-cased', () => {
    stubProfile('bg');
    mountCheckout();

    cy.wait('@quote').its('request.body.country').should('eq', 'BG');
  });

  it('no quote is sent before the profile answers', () => {
    stubProfile('BG', 800);
    mountCheckout();

    cy.get('@quote.all').should('have.length', 0);
    cy.wait('@profile');
    cy.wait('@quote').its('request.body.country').should('eq', 'BG');
    cy.get('@quote.all').should('have.length', 1);
  });

  it('a country picked by hand is not overwritten when the profile arrives later', () => {
    stubProfile('FI', 800);
    mountCheckout();

    dc('billing-checkout-country').select('DE');
    cy.wait('@profile');
    cy.wait('@quote').its('request.body.country').should('eq', 'DE');
    dc('billing-checkout-country').should('have.value', 'DE');
    cy.get('@quote.all').should('have.length', 1);
  });

  it('without a profile country the old language / browser-region fallback applies', () => {
    stubProfile(null);
    mountCheckout();

    cy.wait('@quote')
      .its('request.body.country')
      .then((country) => {
        const region = (navigator.language.split('-')[1] ?? '').toUpperCase();
        expect(country).to.eq(/^[A-Z]{2}$/.test(region) ? region : 'FI');
      });
  });
});

describe('Checkout page: an unbillable country', () => {
  const unsupported = () => problemResponse(400, 'billing-country-unsupported', { code: 'billing-country-unsupported' });

  it('a refused quote shows the country error, disables Pay and shows neither generic error', () => {
    stubPlans({ ...PLANS, checkoutEnabled: true });
    cy.intercept({ method: 'POST', pathname: QUOTE_PATH }, unsupported()).as('quote');
    mountConnected('en', createElement(CheckoutPage), { user: USER, route: { path: '/:lang/checkout', entry: '/en/checkout?plan=proYearly' } });
    cy.wait('@quote');

    dc('billing-checkout-country-error').should('be.visible').and('have.text', t('en', 'billing.errors.billing-country-unsupported'));
    dc('billing-checkout-pay').should('be.disabled');
    dc('billing-checkout-quote-error').should('not.exist');
    dc('billing-checkout-error').should('not.exist');
  });

  it('switching the country clears the error and asks for a new quote', () => {
    stubPlans({ ...PLANS, checkoutEnabled: true });
    cy.intercept({ method: 'POST', pathname: QUOTE_PATH }, (req) => {
      const body = req.body as { plan: string; methodGroup: string; country: string };
      req.reply(body.country === 'DE' ? { body: quoteBody({ plan: body.plan, methodGroup: body.methodGroup, country: 'DE' }) } : unsupported());
    }).as('quote');
    stubProfile('BG');
    mountConnected('en', createElement(CheckoutPage), { user: USER, route: { path: '/:lang/checkout', entry: '/en/checkout?plan=proYearly' } });
    cy.wait('@quote').its('request.body.country').should('eq', 'BG');
    dc('billing-checkout-country-error').should('be.visible');

    dc('billing-checkout-country').select('DE');

    cy.wait('@quote').its('request.body.country').should('eq', 'DE');
    dc('billing-checkout-country-error').should('not.exist');
    dc('billing-checkout-pay').should('be.enabled');
  });

  it('a refused checkout call shows the country error, keeps Pay disabled and shows no generic error', () => {
    mountCheckout();
    cy.intercept({ method: 'POST', pathname: CHECKOUT_PATH }, unsupported()).as('checkout');
    cy.wait('@quote');

    dc('billing-checkout-pay').click();

    cy.wait('@checkout');
    dc('billing-checkout-country-error').should('be.visible');
    dc('billing-checkout-pay').should('be.disabled');
    dc('billing-checkout-error').should('not.exist');
    dc('billing-checkout-quote-error').should('not.exist');
  });

  it('a 502 payment-provider-error is still the generic error, not the country error', () => {
    mountCheckout();
    cy.intercept({ method: 'POST', pathname: CHECKOUT_PATH }, problemResponse(502, 'payment-provider-error', { code: 'payment-provider-error' })).as('checkout');
    cy.wait('@quote');

    dc('billing-checkout-pay').click();

    cy.wait('@checkout');
    dc('billing-checkout-error').should('have.text', t('en', 'billing.errors.payment-provider-error'));
    dc('billing-checkout-country-error').should('not.exist');
    dc('billing-checkout-pay').should('be.enabled');
  });
});

describe('Checkout page: the free-trial notes follow trialUsedAt', () => {
  it('trialUsedAt set: the plan cards show no "Try it free" note, even when the quote offers a trial', () => {
    stubSubscription(null);
    mountCheckout({}, undefined, '/en/checkout?plan=proYearly', { ...USER, trialUsedAt: '2026-12-01T10:00:00Z' });
    cy.wait('@quote');

    dc('billing-plan-options').should('be.visible');
    dc('billing-plan-trial').should('not.exist');
  });

  it('trialUsedAt null and no subscription: the notes are shown', () => {
    stubSubscription(null);
    mountCheckout();
    cy.wait('@quote');
    cy.wait('@mySubscription');

    dc('billing-plan-trial').should('exist');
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
  it('sends the plan, the method group and the quoted wording version (no startNow)', () => {
    mountCheckout();
    cy.intercept({ method: 'POST', pathname: CHECKOUT_PATH }, { body: { checkoutId: 'cs_1', redirectUrl: 'http://not-https.test/pay', expiresAt: '2026-12-01T00:00:00Z' } }).as('checkout');
    cy.wait('@quote');

    dc('billing-checkout-pay').click();

    cy.wait('@checkout').its('request.body').should('deep.include', { plan: 'proYearly', methodGroup: 'autoRenew', wordingVersion: '2026-12-13' });
    cy.get('@checkout').its('request.body').should('not.have.property', 'startNow');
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
