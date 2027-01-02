/// <reference types="cypress" />
// features/account/DeleteAccountSection (Security tab): the "Delete account" button and its confirm dialog. The password
// field appears only for an account that has a password (hasPassword), an empty password sends nothing, a wrong password
// and a lock-out show their own messages, Cancel sends nothing, and Admin and above never see the section. The API is
// stubbed with cy.intercept; the success path leaves the page, so it is covered by the E2E account-delete spec.
// The dialog also says what deleting means for a running personal subscription (GET /me/subscription).
import { createElement } from 'react';
import type { CurrentUserDto } from '../../src/api/generated/model/currentUserDto';
import type { MySubscriptionResponse } from '../../src/api/generated/model/mySubscriptionResponse';
import type { SubscriptionDto } from '../../src/api/generated/model/subscriptionDto';
import { paths } from '../../src/app/paths';
import { formatDate } from '../../src/ui/format';
import { DeleteAccountSection } from '../../src/features/account/DeleteAccountSection';
import { ADMIN_USER, problemResponse } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountConnected, USER } from '../support/mountConnected';

/** A Free account with a password (the normal sign-up). */
const WITH_PASSWORD: CurrentUserDto = { ...USER, hasPassword: true };
/** A social-only account: no password, so the dialog asks for none. */
const WITHOUT_PASSWORD: CurrentUserDto = { ...USER, hasPassword: false };

/** A running proMonthly that renews, past its trial, still inside the withdrawal period. */
const SUBSCRIPTION: SubscriptionDto = {
  id: 'sub-1',
  contractRef: 'FF-CONTRACT-1',
  plan: 'proMonthly',
  tier: 'pro',
  period: 'monthly',
  renewalMode: 'autoRenew',
  paymentMethod: 'card',
  status: 'active',
  contractConcludedAt: '2026-11-01T09:00:00Z',
  serviceStartsAt: '2026-11-01T09:00:00Z',
  serviceStartedAt: '2026-11-01T09:00:00Z',
  currentPeriodStart: '2026-11-01T09:00:00Z',
  currentPeriodEnd: '2026-12-01T09:00:00Z',
  renewsAt: '2026-12-01T09:00:00Z',
  endsAt: null,
  canceledAt: null,
  withdrawalDeadline: '2026-11-15T21:59:59Z',
  canWithdraw: true,
  canCancel: true,
  canResume: false,
};
const CANCELLED: Partial<SubscriptionDto> = { status: 'cancelAtPeriodEnd', renewsAt: null, canCancel: false, canResume: true };

const payment = (subscriptionId: string) => ({ id: 'pay-1', subscriptionId }) as PaymentDto;

type PaymentDto = MySubscriptionResponse['payments'][number];

interface Billing {
  subscription: SubscriptionDto | null;
  payments: PaymentDto[];
}

const NO_BILLING: Billing = { subscription: null, payments: [] };
const paidBilling = (patch: Partial<SubscriptionDto> = {}): Billing => ({
  subscription: { ...SUBSCRIPTION, ...patch },
  payments: [payment(SUBSCRIPTION.id)],
});

function mountSection(lang: Lang, user: CurrentUserDto, billing: Billing | 'fails' = NO_BILLING) {
  cy.intercept(
    { method: 'GET', pathname: '/api/v1/me/subscription' },
    billing === 'fails' ? problemResponse(500, 'server-error') : { body: { ...billing, refunds: [], checkoutEnabled: true } },
  ).as('subscription');
  mountConnected(lang, createElement(DeleteAccountSection, { user }), { user });
  cy.intercept({ method: 'DELETE', pathname: '/api/v1/me' }).as('deleteMe');
}

function openDialog() {
  dc('account-delete').click();
  dc('account-delete-dialog').should('be.visible');
}

/** Opens the dialog and waits for the subscription answer. */
function openWithSubscription() {
  openDialog();
  cy.wait('@subscription');
}

/** Typing takes long enough for the answer to be rendered, then Delete must still send the request. */
function deleteStillWorks() {
  cy.intercept({ method: 'DELETE', pathname: '/api/v1/me' }, problemResponse(400, 'wrong-password', { code: 'wrong-password' })).as('deleteMe');
  dc('account-delete-password').type('Passw0rd!-123');
  dc('account-delete-confirm').click();
  cy.wait('@deleteMe');
}

