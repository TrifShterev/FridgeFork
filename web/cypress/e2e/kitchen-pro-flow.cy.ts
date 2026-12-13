// My Kitchen, the Pro journey end to end against the real API (the E2E seed, the fake AI, nothing external): a Pro account
// builds a custom menu from its saved recipes, puts it in a cookbook, plans it for a day, adds the planned week to the shopping
// list and finds the menu and the cookbook by search; a custom menu past the plan cap (19) is refused with a toast; a day past
// the planner horizon is refused with a toast; a saved menu is renamed and its name cleared (the theme title comes back).
// Data: the seeded Pro account (E2E_PRO). The saved menu is made through the API (PUT /me/saved-menus, its id from the
// cypress.config.ts savedMenuKey task). Everything this spec creates is named with the "QA Kitchen" prefix and the
// dates are in 2026-11-16 .. 2026-12-31; a cleanup before and after each test removes them (by name and by date), so a
// rerun starts from the same state. Owner: qa-test.
import { apiLogin, signInThroughForm } from '../support/auth';
import { E2E_PRO } from '../support/e2eData';
import { freshAccount } from '../support/shoppingListApi';

const PREFIX = 'QA Kitchen';
const RUN = Date.now().toString(36);
const MENU = `${PREFIX} menu ${RUN}`;
const BOOK = `${PREFIX} book ${RUN}`;
const RENAMED = `${PREFIX} renamed ${RUN}`;
const DAY = '2026-11-18';
const PLAN_FROM = '2026-11-16';
const PLAN_TO = '2026-12-31';
const SEED_RECIPES = 3;

const isQa = (name: string | null | undefined): boolean => typeof name === 'string' && name.startsWith(PREFIX);

/** Removes what the QA specs made: custom menus and cookbooks by name, saved-menu names back to the theme, plan entries in range. */
function cleanKitchen(): void {
  apiLogin(E2E_PRO).then((token) => {
    const headers = { Authorization: `Bearer ${token}` };
    cy.request({ url: '/api/v1/me/menus', headers }).then(({ body }) => {
      (body.menus as { id: string; kind: string; name: string | null }[]).forEach((menu) => {
        if (!isQa(menu.name)) return;
        if (menu.kind === 'custom') {
          cy.request({ method: 'DELETE', url: `/api/v1/me/menus/${menu.id}`, headers });
        } else {
          cy.request({ method: 'PATCH', url: `/api/v1/me/saved-menus/${menu.id}`, headers, body: { name: null } });
        }
      });
    });
    cy.request({ url: '/api/v1/me/cookbooks', headers }).then(({ body }) => {
      (body.cookbooks as { id: string; name: string }[]).forEach((book) => {
        if (isQa(book.name)) cy.request({ method: 'DELETE', url: `/api/v1/me/cookbooks/${book.id}`, headers });
      });
    });
    cy.request({ url: `/api/v1/me/meal-plan?from=${PLAN_FROM}&to=${PLAN_TO}`, headers }).then(({ body }) => {
      (body.entries as { id: string }[]).forEach((entry) => {
        cy.request({ method: 'DELETE', url: `/api/v1/me/meal-plan/entries/${entry.id}`, headers });
      });
    });
    seedRecipeIds(token).then((ids) => {
      ids.forEach((id) => {
        cy.request({ method: 'DELETE', url: `/api/v1/me/saved-recipes/${id}`, headers });
      });
      // The saved menu the rename scenario makes (no name of its own: it is found by its three recipes). Idempotent.
      cy.task<string>('savedMenuKey', ids).then((menuId) => {
        cy.request({ method: 'DELETE', url: `/api/v1/me/saved-menus/${menuId}`, headers });
      });
    });
  });
}

/** The first catalogue recipes (a fixed order), the ones this spec saves for the Pro account before each test. */
function seedRecipeIds(token: string): Cypress.Chainable<string[]> {
  return cy
    .request({ url: '/api/v1/recipes/search?lang=en', headers: { Authorization: `Bearer ${token}` } })
    .its('body.items')
    .then((items: { recipeId: string }[]) => items.slice(0, SEED_RECIPES).map((item) => item.recipeId));
}

