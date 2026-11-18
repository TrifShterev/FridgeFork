/// <reference types="cypress" />
// Visual baselines of the "My recipes" card (visual-regression-cypress skill): every status on a desktop, a rejected
// recipe with its reviewer's note, the "Translation missing" notice, a phone, and the Bulgarian and Finnish labels (the
// longest). Baselines live in __image_snapshots__. Create or refresh them only on purpose:
//   npm --prefix web exec cypress -- run --component --spec cypress/component/MyRecipeCardVisual.cy.ts --expose "pluginVisualRegressionUpdateImages=true"
import { createElement, type ReactElement } from 'react';
import { MyRecipeCard } from '../../src/features/userRecipes/MyRecipeCard';
import type { Lang } from '../support/i18n';
import { freezeAnimations } from '../support/freezeAnimations';
import { mountApp } from '../support/mountApp';
import { ALL_STATUSES, PENDING, PUBLIC, REJECTED, TRANSLATION_MISSING, myRecipe } from '../support/userRecipeFixtures';

const GROUP = 'my-recipe-card-visual';

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  diffConfig: { includeAA: false },
} as const;

const noop = () => undefined;

function card(recipe: Parameters<typeof MyRecipeCard>[0]['recipe'], key: string): ReactElement {
  return createElement('li', { key }, createElement(MyRecipeCard, { recipe, onRetry: noop, onDelete: noop, onRequestVisibility: noop, onAddToKitchen: noop }));
}

/** A fixed-width, page-coloured frame around the cards, so the screenshot is the same on every machine. */
function mountCards(width: number, recipes: readonly Parameters<typeof MyRecipeCard>[0]['recipe'][], lang: Lang = 'en') {
  mountApp(
    lang,
    createElement(
      'ul',
      {
        'data-cy': GROUP,
        style: {
          listStyle: 'none',
          margin: 0,
          padding: 16,
          width,
          boxSizing: 'border-box',
          display: 'grid',
          gap: 12,
          background: 'var(--ff-color-surface-page)',
        },
      },
      ...recipes.map((recipe) => card(recipe, recipe.id)),
    ),
  );
  cy.get('[data-cy="my-recipes-card"]').should('have.length', recipes.length);
  picturesDecoded();
  freezeAnimations();
}

/**
 * Scrolls each placeholder picture into view and waits until it is decoded: the picture is lazy and async, so a snapshot
 * taken earlier catches a box that is still loading.
 */
function picturesDecoded() {
  cy.get(`[data-cy="${GROUP}"] img`).each(($img) => {
    cy.wrap($img).scrollIntoView();
    cy.wrap($img).should(($el) => {
      expect(($el[0] as HTMLImageElement).naturalWidth, 'decoded placeholder picture').to.be.greaterThan(0);
    });
  });
}

describe('MyRecipeCard visual baselines', () => {
  it('all five statuses on a desktop: pending, rejected with a note, public, translation missing and private', () => {
    cy.viewport(720, 1100);
    mountCards(680, ALL_STATUSES);

    cy.get(`[data-cy="${GROUP}"]`).matchImage(MATCH);
  });

  it('a rejected recipe: the reviewer\'s note box with Edit and Delete', () => {
    cy.viewport(640, 360);
    mountCards(600, [REJECTED]);

    cy.get(`[data-cy="${GROUP}"]`).matchImage(MATCH);
  });

  it('translation missing: the notice with the Retry button', () => {
    cy.viewport(640, 360);
    mountCards(600, [TRANSLATION_MISSING]);

    cy.get(`[data-cy="${GROUP}"]`).matchImage(MATCH);
  });

  it('a 360 px phone: pending, rejected and public stacked', () => {
    cy.viewport(380, 900);
    mountCards(360, [PENDING, REJECTED, PUBLIC]);

    cy.get(`[data-cy="${GROUP}"]`).matchImage(MATCH);
  });

  it('Bulgarian labels on a desktop', () => {
    cy.viewport(720, 760);
    mountCards(680, [myRecipe({ ...REJECTED, title: 'Агнешко с картофи на фурна' }), TRANSLATION_MISSING], 'bg');

    cy.get(`[data-cy="${GROUP}"]`).matchImage(MATCH);
  });

  it('Finnish labels on a 360 px phone (the longest strings)', () => {
    cy.viewport(380, 900);
    mountCards(360, [REJECTED, TRANSLATION_MISSING], 'fi');

    cy.get(`[data-cy="${GROUP}"]`).matchImage(MATCH);
  });
});
