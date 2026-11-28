// The Fork-o-meter, end to end against the real API: a signed-in user rates a recipe with 4 forks, the vote survives a
// reload (it comes from the server), and the recipe's card on the results page shows the badge with the new average and
// count. A guest sees the same rating but cannot vote. The vote is taken back at the end, so the spec can run again.
// The account is reset through the API first. Owner: qa-test.
import { signInThroughForm } from '../support/auth';
import { E2E_USER, POTATO_EGG_RECIPE, THREE_PRODUCTS } from '../support/e2eData';
import { t } from '../support/i18n';
import { freshAccount } from '../support/shoppingListApi';

const RECIPE_URL = `/en/recipes/${POTATO_EGG_RECIPE.slug}`;
const RATING_URL = /\/api\/v1\/me\/recipe-ratings\/[0-9a-f-]{36}$/;

/** Takes back the account's vote on the recipe through the API (set-up that needs no page). */
function clearVote(token: string) {
  cy.request<{ id: string }>({ url: `/api/v1/recipes/${POTATO_EGG_RECIPE.slug}`, qs: { lang: 'en' } })
    .its('body.id')
    .then((recipeId) => {
      cy.request({ method: 'DELETE', url: `/api/v1/me/recipe-ratings/${recipeId}`, headers: { Authorization: `Bearer ${token}` } })
        .its('status')
        .should('eq', 200);
    });
}

describe('Fork-o-meter', () => {
  it('a guest sees the rating block but a click on a fork asks to log in', () => {
    cy.visit(RECIPE_URL);

    cy.dataCy('recipe-rating').should('be.visible');
    cy.dataCy('recipe-rating-fork-3').click();
    cy.location('search').should('contain', 'gate=rate');
  });

  it('rate a recipe, reload so the vote persists, then see the badge on the results card', () => {
    freshAccount(E2E_USER).then((token) => {
      cy.request({ method: 'DELETE', url: '/api/v1/me/fridge', headers: { Authorization: `Bearer ${token}` } })
        .its('status')
        .should('eq', 204);
      clearVote(token);

      signInThroughForm('en', E2E_USER);
      cy.visit('/en/fridge');
      cy.addProducts('en', THREE_PRODUCTS);

      // Rate: 4 forks.
      cy.intercept({ method: 'PUT', pathname: RATING_URL }).as('rate');
      cy.visit(RECIPE_URL);
      cy.dataCy('recipe-rating').should('be.visible');
      cy.dataCy('recipe-rating-empty').should('have.text', t('en', 'recipe.rating.none'));
      cy.dataCy('recipe-rating-fork-4').click();
      cy.wait('@rate').its('response.statusCode').should('eq', 200);
      cy.dataCy('recipe-rating-toast').should('contain.text', t('en', 'recipe.rating.toast'));
      cy.dataCy('recipe-rating-fork-4').should('have.attr', 'aria-checked', 'true');
      cy.dataCy('recipe-rating-average').should('have.text', '4.0');
      cy.dataCy('recipe-rating-count').should('have.text', t('en', 'recipe.rating.count', { count: 1 }));

      // Reload: the vote comes back from the server.
      cy.reload();
      cy.dataCy('recipe-rating-average').should('have.text', '4.0');
      cy.dataCy('recipe-rating-fork-4').should('have.attr', 'aria-checked', 'true');
      cy.dataCy('recipe-rating-remove').should('be.visible');

      // The results card of the same recipe carries the badge.
      cy.visit('/en/recipes');
      cy.dataCy('results-recipes').should('be.visible');
      cy.contains('[data-cy="results-recipe"]', POTATO_EGG_RECIPE.titles.en)
        .find('[data-cy="results-recipe-score"]')
        .should('contain.text', '4.0')
        .and('have.attr', 'aria-label', t('en', 'recipeCard.rating', { average: '4.0', count: 1 }));

      // Clean-up: take the vote back through the UI; the next run starts unrated.
      cy.visit(RECIPE_URL);
      cy.intercept({ method: 'DELETE', pathname: RATING_URL }).as('unrate');
      cy.dataCy('recipe-rating-remove').click();
      cy.wait('@unrate').its('response.statusCode').should('eq', 200);
      cy.dataCy('recipe-rating-empty').should('be.visible');
    });
  });
});
