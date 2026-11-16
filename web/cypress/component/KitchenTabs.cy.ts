/// <reference types="cypress" />
// My Kitchen's tabbed page (Recipes, Menus, Cookbooks, Planner): a Free account sees the locked cards on the three new
// tabs, a Pro account sees their content, and a deep link keeps the tab and the planner view (?tab=planner&view=month&date=).
// The network is stubbed with cy.intercept; no server is reached. Owner: qa-test.
import { createElement } from 'react';
import { DashboardPage } from '../../src/features/dashboard/DashboardPage';
import { PRO_USER, stubPlans } from '../support/accountFixtures';
import { LANGS, t, type Lang } from '../support/i18n';
import { USER } from '../support/mountConnected';
import { endSession, EMPTY_DASHBOARD, mountConnected } from '../support/mountConnected';

const DAY = '2026-11-15';

function stubKitchenApis() {
  stubPlans();
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/menus' }, {
    body: { menus: [], savedMenuCount: 0, savedMenuLimit: 1, customMenuCount: 0, customMenuLimit: 0, hiddenCustomMenuCount: 0 },
  }).as('getMenus');
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/cookbooks' }, {
    body: { cookbooks: [], count: 0, limit: 2, hiddenCount: 0 },
  }).as('getCookbooks');
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/meal-plan' }, (req) => {
    req.reply({
      from: req.query.from,
      to: req.query.to,
      entries: [],
      plannerDaysAhead: 14,
      lastPlannableDate: '2026-11-29',
    });
  }).as('getPlan');
}

function mountTab(lang: Lang, user: typeof USER, tab: string, query = '') {
  return mountConnected(lang, createElement(DashboardPage), {
    user,
    dashboard: EMPTY_DASHBOARD,
    route: { path: '/:lang/dashboard', entry: `/${lang}/dashboard?tab=${tab}${query}` },
  });
}

afterEach(() => {
  endSession();
});

describe('My Kitchen tabs: the four tabs of the page', () => {
  it('shows Recipes, Menus, Cookbooks and Planner, and Recipes is the default', () => {
    stubKitchenApis();
    mountConnected('en', createElement(DashboardPage), { user: USER, dashboard: EMPTY_DASHBOARD });

    cy.get('[data-cy="kitchen-tabs"]').should('be.visible');
    ['recipes', 'menus', 'cookbooks', 'planner'].forEach((id) => {
      cy.get(`[data-cy="kitchen-tabs-tab-${id}"]`).should('be.visible');
    });
    cy.get('[data-cy="dashboard-recipes"], [data-cy="dashboard-empty"]').should('exist');
  });

  it('clicking the Menus tab opens the menus panel', () => {
    stubKitchenApis();
    mountConnected('en', createElement(DashboardPage), { user: USER, dashboard: EMPTY_DASHBOARD });

    cy.get('[data-cy="kitchen-tabs-tab-menus"]').click();

    cy.get('[data-cy="dashboard-menus"]').should('be.visible');
  });
});

describe('My Kitchen tabs: a Free account', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: the Menus tab keeps its create button locked behind the plans`, () => {
      stubKitchenApis();
      mountTab(lang, USER, 'menus');

      cy.get('[data-cy="kitchen-menus-locked"]').should('be.visible');
      cy.get('[data-cy="kitchen-menus-locked-pro"]').should('have.attr', 'href').and('include', `/${lang}/pro`);
      cy.get('[data-cy="kitchen-menu-create"]').should('not.exist');
    });
  });

  it('the Cookbooks tab is locked too, and names the Pro plan', () => {
    stubKitchenApis();
    mountTab('en', USER, 'cookbooks');

    cy.get('[data-cy="kitchen-cookbooks-locked"]').should('be.visible');
    cy.get('[data-cy="kitchen-cookbooks-locked-pro"]').should('be.visible');
  });

  it('the Planner tab shows the locked card and no calendar', () => {
    stubKitchenApis();
    mountTab('en', USER, 'planner');

    cy.get('[data-cy="kitchen-planner-locked-card"]').should('be.visible');
    cy.get('[data-cy="kitchen-planner-locked-pro"]').should('be.visible');
    cy.get('[data-cy="kitchen-planner"]').should('not.exist');
  });
});

describe('My Kitchen tabs: a Pro account and the planner deep link', () => {
  it('a deep link to the month view opens the planner on that month and keeps the view', () => {
    stubKitchenApis();
    mountTab('en', PRO_USER, 'planner', `&view=month&date=${DAY}`);

    cy.wait('@getPlan');
    cy.get('[data-cy="kitchen-planner-month"]').should('be.visible');
    cy.get('[data-cy="kitchen-planner-title"]').should('contain.text', 'November');
    cy.get('[data-cy="kitchen-planner-locked-card"]').should('not.exist');
  });

  it('the planner views switch without leaving the tab', () => {
    stubKitchenApis();
    mountTab('en', PRO_USER, 'planner', `&view=week&date=${DAY}`);

    cy.get('[data-cy="kitchen-planner-view-quarter"]').click();

    cy.get('[data-cy="kitchen-planner-quarter"]').should('be.visible');
    cy.get('[data-cy="kitchen-planner-view-day"]').click();
    cy.get('[data-cy="kitchen-planner-day"]').should('exist');
  });

  it('a Pro account past the planner horizon sees the later days locked', () => {
    stubKitchenApis();
    mountTab('en', PRO_USER, 'planner', `&view=week&date=2026-12-01`);

    cy.get('[data-cy="kitchen-planner-week"]').should('be.visible');
    cy.get('[data-cy="kitchen-planner-locked-card"], [data-cy="kitchen-planner-locked"]').should('exist');
  });
});

describe('My Kitchen tabs: labels follow the language', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: the Planner tab label comes from the bundle`, () => {
      stubKitchenApis();
      mountConnected(lang, createElement(DashboardPage), { user: USER, dashboard: EMPTY_DASHBOARD });

      cy.get('[data-cy="kitchen-tabs-tab-planner"]').should('contain.text', t(lang, 'kitchen.tabs.planner'));
    });
  });
});
