/// <reference types="cypress" />
// The diet pills on the recipe page: one per code in the order the API sends, labelled from `diets.<code>.title` in bg, en
// and fi, nothing at all when the recipe fits no diet, and never interactive (no button, link or tab stop). The old
// "source link" is gone from the page. The recipe is stubbed with cy.intercept; no server is involved.
import { createElement } from 'react';
import type { DietCode } from '../../src/api/generated/model/dietCode';
import { RecipePage } from '../../src/features/recipe/RecipePage';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountConnected } from '../support/mountConnected';
import { ALL_DIETS, recipeWith } from '../support/recipeFixtures';
import type { RecipeDetailDto } from '../../src/api/generated/model/recipeDetailDto';

function mountRecipe(lang: Lang, recipe: RecipeDetailDto) {
  cy.intercept({ method: 'GET', pathname: `/api/v1/recipes/${recipe.slug}` }, { body: recipe }).as('getRecipe');
  mountConnected(lang, createElement(RecipePage), {
    route: { path: '/:lang/recipes/:slug', entry: `/${lang}/recipes/${recipe.slug}` },
  });
  dc('recipe-title').should('have.text', recipe.title);
}

describe('Recipe page diet pills', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: one pill per diet, in the API's order, with the localized label`, () => {
      const diets: DietCode[] = ['vegetarian', 'glutenFree', 'keto', 'mediterranean'];
      mountRecipe(lang, recipeWith(diets));

      dc('recipe-diets').should('be.visible').and('have.attr', 'aria-label', t(lang, 'recipe.dietsLabel'));
      dc('recipe-diets').find('li').should('have.length', diets.length);
      dc('recipe-diets')
        .find('li')
        .then(($pills) => {
          expect([...$pills].map((pill) => pill.getAttribute('data-cy'))).to.deep.equal(diets.map((diet) => `recipe-diet-${diet}`));
        });
      diets.forEach((diet) => {
        dc(`recipe-diet-${diet}`).should('be.visible').and('contain.text', t(lang, `diets.${diet}.title`));
      });
      dc('recipe-diet-vegan').should('not.exist');
    });
  });

  it('all seven diets render, each with a different label', () => {
    mountRecipe('en', recipeWith(ALL_DIETS));

    dc('recipe-diets').find('li').should('have.length', 7);
    dc('recipe-diets')
      .find('li')
      .then(($pills) => {
        const labels = [...$pills].map((pill) => pill.textContent?.trim());
        expect(new Set(labels).size, 'distinct labels').to.eq(7);
        expect(labels).to.deep.equal(ALL_DIETS.map((diet) => t('en', `diets.${diet}.title`)));
      });
  });

  it('the order follows the API, not the alphabet', () => {
    mountRecipe('en', recipeWith(['pescatarian', 'vegetarian']));

    dc('recipe-diets')
      .find('li')
      .then(($pills) => {
        expect([...$pills].map((pill) => pill.getAttribute('data-cy'))).to.deep.equal(['recipe-diet-pescatarian', 'recipe-diet-vegetarian']);
      });
  });

  it('a recipe that fits no diet shows no list and no empty box', () => {
    mountRecipe('en', recipeWith([]));

    dc('recipe-diets').should('not.exist');
    cy.get('[data-cy^="recipe-diet-"]').should('not.exist');
    dc('recipe-save').should('be.visible');
  });

  it('the pills are plain text: no button, link, input or tab stop inside, and the pills are not focusable', () => {
    mountRecipe('en', recipeWith(['vegetarian', 'vegan', 'glutenFree']));

    dc('recipe-diets').find('button, a, input, select, textarea, [tabindex], [role="button"], [role="link"]').should('not.exist');
    dc('recipe-diets').find('li').each(($pill) => {
      cy.wrap($pill).should('not.have.attr', 'tabindex');
      cy.wrap($pill).should('not.have.css', 'cursor', 'pointer');
    });
  });

  it('a user recipe shows no source link, even with a source URL', () => {
    mountRecipe('en', recipeWith(['vegetarian'], { sourceUrl: 'https://example.com/tomato-soup', contentSource: 'user' }));

    dc('recipe-source').should('not.exist');
    cy.get('a[href="https://example.com/tomato-soup"]').should('not.exist');
    dc('recipe-diet-vegetarian').should('be.visible');
  });
});
