/// <reference types="cypress" />
// SnapMyFridge tips panel and first-use privacy notice. The tips show before the first photo and again after a poor
// result, with the matching hint for each photo problem. The notice is accepted once per account on this device; the
// acceptance is remembered per user, never for a shared device as a whole. Owner: qa-test.
import { createElement } from 'react';
import { SnapFlow } from '../../src/features/snapFridge/SnapFlow';
import { acceptSnapPrivacy, hasAcceptedSnapPrivacy } from '../../src/features/snapFridge/privacyConsent';
import { SnapPrivacyNotice } from '../../src/features/snapFridge/SnapPrivacyNotice';
import { SnapTips } from '../../src/features/snapFridge/SnapTips';
import type { ScanImageQuality } from '../../src/api/generated/model/scanImageQuality';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountApp } from '../support/mountApp';
import { endSession, mountConnected } from '../support/mountConnected';
import { QUOTA_LEFT, SNAP_USER, stubQuota } from '../support/snapFixtures';

afterEach(() => {
  endSession();
});

describe('SnapTips: the tips panel', () => {
  it('shows the title and the body, and no poor-photo hint, before any photo', () => {
    mountApp('en', createElement(SnapTips));

    cy.get('[data-cy="snap-tips"]').should('be.visible');
    cy.get('[data-cy="snap-tips-title"]').should('have.text', t('en', 'snap.tips.title'));
    cy.get('[data-cy="snap-tips-body"]').should('have.text', t('en', 'snap.tips.body'));
    cy.get('[data-cy="snap-tips-poor"]').should('not.exist');
  });

  it('the English body tells the user to lay the products out flat, fully visible', () => {
    mountApp('en', createElement(SnapTips));

    cy.get('[data-cy="snap-tips-body"]').should('contain.text', 'Keep every product fully visible').and('contain.text', 'lay them on a table');
  });

  const hints: [ScanImageQuality, string][] = [
    ['blurry', 'snap.quality.blurry'],
    ['tooDark', 'snap.quality.tooDark'],
    ['noFoodVisible', 'snap.quality.noFoodVisible'],
    ['partlyVisible', 'snap.quality.partlyVisible'],
  ];
  hints.forEach(([quality, key]) => {
    it(`after a ${quality} photo the matching hint is announced politely`, () => {
      mountApp('en', createElement(SnapTips, { quality }));

      cy.get('[data-cy="snap-tips-poor"]').should('have.attr', 'role', 'status').and('have.text', t('en', key));
      cy.get('[data-cy="snap-tips-body"]').should('have.text', t('en', 'snap.tips.body'));
    });
  });

  it('a photo with no problem (none) shows no hint', () => {
    mountApp('en', createElement(SnapTips, { quality: 'none' }));

    cy.get('[data-cy="snap-tips-poor"]').should('not.exist');
  });

  LANGS.forEach((lang: Lang) => {
    it(`/${lang}: the tips title and body are in the language of the page`, () => {
      mountApp(lang, createElement(SnapTips, { quality: 'tooDark' }));

      cy.get('[data-cy="snap-tips-title"]').should('have.text', t(lang, 'snap.tips.title'));
      cy.get('[data-cy="snap-tips-body"]').should('have.text', t(lang, 'snap.tips.body'));
      cy.get('[data-cy="snap-tips-poor"]').should('have.text', t(lang, 'snap.quality.tooDark'));
    });
  });

  it('the photo flow shows the tips before the first photo', () => {
    stubQuota(QUOTA_LEFT);
    acceptSnapPrivacy(SNAP_USER.id);
    mountConnected('en', createElement(SnapFlow, { userId: SNAP_USER.id }), { user: SNAP_USER });

    cy.get('[data-cy="snap-tips"]').should('be.visible');
    cy.get('[data-cy="snap-tips-poor"]').should('not.exist');
  });
});

