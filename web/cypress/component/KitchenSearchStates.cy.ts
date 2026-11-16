/// <reference types="cypress" />
// My Kitchen search, every state of the results area: under two characters it asks for more and sends nothing; while the
// search is in flight the skeletons show; a failure shows the alert and a retry that fetches again; no match names the query;
// matches are grouped (recipes, menus, cookbooks) with their own headings and items. The search is read from ?q= on the
// dashboard; the network is stubbed and the held response is released by the spec. Owner: qa-test.
import { createElement } from 'react';
import { DashboardPage } from '../../src/features/dashboard/DashboardPage';
import { PRO_USER, stubPlans } from '../support/accountFixtures';
import { cookbooksResponse, cookbookSummary, customMenu, dashboardWith, menusResponse, recipeCard } from '../support/kitchenFixtures';
import { endSession, mountConnected } from '../support/mountConnected';

const SEARCH = '/api/v1/me/kitchen/search';

function stubPlanReads() {
  stubPlans();
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/menus' }, { body: menusResponse() });
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/cookbooks' }, { body: cookbooksResponse([]) });
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/recipes' }, { body: { items: [], submissionsLast24h: 0, dailyLimit: 5 } });
}

function mountSearch(q: string) {
  return mountConnected('en', createElement(DashboardPage), {
    user: PRO_USER,
    dashboard: dashboardWith([]),
    route: { path: '/:lang/dashboard', entry: `/en/dashboard?q=${encodeURIComponent(q)}` },
  });
}

const EMPTY_RESULT = { recipes: [], menus: [], cookbooks: [] };

const RESULT = {
  recipes: [recipeCard('r-soup', 'Tomato soup', 'starter', 25)],
  menus: [customMenu('m-week', 'Soup week', [{ recipe: recipeCard('r-soup', 'Tomato soup', 'starter'), course: 'starter' }])],
  cookbooks: [cookbookSummary('cb-soups', 'Soups for autumn', 3)],
};

afterEach(() => {
  endSession();
});

describe('My Kitchen search states', () => {
  it('under two characters the tabs stay, no results area opens and no search is sent', () => {
    stubPlanReads();
    cy.intercept({ method: 'GET', pathname: SEARCH }, { body: EMPTY_RESULT }).as('search');
    mountSearch('s');

    cy.dataCy('kitchen-tabs').should('be.visible');
    cy.dataCy('kitchen-search-results').should('not.exist');
    cy.dataCy('kitchen-search-hint').should('not.exist');
    cy.get('@search.all').should('have.length', 0);
  });

  it('a query of two characters starts the search', () => {
    stubPlanReads();
    cy.intercept({ method: 'GET', pathname: SEARCH }, { body: EMPTY_RESULT }).as('search');
    mountSearch('so');

    cy.wait('@search').its('request.query').should('include', { q: 'so' });
    cy.dataCy('kitchen-search-hint').should('not.exist');
  });

  it('while the search is in flight the skeletons show; the answer replaces them', () => {
    stubPlanReads();
    let release!: () => void;
    const held = new Promise<void>((resolve) => {
      release = resolve;
    });
    cy.intercept({ method: 'GET', pathname: SEARCH }, async (req) => {
      await held;
      req.reply({ body: RESULT });
    }).as('search');
    mountSearch('soup');

    cy.dataCy('kitchen-search-loading').should('be.visible');
    cy.dataCy('kitchen-search-results').should('not.exist');
    cy.then(() => {
      release();
    });
    cy.dataCy('kitchen-search-results').should('be.visible');
    cy.dataCy('kitchen-search-loading').should('not.exist');
  });

  it('a failed search shows the alert, and the retry asks again', () => {
    stubPlanReads();
    let calls = 0;
    cy.intercept({ method: 'GET', pathname: SEARCH }, (req) => {
      calls += 1;
      if (calls === 1) {
        req.reply({
          statusCode: 500,
          headers: { 'content-type': 'application/problem+json' },
          body: { type: 'https://fridgefork.app/problems/server-error', title: 'Server error', status: 500 },
        });
        return;
      }
      req.reply({ body: RESULT });
    }).as('search');
    mountSearch('soup');

    cy.dataCy('kitchen-search-error').should('have.attr', 'role', 'alert');
    cy.dataCy('kitchen-search-retry').click();

    cy.dataCy('kitchen-search-results').should('be.visible');
    cy.get('@search.all').should('have.length', 2);
  });

  it('no match says so and names the query', () => {
    stubPlanReads();
    cy.intercept({ method: 'GET', pathname: SEARCH }, { body: EMPTY_RESULT }).as('search');
    mountSearch('zzqx');

    cy.dataCy('kitchen-search-empty').should('be.visible').and('contain.text', 'zzqx');
    cy.dataCy('kitchen-search-results').should('not.exist');
  });

  it('matches are grouped: recipes, menus and cookbooks, each with its heading and its items', () => {
    stubPlanReads();
    cy.intercept({ method: 'GET', pathname: SEARCH }, { body: RESULT }).as('search');
    mountSearch('soup');

    cy.wait('@search').its('request.query').should('include', { q: 'soup' });
    cy.dataCy('kitchen-search-recipes').within(() => {
      cy.dataCy('kitchen-search-recipes-title').should('contain.text', '1');
      cy.dataCy('kitchen-search-recipe').should('have.length', 1).and('contain.text', 'Tomato soup');
    });
    cy.dataCy('kitchen-search-menus').within(() => {
      cy.dataCy('kitchen-search-menus-title').should('be.visible');
      cy.contains('Soup week').should('be.visible');
    });
    cy.dataCy('kitchen-search-cookbook').should('have.length', 1).and('contain.text', 'Soups for autumn');
  });
});
