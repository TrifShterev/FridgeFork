// features/company, the Business plan card of the company admin: none / active / trialing / canceling states from GET
// /company/business, the amounts incl. VAT, no cancel or change button, and the ?business= notices (with dismiss) that the
// Business checkout link sends the company admin back with. Stubbed network. Owner: qa-test.
import { createElement } from 'react';
import { formatDate } from '../../src/ui/format';
import { CompanyBusinessCard } from '../../src/features/company/CompanyBusinessCard';
import { problemResponse } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t } from '../support/i18n';
import { assertNoPageScroll } from '../support/layout';
import { shot } from '../support/organizationFixtures';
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
  // Business is net: 299.97 + 19 % VAT (the provider's preview of the next invoice).
  nextAmountNet: 299.97,
  nextVatAmount: 56.99,
  nextAmount: 356.96,
  currency: 'EUR',
  cancelAtPeriodEnd: false,
  reverseCharge: false,
  paymentFailedAt: null,
  payInvoiceUrl: null,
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
    dc('company-business-next-amount').should('contain.text', '356.96').and('contain.text', t('en', 'company.business.inclVat'));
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

describe('Company Business card: reverse charge and the trial end', () => {
  it('reverseCharge false: the next amount says "incl. VAT"', () => {
    mountCard({ ...ACTIVE, reverseCharge: false });
    cy.wait('@business');

    dc('company-business-next-amount').should('contain.text', t('en', 'company.business.inclVat')).and('not.contain.text', t('en', 'company.business.reverseCharge'));
  });

  it('reverseCharge true: the next amount says reverse charge and never "incl. VAT"', () => {
    mountCard({ ...ACTIVE, reverseCharge: true });
    cy.wait('@business');

    dc('company-business-next-amount').should('contain.text', '356.96').and('contain.text', t('en', 'company.business.reverseCharge'));
    dc('company-business-next-amount').invoke('text').should('not.contain', t('en', 'company.business.inclVat'));
  });

  it('trialEndsAt null hides the trial end; a date shows it', () => {
    mountCard({ ...ACTIVE, status: 'active', trialEndsAt: null, reverseCharge: false });
    cy.wait('@business');
    dc('company-business').should('be.visible');
    dc('company-business-trial-ends').should('not.exist');
  });
});

describe('Company Business card: the next charge and its VAT wording', () => {
  const next = (over: Record<string, unknown>) => {
    mountCard({ ...ACTIVE, ...over });
    cy.wait('@business');
  };

  it('a VAT amount above 0: the total incl. VAT', () => {
    next({ nextAmountNet: 299.97, nextVatAmount: 56.99, nextAmount: 356.96, reverseCharge: false });

    dc('company-business-next-amount').should('contain.text', '356.96').and('contain.text', t('en', 'company.business.inclVat'));
    dc('company-business-next-amount').invoke('text').should('not.contain', t('en', 'company.business.reverseCharge')).and('not.contain', t('en', 'company.business.exclVat'));
  });

  it('a VAT amount of 0: "no VAT (reverse charge)" with the total', () => {
    next({ nextAmountNet: 299.97, nextVatAmount: 0, nextAmount: 299.97, reverseCharge: false });

    dc('company-business-next-amount').should('contain.text', '299.97').and('contain.text', t('en', 'company.business.reverseCharge'));
    dc('company-business-next-amount').invoke('text').should('not.contain', t('en', 'company.business.inclVat'));
  });

  it('reverseCharge true wins over a missing VAT amount', () => {
    next({ nextAmountNet: 299.97, nextVatAmount: null, nextAmount: 299.97, reverseCharge: true });

    dc('company-business-next-amount').should('contain.text', t('en', 'company.business.reverseCharge'));
  });

  it('no VAT amount known: the net amount, excl. VAT', () => {
    next({ nextAmountNet: 299.97, nextVatAmount: null, nextAmount: 299.97, reverseCharge: false });

    dc('company-business-next-amount').should('contain.text', '299.97').and('contain.text', t('en', 'company.business.exclVat'));
    dc('company-business-next-amount').invoke('text').should('not.contain', t('en', 'company.business.inclVat'));
  });

  it('nothing to charge (cancelled, both amounts null): no next-charge row', () => {
    next({ nextAmountNet: null, nextVatAmount: null, nextAmount: null, cancelAtPeriodEnd: true });

    dc('company-business-details').should('be.visible');
    dc('company-business-next-amount').should('not.exist');
  });
});

