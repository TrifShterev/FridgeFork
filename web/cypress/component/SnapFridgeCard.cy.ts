/// <reference types="cypress" />
// SnapFridgeCard on the fridge page: the locked placeholder for a guest and for a signed-in user without the capability,
// the photo flow for a user who has it. Gating reads the capability only. Network stubbed; axe on the locked card.
// Owner: qa-test.
import { createElement } from 'react';
import { SnapFridgeCard } from '../../src/features/snapFridge/SnapFridgeCard';
import { acceptSnapPrivacy } from '../../src/features/snapFridge/privacyConsent';
import { LANGS, t, type Lang } from '../support/i18n';
import { PLAN_LIMITS, stubPlans } from '../support/accountFixtures';
import { endSession, mountConnected, USER } from '../support/mountConnected';
import { QUOTA_LEFT, SNAP_USER, stubQuota } from '../support/snapFixtures';

// The locked copy names the Pro photo count from GET /plans: answer it, so the count is the plan's number.
const PRO_VARS = { count: PLAN_LIMITS.pro.snapPhotos };

beforeEach(() => {
  stubPlans();
});

afterEach(() => {
  endSession();
});

const NO_SNAP_USER = { ...USER, capabilities: { ...USER.capabilities, canSnapFridge: false, snapFridgeDailyLimit: 0 } };

describe('SnapFridgeCard: locked for a guest', () => {
  it('shows the locked placeholder with both invitations and Log in, and no photo flow', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/me/fridge/scans/quota' }, { body: QUOTA_LEFT }).as('quota');
    mountConnected('en', createElement(SnapFridgeCard));

    cy.get('[data-cy="snap-locked"]').should('be.visible');
    cy.get('[data-cy="snap-locked-title"]').should('have.text', t('en', 'snap.locked.title'));
    cy.get('[data-cy="snap-locked"]').should('contain.text', t('en', 'snap.locked.body', PRO_VARS));
    cy.get('[data-cy="snap-locked-pro"]').should('have.attr', 'href', '/en/pro').and('contain.text', t('en', 'snap.locked.getPro', PRO_VARS));
    cy.get('[data-cy="snap-locked-premium"]').should('have.attr', 'href', '/en/pro').and('contain.text', t('en', 'snap.locked.goPremium'));
    cy.get('[data-cy="snap-locked-login"]').should('have.attr', 'href', '/en/login');
    cy.get('[data-cy="snap-card"]').should('not.exist');
    cy.get('@quota.all').should('have.length', 0);
  });

  it('the locked card passes axe (serious and critical)', () => {
    mountConnected('en', createElement(SnapFridgeCard));
    cy.get('[data-cy="snap-locked"]').should('be.visible');

    cy.injectAxe();
    cy.checkA11y('[data-cy="snap-locked"]', { includedImpacts: ['serious', 'critical'] });
  });

  LANGS.forEach((lang: Lang) => {
    it(`/${lang}: the placeholder copy comes from the language bundle`, () => {
      mountConnected(lang, createElement(SnapFridgeCard));

      cy.get('[data-cy="snap-locked-title"]').should('have.text', t(lang, 'snap.locked.title'));
      cy.get('[data-cy="snap-locked-pro"]').should('contain.text', t(lang, 'snap.locked.getPro', PRO_VARS));
      cy.get('[data-cy="snap-locked-premium"]').should('contain.text', t(lang, 'snap.locked.goPremium'));
    });
  });
});

describe('SnapFridgeCard: locked for a signed-in user without the capability', () => {
  it('shows the placeholder with the Pro and Premium invitations, and no Log in (the user is signed in)', () => {
    mountConnected('en', createElement(SnapFridgeCard), { user: NO_SNAP_USER });

    cy.get('[data-cy="snap-locked"]').should('be.visible');
    cy.get('[data-cy="snap-locked-pro"]').should('exist');
    cy.get('[data-cy="snap-locked-premium"]').should('exist');
    cy.get('[data-cy="snap-locked-login"]').should('not.exist');
    cy.get('[data-cy="snap-card"]').should('not.exist');
  });
});

describe('SnapFridgeCard: unlocked for a user with the capability', () => {
  it('shows the photo flow with the quota, and the privacy notice until the user accepts it', () => {
    stubQuota(QUOTA_LEFT);
    mountConnected('en', createElement(SnapFridgeCard), { user: SNAP_USER });

    cy.get('[data-cy="snap-card"]').should('be.visible');
    cy.get('[data-cy="snap-locked"]').should('not.exist');
    cy.get('[data-cy="snap-title"]').should('have.text', t('en', 'snap.title'));
    cy.get('[data-cy="snap-quota"]').should('have.attr', 'data-state', 'left');
    cy.get('[data-cy="snap-privacy"]').should('be.visible');
    cy.get('[data-cy="snap-drop-zone"]').should('not.exist');
    cy.get('[data-cy="snap-tips"]').should('be.visible');
  });

  it('once accepted for this user, the drop zone replaces the privacy notice', () => {
    stubQuota(QUOTA_LEFT);
    acceptSnapPrivacy(SNAP_USER.id);
    mountConnected('en', createElement(SnapFridgeCard), { user: SNAP_USER });

    cy.get('[data-cy="snap-drop-zone"]').should('be.visible');
    cy.get('[data-cy="snap-privacy"]').should('not.exist');
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: the photo flow heading comes from the language bundle`, () => {
      stubQuota(QUOTA_LEFT);
      mountConnected(lang, createElement(SnapFridgeCard), { user: SNAP_USER });

      cy.get('[data-cy="snap-title"]').should('have.text', t(lang, 'snap.title'));
    });
  });
});
