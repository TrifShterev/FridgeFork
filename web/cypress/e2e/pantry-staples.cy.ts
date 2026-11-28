// Pantry staples on the shopping list. "Add missing" (recipe page, Suggestions, menus, the planner fill, Home "Add this week")
// puts the pantry staples (salt, oil) on the list with everything else and the server names them in `pantryStaplesAdded`; the
// app reminds the user in a polite toast with "Remove them". The recipe page lists the staples one by one (add, remove, remove
// all). Chosen and manual adds (the user picked the product) never remind.
//
// Seed facts: with the SIX_PRODUCTS fridge the Greek salad lacks olives, olive oil and salt (staples: Olive oil, Salt, ordered by
// name). The potato-egg-cheese recipe has no staple missing when the fridge holds all of its products but salt (one staple:
// the singular wording). Every test resets the account through the API first. Owner: qa-test.
import { apiLogin, signInThroughForm } from '../support/auth';
import { E2E_PRO, POTATO_EGG_RECIPE, SIX_PRODUCTS } from '../support/e2eData';
import { t } from '../support/i18n';
import { freshAccount, LIST_URL, readList, recipeAt, visitWithAccountFridge } from '../support/shoppingListApi';

const ITEMS = '**/api/v1/me/shopping-list/items';
const REMOVE = '**/api/v1/me/shopping-list/items/remove';
const PLAN_LIST = '**/api/v1/me/meal-plan/shopping-list';

interface AddBody {
  recipeIds: string[];
  productIds?: string[];
}

interface Added {
  pantryStaplesAdded: { productId: string; name: string }[] | null;
}

const names = (values: readonly string[]): string => new Intl.ListFormat('en', { style: 'long', type: 'conjunction' }).format(values);

const authorize = (token: string) => ({ Authorization: `Bearer ${token}` });

/** The local calendar day, `yyyy-MM-dd` (what the app's todayIso() is). */
function localIso(offsetDays = 0): string {
  const day = new Date();
  day.setDate(day.getDate() + offsetDays);
  const pad = (value: number) => String(value).padStart(2, '0');
  return `${day.getFullYear()}-${pad(day.getMonth() + 1)}-${pad(day.getDate())}`;
}

function cardOf(slug: string) {
  return cy.dataCy('results-recipe').filter(`:has(a[href$="/${slug}"])`);
}

/** The id of a staple of a seeded recipe, by its English name. */
function productOf(slug: string, name: string): Cypress.Chainable<string> {
  return recipeAt(slug).then((recipe) => {
    const line = recipe.ingredients.find((candidate) => candidate.name === name);
    expect(line, `"${name}" in ${slug}`).to.exist;
    return cy.wrap((line as { productId: string }).productId, { log: false });
  });
}

