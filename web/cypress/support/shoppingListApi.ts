// API set-up and clean-up for the shopping-list specs. Owner: qa-test.
//
// A spec resets the account through the API (never through the UI) so every test starts from a known state, then fills
// the list the same way when the list is not what the test is about. Recipe and product ids always come from the API.
import type { Credentials } from './auth';
import { apiLogin } from './auth';
import { E2E_USER, PRODUCTS, type ProductKey } from './e2eData';
import type { Lang } from './i18n';

export const LIST_URL = '/api/v1/me/shopping-list';

interface RecipeBody {
  id: string;
  ingredients: { productId: string; name: string }[];
}

interface DashboardBody {
  recipes: { recipe: { recipeId: string } }[];
  unavailableRecipeIds: string[];
  menus: { menuId: string }[];
}

export interface ListEntry {
  /** Slug of a seeded recipe. */
  recipe: string;
  /** English names of the products that recipe needs and the user is missing. */
  products: readonly string[];
}

/**
 * The reference list: five products from four seeded recipes. English names, amounts at base servings. The add sends all
 * four recipes with all five products, and the server sums the lines of EVERY given recipe that requires a product:
 * Olives 50 g (greek salad), Milk 300 + 300 + 300 ml = 900 ml (sweet pancakes, crepes, salmon soup), Butter 50 + 50 g =
 * 100 g (crepes, salmon soup), Salmon 300 g, Carrot 1.
 * Groups: dairy and eggs (Milk, Butter), vegetables (Olives, Carrot), meat and fish (Salmon).
 */
export const REFERENCE_LIST: readonly ListEntry[] = [
  { recipe: 'greek-salad', products: ['Olives'] },
  { recipe: 'sweet-pancakes', products: ['Milk'] },
  { recipe: 'crepes', products: ['Milk', 'Butter'] },
  { recipe: 'salmon-soup', products: ['Salmon', 'Carrot', 'Butter'] },
];

export const REFERENCE_PRODUCTS = ['Olives', 'Milk', 'Butter', 'Salmon', 'Carrot'] as const;

function authorize(token: string) {
  return { Authorization: `Bearer ${token}` };
}

/**
 * Empties the shopping list, the server fridge (SnapMyFridge S1: a signed-in fridge lives on the server, so an earlier spec's
 * items would leak into the next one's results) and removes the saved recipes and menus of the account behind `token`.
 */
export function resetAccount(token: string): void {
  cy.request({ method: 'DELETE', url: '/api/v1/me/fridge', headers: authorize(token) })
    .its('status')
    .should('eq', 204);
  cy.request({ method: 'DELETE', url: LIST_URL, headers: authorize(token) })
    .its('status')
    .should('eq', 204);
  cy.request<DashboardBody>({ url: '/api/v1/me/dashboard', headers: authorize(token) }).then(({ body }) => {
    [...body.recipes.map((saved) => saved.recipe.recipeId), ...body.unavailableRecipeIds].forEach((recipeId) => {
      cy.request({ method: 'DELETE', url: `/api/v1/me/saved-recipes/${recipeId}`, headers: authorize(token) });
    });
    body.menus.forEach((menu) => {
      cy.request({ method: 'DELETE', url: `/api/v1/me/saved-menus/${menu.menuId}`, headers: authorize(token) });
    });
  });
}

/** Signs in through the API and resets the account; yields the access token for further set-up calls. */
export function freshAccount(account: Credentials = E2E_USER): Cypress.Chainable<string> {
  return apiLogin(account).then((token) => {
    resetAccount(token);
    return cy.wrap(token, { log: false });
  });
}

/** The recipe page data (id and ingredient ids) of a seeded recipe, in English. */
function recipeOf(slug: string): Cypress.Chainable<RecipeBody> {
  return cy.request<RecipeBody>({ url: `/api/v1/recipes/${slug}`, qs: { lang: 'en' } }).its('body');
}

/**
 * Adds products to the list through the API, the way the "Add to list" buttons do: one request naming the recipes and
 * the products they are missing. Yields the product ids by English name.
 */
export function fillList(token: string, entries: readonly ListEntry[] = REFERENCE_LIST): Cypress.Chainable<Record<string, string>> {
  const recipeIds: string[] = [];
  const productIds: Record<string, string> = {};
  entries.forEach((entry) => {
    recipeOf(entry.recipe).then((recipe) => {
      recipeIds.push(recipe.id);
      entry.products.forEach((name) => {
        const ingredient = recipe.ingredients.find((candidate) => candidate.name === name);
        expect(ingredient, `"${name}" in ${entry.recipe}`).to.exist;
        productIds[name] = (ingredient as { productId: string }).productId;
      });
    });
  });
  return cy.then(() => {
    cy.request({
      method: 'POST',
      url: `${LIST_URL}/items`,
      headers: authorize(token),
      body: { recipeIds, productIds: Object.values(productIds) },
    })
      .its('status')
      .should('eq', 200);
    return cy.wrap(productIds, { log: false });
  });
}

