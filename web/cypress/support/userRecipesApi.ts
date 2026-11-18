// API set-up and guard helpers for the user-recipe specs. Owner: qa-test.
//
// A spec drives the main path through the UI; this file is for what the UI cannot show (401, 403, 404, 412, 428, 409)
// and for burning the daily limit quickly. Product ids always come from the API (never hard-coded).
//
// Careful: `cy.request` to /auth/login stores the refresh cookie in the browser, so logging in as ANOTHER account in the
// middle of a UI session would replace that session on the next page load. Do API logins only before the UI sign-in,
// for the same account, or when no UI session matters any more.
import { apiLogin, type Credentials } from './auth';
import { PRODUCTS, type ProductKey } from './e2eData';
import type { Lang } from './i18n';

export const ME_RECIPES = '/api/v1/me/recipes';
export const ADMIN_SUBMISSIONS = '/api/v1/admin/submissions';
export const ADMIN_RECIPES = '/api/v1/admin/recipes';

export interface RecipeBody {
  lang: Lang;
  title: string;
  description: string | null;
  baseServings: number;
  minutes: number;
  prepMinutes: number | null;
  cookMinutes: number | null;
  difficulty: string | null;
  course: string | null;
  cuisine: string | null;
  ingredients: { productId: string; quantity: { unit: string; amount?: number }; isOptional: boolean; note: string | null }[];
  steps: string[];
  /** What the recipe becomes once approved. The API defaults to `private`; a spec that expects a public page asks for `public`. */
  visibility?: 'private' | 'public';
}

export interface MyRecipe {
  id: string;
  slug: string;
  title: string;
  status: 'pending' | 'public' | 'private' | 'rejected';
  moderationNote: string | null;
  translationMissing: boolean;
  canEdit: boolean;
  sourceLang: Lang;
  languages: { lang: Lang; status: string }[];
  /** The visibility the author asked for while the recipe is pending, or the change waiting on an approved one. */
  requestedVisibility: 'private' | 'public' | null;
  canRequestVisibilityChange: boolean;
  inKitchen: boolean;
  etag: string;
}

export interface MyRecipesList {
  items: MyRecipe[];
  submissionsLast24Hours: number;
  dailyLimit: number;
}

/** The Problem Details fields the specs look at (besides the HTTP status). */
export interface Problem {
  type: string;
  code?: string;
  limit?: number;
  detectedLanguage?: string;
}

export function bearer(token: string): { Authorization: string } {
  return { Authorization: `Bearer ${token}` };
}

/** The id of a seeded product by its exact name in `lang`. */
export function productIdOf(key: ProductKey, lang: Lang = 'en'): Cypress.Chainable<string> {
  const name = PRODUCTS[key][lang];
  return cy.request<{ items: { id: string; name: string }[] }>({ url: '/api/v1/products', qs: { search: name, lang, limit: 8 } }).then((response) => {
    const exact = response.body.items.find((item) => item.name.toLowerCase() === name.toLowerCase());
    expect(exact, `seeded product "${name}" in ${lang}`).to.exist;
    return (exact as { id: string }).id;
  });
}

/** A valid one-ingredient, one-step request; `overrides` replaces any field. */
export function recipeBody(productId: string, title: string, overrides: Partial<RecipeBody> = {}): RecipeBody {
  return {
    lang: 'en',
    title,
    description: null,
    baseServings: 2,
    minutes: 20,
    prepMinutes: null,
    cookMinutes: null,
    difficulty: null,
    course: null,
    cuisine: null,
    ingredients: [{ productId, quantity: { unit: 'piece', amount: 2 }, isOptional: false, note: null }],
    steps: ['Cook it.'],
    ...overrides,
  };
}

/** POST /me/recipes. Yields the whole response so a spec can assert on any status. */
export function submitRecipe(token: string, body: RecipeBody): Cypress.Chainable<Cypress.Response<MyRecipe & Problem>> {
  return cy.request<MyRecipe & Problem>({ method: 'POST', url: ME_RECIPES, headers: bearer(token), body, failOnStatusCode: false });
}

export function listMine(token: string): Cypress.Chainable<MyRecipesList> {
  return cy.request<MyRecipesList>({ url: ME_RECIPES, headers: bearer(token) }).then((response) => response.body);
}

/** The recipe of the account behind `token` whose title contains `fragment`. */
export function findMine(token: string, fragment: string): Cypress.Chainable<MyRecipe> {
  return listMine(token).then((list) => {
    const found = list.items.find((item) => item.title.includes(fragment));
    expect(found, `a recipe with "${fragment}" in "My recipes"`).to.exist;
    return found as MyRecipe;
  });
}

