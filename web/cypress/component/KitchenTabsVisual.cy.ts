/// <reference types="cypress" />
// Visual baselines of My Kitchen's tab bar (visual-regression-cypress skill): the tab list alone (not the panel under it)
// on a 360 px phone and on a 1280 px desktop, with the Menus tab open for a Free account (locked card), and the Planner
// tab with the Bulgarian labels, which are the longest, on 360 px. Baselines live in __image_snapshots__.
//
// The comparison is scoped to the tab list and tight (0.2 % of its pixels, the plugin default is 1 % of the whole
// element): the first version compared the whole block, panel included, at 1 %, and a label that wrapped ("Cookbook" /
// "s") stayed under it. The DOM checks in TabsFit.cy.ts are the stricter guard against word breaks; this spec guards
// the look.
//
// Create or refresh the baselines only on purpose (the update flag overwrites them without comparing):
//   npm --prefix web exec cypress -- run --component --spec cypress/component/KitchenTabsVisual.cy.ts --expose "pluginVisualRegressionUpdateImages=true"
import { createElement } from 'react';
import { DashboardPage } from '../../src/features/dashboard/DashboardPage';
import { stubPlans } from '../support/accountFixtures';
import { EMPTY_DASHBOARD, endSession, mountConnected, USER } from '../support/mountConnected';
import type { Lang } from '../support/i18n';

const TAB_LIST = '[data-cy="kitchen-tabs"] [role="tablist"]';

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  maxDiffThreshold: 0.002,
  diffConfig: { includeAA: false },
} as const;

function stubKitchen() {
  // The locked cards quote the plan limits (GET /plans), so the fixture answers with the real numbers.
  stubPlans();
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/menus' }, {
    body: { menus: [], savedMenuCount: 0, savedMenuLimit: 1, customMenuCount: 0, customMenuLimit: 0, hiddenCustomMenuCount: 0 },
  });
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/cookbooks' }, { body: { cookbooks: [], count: 0, limit: 0, hiddenCount: 0 } });
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/meal-plan' }, { body: { from: '2026-11-09', to: '2026-11-15', entries: [], plannerDaysAhead: 0, lastPlannableDate: null } });
}

function mountAt(lang: Lang, tab: string) {
  return mountConnected(lang, createElement(DashboardPage), {
    user: USER,
    dashboard: EMPTY_DASHBOARD,
    route: { path: '/:lang/dashboard', entry: `/${lang}/dashboard?tab=${tab}` },
  });
}

afterEach(() => {
  endSession();
});

describe('My Kitchen tab bar visual baselines', () => {
  it('360 px phone, English, the Menus tab open for a Free account', () => {
    cy.viewport(360, 800);
    stubKitchen();
    mountAt('en', 'menus');

    cy.get('[data-cy="kitchen-menus-locked"]').should('be.visible');
    cy.get(TAB_LIST).should('be.visible');

    cy.get(TAB_LIST).matchImage(MATCH);
  });

  it('1280 px desktop, English, the Recipes tab open', () => {
    cy.viewport(1280, 800);
    stubKitchen();
    mountAt('en', 'recipes');

    cy.get(TAB_LIST).should('be.visible');

    cy.get(TAB_LIST).matchImage(MATCH);
  });

  it('360 px phone, Bulgarian, the Planner tab locked: the longest labels fit on one line', () => {
    cy.viewport(360, 800);
    stubKitchen();
    mountAt('bg', 'planner');

    cy.get('[data-cy="kitchen-planner-locked-card"]').should('be.visible');
    cy.get(TAB_LIST).matchImage(MATCH);
  });
});
