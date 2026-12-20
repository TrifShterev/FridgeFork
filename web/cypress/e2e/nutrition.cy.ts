// Recipe nutrition (nutrition plan section 9, Phase N4). The e2e seed calculates 40 recipes: High 1 (sweet-pancakes, 4 servings),
// Medium 2 (crepes, oven-pancake), Low 5 (meatballs, lemon-cake, herb-omelette, egg-butter-toast, apple-clafoutis) and
// Unavailable 32. appsettings.Testing.json has Nutrition:Enabled false, so the spec turns the global "nutrition" feature switch on
// through the admin API and puts it back (off) after the run, and unhides the High recipe whatever happened.
//   switch off: no panel and no badges
//   switch on : the panel on the High recipe (per serving fixed, whole recipe follows the stepper), JSON-LD with
//               NutritionInformation on High only, "≈" on Medium, badges on the course hub for High and Medium, none on Low
//   admin     : hiding the High recipe in the admin section removes its public panel, showing it brings it back
// Owner: qa-test.
import { signInAsAdminThroughForm } from '../support/auth';
import { t } from '../support/i18n';
import { superAdminToken } from '../support/snapE2e';

const FEATURE = '/api/v1/admin/features/nutrition';
const HIGH = 'sweet-pancakes';
const MEDIUM = 'crepes';
const LOW = 'herb-omelette';
const HUB = '/en/recipes/course/dessert';
const LOW_HUB = '/en/recipes/course/starter';

function setSwitch(enabled: boolean) {
  superAdminToken().then((token) => {
    cy.request({ method: 'PUT', url: FEATURE, headers: { Authorization: `Bearer ${token}` }, body: { enabled } })
      .its('status')
      .should('eq', 200);
  });
}

/** The recipe id of a seeded recipe (public detail, no switch needed). */
function recipeId(slug: string): Cypress.Chainable<string> {
  return cy.request<{ id: string }>(`/api/v1/recipes/${slug}?lang=en`).its('body.id');
}

function setHiddenByApi(id: string, hidden: boolean) {
  superAdminToken().then((token) => {
    cy.request({
      method: 'PUT',
      url: `/api/v1/admin/nutrition/recipes/${id}/hidden`,
      headers: { Authorization: `Bearer ${token}` },
      body: { hidden },
    })
      .its('status')
      .should('eq', 200);
  });
}

/** A hub ticket of one recipe, found by its link. */
function ticketOf(slug: string) {
  return cy.get(`[data-cy="hub-recipe-link"][href="/en/recipes/${slug}"]`).closest('[data-cy="hub-recipe"]');
}

/** The JSON-LD nodes of the head, flattened out of any @graph. */
function headJsonLdText(): Cypress.Chainable<string> {
  return cy.document().then((doc) =>
    Array.from(doc.head.querySelectorAll('script[type="application/ld+json"]'))
      .map((script) => script.textContent ?? '')
      .join('\n'),
  );
}

/**
 * The browse endpoint is public-cached for an hour, so the browser would serve the switch-off hub response after the switch is
 * turned on. The cache is a product feature, not what this spec tests: strip it from the response.
 */
beforeEach(() => {
  cy.intercept({ method: 'GET', pathname: '/api/v1/recipes/browse' }, (req) => {
    req.continue((res) => {
      res.headers['cache-control'] = 'no-store';
    });
  });
});

