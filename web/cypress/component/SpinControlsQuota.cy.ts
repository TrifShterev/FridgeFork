/// <reference types="cypress" />
// The 24 h spin quota on one results section (SpinControls): "n of N recipe spins left" while spins remain, the Spin button disabled
// with the QuotaWait line once the quota is used up, no count for an unlimited plan, and nextReached (the next round was
// already charged or cached) keeping Spin live at 0. The clock is faked for the timer. No network.
import { createElement } from 'react';
import { SpinControls, type SpinControlsProps, type SpinSection } from '../../src/features/results/SpinControls';
import type { SpinSectionQuotaDto } from '../../src/api/generated/model/spinSectionQuotaDto';
import { LANGS, t, type Lang } from '../support/i18n';
import { dc } from '../support/dc';
import { mountApp } from '../support/mountApp';

const NOW = Date.parse('2026-11-13T12:00:00Z');

/** A used-up quota that resets in 5 h 12 min. */
const SPENT: SpinSectionQuotaDto = {
  limit: 1,
  used: 1,
  remaining: 0,
  resetsAt: new Date(NOW + 18720 * 1000).toISOString(),
} as SpinSectionQuotaDto;

function mountSpin(lang: Lang, section: SpinSection, props: Partial<SpinControlsProps> = {}) {
  const onSpin = cy.stub().as('onSpin');
  const onRewind = cy.stub().as('onRewind');
  return mountApp(
    lang,
    createElement(SpinControls, { section, round: 0, allowed: true, hasMore: true, busy: false, onSpin, onRewind, ...props }),
  );
}

describe('SpinControls quota', () => {
  beforeEach(() => {
    cy.clock(NOW, ['Date', 'setInterval', 'clearInterval', 'setTimeout', 'clearTimeout']);
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: a used-up quota disables Spin and shows the upgrade-or-wait line with the live timer`, () => {
      mountSpin(lang, 'recipes', { round: 1, quota: SPENT });

      dc('results-spin-recipes').should('be.disabled');
      dc('results-recipes-quota').should('be.visible').and('contain.text', t(lang, 'quota.upgrade.spins'));
      dc('results-recipes-quota-upgrade').should('have.attr', 'href', `/${lang}/pro?plan=pro`);
      dc('results-recipes-quota-timer').should('have.text', t(lang, 'time.hoursMinutes', { h: 5, m: 12 }));
      // The count stays visible at 0, with the reset time beside it.
      dc('results-recipes-quota-left').should('contain.text', t(lang, 'spin.left.recipes', { left: 0, limit: 1 })).and('contain.text', ' · ');
    });
  });

  it('a spent menu quota uses the menus section name', () => {
    mountSpin('en', 'menus', { quota: SPENT });

    dc('results-spin-menus').should('be.disabled');
    dc('results-menus-quota').should('be.visible');
    dc('results-recipes-quota').should('not.exist');
  });

  it('Rewind stays enabled while the quota is spent', () => {
    mountSpin('en', 'recipes', { round: 2, quota: SPENT });

    dc('results-rewind-recipes').should('be.enabled');
  });

  it('spins left: the button is live and the count reads "n of N left"', () => {
    mountSpin('en', 'recipes', { quota: { limit: 5, used: 2, remaining: 3, resetsAt: null } as SpinSectionQuotaDto });

    dc('results-spin-recipes').should('be.enabled');
    dc('results-recipes-quota-left').should('have.text', t('en', 'spin.left.recipes', { left: 3, limit: 5 }));
    dc('results-recipes-quota').should('not.exist');
  });

  it('an unlimited plan shows neither a count nor the wait line', () => {
    mountSpin('en', 'recipes', { round: 3, quota: { limit: null, used: 40, remaining: null, resetsAt: null } as SpinSectionQuotaDto });

    dc('results-spin-recipes').should('be.enabled');
    dc('results-recipes-quota-left').should('not.exist');
    dc('results-recipes-quota').should('not.exist');
  });

  it('nextReached at 0 left keeps Spin live and drops the wait line (the next round is already charged or cached)', () => {
    mountSpin('en', 'recipes', { round: 1, quota: SPENT, nextReached: true });

    dc('results-spin-recipes').should('be.enabled');
    dc('results-recipes-quota').should('not.exist');
    dc('results-recipes-quota-left').should('contain.text', t('en', 'spin.left.recipes', { left: 0, limit: 1 }));
  });

  it('a guest (no quota) has no count, no wait line, and a live Spin button', () => {
    mountSpin('en', 'recipes', { allowed: false });

    dc('results-spin-recipes').should('be.enabled');
    dc('results-recipes-quota').should('not.exist');
    dc('results-recipes-quota-left').should('not.exist');
  });

  it('the timer reaching 0 reports it once to the page, which refetches the quota', () => {
    const onQuotaElapsed = cy.stub().as('onQuotaElapsed');
    const shortly: SpinSectionQuotaDto = { limit: 1, used: 1, remaining: 0, resetsAt: new Date(NOW + 2000).toISOString() } as SpinSectionQuotaDto;
    mountSpin('en', 'recipes', { quota: shortly, onQuotaElapsed });

    cy.tick(3000);
    cy.get('@onQuotaElapsed').should('have.been.calledOnce');
  });

  it('a click on a spent Spin button does nothing (it is disabled)', () => {
    mountSpin('en', 'recipes', { quota: SPENT });

    dc('results-spin-recipes').click({ force: true });
    cy.get('@onSpin').should('not.have.been.called');
  });
});
