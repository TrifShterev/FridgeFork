/// <reference types="cypress" />
// Visual baselines for the SnapMyFridge screens (visual-regression-cypress skill). Kept to the surfaces where the look
// or the copy changes: the locked card (desktop in three languages, and a phone), the tips panel (three languages), the
// privacy notice (English and Finnish), the drop zone (idle and on drag-over), the review with all three groups, the
// sticky confirm bar above the tab bar at 390 px, the history with an expanded row, and the admin tables at 390 px.
// Create or refresh them only on purpose:
//   npm --prefix web exec cypress -- run --component --spec cypress/component/SnapVisual.cy.ts --expose "pluginVisualRegressionUpdateImages=true"
import { createElement } from 'react';
import type { NavSession } from '../../src/ui/nav/navSession';
import { BottomTabBar } from '../../src/ui/BottomTabBar/BottomTabBar';
import { SnapFridgeCard } from '../../src/features/snapFridge/SnapFridgeCard';
import { SnapDropZone } from '../../src/features/snapFridge/SnapDropZone';
import { SnapHistoryPage } from '../../src/features/snapFridge/SnapHistoryPage';
import { SnapPrivacyNotice } from '../../src/features/snapFridge/SnapPrivacyNotice';
import { SnapReview } from '../../src/features/snapFridge/SnapReview';
import { SnapTips } from '../../src/features/snapFridge/SnapTips';
import { ScanStatsPage } from '../../src/features/admin/ScanStatsPage';
import { type Lang } from '../support/i18n';
import { mountApp } from '../support/mountApp';
import { freezeAnimations } from '../support/freezeAnimations';
import { endSession, mountConnected } from '../support/mountConnected';
import { stubPlans } from '../support/accountFixtures';
import { ADMIN_SNAP_USER, HISTORY_ITEMS, SNAP_USER, historyDetail, listPage, reviewScan, stubHistory, stubProducts, stubScanDetail, stubStats } from '../support/snapFixtures';

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  diffConfig: { includeAA: false },
} as const;

const DESKTOP = { width: 960, height: 600 } as const;
const PHONE = { width: 390, height: 700 } as const;

afterEach(() => {
  endSession();
});

describe('SnapMyFridge visual: the locked card', () => {
  // The copy names the Pro photo count from GET /plans: answer it, so the baseline shows the plan's real number.
  beforeEach(() => {
    stubPlans();
  });

  (['en', 'bg', 'fi'] as const).forEach((lang: Lang) => {
    it(`the locked card on a desktop, ${lang}`, () => {
      cy.viewport(DESKTOP.width, DESKTOP.height);
      mountConnected(lang, createElement(SnapFridgeCard));
      cy.wait('@getPlans');
      cy.get('[data-cy="snap-locked-login"]').should('be.visible');
      // The plan prices arrive with GET /plans and render a moment after the response: wait for them, or the capture can precede them.
      cy.get('[data-cy="snap-locked-pro-price"]').should('be.visible');
      cy.get('[data-cy="snap-locked-premium-price"]').should('be.visible');
      freezeAnimations();

      cy.get('[data-cy="snap-locked"]').matchImage(MATCH);
    });
  });

  it('the locked card at 390 px, en', () => {
    cy.viewport(PHONE.width, PHONE.height);
    mountConnected('en', createElement(SnapFridgeCard));
    cy.wait('@getPlans');
    cy.get('[data-cy="snap-locked-login"]').should('be.visible');
    // The plan prices arrive with GET /plans and render a moment after the response: wait for them, or the capture can precede them.
    cy.get('[data-cy="snap-locked-pro-price"]').should('be.visible');
    cy.get('[data-cy="snap-locked-premium-price"]').should('be.visible');
    freezeAnimations();

    cy.get('[data-cy="snap-locked"]').matchImage(MATCH);
  });
});

describe('SnapMyFridge visual: the tips and the privacy notice', () => {
  (['en', 'bg', 'fi'] as const).forEach((lang: Lang) => {
    it(`the tips panel before the first photo, ${lang}`, () => {
      mountApp(lang, createElement(SnapTips));
      cy.get('[data-cy="snap-tips-body"]').should('be.visible');
      freezeAnimations();

      cy.get('[data-cy="snap-tips"]').matchImage(MATCH);
    });
  });

  (['en', 'fi'] as const).forEach((lang: Lang) => {
    it(`the first-use privacy notice, ${lang}`, () => {
      mountApp(lang, createElement(SnapPrivacyNotice, { onAccept: cy.stub() }));
      cy.get('[data-cy="snap-privacy-accept"]').should('be.visible');
      freezeAnimations();

      cy.get('[data-cy="snap-privacy"]').matchImage(MATCH);
    });
  });
});

