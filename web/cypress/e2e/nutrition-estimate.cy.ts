// Estimated final weight, one end-to-end check (final-weight plan section 3). The e2e seed gives no recipe a dish type or
// its products a yield group, so this spec sets both on the seeded High recipe through the admin API and then saves the
// recipe in the admin form (saving recalculates in the same request; the recalculation worker is off in Testing). A guest
// then sees per 100 g enabled, marked "≈" and "estimated". Everything is put back afterwards.
// Owner: qa-test.
import { signInAsAdminThroughForm } from '../support/auth';
import { t } from '../support/i18n';
import { superAdminToken } from '../support/snapE2e';

const RECIPE = 'sweet-pancakes';
const FEATURE = '/api/v1/admin/features/nutrition';
const NUTRITION = '/api/v1/admin/nutrition';

interface AdminRecipeIngredients {
  ingredients: { productId: string }[];
}

/** One SuperAdmin token per hook: each sign-in waits for a fresh TOTP step (~30 s). */
let adminToken = '';

function takeAdminToken() {
  superAdminToken().then((token) => {
    adminToken = token;
  });
}

function asAdmin<T>(method: 'GET' | 'PUT', url: string, body?: object, failOnStatusCode = true): Cypress.Chainable<Cypress.Response<T>> {
  return cy
    .wrap(null, { log: false })
    .then(() => cy.request<T>({ method, url, body, failOnStatusCode, headers: { Authorization: `Bearer ${adminToken}` } }));
}

function withRecipe(run: (recipeId: string, productIds: string[]) => void) {
  cy.request<{ id: string }>(`/api/v1/recipes/${RECIPE}?lang=en`).then(({ body }) => {
    asAdmin<AdminRecipeIngredients>('GET', `/api/v1/admin/recipes/${body.id}`).then((recipe) => {
      run(body.id, [...new Set(recipe.body.ingredients.map((line) => line.productId))]);
    });
  });
}

/** Sets (or clears, with nulls) the labels the estimate reads. A product without a nutrition profile answers 409. */
function setLabels(recipeId: string, productIds: string[], dishType: 'pancakes' | null, yieldGroup: 'noChange' | null) {
  productIds.forEach((productId) => {
    asAdmin('PUT', `${NUTRITION}/products/${productId}/yield-group`, { yieldGroup }, false)
      .its('status')
      .should('be.oneOf', [200, 409]);
  });
  asAdmin('PUT', `${NUTRITION}/recipes/${recipeId}/dish-type`, { dishType }).its('status').should('eq', 200);
}

/** Saves the recipe unchanged in the admin form, which recalculates its stored nutrition. */
function saveRecipe(recipeId: string) {
  cy.intercept({ method: 'PUT', pathname: `/api/v1/admin/recipes/${recipeId}` }).as('saveRecipe');
  signInAsAdminThroughForm('en');
  cy.visit(`/en/admin/recipes/${recipeId}`);
  cy.dataCy('admin-form-save').click();
  cy.wait('@saveRecipe').its('response.statusCode').should('eq', 200);
}

describe('Recipe nutrition: estimated per 100 g', () => {
  before(() => {
    takeAdminToken();
    asAdmin('PUT', FEATURE, { enabled: true });
    withRecipe((recipeId, productIds) => {
      setLabels(recipeId, productIds, 'pancakes', 'noChange');
      saveRecipe(recipeId);
    });
    cy.clearCookies();
  });

  after(() => {
    takeAdminToken();
    withRecipe((recipeId, productIds) => {
      setLabels(recipeId, productIds, null, null);
      saveRecipe(recipeId);
    });
    asAdmin('PUT', FEATURE, { enabled: false });
  });

  it('a guest can switch to per 100 g, which is marked "≈" and estimated', () => {
    cy.visit(`/en/recipes/${RECIPE}`);
    cy.dataCy('nutrition-panel').should('be.visible');

    cy.dataCy('nutrition-scope-per-100g').should('not.be.disabled').check({ force: true });

    cy.dataCy('nutrition-per100g-estimated').should('have.text', t('en', 'nutrition.per100gEstimated'));
    cy.dataCy('nutrition-caption').should('have.text', t('en', 'nutrition.caption.per100gEstimated'));
    cy.dataCy('nutrition-kcal').should('contain.text', '≈');
    cy.dataCy('nutrition-per100g-hint').should('have.text', t('en', 'nutrition.per100gEstimatedHint'));
  });
});