/** Ticks the product off as bought through the API. */
export function checkProduct(token: string, productId: string, isChecked = true): void {
  cy.request({ method: 'PATCH', url: `${LIST_URL}/items/${productId}`, headers: authorize(token), body: { isChecked } })
    .its('status')
    .should('eq', 204);
}

/** The list as the API returns it (English). */
export function readList(token: string): Cypress.Chainable<{
  items: {
    productId: string;
    name: string;
    isChecked: boolean;
    isManual: boolean;
    total: { unit: string; amount: number } | null;
    sources: { recipeId: string; title: string | null; servings: number; baseServings: number; quantities: { unit: string; amount: number }[] }[];
  }[];
  totalCount: number;
  checkedCount: number;
  limit: number;
}> {
  return cy.request({ url: LIST_URL, qs: { lang: 'en' }, headers: authorize(token) }).its('body');
}


/** A recipe page body as far as the servings specs need it. */
export interface RecipeAt {
  id: string;
  title: string;
  servings: number;
  ingredients: { productId: string; name: string; isPantryStaple: boolean; isOptional: boolean; quantity: { unit: string; amount: number | null } }[];
}

/** The recipe at `servings` (its own when omitted) in `lang`, exactly as the recipe page's stepper loads it. */
export function recipeAt(slug: string, servings?: number, lang = 'en'): Cypress.Chainable<RecipeAt> {
  return cy.request<RecipeAt>({ url: `/api/v1/recipes/${slug}`, qs: { lang, ...(servings === undefined ? {} : { servings }) } }).its('body');
}

/** The products an empty fridge lacks for the recipe: required (not optional) and not a pantry staple. */
export function missingProducts(recipe: RecipeAt): RecipeAt['ingredients'] {
  return recipe.ingredients.filter((line) => !line.isPantryStaple && !line.isOptional);
}

/**
 * Puts the recipe's missing products on the list through the API, the way the recipe page's button does, optionally for
 * other servings. `only` limits the products (English names). Yields the recipe id.
 */
export function addRecipeToList(
  token: string,
  slug: string,
  options: { servings?: number; only?: readonly string[] } = {},
): Cypress.Chainable<string> {
  return recipeAt(slug).then((recipe) => {
    const lines = missingProducts(recipe).filter((line) => options.only === undefined || options.only.includes(line.name));
    return cy
      .request({
        method: 'POST',
        url: `${LIST_URL}/items`,
        headers: authorize(token),
        body: {
          recipeIds: [recipe.id],
          productIds: lines.map((line) => line.productId),
          ...(options.servings === undefined ? {} : { servings: options.servings }),
        },
      })
      .its('status')
      .should('eq', 200)
      .then(() => cy.wrap(recipe.id, { log: false }));
  });
}

/** Saves the recipes (by slug) through the API: a longer dashboard to scroll. */
export function saveRecipes(token: string, slugs: readonly string[]): void {
  slugs.forEach((slug) => {
    recipeAt(slug).then((recipe) => {
      cy.request({ method: 'PUT', url: `/api/v1/me/saved-recipes/${recipe.id}`, headers: authorize(token) }).its('status').should('eq', 204);
    });
  });
}

export {};

interface ProductLookup {
  items: { id: string; name: string }[];
}

/**
 * Replaces the account's server fridge with the named seeded products, through the API (SnapMyFridge S1: a signed-in fridge
 * lives on the server, so the browser's guest store is not read). Then opens `path` in the browser, signed in as the same
 * account. Set-up only: the page is what the test is about.
 */
export function visitWithAccountFridge(token: string, path: string, lang: Lang, keys: readonly ProductKey[]): void {
  const headers = authorize(token);
  cy.request({ method: 'DELETE', url: '/api/v1/me/fridge', headers }).its('status').should('eq', 204);
  const ids: string[] = [];
  keys.forEach((key) => {
    const name = PRODUCTS[key][lang];
    cy.request<ProductLookup>({ url: '/api/v1/products', qs: { search: name, lang, limit: 8 } }).then((response) => {
      const exact = response.body.items.find((item) => item.name.toLowerCase() === name.toLowerCase());
      expect(exact, `seeded product "${name}" in ${lang}`).to.exist;
      ids.push((exact as { id: string }).id);
    });
  });
  cy.then(() => {
    cy.request({
      method: 'POST',
      url: '/api/v1/me/fridge/items',
      headers,
      body: { items: ids.map((productId) => ({ productId })) },
    })
      .its('status')
      .should('eq', 200);
  });
  cy.visit(path);
}
