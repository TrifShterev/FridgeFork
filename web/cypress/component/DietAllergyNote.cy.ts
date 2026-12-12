/// <reference types="cypress" />
// The calm "diet filters are not for allergies" note (ui/DietAllergyNote): its text in bg, en and fi, the compact variant,
// and where it appears: inside the DietFilter, and on the recipe page right after the diet pills (only when the recipe has
// diets). Plain text only. Owner: qa-test.
import { createElement } from 'react';
import { RecipePage } from '../../src/features/recipe/RecipePage';
import { DietAllergyNote } from '../../src/ui/DietAllergyNote/DietAllergyNote';
import { DietFilter } from '../../src/ui/DietFilter/DietFilter';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountApp } from '../support/mountApp';
import { mountConnected } from '../support/mountConnected';
import { recipeWith } from '../support/recipeFixtures';
import type { RecipeDetailDto } from '../../src/api/generated/model/recipeDetailDto';

function mountRecipe(lang: Lang, recipe: RecipeDetailDto) {
  cy.intercept({ method: 'GET', pathname: `/api/v1/recipes/${recipe.slug}` }, { body: recipe }).as('getRecipe');
  mountConnected(lang, createElement(RecipePage), {
    route: { path: '/:lang/recipes/:slug', entry: `/${lang}/recipes/${recipe.slug}` },
  });
  dc('recipe-title').should('have.text', recipe.title);
}

describe('DietAllergyNote', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: shows the localized text as plain paragraph text`, () => {
      mountApp(lang, createElement(DietAllergyNote));

      dc('diet-allergy-note')
        .should('be.visible')
        .and('have.prop', 'tagName', 'P')
        .and('have.text', t(lang, 'diets.allergyNote'));
      dc('diet-allergy-note').find('*').should('not.exist');
    });
  });

  it('the three languages have three different texts', () => {
    const texts = LANGS.map((lang) => t(lang, 'diets.allergyNote'));
    expect(new Set(texts).size).to.eq(3);
    texts.forEach((text) => expect(text.length).to.be.greaterThan(40));
  });

  it('the compact variant renders the same text with a different style class', () => {
    mountApp('en', createElement('div', null, createElement(DietAllergyNote), createElement(DietAllergyNote, { compact: true })));

    cy.get('[data-cy="diet-allergy-note"]').should('have.length', 2);
    cy.get('[data-cy="diet-allergy-note"]').then(($notes) => {
      expect($notes.eq(0).text()).to.eq($notes.eq(1).text());
      expect($notes.eq(0).attr('class')).to.not.eq($notes.eq(1).attr('class'));
    });
  });

  it('the diet filter carries the note', () => {
    mountApp('fi', createElement(DietFilter, { value: [], onChange: () => undefined, 'data-cy': 'diet-filter' }));

    cy.get('[data-cy="diet-filter"]').find('[data-cy="diet-allergy-note"]').should('have.text', t('fi', 'diets.allergyNote'));
  });
});

describe('DietAllergyNote on the recipe page', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: the note follows the diet pills when the recipe has diets`, () => {
      mountRecipe(lang, recipeWith(['vegetarian', 'keto']));

      dc('recipe-diets').should('be.visible');
      dc('diet-allergy-note').should('be.visible').and('have.text', t(lang, 'diets.allergyNote'));
      dc('recipe-diets').nextAll('[data-cy="diet-allergy-note"]').should('have.length', 1);
      dc('recipe-diets').next().should('have.attr', 'data-cy', 'diet-allergy-note');
    });
  });

  it('no diets: neither the pills nor the note', () => {
    mountRecipe('en', recipeWith([]));

    dc('recipe-diets').should('not.exist');
    dc('diet-allergy-note').should('not.exist');
  });
});
