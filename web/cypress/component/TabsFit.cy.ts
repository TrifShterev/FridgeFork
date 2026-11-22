/// <reference types="cypress" />
// The tab bars of My Kitchen and of the Account page must not break a label into lines at phone widths (320, 360 and
// 480 px) in any language. A label that wraps ("Cookbook" / "s") is the defect this spec exists for, and a pixel
// baseline with a loose threshold let it through once, so the check is on the DOM: each tab's label is ONE line box
// (its text rectangles sit on one row), the tab does not overflow itself, and the page has no horizontal scroll.
// Owner: qa-test. Network is stubbed with cy.intercept; no server is reached.
import { createElement } from 'react';
import { AccountPage } from '../../src/features/account/AccountPage';
import { DashboardPage } from '../../src/features/dashboard/DashboardPage';
import { stubPlans, stubProviders } from '../support/accountFixtures';
import { LANGS, type Lang } from '../support/i18n';
import { endSession, EMPTY_DASHBOARD, mountConnected, USER } from '../support/mountConnected';

const WIDTHS = [320, 360, 480] as const;
const KITCHEN_TABS = ['recipes', 'menus', 'cookbooks', 'planner'] as const;
const ACCOUNT_TABS = ['profile', 'security', 'plan'] as const;

/** Distinct rows the text of an element occupies: 1 for a label on one line, more when it wraps. */
function lineBoxCount(element: HTMLElement): number {
  const range = element.ownerDocument.createRange();
  range.selectNodeContents(element);
  const rows = new Set<number>();
  Array.from(range.getClientRects()).forEach((rect) => {
    if (rect.width > 0 && rect.height > 0) rows.add(Math.round(rect.top));
  });
  return rows.size;
}

/** Asserts the label of each tab in a tab list is on one line and the tab does not overflow itself. */
function assertTabsFit(testId: string, ids: readonly string[]) {
  ids.forEach((id) => {
    cy.get(`[data-cy="${testId}-tab-${id}"]`).then(($tab) => {
      const tab = $tab[0] as HTMLElement;
      expect(lineBoxCount(tab), `the ${id} label lines`).to.equal(1);
      expect(tab.scrollWidth, `the ${id} tab scrollWidth`).to.be.at.most(tab.clientWidth);
    });
  });
}

function assertNoPageScroll() {
  cy.document().then((doc) => {
    expect(doc.documentElement.scrollWidth, 'document scrollWidth').to.be.at.most(doc.documentElement.clientWidth);
  });
}

function stubKitchen() {
  stubPlans();
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/menus' }, {
    body: { menus: [], savedMenuCount: 0, savedMenuLimit: 1, customMenuCount: 0, customMenuLimit: 0, hiddenCustomMenuCount: 0 },
  });
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/cookbooks' }, { body: { cookbooks: [], count: 0, limit: 0, hiddenCount: 0 } });
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/meal-plan' }, { body: { from: '2026-11-09', to: '2026-11-15', entries: [], plannerDaysAhead: 0, lastPlannableDate: null } });
}

function mountKitchen(lang: Lang) {
  return mountConnected(lang, createElement(DashboardPage), {
    user: USER,
    dashboard: EMPTY_DASHBOARD,
    route: { path: '/:lang/dashboard', entry: `/${lang}/dashboard?tab=menus` },
  });
}

function mountAccount(lang: Lang) {
  stubPlans();
  stubProviders([]);
  return mountConnected(lang, createElement(AccountPage), {
    user: USER,
    route: { path: '/:lang/account', entry: `/${lang}/account?tab=profile` },
  });
}

afterEach(() => {
  endSession();
});

describe('Tab bars at phone widths: My Kitchen', () => {
  WIDTHS.forEach((width) => {
    LANGS.forEach((lang) => {
      it(`${width} px, /${lang}: every My Kitchen tab label is one line, and the page does not scroll sideways`, () => {
        cy.viewport(width, 800);
        stubKitchen();
        mountKitchen(lang);

        cy.get('[data-cy="kitchen-tabs"] [role="tablist"]').should('be.visible');
        assertTabsFit('kitchen-tabs', KITCHEN_TABS);
        assertNoPageScroll();
      });
    });
  });
});

describe('Tab bars at phone widths: Account', () => {
  WIDTHS.forEach((width) => {
    LANGS.forEach((lang) => {
      it(`${width} px, /${lang}: every Account tab label is one line, and the page does not scroll sideways`, () => {
        cy.viewport(width, 800);
        mountAccount(lang);

        // The Account tabs are links in a nav now (no role=tablist): the nav is the container to wait for.
        cy.get('[data-cy="account-tabs"]').should('be.visible');
        assertTabsFit('account-tabs', ACCOUNT_TABS);
        assertNoPageScroll();
      });
    });
  });
});

describe('Tab bars at phone widths: the detector itself', () => {
  it('flags a label that wraps (a control: the check would have caught the word break)', () => {
    cy.viewport(360, 800);
    stubKitchen();
    mountKitchen('en');

    cy.get('[data-cy="kitchen-tabs-tab-cookbooks"]').should('be.visible');
    // Force the defect back in: the label wraps inside the word, as it did before the fix.
    cy.document().then((doc) => {
      const style = doc.createElement('style');
      style.textContent =
        '[data-cy="kitchen-tabs-tab-cookbooks"] { white-space: normal !important; overflow-wrap: anywhere !important; width: 40px !important; }';
      doc.head.appendChild(style);
    });
    cy.get('[data-cy="kitchen-tabs-tab-cookbooks"]').then(($tab) => {
      expect(lineBoxCount($tab[0] as HTMLElement)).to.be.greaterThan(1);
    });
  });
});
