// features/admin, the user billing dialog's refund form: an empty amount is sent as null (the whole remaining amount), a
// filled amount as a number, a reason is required, and a 409 refund-exceeds-remaining shows the remaining amount.
// Stubbed network. Owner: qa-test.
import { createElement } from 'react';
import { UserBillingDialog } from '../../src/features/admin/UserBillingDialog';
import { ADMIN_USER, adminRow, problemResponse } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

const USER_ID = '33333333-3333-3333-3333-333333333333';
const PAYMENT_ID = '44444444-4444-4444-4444-444444444444';
const REFUNDS = `/api/v1/admin/users/${USER_ID}/refunds`;

const BILLING = {
  userId: USER_ID,
  hasCurrentSubscription: true,
  subscriptions: [],
  payments: [
    {
      payment: {
        id: PAYMENT_ID,
        subscriptionId: '55555555-5555-5555-5555-555555555555',
        paidAt: '2026-11-28T10:00:00Z',
        periodStart: '2026-11-28T10:00:00Z',
        periodEnd: '2027-11-28T10:00:00Z',
        amountNet: 53.89,
        vat: 13.74,
        amountGross: 67.63,
        currency: 'EUR',
        refundedAmount: 0,
        isInitial: true,
      },
      providerInvoiceId: null,
      providerPaymentRef: 'pi_1',
      remaining: 67.63,
    },
  ],
  refunds: [],
  consents: [],
  withdrawals: [],
};

function mountDialog() {
  cy.intercept({ method: 'GET', pathname: `/api/v1/admin/users/${USER_ID}/billing` }, { body: BILLING }).as('billing');
  mountConnected('en', createElement(UserBillingDialog, { user: adminRow({ id: USER_ID }), onClose: () => undefined }), { user: ADMIN_USER });
  cy.wait('@billing');
}

afterEach(() => {
  endSession();
});

describe('Admin billing dialog: the refund form', () => {
  it('an empty amount is sent as null', () => {
    cy.intercept({ method: 'POST', pathname: REFUNDS }, { statusCode: 201, body: { id: 'r1', status: 'pending' } }).as('refund');
    mountDialog();

    dc('admin-billing-refund-reason').type('Goodwill.');
    dc('admin-billing-refund-submit').click();

    cy.wait('@refund').its('request.body').should('deep.include', { paymentId: PAYMENT_ID, amount: null, reason: 'Goodwill.', endAccess: false });
  });

  it('a filled amount is sent as a number', () => {
    cy.intercept({ method: 'POST', pathname: REFUNDS }, { statusCode: 201, body: { id: 'r1', status: 'pending' } }).as('refund');
    mountDialog();

    dc('admin-billing-refund-amount').type('5,50');
    dc('admin-billing-refund-reason').type('Defect.');
    dc('admin-billing-refund-submit').click();

    cy.wait('@refund').its('request.body.amount').should('eq', 5.5);
  });

  it('without a reason nothing is sent', () => {
    cy.intercept({ method: 'POST', pathname: REFUNDS }, cy.spy().as('refund'));
    mountDialog();

    dc('admin-billing-refund-submit').click();

    dc('admin-billing-refund-error').scrollIntoView().should('be.visible');
    cy.get('@refund').should('not.have.been.called');
  });

  it('a 503 billing-busy says that the subscription is still being saved, and sends once', () => {
    cy.intercept({ method: 'POST', pathname: REFUNDS }, problemResponse(503, 'billing-busy', { code: 'billing-busy' })).as('refund');
    mountDialog();

    dc('admin-billing-refund-reason').type('Goodwill.');
    dc('admin-billing-refund-submit').click();
    cy.wait('@refund');

    dc('admin-billing-refund-error').scrollIntoView().should('contain.text', t('en', 'billing.errors.billing-busy'));
    cy.get('@refund.all').should('have.length', 1);
  });

  it('a 409 refund-exceeds-remaining shows the remaining amount', () => {
    cy.intercept({ method: 'POST', pathname: REFUNDS }, problemResponse(409, 'conflict', { code: 'refund-exceeds-remaining', remaining: 12.34 })).as('refund');
    mountDialog();

    dc('admin-billing-refund-amount').type('50');
    dc('admin-billing-refund-reason').type('Too much.');
    dc('admin-billing-refund-submit').click();
    cy.wait('@refund');

    dc('admin-billing-refund-error').scrollIntoView().should('contain.text', '12.34').and('be.visible');
  });
});

