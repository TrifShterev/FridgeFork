/// <reference types="cypress" />
// The landing page's account section: the Guest and Free cards share one row at 1280 px (same top, same height) and stack
// at 390 and 320 px with no horizontal overflow. A visually hidden heading must not take a grid cell. Owner: qa-test.
import { createElement } from 'react';
import { LandingPage } from '../../src/features/landing/LandingPage';
import { stubFeatured } from '../support/featuredFixtures';
import { dc } from '../support/dc';
import { LANGS } from '../support/i18n';
import { mountConnected } from '../support/mountConnected';

function mountLanding(lang: (typeof LANGS)[number]) {
  stubFeatured('featured');
  // The landing hero toasts (a quick-add confirmation), so it needs the ToastProvider the connected mount brings.
  mountConnected(lang, createElement(LandingPage), { route: { path: '/:lang', entry: `/${lang}` } });
  dc('landing-account').scrollIntoView().should('be.visible');
}

function box(name: string) {
  return dc(name).then(($el) => {
    const el = $el[0];
    if (!el) throw new Error(`Element ${name} not found`);
    const rect = el.getBoundingClientRect();
    return { top: Math.round(rect.top), height: Math.round(rect.height), left: Math.round(rect.left), width: Math.round(rect.width) };
  });
}

describe('Landing: Guest and Free cards', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}, 1280 px: side by side, same top and same height`, () => {
      cy.viewport(1280, 900);
      mountLanding(lang);

      box('landing-guest').then((guest) => {
        box('landing-member').then((member) => {
          expect(member.top, 'same row').to.eq(guest.top);
          expect(member.height, 'equal height').to.eq(guest.height);
          expect(member.left, 'member is to the right').to.be.greaterThan(guest.left + guest.width - 1);
        });
      });
    });

    [390, 320].forEach((width) => {
      it(`/${lang}, ${width} px: stacked, no horizontal overflow`, () => {
        cy.viewport(width, 800);
        mountLanding(lang);

        box('landing-guest').then((guest) => {
          box('landing-member').then((member) => {
            expect(member.top, 'member below guest').to.be.at.least(guest.top + guest.height);
            expect(member.left, 'same column').to.eq(guest.left);
          });
        });
        cy.document().then((doc) => {
          expect(doc.documentElement.scrollWidth, 'no horizontal scroll').to.be.at.most(doc.documentElement.clientWidth);
        });
      });
    });
  });
});