/**
 * Saves the seed recipes for the Pro account. The seed does not save any for pro@ (E2eSeeder), so the spec does it
 * through the API; cleanKitchen unsaves them again.
 */
function saveSeedRecipes(token: string): void {
  seedRecipeIds(token).then((ids) => {
    ids.forEach((id) => {
      cy.request({ method: 'PUT', url: `/api/v1/me/saved-recipes/${id}`, headers: { Authorization: `Bearer ${token}` } });
    });
  });
}

/** The first two saved recipes of the account (ids and courses) for seeding menus through the API. */
function savedRecipes(token: string): Cypress.Chainable<{ id: string; course: string }[]> {
  return cy
    .request({ url: '/api/v1/me/dashboard', headers: { Authorization: `Bearer ${token}` } })
    .its('body.recipes')
    .then((recipes: { recipe: { recipeId: string; course: string } }[]) =>
      recipes.map(({ recipe }) => ({ id: recipe.recipeId, course: recipe.course })),
    );
}

/** Creates a custom menu through the API (the seed for the limit scenarios). */
function seedMenu(token: string, name: string): void {
  savedRecipes(token).then((recipes) => {
    cy.request({
      method: 'POST',
      url: '/api/v1/me/menus',
      headers: { Authorization: `Bearer ${token}` },
      body: { name, items: [{ recipeId: recipes[0]?.id, course: recipes[0]?.course ?? 'main' }] },
    });
  });
}

