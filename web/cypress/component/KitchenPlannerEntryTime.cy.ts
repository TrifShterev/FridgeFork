/// <reference types="cypress" />
// The optional time of a planned entry is shown where the entry is shown: the day block and the week matrix of My Kitchen's
// planner (kitchen-planner-entry-time, in the UI language's short time format) and the company admin's read-only meal plan
// (company-mealplan-entry-time). An entry without a time shows no time element. Network stubbed. Owner: qa-test.
import { createElement } from 'react';
import { DayBlock } from '../../src/features/kitchen/planner/DayBlock';
import { WeekMatrix } from '../../src/features/kitchen/planner/WeekMatrix';
import { CompanyMealPlanPanel } from '../../src/features/company/CompanyMealPlanPanel';
import { COMPANY_ADMIN_USER } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, type Lang } from '../support/i18n';
import { planEntry, recipeCard } from '../support/kitchenFixtures';
import { endSession, mountConnected } from '../support/mountConnected';
import { mountApp } from '../support/mountApp';

const SOUP = recipeCard('r-soup', 'Tomato soup', 'starter');
const PASTA = recipeCard('r-pasta', 'Pasta pomodoro', 'main');
const DAY = '2026-11-18';

/** The short time the app prints for `hh:mm` in a language (the same Intl format the planner uses). */
function shown(lang: Lang, hours: number, minutes: number): string {
  return new Intl.DateTimeFormat(lang, { timeStyle: 'short' }).format(new Date(2000, 0, 1, hours, minutes));
}

function entries() {
  return [
    planEntry('e-timed', DAY, 'dinner', 0, SOUP, null, '19:30:00'),
    planEntry('e-plain', DAY, 'dinner', 1, PASTA, null, null),
  ];
}

afterEach(() => {
  endSession();
});

describe('Planner day block: the time of an entry', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: a timed entry shows its time, an untimed one shows none`, () => {
      mountApp(
        lang,
        createElement(DayBlock, {
          date: DAY,
          entries: entries(),
          locked: false,
          today: false,
          showHead: true,
          removingId: null,
          onOpenDay: () => undefined,
          onAdd: () => undefined,
          onMove: () => undefined,
          onRemove: () => undefined,
        }),
      );

      dc('kitchen-planner-entry').should('have.length', 2);
      dc('kitchen-planner-entry-time').should('have.length', 1).and('have.text', shown(lang, 19, 30));
      cy.get('[data-cy="kitchen-planner-entry"][data-entry-id="e-timed"]').find('[data-cy="kitchen-planner-entry-time"]').should('exist');
      cy.get('[data-cy="kitchen-planner-entry"][data-entry-id="e-plain"]').find('[data-cy="kitchen-planner-entry-time"]').should('not.exist');
    });
  });
});

describe('Planner week matrix: the time of an entry', () => {
  it('a timed entry shows its time, an untimed one shows none', () => {
    const days = ['2026-11-16', '2026-11-17', DAY, '2026-11-19', '2026-11-20', '2026-11-21', '2026-11-22'];
    mountConnected(
      'en',
      createElement(WeekMatrix, {
        days,
        entriesByDate: new Map([[DAY, entries()]]),
        todayDate: '2026-11-15',
        lastPlannable: '2026-11-29',
        removingId: null,
        onOpenDay: () => undefined,
        onAdd: () => undefined,
        onMove: () => undefined,
        onRemove: () => undefined,
      }),
    );

    dc('kitchen-planner-entry').should('have.length', 2);
    dc('kitchen-planner-entry-time').should('have.length', 1).and('have.text', shown('en', 19, 30));
    cy.get('[data-cy="kitchen-planner-entry"][data-entry-id="e-plain"]').find('[data-cy="kitchen-planner-entry-time"]').should('not.exist');
  });
});

describe('Company meal plan: the time of an entry', () => {
  const USER_ID = 'u-staff';
  const target = { kind: 'recipe', recipe: { recipeId: 'r-soup', slug: 'tomato-soup', title: 'Tomato soup' }, menu: null };

  it('shows the time of a timed entry and none for an untimed one', () => {
    cy.clock(Date.parse('2026-11-19T12:00:00Z'), ['Date']);
    cy.intercept({ method: 'GET', pathname: `/api/v1/company/users/${USER_ID}/meal-plan` }, {
      body: {
        from: '2026-11-19',
        to: '2026-12-02',
        plannerDaysAhead: 366,
        lastPlannableDate: '2027-11-19',
        entries: [
          { id: 'e1', date: '2026-11-20', slot: 'dinner', position: 0, servings: null, target, time: '19:30:00' },
          { id: 'e2', date: '2026-11-20', slot: 'lunch', position: 0, servings: null, target },
        ],
      },
    }).as('plan');
    mountConnected('en', createElement(CompanyMealPlanPanel, { userId: USER_ID }), { user: COMPANY_ADMIN_USER });

    cy.wait('@plan');
    dc('company-mealplan-entry').should('have.length', 2);
    dc('company-mealplan-entry-time').should('have.length', 1).and('contain.text', shown('en', 19, 30));
    dc('company-mealplan-slot-lunch').find('[data-cy="company-mealplan-entry-time"]').should('not.exist');
    dc('company-mealplan-slot-dinner').find('[data-cy="company-mealplan-entry-time"]').should('exist');
  });
});
