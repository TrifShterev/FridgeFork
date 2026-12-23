/// <reference types="cypress" />
// Account → Plan, the self-service downgrade: a Pro member cancels to Free, a Premium member can also switch to Pro. Both
// go through a confirmation dialog first; dismissing sends nothing; confirming sends PUT /me/plan with the plan, then the
// token is refreshed so the new level applies. A refusal (plan-not-applicable) keeps the page and says why. The role
// shown comes from roleLevel. The dialog's text depends on GET /me/subscription, so it opens only once that is known: a
// click before then waits for it (or retries a failed load). Network is stubbed; no API runs.
import { QueryClient } from '@tanstack/react-query';
import { createElement } from 'react';
import { getGetMySubscriptionQueryKey } from '../../src/api/generated/endpoints/billing/billing';
import { AccountPage } from '../../src/features/account/AccountPage';
import {
  CANCELLED_PREMIUM_SUBSCRIPTION,
  heldReply as held,
  PLANS,
  PREMIUM_SUBSCRIPTION,
  PREMIUM_USER,
  PRO_SUBSCRIPTION,
  PRO_USER,
  problemResponse,
  sessionOf,
  stubPlans,
  stubProviders,
  stubSubscriptionAnswers as stubSubscription,
  type SubscriptionAnswer as Answer,
} from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected, USER } from '../support/mountConnected';
import type { CurrentUserDto } from '../../src/api/generated/model/currentUserDto';

const PLAN_URL = '/api/v1/me/plan';
const FREE_AFTER: CurrentUserDto = { ...USER, id: PRO_USER.id, roles: ['User'], roleLevel: 'user', proExpiresAt: null };

interface PlanOptions {
  lang?: Lang;
  /** The GET /me/subscription answers; no subscription by default. */
  answers?: Answer[];
}

function mountPlan(user: CurrentUserDto, { lang = 'en', answers = [{ subscription: null }] }: PlanOptions = {}) {
  const gets = stubSubscription(...answers);
  const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 60_000 }, mutations: { retry: false } } });
  stubPlans(PLANS);
  stubProviders([]);
  cy.intercept({ method: 'POST', pathname: '/api/v1/auth/refresh' }, { body: sessionOf(FREE_AFTER) }).as('refresh');
  mountConnected(lang, createElement(AccountPage), { user, client, route: { path: '/:lang/account', entry: `/${lang}/account?tab=plan` } });
  return { gets, client };
}

const sent = (gets: { count: number }, count: number) =>
  cy.wrap(gets, { log: false }).should((seen) => expect(seen.count, 'GET /me/subscription count').to.equal(count));

/** The failed load has reached the app: a click from now on is a new attempt, not one joining the first GET. */
const loadFailed = (client: QueryClient) =>
  cy.wrap(null, { log: false }).should(() => {
    const state = client.getQueryState(getGetMySubscriptionQueryKey());
    expect([state?.status, state?.fetchStatus]).to.deep.equal(['error', 'idle']);
  });

/** Records every text the downgrade dialog ever shows, so a text that only flashed is caught too. */
function watchDialog() {
  const texts: string[] = [];
  cy.document().then((doc) => {
    new MutationObserver(() => {
      const text = doc.querySelector('[data-cy="account-plan-downgrade-dialog"]')?.textContent;
      if (text) texts.push(text);
    }).observe(doc.body, { subtree: true, childList: true, characterData: true });
  });
  return texts;
}

/** The dialog element stays in the page while closed; closed, it is not shown and has no content. */
const noDialog = () => dc('account-plan-downgrade-dialog').should('not.be.visible').and('have.text', '');

afterEach(() => {
  endSession();
});