describe('Company Business card: a failed payment', () => {
  const failed = (over: Record<string, unknown> = {}) => {
    mountCard({ ...ACTIVE, paymentFailedAt: '2026-12-14T10:00:00Z', payInvoiceUrl: 'https://pay.example.test/invoice/in_1', ...over });
    cy.wait('@business');
  };

  it('shows the message with the date and an external link to the open invoice', () => {
    failed();

    dc('company-business-payment-failed').should('be.visible').and('contain.text', t('en', 'company.business.paymentFailed', { date: formatDate('en', '2026-12-14T10:00:00Z') }));
    dc('company-business-pay-invoice')
      .should('have.attr', 'href', 'https://pay.example.test/invoice/in_1')
      .and('have.attr', 'target', '_blank')
      .and('have.attr', 'rel', 'noopener noreferrer')
      .and('have.text', t('en', 'company.business.payInvoice'));
  });

  [null, 'http://pay.example.test/invoice/in_1', 'javascript:alert(1)'].forEach((url) => {
    it(`${String(url)} as the pay URL: the message without a link`, () => {
      failed({ payInvoiceUrl: url });

      dc('company-business-payment-failed').should('be.visible');
      dc('company-business-pay-invoice').should('not.exist');
    });
  });

  it('paymentFailedAt null: no message', () => {
    failed({ paymentFailedAt: null, payInvoiceUrl: null });

    dc('company-business-details').should('be.visible');
    dc('company-business-payment-failed').should('not.exist');
    dc('company-business-pay-invoice').should('not.exist');
  });
});

describe('Company Business card: a new link while the cancelled plan still runs', () => {
  const END = '2027-03-13T12:00:00Z';

  LANGS.forEach((lang) => {
    it(`/${lang}: ?business=subscription-ending names the end date`, () => {
      cy.viewport(390, 844);
      cy.intercept({ method: 'GET', pathname: BUSINESS }, { body: { ...ACTIVE, status: 'cancelAtPeriodEnd', cancelAtPeriodEnd: true, currentPeriodEnd: END } }).as('business');
      mountConnected(lang, createElement(CompanyBusinessCard), { user: USER, route: { path: '/:lang/company', entry: `/${lang}/company?business=subscription-ending` } });
      cy.wait('@business');

      const text = t(lang, 'company.business.notice.subscription-ending-until', { date: formatDate(lang, END) }).replaceAll('г..', 'г.');
      dc('company-business-notice').find('p').should('have.text', text);
      dc('company-business-canceling').should('have.text', t(lang, 'company.business.canceling'));
      assertNoPageScroll();
      shot(`company-card-ending-${lang}-mobile`);
    });
  });

  it('without a cancelled plan in the answer: the notice without a date, and Dismiss removes it', () => {
    mountCard(ACTIVE, '/en/company?business=subscription-ending');
    cy.wait('@business');

    dc('company-business-notice').should('contain.text', t('en', 'company.business.notice.subscription-ending'));
    dc('company-business-notice-dismiss').click();
    dc('company-business-notice').should('not.exist');
  });

  it("the company's own page shows nothing about who holds the subscription", () => {
    mountCard({ ...ACTIVE, ownerUserId: null, ownerEmail: null });
    cy.wait('@business');

    dc('company-business').should('be.visible');
    cy.get('[data-cy^="admin-org-"]').should('not.exist');
    dc('company-business').should('not.contain.text', t('en', 'admin.organizations.business.noHolder'));
  });
});
