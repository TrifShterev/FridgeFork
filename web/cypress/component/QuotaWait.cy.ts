/// <reference types="cypress" />
// The shared "Upgrade for more spins or wait 5 h 12 min" line (ui/QuotaWait): the plans link for a feature, the live
// timer that counts down with the wall clock, onElapsed exactly once at 0, and the wait-only text at the top plan.
// The clock is faked, so the timer is deterministic. No network.
import { createElement } from 'react';
import { QuotaWait, type QuotaWaitProps } from '../../src/ui/QuotaWait/QuotaWait';
import { LANGS, t, type Lang } from '../support/i18n';
import { dc } from '../support/dc';
import { mountApp } from '../support/mountApp';

const NOW = Date.parse('2026-11-13T12:00:00Z');

function resetsIn(seconds: number): string {
  return new Date(NOW + seconds * 1000).toISOString();
}

function mountWait(lang: Lang, props: Partial<QuotaWaitProps> = {}) {
  const onElapsed = cy.stub().as('onElapsed');
  return mountApp(
    lang,
    createElement(QuotaWait, {
      feature: 'spins',
      resetsAt: resetsIn(18720), // 5 h 12 min
      showUpgrade: true,
      onElapsed,
      'data-cy': 'quota-wait',
      ...props,
    }),
  );
}

describe('QuotaWait', () => {
  beforeEach(() => {
    cy.clock(NOW, ['Date', 'setInterval', 'clearInterval', 'setTimeout', 'clearTimeout']);
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: links to the plans page for spins and shows the time left`, () => {
      mountWait(lang);

      dc('quota-wait').should('contain.text', t(lang, 'quota.upgrade.spins')).and('contain.text', t(lang, 'quota.orWait'));
      dc('quota-wait-upgrade').should('have.attr', 'href', `/${lang}/pro?plan=pro`).and('have.text', t(lang, 'quota.upgrade.spins'));
      dc('quota-wait-timer').should('have.text', t(lang, 'time.hoursMinutes', { h: 5, m: 12 }));
    });
  });

  it('photos: the link says more photos', () => {
    mountWait('en', { feature: 'photos', 'data-cy': 'snap-quota' });

    dc('snap-quota-upgrade').should('have.text', t('en', 'quota.upgrade.photos')).and('have.attr', 'href', '/en/pro?plan=pro');
  });

  it('the timer counts down live, in m:ss under an hour', () => {
    mountWait('en', { resetsAt: resetsIn(65) });

    dc('quota-wait-timer').should('have.text', '1:05');
    cy.tick(5000);
    dc('quota-wait-timer').should('have.text', '1:00');
  });

  it('onElapsed is called once when the timer reaches 0, and not again', () => {
    mountWait('en', { resetsAt: resetsIn(3) });

    cy.tick(2000);
    cy.get('@onElapsed').should('not.have.been.called');
    cy.tick(2000);
    cy.get('@onElapsed').should('have.been.calledOnce');
    cy.tick(10000);
    cy.get('@onElapsed').should('have.been.calledOnce');
  });

  it('onElapsed is not called while time is left', () => {
    mountWait('en', { resetsAt: resetsIn(60) });

    cy.tick(30000);
    cy.get('@onElapsed').should('not.have.been.called');
  });

  it('at the top plan (showUpgrade false): no link, only the wait text', () => {
    mountWait('en', { showUpgrade: false });

    dc('quota-wait-upgrade').should('not.exist');
    dc('quota-wait').should('contain.text', t('en', 'quota.waitOnly'));
    dc('quota-wait-timer').should('be.visible');
  });

  it('the timer is announced to screen readers once a minute, in words', () => {
    mountWait('en');

    cy.get('[role="status"]').should('contain.text', t('en', 'quota.spoken', { time: t('en', 'time.hoursMinutes', { h: 5, m: 12 }) }));
  });
});
