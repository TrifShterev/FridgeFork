// features/billing, the subscription panel and the two-step withdraw dialog: which buttons each state offers, cancel (with its
// confirmation dialog) and resume, and "Withdraw from contract here" -> preview -> "Confirm withdrawal" -> receipt with the
// date AND time. Stubbed network. Owner: qa-test.
import { createElement } from 'react';
import { formatDate } from '../../src/ui/format';
import { SubscriptionPanel } from '../../src/features/billing/SubscriptionPanel';
import type { MySubscriptionResponse } from '../../src/api/generated/model/mySubscriptionResponse';
import { PLANS, problemResponse, stubPlans, stubProviders, stubSubscriptionAnswers } from '../support/accountFixtures';
import { AccountPage } from '../../src/features/account/AccountPage';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { assertNoPageScroll, lineBoxCount } from '../support/layout';
import { shot } from '../support/organizationFixtures';
import { endSession, mountConnected, USER } from '../support/mountConnected';

const CANCEL = '/api/v1/me/subscription/cancel';
const RESUME = '/api/v1/me/subscription/resume';
const PREVIEW = '/api/v1/me/subscription/withdraw/preview';
const WITHDRAW = '/api/v1/me/subscription/withdraw';

function subscription(over: Record<string, unknown> = {}) {
  return {
    id: '11111111-1111-1111-1111-111111111111',
    contractRef: '11111111-1111-1111-1111-111111111111',
    plan: 'proYearly',
    tier: 'pro',
    period: 'yearly',
    renewalMode: 'autoRenew',
    paymentMethod: 'card',
    status: 'active',
    contractConcludedAt: '2026-11-28T10:00:00Z',
    serviceStartsAt: null,
    serviceStartedAt: '2026-11-28T10:00:00Z',
    currentPeriodStart: '2026-11-28T10:00:00Z',
    currentPeriodEnd: '2027-11-28T10:00:00Z',
    renewsAt: '2027-11-28T10:00:00Z',
    endsAt: null,
    canceledAt: null,
    withdrawalDeadline: '2026-12-14T21:59:59Z',
    canWithdraw: true,
    canCancel: true,
    canResume: false,
    ...over,
  };
}

function data(sub: Record<string, unknown> | null): MySubscriptionResponse {
  return { subscription: sub, payments: [], refunds: [], checkoutEnabled: true } as unknown as MySubscriptionResponse;
}

function mountPanel(sub: Record<string, unknown> | null, lang: Lang = 'en') {
  // The account refresh after an action is not under test.
  cy.intercept({ method: 'POST', pathname: '/api/v1/auth/refresh' }, { statusCode: 401, body: {} });
  return mountConnected(lang, createElement(SubscriptionPanel, { data: data(sub) }), { user: USER });
}

afterEach(() => {
  endSession();
});

describe('Subscription panel: the buttons of each state', () => {
  it('an active auto-renewing subscription in its withdrawal window offers cancel and withdraw, not resume', () => {
    mountPanel(subscription());

    dc('billing-subscription-cancel').should('be.visible');
    dc('billing-subscription-withdraw').should('be.visible');
    dc('billing-subscription-resume').should('not.exist');
    dc('billing-subscription-withdraw-until').should('exist');
  });

  it('withdraw is offered only while canWithdraw', () => {
    mountPanel(subscription({ canWithdraw: false }));

    dc('billing-subscription-withdraw').should('not.exist');
    dc('billing-subscription-cancel').should('be.visible');
  });

  it('a cancelled subscription offers resume and not cancel', () => {
    mountPanel(subscription({ status: 'cancelAtPeriodEnd', canCancel: false, canResume: true, endsAt: '2027-11-28T10:00:00Z' }));

    dc('billing-subscription-resume').should('be.visible');
    dc('billing-subscription-cancel').should('not.exist');
    dc('billing-subscription-canceled-note').should('exist');
  });

  it('a prepaid year has no cancel and no resume', () => {
    mountPanel(subscription({ renewalMode: 'prepaid', canCancel: false, canResume: false, renewsAt: null }));

    dc('billing-subscription-cancel').should('not.exist');
    dc('billing-subscription-resume').should('not.exist');
  });

  it('no subscription shows the empty state', () => {
    mountPanel(null);

    dc('billing-subscription-none').should('be.visible');
  });
});

