/// <reference types="cypress" />
// Visual baselines of the planner's three views: the month grid, the quarter (three months side by side) and the week with
// a day that stacks several slots (breakfast to snack) on a phone. The clock is pinned to 2026-11-15 and the account is Pro
// with a 14-day horizon, so the days after 2026-11-29 are locked in the snapshot. Baselines live in __image_snapshots__.
// Create or refresh them only on purpose:
//   npm --prefix web exec cypress -- run --component --spec cypress/component/KitchenPlannerVisual.cy.ts --expose "pluginVisualRegressionUpdateImages=true"
import { createElement } from 'react';
import { DashboardPage } from '../../src/features/dashboard/DashboardPage';
import { PRO_USER, stubPlans } from '../support/accountFixtures';
import { dashboardWith, menusResponse, cookbooksResponse, planEntry, planResponse, PINNED_NOW, recipeCard } from '../support/kitchenFixtures';
import { freezeAnimations } from '../support/freezeAnimations';
import { endSession, mountConnected } from '../support/mountConnected';

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  maxDiffThreshold: 0.002,
  diffConfig: { includeAA: false },
} as const;

const OATS = recipeCard('r-oats', 'Overnight oats', 'main', 10);
const SOUP = recipeCard('r-soup', 'Tomato soup', 'starter', 25);
const PASTA = recipeCard('r-pasta', 'Pasta pomodoro', 'main', 20);
const POTATO = recipeCard('r-potato', 'Potatoes with eggs and cheese', 'main', 40);
const CAKE = recipeCard('r-cake', 'Lemon cake', 'dessert', 60);
const TEA = recipeCard('r-tea', 'Mint tea', 'side', 5);

/** Entries across November: one day stacks four slots, another a snack and a dinner, a third a single planned menu-sized dinner. */
const ENTRIES = [
  planEntry('e1', '2026-11-16', 'breakfast', 0, OATS),
  planEntry('e2', '2026-11-16', 'lunch', 0, SOUP, 4),
  planEntry('e3', '2026-11-16', 'dinner', 0, PASTA),
  planEntry('e4', '2026-11-16', 'dinner', 1, POTATO, 6),
  planEntry('e5', '2026-11-16', 'snack', 0, TEA),
  planEntry('e6', '2026-11-18', 'snack', 0, TEA),
  planEntry('e7', '2026-11-18', 'dinner', 0, CAKE),
  planEntry('e8', '2026-11-20', 'lunch', 0, SOUP),
];

function stubKitchen() {
  stubPlans();
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/menus' }, { body: menusResponse() });
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/cookbooks' }, { body: cookbooksResponse([]) });
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/recipes' }, { body: { items: [], submissionsLast24h: 0, dailyLimit: 5 } });
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/meal-plan' }, (req) => {
    req.reply(planResponse(String(req.query.from), String(req.query.to), ENTRIES, 14, '2026-11-29'));
  });
}

function mountPlanner(lang: 'bg' | 'en' | 'fi', view: 'month' | 'quarter' | 'week', width: number) {
  cy.clock(Date.parse(PINNED_NOW), ['Date']);
  cy.viewport(width, view === 'month' ? 1300 : 900);
  stubKitchen();
  return mountConnected(lang, createElement(DashboardPage), {
    user: PRO_USER,
    dashboard: dashboardWith([SOUP, PASTA]),
    route: { path: '/:lang/dashboard', entry: `/${lang}/dashboard?tab=planner&view=${view}&date=2026-11-16` },
  });
}

afterEach(() => {
  endSession();
});

describe('My Kitchen planner visual baselines', () => {
  it('month view, 1280 px desktop, English: the grid with its entries and the days past the horizon locked', () => {
    mountPlanner('en', 'month', 1280);

    cy.dataCy('kitchen-planner-month').should('be.visible');
    freezeAnimations();
    cy.dataCy('kitchen-planner-month').first().matchImage({ ...MATCH, title: 'Planner month view 1280 px English' });
  });

  it('quarter view, 1280 px desktop, English: three months side by side', () => {
    mountPlanner('en', 'quarter', 1280);

    cy.dataCy('kitchen-planner-quarter').should('be.visible');
    freezeAnimations();
    cy.dataCy('kitchen-planner-quarter').matchImage(MATCH);
  });

  it('week view, 360 px phone, English: a day stacks breakfast, lunch, dinner and snack', () => {
    mountPlanner('en', 'week', 360);

    cy.dataCy('kitchen-planner-week').should('be.visible');
    freezeAnimations();
    cy.dataCy('kitchen-planner-week').matchImage(MATCH);
  });
});
