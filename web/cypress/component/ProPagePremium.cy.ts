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

beforeEach(() => {
  cy.viewport(1280, 900);
});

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
      dc('pro-premium-price-monthly').should('have.text', t(lang, 'pro.priceMonthly', { price: money(lang, PLANS.premiumMonthly.priceInclVat) }));
      dc('pro-premium-price-yearly').should('not.exist');

      dc('pro-billing-yearly').click();

      dc('pro-premium-price-monthly').should('not.exist');
      dc('pro-premium-price-yearly').should('have.text', t(lang, 'pro.priceMonthly', { price: money(lang, PLANS.premiumYearly.monthlyEquivalentInclVat) }));
      dc('pro-premium-prices').should('contain.text', t(lang, 'pro.billedYearly', { total: money(lang, PLANS.premiumYearly.priceInclVat), percent: PLANS.premiumYearly.discountPercent }));
    });

    it(`/${lang}: shows the plan rows (limits, Not included, Unlimited), and the SnapMyFridge row and note while the scanner is in beta`, () => {
      // SnapMyFridge held back by the beta (snapFridgeAvailable false): the "coming soon" note and copy show.
      mountPro(lang, undefined, { ...PLANS, snapFridgeAvailable: false });
      cy.wait('@getPlans');

      dc('pro-compare-spins-premium').should('contain.text', t(lang, 'pro.compare.unlimited'));
      dc('pro-compare-snap-premium').should('contain.text', t(lang, 'pro.compare.soon'));
      dc('pro-compare-extraFridges-premium').should('contain.text', '3');
      dc('pro-compare-extraFridges-pro').should('contain.text', '1');
      dc('pro-compare-extraFridges-free').should('contain.text', t(lang, 'pro.compare.notIncluded'));
      dc('pro-premium-soon').should('have.text', t(lang, 'pro.snapSoon'));
      dc('pro-compare-snap-pro').should('contain.text', t(lang, 'pro.compare.soon'));
    });
  });

  it('a /plans answer without the Premium tier keeps the Pro prices and hides the Premium prices, not the section', () => {
    mountPro('en', undefined, PLANS_WITHOUT_PREMIUM);
    cy.wait('@getPlans');

    dc('pro-prices').should('be.visible');
    dc('pro-price-monthly').should('have.text', t('en', 'pro.priceMonthly', { price: money('en', PLANS.proMonthly.priceInclVat) }));
    dc('pro-premium').should('be.visible');
    dc('pro-premium-prices').should('not.exist');
    dc('pro-premium-row-spins').should('be.visible');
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
