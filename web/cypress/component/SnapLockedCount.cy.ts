/// <reference types="cypress" />
// The locked SnapMyFridge copy names the Pro photo count only once GET /plans has answered. While it is pending, or when it
// fails, the count-less copy is shown: the card never prints a placeholder 0 as the plan's photo count. No static /plans stub
// here (a static stub would answer the held request first), so the pending state is real. Owner: qa-test.
import { createElement } from 'react';
import { SnapFridgeCard } from '../../src/features/snapFridge/SnapFridgeCard';
import { LANGS, t, type Lang } from '../support/i18n';
import { holdPlans, PLAN_LIMITS, stubPlans } from '../support/accountFixtures';
import { endSession, mountConnected } from '../support/mountConnected';

const PRO_VARS = { count: PLAN_LIMITS.pro.snapPhotos };

afterEach(() => {
  endSession();
});

describe('SnapFridgeCard: the locked copy and the Pro photo count', () => {
  it('while GET /plans is pending the copy has no count, and after it answers the real count', () => {
    holdPlans();
    mountConnected('en', createElement(SnapFridgeCard));

    cy.get('[data-cy="snap-locked"]').should('be.visible');
    cy.get('[data-cy="snap-locked"]').should('contain.text', t('en', 'snap.locked.bodyNoCount'));
    cy.get('[data-cy="snap-locked-pro"]').should('contain.text', t('en', 'snap.locked.getProNoCount'));
    cy.get('[data-cy="snap-locked"]').should('not.contain.text', t('en', 'snap.locked.body', { count: 0 }));
    cy.get('[data-cy="snap-locked-pro"]').should('not.contain.text', t('en', 'snap.locked.getPro', { count: 0 }));

    cy.wait('@getPlans');
    cy.get('[data-cy="snap-locked"]').should('contain.text', t('en', 'snap.locked.body', PRO_VARS));
    cy.get('[data-cy="snap-locked"]').should('not.contain.text', t('en', 'snap.locked.bodyNoCount'));
    cy.get('[data-cy="snap-locked-pro"]').should('contain.text', t('en', 'snap.locked.getPro', PRO_VARS));
  });

  LANGS.forEach((lang: Lang) => {
    it(`/${lang}: when GET /plans fails the copy has no count and never shows 0 photos`, () => {
      stubPlans(null);
      mountConnected(lang, createElement(SnapFridgeCard));

      cy.get('[data-cy="snap-locked"]').should('be.visible');
      cy.get('@getPlans.all').should('have.length.at.least', 1);
      cy.get('[data-cy="snap-locked"]').should('contain.text', t(lang, 'snap.locked.bodyNoCount'));
      cy.get('[data-cy="snap-locked-pro"]').should('contain.text', t(lang, 'snap.locked.getProNoCount'));
      cy.get('[data-cy="snap-locked"]').should('not.contain.text', t(lang, 'snap.locked.body', { count: 0 }));
      cy.get('[data-cy="snap-locked-pro"]').should('not.contain.text', t(lang, 'snap.locked.getPro', { count: 0 }));
    });
  });
});
