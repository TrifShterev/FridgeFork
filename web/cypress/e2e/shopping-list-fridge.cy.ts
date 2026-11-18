// The quantity-aware "add missing" rule of the shopping list, end to end. Written by qa-test; the user runs the E2E
// suite (the agent does not). Real app, API and seeded database. The e2e user's fridge is set through the API before each
// visit, so a test never depends on an earlier one.
//   - the potato recipe needs 3 eggs; one egg in the fridge: the add goes on with 2 to buy, the toast says "1 partly in
//     your fridge", and the list row reads 2 with "1 in fridge";
//   - the fridge covers the eggs fully: the toast reports one product in the fridge;
//   - Save (not "Add missing") with one egg in the fridge: the save toast carries the same partly note and the list
//     reads 2 eggs; Save with everything in the fridge shows the plain "Recipe saved" toast and leaves the list as it was;
//   - a picker regression: the add-product listbox opens above the toolbar, the toolbar is locked while it is open, and
//     it works again after Escape.
// Deferred to the next E2E pass: "Add missing" from a cookbook menu entry and from a menu card, and an own private
// recipe's ingredients added from its page (both need seeded menus and an approved private recipe per run).
import { signInThroughForm } from '../support/auth';
import { POTATO_EGG_RECIPE, PRODUCTS, SIX_PRODUCTS, type ProductKey } from '../support/e2eData';
import { t, type Lang } from '../support/i18n';
import { fillList, freshAccount, readList, visitWithAccountFridge } from '../support/shoppingListApi';

const LIST_URL = '/api/v1/me/shopping-list';

/** Every product the potato recipe needs (pantry staples included): with these in the fridge nothing is missing. */
const EVERYTHING_FOR_POTATO: readonly ProductKey[] = [...SIX_PRODUCTS, 'salt', 'sunflower-oil', 'black-pepper'];

/** The fridge holds exactly this product, with the given quantity (null: no amount). Set through the API. */
function setFridge(token: string, lang: Lang, key: ProductKey, quantity: { unit: string; amount: number } | null): void {
  const headers = { Authorization: `Bearer ${token}` };
  const name = PRODUCTS[key][lang];
  cy.request({ method: 'DELETE', url: '/api/v1/me/fridge', headers }).its('status').should('eq', 204);
  cy.request<{ items: { id: string; name: string }[] }>({ url: '/api/v1/products', qs: { search: name, lang, limit: 8 } }).then(({ body }) => {
    const exact = body.items.find((item) => item.name.toLowerCase() === name.toLowerCase());
    expect(exact, `seeded product "${name}" in ${lang}`).to.exist;
    cy.request({
      method: 'POST',
      url: '/api/v1/me/fridge/items',
      headers,
      body: { items: [{ productId: (exact as { id: string }).id, quantity }] },
    })
      .its('status')
      .should('eq', 200);
  });
}

/** The id of the potato recipe (the API answers by slug). */
function potatoRecipeId(): Cypress.Chainable<string> {
  return cy.request<{ id: string }>({ url: `/api/v1/recipes/${POTATO_EGG_RECIPE.slug}`, qs: { lang: 'en' } }).its('body.id');
}

/** The list row of a product, found by the exact text of its name. */
function rowOf(name: string) {
  return cy.contains('[data-cy="shopping-list-item-name"]', new RegExp(`^${name}$`)).closest('[data-cy="shopping-list-item"]');
}