/** Logs in through the API and yields the access token (a shortcut over `apiLogin` that keeps the import in one place). */
export function tokenFor(account: Credentials): Cypress.Chainable<string> {
  return apiLogin(account);
}

/** Asserts an RFC 7807 answer: the status, and the problem `type` ending in `/<kind>`. */
export function expectProblem(response: Cypress.Response<unknown>, status: number, kind?: string): Problem {
  expect(response.status, 'status').to.equal(status);
  const body = response.body as Problem;
  if (kind !== undefined) expect(body.type, 'problem type').to.match(new RegExp(`/${kind}$`));
  return body;
}

// ---- admin side of a user recipe (GET /admin/recipes/{id}, the review queue, the edit body)

export interface AdminTranslation {
  lang: Lang;
  title: string;
  description: string | null;
  status: 'source' | 'reviewed' | 'machine' | 'draft';
  etag: string;
}

/** The part of AdminRecipeResponse the specs read; the rest travels untouched through `adminWriteBody`. */
export interface AdminRecipe {
  id: string;
  slug: string;
  origin: 'catalogue' | 'web' | 'user';
  sourceLang: Lang;
  visibility: 'private' | 'pending' | 'public' | 'rejected';
  authorId: string | null;
  moderationNote: string | null;
  baseServings: number;
  minutes: number;
  prepMinutes: number | null;
  cookMinutes: number | null;
  difficulty: string | null;
  course: string | null;
  cuisine: string | null;
  sourceUrl: string | null;
  etag: string;
  translations: AdminTranslation[];
  ingredients: { productId: string; quantity: unknown; isOptional: boolean; notes: { lang: Lang; text: string }[] }[];
  steps: { order: number; texts: { lang: Lang; text: string }[] }[];
}

export interface QueueItem {
  recipeId: string;
  slug: string;
  title: string;
  sourceLang: Lang;
  authorId: string;
  authorName: string | null;
  submittedAt: string;
  kind: 'newRecipe' | 'visibilityChange';
  visibility: 'private' | 'pending' | 'public' | 'rejected';
  requestedVisibility: 'private' | 'public' | null;
}

export function adminRecipe(token: string, id: string): Cypress.Chainable<AdminRecipe> {
  return cy.request<AdminRecipe>({ url: `${ADMIN_RECIPES}/${id}`, headers: bearer(token) }).then((response) => response.body);
}

/** The whole "User recipes" queue, oldest submission first (one page of 100 is plenty for the e2e data). */
export function adminQueue(token: string): Cypress.Chainable<QueueItem[]> {
  return cy
    .request<{ items: QueueItem[] }>({ url: ADMIN_SUBMISSIONS, qs: { pageSize: 100 }, headers: bearer(token) })
    .then((response) => response.body.items);
}

/** A PUT /admin/recipes/{id} body that re-sends the recipe as it is; `changes` replaces fields (visibility, titles). */
export function adminWriteBody(
  recipe: AdminRecipe,
  changes: { visibility?: string | null; titles?: Partial<Record<Lang, string>>; approve?: Partial<Record<Lang, boolean>> } = {},
) {
  return {
    baseServings: recipe.baseServings,
    minutes: recipe.minutes,
    prepMinutes: recipe.prepMinutes,
    cookMinutes: recipe.cookMinutes,
    difficulty: recipe.difficulty,
    course: recipe.course,
    cuisine: recipe.cuisine,
    visibility: changes.visibility ?? null,
    sourceUrl: recipe.sourceUrl,
    translations: recipe.translations.map((entry) => ({
      lang: entry.lang,
      title: changes.titles?.[entry.lang] ?? entry.title,
      description: entry.description,
      approve: changes.approve?.[entry.lang] ?? false,
    })),
    ingredients: recipe.ingredients.map((line) => ({
      productId: line.productId,
      quantity: line.quantity,
      isOptional: line.isOptional,
      notes: line.notes,
    })),
    steps: recipe.steps.map((step) => ({ texts: step.texts })),
  };
}

/** The keys of the `errors` of a 400 validation problem, lower-cased (the field names the server complains about). */
export function validationKeys(response: Cypress.Response<unknown>): string[] {
  const errors = (response.body as { errors?: Record<string, unknown> }).errors ?? {};
  return Object.keys(errors).map((key) => key.toLowerCase());
}
