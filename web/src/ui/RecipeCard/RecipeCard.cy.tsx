/// <reference types="cypress" />
import { LANGS, t } from '../../../cypress/support/i18n';
import { mountApp } from '../../../cypress/support/mountApp';
import { RecipeCard } from './RecipeCard';

const SOURCE = 'https://gotvach.bg/r-123-supa';

describe('RecipeCard source link', () => {
  for (const lang of LANGS) {
    it(`${lang}: a catalogue card links to its named source without nofollow`, () => {
      mountApp(lang, <RecipeCard title="Soup" href={`/${lang}/recipes/soup`} course="main" sourceUrl={SOURCE} sourceKind="catalogue" />);

      cy.get('[data-cy="recipe-card-source"]')
        .should('have.attr', 'rel', 'noopener noreferrer')
        .and('have.attr', 'href', SOURCE)
        .and('contain.text', t(lang, 'tags.sourceSite', { site: 'gotvach.bg' }));
    });
  }

  it('a web card uses the nofollow ugc link', () => {
    mountApp('en', <RecipeCard title="Soup" href="/en/recipes/soup" course="main" isWebRecipe sourceUrl="https://example.com/soup" />);

    cy.get('[data-cy="recipe-card-source"]')
      .should('have.attr', 'rel', 'noopener noreferrer nofollow ugc')
      .and('contain.text', t('en', 'tags.source'));
  });

  it('a card that is neither a web recipe nor a catalogue source shows no source link', () => {
    mountApp('en', <RecipeCard title="Soup" href="/en/recipes/soup" course="main" sourceUrl={SOURCE} />);

    cy.get('[data-cy="recipe-card"]').should('be.visible');
    cy.get('[data-cy="recipe-card-source"]').should('not.exist');
  });

  it('a catalogue card with an http source renders no link', () => {
    mountApp('en', <RecipeCard title="Soup" href="/en/recipes/soup" course="main" sourceUrl="http://gotvach.bg/x" sourceKind="catalogue" />);

    cy.get('[data-cy="recipe-card"]').should('be.visible');
    cy.get('[data-cy="recipe-card-source"]').should('not.exist');
  });
});