describe('Shopping list: add missing with the fridge (signed in)', () => {
  let token = '';

  beforeEach(() => {
    freshAccount().then((accessToken) => {
      token = accessToken;
    });
  });

  it('one egg in the fridge, three needed: the add goes on with two to buy and says "1 partly in your fridge"', () => {
    setFridge(token, 'en', 'egg', { unit: 'piece', amount: 1 });
    signInThroughForm('en');
    cy.intercept('POST', `${LIST_URL}/items`).as('add');
    cy.visit(`/en/recipes/${POTATO_EGG_RECIPE.slug}`);

    cy.dataCy('recipe-add-to-list').should('be.visible').click();

    // Missing mode: the request names the recipe and no products; the server works out what the fridge covers.
    cy.wait('@add').then(({ request, response }) => {
      expect(request.body).to.not.have.property('productIds');
      expect(request.body.recipeIds).to.have.length(1);
      expect(response?.statusCode).to.equal(200);
      expect(response?.body.partlyInFridgeCount).to.equal(1);
      expect(response?.body.inFridgeCount).to.equal(0);
    });
    cy.dataCy('shopping-list-added-toast').should('contain.text', t('en', 'shoppingList.toastPartlyInFridge', { count: 1 }));

    cy.request({ url: LIST_URL, qs: { lang: 'en' }, headers: { Authorization: `Bearer ${token}` } }).then(({ body }) => {
      const egg = (body.items as { name: string; total: { amount: number } | null; inFridge: { amount: number } | null }[]).find(
        (item) => item.name === PRODUCTS.egg.en,
      );
      expect(egg, 'the egg is on the list').to.exist;
      expect(egg?.total?.amount).to.equal(2);
      expect(egg?.inFridge?.amount).to.equal(1);
    });
  });

  it('the list row shows the amount still to buy and the fridge amount it took off', () => {
    setFridge(token, 'en', 'egg', { unit: 'piece', amount: 1 });
    signInThroughForm('en');
    potatoRecipeId().then((recipeId) => {
      cy.request({
        method: 'POST',
        url: `${LIST_URL}/items`,
        headers: { Authorization: `Bearer ${token}` },
        body: { recipeIds: [recipeId] },
      })
        .its('status')
        .should('eq', 200);
    });
    cy.visit('/en/dashboard#shopping-list');

    rowOf(PRODUCTS.egg.en).within(() => {
      cy.dataCy('shopping-list-item-in-fridge').should('contain.text', t('en', 'shoppingList.inFridgeNote', { amount: '1' }));
    });
  });

  it('the fridge covers the eggs: the toast reports one product in the fridge and nothing partly', () => {
    setFridge(token, 'en', 'egg', { unit: 'piece', amount: 5 });
    signInThroughForm('en');
    cy.visit(`/en/recipes/${POTATO_EGG_RECIPE.slug}`);

    cy.dataCy('recipe-add-to-list').should('be.visible').click();

    cy.dataCy('shopping-list-added-toast').should('contain.text', t('en', 'shoppingList.toastInFridge', { count: 1 }));
    cy.dataCy('shopping-list-added-toast').should('not.contain.text', t('en', 'shoppingList.toastPartlyInFridge', { count: 1 }));
  });

  it('Save with one of three eggs in the fridge → the list gets two eggs and the combined toast says "1 partly in your fridge"', () => {
    setFridge(token, 'en', 'egg', { unit: 'piece', amount: 1 });
    signInThroughForm('en');
    cy.intercept('POST', `${LIST_URL}/items`).as('add');
    cy.visit(`/en/recipes/${POTATO_EGG_RECIPE.slug}`);

    cy.dataCy('recipe-save').click();

    cy.wait('@add').its('response.body.partlyInFridgeCount').should('eq', 1);
    cy.dataCy('shopping-list-added-toast')
      .should('contain.text', t('en', 'saved.recipeSaved'))
      .and('contain.text', t('en', 'shoppingList.toastPartlyInFridge', { count: 1 }));
    cy.dataCy('saved-recipe-toast').should('not.exist');
    cy.dataCy('recipe-save').should('have.attr', 'aria-pressed', 'true');

    cy.request({ url: LIST_URL, qs: { lang: 'en' }, headers: { Authorization: `Bearer ${token}` } }).then(({ body }) => {
      const egg = (body.items as { name: string; total: { amount: number } | null; inFridge: { amount: number } | null }[]).find(
        (item) => item.name === PRODUCTS.egg.en,
      );
      expect(egg, 'the egg is on the list').to.exist;
      expect(egg?.total?.amount, 'eggs still to buy').to.equal(2);
      expect(egg?.inFridge?.amount, 'eggs in the fridge').to.equal(1);
    });
    cy.visit('/en/dashboard#shopping-list');
    rowOf(PRODUCTS.egg.en).within(() => {
      cy.dataCy('shopping-list-item-in-fridge').should('contain.text', t('en', 'shoppingList.inFridgeNote', { amount: '1' }));
    });
  });

  it('Save on a recipe the fridge covers in full → the plain "Recipe saved" toast, and the list keeps exactly what it had', () => {
    signInThroughForm('en');
    fillList(token, [{ recipe: 'greek-salad', products: ['Olives'] }]);
    let listBefore = '';
    readList(token).then((list) => {
      listBefore = JSON.stringify(list.items);
    });
    // Every product of the potato recipe is in the fridge, pantry staples included: nothing is missing.
    visitWithAccountFridge(token, `/en/recipes/${POTATO_EGG_RECIPE.slug}`, 'en', EVERYTHING_FOR_POTATO);

    cy.dataCy('recipe-save').click();

    cy.dataCy('saved-recipe-toast').should('have.text', t('en', 'saved.recipeSaved'));
    cy.dataCy('shopping-list-added-toast').should('not.exist');
    readList(token).then((list) => {
      expect(JSON.stringify(list.items), 'the list after the save').to.equal(listBefore);
    });
  });
});