describe('SnapPrivacyNotice: what is sent, and the acceptance', () => {
  it('lists what is sent, that the photo is not kept, what to avoid, and links to the privacy policy', () => {
    mountApp('en', createElement(SnapPrivacyNotice, { onAccept: cy.stub() }));

    cy.get('[data-cy="snap-privacy-title"]').should('have.text', t('en', 'snap.privacy.title'));
    cy.get('[data-cy="snap-privacy-sent"]').should('have.text', t('en', 'snap.privacy.sent'));
    cy.get('[data-cy="snap-privacy-kept"]').should('have.text', t('en', 'snap.privacy.notKept'));
    cy.get('[data-cy="snap-privacy-avoid"]').should('have.text', t('en', 'snap.privacy.avoid'));
    cy.get('[data-cy="snap-privacy-link"]').should('have.attr', 'href', '/en/privacy');
  });

  it('the accept button calls onAccept once', () => {
    const onAccept = cy.stub().as('onAccept');
    mountApp('en', createElement(SnapPrivacyNotice, { onAccept }));

    cy.get('[data-cy="snap-privacy-accept"]').should('have.text', t('en', 'snap.privacy.accept')).click();
    cy.get('@onAccept').should('have.been.calledOnce');
  });

  LANGS.forEach((lang: Lang) => {
    it(`/${lang}: the notice copy comes from the language bundle`, () => {
      mountApp(lang, createElement(SnapPrivacyNotice, { onAccept: cy.stub() }));

      cy.get('[data-cy="snap-privacy-sent"]').should('have.text', t(lang, 'snap.privacy.sent'));
      cy.get('[data-cy="snap-privacy-accept"]').should('have.text', t(lang, 'snap.privacy.accept'));
    });
  });
});

describe('the privacy acceptance is remembered per user', () => {
  it('accepting for one account does not accept it for another on the same device', () => {
    cy.then(() => {
      expect(acceptSnapPrivacy('user-alice')).to.equal(true);
      expect(hasAcceptedSnapPrivacy('user-alice')).to.equal(true);
      expect(hasAcceptedSnapPrivacy('user-bob')).to.equal(false);
    });
  });

  it('a new account sees the notice; the account that accepted goes straight to the drop zone', () => {
    stubQuota(QUOTA_LEFT);
    acceptSnapPrivacy(SNAP_USER.id);
    mountConnected('en', createElement(SnapFlow, { userId: SNAP_USER.id }), { user: SNAP_USER });
    cy.get('[data-cy="snap-drop-zone"]').should('be.visible');
    cy.get('[data-cy="snap-privacy"]').should('not.exist');
  });

  it('a different account on the same device is asked again', () => {
    stubQuota(QUOTA_LEFT);
    acceptSnapPrivacy('someone-else');
    mountConnected('en', createElement(SnapFlow, { userId: SNAP_USER.id }), { user: SNAP_USER });

    cy.get('[data-cy="snap-privacy"]').should('be.visible');
    cy.get('[data-cy="snap-drop-zone"]').should('not.exist');
  });

  it('accepting in the flow remembers the acceptance and shows the drop zone at once', () => {
    stubQuota(QUOTA_LEFT);
    mountConnected('en', createElement(SnapFlow, { userId: SNAP_USER.id }), { user: SNAP_USER });

    cy.get('[data-cy="snap-privacy-accept"]').click();
    cy.get('[data-cy="snap-drop-zone"]').should('be.visible');
    cy.then(() => {
      expect(hasAcceptedSnapPrivacy(SNAP_USER.id)).to.equal(true);
    });
  });

  it('an acceptance of the previous notice (the v1 key) does not skip the notice: v2 is required', () => {
    stubQuota(QUOTA_LEFT);
    cy.window().then((win) => {
      win.localStorage.setItem(`ff.snap.privacy.v1.${SNAP_USER.id}`, '1');
    });
    cy.then(() => {
      expect(hasAcceptedSnapPrivacy(SNAP_USER.id)).to.equal(false);
    });
    mountConnected('en', createElement(SnapFlow, { userId: SNAP_USER.id }), { user: SNAP_USER });

    cy.get('[data-cy="snap-privacy"]').should('be.visible');
    cy.get('[data-cy="snap-drop-zone"]').should('not.exist');
  });

  it('accepting the notice stores the acceptance under the v2 key', () => {
    stubQuota(QUOTA_LEFT);
    mountConnected('en', createElement(SnapFlow, { userId: SNAP_USER.id }), { user: SNAP_USER });

    cy.get('[data-cy="snap-privacy-accept"]').click();
    cy.window().then((win) => {
      expect(win.localStorage.getItem(`ff.snap.privacy.v2.${SNAP_USER.id}`)).to.equal('1');
      expect(win.localStorage.getItem(`ff.snap.privacy.v1.${SNAP_USER.id}`)).to.equal(null);
    });
  });
});