describe('Subscription panel: cancel and resume', () => {
  it('cancel asks first; keeping it sends nothing', () => {
    cy.intercept({ method: 'POST', pathname: CANCEL }, cy.spy().as('cancelSpy'));
    mountPanel(subscription());

    dc('billing-subscription-cancel').click();
    dc('billing-subscription-cancel-dialog').should('be.visible');
    dc('billing-subscription-cancel-keep').click();

    dc('billing-subscription-cancel-dialog').should('not.be.visible');
    cy.get('@cancelSpy').should('not.have.been.called');
  });

  it('confirming the cancel calls the API', () => {
    cy.intercept({ method: 'POST', pathname: CANCEL }, { body: subscription({ status: 'cancelAtPeriodEnd', canCancel: false, canResume: true }) }).as('cancel');
    mountPanel(subscription());

    dc('billing-subscription-cancel').click();
    dc('billing-subscription-cancel-confirm').click();

    cy.wait('@cancel');
  });

  it('resume calls the API', () => {
    cy.intercept({ method: 'POST', pathname: RESUME }, { body: subscription() }).as('resume');
    mountPanel(subscription({ status: 'cancelAtPeriodEnd', canCancel: false, canResume: true }));

    dc('billing-subscription-resume').click();

    cy.wait('@resume');
  });

  it('a 503 billing-busy on cancel shows its message, and sends once', () => {
    cy.intercept({ method: 'POST', pathname: CANCEL }, problemResponse(503, 'billing-busy', { code: 'billing-busy' })).as('cancel');
    mountPanel(subscription());

    dc('billing-subscription-cancel').click();
    dc('billing-subscription-cancel-confirm').click();
    cy.wait('@cancel');

    dc('billing-subscription-error').should('contain.text', t('en', 'billing.errors.billing-busy'));
    cy.get('@cancel.all').should('have.length', 1);
  });

  it('a conflict shows the message of its code', () => {
    cy.intercept({ method: 'POST', pathname: CANCEL }, problemResponse(409, 'conflict', { code: 'subscription-not-renewing' })).as('cancel');
    mountPanel(subscription());

    dc('billing-subscription-cancel').click();
    dc('billing-subscription-cancel-confirm').click();
    cy.wait('@cancel');

    dc('billing-subscription-error').should('be.visible');
  });
});

