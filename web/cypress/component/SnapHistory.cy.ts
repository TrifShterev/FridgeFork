/// <reference types="cypress" />
// SnapMyFridge history page (features/snapFridge/SnapHistoryPage.tsx): the list and its status tags, the empty state,
// the pager (and the page the API is asked for), the expanded row with what the user did with each proposal, the delete
// prompt (cancel keeps the scan, confirm removes it from the list), a failed delete, and the locked page. Owner: qa-test.
import { createElement } from 'react';
import type { FridgeScanSummaryDto } from '../../src/api/generated/model/fridgeScanSummaryDto';
import { SnapHistoryPage } from '../../src/features/snapFridge/SnapHistoryPage';
import { LANGS, t, type Lang } from '../support/i18n';
import { problemResponse } from '../support/accountFixtures';
import { endSession, mountConnected, USER } from '../support/mountConnected';
import { HISTORY_ITEMS, SNAP_USER, historyDetail, listPage, scan, stubHistory, stubScanDetail, summary } from '../support/snapFixtures';

const ROW = '[data-cy="snap-history-row"]';

afterEach(() => {
  endSession();
});

describe('SnapHistory: the list', () => {
  it('renders the title, one row per scan with its status, and what was found and kept', () => {
    stubHistory(listPage(HISTORY_ITEMS, HISTORY_ITEMS.length));
    mountConnected('en', createElement(SnapHistoryPage), { user: SNAP_USER });

    cy.get('[data-cy="snap-history-title"]').should('have.text', t('en', 'snap.history.title'));
    cy.get(ROW).should('have.length', 3);
    cy.get(ROW).eq(0).find('[data-cy="snap-history-status"]').should('have.text', t('en', 'snap.history.status.confirmed'));
    cy.get(ROW).eq(0).find('[data-cy="snap-history-summary"]').should('have.text', `${t('en', 'snap.history.sentence.found', { count: 3 })} · ${t('en', 'snap.history.sentence.added', { count: 2 })}`);
    cy.get(ROW).eq(1).find('[data-cy="snap-history-status"]').should('have.text', t('en', 'snap.history.status.completed'));
    cy.get(ROW).eq(2).find('[data-cy="snap-history-status"]').should('have.text', t('en', 'snap.history.status.discarded'));
  });

  it('a poor photo carries its photo problem as a tag', () => {
    stubHistory(listPage(HISTORY_ITEMS, HISTORY_ITEMS.length));
    mountConnected('en', createElement(SnapHistoryPage), { user: SNAP_USER });

    cy.get(ROW).eq(2).find('[data-cy="snap-history-quality"]').should('have.text', t('en', 'snap.history.quality.tooDark'));
    cy.get(ROW).eq(0).find('[data-cy="snap-history-quality"]').should('not.exist');
  });

  it('an empty history says so', () => {
    stubHistory(listPage([], 0));
    mountConnected('en', createElement(SnapHistoryPage), { user: SNAP_USER });

    cy.get('[data-cy="snap-history-empty"]').should('have.text', t('en', 'snap.history.empty'));
    cy.get('[data-cy="snap-history-list"]').should('not.exist');
  });

  it('while the list loads it shows the list skeleton (not the page skeleton), then gives way to the rows', () => {
    // The reply waits until the test releases it, so the loading state is observable without a fixed wait.
    let release!: () => void;
    const released = new Promise<void>((resolve) => {
      release = resolve;
    });
    cy.intercept({ method: 'GET', pathname: '/api/v1/me/fridge/scans' }, async (req) => {
      await released;
      req.reply({ body: listPage(HISTORY_ITEMS, HISTORY_ITEMS.length) });
    }).as('history');
    mountConnected('en', createElement(SnapHistoryPage), { user: SNAP_USER });

    cy.get('[data-cy="snap-history-list-loading"]').should('exist');
    cy.get('[data-cy="snap-history-loading"]').should('not.exist');
    cy.get(ROW).should('not.exist');

    cy.then(() => release());
    cy.wait('@history');
    cy.get('[data-cy="snap-history-list-loading"]').should('not.exist');
    cy.get(ROW).should('have.length', 3);
  });

  it('a single page has no pager', () => {
    stubHistory(listPage(HISTORY_ITEMS, HISTORY_ITEMS.length));
    mountConnected('en', createElement(SnapHistoryPage), { user: SNAP_USER });

    cy.get(ROW).should('have.length', 3);
    cy.get('[data-cy="snap-history-pager"]').should('not.exist');
  });

  LANGS.forEach((lang: Lang) => {
    it(`/${lang}: the title and the status copy come from the language bundle`, () => {
      stubHistory(listPage(HISTORY_ITEMS, HISTORY_ITEMS.length));
      mountConnected(lang, createElement(SnapHistoryPage), { user: SNAP_USER });

      cy.get('[data-cy="snap-history-title"]').should('have.text', t(lang, 'snap.history.title'));
      cy.get(ROW).eq(0).find('[data-cy="snap-history-status"]').should('have.text', t(lang, 'snap.history.status.confirmed'));
    });
  });
});