describe('Pantry staples reminder (signed in as the e2e user)', () => {
  let token = '';

  beforeEach(() => {
    freshAccount().then((accessToken) => {
      token = accessToken;
    });
  });

  it('recipe page "Add missing" → the request has no productIds, the staples are named in a polite toast', () => {
    cy.intercept('POST', ITEMS).as('add');
    signInThroughForm('en');
    visitWithAccountFridge(token, '/en/recipes/greek-salad', 'en', SIX_PRODUCTS);

    cy.dataCy('recipe-add-to-list').click();

    cy.wait('@add').then(({ request, response }) => {
      const body = request.body as AddBody;
      expect(body.recipeIds, 'recipeIds').to.have.length(1);
      expect(body, 'missing mode: no productIds key').not.to.have.property('productIds');
      expect((response?.body as Added).pantryStaplesAdded?.map((s) => s.name)).to.deep.equal(['Olive oil', 'Salt']);
    });
    cy.dataCy('toast-region').should('have.attr', 'aria-live', 'polite').find('[data-cy="shopping-list-pantry-toast"]')
      .should('contain.text', t('en', 'shoppingList.pantryAdded', { count: 2, names: names(['Olive oil', 'Salt']) }))
      .and('contain.text', 'Olive oil and Salt');
    cy.dataCy('shopping-list-pantry-remove-them').should('have.text', t('en', 'shoppingList.pantryRemoveThem'));
  });

  it('at 390x844 the reminder and the "removed" toast clear the tab bar and their button is clickable', () => {
    cy.viewport(390, 844);
    cy.intercept('POST', REMOVE).as('remove');
    signInThroughForm('en');
    visitWithAccountFridge(token, '/en/recipes/greek-salad', 'en', SIX_PRODUCTS);
    cy.dataCy('tabbar').should('be.visible');
    cy.dataCy('recipe-add-to-list').click();

    const clearsTabBar = (toastCy: string) => {
      cy.dataCy(toastCy).should('be.visible');
      // The toast slides in: measure it only once its entrance animation has finished (a rect taken mid-slide is lower than its resting place).
      cy.dataCy(toastCy).should(($toast) => {
        expect($toast[0]!.getAnimations().filter((animation) => animation.playState === 'running'), 'running animations').to.have.length(0);
      });
      cy.dataCy(toastCy).then(($toast) => {
        cy.dataCy('tabbar').then(($bar) => {
          const toast = $toast[0]!.getBoundingClientRect();
          const bar = $bar[0]!.getBoundingClientRect();
          expect(toast.bottom, `toast bottom ${String(toast.bottom)} vs tab bar top ${String(bar.top)}`).to.be.at.most(bar.top);
          expect(toast.left, 'toast left').to.be.at.least(0);
          expect(toast.right, 'toast right').to.be.at.most(390);
        });
      });
    };
    clearsTabBar('shopping-list-pantry-toast');
    cy.dataCy('shopping-list-pantry-remove-them').then(($button) => {
      const rect = $button[0]!.getBoundingClientRect();
      expect(rect.left, 'button left').to.be.at.least(0);
      expect(rect.right, 'button right').to.be.at.most(390);
      expect(rect.top, 'button top').to.be.at.least(0);
      expect(rect.bottom, 'button bottom').to.be.at.most(844);
      const hit = $button[0]!.ownerDocument.elementFromPoint(rect.left + rect.width / 2, rect.top + rect.height / 2);
      expect($button[0]!.contains(hit), 'the button is what sits at its centre').to.equal(true);
    });

    cy.dataCy('shopping-list-pantry-remove-them').click();
    cy.wait('@remove');
    clearsTabBar('shopping-list-pantry-removed-toast');
  });

  it('the pantry toast stays at least 8 seconds (and does not steal focus)', () => {
    signInThroughForm('en');
    visitWithAccountFridge(token, '/en/recipes/greek-salad', 'en', SIX_PRODUCTS);
    cy.dataCy('recipe-add-to-list').should('be.visible');
    // Only the page's timeouts are faked, after the page is up, so the toast's own timer is the one under test.
    cy.clock(Date.now(), ['setTimeout', 'clearTimeout']);
    // The toast restarts its timer from Date.now() (not faked) whenever the page re-renders, so let the refetches the add triggers finish
    // before the clock is ticked: a response arriving between two ticks would restart the 12 s.
    cy.intercept({ method: 'GET', pathname: '/api/v1/me/shopping-list' }).as('listRefetch');
    cy.intercept({ method: 'GET', pathname: '/api/v1/me/shopping-list/preview' }).as('previewRefetch');

    cy.dataCy('recipe-add-to-list').click();
    cy.dataCy('shopping-list-pantry-toast').should('exist');
    cy.focused().should('not.have.attr', 'data-cy', 'shopping-list-pantry-remove-them');
    cy.wait('@listRefetch');
    cy.wait('@previewRefetch');

    cy.tick(8000);
    cy.dataCy('shopping-list-pantry-toast').should('exist');
    cy.tick(5000);
    cy.dataCy('shopping-list-pantry-toast').should('not.exist');
  });

  it('"Remove them" takes off only the staples, then the "removed" toast shows', () => {
    cy.intercept('POST', REMOVE).as('remove');
    signInThroughForm('en');
    visitWithAccountFridge(token, '/en/recipes/greek-salad', 'en', SIX_PRODUCTS);
    cy.dataCy('recipe-add-to-list').click();
    cy.dataCy('shopping-list-pantry-toast').should('be.visible');
    readList(token).then((list) => {
      expect(list.items.map((item) => item.name).sort()).to.deep.equal(['Olive oil', 'Olives', 'Salt']);
    });

    cy.dataCy('shopping-list-pantry-remove-them').click();

    cy.wait('@remove').then(({ request }) => {
      expect((request.body as { productIds: string[] }).productIds, 'the two staples').to.have.length(2);
    });
    cy.dataCy('shopping-list-pantry-removed-toast').should('have.text', t('en', 'shoppingList.pantryRemoved', { count: 2 }));
    readList(token).then((list) => {
      expect(list.items.map((item) => item.name), 'only the real missing product is left').to.deep.equal(['Olives']);
    });
  });

  it('one staple → the singular wording, in the reminder and in the "removed" toast', () => {
    signInThroughForm('en');
    // Every product of the potato recipe is in the fridge but salt.
    recipeAt(POTATO_EGG_RECIPE.slug).then((recipe) => {
      const have = recipe.ingredients.filter((line) => line.name !== 'Salt').map((line) => ({ productId: line.productId }));
      cy.request({ method: 'POST', url: '/api/v1/me/fridge/items', headers: authorize(token), body: { items: have } }).its('status').should('eq', 200);
    });
    cy.visit(`/en/recipes/${POTATO_EGG_RECIPE.slug}`);

    cy.dataCy('recipe-add-to-list').click();

    cy.dataCy('shopping-list-pantry-toast').should('contain.text', t('en', 'shoppingList.pantryAdded', { count: 1, names: 'Salt' }));
    cy.dataCy('shopping-list-pantry-remove-them').click();
    cy.dataCy('shopping-list-pantry-removed-toast').should('have.text', t('en', 'shoppingList.pantryRemoved', { count: 1 }));
    readList(token).its('totalCount').should('eq', 0);
  });

  it('the fridge amounts are subtracted: 3 eggs needed, 1 in the fridge → 2 on the list', () => {
    cy.intercept('POST', ITEMS).as('add');
    signInThroughForm('en');
    recipeAt(POTATO_EGG_RECIPE.slug).then((recipe) => {
      const have = recipe.ingredients.map((line) => (line.name === 'Egg' ? { productId: line.productId, quantity: { unit: 'piece', amount: 1 } } : { productId: line.productId }));
      cy.request({ method: 'POST', url: '/api/v1/me/fridge/items', headers: authorize(token), body: { items: have } }).its('status').should('eq', 200);
    });
    cy.visit(`/en/recipes/${POTATO_EGG_RECIPE.slug}`);

    cy.dataCy('recipe-add-to-list').click();

    cy.wait('@add').its('request.body').should('not.have.property', 'productIds');
    cy.dataCy('shopping-list-added-toast').should('be.visible');
    readList(token).then((list) => {
      expect(list.items.map((item) => item.name), 'only the partly covered egg').to.deep.equal(['Egg']);
      expect(list.items[0]?.total).to.deep.include({ unit: 'piece', amount: 2 });
    });
  });

  describe('the recipe page pantry section', () => {
    it('Add / Remove per row and "Remove pantry staples from my list" do what their names say; no reminder (chosen mode)', () => {
      cy.intercept('POST', ITEMS).as('add');
      signInThroughForm('en');
      productOf('greek-salad', 'Salt').then((salt) => {
        productOf('greek-salad', 'Olive oil').then((oil) => {
          visitWithAccountFridge(token, '/en/recipes/greek-salad', 'en', SIX_PRODUCTS);
          cy.dataCy('recipe-pantry-staples').should('be.visible');
          cy.dataCy('recipe-pantry-item').should('have.length', 2);
          cy.dataCy('recipe-pantry-remove-all').should('not.exist');

          // Add one staple: chosen mode, so the request names it and no reminder follows.
          cy.dataCy(`recipe-pantry-add-${salt}`).click();
          cy.wait('@add').its('request.body.productIds').should('deep.equal', [salt]);
          cy.dataCy(`recipe-pantry-on-list-${salt}`).should('be.visible');
          cy.dataCy(`recipe-pantry-remove-${salt}`).should('be.visible');
          cy.dataCy(`recipe-pantry-add-${salt}`).should('not.exist');
          cy.dataCy(`recipe-pantry-add-${oil}`).should('be.visible');
          cy.dataCy('shopping-list-pantry-toast').should('not.exist');
          readList(token).then((list) => {
            expect(list.items.map((item) => item.name)).to.deep.equal(['Salt']);
          });

          // Remove it again.
          cy.dataCy(`recipe-pantry-remove-${salt}`).click();
          cy.dataCy(`recipe-pantry-add-${salt}`).should('be.visible');
          cy.dataCy(`recipe-pantry-on-list-${salt}`).should('not.exist');
          cy.dataCy('recipe-pantry-remove-all').should('not.exist');
          readList(token).its('totalCount').should('eq', 0);

          // Both staples and the real missing product are on the list: remove all takes the staples only.
          cy.dataCy('recipe-add-to-list').click();
          cy.dataCy('shopping-list-pantry-toast').should('be.visible');
          cy.dataCy(`recipe-pantry-on-list-${salt}`).should('be.visible');
          cy.dataCy(`recipe-pantry-on-list-${oil}`).should('be.visible');
          cy.dataCy('recipe-pantry-remove-all').should('have.text', t('en', 'recipe.pantryRemoveAll')).click();
          cy.dataCy('recipe-pantry-remove-all').should('not.exist');
          cy.dataCy(`recipe-pantry-add-${salt}`).should('be.visible');
          cy.dataCy(`recipe-pantry-add-${oil}`).should('be.visible');
          readList(token).then((list) => {
            expect(list.items.map((item) => item.name), 'Olives stays').to.deep.equal(['Olives']);
          });
        });
      });
    });
  });

  describe('which bulk adds remind', () => {
    it('Suggestions per-ticket "Add missing" and "Add all missing" remind (the server names staples)', () => {
      cy.intercept('POST', ITEMS).as('add');
      signInThroughForm('en');
      visitWithAccountFridge(token, '/en/recipes', 'en', SIX_PRODUCTS);
      cy.dataCy('menu-card').should('have.length', 3);

      cardOf('greek-salad').find('[data-cy="results-recipe-add-to-list"]').click();
      cy.wait('@add').its('response.body.pantryStaplesAdded').should('have.length', 2);
      cy.dataCy('shopping-list-pantry-toast').should('contain.text', 'Olive oil and Salt');

      cy.dataCy('shopping-list-pantry-toast-dismiss').click();
      cy.dataCy('shopping-list-pantry-toast').should('not.exist');
      cy.dataCy('results-add-all-missing').click();
      cy.wait('@add').then(({ response }) => {
        const staples = (response?.body as Added).pantryStaplesAdded;
        // Staples already on the list for the Greek salad are listed again when another shown recipe gives them a new source,
        // and not at all when this call changed nothing for them: the toast follows the server's answer exactly.
        if (staples && staples.length > 0) {
          cy.dataCy('shopping-list-pantry-toast').should('exist');
        } else {
          cy.dataCy('shopping-list-added-toast').should('be.visible');
          cy.dataCy('shopping-list-pantry-toast').should('not.exist');
        }
      });
    });

    it('a menu card "Add missing" reminds exactly when the server returned staples', () => {
      cy.intercept('POST', ITEMS).as('add');
      signInThroughForm('en');
      visitWithAccountFridge(token, '/en/recipes', 'en', SIX_PRODUCTS);
      cy.dataCy('menu-card').should('have.length', 3);

      cy.dataCy('menu-card').first().find('[data-cy="menu-card-add-to-list"]').click();

      cy.wait('@add').then(({ response }) => {
        cy.dataCy('shopping-list-added-toast').should('be.visible');
        if ((response?.body as Added).pantryStaplesAdded?.length) {
          cy.dataCy('shopping-list-pantry-toast').should('exist');
        } else {
          cy.dataCy('shopping-list-pantry-toast').should('not.exist');
        }
      });
    });

    it('a manual add (typed on the list page) never reminds, even for a staple', () => {
      signInThroughForm('en');
      cy.visit('/en/shopping-list');

      cy.dataCy('shopping-list-add-input').type('Salt');
      cy.dataCy('shopping-list-add-option').first().should('contain.text', 'Salt').click();

      cy.dataCy('shopping-list-item').should('have.length', 1);
      cy.dataCy('shopping-list-pantry-toast').should('not.exist');
      cy.dataCy('shopping-list-added-toast').should('not.exist');
    });
  });
});