describe('Delete account section: the running subscription', () => {
  const noRenewal = (lang: Lang) => t(lang, 'account.delete.plan.noRenewal', { plan: t(lang, 'plans.proMonthly.title') });

  it('the subscription is asked for only when the dialog opens', () => {
    mountSection('en', WITH_PASSWORD, paidBilling());

    dc('account-delete').should('be.visible');
    cy.get('@subscription.all').should('have.length', 0);
    openWithSubscription();
    cy.get('@subscription.all').should('have.length', 1);
  });

  it('a company member is not asked for a subscription', () => {
    const member: CurrentUserDto = { ...WITH_PASSWORD, company: { organizationId: 'org-1', isCompanyAdmin: false, isActive: true } as CurrentUserDto['company'] };
    mountSection('en', member, paidBilling());

    openDialog();
    deleteStillWorks();
    cy.get('@subscription.all').should('have.length', 0);
    dc('account-delete-plan-notice').should('not.exist');
  });

  const silent: [string, Billing | 'fails'][] = [
    ['no subscription', NO_BILLING],
    ['a subscription that is over', paidBilling({ status: 'ended' })],
    ['a company subscription', paidBilling({ organizationId: 'org-1' })],
    ['a failed request', 'fails'],
  ];
  silent.forEach(([name, billing]) => {
    it(`${name}: no notice, and deleting still works`, () => {
      mountSection('en', WITH_PASSWORD, billing);

      openWithSubscription();
      deleteStillWorks();
      dc('account-delete-plan-notice').should('not.exist');
    });
  });

  it('a free trial shows only that it will not renew', () => {
    mountSection('en', WITH_PASSWORD, { subscription: { ...SUBSCRIPTION, status: 'trialing' }, payments: [] });

    openWithSubscription();
    dc('account-delete-plan-notice').find('p').should('have.length', 1).and('have.text', noRenewal('en'));
    dc('account-delete-plan-withdraw').should('not.exist');
    dc('account-delete-plan-reference').should('not.exist');
  });

  LANGS.forEach((lang) => {
    it(`${lang}: a paid plan that can be withdrawn shows every sentence, both links and the contract reference`, () => {
      mountSection(lang, WITH_PASSWORD, paidBilling());

      openWithSubscription();
      dc('account-delete-plan-notice')
        .should('contain.text', noRenewal(lang))
        .and('contain.text', t(lang, 'account.delete.plan.noRefund'))
        .and('contain.text', formatDate(lang, SUBSCRIPTION.withdrawalDeadline ?? ''))
        .and('not.contain.text', '<plan>');
      dc('account-delete-plan-withdraw').should('have.attr', 'href', `${paths.account(lang)}?tab=plan`);
      dc('account-delete-plan-withdraw-form').should('have.attr', 'href', `/${lang}/withdraw`);
      dc('account-delete-plan-reference').should('have.text', t(lang, 'account.delete.plan.reference', { ref: SUBSCRIPTION.contractRef }));
    });
  });

  const notRenewing: [string, Partial<SubscriptionDto>][] = [
    ['a cancelled plan', CANCELLED],
    ['a prepaid year', { renewalMode: 'prepaid', renewsAt: null, canCancel: false }],
  ];
  notRenewing.forEach(([name, patch]) => {
    it(`${name} that is paid: nothing about the renewal`, () => {
      mountSection('en', WITH_PASSWORD, paidBilling(patch));

      openWithSubscription();
      dc('account-delete-plan-notice')
        .should('contain.text', t('en', 'account.delete.plan.noRefund'))
        .and('not.contain.text', noRenewal('en'));
    });
  });

  it('payments of an earlier subscription only: no refund or withdrawal text', () => {
    mountSection('en', WITH_PASSWORD, { subscription: SUBSCRIPTION, payments: [payment('sub-earlier')] });

    openWithSubscription();
    dc('account-delete-plan-notice').find('p').should('have.length', 1).and('have.text', noRenewal('en'));
    dc('account-delete-plan-withdraw-form').should('not.exist');
  });

  const refusals: [number, string][] = [
    [502, 'payment-provider-error'],
    [503, 'billing-busy'],
  ];
  refusals.forEach(([status, code]) => {
    it(`${status} ${code}: says the subscription could not be stopped and keeps the dialog open`, () => {
      mountSection('en', WITH_PASSWORD, paidBilling());
      cy.intercept({ method: 'DELETE', pathname: '/api/v1/me' }, problemResponse(status, code, { code })).as('deleteMe');

      openWithSubscription();
      dc('account-delete-password').type('Passw0rd!-123');
      dc('account-delete-confirm').click();

      dc('account-delete-error').should('have.text', t('en', 'account.delete.errors.subscription'));
      dc('account-delete-dialog').should('be.visible');
    });
  });

  it('at 390px the confirm and cancel buttons stay reachable below the notice', () => {
    cy.viewport(390, 844);
    mountSection('fi', WITH_PASSWORD, paidBilling());
    cy.intercept({ method: 'DELETE', pathname: '/api/v1/me' }, problemResponse(400, 'wrong-password', { code: 'wrong-password' })).as('deleteMe');

    openWithSubscription();
    dc('account-delete-plan-notice').should('exist');
    dc('account-delete-password').type('Passw0rd!-123');
    dc('account-delete-confirm').scrollIntoView().should('be.visible').click();
    cy.wait('@deleteMe');
    dc('account-delete-cancel').scrollIntoView().should('be.visible').click();
    dc('account-delete-dialog').should('not.be.visible');
  });
});