// A refund the provider (or the browser) got no answer for can be sent again: the same body with the same requestId.
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

type Billing = typeof BILLING | (Omit<typeof BILLING, 'refunds'> & { refunds: unknown[] });

const withRemaining = (remaining: number, refunds: unknown[] = []): Billing => ({
  ...BILLING,
  payments: [{ ...BILLING.payments[0]!, remaining }],
  refunds,
});

function adminRefund(patch: { status?: string; initiatedBy?: string | null; providerRefundId?: string | null } = {}) {
  return {
    refund: {
      id: '66666666-6666-6666-6666-666666666666',
      paymentId: PAYMENT_ID,
      kind: 'goodwill',
      amount: 67.63,
      currency: 'EUR',
      status: patch.status ?? 'pending',
      createdAt: '2026-11-29T10:00:00Z',
      completedAt: null,
    },
    reason: 'Goodwill.',
    initiatedBy: patch.initiatedBy === undefined ? ADMIN_USER.id : patch.initiatedBy,
    providerRefundId: patch.providerRefundId ?? null,
  };
}

const CREATED = { statusCode: 201, body: { id: 'r1', status: 'pending' } };
const NO_ANSWER = {
  '502': problemResponse(502, 'payment-provider-error', { code: 'payment-provider-error' }),
  network: { forceNetworkError: true },
} as const;

/** The billing data changes after the first load, as it does after a refund that reserved the money. */
function mountWithBilling(first: Billing, later: Billing | { statusCode: number } = first, lang: 'en' | 'bg' | 'fi' = 'en') {
  let loads = 0;
  cy.intercept({ method: 'GET', pathname: `/api/v1/admin/users/${USER_ID}/billing` }, (request) => {
    loads += 1;
    const data = loads === 1 ? first : later;
    request.reply('statusCode' in data ? data : { body: data });
  }).as('billing');
  mountConnected(lang, createElement(UserBillingDialog, { user: adminRow({ id: USER_ID }), onClose: () => undefined }), { user: ADMIN_USER });
  cy.wait('@billing');
}

/** Answers the refund posts one after the other (the last answer repeats) and collects their bodies. */
function stubRefunds(answers: object[]): Record<string, unknown>[] {
  const bodies: Record<string, unknown>[] = [];
  cy.intercept({ method: 'POST', pathname: REFUNDS }, (request) => {
    bodies.push(request.body as Record<string, unknown>);
    request.reply(answers[Math.min(bodies.length, answers.length) - 1]!);
  }).as('refund');
  return bodies;
}

const submit = () => {
  dc('admin-billing-refund-submit').click();
  cy.wait('@refund');
};

function fill(amount = '') {
  if (amount !== '') dc('admin-billing-refund-amount').type(amount);
  dc('admin-billing-refund-reason').type('Goodwill.');
}