describe('Pantry staples reminder: Pro planner and saving a menu', () => {
  let token = '';
  let recipeId = '';

  const clearPlan = (): void => {
    cy.request({ url: `/api/v1/me/meal-plan?from=${localIso(-1)}&to=${localIso(8)}`, headers: authorize(token) }).then(({ body }) => {
      (body.entries as { id: string }[]).forEach((entry) => {
        cy.request({ method: 'DELETE', url: `/api/v1/me/meal-plan/entries/${entry.id}`, headers: authorize(token) });
      });
    });
  };

  beforeEach(() => {
    freshAccount(E2E_PRO).then((accessToken) => {
      token = accessToken;
      clearPlan();
    });
    recipeAt('greek-salad').then((recipe) => {
      recipeId = recipe.id;
      cy.request({ method: 'PUT', url: `/api/v1/me/saved-recipes/${recipe.id}`, headers: authorize(token) }).its('status').should('eq', 204);
      cy.request({
        method: 'POST',
        url: '/api/v1/me/meal-plan/entries',
        headers: authorize(token),
        body: { date: localIso(1), slot: 'dinner', target: { kind: 'recipe', id: recipe.id } },
      })
        .its('status')
        .should('eq', 201);
    });
  });

  afterEach(() => {
    clearPlan();
    apiLogin(E2E_PRO).then((fresh) => {
      cy.request({ method: 'DELETE', url: `/api/v1/me/saved-recipes/${recipeId}`, headers: authorize(fresh) });
      cy.request({ method: 'DELETE', url: LIST_URL, headers: authorize(fresh) });
    });
  });

  it('the planner "Add to shopping list" shows its own toast and the pantry reminder', () => {
    cy.intercept('POST', PLAN_LIST).as('fill');
    signInThroughForm('en', E2E_PRO);
    cy.visit(`/en/dashboard?tab=planner&view=week&date=${localIso(1)}`);

    cy.dataCy('kitchen-planner-shopping-list').should('not.be.disabled').click();

    cy.wait('@fill').its('response.body.pantryStaplesAdded').should('have.length', 2);
    cy.dataCy('kitchen-planner-list-toast').should('exist');
    cy.dataCy('shopping-list-pantry-toast').should('contain.text', 'Olive oil and Salt');
  });

  it('Home "Add this week" shows its own toast and the pantry reminder', () => {
    cy.intercept('POST', PLAN_LIST).as('fill');
    signInThroughForm('en', E2E_PRO);
    cy.visit('/en');

    cy.dataCy('home-card-planner-to-list').click();

    cy.wait('@fill').its('response.body.pantryStaplesAdded').should('have.length', 2);
    cy.dataCy('home-planner-list-toast').should('exist');
    cy.dataCy('shopping-list-pantry-toast').should('contain.text', 'Olive oil and Salt');
  });

  it('a second fill of the same week reminds no more (the server answers null)', () => {
    cy.intercept('POST', PLAN_LIST).as('fill');
    signInThroughForm('en', E2E_PRO);
    cy.visit(`/en/dashboard?tab=planner&view=week&date=${localIso(1)}`);
    cy.dataCy('kitchen-planner-shopping-list').should('not.be.disabled').click();
    cy.wait('@fill');
    cy.dataCy('shopping-list-pantry-toast-dismiss').click();
    cy.dataCy('shopping-list-pantry-toast').should('not.exist');

    cy.dataCy('kitchen-planner-shopping-list').click();

    cy.wait('@fill').then(({ response }) => {
      expect((response?.body as Added).pantryStaplesAdded ?? null, 'pantryStaplesAdded').to.equal(null);
    });
    cy.dataCy('kitchen-planner-list-toast').should('exist');
    cy.dataCy('shopping-list-pantry-toast').should('not.exist');
  });

  it('Save on a menu card (Pro) reminds exactly when the server returned staples', () => {
    cy.intercept('POST', ITEMS).as('add');
    signInThroughForm('en', E2E_PRO);
    visitWithAccountFridge(token, '/en/recipes', 'en', SIX_PRODUCTS);
    cy.dataCy('menu-card').should('have.length', 3);

    cy.dataCy('menu-card-save').first().click();

    cy.wait('@add').then(({ response }) => {
      cy.dataCy('shopping-list-added-toast').should('be.visible');
      if ((response?.body as Added).pantryStaplesAdded?.length) {
        cy.dataCy('shopping-list-pantry-toast').should('exist');
      } else {
        cy.dataCy('shopping-list-pantry-toast').should('not.exist');
      }
    });
  });
});
