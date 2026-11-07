// Recipe photos for a guest: the results card shows the photo with the course chip (and a card without a photo keeps the
// tinted placeholder), and opening the recipe shows the photo as the cover, the course as the first tag and the credit
// link. The suggestions and the recipe are stubbed (the photo is a stub too), so the spec is independent of the seed.
import { Course } from '../../src/api/generated/model/course';
import { THREE_PRODUCTS } from '../support/e2eData';
import { t } from '../support/i18n';
import { recipeWith } from '../support/recipeFixtures';
import { PHOTO_PATH, stubPhotoLoads } from '../support/recipePhotos';

const CREDIT = {
  name: 'FoodiesFeed',
  url: 'https://www.foodiesfeed.com/free-food-photo/pizza-salami-close-up',
};

/** A results card as POST /api/v1/suggestions sends it (the fields the card reads). */
function suggestion(recipeId: string, slug: string, title: string, imageUrl: string | null) {
  return {
    recipeId,
    slug,
    title,
    language: 'en',
    origin: 'catalogue',
    course: 'main',
    cuisine: 'bulgarian',
    minutes: 25,
    difficulty: 'easy',
    imageUrl,
    coverage: 1,
    requiredCount: 3,
    matchedCount: 3,
    usedProductIds: [],
    missing: [],
  };
}

const WITH_PHOTO = suggestion('00000000-0000-0000-0000-0000000000a1', 'photo-soup', 'Photo soup', PHOTO_PATH);
const WITHOUT_PHOTO = suggestion('00000000-0000-0000-0000-0000000000a2', 'plain-soup', 'Plain soup', null);

describe('Recipe photos (guest)', () => {
  it('results show the photo and chip, the placeholder for a card without one; the recipe page shows the photo, tag and credit', () => {
    stubPhotoLoads();
    cy.intercept('POST', '/api/v1/suggestions', {
      statusCode: 200,
      body: {
        gate: 'recipes',
        productCount: 3,
        source: 'local',
        recipes: [WITH_PHOTO, WITHOUT_PHOTO],
        menus: [],
        ignoredProductIds: [],
      },
    }).as('suggest');
    cy.intercept({ method: 'GET', pathname: '/api/v1/recipes/photo-soup' }, {
      body: recipeWith([], {
        slug: 'photo-soup',
        title: 'Photo soup',
        course: Course.main,
        imageUrl: PHOTO_PATH,
        imageCredit: CREDIT,
      }),
    }).as('getRecipe');

    // Results: the first card has a photo and the chip, the second the placeholder.
    cy.visitWithFridge('/en/recipes', 'en', THREE_PRODUCTS);
    cy.wait('@suggest');
    cy.wait('@photo');

    cy.dataCy('results-recipe').should('have.length', 2);
    cy.dataCy('results-recipe').eq(0).within(() => {
      cy.dataCy('results-recipe-photo').should('be.visible').and('have.attr', 'src', PHOTO_PATH);
      cy.dataCy('results-recipe-course').should('be.visible').and('have.text', t('en', 'course.main'));
      cy.dataCy('results-recipe-no-photo').should('not.exist');
    });
    cy.dataCy('results-recipe').eq(1).within(() => {
      cy.dataCy('results-recipe-no-photo').should('be.visible').and('contain.text', t('en', 'course.main'));
      cy.dataCy('results-recipe-photo').should('not.exist');
      cy.dataCy('results-recipe-course').should('not.exist');
    });
    cy.dataCy('results-recipe-photo').should('have.length', 1);

    // Open the card with the photo: the recipe page shows the photo as its cover, the course as the first tag, the credit.
    cy.dataCy('results-recipe').eq(0).find('[data-cy="results-recipe-view"]').click();
    cy.location('pathname').should('eq', '/en/recipes/photo-soup');
    cy.wait('@getRecipe');

    cy.dataCy('recipe-title').should('have.text', 'Photo soup');
    cy.dataCy('recipe-photo').should('be.visible').and('have.attr', 'src', PHOTO_PATH);
    cy.dataCy('recipe-cover').should('not.contain.text', t('en', 'course.main'));
    cy.dataCy('recipe-course').should('be.visible').and('have.text', t('en', 'course.main'));
    cy.dataCy('recipe-course').parent().children().first().should('have.attr', 'data-cy', 'recipe-course');
    cy.dataCy('recipe-photo-credit')
      .should('be.visible')
      .and('have.text', t('en', 'recipe.photoCredit', { name: CREDIT.name }))
      .and('have.attr', 'href', CREDIT.url)
      .and('have.attr', 'target', '_blank')
      .and('have.attr', 'rel', 'noopener noreferrer nofollow ugc');
  });
});