describe('SnapMyFridge visual: the drop zone', () => {
  it('the drop zone, idle', () => {
    mountApp('en', createElement(SnapDropZone, { onFile: cy.stub() }));
    cy.get('[data-cy="snap-drop-zone"]').should('be.visible');
    freezeAnimations();

    cy.get('[data-cy="snap-drop-zone"]').matchImage(MATCH);
  });

  it('the drop zone on drag-over', () => {
    mountApp('en', createElement(SnapDropZone, { onFile: cy.stub() }));
    cy.get('[data-cy="snap-drop-zone"]').should('be.visible').trigger('dragenter');
    freezeAnimations();

    cy.get('[data-cy="snap-drop-zone"]').matchImage(MATCH);
  });
});

const TAB_SESSION: NavSession = {
  signedIn: true,
  pending: false,
  displayName: 'Ann Cook',
  avatar: null,
  planBadge: null,
  isAdmin: false,
  canManageCompany: false,
  showPlans: true,
  canSnapFridge: true,
  access: { search: true, planner: true, cookbooks: true, shoppingList: true, myRecipes: true },
};

describe('SnapMyFridge visual: the review screen', () => {
  it('all three groups, a Check this row with its alternatives, and an already-in-fridge row', () => {
    stubProducts();
    mountConnected('en', createElement(SnapReview, { scan: reviewScan(), onFinished: cy.stub(), onCancel: cy.stub() }), { user: SNAP_USER });
    cy.get('[data-cy="snap-group-check"]').should('be.visible');
    cy.get('[data-cy="snap-row-in-fridge"]').should('be.visible');
    freezeAnimations();

    cy.get('[data-cy="snap-review"]').matchImage(MATCH);
  });

  it('the sticky confirm bar sits above the tab bar at 390 px', () => {
    cy.viewport(PHONE.width, PHONE.height);
    stubProducts();
    // The review and the tab bar share one scrolling column, as they do in the app, so the bar's sticky offset is the real one.
    const scene = createElement(
      'div',
      { 'data-cy': 'sticky-scene', style: { width: `${String(PHONE.width)}px`, height: `${String(PHONE.height)}px`, overflowY: 'auto', position: 'relative' } },
      createElement(SnapReview, { scan: reviewScan(), onFinished: cy.stub(), onCancel: cy.stub() }),
      createElement(BottomTabBar, { session: TAB_SESSION, onLogout: () => undefined }),
    );
    mountConnected('en', scene, { user: SNAP_USER });
    cy.get('[data-cy="snap-review-bar"]').should('be.visible');
    cy.get('[data-cy="sticky-scene"]').scrollTo(0, 320);
    freezeAnimations();

    cy.get('[data-cy="tabbar"]').then(($tab) => {
      cy.get('[data-cy="snap-review-bar"]').then(($bar) => {
        const bar = $bar[0]!.getBoundingClientRect();
        const tab = $tab[0]!.getBoundingClientRect();
        expect(bar.bottom, 'the confirm bar ends above the tab bar').to.be.lte(tab.top + 1);
      });
    });
    cy.get('[data-cy="sticky-scene"]').matchImage(MATCH);
  });
});

describe('SnapMyFridge visual: the history with an expanded row', () => {
  it('the history list with the first scan expanded', () => {
    stubHistory(listPage(HISTORY_ITEMS, HISTORY_ITEMS.length));
    stubScanDetail('scan-1', historyDetail('scan-1'));
    mountConnected('en', createElement(SnapHistoryPage), { user: SNAP_USER });
    cy.get('[data-cy="snap-history-row"]').should('have.length', 3);
    cy.get('[data-cy="snap-history-row"]').eq(0).find('[data-cy="snap-history-open"]').click();
    cy.get('[data-cy="snap-history-detections"]').should('be.visible');
    freezeAnimations();

    cy.get('[data-cy="snap-history-page"]').matchImage(MATCH);
  });
});

describe('SnapMyFridge visual: the admin statistics tables at 390 px', () => {
  it('the summary and both tables on a phone, en', () => {
    cy.viewport(PHONE.width, PHONE.height);
    stubStats();
    mountConnected('en', createElement(ScanStatsPage), { user: ADMIN_SNAP_USER });
    cy.wait('@stats');
    cy.get('[data-cy="admin-scans-table"]').should('be.visible');
    freezeAnimations();

    cy.get('[data-cy="admin-scans"]').matchImage(MATCH);
  });
});
