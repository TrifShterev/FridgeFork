/// <reference types="cypress" />
// "Spin the Fork!" for one results section: the label is per section (recipes / menus) in bg, en and fi; Rewind shows from
// round 1; the button is disabled when the server has no more dishes or the next round is loading, but stays enabled for a
// role that may not spin (the click leads to the login gate or the Pro upsell, decided by the page). No network.
import { createElement } from 'react';
import { SpinControls, type SpinControlsProps, type SpinSection } from '../../src/features/results/SpinControls';
import { LANGS, t, type Lang } from '../support/i18n';
import { dc } from '../support/dc';
import { mountApp } from '../support/mountApp';

function mountControls(lang: Lang, section: SpinSection, props: Partial<SpinControlsProps> = {}) {
  const onSpin = cy.stub().as('onSpin');
  const onRewind = cy.stub().as('onRewind');
  return mountApp(
    lang,
    createElement(SpinControls, { section, round: 0, allowed: true, hasMore: true, busy: false, onSpin, onRewind, ...props }),
  );
}

describe('SpinControls', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: each section has its own label`, () => {
      mountControls(lang, 'recipes');
      dc('results-spin-recipes').should('have.text', t(lang, 'results.spinRecipes'));

      mountControls(lang, 'menus');
      dc('results-spin-menus').should('have.text', t(lang, 'results.spinMenus'));
      expect(t(lang, 'results.spinRecipes')).not.to.eq(t(lang, 'results.spinMenus'));
    });
  });

  it('the controls wrapper is named after the section', () => {
    mountControls('en', 'menus');

    dc('results-spin-controls-menus').should('exist').find('[data-cy="results-spin-menus"]').should('be.visible');
    dc('results-spin-controls-recipes').should('not.exist');
  });

  it('round 0: no Rewind; a click on the spin button spins once', () => {
    mountControls('en', 'recipes');

    dc('results-rewind-recipes').should('not.exist');
    dc('results-spin-recipes').should('be.enabled').click();
    cy.get('@onSpin').should('have.been.calledOnce');
  });

  it('round 1 and up: Rewind appears and rewinds once', () => {
    mountControls('en', 'recipes', { round: 2 });

    dc('results-rewind-recipes').should('be.visible').and('have.text', t('en', 'results.rewind')).click();
    cy.get('@onRewind').should('have.been.calledOnce');
    cy.get('@onSpin').should('not.have.been.called');
  });

  it('no more results: the spin button is disabled and its hint says why', () => {
    mountControls('en', 'recipes', { hasMore: false, round: 1 });

    dc('results-spin-recipes').should('be.disabled');
    dc('results-spin-hint').should('contain.text', t('en', 'results.spinExhausted'));
    dc('results-rewind-recipes').should('be.enabled');
  });

  it('busy: spin and Rewind are disabled, and the button is marked busy', () => {
    mountControls('en', 'menus', { busy: true, round: 1 });

    dc('results-spin-menus').should('be.disabled').and('have.attr', 'data-busy', 'true');
    dc('results-rewind-menus').should('be.disabled');
  });

  it('idle: the button is not marked busy', () => {
    mountControls('en', 'menus');

    dc('results-spin-menus').should('not.have.attr', 'data-busy');
  });

  it('a role that may not spin still gets a live button (the click opens the gate or the upsell), even with no more results', () => {
    mountControls('en', 'recipes', { allowed: false, hasMore: false });

    dc('results-spin-recipes').should('be.enabled').click();
    cy.get('@onSpin').should('have.been.calledOnce');
    dc('results-spin-hint').should('contain.text', t('en', 'results.spinHint'));
  });

  it('the spin button is the primary call to action, larger than Rewind', () => {
    mountControls('en', 'recipes', { round: 1 });

    dc('results-spin-recipes').then(($spin) => {
      dc('results-rewind-recipes').then(($rewind) => {
        expect($spin.outerHeight(), 'spin height').to.be.greaterThan($rewind.outerHeight() ?? 0);
        expect($spin.outerWidth(), 'spin width').to.be.greaterThan($rewind.outerWidth() ?? 0);
      });
    });
  });
});
