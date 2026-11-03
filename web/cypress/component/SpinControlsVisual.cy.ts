/// <reference types="cypress" />
// Visual baselines of the "Spin the Fork!" call to action (visual-regression-cypress skill): the enabled button in a
// section row, the Rewind button beside it, the disabled "no more dishes" state, and a 360 px phone in Finnish (the
// longest label). Create or refresh them only on purpose:
//   npm --prefix web exec cypress -- run --component --spec cypress/component/SpinControlsVisual.cy.ts --expose "pluginVisualRegressionUpdateImages=true"
import { createElement } from 'react';
import { SpinControls, type SpinControlsProps, type SpinSection } from '../../src/features/results/SpinControls';
import { type Lang } from '../support/i18n';
import { freezeAnimations } from '../support/freezeAnimations';
import { dc } from '../support/dc';
import { mountApp } from '../support/mountApp';

const GROUP = 'spin-visual';

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  diffConfig: { includeAA: false },
} as const;

function mountRow(lang: Lang, section: SpinSection, width: number, props: Partial<SpinControlsProps> = {}) {
  mountApp(
    lang,
    createElement(
      'div',
      { 'data-cy': GROUP, style: { padding: 24, width, boxSizing: 'border-box', background: 'var(--ff-color-surface-page)' } },
      createElement(SpinControls, { section, round: 0, allowed: true, hasMore: true, busy: false, onSpin: () => undefined, onRewind: () => undefined, ...props }),
    ),
  );
  dc(`results-spin-${section}`).should('be.visible');
  freezeAnimations();
}

describe('SpinControls visual baselines', () => {
  it('the recipes button, enabled', () => {
    cy.viewport(1000, 240);
    mountRow('en', 'recipes', 960);

    cy.get(`[data-cy="${GROUP}"]`).matchImage(MATCH);
  });

  it('the menus button with Rewind beside it', () => {
    cy.viewport(1000, 240);
    mountRow('en', 'menus', 960, { round: 2 });
    dc('results-rewind-menus').should('be.visible');

    cy.get(`[data-cy="${GROUP}"]`).matchImage(MATCH);
  });

  it('disabled: no more dishes to spin to', () => {
    cy.viewport(1000, 240);
    mountRow('en', 'recipes', 960, { hasMore: false, round: 1 });
    dc('results-spin-recipes').should('be.disabled');

    cy.get(`[data-cy="${GROUP}"]`).matchImage(MATCH);
  });

  it('Finnish labels on a 360 px phone', () => {
    cy.viewport(360, 240);
    mountRow('fi', 'menus', 360, { round: 1 });

    cy.get(`[data-cy="${GROUP}"]`).matchImage(MATCH);
  });
});
