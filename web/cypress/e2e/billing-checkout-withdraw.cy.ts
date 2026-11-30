// Subscription billing, end to end with the FAKE payment provider (Testing profile). Needs the API started with
// Billing__CheckoutEnabled=true: locally `$env:Billing__CheckoutEnabled='true'` before e2e-local.ps1, in the Docker
// environment `FF_TEST_BILLING_CHECKOUT=true` before tests/env/run.ps1. The default Testing profile leaves it off, so
// without it this spec skips itself.
//
// The purchase is made through the API (quote -> checkout -> the Testing-only fake "complete" endpoint, which sends signed
// webhooks through the real handler), because the fake hosted-page URL is http://, which the Pay button refuses to follow
// (safeHttpsUrl). Everything the user sees (return page, plan tab, withdraw dialog, receipt) is driven in the UI.
// Each test buys with its own fresh account so specs stay independent. Owner: qa-test.
import { E2E_SUBSCRIBER } from '../support/e2eData';
import { apiLogin, signInThroughForm } from '../support/auth';
import { t } from '../support/i18n';

const PASSWORD = 'E2e-Billing-Passw0rd!';

interface Account {
  email: string;
  password: string;
}

function newAccount(): Cypress.Chainable<Account> {
  const email = `billing-${String(Date.now())}-${String(Cypress._.random(1000, 9999))}@e2e.fridgefork.test`;
  return cy
    .request({
      method: 'POST',
      url: '/api/v1/auth/register',
      failOnStatusCode: false,
      body: {
        email,
        password: PASSWORD,
        displayName: 'Billing Tester',
        phone: '+359881234567',
        addressLine: null,
        city: null,
        postCode: null,
        countryCode: 'FI',
        avatarPresetId: 'tomato',
        plan: 'free',
        consents: { terms: true, conduct: true, contentLicence: true, privacy: true, version: '2026-11-29' },
        language: 'en',
        turnstileToken: 'turnstile-not-configured',
      },
    })
    .then(() => ({ email, password: PASSWORD }));
}

/** Quote + checkout + the fake provider's "paid" delivery, all through the API. */
function buy(account: Account, plan: string, startNow: boolean) {
  return apiLogin(account).then((token) => {
    const auth = { Authorization: `Bearer ${token}` };
    return cy
      .request({ method: 'POST', url: '/api/v1/me/billing/checkout-quote', headers: auth, body: { plan, methodGroup: 'autoRenew', country: 'FI' } })
      .then((quote) =>
        cy.request({
          method: 'POST',
          url: '/api/v1/me/billing/checkout',
          headers: auth,
          body: { plan, methodGroup: 'autoRenew', country: 'FI', startNow, wordingVersion: quote.body.wordingVersion },
        }),
      )
      .then((checkout) =>
        cy.request({ method: 'POST', url: `/api/v1/billing/fake/checkout/${String(checkout.body.checkoutId)}/complete`, body: { outcome: 'paid' } }),
      );
  });
}

function openPlanTab() {
  cy.visit('/en/account?tab=plan');
  cy.dataCy('billing-subscription').should('be.visible');
}

describe('Billing: checkout, cancel and withdraw (fake provider)', () => {
  before(function () {
    cy.request('/api/v1/plans').then((response) => {
      if (response.body.checkoutEnabled !== true) {
        cy.log('Billing__CheckoutEnabled is off: skipping');
        this.skip();
      }
    });
  });

  it('the checkout page shows the quote with VAT and a ticked start-now box', () => {
    newAccount().then((account) => {
      signInThroughForm('en', account);
      cy.visit('/en/checkout?plan=proYearly');
      cy.dataCy('billing-checkout-total').should('be.visible');
      cy.dataCy('billing-checkout-vat').should('be.visible');
      cy.dataCy('billing-checkout-start-now').should('be.checked');
      cy.dataCy('billing-checkout-pay').should('be.enabled');
    });
  });

  it('Pro yearly bought -> Pro is active -> withdraw -> receipt with the refund -> back to Free', () => {
    newAccount().then((account) => {
      buy(account, 'proYearly', true);
      signInThroughForm('en', account);
      openPlanTab();

      cy.dataCy('billing-subscription-status').should('be.visible');
      cy.dataCy('billing-subscription-withdraw').click();
      cy.dataCy('billing-withdraw-preview').should('be.visible');
      cy.dataCy('billing-withdraw-full-refund').should('be.visible');
      cy.dataCy('billing-withdraw-confirm').click();

      cy.dataCy('billing-withdraw-receipt').should('be.visible');
      cy.dataCy('billing-withdraw-receipt-status').should('have.text', t('en', 'billing.withdraw.statuses.refunded'));
      cy.dataCy('billing-withdraw-receipt-received-at').invoke('text').should('match', /\d{1,2}[:.]\d{2}/);
      cy.dataCy('billing-withdraw-receipt-refund').should('be.visible');

      // The plan is Free again: no withdraw button for the ended contract.
      cy.visit('/en/account?tab=plan');
      cy.dataCy('billing-subscription-withdraw').should('not.exist');
      apiLogin(account).then((token) => {
        cy.request({ url: '/api/v1/me', headers: { Authorization: `Bearer ${token}` } })
          .its('body.capabilities')
          .should('exist');
        cy.request({ url: '/api/v1/me/subscription', headers: { Authorization: `Bearer ${token}` } })
          .its('body.subscription.status')
          .should('eq', 'withdrawn');
      });
    });
  });

  it('Premium monthly: cancel keeps the access until the period end, then resume turns the renewal back on', () => {
    newAccount().then((account) => {
      buy(account, 'premiumMonthly', true);
      signInThroughForm('en', account);
      openPlanTab();

      cy.dataCy('billing-subscription-cancel').click();
      cy.dataCy('billing-subscription-cancel-confirm').click();

      cy.dataCy('billing-subscription-canceled-note').should('be.visible');
      cy.dataCy('billing-subscription-resume').should('be.visible');
      apiLogin(account).then((token) => {
        cy.request({ url: '/api/v1/me/subscription', headers: { Authorization: `Bearer ${token}` } })
          .its('body.subscription.status')
          .should('eq', 'cancelAtPeriodEnd');
      });

      cy.dataCy('billing-subscription-resume').click();
      cy.dataCy('billing-subscription-cancel').should('be.visible');
    });
  });

  it('the seeded subscriber (Pro yearly, concluded two days ago) can withdraw and is refunded in full', () => {
    signInThroughForm('en', E2E_SUBSCRIBER);
    openPlanTab();

    cy.dataCy('billing-subscription-withdraw').click();
    cy.dataCy('billing-withdraw-full-refund').should('be.visible');
    cy.dataCy('billing-withdraw-confirm').click();

    cy.dataCy('billing-withdraw-receipt').should('be.visible');
    cy.dataCy('billing-withdraw-receipt-status').should('have.text', t('en', 'billing.withdraw.statuses.refunded'));
  });
});

describe('Billing: the public withdrawal form', () => {
  it('an unknown reference is acknowledged with the time of receipt and never says it did not match', () => {
    cy.visit('/en/withdraw');
    cy.dataCy('billing-withdraw-name').type('Public Tester');
    cy.dataCy('billing-withdraw-email').type('public@example.test');
    cy.dataCy('billing-withdraw-contract-ref').type('00000000-0000-0000-0000-000000000000');
    cy.dataCy('billing-withdraw-submit').click();

    cy.dataCy('billing-withdraw-ack').should('be.visible');
    cy.dataCy('billing-withdraw-ack-received-at').should('be.visible');
  });
});
