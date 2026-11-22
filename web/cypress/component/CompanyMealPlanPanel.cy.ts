// features/company/CompanyMealPlanPanel: the member's meal plan for a date range, read-only. The range starts today and
// covers two weeks, an empty plan says so, entries are grouped per day and slot with recipes as links and menus marked as
// such, a member whose plan has no planner (403 feature-requires-pro) gets a note instead of an error, a bad range sends no
// request, and nothing in the panel changes the plan. All three languages. Network stubbed. Owner: qa-test.
import { createElement } from 'react';
import { CompanyMealPlanPanel } from '../../src/features/company/CompanyMealPlanPanel';
import { COMPANY_ADMIN_USER, problemResponse } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

const USER_ID = 'u-staff';
const PLAN = `/api/v1/company/users/${USER_ID}/meal-plan`;
const NOW = Date.parse('2026-11-19T12:00:00Z');

function entry(id: string, date: string, slot: string, target: Record<string, unknown>, servings: number | null = null) {
  return { id, date, slot, position: 0, servings, target };
}

const RECIPE_TARGET = { kind: 'recipe', recipe: { recipeId: 'r-soup', slug: 'tomato-soup', title: 'Tomato soup' }, menu: null };
const MENU_TARGET = { kind: 'menu', recipe: null, menu: { id: 'm-dinner', kind: 'custom', name: 'Dinner', theme: null, items: [], totalMinutes: 60, isComplete: true, createdAt: '2026-11-01T10:00:00Z', updatedAt: '2026-11-01T10:00:00Z', missing: [] } };

function body(entries: unknown[]) {
  return { from: '2026-11-19', to: '2026-12-02', entries, plannerDaysAhead: 366, lastPlannableDate: '2027-11-19' };
}

function mountPanel(lang: Lang = 'en') {
  cy.clock(NOW, ['Date']);
  return mountConnected(lang, createElement(CompanyMealPlanPanel, { userId: USER_ID }), { user: COMPANY_ADMIN_USER });
}

afterEach(() => {
  endSession();
});

describe('Company: a member meal plan', () => {
  it('asks for two weeks starting today', () => {
    cy.intercept({ method: 'GET', pathname: PLAN }, { body: body([]) }).as('plan');
    mountPanel();

    cy.wait('@plan').its('request.query').should('deep.include', { from: '2026-11-19', to: '2026-12-02' });
  });

  it('says so when the range holds no entries', () => {
    cy.intercept({ method: 'GET', pathname: PLAN }, { body: body([]) }).as('plan');
    mountPanel();

    dc('company-mealplan-empty').should('have.text', t('en', 'company.mealPlan.empty'));
    dc('company-mealplan-days').should('not.exist');
  });

  it('groups the entries per day and slot; recipes link to the recipe, menus are marked, servings are shown', () => {
    cy.intercept(
      { method: 'GET', pathname: PLAN },
      {
        body: body([
          entry('e1', '2026-11-20', 'dinner', RECIPE_TARGET, 6),
          entry('e2', '2026-11-20', 'lunch', MENU_TARGET),
          entry('e3', '2026-11-22', 'dinner', RECIPE_TARGET),
        ]),
      },
    ).as('plan');
    mountPanel();

    cy.wait('@plan');
    dc('company-mealplan-day').should('have.length', 2);
    cy.get('[data-cy="company-mealplan-day"][data-date="2026-11-20"]').within(() => {
      dc('company-mealplan-entry').should('have.length', 2);
      dc('company-mealplan-slot-lunch').should('contain.text', 'Dinner').and('contain.text', t('en', 'kitchen.planner.menuKind'));
      dc('company-mealplan-slot-dinner').should('contain.text', 'Tomato soup').and('contain.text', t('en', 'recipeCard.servings', { count: 6 }));
      dc('company-mealplan-slot-dinner').find('a').should('have.attr', 'href', '/en/recipes/tomato-soup');
    });
  });

  it('a member without the planner (403 feature-requires-pro) gets a note, not an error', () => {
    cy.intercept({ method: 'GET', pathname: PLAN }, problemResponse(403, 'forbidden', { code: 'feature-requires-pro' })).as('plan');
    mountPanel();

    cy.wait('@plan');
    dc('company-mealplan-no-planner').should('have.text', t('en', 'company.mealPlan.noPlanner'));
    dc('company-mealplan-empty').should('not.exist');
  });

  it('shows a skeleton while loading', () => {
    cy.intercept({ method: 'GET', pathname: PLAN }, { body: body([]), delay: 1000 }).as('plan');
    mountPanel();

    dc('company-mealplan-loading').should('exist');
  });

  it('a range that ends before it starts is shown as a problem and nothing is requested', () => {
    cy.intercept({ method: 'GET', pathname: PLAN }, { body: body([]) }).as('plan');
    mountPanel();
    cy.wait('@plan');
    cy.get('@plan.all').should('have.length', 1);

    dc('company-mealplan-range-to').clear().type('2026-11-01');

    cy.contains(t('en', 'company.range.order', { max: 100 })).should('be.visible');
    cy.get('@plan.all').should('have.length', 1);
  });

  it('has no control that changes the plan', () => {
    cy.intercept({ method: 'GET', pathname: PLAN }, { body: body([entry('e1', '2026-11-20', 'dinner', RECIPE_TARGET)]) }).as('plan');
    mountPanel();

    cy.wait('@plan');
    for (const control of ['kitchen-planner-add', 'kitchen-planner-remove', 'kitchen-planner-move', 'kitchen-planner-entry-remove']) {
      dc(control).should('not.exist');
    }
    cy.get('[data-cy="company-mealplan"] button').should('not.exist');
  });

  for (const lang of LANGS) {
    it(`${lang}: the title and the slot names are localized`, () => {
      cy.intercept({ method: 'GET', pathname: PLAN }, { body: body([entry('e1', '2026-11-20', 'dinner', RECIPE_TARGET)]) }).as('plan');
      mountPanel(lang);

      cy.wait('@plan');
      dc('company-mealplan').should('contain.text', t(lang, 'company.mealPlan.title'));
      dc('company-mealplan-slot-dinner').should('contain.text', t(lang, 'kitchen.slot.dinner'));
    });
  }
});
