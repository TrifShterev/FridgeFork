/// <reference types="cypress" />
// The kitchen (dashboard) after the plan rights rework: the count and limit lines for saved recipes and menus, the
// "N saved items are kept for you" banner when saves are hidden by a downgrade (with its upgrade link), and the Print
// button shown only when the plan may print a recipe at all. Stubbed network: the dashboard answer is the fixture. Owner: qa-test.
import { createElement } from 'react';
import { DashboardPage } from '../../src/features/dashboard/DashboardPage';
import { PRO_USER } from '../support/accountFixtures';
import { USER } from '../support/mountConnected';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected, EMPTY_DASHBOARD } from '../support/mountConnected';

function dashboard(patch: Record<string, unknown>) {
  return { ...EMPTY_DASHBOARD, ...patch };
}

// `tab` opens a My Kitchen tab through the URL (`?tab=menus`), as a deep link does.
function mountDashboard(lang: Lang, user: typeof USER, body: unknown, tab?: 'menus' | 'cookbooks' | 'planner') {
  const route = tab ? { path: '/:lang/dashboard', entry: `/${lang}/dashboard?tab=${tab}` } : undefined;
  if (tab === 'menus') {
    // The Menus tab reads GET /me/menus (saved and custom together) for its counts; the counts mirror the dashboard fixture.
    const counts = body as { savedMenuCount: number; savedMenuLimit: number | null };
    cy.intercept({ method: 'GET', pathname: '/api/v1/me/menus' }, {
      body: {
        menus: [],
        savedMenuCount: counts.savedMenuCount,
        savedMenuLimit: counts.savedMenuLimit,
        customMenuCount: 0,
        customMenuLimit: 0,
        hiddenCustomMenuCount: 0,
      },
    });
  }
  return mountConnected(lang, createElement(DashboardPage), { user, dashboard: body, route });
}

afterEach(() => {
  endSession();
});

describe('Dashboard: saved recipe and menu counts against the plan limit', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: a Free account at its one saved recipe sees the count and the limit`, () => {
      mountDashboard(lang, USER, dashboard({ savedRecipeCount: 1, savedRecipeLimit: 1 }));

      dc('dashboard-count').should('have.text', t(lang, 'dashboard.countLimit', { count: 1, limit: 1 }));
    });
  });

  it('a Pro account with room sees its count against three, and the menus line too', () => {
    mountDashboard('en', PRO_USER, dashboard({ savedRecipeCount: 2, savedRecipeLimit: 3, savedMenuCount: 1, savedMenuLimit: 3 }), 'menus');

    dc('dashboard-count').should('have.text', t('en', 'dashboard.countLimit', { count: 2, limit: 3 }));
    dc('dashboard-menus-count').should('have.text', t('en', 'dashboard.menusCountLimit', { count: 1, limit: 3 }));
  });

  it('a Premium or Admin account (no cap) sees the plain count', () => {
    mountDashboard('en', PRO_USER, dashboard({ savedRecipeCount: 5, savedRecipeLimit: null, savedMenuCount: 4, savedMenuLimit: null }), 'menus');

    dc('dashboard-count').should('have.text', t('en', 'dashboard.count', { count: 5 }));
    dc('dashboard-menus-count').should('have.text', t('en', 'dashboard.menusCount', { count: 4 }));
  });

  it('no hidden banner when nothing is hidden', () => {
    mountDashboard('en', USER, dashboard({}));

    dc('dashboard-hidden-banner').should('not.exist');
  });
});

describe('Dashboard: saves kept after a downgrade', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: the banner says how many are kept and links to the plans`, () => {
      mountDashboard(lang, USER, dashboard({ hiddenCount: { recipes: 2, menus: 1, total: 3 } }));

      dc('dashboard-hidden-banner').should('be.visible').and('contain.text', t(lang, 'dashboard.hiddenBanner', { count: 3 }));
      dc('dashboard-hidden-banner-upgrade').should('have.attr', 'href', `/${lang}/pro?plan=pro`);
    });
  });
});

describe('Dashboard: the Print button follows the plan', () => {
  it('a Free account has no Print button on the dashboard (no recipe may be printed)', () => {
    mountDashboard('en', USER, dashboard({}));

    dc('dashboard-page').should('be.visible');
    dc('dashboard-print').should('not.exist');
  });

});
