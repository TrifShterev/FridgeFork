/// <reference types="cypress" />
// Visual baseline of the SnapMyFridge closed-beta note on the fridge card (English, desktop). Its own spec file so that
// refreshing this one baseline never rewrites the baselines of SnapVisual.cy.ts. Create or refresh it only on purpose:
//   npm --prefix web exec cypress -- run --component --spec cypress/component/SnapBetaVisual.cy.ts --expose "pluginVisualRegressionUpdateImages=true"
// Owner: qa-test.
import { createElement } from 'react';
import { SnapFridgeCard } from '../../src/features/snapFridge/SnapFridgeCard';
import { freezeAnimations } from '../support/freezeAnimations';
import { endSession, mountConnected } from '../support/mountConnected';
import { BETA_USER } from '../support/snapFixtures';

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  diffConfig: { includeAA: false },
} as const;

afterEach(() => {
  endSession();
});

describe('SnapMyFridge visual: the closed-beta note', () => {
  it('the beta note on the fridge card, desktop, en', () => {
    cy.viewport(960, 600);
    mountConnected('en', createElement(SnapFridgeCard), { user: BETA_USER });
    cy.get('[data-cy="snap-beta"]').should('be.visible');
    freezeAnimations();

    cy.get('[data-cy="snap-beta"]').matchImage(MATCH);
  });
});
