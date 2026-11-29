/// <reference types="cypress" />
// The recipe page with a photo: the photo is the hero cover and the course label moves from the cover to the first tag;
// the photo credit is a link to the photo page (https only, opened in a new tab, rel per AGENTS rule 8). With no photo (or
// a photo that fails to load) the cover is the placeholder photo with its "No picture yet" watermark, and the course tag
// is always shown. The photo is a stub (cypress/support/recipePhotos.ts); the recipe
// is stubbed with cy.intercept, so no server is involved.
// Visual baselines (desktop and a 360 px phone): create or refresh them only on purpose:
//   npm --prefix web exec cypress -- run --component --spec cypress/component/RecipePagePhoto.cy.ts --expose "pluginVisualRegressionUpdateImages=true"
import { createElement } from 'react';
import { Course } from '../../src/api/generated/model/course';
import type { ImageCreditDto } from '../../src/api/generated/model/imageCreditDto';
import type { RecipeDetailDto } from '../../src/api/generated/model/recipeDetailDto';
import { RecipePage } from '../../src/features/recipe/RecipePage';
import { dc } from '../support/dc';
import { freezeAnimations } from '../support/freezeAnimations';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountConnected } from '../support/mountConnected';
import { recipeWith } from '../support/recipeFixtures';
import { PHOTO_PATH, stubPhotoFails, stubPhotoLoads } from '../support/recipePhotos';

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  diffConfig: { includeAA: false },
} as const;

const CREDIT: ImageCreditDto = {
  name: 'FoodiesFeed',
  url: 'https://www.foodiesfeed.com/free-food-photo/pizza-salami-close-up',
};

function photoRecipe(rest: Partial<RecipeDetailDto> = {}): RecipeDetailDto {
  return recipeWith([], {
    course: Course.main,
    imageUrl: PHOTO_PATH,
    imageCredit: CREDIT,
    ...rest,
  });
}

function mountRecipe(lang: Lang, recipe: RecipeDetailDto) {
  cy.intercept({ method: 'GET', pathname: `/api/v1/recipes/${recipe.slug}` }, { body: recipe }).as('getRecipe');
  mountConnected(lang, createElement(RecipePage), {
    route: { path: '/:lang/recipes/:slug', entry: `/${lang}/recipes/${recipe.slug}` },
  });
  dc('recipe-title').should('have.text', recipe.title);
}