describe('Admin billing dialog: a refund without an answer', () => {
  for (const failure of ['502', 'network'] as const) {
    it(`after a ${failure} it says so, keeps the form and sends the same body and requestId again`, () => {
      // One answer for every post until it is switched: after a network error the browser may send a post again by itself.
      const bodies: Record<string, unknown>[] = [];
      let answer: object = NO_ANSWER[failure];
      cy.intercept({ method: 'POST', pathname: REFUNDS }, (request) => {
        bodies.push(request.body as Record<string, unknown>);
        request.reply(answer);
      }).as('refund');
      mountWithBilling(BILLING, withRemaining(0, [adminRefund()]));
      fill();
      dc('admin-billing-refund-end-access-label').click();

      submit();

      dc('admin-billing-refund-error').should('have.text', t('en', 'admin.billing.errors.unanswered'));
      cy.wait('@billing');
      // The refreshed data has nothing left of the payment: the repeat must still be possible.
      dc('admin-billing-payment').should('contain.text', '0.00');
      dc('admin-billing-refund-payment').should('have.value', PAYMENT_ID);
      dc('admin-billing-refund-reason').should('have.value', 'Goodwill.');
      dc('admin-billing-refund-end-access').should('be.checked');

      let first = 0;
      cy.then(() => {
        first = bodies.length;
        answer = CREATED;
      });
      dc('admin-billing-refund-submit').click();

      dc('admin-billing-refund-toast').should('be.visible');
      cy.then(() => {
        expect(bodies.length, 'a second send').to.be.greaterThan(first);
        expect(bodies[0]!.requestId).to.match(UUID);
        for (const body of bodies) expect(body).to.deep.equal(bodies[0]);
        expect(bodies[0]).to.include({ paymentId: PAYMENT_ID, amount: null, reason: 'Goodwill.', endAccess: true });
      });
    });
  }

  it('a changed amount after a failure is a new refund with a new requestId', () => {
    const bodies = stubRefunds([NO_ANSWER['502']]);
    mountWithBilling(BILLING);
    fill('5');
    submit();

    dc('admin-billing-refund-amount').clear();
    dc('admin-billing-refund-amount').type('6');
    submit();

    cy.then(() => {
      expect(bodies.map((b) => b.amount)).to.deep.equal([5, 6]);
      expect(bodies[1]!.requestId).to.match(UUID).and.not.equal(bodies[0]!.requestId);
    });
  });

  it('after a success the same input is a new refund with a new requestId', () => {
    const bodies = stubRefunds([CREATED]);
    mountWithBilling(BILLING);
    fill('5');
    submit();
    dc('admin-billing-refund-reason').should('have.value', '');

    dc('admin-billing-refund-amount').should('have.value', '');
    fill('5');
    submit();

    cy.then(() => {
      expect(bodies).to.have.length(2);
      expect(bodies[1]!.requestId).to.match(UUID).and.not.equal(bodies[0]!.requestId);
    });
  });

  it('a failed refresh after a failed refund keeps the form and what was typed', () => {
    stubRefunds([NO_ANSWER['502']]);
    mountWithBilling(BILLING, { statusCode: 500 });
    fill('5');

    submit();
    cy.wait('@billing').its('response.statusCode').should('eq', 500);

    dc('admin-billing-refund-error').should('have.text', t('en', 'admin.billing.errors.unanswered'));
    // The button is usable again only after the mutation and its refresh are through.
    dc('admin-billing-refund-amount').should('have.value', '5');
    dc('admin-billing-refund-reason').should('have.value', 'Goodwill.');
    dc('admin-billing-error').should('not.exist');
    submit();
    cy.get('@refund.all').should('have.length', 2);
  });

  it('a reopened dialog offers a fully reserved payment while its refund has no answer', () => {
    const bodies = stubRefunds([CREATED]);
    mountWithBilling(withRemaining(0, [adminRefund()]));

    dc('admin-billing-refund-payment').should('have.value', PAYMENT_ID);
    fill();
    submit();

    cy.then(() => expect(bodies[0]).to.include({ paymentId: PAYMENT_ID, amount: null }));
  });

  const ANSWERED = {
    'with a provider id': adminRefund({ providerRefundId: 're_1' }),
    succeeded: adminRefund({ status: 'succeeded', providerRefundId: 're_1' }),
    failed: adminRefund({ status: 'failed' }),
    'not made by an admin': adminRefund({ initiatedBy: null }),
  };
  for (const [name, row] of Object.entries(ANSWERED)) {
    it(`does not offer a payment with nothing left and a refund ${name}`, () => {
      mountWithBilling(withRemaining(0, [row]));

      dc('admin-billing-refund-none').should('exist');
      dc('admin-billing-refund-payment').should('not.exist');
    });
  }

  for (const lang of ['bg', 'fi'] as const) {
    it(`says in ${lang} that the refund may or may not have been made`, () => {
      stubRefunds([NO_ANSWER['502']]);
      mountWithBilling(BILLING, BILLING, lang);
      fill();

      submit();

      dc('admin-billing-refund-error').should('have.text', t(lang, 'admin.billing.errors.unanswered'));
    });
  }
});
