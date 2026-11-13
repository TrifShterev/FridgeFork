/// <reference types="cypress" />
// SnapMyFridge closed beta (`capabilities.snapFridgeInBeta`) on the fridge card and the history page: a Pro or Premium
// account gets the beta note (no Get Pro or Go Premium button, no login link, no request), and the locked and open states
// beside it are told apart by their own hooks. Network stubbed. Owner: qa-test.
import { createElement } from 'react';
import { SnapFridgeCard } from '../../src/features/snapFridge/SnapFridgeCard';
import { SnapHistoryPage } from '../../src/features/snapFridge/SnapHistoryPage';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected, USER } from '../support/mountConnected';
import { BETA_USER, HISTORY_ITEMS, PREMIUM_BETA_USER, QUOTA_LEFT, SNAP_USER, listPage, stubHistory, stubQuota } from '../support/snapFixtures';

const NO_SNAP_USER = { ...USER, capabilities: { ...USER.capabilities, canSnapFridge: false, snapFridgeDailyLimit: 0 } };
const ROW = '[data-cy="snap-history-row"]';

/** Nothing in the beta note is a button or a link: the beta has no upsell and no login prompt. */
function expectNoActions(dataCy: string): void {
  cy.get(`[data-cy="${dataCy}"]`).find('a, button').should('not.exist');
}

afterEach(() => {
  endSession();
});

describe('SnapFridgeCard in the closed beta', () => {
  it('shows the beta note with its title and body, and no Get Pro, Go Premium or Log in button', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/me/fridge/scans/quota' }, { body: QUOTA_LEFT }).as('quota');
    mountConnected('en', createElement(SnapFridgeCard), { user: BETA_USER });

    cy.get('[data-cy="snap-beta"]').should('be.visible');
    cy.get('[data-cy="snap-beta-title"]').should('have.text', t('en', 'snap.beta.title'));
    cy.get('[data-cy="snap-beta-body"]').should('have.text', t('en', 'snap.beta.body'));
    expectNoActions('snap-beta');
    cy.get('[data-cy="snap-locked-pro"]').should('not.exist');
    cy.get('[data-cy="snap-locked-premium"]').should('not.exist');
    cy.get('[data-cy="snap-locked-login"]').should('not.exist');
    cy.get('[data-cy="snap-locked"]').should('not.exist');
    cy.get('[data-cy="snap-card"]').should('not.exist');
    cy.get('@quota.all').should('have.length', 0);
  });

  it('a Premium account in the beta gets the same note and no button', () => {
    mountConnected('en', createElement(SnapFridgeCard), { user: PREMIUM_BETA_USER });

    cy.get('[data-cy="snap-beta"]').should('be.visible');
    expectNoActions('snap-beta');
    cy.get('[data-cy="snap-locked-premium"]').should('not.exist');
  });

  it('the beta note passes axe (serious and critical)', () => {
    mountConnected('en', createElement(SnapFridgeCard), { user: BETA_USER });
    cy.get('[data-cy="snap-beta"]').should('be.visible');

    cy.injectAxe();
    cy.checkA11y('[data-cy="snap-beta"]', { includedImpacts: ['serious', 'critical'] });
  });

  LANGS.forEach((lang: Lang) => {
    it(`/${lang}: the beta copy comes from the language bundle`, () => {
      mountConnected(lang, createElement(SnapFridgeCard), { user: BETA_USER });

      cy.get('[data-cy="snap-beta-title"]').should('have.text', t(lang, 'snap.beta.title'));
      cy.get('[data-cy="snap-beta-body"]').should('have.text', t(lang, 'snap.beta.body'));
    });
  });
});