describe('Withdraw dialog: preview, confirm, receipt', () => {
  const preview = (over: Record<string, unknown> = {}) => ({
    subscriptionId: '11111111-1111-1111-1111-111111111111',
    contractRef: '11111111-1111-1111-1111-111111111111',
    canWithdraw: true,
    ineligibleCode: null,
    alreadyWithdrawn: false,
    noPayment: false,
    paidGross: 67.63,
    compensation: 0,
    refundAmount: 67.63,
    currency: 'EUR',
    compensationApplied: false,
    withdrawalDeadline: '2026-12-14T21:59:59Z',
    estimatedAt: '2026-11-29T10:00:00Z',
    ...over,
  });

  it('step 1 shows the estimate with the full-refund note and no compensation note', () => {
    cy.intercept({ method: 'GET', pathname: PREVIEW }, { body: preview() }).as('preview');
    mountPanel(subscription());

    dc('billing-subscription-withdraw').click();
    cy.wait('@preview');

    dc('billing-withdraw-preview-refund').should('contain.text', '67.63');
    dc('billing-withdraw-full-refund').should('be.visible');
    dc('billing-withdraw-compensation-note').should('not.exist');
  });

  it('a deduction shows the compensation note and the refund below the paid amount', () => {
    cy.intercept({ method: 'GET', pathname: PREVIEW }, { body: preview({ compensation: 0.55, refundAmount: 67.08, compensationApplied: true }) }).as('preview');
    mountPanel(subscription());

    dc('billing-subscription-withdraw').click();
    cy.wait('@preview');

    dc('billing-withdraw-compensation-note').should('be.visible');
    dc('billing-withdraw-preview-compensation').should('contain.text', '0.55');
    dc('billing-withdraw-full-refund').should('not.exist');
  });

  it('confirming sends confirm:true and shows the receipt with the time of receipt', () => {
    cy.intercept({ method: 'GET', pathname: PREVIEW }, { body: preview() }).as('preview');
    cy.intercept(
      { method: 'POST', pathname: WITHDRAW },
      {
        body: {
          id: '22222222-2222-2222-2222-222222222222',
          subscriptionId: '11111111-1111-1111-1111-111111111111',
          contractRef: '11111111-1111-1111-1111-111111111111',
          channel: 'account',
          status: 'refunded',
          receivedAt: '2026-11-29T10:15:30Z',
          compensationAmount: 0,
          refundAmount: 67.63,
          currency: 'EUR',
          refundDueBy: '2026-12-13T10:15:30Z',
          ackSentAt: '2026-11-29T10:15:31Z',
          alreadyReceived: false,
        },
      },
    ).as('withdraw');
    mountPanel(subscription());

    dc('billing-subscription-withdraw').click();
    cy.wait('@preview');
    dc('billing-withdraw-confirm').click();

    cy.wait('@withdraw').its('request.body').should('deep.equal', { confirm: true });
    dc('billing-withdraw-receipt').should('be.visible');
    dc('billing-withdraw-receipt-received-at').invoke('text').should('match', /\d{1,2}[:.]\d{2}/);
    dc('billing-withdraw-receipt-refund').should('contain.text', '67.63');
    dc('billing-withdraw-receipt-ref').should('have.text', '11111111-1111-1111-1111-111111111111');
    dc('billing-withdraw-receipt-status').should('have.text', t('en', 'billing.withdraw.statuses.refunded'));
  });

  it('an ineligible contract shows why and offers no confirm button', () => {
    cy.intercept({ method: 'GET', pathname: PREVIEW }, { body: preview({ canWithdraw: false, ineligibleCode: 'withdrawal-period-over' }) }).as('preview');
    mountPanel(subscription());

    dc('billing-subscription-withdraw').click();
    cy.wait('@preview');

    dc('billing-withdraw-ineligible').should('be.visible');
    dc('billing-withdraw-confirm').should('be.disabled');
  });
});

describe('Subscription panel: a free trial', () => {
  it('a trialing auto-renew subscription shows the trial end, the trial note and offers cancel (no charge yet)', () => {
    mountPanel(subscription({ status: 'trialing', trialEndsAt: '2026-12-20T12:00:00Z', renewsAt: '2026-12-20T12:00:00Z', canWithdraw: true }));

    dc('billing-subscription-trial-ends').should('contain.text', '2026');
    dc('billing-subscription-trial-note').should('have.text', t('en', 'billing.subscription.trialNote'));
    dc('billing-subscription-cancel').should('be.visible');
  });

  it('a trialing prepaid year shows the prepaid trial note', () => {
    mountPanel(subscription({ status: 'trialing', renewalMode: 'prepaid', trialEndsAt: '2026-12-20T12:00:00Z', canCancel: false }));

    dc('billing-subscription-trial-note').should('have.text', t('en', 'billing.subscription.trialNotePrepaid'));
    dc('billing-subscription-cancel').should('not.exist');
  });

  it('cancelling during the trial uses the trial wording in its confirmation', () => {
    mountPanel(subscription({ status: 'trialing', trialEndsAt: '2099-12-20T12:00:00Z' }));

    dc('billing-subscription-cancel').click();

    dc('billing-subscription-cancel-dialog').should('be.visible').and('contain.text', t('en', 'billing.subscription.cancelBodyTrial', { date: formatDate('en', '2099-12-20T12:00:00Z') }));
  });

  it('an active (non-trial) subscription shows no trial rows', () => {
    mountPanel(subscription());

    dc('billing-subscription-trial-ends').should('not.exist');
    dc('billing-subscription-trial-note').should('not.exist');
  });
});

