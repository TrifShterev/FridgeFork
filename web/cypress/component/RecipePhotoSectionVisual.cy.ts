/// <reference types="cypress" />
// Visual baselines of the admin photo section (visual-regression-cypress skill): no photo, a stock photo with its credit, an
// uploaded photo with the file chosen and a credit error, in English on a desktop, and Finnish (the longest labels) on a
// 360 px phone. Baselines live in __image_snapshots__. Create or refresh them only on purpose:
//   npm --prefix web exec cypress -- run --component --spec cypress/component/RecipePhotoSectionVisual.cy.ts --expose "pluginVisualRegressionUpdateImages=true"
import { createElement, type ReactElement } from 'react';
import type { AdminRecipeResponse } from '../../src/api/generated/model/adminRecipeResponse';
import { RecipePhotoSection } from '../../src/features/admin/RecipePhotoSection';
import { chosenPng, photoRecipe, stockPhotoRecipe, uploadedPhotoRecipe } from '../support/adminRecipePhoto';
import { dc } from '../support/dc';
import { freezeAnimations } from '../support/freezeAnimations';
import type { Lang } from '../support/i18n';
import { mountApp } from '../support/mountApp';
import { stubPhotoLoads } from '../support/recipePhotos';

const GROUP = 'recipe-photo-section-visual';

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  diffConfig: { includeAA: false },
} as const;

/** A fixed-width, page-coloured frame around the section, so the screenshot is the same on every machine. */
function frame(width: number, recipe: AdminRecipeResponse): ReactElement {
  return createElement(
    'div',
    {
      'data-cy': GROUP,
      style: { width, boxSizing: 'border-box', padding: 16, background: 'var(--ff-color-surface-page)' },
    },
    createElement(RecipePhotoSection, { recipe }),
  );
}

function mountSection(width: number, recipe: AdminRecipeResponse, lang: Lang = 'en') {
  stubPhotoLoads('photo');
  mountApp(lang, frame(width, recipe));
  dc('admin-photo').should('be.visible');
  cy.get(`[data-cy="${GROUP}"] img`).each(($img) => {
    cy.wrap($img).should(($el) => {
      expect((($el[0] ?? {}) as HTMLImageElement).naturalWidth, 'decoded picture').to.be.greaterThan(0);
    });
  });
  freezeAnimations();
}

describe('RecipePhotoSection visual baselines', () => {
  it('a recipe without a photo on a desktop: the placeholder and a disabled Upload', () => {
    cy.viewport(760, 760);
    mountSection(720, photoRecipe());

    cy.get(`[data-cy="${GROUP}"]`).matchImage(MATCH);
  });

  it('a stock photo on a desktop: the picture, the tag, the credit link, Replace and Remove', () => {
    cy.viewport(760, 760);
    mountSection(720, stockPhotoRecipe());

    cy.get(`[data-cy="${GROUP}"]`).matchImage(MATCH);
  });

  it('an uploaded photo with a new file chosen and a too long credit name, after a failed attempt', () => {
    cy.viewport(760, 860);
    mountSection(720, uploadedPhotoRecipe());
    dc('admin-photo-picker').selectFile(chosenPng(), { force: true });
    dc('admin-photo-credit').clear();
    dc('admin-photo-credit').type('a'.repeat(51), { delay: 0 });
    dc('admin-photo-upload').click();
    dc('admin-photo-credit-error').should('be.visible');
    freezeAnimations();

    cy.get(`[data-cy="${GROUP}"]`).matchImage(MATCH);
  });

  it('Finnish labels on a 360 px phone (the longest strings)', () => {
    cy.viewport(380, 900);
    mountSection(360, stockPhotoRecipe(), 'fi');

    cy.get(`[data-cy="${GROUP}"]`).matchImage(MATCH);
  });
});
