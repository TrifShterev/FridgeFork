/// <reference types="cypress" />
// Visual baselines of the recipe page's diet tags (visual-regression-cypress skill): a few pills, all seven wrapping on a
// phone, and Finnish labels. Create or refresh them only on purpose:
//   npm --prefix web exec cypress -- run --component --spec cypress/component/RecipeDietsVisual.cy.ts --expose "pluginVisualRegressionUpdateImages=true"
import { createElement } from 'react';
import type { DietCode } from '../../src/api/generated/model/dietCode';
import type { RecipeDetailDto } from '../../src/api/generated/model/recipeDetailDto';
import { RecipePage } from '../../src/features/recipe/RecipePage';
import { dc } from '../support/dc';
import { freezeAnimations } from '../support/freezeAnimations';
import type { Lang } from '../support/i18n';
import { mountConnected } from '../support/mountConnected';
import { ALL_DIETS, recipeWith } from '../support/recipeFixtures';

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  diffConfig: { includeAA: false },
} as const;

function mountRecipe(lang: Lang, recipe: RecipeDetailDto) {
  cy.intercept({ method: 'GET', pathname: `/api/v1/recipes/${recipe.slug}` }, { body: recipe }).as('getRecipe');
  mountConnected(lang, createElement(RecipePage), {
    route: { path: '/:lang/recipes/:slug', entry: `/${lang}/recipes/${recipe.slug}` },
  });
  dc('recipe-diets').should('be.visible');
  freezeAnimations();
}

function snapshotDiets(diets: DietCode[], lang: Lang, width: number) {
  cy.viewport(width, 900);
  mountRecipe(lang, recipeWith(diets));
  dc('recipe-diets').matchImage(MATCH);
}

describe('Recipe diet tags visual baselines', () => {
  it('two diets, English', () => {
    snapshotDiets(['vegetarian', 'glutenFree'], 'en', 1000);
  });

  it('all seven diets wrap on a 390 px phone', () => {
    snapshotDiets(ALL_DIETS, 'en', 390);
  });

  it('Finnish labels', () => {
    snapshotDiets(['vegetarian', 'lactoseFree', 'mediterranean'], 'fi', 1000);
  });

  it('Bulgarian labels', () => {
    snapshotDiets(['vegan', 'keto', 'pescatarian'], 'bg', 1000);
  });
});
