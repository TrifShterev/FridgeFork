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

  it('a user recipe in another language shows the "Automatically translated" tag, and a card without the flag does not', () => {
    mountApp('en', <RecipeCard title="Soup" href="/en/recipes/soup" course="main" isMachineTranslated />);

    cy.get('[data-cy="recipe-card-tag-translated"]').should('contain.text', t('en', 'tags.autoTranslated'));
  });

  it('a card without the machine-translation flag shows no translated tag', () => {
    mountApp('en', <RecipeCard title="Soup" href="/en/recipes/soup" course="main" />);

    cy.get('[data-cy="recipe-card"]').should('be.visible');
    cy.get('[data-cy="recipe-card-tag-translated"]').should('not.exist');
  });

  it('only a catalogue card shows a source link (a web-kind or default card shows none)', () => {
    mountApp('en', <RecipeCard title="Soup" href="/en/recipes/soup" course="main" sourceUrl={SOURCE} />);

    cy.get('[data-cy="recipe-card"]').should('be.visible');
    cy.get('[data-cy="recipe-card-source"]').should('not.exist');
  });

  for (const lang of LANGS) {
    it(`${lang}: the rating badge shows the average and the count, with an accessible label`, () => {
      mountApp(lang, <RecipeCard title="Soup" href={`/${lang}/recipes/soup`} course="main" rating={{ average: 4.25, count: 12 }} />);

      cy.get('[data-cy="recipe-card-rating"]')
        .should('be.visible')
        .and('contain.text', '4.3 (12)')
        .and('have.attr', 'aria-label', t(lang, 'recipeCard.rating', { average: '4.3', count: 12 }));
    });
  }

  it('a card without a rating has no badge', () => {
    mountApp('en', <RecipeCard title="Soup" href="/en/recipes/soup" course="main" />);

    cy.get('[data-cy="recipe-card"]').should('be.visible');
    cy.get('[data-cy="recipe-card-rating"]').should('not.exist');
  });

  it('the badge follows a custom root selector', () => {
    mountApp('en', <RecipeCard title="Soup" href="/en/recipes/soup" course="main" rating={{ average: 5, count: 1 }} data-cy="result-card" />);

    cy.get('[data-cy="result-card-rating"]').should('contain.text', '5.0 (1)');
    cy.get('[data-cy="recipe-card-rating"]').should('not.exist');
  });

  it('a catalogue card with an http source renders no link', () => {
    mountApp('en', <RecipeCard title="Soup" href="/en/recipes/soup" course="main" sourceUrl="http://gotvach.bg/x" sourceKind="catalogue" />);

    cy.get('[data-cy="recipe-card"]').should('be.visible');
    cy.get('[data-cy="recipe-card-source"]').should('not.exist');
  });
});
