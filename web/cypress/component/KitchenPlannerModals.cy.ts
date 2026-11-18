/// <reference types="cypress" />
// The planner's two dialogs, component level. Add ("Plan it" from a recipe or menu, or the day's add button): the picker
// asks for a dish, the date stops at the planner horizon (14 days for Pro), the servings field starts on the recipe's own
// count and a Set / Reset pair changes it (the request carries the count, or null). Move: the same day and slot keep the
// entry's position; another slot puts it at the end of that slot (10000); servings and the horizon work the same way; a
// day past the horizon that the server refuses shows its toast with the last plannable day. The clock is pinned to
// 2026-11-15 so "today" and the horizon are fixed. Requests are stubbed and their bodies asserted. Owner: qa-test.
import { createElement } from 'react';
import { AddEntryModal } from '../../src/features/kitchen/planner/AddEntryModal';
import { MoveEntryModal } from '../../src/features/kitchen/planner/MoveEntryModal';
import { addDays } from '../../src/features/kitchen/planner/plannerDates';
import { PRO_USER, stubPlans } from '../support/accountFixtures';
import { dashboardWith, menusResponse, planEntry, PINNED_NOW, recipeCard } from '../support/kitchenFixtures';
import { endSession, mountConnected } from '../support/mountConnected';

const SOUP = recipeCard('r-soup', 'Tomato soup', 'starter');
const PASTA = recipeCard('r-pasta', 'Pasta pomodoro', 'main');
const DAY = '2026-11-18';
const LAST_PLANNABLE = '2026-11-29';

function stubReads() {
  stubPlans();
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/menus' }, { body: menusResponse() });
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/recipes' }, { body: { items: [], submissionsLast24h: 0, dailyLimit: 5 } });
}

function stubAdd(status = 201) {
  cy.intercept({ method: 'POST', pathname: '/api/v1/me/meal-plan/entries' }, (req) => {
    req.reply({ statusCode: status, body: planEntry('e-new', String(req.body.date), req.body.slot, 0, PASTA, req.body.servings) });
  }).as('addEntry');
}

function stubMove(status = 200) {
  cy.intercept({ method: 'PUT', url: '**/api/v1/me/meal-plan/entries/*' }, (req) => {
    req.reply({ statusCode: status, body: planEntry('e-1', String(req.body.date), req.body.slot, Number(req.body.position), PASTA, req.body.servings) });
  }).as('moveEntry');
}

function mountAdd(target?: { kind: 'recipe'; id: string; title: string }) {
  cy.clock(Date.parse(PINNED_NOW), ['Date']);
  stubReads();
  stubAdd();
  return mountConnected('en', createElement(AddEntryModal, { date: DAY, slot: 'dinner', ...(target ? { target } : {}), onClose: cy.stub().as('onClose') }), {
    user: PRO_USER,
    dashboard: dashboardWith([SOUP, PASTA]),
  });
}

function mountMove(servings: number | null = null, position = 2, slot: 'dinner' | 'lunch' = 'dinner') {
  cy.clock(Date.parse(PINNED_NOW), ['Date']);
  stubReads();
  stubMove();
  const entry = planEntry('e-1', DAY, slot, position, PASTA, servings);
  return mountConnected('en', createElement(MoveEntryModal, { entry, title: PASTA.title, onClose: cy.stub().as('onClose') }), {
    user: PRO_USER,
    dashboard: dashboardWith([PASTA]),
  });
}

afterEach(() => {
  endSession();
});

