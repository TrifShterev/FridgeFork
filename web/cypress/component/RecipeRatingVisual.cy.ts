/// <reference types="cypress" />
// Visual baselines of the Fork-o-meter (visual-regression-cypress skill): the empty state, an average with no vote, the
// caller's own vote on a desktop and a 390 px phone, and Finnish labels. Animations are frozen. Create or refresh them
// only on purpose:
//   npm --prefix web exec cypress -- run --component --spec cypress/component/RecipeRatingVisual.cy.ts --expose "pluginVisualRegressionUpdateImages=true"
import { createElement } from 'react';
import type { RecipeRatingDto } from '../../src/api/generated/model/recipeRatingDto';
import { RecipePage } from '../../src/features/recipe/RecipePage';
import { dc } from '../support/dc';
import { freezeAnimations } from '../support/freezeAnimations';
import type { Lang } from '../support/i18n';
import { mountConnected, USER } from '../support/mountConnected';
import { recipeWith } from '../support/recipeFixtures';

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  diffConfig: { includeAA: false },
} as const;

function snapshotRating(lang: Lang, rating: RecipeRatingDto, width: number, signedIn = true) {
  cy.viewport(width, 900);
  const recipe = recipeWith([], { rating });
  cy.intercept({ method: 'GET', pathname: `/api/v1/recipes/${recipe.slug}` }, { body: recipe }).as('getRecipe');
  mountConnected(lang, createElement(RecipePage), {
    ...(signedIn ? { user: USER } : {}),
    route: { path: '/:lang/recipes/:slug', entry: `/${lang}/recipes/${recipe.slug}` },
  });
  dc('recipe-rating').should('be.visible');
  freezeAnimations();
  dc('recipe-rating').matchImage(MATCH);
}

describe('Fork-o-meter visual baselines', () => {
  it('empty state, English', () => {
    snapshotRating('en', { average: null, count: 0, myStars: null }, 1000);
  });

  it('an average of 4.3 and no vote, English', () => {
    snapshotRating('en', { average: 4.3, count: 12, myStars: null }, 1000, false);
  });

  it('the caller\'s own vote of 4, English', () => {
    snapshotRating('en', { average: 4.3, count: 12, myStars: 4 }, 1000);
  });

  it('the caller\'s own vote on a 390 px phone', () => {
    snapshotRating('en', { average: 3.5, count: 2, myStars: 2 }, 390);
  });

  it('Finnish labels', () => {
    snapshotRating('fi', { average: 4.7, count: 31, myStars: null }, 1000);
  });
});