describe('Subscription panel: an organization\'s Business subscription', () => {
  it('shows the kitchens and the managed note, and hides cancel, resume and withdraw', () => {
    mountPanel(
      subscription({
        organizationId: '99999999-9999-9999-9999-999999999999',
        tier: 'business',
        plan: 'businessMonthly',
        period: 'monthly',
        quantity: 3,
        canCancel: true,
        canResume: true,
        canWithdraw: true,
      }),
    );

    dc('billing-subscription-kitchens').should('have.text', '3');
    dc('billing-subscription-managed-note').should('have.text', t('en', 'billing.subscription.managedNote'));
    dc('billing-subscription-cancel').should('not.exist');
    dc('billing-subscription-resume').should('not.exist');
    dc('billing-subscription-withdraw').should('not.exist');
    dc('billing-subscription-trial-note').should('not.exist');
  });
});

describe('Subscription panel: the end date of a closed subscription', () => {
  ['ended', 'withdrawn'].forEach((status) => {
    it(`${status} with endsAt: "Ended on" shows endsAt, never the old period end`, () => {
      mountPanel(subscription({ status, endsAt: '2026-12-05T10:00:00Z', canceledAt: '2026-12-01T10:00:00Z', currentPeriodEnd: '2027-11-28T10:00:00Z', canCancel: false, canWithdraw: false }));

      cy.contains('dt', t('en', 'billing.subscription.endedOn')).should('exist');
      dc('billing-subscription-ends').should('contain.text', '2026').and('not.contain.text', '2027');
      cy.contains('dt', t('en', 'billing.subscription.endsOn')).should('not.exist');
    });

    it(`${status} without endsAt falls back to canceledAt`, () => {
      mountPanel(subscription({ status, endsAt: null, canceledAt: '2026-12-02T10:00:00Z', currentPeriodEnd: '2027-11-28T10:00:00Z', canCancel: false, canWithdraw: false }));

      cy.contains('dt', t('en', 'billing.subscription.endedOn')).should('exist');
      dc('billing-subscription-ends').should('contain.text', '2026').and('not.contain.text', '2027');
    });

    it(`${status} with no dates at all shows no end row`, () => {
      mountPanel(subscription({ status, endsAt: null, canceledAt: null, currentPeriodEnd: '2027-11-28T10:00:00Z', canCancel: false, canWithdraw: false }));

      dc('billing-subscription').should('be.visible');
      dc('billing-subscription-ends').should('not.exist');
    });
  });

  it('an active subscription is unchanged: no end row', () => {
    mountPanel(subscription());

    dc('billing-subscription').should('be.visible');
    dc('billing-subscription-ends').should('not.exist');
  });

  it('a cancelled subscription still says "Access until" with the period end', () => {
    mountPanel(subscription({ status: 'cancelAtPeriodEnd', canCancel: false, canResume: true }));

    cy.contains('dt', t('en', 'billing.subscription.endsOn')).should('exist');
    dc('billing-subscription-ends').should('contain.text', '2027');
  });
});

describe('Subscription panel: a failed payment', () => {
  const FAILED_AT = '2026-12-14T10:00:00Z';
  const failed = (over: Record<string, unknown> = {}) =>
    mountPanel(subscription({ paymentFailedAt: FAILED_AT, payInvoiceUrl: 'https://pay.example.test/invoice/in_1', ...over }));

  it('says which plan failed and when, with an external link to the open invoice', () => {
    failed();

    dc('billing-subscription-payment-failed')
      .should('be.visible')
      .and('contain.text', t('en', 'billing.subscription.paymentFailed', { plan: t('en', 'plans.proYearly.title'), date: formatDate('en', FAILED_AT) }));
    dc('billing-subscription-pay-invoice')
      .should('have.attr', 'href', 'https://pay.example.test/invoice/in_1')
      .and('have.attr', 'target', '_blank')
      .and('have.attr', 'rel', 'noopener noreferrer')
      .and('have.text', t('en', 'billing.subscription.payInvoice'));
  });

  [null, undefined, 'http://pay.example.test/invoice/in_1', 'javascript:alert(1)'].forEach((url) => {
    it(`${String(url)} as the pay URL: the message stays, no link`, () => {
      failed({ payInvoiceUrl: url });

      dc('billing-subscription-payment-failed').should('be.visible');
      dc('billing-subscription-pay-invoice').should('not.exist');
    });
  });

  it('paymentFailedAt null: nothing is shown', () => {
    failed({ paymentFailedAt: null, payInvoiceUrl: null });

    dc('billing-subscription-details').should('be.visible');
    dc('billing-subscription-payment-failed').should('not.exist');
    dc('billing-subscription-pay-invoice').should('not.exist');
  });

  it('a Premium plan is named in the message', () => {
    failed({ plan: 'premiumMonthly', tier: 'premium', period: 'monthly' });

    dc('billing-subscription-payment-failed').should('contain.text', t('en', 'plans.premiumMonthly.title'));
  });
});

