// features/pro, the Pro page's Premium section: the two Premium prices from /plans (formatted for the UI language), the
// Premium benefits, the SnapMyFridge note, the Pro benefit for the scanner, the status line of a Premium, Pro or guest
// visitor, and a /plans answer without the Premium tier (the Pro prices stay, the Premium prices go). Stubbed network.
// Owner: qa-test.
import { createElement } from 'react';
import type { CurrentUserDto } from '../../src/api/generated/model/currentUserDto';
import { ProPage } from '../../src/features/pro/ProPage';
import { money, PLANS, PLANS_WITHOUT_PREMIUM, PREMIUM_USER, PRO_USER, stubPlans } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

function mountPro(lang: Lang, user?: CurrentUserDto, plans = PLANS) {
  stubPlans(plans);
  return user
    ? mountConnected(lang, createElement(ProPage), { user })
    : mountConnected(lang, createElement(ProPage));
}

afterEach(() => {
  endSession();
});

describe('Pro page: the Premium section', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: shows both Premium prices, the monthly one and the yearly one per month, from the API`, () => {
      mountPro(lang);
      cy.wait('@getPlans');

      dc('pro-premium').should('be.visible');
      dc('pro-premium-prices').should('be.visible');
      dc('pro-premium-price-monthly').should('have.text', t(lang, 'pro.priceMonthly', { price: money(lang, PLANS.premiumMonthly.price) }));
      dc('pro-premium-price-yearly').should(
        'have.text',
        t(lang, 'pro.priceYearly', { price: money(lang, PLANS.premiumYearly.monthlyEquivalent), percent: PLANS.premiumYearly.discountPercent }),
      );
    });

    it(`/${lang}: lists the Premium benefits and the SnapMyFridge note, and the Pro benefits still include the scanner`, () => {
      // SnapMyFridge held back by the beta (snapFridgeAvailable false): the "coming soon" note and copy show.
      mountPro(lang, undefined, { ...PLANS, snapFridgeAvailable: false });
      cy.wait('@getPlans');

      dc('pro-premium-benefit-everythingPro').should('have.text', t(lang, 'pro.premiumBenefit.everythingPro'));
      dc('pro-premium-benefit-snapUnlimited').should('have.text', t(lang, 'pro.premiumBenefit.snapUnlimited'));
      dc('pro-premium-soon').should('have.text', t(lang, 'pro.snapSoon'));
      dc('pro-benefit-snap').should('contain.text', t(lang, 'pro.benefit.snap', { count: 3 }));
    });
  });

  it('a /plans answer without the Premium tier keeps the Pro prices and hides the Premium prices, not the section', () => {
    mountPro('en', undefined, PLANS_WITHOUT_PREMIUM);
    cy.wait('@getPlans');

    dc('pro-prices').should('be.visible');
    dc('pro-price-monthly').should('have.text', t('en', 'pro.priceMonthly', { price: money('en', PLANS.proMonthly.price) }));
    dc('pro-premium').should('be.visible');
    dc('pro-premium-prices').should('not.exist');
    dc('pro-premium-benefit-everythingPro').should('be.visible');
  });

  it('a guest sees the Premium section and the "coming soon" status, not a plan they hold', () => {
    mountPro('en');
    cy.wait('@getPlans');

    dc('pro-status-title').should('have.text', t('en', 'pro.soonTitle'));
    dc('pro-premium').should('be.visible');
    dc('pro-search').should('not.exist');
  });

  it('a Premium member is told so, with the end date', () => {
    mountPro('en', PREMIUM_USER);
    cy.wait('@getPlans');

    dc('pro-status-title').should('have.text', t('en', 'pro.youArePremium'));
    dc('pro-status').should('contain.text', '2027');
    dc('pro-search').should('be.visible');
  });

  it('a Pro member is told they are Pro, not Premium', () => {
    mountPro('en', PRO_USER);
    cy.wait('@getPlans');

    dc('pro-status-title').should('have.text', t('en', 'pro.youArePro'));
  });
});