describe('SnapFridgeCard: the three states are told apart', () => {
  it('locked (no beta): the Pro and Premium invitations, and no beta note', () => {
    mountConnected('en', createElement(SnapFridgeCard), { user: NO_SNAP_USER });

    cy.get('[data-cy="snap-locked"]').should('be.visible');
    cy.get('[data-cy="snap-locked-pro"]').should('exist');
    cy.get('[data-cy="snap-locked-premium"]').should('exist');
    cy.get('[data-cy="snap-beta"]').should('not.exist');
    cy.get('[data-cy="snap-card"]').should('not.exist');
  });

  it('beta: the beta note only', () => {
    mountConnected('en', createElement(SnapFridgeCard), { user: BETA_USER });

    cy.get('[data-cy="snap-beta"]').should('be.visible');
    cy.get('[data-cy="snap-locked"]').should('not.exist');
    cy.get('[data-cy="snap-card"]').should('not.exist');
  });

  it('open: the photo flow, and no beta note', () => {
    stubQuota(QUOTA_LEFT);
    mountConnected('en', createElement(SnapFridgeCard), { user: SNAP_USER });

    cy.get('[data-cy="snap-card"]').should('be.visible');
    cy.get('[data-cy="snap-beta"]').should('not.exist');
    cy.get('[data-cy="snap-locked"]').should('not.exist');
  });
});

describe('SnapHistoryPage in the closed beta', () => {
  it('a Pro account in the beta sees the beta note on the page, with no list request, no Pro button and no login', () => {
    stubHistory(listPage([], 0));
    mountConnected('en', createElement(SnapHistoryPage), { user: BETA_USER });

    cy.get('[data-cy="snap-beta"]').should('be.visible');
    cy.get('[data-cy="snap-beta-title"]').should('have.text', t('en', 'snap.beta.title'));
    expectNoActions('snap-beta');
    cy.get('[data-cy="snap-history-locked"]').should('not.exist');
    cy.get('[data-cy="snap-history-locked-pro"]').should('not.exist');
    cy.get('[data-cy="snap-history-locked-login"]').should('not.exist');
    cy.get('[data-cy="snap-history-list"]').should('not.exist');
    cy.get('@history.all').should('have.length', 0);
  });

  it('a Premium account in the beta sees the same beta note', () => {
    mountConnected('en', createElement(SnapHistoryPage), { user: PREMIUM_BETA_USER });

    cy.get('[data-cy="snap-beta"]').should('be.visible');
    expectNoActions('snap-beta');
    cy.get('[data-cy="snap-history-locked-pro"]').should('not.exist');
  });

  it('locked (no beta, no capability): the locked page with the Pro button and no beta note', () => {
    mountConnected('en', createElement(SnapHistoryPage), { user: NO_SNAP_USER });

    cy.get('[data-cy="snap-history-locked"]').should('be.visible');
    cy.get('[data-cy="snap-history-locked-pro"]').should('exist');
    cy.get('[data-cy="snap-beta"]').should('not.exist');
  });

  it('open: the list with its rows, and no beta note', () => {
    stubHistory(listPage(HISTORY_ITEMS, HISTORY_ITEMS.length));
    mountConnected('en', createElement(SnapHistoryPage), { user: SNAP_USER });

    cy.get(ROW).should('have.length.greaterThan', 0);
    cy.get('[data-cy="snap-beta"]').should('not.exist');
    cy.get('[data-cy="snap-history-locked"]').should('not.exist');
  });

  LANGS.forEach((lang: Lang) => {
    it(`/${lang}: the beta note on the history page comes from the language bundle`, () => {
      mountConnected(lang, createElement(SnapHistoryPage), { user: BETA_USER });

      cy.get('[data-cy="snap-beta-title"]').should('have.text', t(lang, 'snap.beta.title'));
      cy.get('[data-cy="snap-beta-body"]').should('have.text', t(lang, 'snap.beta.body'));
    });
  });

  it('the beta note on the history page passes axe (serious and critical)', () => {
    mountConnected('en', createElement(SnapHistoryPage), { user: BETA_USER });
    cy.get('[data-cy="snap-beta"]').should('be.visible');

    cy.injectAxe();
    cy.checkA11y('[data-cy="snap-beta"]', { includedImpacts: ['serious', 'critical'] });
  });
});

describe('SnapBeta: nothing in the beta note links to a purchase', () => {
  it('the note carries no href at all', () => {
    mountConnected('en', createElement(SnapFridgeCard), { user: BETA_USER });

    cy.get('[data-cy="snap-beta"]').find('[href]').should('not.exist');
    cy.get('[data-cy="snap-beta"]').should('not.contain.text', t('en', 'snap.locked.getPro'));
    cy.get('[data-cy="snap-beta"]').should('not.contain.text', t('en', 'snap.locked.goPremium'));
  });
});
