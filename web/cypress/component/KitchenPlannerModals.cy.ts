/// <reference types="cypress" />
// The planner's two dialogs, component level. Add ("Plan it" from a recipe or menu, or the day's add button): the picker
// asks for a dish; a date past the planner horizon (14 days for Pro) is typed freely but shows the upgrade prompt and blocks
// the submit, and a 409 planner-horizon-exceeded opens the planner-horizon upsell; the optional time suggests a meal slot
// until the slot is chosen by hand and is sent as HH:mm:00 (null when empty); the servings field starts on the recipe's own
// count and a Set / Reset pair changes it (the request carries the count, or null). Move: the same day and slot keep the
// entry's position; another slot puts it at the end of that slot (10000); the entry's time is kept and resent, changed or
// cleared; servings and the horizon work the same way. The clock is pinned to 2026-11-15 so "today" and the horizon are
// fixed. Requests are stubbed and their bodies asserted. Owner: qa-test.
import { createElement } from 'react';
import { AddEntryModal } from '../../src/features/kitchen/planner/AddEntryModal';
import { MoveEntryModal } from '../../src/features/kitchen/planner/MoveEntryModal';
import { PRO_USER, stubPlans } from '../support/accountFixtures';
import { dashboardWith, menusResponse, planEntry, PINNED_NOW, recipeCard } from '../support/kitchenFixtures';
import { endSession, mountConnected } from '../support/mountConnected';

const SOUP = recipeCard('r-soup', 'Tomato soup', 'starter');
const PASTA = recipeCard('r-pasta', 'Pasta pomodoro', 'main');
const DAY = '2026-11-18';
const LAST_PLANNABLE = '2026-11-29';
const BEYOND = '2026-12-20';
const SOUP_TARGET = { kind: 'recipe', id: SOUP.recipeId, title: SOUP.title } as const;
const HORIZON_PROBLEM = {
  type: 'https://fridgefork.app/problems/conflict',
  title: 'Conflict',
  status: 409,
  code: 'planner-horizon-exceeded',
  plannerDaysAhead: 14,
  lastPlannableDate: LAST_PLANNABLE,
};

function stubReads() {
  stubPlans();
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/menus' }, { body: menusResponse() });
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/recipes' }, { body: { items: [], submissionsLast24h: 0, dailyLimit: 5 } });
}

function stubAdd(status = 201) {
  cy.intercept({ method: 'POST', pathname: '/api/v1/me/meal-plan/entries' }, (req) => {
    req.reply({
      statusCode: status,
      body: planEntry('e-new', String(req.body.date), req.body.slot, 0, PASTA, req.body.servings, req.body.time ?? null),
    });
  }).as('addEntry');
}

function stubMove(status = 200) {
  cy.intercept({ method: 'PUT', url: '**/api/v1/me/meal-plan/entries/*' }, (req) => {
    req.reply({
      statusCode: status,
      body: planEntry('e-1', String(req.body.date), req.body.slot, Number(req.body.position), PASTA, req.body.servings, req.body.time ?? null),
    });
  }).as('moveEntry');
}

function mountAdd(target?: { kind: 'recipe'; id: string; title: string }, meDelayMs?: number) {
  cy.clock(Date.parse(PINNED_NOW), ['Date']);
  stubReads();
  stubAdd();
  return mountConnected('en', createElement(AddEntryModal, { date: DAY, slot: 'dinner', ...(target ? { target } : {}), onClose: cy.stub().as('onClose') }), {
    user: PRO_USER,
    dashboard: dashboardWith([SOUP, PASTA]),
    ...(meDelayMs ? { meDelayMs } : {}),
  });
}