describe('Recipe nutrition', () => {
  after(() => {
    setSwitch(false);
    recipeId(HIGH).then((id) => {
      setHiddenByApi(id, false);
    });
  });

  describe('with the feature switch off (the Testing default)', () => {
    before(() => {
      setSwitch(false);
    });

    it('the recipe page has no nutrition panel', () => {
      cy.visit(`/en/recipes/${HIGH}`);

      cy.dataCy('recipe-title').should('be.visible');
      cy.dataCy('nutrition-panel').should('not.exist');
    });

    it('no ticket on the course hub carries a badge', () => {
      cy.visit(HUB);

      cy.dataCy('hub-recipe').should('have.length.greaterThan', 2);
      cy.dataCy('hub-recipe-nutrition').should('not.exist');
    });

    it('the page has no NutritionInformation in its JSON-LD', () => {
      cy.visit(`/bg/recipes/${HIGH}`);

      cy.dataCy('recipe-title').should('be.visible');
      headJsonLdText().should('not.contain', 'NutritionInformation');
    });
  });

  describe('with the feature switch on', () => {
    before(() => {
      setSwitch(true);
    });

    it('the High recipe page shows the panel with an exact (no "≈") kcal value', () => {
      cy.visit(`/en/recipes/${HIGH}`);

      cy.dataCy('nutrition-panel').should('be.visible');
      cy.dataCy('nutrition-title').should('have.text', t('en', 'nutrition.title'));
      cy.dataCy('nutrition-kcal').should('contain.text', 'kcal').and('not.contain.text', '≈');
      cy.dataCy('nutrition-status-estimated').should('not.exist');
      cy.dataCy('nutrition-status-partial').should('not.exist');
    });

    it('per serving stays fixed while the stepper changes the whole-recipe value', () => {
      cy.intercept({ method: 'GET', pathname: /^\/api\/v1\/recipes\//, query: { servings: '5' } }).as('servings5');
      cy.visit(`/en/recipes/${HIGH}`);
      cy.dataCy('nutrition-panel').should('be.visible');

      cy.dataCy('nutrition-kcal').then(($kcal) => $kcal.text()).as('perServing');
      cy.dataCy('nutrition-scope-whole-recipe').check({ force: true });
      cy.dataCy('nutrition-caption').should('have.text', t('en', 'nutrition.caption.wholeRecipe', { count: 4 }));
      cy.dataCy('nutrition-kcal').then(($kcal) => $kcal.text()).as('wholeFour');

      cy.dataCy('recipe-servings-increment').click();
      cy.dataCy('recipe-servings-value').should('have.text', t('en', 'recipeCard.servings', { count: 5 }));
      cy.wait('@servings5');
      cy.dataCy('nutrition-caption').should('have.text', t('en', 'nutrition.caption.wholeRecipe', { count: 5 }));
      cy.get<string>('@wholeFour').then((wholeFour) => {
        cy.dataCy('nutrition-kcal').should(($kcal) => {
          expect($kcal.text(), 'whole-recipe energy for 5 servings').not.to.equal(wholeFour);
        });
      });

      cy.dataCy('nutrition-scope-per-serving').check({ force: true });
      cy.get<string>('@perServing').then((perServing) => {
        cy.dataCy('nutrition-kcal').should('have.text', perServing);
      });
    });

    it('the High recipe puts NutritionInformation in its JSON-LD', () => {
      cy.visit(`/bg/recipes/${HIGH}`);

      cy.dataCy('nutrition-panel').should('be.visible');
      headJsonLdText().should('contain', 'NutritionInformation').and('contain', 'calories');
    });

    it('a Medium recipe shows "≈" and the Estimated line, and no nutrition in its JSON-LD', () => {
      cy.visit(`/bg/recipes/${MEDIUM}`);

      cy.dataCy('nutrition-panel').should('be.visible');
      cy.dataCy('nutrition-kcal').should('contain.text', '≈');
      cy.dataCy('nutrition-status-estimated').should('have.text', t('bg', 'nutrition.statusEstimated'));
      headJsonLdText().should('not.contain', 'NutritionInformation');
    });

    it('a Low recipe page shows the partial line but its card has no badge', () => {
      cy.visit(`/en/recipes/${LOW}`);

      cy.dataCy('nutrition-status-partial').should('have.text', t('en', 'nutrition.statusPartial'));

      cy.visit(LOW_HUB);
      ticketOf(LOW).should('be.visible');
      ticketOf(LOW).find('[data-cy="hub-recipe-nutrition"]').should('not.exist');
    });

    it('cards on the course hub show the badge for High and Medium', () => {
      cy.visit(HUB);

      ticketOf(HIGH).find('[data-cy="hub-recipe-nutrition"]').should('contain.text', 'kcal').and('not.contain.text', '≈');
      ticketOf(MEDIUM).find('[data-cy="hub-recipe-nutrition"]').should('contain.text', 'kcal').and('contain.text', '≈');
    });
  });

  describe('an admin hides the High recipe', () => {
    before(() => {
      setSwitch(true);
    });

    it('the hide toggle removes the public panel and showing it brings the panel back', () => {
      recipeId(HIGH).then((id) => {
        setHiddenByApi(id, false);
        signInAsAdminThroughForm('en');
        cy.visit(`/en/admin/recipes/${id}`);

        cy.dataCy('admin-recipe-nutrition').should('be.visible');
        cy.dataCy('admin-recipe-nutrition-public').should('have.text', t('en', 'admin.form.nutrition.shown'));
        cy.dataCy('admin-recipe-nutrition-hidden-toggle').should('have.text', t('en', 'admin.form.nutrition.hide')).click();
        cy.dataCy('admin-recipe-nutrition-hidden-toggle').should('have.text', t('en', 'admin.form.nutrition.show'));
        cy.dataCy('admin-recipe-nutrition-public').should('have.text', t('en', 'admin.form.nutrition.notShown'));
        cy.dataCy('admin-recipe-nutrition-hidden-info').should('be.visible');

        // A guest no longer sees the panel (or the badge on the hub).
        cy.clearCookies();
        cy.visit(`/en/recipes/${HIGH}`);
        cy.dataCy('recipe-title').should('be.visible');
        cy.dataCy('nutrition-panel').should('not.exist');
        cy.visit(HUB);
        ticketOf(HIGH).should('be.visible');
        ticketOf(HIGH).find('[data-cy="hub-recipe-nutrition"]').should('not.exist');

        // Show again from the admin page.
        signInAsAdminThroughForm('en');
        cy.visit(`/en/admin/recipes/${id}`);
        cy.dataCy('admin-recipe-nutrition-hidden-toggle').should('have.text', t('en', 'admin.form.nutrition.show')).click();
        cy.dataCy('admin-recipe-nutrition-hidden-toggle').should('have.text', t('en', 'admin.form.nutrition.hide'));
        cy.dataCy('admin-recipe-nutrition-hidden-info').should('not.exist');

        cy.clearCookies();
        cy.visit(`/en/recipes/${HIGH}`);
        cy.dataCy('nutrition-panel').should('be.visible');
      });
    });
  });
});