describe('Recipe page with a photo', () => {
  LANGS.forEach((lang) => {
    it(`${lang}: the photo is the cover, the course is the first tag, and the credit links to the photo page`, () => {
      stubPhotoLoads();
      mountRecipe(lang, photoRecipe());

      cy.wait('@photo');
      dc('recipe-photo')
        .should('be.visible')
        .and('have.attr', 'src', PHOTO_PATH)
        .and(($img) => {
          expect(($img[0] as HTMLImageElement).naturalWidth, 'decoded photo').to.be.greaterThan(0);
        });

      // The big course label is gone from the cover: it is only in the tag.
      dc('recipe-cover').should('be.visible').and('not.contain.text', t(lang, 'course.main'));

      dc('recipe-course').should('be.visible').and('have.text', t(lang, 'course.main'));
      dc('recipe-course')
        .parent()
        .children()
        .first()
        .should('have.attr', 'data-cy', 'recipe-course');

      dc('recipe-photo-credit')
        .should('be.visible')
        .and('have.text', t(lang, 'recipe.photoCredit', { name: CREDIT.name }))
        .and('have.attr', 'href', CREDIT.url)
        .and('have.attr', 'target', '_blank')
        .and('have.attr', 'rel', 'noopener noreferrer nofollow ugc');
    });
  });

  it('a credit that is not https is shown as no link at all (the photo stays)', () => {
    stubPhotoLoads();
    mountRecipe('en', photoRecipe({ imageCredit: { name: 'FoodiesFeed', url: 'http://www.foodiesfeed.com/free-food-photo/x' } }));

    cy.wait('@photo');
    dc('recipe-photo').should('be.visible');
    dc('recipe-photo-credit').should('not.exist');
    dc('recipe-course').should('be.visible');
  });

  it('a javascript: credit URL is never linked', () => {
    stubPhotoLoads();
    mountRecipe('en', photoRecipe({ imageCredit: { name: 'Bad', url: 'javascript:alert(1)' } }));

    cy.wait('@photo');
    dc('recipe-photo').should('be.visible');
    dc('recipe-photo-credit').should('not.exist');
  });

  it('a photo that fails to load falls back to the placeholder cover (watermark, no course text), the tag stays, and no credit', () => {
    stubPhotoFails();
    mountRecipe('en', photoRecipe());

    cy.wait('@photo');
    dc('recipe-photo').should('not.exist');
    dc('recipe-photo-credit').should('not.exist');
    dc('recipe-cover').should('be.visible').and('contain.text', t('en', 'photo.noPictureYet'));
    dc('recipe-cover').should('not.contain.text', t('en', 'course.main'));
    dc('recipe-course').should('be.visible').and('have.text', t('en', 'course.main'));
  });

  it('a recipe with no photo shows the placeholder cover with its watermark, the course in the tag, and no credit', () => {
    mountRecipe('en', recipeWith([], { course: Course.main }));

    dc('recipe-cover').should('be.visible').and('contain.text', t('en', 'photo.noPictureYet'));
    dc('recipe-cover').should('not.contain.text', t('en', 'course.main'));
    dc('recipe-photo').should('not.exist');
    dc('recipe-course').should('be.visible').and('have.text', t('en', 'course.main'));
    dc('recipe-photo-credit').should('not.exist');
  });

  LANGS.forEach((lang) => {
    it(`${lang}: the placeholder watermark of a recipe with no photo is in the UI language and hidden from screen readers`, () => {
      mountRecipe(lang, recipeWith([], { course: Course.main }));

      dc('recipe-cover-watermark').should('have.text', t(lang, 'photo.noPictureYet')).and('have.attr', 'aria-hidden', 'true');
    });
  });

  it('an English CSV photo credits Kaggle under CC BY-SA 3.0, linking the licence', () => {
    const kaggle: ImageCreditDto = {
      name: 'Kaggle (CC BY-SA 3.0)',
      url: 'https://creativecommons.org/licenses/by-sa/3.0/',
    };
    stubPhotoLoads();
    mountRecipe('en', photoRecipe({ imageCredit: kaggle }));

    cy.wait('@photo');
    dc('recipe-photo-credit')
      .should('be.visible')
      .and('have.text', 'Photo: Kaggle (CC BY-SA 3.0)')
      .and('have.attr', 'href', kaggle.url)
      .and('have.attr', 'rel', 'noopener noreferrer nofollow ugc');
  });

  it('a credit without a photo is not shown either', () => {
    mountRecipe('en', recipeWith([], { course: Course.main, imageCredit: CREDIT }));

    dc('recipe-photo-credit').should('not.exist');
    dc('recipe-cover').should('be.visible');
  });
});

describe('Recipe page photo visual baselines', () => {
  it('the hero with a photo, desktop', () => {
    stubPhotoLoads();
    cy.viewport(1200, 900);
    mountRecipe('en', photoRecipe());

    cy.wait('@photo');
    dc('recipe-photo').should(($img) => {
      expect(($img[0] as HTMLImageElement).naturalWidth).to.be.greaterThan(0);
    });
    freezeAnimations();
    dc('recipe-page').find('header').first().matchImage(MATCH);
  });

  it('the hero with a photo, 360 px phone', () => {
    stubPhotoLoads();
    cy.viewport(360, 1500);
    mountRecipe('en', photoRecipe());

    cy.wait('@photo');
    dc('recipe-photo').should(($img) => {
      expect(($img[0] as HTMLImageElement).naturalWidth).to.be.greaterThan(0);
    });
    freezeAnimations();
    // The mobile back bar is sticky: the element screenshot scrolls and would stitch it in a second time between the buttons.
    cy.document().then((doc) => {
      const style = doc.createElement('style');
      style.textContent = '[class*="topBar"] { position: static !important; }';
      doc.head.append(style);
    });
    dc('recipe-page').find('header').first().matchImage(MATCH);
  });
});
