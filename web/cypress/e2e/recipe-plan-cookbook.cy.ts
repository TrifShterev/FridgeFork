// "Plan it!" and "Add to cookbook" on the recipe page, end to end against the real API (the E2E seed, nothing external).
// A Pro account plans a recipe it has NOT saved at 19:30 and finds it, with its time, in the planner (planning needs no
// save, so the Saved button stays off); the same account adds an unsaved recipe to a cookbook it creates in the dialog, and
// the Saved button turns on (the add saved the recipe). A Free account clicking either button gets the Pro upsell dialog,
// a guest is sent to the plans page with the save gate. Data: the seeded Pro (E2E_PRO) and Free (E2E_USER) accounts and
// the seeded potato-egg recipe. The Pro account is reset first (saved recipes, fridge, list), and what the spec makes (the
// planned entry of this recipe, cookbooks named with the "QA Plan Cookbook" prefix) is removed before and after each test, so a
// rerun starts from the same state. Owner: qa-test.
import { apiLogin, signInThroughForm } from '../support/auth';
import { E2E_PRO, E2E_USER, POTATO_EGG_RECIPE } from '../support/e2eData';
import { t } from '../support/i18n';
import { freshAccount } from '../support/shoppingListApi';

const RECIPE_URL = `/en/recipes/${POTATO_EGG_RECIPE.slug}`;
const PREFIX = 'QA Plan Cookbook';
const RUN = Date.now().toString(36);
const BOOK = `${PREFIX} ${RUN}`;

interface PlanBody {
  entries: { id: string; date: string; slot: string; time: string | null; target: { recipe: { recipeId: string } | null } }[];
}

/** Local calendar date as `yyyy-MM-dd` (what the app treats as today). */
function today(offsetDays = 0): string {
  const date = new Date();
  date.setDate(date.getDate() + offsetDays);
  const pad = (value: number) => String(value).padStart(2, '0');
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
}

/** Removes what this spec made for the Pro account: planned entries of the recipe, and the QA cookbooks. */
function cleanKitchen(token: string): void {
  const headers = { Authorization: `Bearer ${token}` };
  cy.request<{ id: string }>({ url: `/api/v1/recipes/${POTATO_EGG_RECIPE.slug}`, qs: { lang: 'en' } }).its('body.id').then((recipeId) => {
    cy.request<PlanBody>({ url: `/api/v1/me/meal-plan?from=${today(-2)}&to=${today(3)}`, headers }).then(({ body }) => {
      body.entries
        .filter((entry) => entry.target.recipe?.recipeId === recipeId)
        .forEach((entry) => {
          cy.request({ method: 'DELETE', url: `/api/v1/me/meal-plan/entries/${entry.id}`, headers });
        });
    });
    // Adding to a cookbook saves the recipe on the way; the shared Pro account must not keep it (Pro saved cap is 3).
    cy.request({ method: 'DELETE', url: `/api/v1/me/saved-recipes/${recipeId}`, headers });
  });
  cy.request<{ cookbooks: { id: string; name: string }[] }>({ url: '/api/v1/me/cookbooks', headers }).then(({ body }) => {
    body.cookbooks
      .filter((book) => book.name.startsWith(PREFIX))
      .forEach((book) => {
        cy.request({ method: 'DELETE', url: `/api/v1/me/cookbooks/${book.id}`, headers });
      });
  });
}

