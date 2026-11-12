/// <reference types="cypress" />
// Admin SnapMyFridge statistics (features/admin/ScanStatsPage.tsx): the summary, the per-day table, the unmatched labels,
// the period filter (the API is asked for the chosen number of days), and the empty states. The page has no pager and no
// delete prompt (it is a read-only report), so those are not covered here. Stubbed network. Owner: qa-test.
import { createElement } from 'react';
import { ScanStatsPage } from '../../src/features/admin/ScanStatsPage';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';
import { ADMIN_SNAP_USER, STATS, stubStats } from '../support/snapFixtures';

afterEach(() => {
  endSession();
});

/** The page's own number formats, so an expected value is checked against the same rule the page uses. */
function formats(lang: Lang) {
  return {
    percent: new Intl.NumberFormat(lang, { style: 'percent', maximumFractionDigits: 1 }),
    money: new Intl.NumberFormat(lang, { style: 'currency', currency: 'USD', minimumFractionDigits: 2, maximumFractionDigits: 4 }),
    whole: new Intl.NumberFormat(lang),
    day: new Intl.DateTimeFormat(lang, { dateStyle: 'medium', timeZone: 'UTC' }),
  };
}

describe('AdminScanStats: the summary and the daily table', () => {
  it('renders the title and the summary for the period', () => {
    stubStats();
    mountConnected('en', createElement(ScanStatsPage), { user: ADMIN_SNAP_USER });

    cy.wait('@stats');
    const f = formats('en');
    cy.get('[data-cy="admin-scans-title"]').should('have.text', t('en', 'admin.scans.title'));
    cy.get('[data-cy="admin-scans-summary-month"]').should('contain.text', `${f.whole.format(STATS.monthToDate)} / ${f.whole.format(STATS.monthlyCap)}`);
    cy.get('[data-cy="admin-scans-summary-scans"]').should('contain.text', f.whole.format(64));
    cy.get('[data-cy="admin-scans-summary-cost"]').should('contain.text', f.money.format(0.0421 + 0.0187));
    cy.get('[data-cy="admin-scans-summary-failure"]').should('contain.text', f.percent.format(4 / 64));
  });

  it('the daily table has one row per day, with the day in UTC and the counts', () => {
    stubStats();
    mountConnected('en', createElement(ScanStatsPage), { user: ADMIN_SNAP_USER });

    cy.wait('@stats');
    const f = formats('en');
    cy.get('[data-cy="admin-scans-table"]').should('be.visible');
    cy.get('[data-cy="admin-scans-row"]').should('have.length', 2);
    cy.get('[data-cy="admin-scans-row"]').eq(0).within(() => {
      cy.get('th').should('have.text', f.day.format(new Date('2026-11-11T00:00:00Z')));
      cy.get('td').eq(0).should('have.text', '40');
      cy.get('td').eq(2).should('have.text', '3');
    });
  });

  it('the unmatched labels table lists the most frequent labels first', () => {
    stubStats();
    mountConnected('en', createElement(ScanStatsPage), { user: ADMIN_SNAP_USER });

    cy.wait('@stats');
    cy.get('[data-cy="admin-scans-unmatched-row"]').should('have.length', 3);
    cy.get('[data-cy="admin-scans-unmatched-row"]').eq(0).within(() => {
      cy.get('th').should('have.text', 'dragon fruit');
      cy.get('td').should('have.text', '9');
    });
  });

  LANGS.forEach((lang: Lang) => {
    it(`/${lang}: the headings come from the language bundle`, () => {
      stubStats();
      mountConnected(lang, createElement(ScanStatsPage), { user: ADMIN_SNAP_USER });

      cy.wait('@stats');
      cy.get('[data-cy="admin-scans-title"]').should('have.text', t(lang, 'admin.scans.title'));
    });
  });
});

describe('AdminScanStats: the period filter', () => {
  it('asks the API for 30 days and the top 10 labels by default', () => {
    stubStats();
    mountConnected('en', createElement(ScanStatsPage), { user: ADMIN_SNAP_USER });

    cy.wait('@stats').its('request.query').should('deep.include', { days: '30', top: '10' });
  });

  it('choosing 7 days asks the API for 7 days', () => {
    stubStats();
    mountConnected('en', createElement(ScanStatsPage), { user: ADMIN_SNAP_USER });

    cy.wait('@stats');
    cy.get('[data-cy="admin-scans-days"]').select('7');
    cy.wait('@stats').its('request.query.days').should('eq', '7');
  });

  it('choosing 25 labels asks for the top 25', () => {
    stubStats();
    mountConnected('en', createElement(ScanStatsPage), { user: ADMIN_SNAP_USER });

    cy.wait('@stats');
    cy.get('[data-cy="admin-scans-top"]').select('25');
    cy.wait('@stats').its('request.query.top').should('eq', '25');
  });
});

describe('AdminScanStats: empty periods', () => {
  it('no scans in the period says so, and no table is drawn', () => {
    stubStats({ ...STATS, daily: [], topUnmatchedLabels: [] });
    mountConnected('en', createElement(ScanStatsPage), { user: ADMIN_SNAP_USER });

    cy.wait('@stats');
    cy.get('[data-cy="admin-scans-empty"]').should('have.text', t('en', 'admin.scans.empty'));
    cy.get('[data-cy="admin-scans-table"]').should('not.exist');
    cy.get('[data-cy="admin-scans-unmatched-empty"]').should('have.text', t('en', 'admin.scans.unmatched.empty'));
    cy.get('[data-cy="admin-scans-unmatched"]').should('not.exist');
  });
});