describe('SnapHistory: the pager', () => {
  it('moves to the next page and asks the API for it', () => {
    const second: FridgeScanSummaryDto[] = [summary('scan-21', { createdAt: '2026-10-01T09:00:00Z' })];
    stubHistory((page) => (page === 1 ? listPage(HISTORY_ITEMS, 21, 1, 20) : listPage(second, 21, 2, 20)));
    mountConnected('en', createElement(SnapHistoryPage), { user: SNAP_USER });

    cy.wait('@history');
    cy.get('[data-cy="snap-history-page-number"]').should('have.text', t('en', 'pager.pageOf', { page: 1, total: 2 }));
    cy.get('[data-cy="snap-history-prev"]').should('be.disabled');
    cy.get('[data-cy="snap-history-next"]').click();

    cy.wait('@history').its('request.query.page').should('eq', '2');
    cy.get('[data-cy="snap-history-page-number"]').should('have.text', t('en', 'pager.pageOf', { page: 2, total: 2 }));
    cy.get('[data-cy="snap-history-next"]').should('be.disabled');
    cy.get('[data-cy="snap-history-prev"]').should('not.be.disabled');
    cy.get(ROW).should('have.length', 1);
  });

  it('going back returns to the first page', () => {
    stubHistory((page) => (page === 1 ? listPage(HISTORY_ITEMS, 21, 1, 20) : listPage([summary('scan-21')], 21, 2, 20)));
    mountConnected('en', createElement(SnapHistoryPage), { user: SNAP_USER });

    cy.wait('@history');
    cy.get('[data-cy="snap-history-next"]').click();
    cy.wait('@history');
    cy.get('[data-cy="snap-history-prev"]').click();

    // Page one is still cached by the query client, so going back shows it without another request.
    cy.get('[data-cy="snap-history-page-number"]').should('have.text', t('en', 'pager.pageOf', { page: 1, total: 2 }));
    cy.get(ROW).eq(0).find('[data-cy="snap-history-status"]').should('have.text', t('en', 'snap.history.status.confirmed'));
  });
});

describe('SnapHistory: the expanded row', () => {
  it('lists each proposal with what the user did with it', () => {
    stubHistory(listPage(HISTORY_ITEMS, HISTORY_ITEMS.length));
    stubScanDetail('scan-1', historyDetail('scan-1'));
    mountConnected('en', createElement(SnapHistoryPage), { user: SNAP_USER });

    cy.get(ROW).eq(0).find('[data-cy="snap-history-open"]').should('have.text', t('en', 'snap.history.show')).click();

    cy.wait('@detail-scan-1');
    cy.get(ROW).eq(0).find('[data-cy="snap-history-detection"]').should('have.length', 3);
    cy.get(ROW).eq(0).find('[data-cy="snap-history-detection-name"]').then(($names) => {
      expect([...$names].map((n) => n.textContent)).to.deep.equal(['Milk', 'Basil', 'dragon fruit']);
    });
    cy.get(ROW).eq(0).find('[data-cy="snap-history-outcome"]').then(($tags) => {
      expect([...$tags].map((tag) => tag.textContent)).to.deep.equal([
        t('en', 'snap.history.outcome.accepted'),
        t('en', 'snap.history.outcome.edited'),
        t('en', 'snap.history.outcome.rejected'),
      ]);
    });
    cy.get(ROW).eq(0).find('[data-cy="snap-history-open"]').should('have.text', t('en', 'snap.history.hide'));
  });

  it('shows the products the user actually kept (the final product), not the first proposal', () => {
    stubHistory(listPage(HISTORY_ITEMS, HISTORY_ITEMS.length));
    stubScanDetail('scan-1', historyDetail('scan-1'));
    mountConnected('en', createElement(SnapHistoryPage), { user: SNAP_USER });

    cy.get(ROW).eq(0).find('[data-cy="snap-history-open"]').click();
    cy.wait('@detail-scan-1');

    cy.get(ROW).eq(0).find('[data-cy="snap-history-detection-name"]').eq(1).should('have.text', 'Basil');
  });

  it('hides again on a second press', () => {
    stubHistory(listPage(HISTORY_ITEMS, HISTORY_ITEMS.length));
    stubScanDetail('scan-1', historyDetail('scan-1'));
    mountConnected('en', createElement(SnapHistoryPage), { user: SNAP_USER });

    cy.get(ROW).eq(0).find('[data-cy="snap-history-open"]').click();
    cy.wait('@detail-scan-1');
    cy.get(ROW).eq(0).find('[data-cy="snap-history-open"]').click();

    cy.get(ROW).eq(0).find('[data-cy="snap-history-detail"]').should('not.exist');
  });

  it('a scan with nothing found says so', () => {
    stubHistory(listPage(HISTORY_ITEMS, HISTORY_ITEMS.length));
    stubScanDetail('scan-3', scan('scan-3', [], { status: 'discarded' }));
    mountConnected('en', createElement(SnapHistoryPage), { user: SNAP_USER });

    cy.get(ROW).eq(2).find('[data-cy="snap-history-open"]').click();
    cy.wait('@detail-scan-3');
    cy.get(ROW).eq(2).find('[data-cy="snap-history-detail-empty"]').should('have.text', t('en', 'snap.history.noDetections'));
  });
});

