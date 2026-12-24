/// <reference types="cypress" />
// Visual baselines of the "Cooking time" filter (visual-regression-cypress skill): chips with the default and a chosen
// bucket, the hero placement, the admin select, and the narrow phone layout. Baselines live in __image_snapshots__.
// Create or refresh them only on purpose:
//   powershell -File tests/env/run.ps1 -Suite component -Spec CookingTimeFilterVisual.cy.ts -UpdateImages
import { createElement, useState } from 'react';
import type { CookingTime } from '../../src/lib/cookingTime';
import { CookingTimeFilter } from '../../src/ui/CookingTimeFilter/CookingTimeFilter';
import { mountApp } from '../support/mountApp';

const GROUP = 'cooking-time-visual';

function Frame(props: { initial: CookingTime; variant?: 'chips' | 'select'; onSurface?: boolean }) {
  const [value, setValue] = useState<CookingTime>(props.initial);
  return createElement(
    'div',
    { 'data-cy': `${GROUP}-frame`, style: { padding: 16, width: 'min(560px, 100%)', boxSizing: 'border-box', background: props.onSurface ? 'var(--ff-color-surface-hero)' : 'var(--ff-color-surface-page)' } },
    createElement(CookingTimeFilter, {
      value,
      onChange: setValue,
      variant: props.variant ?? 'chips',
      onSurface: props.onSurface ?? false,
      'data-cy': GROUP,
    }),
  );
}

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  diffConfig: { includeAA: false },
} as const;

describe('CookingTimeFilter visual baselines', () => {
  it('chips: "Any time" selected', () => {
    mountApp('en', createElement(Frame, { initial: 'any' }));
    cy.get(`[data-cy="${GROUP}"] input:checked`).should('have.length', 1);

    cy.get(`[data-cy="${GROUP}-frame"]`).matchImage(MATCH);
  });

  it('chips: "Up to 30 min" selected', () => {
    mountApp('en', createElement(Frame, { initial: '30' }));
    cy.get('[data-cy="cooking-time-option-30"]').should('be.checked');

    cy.get(`[data-cy="${GROUP}-frame"]`).matchImage(MATCH);
  });

  it('chips on the hero surface: "Up to 1 hour" selected', () => {
    mountApp('en', createElement(Frame, { initial: '60', onSurface: true }));
    cy.get('[data-cy="cooking-time-option-60"]').should('be.checked');

    cy.get(`[data-cy="${GROUP}-frame"]`).matchImage(MATCH);
  });

  it('chips in Finnish (the longest labels)', () => {
    mountApp('fi', createElement(Frame, { initial: 'over120' }));
    cy.get('[data-cy="cooking-time-option-over120"]').should('be.checked');

    cy.get(`[data-cy="${GROUP}-frame"]`).matchImage(MATCH);
  });

  it('select variant (admin filter bars)', () => {
    mountApp('en', createElement(Frame, { initial: '15', variant: 'select' }));
    cy.get(`[data-cy="${GROUP}"]`).should('have.value', '15');

    cy.get(`[data-cy="${GROUP}-frame"]`).matchImage(MATCH);
  });

  it('chips wrap on a 360 px phone', () => {
    cy.viewport(360, 640);
    mountApp('en', createElement(Frame, { initial: '120' }));
    cy.get('[data-cy="cooking-time-option-120"]').should('be.checked');

    cy.get(`[data-cy="${GROUP}-frame"]`).matchImage(MATCH);
  });
});