const TRIAL_END = '2099-03-10T12:00:00Z';
const YEAR_END = '2100-03-10T12:00:00Z';
const PAST = '2020-03-10T12:00:00Z';

/** A prepaid year: no automatic renewal, nothing to cancel. */
const prepaid = (over: Record<string, unknown>) =>
  subscription({ renewalMode: 'prepaid', paymentMethod: 'mobilePay', renewsAt: null, canCancel: false, canResume: false, currentPeriodStart: TRIAL_END, currentPeriodEnd: YEAR_END, ...over });

const PANEL_STATES = {
  paidTrial: prepaid({ status: 'active', trialEndsAt: TRIAL_END }),
  unpaidTrial: prepaid({ status: 'trialing', trialEndsAt: TRIAL_END, currentPeriodEnd: TRIAL_END }),
  paymentFailed: subscription({ status: 'active', trialEndsAt: PAST, currentPeriodEnd: PAST, renewsAt: null, paymentFailedAt: '2020-03-10T12:00:00Z', payInvoiceUrl: 'https://pay.example.test/invoice/in_1' }),
  ended: prepaid({ status: 'ended', trialEndsAt: PAST, endsAt: PAST, canWithdraw: false }),
};

describe('Subscription panel: a prepaid year paid during its free trial', () => {
  it('is Active, shows when the trial ends and until when the paid year runs, and the note says the payment arrived', () => {
    mountPanel(PANEL_STATES.paidTrial);

    dc('billing-subscription-status').should('have.text', t('en', 'billing.subscription.statuses.active'));
    dc('billing-subscription-trial-ends').should('have.text', formatDate('en', TRIAL_END));
    cy.contains('dt', t('en', 'billing.subscription.paidYearEnds')).should('exist');
    dc('billing-subscription-ends').should('have.text', formatDate('en', YEAR_END));
    dc('billing-subscription-paid-trial-note').should('have.text', t('en', 'billing.subscription.paidTrialNote', { trialEndsAt: formatDate('en', TRIAL_END), endsAt: formatDate('en', YEAR_END) }));
    dc('billing-subscription-trial-note').should('not.exist');
  });

  it('after the trial ended: an ordinary active prepaid year, without trial rows or note', () => {
    mountPanel(prepaid({ status: 'active', trialEndsAt: PAST }));

    dc('billing-subscription-status').should('have.text', t('en', 'billing.subscription.statuses.active'));
    dc('billing-subscription-trial-ends').should('not.exist');
    dc('billing-subscription-paid-trial-note').should('not.exist');
    dc('billing-subscription-ends').should('not.exist');
  });

  it('a card trial is not a "paid trial"', () => {
    mountPanel(subscription({ status: 'active', trialEndsAt: TRIAL_END }));

    dc('billing-subscription-status').should('be.visible'); // rendered, so the absences below mean something
    dc('billing-subscription-paid-trial-note').should('not.exist');
    dc('billing-subscription-trial-ends').should('not.exist');
  });

  it('unpaid: "Free trial" with the note that the pay link is in the confirmation e-mail', () => {
    mountPanel(PANEL_STATES.unpaidTrial);

    dc('billing-subscription-status').should('have.text', t('en', 'billing.subscription.statuses.trialing'));
    dc('billing-subscription-trial-note').should('have.text', t('en', 'billing.subscription.trialNotePrepaid'));
    dc('billing-subscription-paid-trial-note').should('not.exist');
  });
});

