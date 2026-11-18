/// <reference types="cypress" />
// SnapLoadBoundary: a failed lazy chunk of the SnapMyFridge photo flow shows the reload card instead of taking the
// route down. The boundary is tested alone with a child that throws (what a rejected dynamic import looks like to
// React). The wiring (SnapFridgeCard -> lazy SnapFlow -> boundary) is not covered here: cy.intercept does not answer
// the Vite dev server's module requests in component testing, so the lazy import never fails. The E2E spec
// (cypress/e2e/snap-fridge.cy.ts) covers the wiring against the built chunk. Owner: qa-test.
import { createElement } from 'react';
import { SnapLoadBoundary } from '../../src/features/snapFridge/SnapLoadBoundary';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountApp } from '../support/mountApp';

/** A child that fails the way a missing lazy chunk does: it throws while rendering, after its import rejected. */
function FailingChunk(): never {
  throw new TypeError('Failed to fetch dynamically imported module');
}

function Healthy() {
  return createElement('p', { 'data-cy': 'boundary-child' }, 'loaded');
}

describe('SnapLoadBoundary: a child that throws', () => {
  it('renders the load-error card with a retry button, and not the child', () => {
    mountApp('en', createElement(SnapLoadBoundary, null, createElement(FailingChunk)));

    cy.get('[data-cy="snap-fridge-load-error"]').should('be.visible').and('have.attr', 'role', 'alert');
    cy.get('[data-cy="snap-fridge-load-error"]').should('contain.text', t('en', 'snap.loadError.title'));
    cy.get('[data-cy="snap-fridge-load-error"]').should('contain.text', t('en', 'snap.loadError.body'));
    cy.get('[data-cy="snap-fridge-load-retry"]').should('be.visible').and('have.text', t('en', 'snap.loadError.retry'));
    cy.get('[data-cy="boundary-child"]').should('not.exist');
  });

  it('a healthy child renders as it is and no error card appears', () => {
    mountApp('en', createElement(SnapLoadBoundary, null, createElement(Healthy)));

    cy.get('[data-cy="boundary-child"]').should('have.text', 'loaded');
    cy.get('[data-cy="snap-fridge-load-error"]').should('not.exist');
  });

  LANGS.forEach((lang: Lang) => {
    it(`/${lang}: the error card copy comes from the language bundle`, () => {
      mountApp(lang, createElement(SnapLoadBoundary, null, createElement(FailingChunk)));

      cy.get('[data-cy="snap-fridge-load-error"]').should('contain.text', t(lang, 'snap.loadError.title'));
      cy.get('[data-cy="snap-fridge-load-retry"]').should('have.text', t(lang, 'snap.loadError.retry'));
    });
  });
});
