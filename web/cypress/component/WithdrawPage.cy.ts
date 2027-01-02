// features/billing, the public withdrawal form (no sign-in): validation of the three fields, the 202 acknowledgement with the
// reference and the time of receipt, and a failure message. Stubbed network. Owner: qa-test.
import { createElement } from 'react';
import { WithdrawPage } from '../../src/features/billing/WithdrawPage';
import { problemResponse } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

const WITHDRAWALS = '/api/v1/withdrawals';
const REF = '11111111-1111-1111-1111-111111111111';

function mountForm() {
  return mountConnected('en', createElement(WithdrawPage), { route: { path: '/:lang/withdraw', entry: '/en/withdraw' } });
}

afterEach(() => {
  endSession();
});

describe('Public withdrawal form', () => {
  it('empty fields show the three validation messages and send nothing', () => {
    cy.intercept({ method: 'POST', pathname: WITHDRAWALS }, cy.spy().as('send'));
    mountForm();

    dc('billing-withdraw-submit').click();

    cy.contains(t('en', 'billing.publicWithdraw.errors.name')).should('be.visible');
    cy.contains(t('en', 'billing.publicWithdraw.errors.email')).should('be.visible');
    cy.contains(t('en', 'billing.publicWithdraw.errors.contractRef')).should('be.visible');
    cy.get('@send').should('not.have.been.called');
  });

  it('a bad e-mail is refused', () => {
    mountForm();
    dc('billing-withdraw-name').type('A Buyer');
    dc('billing-withdraw-email').type('not-an-email');
    dc('billing-withdraw-contract-ref').type(REF);

    dc('billing-withdraw-submit').click();

    cy.contains(t('en', 'billing.publicWithdraw.errors.email')).should('be.visible');
  });

  it('a valid form sends the trimmed values and shows the 202 acknowledgement with the reference and the time', () => {
    cy.intercept({ method: 'POST', pathname: WITHDRAWALS }, { statusCode: 202, body: { reference: '22222222-2222-2222-2222-222222222222', receivedAt: '2026-11-30T09:15:30Z' } }).as('send');
    mountForm();
    dc('billing-withdraw-name').type('  A Buyer ');
    dc('billing-withdraw-email').type('buyer@example.test');
    dc('billing-withdraw-contract-ref').type(REF);

    dc('billing-withdraw-submit').click();

    cy.wait('@send').its('request.body').should('include', { name: 'A Buyer', email: 'buyer@example.test', contractRef: REF });
    dc('billing-withdraw-ack').should('be.visible');
    dc('billing-withdraw-ack-reference').should('have.text', '22222222-2222-2222-2222-222222222222');
    dc('billing-withdraw-ack-received-at').invoke('text').should('match', /\d{1,2}[:.]\d{2}/);
  });

  it('a 503 billing-busy says that the subscription is still being saved, and sends once', () => {
    cy.intercept({ method: 'POST', pathname: WITHDRAWALS }, problemResponse(503, 'billing-busy', { code: 'billing-busy' })).as('send');
    mountForm();
    dc('billing-withdraw-name').type('A Buyer');
    dc('billing-withdraw-email').type('buyer@example.test');
    dc('billing-withdraw-contract-ref').type(REF);

    dc('billing-withdraw-submit').click();
    cy.wait('@send');

    dc('billing-withdraw-form-error').should('contain.text', t('en', 'billing.errors.billing-busy'));
    cy.get('@send.all').should('have.length', 1);
  });

  it('a Turnstile failure shows an error message', () => {
    cy.intercept({ method: 'POST', pathname: WITHDRAWALS }, problemResponse(400, 'turnstile-failed')).as('send');
    mountForm();
    dc('billing-withdraw-name').type('A Buyer');
    dc('billing-withdraw-email').type('buyer@example.test');
    dc('billing-withdraw-contract-ref').type('ref-1');

    dc('billing-withdraw-submit').click();
    cy.wait('@send');

    dc('billing-withdraw-form-error').should('be.visible');
  });
});