describe('Planner add dialog', () => {
  it('without a dish, asks for one and sends nothing', () => {
    mountAdd();

    cy.dataCy('kitchen-planner-add-picker-item').should('have.length', 2);
    cy.dataCy('kitchen-planner-add-submit').click();

    cy.dataCy('kitchen-planner-add-pick-error').should('be.visible');
    cy.get('@addEntry.all').should('have.length', 0);
  });

  it('the date stops at the planner horizon: the last plannable day is 14 days after today', () => {
    mountAdd({ kind: 'recipe', id: SOUP.recipeId, title: SOUP.title });

    cy.dataCy('kitchen-planner-add-date').should('have.attr', 'max', addDays('2026-11-15', 14)).and('have.attr', 'max', LAST_PLANNABLE);
  });

  it('servings: Set starts at 4, the stepper changes the count, and the request carries it', () => {
    mountAdd({ kind: 'recipe', id: SOUP.recipeId, title: SOUP.title });

    cy.dataCy('kitchen-planner-add-servings-set').click();
    cy.dataCy('kitchen-planner-add-servings-stepper-value').should('contain.text', '4');
    cy.dataCy('kitchen-planner-add-servings-stepper-increment').click();
    cy.dataCy('kitchen-planner-add-servings-stepper-value').should('contain.text', '5');
    cy.dataCy('kitchen-planner-add-submit').click();

    cy.wait('@addEntry').its('request.body').should('include', { date: DAY, slot: 'dinner', servings: 5 });
    cy.dataCy('kitchen-planner-added-toast').should('exist');
    cy.get('@onClose').should('have.been.called');
  });

  it('servings: Reset returns to the recipe\'s own count, sent as null', () => {
    mountAdd({ kind: 'recipe', id: SOUP.recipeId, title: SOUP.title });

    cy.dataCy('kitchen-planner-add-servings-set').click();
    cy.dataCy('kitchen-planner-add-servings-reset').click();
    cy.dataCy('kitchen-planner-add-servings-set').should('be.visible');
    cy.dataCy('kitchen-planner-add-submit').click();

    cy.wait('@addEntry').its('request.body.servings').should('be.null');
  });
});

describe('Planner move dialog', () => {
  it('the same day and slot keep the position', () => {
    mountMove(null, 2);

    cy.dataCy('kitchen-planner-move-submit').click();

    cy.wait('@moveEntry').its('request.body').should('deep.include', { date: DAY, slot: 'dinner', position: 2, servings: null });
    cy.dataCy('kitchen-planner-moved-toast').should('exist');
  });

  it('another slot on the same day goes to the end of that slot (position 10000)', () => {
    mountMove(null, 2);

    cy.dataCy('kitchen-planner-move-slot').select('lunch');
    cy.dataCy('kitchen-planner-move-submit').click();

    cy.wait('@moveEntry').its('request.body').should('deep.include', { slot: 'lunch', position: 10000 });
  });

  it('servings: an entry on its own count can be set to a number, and the request carries it', () => {
    mountMove(null, 0);

    cy.dataCy('kitchen-planner-move-servings-set').click();
    cy.dataCy('kitchen-planner-move-servings-stepper-value').should('contain.text', '4');
    cy.dataCy('kitchen-planner-move-submit').click();

    cy.wait('@moveEntry').its('request.body.servings').should('equal', 4);
  });

  it('the date stops at the planner horizon', () => {
    mountMove();

    cy.dataCy('kitchen-planner-move-date').should('have.attr', 'max', LAST_PLANNABLE);
  });

  it('a day past the horizon that the server refuses shows the toast with the last plannable day', () => {
    cy.clock(Date.parse(PINNED_NOW), ['Date']);
    stubReads();
    cy.intercept({ method: 'PUT', url: '**/api/v1/me/meal-plan/entries/*' }, {
      statusCode: 409,
      headers: { 'content-type': 'application/problem+json' },
      body: {
        type: 'https://fridgefork.app/problems/conflict',
        title: 'Conflict',
        status: 409,
        code: 'planner-horizon-exceeded',
        plannerDaysAhead: 14,
        lastPlannableDate: LAST_PLANNABLE,
      },
    }).as('moveEntry');
    const entry = planEntry('e-1', DAY, 'dinner', 0, PASTA, null);
    mountConnected('en', createElement(MoveEntryModal, { entry, title: PASTA.title, onClose: cy.stub().as('onClose') }), {
      user: PRO_USER,
      dashboard: dashboardWith([PASTA]),
    });

    cy.dataCy('kitchen-planner-move-date').invoke('val', '2026-12-20').trigger('change');
    cy.dataCy('kitchen-planner-move-submit').click();

    cy.wait('@moveEntry');
    cy.dataCy('kitchen-error-toast').should('contain.text', '14');
    cy.get('@onClose').should('not.have.been.called');
  });
});