describe('Shopping list: the add-product picker stays above the toolbar', () => {
  let token = '';

  beforeEach(() => {
    freshAccount().then((accessToken) => {
      token = accessToken;
    });
  });

  /**
   * The first option of the open listbox is reachable: the element at its centre is the option itself, so neither the
   * sticky site header nor the toolbar painted over it. Retries until the listbox has settled after the scroll.
   */
  function expectFirstOptionReachable(): void {
    cy.get('[role="listbox"] [role="option"]')
      .first()
      .should(($option) => {
        const option = $option[0] as HTMLElement;
        const box = option.getBoundingClientRect();
        const top = option.ownerDocument.elementFromPoint(box.left + box.width / 2, box.top + box.height / 2);
        // Name the element that covers the option, so a failure says what is on top of it.
        const cover = top ? `<${top.tagName.toLowerCase()} data-cy="${top.getAttribute('data-cy') ?? ''}" class="${top.className}">` : 'nothing';
        expect(option.contains(top), `the first option is reachable (covered by ${cover})`).to.equal(true);
      });
  }

  it('the listbox is what the pointer reaches at its first option, the toolbar is locked, and an option adds the product', () => {
    setFridge(token, 'en', 'egg', null);
    // The toolbar (the one the picker locks) only renders for a list with products in it.
    fillList(token);
    signInThroughForm('en');
    cy.visit('/en/dashboard#shopping-list');

    cy.dataCy('shopping-list-add').find('input').focus().type('Ci');
    cy.get('[role="listbox"]').should('be.visible');
    cy.dataCy('shopping-list-toolbar').should('have.attr', 'data-locked', 'true').and('have.attr', 'inert');

    expectFirstOptionReachable();

    cy.get('[role="listbox"] [role="option"]')
      .first()
      .invoke('text')
      .then((optionText) => {
        const name = optionText.trim();
        cy.get('[role="listbox"] [role="option"]').first().click();
        cy.dataCy('shopping-list-item-name').should('contain.text', name);
      });
  });

  it('on a 360 x 740 phone the first option is reachable after the hash scroll and the focus scroll', () => {
    cy.viewport(360, 740);
    setFridge(token, 'en', 'egg', null);
    fillList(token);
    signInThroughForm('en');
    cy.visit('/en/dashboard#shopping-list');

    cy.dataCy('shopping-list-add').find('input').focus().type('Ci');
    cy.get('[role="listbox"]').should('be.visible');

    expectFirstOptionReachable();
  });

  it('after Escape the toolbar works again', () => {
    // The toolbar only renders for a list with products in it.
    fillList(token);
    signInThroughForm('en');
    cy.visit('/en/dashboard#shopping-list');

    cy.dataCy('shopping-list-add').find('input').focus().type('Ci');
    cy.get('[role="listbox"]').should('be.visible');
    cy.get('body').type('{esc}');

    cy.dataCy('shopping-list-toolbar').should('not.have.attr', 'data-locked', 'true');
    cy.dataCy('shopping-list-toolbar').should('not.have.attr', 'inert');
    cy.dataCy('shopping-list-copy').should('be.visible').and('not.be.disabled');
  });
});
