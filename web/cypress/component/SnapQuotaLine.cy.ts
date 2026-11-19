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

  it('none left: the shared "Upgrade for more photos or wait" line with a live timer, linking to the plans', () => {
    cy.clock(Date.parse('2026-11-13T12:00:00Z'), ['Date', 'setInterval', 'clearInterval', 'setTimeout', 'clearTimeout']);
    mountQuota('en', { ...QUOTA_USED, resetsAt: '2026-11-13T17:12:00Z' });

    cy.get('[data-cy="snap-quota-upgrade"]').should('have.text', t('en', 'quota.upgrade.photos')).and('have.attr', 'href', '/en/pro?plan=pro');
    cy.get('[data-cy="snap-quota-timer"]').should('have.text', t('en', 'time.hoursMinutes', { h: 5, m: 12 }));
    cy.get('[data-cy="snap-quota-count"]').should('not.exist');
    cy.get('[data-cy="snap-quota"]').should('not.have.attr', 'data-state', 'left');
  });

  it('the timer reaching 0 reports it, so the quota is fetched again', () => {
    cy.clock(Date.parse('2026-11-13T12:00:00Z'), ['Date', 'setInterval', 'clearInterval', 'setTimeout', 'clearTimeout']);
    const onElapsed = cy.stub().as('onElapsed');
    mountApp('en', createElement(QuotaLine, { quota: { ...QUOTA_USED, resetsAt: '2026-11-13T12:00:02Z' }, onElapsed }));

    cy.tick(3000);
    cy.get('@onElapsed').should('have.been.calledOnce');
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

  it('a count above the limit never reads below zero: it is the wait line, not a negative count', () => {
    mountQuota('en', { dailyLimit: 3, usedToday: 5, remaining: null, resetsAt: QUOTA_LEFT.resetsAt });

    cy.get('[data-cy="snap-quota-upgrade"]').should('exist');
    cy.get('[data-cy="snap-quota-count"]').should('not.exist');
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: the left line is in the language of the page`, () => {
      mountQuota(lang, QUOTA_LEFT);

      cy.get('[data-cy="snap-quota-count"]').should('have.text', t(lang, 'snap.quota.left', { left: 2, limit: 3 }));
    });
  });
});
