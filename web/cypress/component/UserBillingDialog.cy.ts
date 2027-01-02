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