function mountMove(servings: number | null = null, position = 2, slot: 'dinner' | 'lunch' = 'dinner', time: string | null = null, meDelayMs?: number) {
  cy.clock(Date.parse(PINNED_NOW), ['Date']);
  stubReads();
  stubMove();
  const entry = planEntry('e-1', DAY, slot, position, PASTA, servings, time);
  return mountConnected('en', createElement(MoveEntryModal, { entry, title: PASTA.title, onClose: cy.stub().as('onClose') }), {
    user: PRO_USER,
    dashboard: dashboardWith([PASTA]),
    ...(meDelayMs ? { meDelayMs } : {}),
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

  describe('the planner horizon', () => {
    it('a date past it is typed freely, shows the upgrade prompt and blocks the submit', () => {
      mountAdd(SOUP_TARGET);

      cy.dataCy('kitchen-planner-add-date').should('not.have.attr', 'max');
      cy.dataCy('kitchen-plan-horizon-upsell').should('not.exist');
      cy.dataCy('kitchen-planner-add-date').clear().type(BEYOND);

      cy.dataCy('kitchen-plan-horizon-upsell').should('be.visible').and('contain.text', '14');
      cy.dataCy('kitchen-plan-horizon-upsell-cta').should('be.visible');
      cy.dataCy('kitchen-planner-add-submit').should('be.disabled');
      cy.get('@addEntry.all').should('have.length', 0);
    });

    it('a date past the horizon shows no prompt until GET /me has loaded, then the prompt appears', () => {
      mountAdd(SOUP_TARGET, 1500);

      cy.dataCy('kitchen-planner-add-date').clear().type(BEYOND);
      cy.dataCy('kitchen-plan-horizon-upsell').should('not.exist');

      cy.wait('@getMe');
      cy.dataCy('kitchen-plan-horizon-upsell').should('be.visible').and('contain.text', '14');
    });

    it('the last plannable day shows no prompt and can be submitted', () => {
      mountAdd(SOUP_TARGET);

      cy.dataCy('kitchen-planner-add-date').clear().type(LAST_PLANNABLE);

      cy.dataCy('kitchen-plan-horizon-upsell').should('not.exist');
      cy.dataCy('kitchen-planner-add-submit').should('not.be.disabled').click();
      cy.wait('@addEntry').its('request.body.date').should('equal', LAST_PLANNABLE);
    });

    it('moving the date back inside the horizon clears the prompt and enables the submit', () => {
      mountAdd(SOUP_TARGET);

      cy.dataCy('kitchen-planner-add-date').clear().type(BEYOND);
      cy.dataCy('kitchen-plan-horizon-upsell').should('exist');
      cy.dataCy('kitchen-planner-add-date').clear().type(DAY);

      cy.dataCy('kitchen-plan-horizon-upsell').should('not.exist');
      cy.dataCy('kitchen-planner-add-submit').should('not.be.disabled');
    });

    it('a 409 planner-horizon-exceeded from the server closes the dialog and opens the planner-horizon upsell', () => {
      mountAdd(SOUP_TARGET);
      cy.intercept({ method: 'POST', pathname: '/api/v1/me/meal-plan/entries' }, {
        statusCode: 409,
        headers: { 'content-type': 'application/problem+json' },
        body: HORIZON_PROBLEM,
      }).as('addRefused');

      cy.dataCy('kitchen-planner-add-submit').click();

      cy.wait('@addRefused');
      cy.get('@onClose').should('have.been.called');
      cy.get('@requestUpsell').should('have.been.calledWith', 'plannerHorizon');
    });
  });

  describe('the time of day', () => {
    it('no time is sent as null and the slot stays as it was', () => {
      mountAdd(SOUP_TARGET);

      cy.dataCy('kitchen-planner-add-submit').click();

      cy.wait('@addEntry').its('request.body').should('deep.include', { slot: 'dinner', time: null });
    });

    [
      ['09:00', 'breakfast'],
      ['12:00', 'lunch'],
      ['16:00', 'snack'],
      ['19:00', 'dinner'],
    ].forEach(([time, slot]) => {
      it(`a time of ${time} suggests the ${slot} slot and is sent as ${time}:00`, () => {
        mountAdd(SOUP_TARGET);

        cy.dataCy('kitchen-plan-time').type(time);

        cy.dataCy('kitchen-planner-add-slot').should('have.value', slot);
        cy.dataCy('kitchen-planner-add-submit').click();
        cy.wait('@addEntry').its('request.body').should('deep.include', { slot, time: `${time}:00` });
      });
    });

    it('a changed time moves the suggestion while the slot has not been chosen by hand', () => {
      mountAdd(SOUP_TARGET);

      cy.dataCy('kitchen-plan-time').type('09:00');
      cy.dataCy('kitchen-planner-add-slot').should('have.value', 'breakfast');
      cy.dataCy('kitchen-plan-time').clear().type('12:30');

      cy.dataCy('kitchen-planner-add-slot').should('have.value', 'lunch');
    });

    it('once the slot is chosen by hand, a later time no longer changes it', () => {
      mountAdd(SOUP_TARGET);

      cy.dataCy('kitchen-planner-add-slot').select('snack');
      cy.dataCy('kitchen-plan-time').type('09:00');

      cy.dataCy('kitchen-planner-add-slot').should('have.value', 'snack');
      cy.dataCy('kitchen-planner-add-submit').click();
      cy.wait('@addEntry').its('request.body').should('deep.include', { slot: 'snack', time: '09:00:00' });
    });
  });

  it('servings: Set starts at 4, the stepper changes the count, and the request carries it', () => {
    mountAdd(SOUP_TARGET);

    cy.dataCy('kitchen-planner-add-servings-set').click();
    cy.dataCy('kitchen-planner-add-servings-stepper-value').should('contain.text', '4');
    cy.dataCy('kitchen-planner-add-servings-stepper-increment').click();
    cy.dataCy('kitchen-planner-add-servings-stepper-value').should('contain.text', '5');
    cy.dataCy('kitchen-planner-add-submit').click();

    cy.wait('@addEntry').its('request.body').should('include', { date: DAY, slot: 'dinner', servings: 5 });
    cy.dataCy('kitchen-planner-added-toast').should('exist');
    cy.get('@onClose').should('have.been.called');
  });

  it("servings: Reset returns to the recipe's own count, sent as null", () => {
    mountAdd(SOUP_TARGET);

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

  it('a date past the planner horizon shows the upgrade prompt and blocks the submit', () => {
    mountMove();

    cy.dataCy('kitchen-planner-move-date').should('not.have.attr', 'max');
    cy.dataCy('kitchen-planner-move-date').clear().type(BEYOND);

    cy.dataCy('kitchen-plan-horizon-upsell').should('be.visible');
    cy.dataCy('kitchen-planner-move-submit').should('be.disabled');
    cy.get('@moveEntry.all').should('have.length', 0);
  });

  it('move: a date past the horizon shows no prompt until GET /me has loaded, then the prompt appears', () => {
    mountMove(null, 2, 'dinner', null, 1500);

    cy.dataCy('kitchen-planner-move-date').clear().type(BEYOND);
    cy.dataCy('kitchen-plan-horizon-upsell').should('not.exist');

    cy.wait('@getMe');
    cy.dataCy('kitchen-plan-horizon-upsell').should('be.visible');
    cy.dataCy('kitchen-planner-move-submit').should('be.disabled');
  });

  it('a 409 planner-horizon-exceeded closes the dialog and opens the planner-horizon upsell', () => {
    mountMove();
    cy.intercept({ method: 'PUT', url: '**/api/v1/me/meal-plan/entries/*' }, {
      statusCode: 409,
      headers: { 'content-type': 'application/problem+json' },
      body: HORIZON_PROBLEM,
    }).as('moveRefused');

    cy.dataCy('kitchen-planner-move-submit').click();

    cy.wait('@moveRefused');
    cy.get('@onClose').should('have.been.called');
    cy.get('@requestUpsell').should('have.been.calledWith', 'plannerHorizon');
  });

  describe('the time of day', () => {
    it('an entry with a time shows it and sends it again (HH:mm:00) on a plain move', () => {
      mountMove(null, 2, 'dinner', '19:30:00');

      cy.dataCy('kitchen-plan-time').should('have.value', '19:30');
      cy.dataCy('kitchen-planner-move-submit').click();

      cy.wait('@moveEntry').its('request.body').should('deep.include', { slot: 'dinner', position: 2, time: '19:30:00' });
    });

    it('changing the time sends the new time', () => {
      mountMove(null, 2, 'dinner', '19:30:00');

      cy.dataCy('kitchen-plan-time').clear().type('20:15');
      cy.dataCy('kitchen-planner-move-submit').click();

      cy.wait('@moveEntry').its('request.body.time').should('equal', '20:15:00');
    });

    it('clearing the time removes it: the request carries null', () => {
      mountMove(null, 2, 'dinner', '19:30:00');

      cy.dataCy('kitchen-plan-time').clear();
      cy.dataCy('kitchen-planner-move-submit').click();

      cy.wait('@moveEntry').its('request.body.time').should('be.null');
    });

    it('an entry without a time shows an empty field and sends null', () => {
      mountMove(null, 2);

      cy.dataCy('kitchen-plan-time').should('have.value', '');
      cy.dataCy('kitchen-planner-move-submit').click();

      cy.wait('@moveEntry').its('request.body.time').should('be.null');
    });

    it('a new time suggests a slot until the slot is chosen by hand', () => {
      mountMove(null, 2, 'dinner');

      cy.dataCy('kitchen-plan-time').type('09:00');
      cy.dataCy('kitchen-planner-move-slot').should('have.value', 'breakfast');
      cy.dataCy('kitchen-planner-move-slot').select('lunch');
      cy.dataCy('kitchen-plan-time').clear().type('19:00');

      cy.dataCy('kitchen-planner-move-slot').should('have.value', 'lunch');
    });
  });
});