describe('Account Plan: which downgrades a role may take', () => {
  it('a Pro member sees Cancel plan only, not Switch to Pro', () => {
    mountPlan(PRO_USER);

    dc('account-plan-cancel').should('be.visible').and('have.text', t('en', 'account.plan.downgrade.cancelCta'));
    dc('account-plan-switch-pro').should('not.exist');
  });

  it('a Premium member sees both Switch to Pro and Cancel plan', () => {
    mountPlan(PREMIUM_USER);

    dc('account-plan-switch-pro').should('be.visible').and('have.text', t('en', 'account.plan.downgrade.switchCta'));
    dc('account-plan-cancel').should('be.visible');
  });

  it('a Free account has neither (nothing to downgrade)', () => {
    mountPlan(USER);

    dc('account-plan-cancel').should('not.exist');
    dc('account-plan-switch-pro').should('not.exist');
  });

  it('staff have no plan to downgrade', () => {
    mountPlan({ ...PREMIUM_USER, roleLevel: 'admin', roles: ['User', 'Pro', 'Admin'] });

    dc('account-plan-cancel').should('not.exist');
  });
});

describe('Account Plan: the confirmation dialog', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: Cancel plan asks first, with the title for a cancel`, () => {
      mountPlan(PRO_USER, { lang });

      dc('account-plan-cancel').click();

      dc('account-plan-downgrade-dialog').should('be.visible').and('contain.text', t(lang, 'account.plan.downgrade.titleFree'));
      dc('account-plan-downgrade-dialog').should('contain.text', t(lang, 'account.plan.downgrade.body'));
    });
  });

  it('Switch to Pro asks first, with the title for a move to Pro', () => {
    mountPlan(PREMIUM_USER);

    dc('account-plan-switch-pro').click();

    dc('account-plan-downgrade-dialog').should('be.visible').and('contain.text', t('en', 'account.plan.downgrade.titlePro'));
  });

  it('keep (dismiss) closes the dialog and sends nothing', () => {
    cy.intercept({ method: 'PUT', pathname: PLAN_URL }, { statusCode: 204 }).as('downgrade');
    mountPlan(PRO_USER);

    dc('account-plan-cancel').click();
    dc('account-plan-downgrade-dismiss').click();

    // The native dialog stays in the DOM when closed; it is no longer shown.
    dc('account-plan-downgrade-dialog').should('not.be.visible');
    cy.get('@downgrade.all').should('have.length', 0);
    dc('account-plan-cancel').should('be.visible');
  });
});

describe('Account Plan: confirming a downgrade', () => {
  it('Cancel plan sends {plan:"free"}, refreshes the token and says it is done', () => {
    cy.intercept({ method: 'PUT', pathname: PLAN_URL }, { statusCode: 204 }).as('downgrade');
    mountPlan(PRO_USER);

    dc('account-plan-cancel').click();
    dc('account-plan-downgrade-confirm').click();

    cy.wait('@downgrade').its('request.body').should('deep.equal', { plan: 'free' });
    cy.wait('@refresh');
    dc('account-plan-toast').should('contain.text', t('en', 'account.plan.downgrade.doneFree'));
  });

  it('Switch to Pro sends {plan:"pro"} and says it is done', () => {
    cy.intercept({ method: 'PUT', pathname: PLAN_URL }, { statusCode: 204 }).as('downgrade');
    mountPlan(PREMIUM_USER);

    dc('account-plan-switch-pro').click();
    dc('account-plan-downgrade-confirm').click();

    cy.wait('@downgrade').its('request.body').should('deep.equal', { plan: 'pro' });
    dc('account-plan-toast').should('contain.text', t('en', 'account.plan.downgrade.donePro'));
  });

  // A subscriber keeps the plan to the end of the paid period, so the toast must not say the plan has changed already.
  it('a Pro subscriber who cancels reads that the renewal is canceled, not that they are Free now', () => {
    cy.intercept({ method: 'PUT', pathname: PLAN_URL }, { statusCode: 204 }).as('downgrade');
    mountPlan(PRO_USER, { answers: [{ subscription: PRO_SUBSCRIPTION }] });

    dc('account-plan-cancel').click();
    dc('account-plan-downgrade-confirm').click();

    cy.wait('@downgrade').its('request.body').should('deep.equal', { plan: 'free' });
    dc('account-plan-toast')
      .should('contain.text', t('en', 'billing.subscription.cancelDone'))
      .and('not.contain.text', t('en', 'account.plan.downgrade.doneFree'));
  });

  it('a Premium subscriber who switches to Pro reads that it happens at the renewal, not that they are on Pro now', () => {
    cy.intercept({ method: 'PUT', pathname: PLAN_URL }, { statusCode: 204 }).as('downgrade');
    mountPlan(PREMIUM_USER, { answers: [{ subscription: PREMIUM_SUBSCRIPTION }] });

    dc('account-plan-switch-pro').click();
    dc('account-plan-downgrade-confirm').click();

    cy.wait('@downgrade').its('request.body').should('deep.equal', { plan: 'pro' });
    dc('account-plan-toast')
      .should('contain.text', t('en', 'account.plan.downgrade.doneSubscriberPro'))
      .and('not.contain.text', t('en', 'account.plan.downgrade.donePro'));
  });

  it('the toast follows what was true at the confirm, also when the subscription reads differently after the PUT', () => {
    const reply = held();
    cy.intercept({ method: 'PUT', pathname: PLAN_URL }, (req) => reply.after.then(() => req.reply({ statusCode: 204 }))).as('downgrade');
    const { gets, client } = mountPlan(PRO_USER, { answers: [{ subscription: PRO_SUBSCRIPTION }, { subscription: null }] });

    dc('account-plan-cancel').click();
    dc('account-plan-downgrade-confirm').click();
    dc('account-plan-downgrade-confirm').should('have.attr', 'aria-busy', 'true');
    // The PUT is with the server: the subscription is read again and the page takes the new answer before the PUT's reply.
    cy.then(() => client.invalidateQueries({ queryKey: getGetMySubscriptionQueryKey() }));
    sent(gets, 2);
    dc('account-plan-downgrade-dialog').should('contain.text', t('en', 'account.plan.downgrade.body'));
    reply.release();

    dc('account-plan-toast')
      .should('contain.text', t('en', 'billing.subscription.cancelDone'))
      .and('not.contain.text', t('en', 'account.plan.downgrade.doneFree'));
  });

  it('a refusal (plan-not-applicable) keeps the page and shows why', () => {
    cy.intercept(
      { method: 'PUT', pathname: PLAN_URL },
      problemResponse(403, 'forbidden', { code: 'plan-not-applicable' }),
    ).as('downgrade');
    mountPlan(PRO_USER);

    dc('account-plan-cancel').click();
    dc('account-plan-downgrade-confirm').click();

    cy.wait('@downgrade');
    dc('account-plan-error').should('contain.text', t('en', 'account.plan.notApplicable'));
    cy.get('@refresh.all').should('have.length', 0);
  });

  it('a network failure says so', () => {
    cy.intercept({ method: 'PUT', pathname: PLAN_URL }, { forceNetworkError: true }).as('downgrade');
    mountPlan(PRO_USER);

    dc('account-plan-cancel').click();
    dc('account-plan-downgrade-confirm').click();

    cy.wait('@downgrade');
    dc('account-plan-error').should('contain.text', t('en', 'errors.network'));
  });
});

describe('Account Plan: a click before the subscription is known', () => {
  const dialogText = (key: 'body' | 'bodySubscriberFree' | 'bodySubscriberPro') => t('en', `account.plan.downgrade.${key}`);

  it('a subscriber: only that button waits, and the dialog opens once, with the subscriber text only', () => {
    const first = held();
    const { gets } = mountPlan(PRO_USER, { answers: [{ subscription: PRO_SUBSCRIPTION, after: first.after }] });
    const texts = watchDialog();
    sent(gets, 1);

    dc('account-plan-cancel').click();

    dc('account-plan-cancel').should('have.attr', 'aria-busy', 'true');
    noDialog();
    // A second click while waiting is ignored.
    dc('account-plan-cancel').click();
    sent(gets, 1);
    first.release();
    dc('account-plan-downgrade-dialog').should('be.visible').and('contain.text', dialogText('bodySubscriberFree'));
    dc('account-plan-cancel').should('not.have.attr', 'aria-busy');
    cy.get('[data-cy="account-plan-downgrade-dialog"][open]').should('have.length', 1);
    sent(gets, 1);
    cy.wrap(texts).should((seen) => {
      expect(seen.length, 'dialog texts seen').to.be.greaterThan(0);
      seen.forEach((text) => expect(text).not.to.include(dialogText('body')));
    });
  });

  it('a Premium subscriber: Switch to Pro waits, and a click on Cancel plan meanwhile does nothing', () => {
    const first = held();
    const { gets } = mountPlan(PREMIUM_USER, { answers: [{ subscription: PREMIUM_SUBSCRIPTION, after: first.after }] });
    sent(gets, 1);

    dc('account-plan-switch-pro').click();

    dc('account-plan-switch-pro').should('have.attr', 'aria-busy', 'true');
    dc('account-plan-cancel').should('not.have.attr', 'aria-busy');
    dc('account-plan-cancel').click();
    dc('account-plan-cancel').should('not.have.attr', 'aria-busy');
    noDialog();
    first.release();
    dc('account-plan-downgrade-dialog')
      .should('be.visible')
      .and('contain.text', t('en', 'account.plan.downgrade.titlePro'))
      .and('contain.text', dialogText('bodySubscriberPro'));
    sent(gets, 1);
  });

  it('a non-subscriber: the dialog opens after the answer, with the immediate-change text', () => {
    const first = held();
    const { gets } = mountPlan(PRO_USER, { answers: [{ subscription: null, after: first.after }] });
    sent(gets, 1);

    dc('account-plan-cancel').click();

    dc('account-plan-cancel').should('have.attr', 'aria-busy', 'true');
    noDialog();
    first.release();
    dc('account-plan-downgrade-dialog').should('be.visible').and('contain.text', dialogText('body'));
    sent(gets, 1);
  });

  it('a failed load is retried by the click, and success opens the dialog', () => {
    const { gets, client } = mountPlan(PRO_USER, { answers: ['refused', { subscription: PRO_SUBSCRIPTION }] });
    loadFailed(client);
    sent(gets, 1);

    dc('account-plan-cancel').click();

    dc('account-plan-downgrade-dialog').should('be.visible').and('contain.text', dialogText('bodySubscriberFree'));
    dc('account-plan-error').should('not.exist');
    sent(gets, 2);
  });

  it('a retry that fails again shows the error line and no dialog; the next attempt clears the error', () => {
    const third = held();
    const { gets, client } = mountPlan(PRO_USER, { answers: ['refused', 'refused', { subscription: null, after: third.after }] });
    loadFailed(client);

    dc('account-plan-cancel').click();

    dc('account-plan-error').should('have.text', t('en', 'account.plan.downgrade.error'));
    dc('account-plan-cancel').should('not.have.attr', 'aria-busy');
    noDialog();
    sent(gets, 2);

    dc('account-plan-cancel').click();

    dc('account-plan-cancel').should('have.attr', 'aria-busy', 'true');
    dc('account-plan-error').should('not.exist');
    sent(gets, 3);
    third.release();
    dc('account-plan-downgrade-dialog').should('be.visible').and('contain.text', dialogText('body'));
    dc('account-plan-error').should('not.exist');
  });

  it('a failed click after a failed load shows one alert: the click error replaces the load error', () => {
    const { gets } = mountPlan(PRO_USER, { answers: ['refused'] });
    dc('account-plan-load-error').should('be.visible');

    dc('account-plan-cancel').click();

    dc('account-plan-error').should('have.text', t('en', 'account.plan.downgrade.error'));
    dc('account-plan-load-error').should('not.exist');
    noDialog();
    sent(gets, 2);
  });

  it('a network failure says so and opens nothing', () => {
    const { client } = mountPlan(PRO_USER, { answers: ['offline'] });
    loadFailed(client);

    dc('account-plan-cancel').click();

    dc('account-plan-error').should('have.text', t('en', 'errors.network'));
    noDialog();
  });

  it('leaving the tab while waiting opens nothing, then or on the way back', () => {
    const first = held();
    const { gets } = mountPlan(PRO_USER, { answers: [{ subscription: null, after: first.after }] });
    sent(gets, 1);
    dc('account-plan-cancel').click();
    dc('account-plan-cancel').should('have.attr', 'aria-busy', 'true');

    dc('account-tabs-tab-profile').click();
    dc('account-plan').should('not.exist');
    first.release();
    cy.get('[data-cy="account-plan-downgrade-dialog"][open]').should('not.exist');
    dc('account-tabs-tab-plan').click();

    dc('account-plan-cancel').should('be.visible').and('not.have.attr', 'aria-busy');
    noDialog();
  });
});

describe('Account Plan: closing the dialog returns focus to the button that opened it', () => {
  (
    [
      ['account-plan-cancel', 'account-plan-downgrade-dismiss'],
      ['account-plan-cancel', 'account-plan-downgrade-dialog-close'],
      ['account-plan-switch-pro', 'account-plan-downgrade-dismiss'],
    ] as const
  ).forEach(([opener, closer]) => {
    it(`${opener}, closed with ${closer}, after waiting for the subscription`, () => {
      const first = held();
      const { gets } = mountPlan(PREMIUM_USER, { answers: [{ subscription: null, after: first.after }] });
      sent(gets, 1);
      dc(opener).click();
      dc(opener).should('have.attr', 'aria-busy', 'true');
      first.release();
      dc('account-plan-downgrade-dialog').should('be.visible');

      dc(closer).click();

      noDialog();
      dc(opener).should('have.focus');
    });
  });
});

// A cancelled subscription never renews, so a move to Pro "at the next renewal" would never happen.
describe('Account Plan: a cancelled Premium subscription cannot be moved to Pro', () => {
  it('Switch to Pro is not shown; Cancel plan stays', () => {
    mountPlan(PREMIUM_USER, { answers: [{ subscription: CANCELLED_PREMIUM_SUBSCRIPTION }] });
    // The panel shows once the subscription is known.
    dc('billing-subscription').should('exist');

    dc('account-plan-switch-pro').should('not.exist');
    dc('account-plan-cancel').should('be.visible');
  });

  it('control: an active Premium subscriber still has Switch to Pro', () => {
    mountPlan(PREMIUM_USER, { answers: [{ subscription: PREMIUM_SUBSCRIPTION }] });
    dc('billing-subscription').should('exist');

    dc('account-plan-switch-pro').should('be.visible');
    dc('account-plan-cancel').should('be.visible');
  });

  it('a click while loading opens no dialog when the answer is a cancelled subscription, and the button goes', () => {
    const first = held();
    const { gets } = mountPlan(PREMIUM_USER, { answers: [{ subscription: CANCELLED_PREMIUM_SUBSCRIPTION, after: first.after }] });
    const texts = watchDialog();
    sent(gets, 1);
    dc('account-plan-switch-pro').click();
    dc('account-plan-switch-pro').should('have.attr', 'aria-busy', 'true');

    first.release();
    dc('billing-subscription').should('exist');

    noDialog();
    dc('account-plan-switch-pro').should('not.exist');
    cy.wrap(texts).should('have.length', 0);
  });

  it('an out-of-date tab: 409 subscription-canceled closes the dialog, says why and reads the subscription again', () => {
    cy.intercept({ method: 'PUT', pathname: PLAN_URL }, problemResponse(409, 'conflict', { code: 'subscription-canceled' })).as('downgrade');
    // Canceled elsewhere: the second read says so.
    const { gets } = mountPlan(PREMIUM_USER, { answers: [{ subscription: PREMIUM_SUBSCRIPTION }, { subscription: CANCELLED_PREMIUM_SUBSCRIPTION }] });
    dc('billing-subscription').should('exist');
    dc('account-plan-switch-pro').click();
    dc('account-plan-downgrade-confirm').click();
    cy.wait('@downgrade');

    noDialog();
    dc('account-plan-toast').should('not.exist');
    dc('account-plan-error').should('not.have.text', t('en', 'account.plan.downgrade.error'));
    // Looked up inside the assertion: the text is new, and a missing key must not stop the steps above.
    dc('account-plan-error').should(($line) => expect($line.text()).to.equal(t('en', 'billing.errors.subscription-canceled')));
    sent(gets, 2);
    dc('account-plan-switch-pro').should('not.exist');
    dc('account-plan-cancel').should('be.visible');
  });
});
