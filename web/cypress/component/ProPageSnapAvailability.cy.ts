/// <reference types="cypress" />
// features/pro: the SnapMyFridge line follows `GET /plans` (`snapFridgeAvailable`). Open from Pro: the scanner benefit reads
// "3 photos a day" and the "coming soon" note is gone. In the beta (or switched off): the benefit reads "coming soon" and
// the note stays. Checked in English, Bulgarian and Finnish. Stubbed network. Owner: qa-test.
import { createElement } from 'react';
import { ProPage } from '../../src/features/pro/ProPage';
import { PLANS, stubPlans } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

afterEach(() => {
  endSession();
});

describe('Pro page: SnapMyFridge availability from /plans', () => {
  LANGS.forEach((lang: Lang) => {
    it(`/${lang}: open from Pro, the scanner benefit says 3 photos a day and the coming-soon note is hidden`, () => {
      stubPlans({ ...PLANS, snapFridgeAvailable: true });
      mountConnected(lang, createElement(ProPage));
      cy.wait('@getPlans');

      dc('pro-pro-row-snap').should('contain.text', t(lang, 'pro.compare.perDay', { count: 3 }));
      dc('pro-premium-soon').should('not.exist');
    });

    it(`/${lang}: in the beta, the scanner benefit says coming soon and the note stays`, () => {
      stubPlans({ ...PLANS, snapFridgeAvailable: false });
      mountConnected(lang, createElement(ProPage));
      cy.wait('@getPlans');

      dc('pro-pro-row-snap').should('contain.text', t(lang, 'pro.compare.soon'));
      dc('pro-premium-soon').should('have.text', t(lang, 'pro.snapSoon'));
    });
  });

  it('the two copies differ: the open line is not the coming-soon line', () => {
    for (const lang of LANGS) {
      expect(t(lang, 'pro.compare.perDay', { count: 3 }), lang).to.not.equal(t(lang, 'pro.compare.soon'));
    }
  });
});