describe('Subscription panel: no "Free trial" after the trial', () => {
  it('a failed first charge: Active with the payment notice, no trial rows, and cancelling promises no past date', () => {
    mountPanel(PANEL_STATES.paymentFailed);

    dc('billing-subscription-status').should('have.text', t('en', 'billing.subscription.statuses.active'));
    dc('billing-subscription').should('not.contain.text', t('en', 'billing.subscription.statuses.trialing'));
    dc('billing-subscription-payment-failed').should('be.visible');
    dc('billing-subscription-trial-ends').should('not.exist');
    dc('billing-subscription-trial-note').should('not.exist');

    dc('billing-subscription-cancel').click();
    dc('billing-subscription-cancel-dialog').should('contain.text', t('en', 'billing.subscription.cancelBodyNoDate')).and('not.contain.text', '2020');
  });

  it('an unpaid prepaid trial that ran out: Ended, with the end date and no trial wording', () => {
    mountPanel(PANEL_STATES.ended);

    dc('billing-subscription-status').should('have.text', t('en', 'billing.subscription.statuses.ended'));
    cy.contains('dt', t('en', 'billing.subscription.endedOn')).should('exist');
    dc('billing-subscription-trial-ends').should('not.exist');
    dc('billing-subscription-trial-note').should('not.exist');
    dc('billing-subscription-paid-trial-note').should('not.exist');
  });
});

describe('Subscription panel: the new states on the screen', () => {
  for (const [name, sub] of Object.entries(PANEL_STATES)) {
    for (const lang of LANGS) {
      it(`${name} /${lang}: no sideways scrolling at desktop and 390 px`, () => {
        cy.viewport(1280, 900);
        mountPanel(sub, lang);
        dc('billing-subscription-status').should('be.visible');
        dc('billing-subscription').should('not.contain.text', 'г..');
        assertNoPageScroll();
        shot(`panel-${name}-${lang}-desktop`);
        cy.viewport(390, 844);
        assertNoPageScroll();
        shot(`panel-${name}-${lang}-mobile`);
      });
    }
  }
});

describe('Subscription panel: the details list on a narrow screen', () => {
  // The panel where it lives, on the account page's Plan tab, which pads it further. The Bulgarian labels are long; the
  // value column must stay wide enough for a date to be read on one line and for words not to be cut in two.
  it('/bg account page at 390 px: the trial end date is not broken over two lines', () => {
    cy.viewport(390, 844);
    stubPlans(PLANS);
    stubProviders([]);
    stubSubscriptionAnswers({ subscription: PANEL_STATES.paidTrial as never });
    mountConnected('bg', createElement(AccountPage), { user: USER, route: { path: '/:lang/account', entry: '/bg/account?tab=plan' } });

    dc('billing-subscription-trial-ends').should('be.visible');
    cy.document().then((doc) => doc.fonts.ready);
    dc('billing-subscription').scrollIntoView();
    shot('account-plan-paidTrial-bg-mobile');
    dc('billing-subscription-trial-ends').should(($value) => {
      expect(lineBoxCount($value[0] as HTMLElement), 'lines of the date').to.equal(1);
    });
  });
});

describe('Withdraw receipt: the details list on a narrow screen', () => {
  it('/bg at 390 px: the time of receipt is not broken over two lines', () => {
    cy.viewport(390, 844);
    cy.intercept({ method: 'GET', pathname: PREVIEW }, { body: { canWithdraw: true, alreadyWithdrawn: false, noPayment: false, paidGross: 67.63, compensation: 0, refundAmount: 67.63, currency: 'EUR', compensationApplied: false } }).as('preview');
    cy.intercept({ method: 'POST', pathname: WITHDRAW }, { body: { contractRef: '11111111-1111-1111-1111-111111111111', status: 'refunded', receivedAt: '2026-11-29T10:15:30Z', refundAmount: 67.63, currency: 'EUR', refundDueBy: '2026-12-13T10:15:30Z', alreadyReceived: false } }).as('withdraw');
    mountPanel(subscription(), 'bg');

    dc('billing-subscription-withdraw').click();
    cy.wait('@preview');
    dc('billing-withdraw-confirm').click();
    cy.wait('@withdraw');

    dc('billing-withdraw-receipt-received-at').should('be.visible');
    cy.document().then((doc) => doc.fonts.ready);
    dc('billing-withdraw-receipt-received-at').should(($value) => {
      expect(lineBoxCount($value[0] as HTMLElement), 'lines of the time').to.equal(1);
    });
  });
});