describe('My Kitchen, the Pro journey (E2E)', () => {
  beforeEach(() => {
    // Start from a clean shared Pro account whatever ran before (other specs may leave saved recipes: Pro caps saves at 49).
    freshAccount(E2E_PRO);
    cleanKitchen();
    apiLogin(E2E_PRO).then((token) => {
      saveSeedRecipes(token);
    });
    signInThroughForm('en', E2E_PRO);
  });

  afterEach(() => {
    cleanKitchen();
  });

  it('builds a menu, puts it in a cookbook, plans it, adds the week to the list and finds both by search', () => {
    // 1. A custom menu from two saved recipes.
    cy.visit('/en/dashboard?tab=menus');
    cy.dataCy('kitchen-menu-create').click();
    cy.dataCy('kitchen-menu-editor-name').type(MENU);
    cy.dataCy('kitchen-menu-editor-picker-item').eq(0).check();
    cy.dataCy('kitchen-menu-editor-picker-item').eq(1).check();
    cy.dataCy('kitchen-menu-editor-save').click();
    cy.dataCy('kitchen-menu-saved-toast').should('exist');
    cy.dataCy('kitchen-menus-list').should('contain.text', MENU);

    // 2. A cookbook, then the menu goes into it from its card.
    cy.visit('/en/dashboard?tab=cookbooks');
    cy.dataCy('kitchen-cookbook-create').click();
    cy.dataCy('kitchen-cookbook-create-name').type(BOOK);
    cy.dataCy('kitchen-cookbook-create-submit').click();
    cy.dataCy('kitchen-cookbook-title').should('contain.text', BOOK);

    cy.visit('/en/dashboard?tab=menus');
    cy.contains('[data-cy="kitchen-menus-list"] li', MENU).within(() => {
      cy.dataCy('kitchen-menu-add-to-cookbook').click();
    });
    cy.contains('[data-cy="kitchen-add-to-cookbook-list"] label', BOOK).find('input').check();
    cy.dataCy('kitchen-add-to-cookbook-submit').click();
    cy.dataCy('kitchen-cookbook-added-toast').should('contain.text', BOOK);

    // 3. Planned for a day from the menu card.
    cy.visit('/en/dashboard?tab=menus');
    cy.contains('[data-cy="kitchen-menus-list"] li', MENU).within(() => {
      cy.dataCy('kitchen-menu-plan').click();
    });
    cy.dataCy('kitchen-planner-add-date').clear().type(DAY);
    cy.dataCy('kitchen-planner-add-submit').click();
    cy.dataCy('kitchen-planner-added-toast').should('exist');

    cy.visit(`/en/dashboard?tab=planner&view=week&date=${DAY}`);
    cy.dataCy('kitchen-planner-week').should('contain.text', MENU);

    // 4. The planned week goes to the shopping list.
    cy.dataCy('kitchen-planner-shopping-list').should('not.be.disabled').click();
    cy.dataCy('kitchen-planner-list-toast').should('exist');

    // 5. Found by search (the menu and the cookbook; the query is the run's own name).
    cy.visit(`/en/dashboard?q=${encodeURIComponent(RUN)}`);
    cy.dataCy('kitchen-search-menus').should('contain.text', MENU);
    cy.dataCy('kitchen-search-cookbook').should('contain.text', BOOK);
  });

  it('renames a saved menu, then clears the name and the theme title comes back', () => {
    // A saved menu of the first three catalogue recipes with the Italian theme: its title is "Italian menu" until renamed.
    apiLogin(E2E_PRO).then((token) => {
      seedRecipeIds(token).then((ids) => {
        cy.task<string>('savedMenuKey', ids).then((menuId) => {
          cy.request({
            method: 'PUT',
            url: `/api/v1/me/saved-menus/${menuId}`,
            headers: { Authorization: `Bearer ${token}` },
            body: { starterId: ids[0], mainId: ids[1], dessertId: ids[2], theme: 'italian' },
          }).its('status').should('eq', 204);
        });
      });
    });

    cy.visit('/en/dashboard?tab=menus');
    cy.contains('[data-cy="kitchen-menus-list"] li', 'Italian menu').as('savedCard');
    cy.get('@savedCard').find('[data-cy="kitchen-menu-rename-open"]').click();
    cy.dataCy('kitchen-menu-rename-name').clear().type(RENAMED);
    cy.dataCy('kitchen-menu-rename-save').click();
    cy.dataCy('kitchen-menu-renamed-toast').should('exist');
    cy.contains('[data-cy="kitchen-menus-list"] li', RENAMED).as('renamedCard');

    cy.get('@renamedCard').find('[data-cy="kitchen-menu-rename-open"]').click();
    cy.dataCy('kitchen-menu-rename-name').should('have.value', RENAMED).clear();
    cy.dataCy('kitchen-menu-rename-save').click();
    cy.dataCy('kitchen-menu-renamed-toast').should('exist');
    cy.contains('[data-cy="kitchen-menus-list"] li', 'Italian menu').should('exist');
    cy.dataCy('kitchen-menus-list').should('not.contain.text', RENAMED);
  });

  it('a custom menu past the plan cap is refused with the limit toast', () => {
    // 18 of the 19 custom menus a Pro plan allows are seeded, the page loads with room for one (the create button is
    // enabled), the 19th is seeded behind the page's back, and the editor's save is the one the server refuses.
    apiLogin(E2E_PRO).then((token) => {
      for (let i = 1; i <= 18; i += 1) {
        seedMenu(token, `${PREFIX} cap ${i} ${RUN}`);
      }
    });
    cy.visit('/en/dashboard?tab=menus');
    cy.dataCy('kitchen-menu-create').should('not.be.disabled');

    apiLogin(E2E_PRO).then((token) => {
      seedMenu(token, `${PREFIX} cap 19 ${RUN}`);
    });
    cy.dataCy('kitchen-menu-create').click();
    cy.dataCy('kitchen-menu-editor-name').type(`${PREFIX} refused ${RUN}`);
    cy.dataCy('kitchen-menu-editor-picker-item').eq(0).check();
    cy.dataCy('kitchen-menu-editor-save').click();

    cy.dataCy('kitchen-error-toast').should('contain.text', '19');
  });

  it('a day past the planner horizon is typed freely, shows the upgrade prompt with the plan\'s 14 days and blocks the submit', () => {
    apiLogin(E2E_PRO).then((token) => {
      seedMenu(token, `${PREFIX} horizon ${RUN}`);
    });
    cy.visit('/en/dashboard?tab=menus');
    cy.contains('[data-cy="kitchen-menus-list"] li', `${PREFIX} horizon ${RUN}`).within(() => {
      cy.dataCy('kitchen-menu-plan').click();
    });
    // A year ahead is past every Pro horizon, whatever day the spec runs.
    const farDay = new Date(Date.now() + 365 * 24 * 60 * 60 * 1000).toISOString().slice(0, 10);
    cy.dataCy('kitchen-planner-add-date').clear().type(farDay);

    cy.dataCy('kitchen-plan-horizon-upsell').should('be.visible').and('contain.text', '14');
    cy.dataCy('kitchen-plan-horizon-upsell-cta').should('be.visible');
    cy.dataCy('kitchen-planner-add-submit').should('be.disabled');
    cy.dataCy('kitchen-error-toast').should('not.exist');
  });

  it('a cookbook and the planner link every course of a menu to its recipe, and the week fits a 360 px phone', () => {
    cy.visit('/en/dashboard?tab=menus');
    cy.dataCy('kitchen-menu-create').click();
    cy.dataCy('kitchen-menu-editor-name').type(MENU);
    cy.dataCy('kitchen-menu-editor-picker-item').eq(0).check();
    cy.dataCy('kitchen-menu-editor-picker-item').eq(1).check();
    cy.dataCy('kitchen-menu-editor-save').click();
    cy.dataCy('kitchen-menus-list').should('contain.text', MENU);

    cy.visit('/en/dashboard?tab=cookbooks');
    cy.dataCy('kitchen-cookbook-create').click();
    cy.dataCy('kitchen-cookbook-create-name').type(BOOK);
    cy.dataCy('kitchen-cookbook-create-submit').click();
    cy.dataCy('kitchen-cookbook-title').should('contain.text', BOOK);

    cy.visit('/en/dashboard?tab=menus');
    cy.contains('[data-cy="kitchen-menus-list"] li', MENU).within(() => {
      cy.dataCy('kitchen-menu-add-to-cookbook').click();
    });
    cy.contains('[data-cy="kitchen-add-to-cookbook-list"] label', BOOK).find('input').check();
    cy.dataCy('kitchen-add-to-cookbook-submit').click();
    cy.dataCy('kitchen-cookbook-added-toast').should('contain.text', BOOK);

    // The cookbook: every course of the menu is a link to its recipe page (the menu has two recipes).
    cy.visit('/en/dashboard?tab=cookbooks');
    cy.contains('a', BOOK).click();
    cy.dataCy('kitchen-cookbook-page').should('be.visible');
    cy.dataCy('kitchen-cookbook-menu-recipe').should('have.length.at.least', 2);
    cy.dataCy('kitchen-cookbook-menu-recipe').each(($link) => {
      expect($link.attr('href'), 'course link').to.match(/^\/en\/recipes\/[a-z0-9-]+$/);
    });
    cy.dataCy('kitchen-cookbook-menu-recipe').first().click();
    cy.location('pathname').should('match', /^\/en\/recipes\/[a-z0-9-]+$/);
    cy.dataCy('recipe-page').should('be.visible');

    // The planner: the menu is planned for a day, its courses are links, and the week has no side scroll at 360 px.
    cy.visit('/en/dashboard?tab=menus');
    cy.contains('[data-cy="kitchen-menus-list"] li', MENU).within(() => {
      cy.dataCy('kitchen-menu-plan').click();
    });
    cy.dataCy('kitchen-planner-add-date').clear().type(DAY);
    cy.dataCy('kitchen-planner-add-submit').click();
    cy.dataCy('kitchen-planner-added-toast').should('exist');

    cy.viewport(360, 740);
    cy.visit(`/en/dashboard?tab=planner&view=week&date=${DAY}`);
    // On a phone the week is a day strip: pick the planned day, its block lists the menu.
    cy.dataCy('kitchen-planner-day-strip').should('be.visible');
    cy.get(`[data-cy="kitchen-planner-strip-day"][data-date="${DAY}"]`).click();
    cy.dataCy('kitchen-planner-week').should('contain.text', MENU);
    cy.dataCy('kitchen-planner-menu-courses').should('be.visible');
    cy.dataCy('kitchen-planner-menu-recipe').should('have.length.at.least', 2);
    cy.dataCy('kitchen-planner-menu-recipe').each(($link) => {
      expect($link.attr('href'), 'planner course link').to.match(/^\/en\/recipes\/[a-z0-9-]+$/);
    });
    cy.document().then((doc) => {
      expect(doc.documentElement.scrollWidth, 'page width at 360 px').to.be.at.most(360);
    });
    cy.viewport(1280, 800);
  });
});