describe('Delete account section', () => {
  it('the button opens the dialog with a password field; Delete stays disabled until a password is typed, and nothing is sent', () => {
    mountSection('en', WITH_PASSWORD);

    dc('account-delete-section').should('be.visible');
    dc('account-delete').should('have.text', t('en', 'account.delete.button'));
    openDialog();
    dc('account-delete-dialog').should('contain.text', t('en', 'account.delete.dialogTitle'));
    dc('account-delete-password').should('be.visible');
    dc('account-delete-confirm').should('be.disabled');
    dc('account-delete-confirm').click({ force: true });

    cy.get('@deleteMe.all').should('have.length', 0);
    dc('account-delete-dialog').should('be.visible');
  });

  it('Cancel closes the dialog and sends nothing', () => {
    mountSection('en', WITH_PASSWORD);
    openDialog();
    dc('account-delete-password').type('something');
    dc('account-delete-cancel').click();

    dc('account-delete-dialog').should('not.be.visible');
    cy.get('@deleteMe.all').should('have.length', 0);
  });

  it('a wrong password shows the wrong-password message and keeps the dialog open', () => {
    mountSection('en', WITH_PASSWORD);
    cy.intercept({ method: 'DELETE', pathname: '/api/v1/me' }, problemResponse(400, 'wrong-password', { code: 'wrong-password' })).as('deleteMe');
    openDialog();
    dc('account-delete-password').type('Wrong-passw0rd!');
    dc('account-delete-confirm').click();

    cy.wait('@deleteMe').its('request.body').should('deep.equal', { password: 'Wrong-passw0rd!' });
    dc('account-delete-password').should('have.attr', 'aria-invalid', 'true');
    dc('account-delete-dialog').should('contain.text', t('en', 'account.delete.errors.wrongPassword'));
    dc('account-delete-dialog').should('be.visible');
  });

  it('too many attempts shows the locked-out message', () => {
    mountSection('en', WITH_PASSWORD);
    cy.intercept({ method: 'DELETE', pathname: '/api/v1/me' }, problemResponse(429, 'too-many-requests', { code: 'too-many-requests' })).as('deleteMe');
    openDialog();
    dc('account-delete-password').type('Wrong-passw0rd!');
    dc('account-delete-confirm').click();

    dc('account-delete-error').should('have.text', t('en', 'account.delete.errors.lockedOut'));
  });

  it('a social-only account has no password field and sends the request with a null password', () => {
    mountSection('en', WITHOUT_PASSWORD);
    cy.intercept({ method: 'DELETE', pathname: '/api/v1/me' }, problemResponse(400, 'wrong-password', { code: 'wrong-password' })).as('deleteMe');
    openDialog();
    dc('account-delete-password').should('not.exist');
    dc('account-delete-confirm').should('be.disabled');
    dc('account-delete-loses').should('be.visible');
    dc('account-delete-word').type(t('en', 'account.delete.confirmWord'));
    dc('account-delete-confirm').click();

    cy.wait('@deleteMe').its('request.body').should('deep.equal', { password: null });
  });

  it('the dialog opens with Cancel focused (a danger dialog), and lists what is lost', () => {
    mountSection('en', WITH_PASSWORD);
    openDialog();

    dc('account-delete-cancel').should('have.focus');
    dc('account-delete-loses').should('be.visible');
  });

  it('an Admin does not see the section at all', () => {
    mountSection('en', ADMIN_USER);

    dc('account-delete-section').should('not.exist');
    dc('account-delete').should('not.exist');
  });

  LANGS.forEach((lang) => {
    it(`${lang}: the button and the dialog title follow the UI language`, () => {
      mountSection(lang, WITH_PASSWORD);

      dc('account-delete').should('have.text', t(lang, 'account.delete.button'));
      openDialog();
      dc('account-delete-dialog').should('contain.text', t(lang, 'account.delete.dialogTitle'));
      dc('account-delete-cancel').should('have.text', t(lang, 'account.delete.cancel'));
    });
  });
});
