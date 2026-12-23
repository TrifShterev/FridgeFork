// Recipe nutrition review, one end-to-end check (docs/nutrition-recipe-review-plan.md). The e2e seed flags no recipe, so
// the spec gives the seeded High recipe 100 servings in the admin form (saving recalculates in the same request; the
// recalculation worker is off in Testing): a few kcal per serving, which the energy-per-serving rule flags. A guest then
// sees no nutrition, an Admin accepts in Admin → Nutrition → Recipes, the guest sees it, the Admin undoes it on the recipe
// edit page and it is hidden again. Servings, the acceptance and the feature switch are put back afterwards.
// Screenshots (b2-free names `review-e2e-*`) show the two admin views in the real layout. Owner: qa-test.
import { signInAsAdminThroughForm } from '../support/auth';
import { t } from '../support/i18n';
import { superAdminToken } from '../support/snapE2e';

const RECIPE = 'sweet-pancakes';
const FEATURE = '/api/v1/admin/features/nutrition';
const NUTRITION = '/api/v1/admin/nutrition';

/** One SuperAdmin token per hook: each sign-in waits for a fresh TOTP step (~30 s). */
let adminToken = '';
let recipeId = '';
let servings = '';

function takeAdminToken() {
  superAdminToken().then((token) => {
    adminToken = token;
  });
}

function asAdmin<T>(method: 'GET' | 'PUT', url: string, body?: object): Cypress.Chainable<Cypress.Response<T>> {
  return cy
    .wrap(null, { log: false })
    .then(() => cy.request<T>({ method, url, body, headers: { Authorization: `Bearer ${adminToken}` } }));
}

/** Sets the servings in the admin recipe form and saves (already signed in as the Admin). */
function saveServings(value: () => string) {
  // Queued: the id and the servings are only known once the earlier requests have run.
  cy.then(() => {
    cy.intercept({ method: 'PUT', pathname: `/api/v1/admin/recipes/${recipeId}` }).as('saveRecipe');
    cy.visit(`/en/admin/recipes/${recipeId}`);
    cy.dataCy('admin-form-servings').clear().type(value());
    cy.dataCy('admin-form-save').click();
    cy.wait('@saveRecipe').its('response.statusCode').should('eq', 200);
  });
}

/** The recipe page as a guest: the nutrition panel is there or not. */
function guestSees(shown: boolean) {
  cy.clearCookies();
  cy.visit(`/en/recipes/${RECIPE}`);
  cy.dataCy('recipe-title').should('be.visible');
  cy.dataCy('nutrition-panel').should(shown ? 'be.visible' : 'not.exist');
}

function noSidewaysScroll() {
  cy.document().its('documentElement').should((root) => {
    expect(root.scrollWidth).to.be.at.most(root.clientWidth);
  });
}

beforeEach(() => {
  // The recipe answers are public-cached; the cache is not what this spec tests.
  cy.intercept({ method: 'GET', pathname: `/api/v1/recipes/${RECIPE}` }, (req) => {
    delete req.headers['if-none-match'];
    req.continue((res) => {
      res.headers['cache-control'] = 'no-store';
    });
  });
});

describe('Recipe nutrition review', () => {
  before(() => {
    takeAdminToken();
    asAdmin('PUT', FEATURE, { enabled: true });
    cy.request<{ id: string }>(`/api/v1/recipes/${RECIPE}?lang=en`).then(({ body }) => {
      recipeId = body.id;
      asAdmin<{ baseServings: number }>('GET', `/api/v1/admin/recipes/${recipeId}`).then((recipe) => {
        servings = String(recipe.body.baseServings);
      });
    });
    signInAsAdminThroughForm('en');
    saveServings(() => '100');
    cy.clearCookies();
  });

  after(() => {
    takeAdminToken();
    cy.then(() => {
      asAdmin('PUT', `${NUTRITION}/recipes/${recipeId}/review`, { accepted: false }).its('status').should('eq', 200);
    });
    signInAsAdminThroughForm('en');
    saveServings(() => servings);
    cy.then(() => {
      asAdmin<{ needsReview: boolean }>('GET', `${NUTRITION}/recipes/${recipeId}`).its('body.needsReview').should('eq', false);
    });
    asAdmin('PUT', FEATURE, { enabled: false });
  });

  it('flagged → hidden from a guest; Accept in the Recipes tab shows it; Undo on the recipe page hides it again', () => {
    guestSees(false);

    signInAsAdminThroughForm('en');
    cy.visit('/en/admin/nutrition?tab=recipes');
    cy.get(`[data-cy="nutrition-recipe-row"][data-recipe-id="${recipeId}"]`).within(() => {
      cy.dataCy('nutrition-recipe-row-reasons-item').should('contain.text', 'kcal per serving (100 servings)');
      cy.dataCy('nutrition-recipe-accept').should('be.visible');
    });
    noSidewaysScroll();
    cy.screenshot('review-e2e-tab-desktop', { capture: 'fullPage', overwrite: true });
    cy.viewport(390, 844);
    noSidewaysScroll();
    cy.screenshot('review-e2e-tab-mobile', { capture: 'fullPage', overwrite: true });
    cy.viewport(1280, 800);

    cy.get(`[data-cy="nutrition-recipe-row"][data-recipe-id="${recipeId}"]`).find('[data-cy="nutrition-recipe-accept"]').click();
    cy.dataCy('nutrition-recipe-result').should('contain.text', 'Accepted');
    cy.get(`[data-cy="nutrition-recipe-row"][data-recipe-id="${recipeId}"]`).should('not.exist');

    guestSees(true);

    signInAsAdminThroughForm('en');
    cy.then(() => cy.visit(`/en/admin/recipes/${recipeId}`));
    cy.dataCy('nutrition-recipe-section-accepted').should('have.text', t('en', 'admin.nutrition.review.accepted'));
    // Viewport captures: an element capture cannot be cropped in this layout.
    cy.dataCy('nutrition-recipe-section').scrollIntoView();
    cy.screenshot('review-e2e-section-desktop', { capture: 'viewport', overwrite: true });
    cy.viewport(390, 844);
    noSidewaysScroll();
    cy.dataCy('nutrition-recipe-section').scrollIntoView();
    cy.screenshot('review-e2e-section-mobile', { capture: 'viewport', overwrite: true });
    cy.viewport(1280, 800);

    cy.dataCy('nutrition-recipe-section-undo').click();
    cy.dataCy('nutrition-recipe-section-result').should('have.text', t('en', 'admin.nutrition.review.sectionUndone'));
    cy.dataCy('nutrition-recipe-section-accept').should('be.visible');

    guestSees(false);
  });
});
