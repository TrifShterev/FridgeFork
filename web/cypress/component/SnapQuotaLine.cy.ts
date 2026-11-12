/// <reference types="cypress" />
// SnapMyFridge quota line (features/snapFridge/QuotaLine.tsx): nothing before the quota loads, "Unlimited photos" for a
// plan with no daily limit, "2 of 3 left today" with the reset time, "3 of 3 used today" when used up, the count from
// the limit when `remaining` is not sent, and no reset text for an unreadable time. Owner: qa-test.
import { createElement } from 'react';
import { QuotaLine } from '../../src/features/snapFridge/QuotaLine';
import { formatResetTime } from '../../src/features/snapFridge/scanTime';
import type { ScanQuotaDto } from '../../src/api/generated/model/scanQuotaDto';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountApp } from '../support/mountApp';
import { QUOTA_LEFT, QUOTA_UNLIMITED, QUOTA_USED } from '../support/snapFixtures';

function mountQuota(lang: Lang, quota: ScanQuotaDto | undefined) {
  return mountApp(lang, createElement(QuotaLine, { quota }));
}

describe('QuotaLine: every state', () => {
  it('shows nothing while the quota has not loaded', () => {
    mountQuota('en', undefined);

    cy.get('[data-cy="snap-quota"]').should('not.exist');
  });

  it('a plan with no daily limit reads "Unlimited photos"', () => {
    mountQuota('en', QUOTA_UNLIMITED);

    cy.get('[data-cy="snap-quota"]').should('have.attr', 'data-state', 'unlimited').and('have.text', t('en', 'snap.quota.unlimited'));
    cy.get('[data-cy="snap-quota-count"]').should('not.exist');
  });

  it('two of three left reads "2 of 3 left today" and the reset time in local time', () => {
    mountQuota('en', QUOTA_LEFT);

    const time = formatResetTime('en', QUOTA_LEFT.resetsAt);
    expect(time).to.not.equal('');
    cy.get('[data-cy="snap-quota"]').should('have.attr', 'data-state', 'left');
    cy.get('[data-cy="snap-quota-count"]').should('have.text', t('en', 'snap.quota.left', { left: 2, limit: 3 }));
    cy.get('[data-cy="snap-quota-reset"]').should('contain.text', t('en', 'snap.quota.resets', { time }));
  });

  it('none left reads "3 of 3 used today" and is marked used', () => {
    mountQuota('en', QUOTA_USED);

    cy.get('[data-cy="snap-quota"]').should('have.attr', 'data-state', 'used');
    cy.get('[data-cy="snap-quota-count"]').should('have.text', t('en', 'snap.quota.used', { limit: 3 }));
  });

  it('with remaining not sent, the count comes from the limit and the usage', () => {
    mountQuota('en', { dailyLimit: 3, usedToday: 2, remaining: null, resetsAt: QUOTA_LEFT.resetsAt });

    cy.get('[data-cy="snap-quota-count"]').should('have.text', t('en', 'snap.quota.left', { left: 1, limit: 3 }));
  });

  it('an unreadable reset time drops the reset text but keeps the count', () => {
    mountQuota('en', { ...QUOTA_LEFT, resetsAt: 'tomorrow-ish' });

    cy.get('[data-cy="snap-quota-count"]').should('have.text', t('en', 'snap.quota.left', { left: 2, limit: 3 }));
    cy.get('[data-cy="snap-quota-reset"]').should('not.exist');
  });

  it('a count above the limit never reads below zero', () => {
    mountQuota('en', { dailyLimit: 3, usedToday: 5, remaining: null, resetsAt: QUOTA_LEFT.resetsAt });

    cy.get('[data-cy="snap-quota"]').should('have.attr', 'data-state', 'used');
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: the left line is in the language of the page`, () => {
      mountQuota(lang, QUOTA_LEFT);

      cy.get('[data-cy="snap-quota-count"]').should('have.text', t(lang, 'snap.quota.left', { left: 2, limit: 3 }));
    });
  });
});
