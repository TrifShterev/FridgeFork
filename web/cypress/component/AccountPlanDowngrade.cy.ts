/// <reference types="cypress" />
// Account → Plan, the self-service downgrade: a Pro member cancels to Free, a Premium member can also switch to Pro. Both
// go through a confirmation dialog first; dismissing sends nothing; confirming sends PUT /me/plan with the plan, then the
// token is refreshed so the new level applies. A refusal (plan-not-applicable) keeps the page and says why. The role
// shown comes from roleLevel. Network is stubbed; no API runs.
import { createElement } from 'react';
import { AccountPage } from '../../src/features/account/AccountPage';
import { PREMIUM_USER, PRO_USER, PLANS, problemResponse, sessionOf, stubPlans, stubProviders } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected, USER } from '../support/mountConnected';
import type { CurrentUserDto } from '../../src/api/generated/model/currentUserDto';

const PLAN_URL = '/api/v1/me/plan';

const FREE_AFTER: CurrentUserDto = { ...USER, id: PRO_USER.id, roles: ['User'], roleLevel: 'user', proExpiresAt: null };

function mountPlan(user: CurrentUserDto, lang: Lang = 'en') {
  stubPlans(PLANS);
  stubProviders([]);
  cy.intercept({ method: 'POST', pathname: '/api/v1/auth/refresh' }, { body: sessionOf(FREE_AFTER) }).as('refresh');
  return mountConnected(lang, createElement(AccountPage), { user, route: { path: '/:lang/account', entry: `/${lang}/account?tab=plan` } });
}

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
      mountPlan(PRO_USER, lang);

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
