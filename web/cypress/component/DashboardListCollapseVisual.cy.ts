/// <reference types="cypress" />
// Visual baselines of the My Kitchen shopping list with its show/hide toggle (visual-regression-cypress skill): the list
// collapsed (heading, count, toggle and the "N to buy" summary) on a desktop and on a 390 px phone, and the Finnish label.
// Create or refresh them only on purpose:
//   npm --prefix web exec cypress -- run --component --spec cypress/component/DashboardListCollapseVisual.cy.ts --expose "pluginVisualRegressionUpdateImages=true"
import { createElement } from 'react';
import { ShoppingList } from '../../src/features/shoppingList/ShoppingList';
import { freezeAnimations } from '../support/freezeAnimations';
import { endSession, mountConnected } from '../support/mountConnected';
import { BUTTER, MILK, OLIVES, TOMATO, listOf } from '../support/shoppingListFixtures';
import type { Lang } from '../support/i18n';

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  diffConfig: { includeAA: false },
} as const;

function mountCollapsed(lang: Lang, collapsed: boolean) {
  mountConnected(lang, createElement(ShoppingList, { variant: 'section', collapse: { collapsed, onToggle: () => undefined } }), {
    list: listOf([MILK, BUTTER, TOMATO, OLIVES]),
  });
  cy.get('[data-cy="dashboard-list-collapse"]').should('be.visible');
  freezeAnimations();
}

describe('Dashboard shopping list toggle visual baselines', () => {
  afterEach(endSession);

  it('desktop, en: collapsed, with the summary line', () => {
    cy.viewport(900, 500);
    mountCollapsed('en', true);

    cy.get('[data-cy="shopping-list"]').matchImage(MATCH);
  });

  it('desktop, fi: collapsed, the longest label', () => {
    cy.viewport(900, 500);
    mountCollapsed('fi', true);

    cy.get('[data-cy="shopping-list"]').matchImage(MATCH);
  });

  it('390 px phone, en: collapsed', () => {
    cy.viewport(390, 500);
    mountCollapsed('en', true);

    cy.get('[data-cy="shopping-list"]').matchImage(MATCH);
  });

  it('desktop, en: expanded, the heading row with Hide list', () => {
    cy.viewport(900, 900);
    mountCollapsed('en', false);
    cy.get('[data-cy="shopping-list-item"]').should('have.length', 4);

    cy.get('[data-cy="shopping-list"]').matchImage(MATCH);
  });
});