describe('Recipe page: Plan it and Add to cookbook (E2E): a Pro account', () => {
  beforeEach(() => {
    freshAccount(E2E_PRO).then(cleanKitchen);
    signInThroughForm('en', E2E_PRO);
  });

  afterEach(() => {
    apiLogin(E2E_PRO).then(cleanKitchen);
  });

  it('plans an unsaved recipe at 19:30 and sees it with its time in the planner, the recipe still not saved', () => {
    cy.visit(RECIPE_URL);
    cy.dataCy('recipe-save').should('have.attr', 'aria-pressed', 'false');
    // The buttons stay disabled (aria-busy) until GET /me has answered; a click before that would open the guest-default upsell.
    cy.dataCy('kitchen-recipe-plan').should('be.visible').and('not.be.disabled').click();

    cy.dataCy('kitchen-planner-add').should('be.visible');
    cy.dataCy('kitchen-planner-add-picker-item').should('not.exist');
    cy.dataCy('kitchen-plan-time').type('19:30');
    cy.dataCy('kitchen-planner-add-slot').should('have.value', 'dinner');
    cy.dataCy('kitchen-planner-add-date').invoke('val').then((date) => {
      cy.intercept({ method: 'POST', pathname: '/api/v1/me/meal-plan/entries' }).as('plan');
      cy.dataCy('kitchen-planner-add-submit').click();
      cy.wait('@plan').its('response.statusCode').should('eq', 201);
      cy.dataCy('kitchen-planner-added-toast').should('exist');

      cy.dataCy('recipe-save').should('have.attr', 'aria-pressed', 'false');

      cy.visit(`/en/dashboard?tab=planner&view=week&date=${String(date)}`);
      cy.dataCy('kitchen-planner-week').should('contain.text', POTATO_EGG_RECIPE.titles.en);
      cy.dataCy('kitchen-planner-entry-time').should('have.length', 1).and('contain.text', '7:30');
    });
    apiLogin(E2E_PRO).then((token) => {
      cy.request<PlanBody>({ url: `/api/v1/me/meal-plan?from=${today(-2)}&to=${today(3)}`, headers: { Authorization: `Bearer ${token}` } })
        .its('body.entries')
        .then((entries) => {
          const planned = entries.filter((entry) => entry.time === '19:30:00');
          expect(planned, 'the 19:30 entry').to.have.length(1);
          expect(planned[0]?.slot).to.equal('dinner');
        });
    });
  });

  it('adds an unsaved recipe to a cookbook created in the dialog, and the Saved button turns on', () => {
    cy.visit(RECIPE_URL);
    cy.dataCy('recipe-save').should('have.attr', 'aria-pressed', 'false');
    cy.dataCy('kitchen-recipe-add-to-cookbook').should('be.visible').and('not.be.disabled').click();

    cy.dataCy('kitchen-add-to-cookbook').should('be.visible');
    cy.dataCy('kitchen-add-to-cookbook-new-fields').should('be.visible');
    cy.dataCy('kitchen-add-to-cookbook-submit').should('contain.text', t('en', 'kitchen.addToCookbook.createAndAdd')).and('be.disabled');
    cy.dataCy('kitchen-add-to-cookbook-new-name').type(BOOK);
    cy.intercept({ method: 'POST', pathname: '/api/v1/me/cookbooks/recipe-entries' }).as('addToBook');
    cy.dataCy('kitchen-add-to-cookbook-submit').click();

    cy.wait('@addToBook').its('response.statusCode').should('eq', 201);
    cy.dataCy('kitchen-cookbook-added-toast').should('contain.text', BOOK);
    cy.dataCy('recipe-save').should('have.attr', 'aria-pressed', 'true').and('contain.text', t('en', 'recipeCard.saved'));

    // The cookbook holds the recipe.
    cy.visit('/en/dashboard?tab=cookbooks');
    cy.contains('[data-cy="kitchen-cookbooks-list"] li', BOOK).should('exist');
  });
});

describe('Recipe page: Plan it and Add to cookbook (E2E): a Free account', () => {
  beforeEach(() => {
    signInThroughForm('en', E2E_USER);
    cy.visit(RECIPE_URL);
  });

  it('Plan it opens the Pro upsell dialog, and it can be dismissed', () => {
    cy.dataCy('kitchen-recipe-plan').should('be.visible').and('not.be.disabled').click();

    cy.dataCy('pro-upsell').should('be.visible').and('contain.text', t('en', 'upsell.plannerTitle'));
    cy.dataCy('pro-upsell-link').should('have.attr', 'href').and('include', '/en/pro');
    cy.dataCy('kitchen-planner-add').should('not.exist');
    cy.dataCy('pro-upsell-dismiss').click();
    cy.dataCy('pro-upsell').should('not.exist');
  });

  it('Add to cookbook opens the Pro upsell dialog, and it can be dismissed', () => {
    cy.dataCy('kitchen-recipe-add-to-cookbook').should('be.visible').and('not.be.disabled').click();

    cy.dataCy('pro-upsell').should('be.visible').and('contain.text', t('en', 'upsell.cookbooksTitle'));
    cy.dataCy('kitchen-add-to-cookbook').should('not.exist');
    cy.dataCy('pro-upsell-dismiss').click();
    cy.dataCy('pro-upsell').should('not.exist');
  });
});

describe('Recipe page: Plan it and Add to cookbook (E2E): a guest', () => {
  beforeEach(() => {
    cy.visit(RECIPE_URL);
  });

  it('Plan it is sent to the plans page with the save gate', () => {
    cy.dataCy('kitchen-recipe-plan').should('be.visible').click();

    cy.location('pathname').should('eq', '/en/pro');
    cy.location('search').should('contain', 'gate=save');
    cy.dataCy('pro-gate').should('be.visible');
    cy.dataCy('kitchen-planner-add').should('not.exist');
  });

  it('Add to cookbook is sent to the plans page with the save gate', () => {
    cy.dataCy('kitchen-recipe-add-to-cookbook').should('be.visible').click();

    cy.location('pathname').should('eq', '/en/pro');
    cy.location('search').should('contain', 'gate=save');
    cy.dataCy('pro-gate').should('be.visible');
    cy.dataCy('kitchen-add-to-cookbook').should('not.exist');
  });
});