describe('SnapHistory: deleting a scan from the history', () => {
  it('asks first, and cancel keeps the scan', () => {
    stubHistory(listPage(HISTORY_ITEMS, HISTORY_ITEMS.length));
    mountConnected('en', createElement(SnapHistoryPage), { user: SNAP_USER });

    cy.get(ROW).eq(0).find('[data-cy="snap-history-delete"]').click();
    cy.get(ROW).eq(0).find('[data-cy="snap-history-delete-prompt"]').should('contain.text', t('en', 'snap.history.deleteBody'));
    cy.get(ROW).eq(0).find('[data-cy="snap-history-delete-cancel"]').click();

    cy.get(ROW).eq(0).find('[data-cy="snap-history-delete-prompt"]').should('not.exist');
    cy.get(ROW).eq(0).find('[data-cy="snap-history-delete"]').should('be.visible');
    cy.get(ROW).should('have.length', 3);
  });

  it('confirming removes the scan from the list and says so', () => {
    let remaining = HISTORY_ITEMS;
    stubHistory(() => listPage(remaining, remaining.length));
    cy.intercept({ method: 'DELETE', pathname: '/api/v1/me/fridge/scans/scan-1' }, (req) => {
      remaining = remaining.filter((item) => item.id !== 'scan-1');
      req.reply({ statusCode: 204 });
    }).as('delete');
    mountConnected('en', createElement(SnapHistoryPage), { user: SNAP_USER });

    cy.get(ROW).eq(0).find('[data-cy="snap-history-delete"]').click();
    cy.get(ROW).eq(0).find('[data-cy="snap-history-delete-confirm"]').click();

    cy.wait('@delete');
    cy.get('[data-cy="snap-history-deleted"]').should('contain.text', t('en', 'snap.history.deleted'));
    cy.get(ROW).should('have.length', 2);
  });

  it('a failed delete keeps the scan and says why in a toast', () => {
    stubHistory(listPage(HISTORY_ITEMS, HISTORY_ITEMS.length));
    cy.intercept({ method: 'DELETE', pathname: '/api/v1/me/fridge/scans/scan-1' }, problemResponse(404, 'not-found')).as('delete');
    mountConnected('en', createElement(SnapHistoryPage), { user: SNAP_USER });

    cy.get(ROW).eq(0).find('[data-cy="snap-history-delete"]').click();
    cy.get(ROW).eq(0).find('[data-cy="snap-history-delete-confirm"]').click();

    cy.wait('@delete');
    cy.get('[data-cy="snap-history-delete-error"]').should('contain.text', t('en', 'snap.errors.notFound'));
    cy.get(ROW).should('have.length', 3);
  });
});

describe('SnapHistory: the locked page', () => {
  it('a guest sees the locked page with Log in and no list request', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/me/fridge/scans' }, listPage([], 0)).as('history');
    mountConnected('en', createElement(SnapHistoryPage));

    cy.get('[data-cy="snap-history-locked"]').should('be.visible');
    cy.get('[data-cy="snap-history-locked-login"]').should('have.attr', 'href', '/en/login');
    cy.get('[data-cy="snap-history-locked-pro"]').should('have.attr', 'href', '/en/pro?plan=pro');
    cy.get('@history.all').should('have.length', 0);
  });

  it('a signed-in user without the capability sees the locked page with the Pro button only', () => {
    mountConnected('en', createElement(SnapHistoryPage), {
      user: { ...USER, capabilities: { ...USER.capabilities, canSnapFridge: false } },
    });

    cy.get('[data-cy="snap-history-locked"]').should('be.visible');
    cy.get('[data-cy="snap-history-locked-login"]').should('not.exist');
  });
});
