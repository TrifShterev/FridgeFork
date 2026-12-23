/// <reference types="cypress" />
// Visual baselines of the nutrition panel and badge (visual-regression-cypress skill): the panel for High, Medium and
// Low on a desktop (all three scopes' captions open on the default), the Low panel on a 390 px phone with the breakdown
// collapsed and opened, Finnish labels, and the badge in High, Medium and the card meta line. Baselines live in
// __image_snapshots__; the canonical ones are made in the Linux Cypress container:
//   powershell -File tests/env/run.ps1 -Suite component -Spec 'NutritionPanelVisual*' -UpdateImages
import { createElement, type ReactElement } from 'react';
import type { RecipeNutritionDto } from '../../src/api/generated/model/recipeNutritionDto';
import { NutritionBadge } from '../../src/ui/NutritionBadge/NutritionBadge';
import { NutritionPanel } from '../../src/ui/NutritionPanel/NutritionPanel';
import { RecipeCard } from '../../src/ui/RecipeCard/RecipeCard';
import { dc } from '../support/dc';
import { freezeAnimations } from '../support/freezeAnimations';
import type { Lang } from '../support/i18n';
import { mountApp } from '../support/mountApp';
import { ESTIMATED, HIGH, LOW, MEDIUM } from '../support/nutritionFixtures';

const GROUP = 'nutrition-visual';

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  diffConfig: { includeAA: false },
} as const;

/** A fixed-width, page-coloured frame, so the screenshot is the same on every machine. */
function frame(width: number, child: ReactElement): ReactElement {
  return createElement('div', { 'data-cy': GROUP, style: { width, boxSizing: 'border-box', padding: 16, background: 'var(--ff-color-surface-page)' } }, child);
}

function snapshotPanel(lang: Lang, nutrition: RecipeNutritionDto, width: number, viewport = 1000) {
  cy.viewport(viewport, 1000);
  mountApp(lang, frame(width, createElement(NutritionPanel, { nutrition, lang, shownServings: nutrition.wholeRecipeServings })));
  dc('nutrition-panel').should('be.visible');
  freezeAnimations();
}

describe('NutritionPanel visual baselines', () => {
  it('High on a desktop: no approximation, breakdown open', () => {
    snapshotPanel('en', HIGH, 520);
    dc('nutrition-breakdown').should('be.visible');
    dc(GROUP).matchImage(MATCH);
  });

  it('Medium on a desktop: approximation, Estimated line, credits open', () => {
    snapshotPanel('en', MEDIUM, 520);
    dc('nutrition-method-toggle').click();
    dc('nutrition-method').should('be.visible');
    dc('nutrition-method-toggle').blur();
    dc(GROUP).matchImage(MATCH);
  });

  it('Low on a desktop: partial line, excluded note, per 100 g disabled with its hint', () => {
    snapshotPanel('en', LOW, 520);
    dc(GROUP).matchImage(MATCH);
  });

  it('Low on a 390 px phone: breakdown collapsed', () => {
    snapshotPanel('en', LOW, 358, 390);
    dc('nutrition-breakdown').should('not.be.visible');
    dc(GROUP).matchImage(MATCH);
  });

  it('Low on a 390 px phone: breakdown opened', () => {
    snapshotPanel('en', LOW, 358, 390);
    dc('nutrition-toggle').click();
    dc('nutrition-breakdown').should('be.visible');
    dc('nutrition-toggle').blur();
    dc(GROUP).matchImage(MATCH);
  });

  it('Per 100 g from an estimated weight: approximation marks, tag and hint', () => {
    snapshotPanel('en', ESTIMATED, 520);
    dc('nutrition-scope-per-100g').check({ force: true });
    dc('nutrition-per100g-estimated').should('be.visible');
    dc('nutrition-scope-per-100g').blur();
    dc(GROUP).matchImage(MATCH);
  });

  it('Finnish labels on a desktop', () => {
    snapshotPanel('fi', MEDIUM, 520);
    dc(GROUP).matchImage(MATCH);
  });

  it('Bulgarian labels with the whole-recipe scope', () => {
    snapshotPanel('bg', HIGH, 520);
    dc('nutrition-scope-whole-recipe').check({ force: true });
    dc(GROUP).matchImage(MATCH);
  });
});

describe('NutritionBadge visual baselines', () => {
  it('the High and Medium badges side by side', () => {
    cy.viewport(400, 200);
    mountApp(
      'en',
      frame(
        360,
        createElement(
          'div',
          { style: { display: 'flex', gap: 16, alignItems: 'center' } },
          createElement(NutritionBadge, { nutrition: { kcal: 420, status: 'high' }, 'data-cy': 'badge-high' }),
          createElement(NutritionBadge, { nutrition: { kcal: 310, status: 'medium' }, 'data-cy': 'badge-medium' }),
        ),
      ),
    );
    dc('badge-high').should('be.visible');
    freezeAnimations();
    dc(GROUP).matchImage(MATCH);
  });

  it('the badge in a recipe card meta line, in Finnish', () => {
    cy.viewport(420, 640);
    mountApp(
      'fi',
      frame(
        360,
        createElement(RecipeCard, { title: 'Tomaattikeitto', href: '/fi/recipes/soup', course: 'starter', totalMinutes: 30, nutrition: { kcal: 310, status: 'medium' } }),
      ),
    );
    dc('recipe-card-nutrition').should('be.visible');
    // The card photo is lazy and decodes asynchronously: without this the screenshot can catch the empty tint.
    dc(GROUP).find('img').scrollIntoView();
    dc(GROUP).find('img').should(($img) => {
      expect(($img[0] as HTMLImageElement).naturalWidth).to.be.greaterThan(0);
    });
    dc(GROUP).find('img').then(
      ($img) =>
        new Cypress.Promise<void>((resolve) => {
          const img = $img[0] as HTMLImageElement;
          void img.decode().then(() => {
            // Two frames: the decoded picture has been painted.
            requestAnimationFrame(() => requestAnimationFrame(() => resolve()));
          });
        }),
    );
    freezeAnimations();
    dc(GROUP).matchImage(MATCH);
  });
});
