// features/pro, the plan cards: the row values (null is Unlimited, 0 is Not included, numbers as given), the current plan and the
// suggested next plan, the VAT note on every price surface, the skeletons while /plans loads, the heading order and the
// request links. Stubbed network. Owner: qa-test.
import { createElement } from 'react';
import { ProPage } from '../../src/features/pro/ProPage';
import { holdPlans, PLANS, PLANS_BG, PRO_USER, stubPlans } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t } from '../support/i18n';
import { endSession, mountConnected, USER } from '../support/mountConnected';

beforeEach(() => {
  cy.viewport(1280, 900);
});

afterEach(() => {
  endSession();
});

describe('Pro page: the plan cards', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: null limits read Unlimited, zero reads Not included, numbers are shown as the API sends them`, () => {
      stubPlans({ ...PLANS, snapFridgeAvailable: true });
      mountConnected(lang, createElement(ProPage));
      cy.wait('@getPlans');

      // The comparison table lists every row against every plan; the cards lead with at most four.
      dc('pro-compare-customMenus-free').should('contain.text', t(lang, 'pro.compare.notIncluded'));
      dc('pro-compare-savedRecipes-pro').should('contain.text', '49');
      dc('pro-compare-savedRecipes-business').should('contain.text', t(lang, 'pro.compare.unlimited'));
      dc('pro-compare-spins-premium').should('contain.text', t(lang, 'pro.compare.unlimited'));
      dc('pro-compare-snap-premium').should('contain.text', t(lang, 'pro.compare.unlimited'));
      dc('pro-compare-planner-pro').should('contain.text', t(lang, 'pro.compare.days', { count: 14 }));
    });
  });

  it('a card shows at most four rows, and leaves out what the plan does not include', () => {
    stubPlans({ ...PLANS, snapFridgeAvailable: true });
    mountConnected('en', createElement(ProPage));
    cy.wait('@getPlans');

    (['free', 'pro', 'premium', 'business'] as const).forEach((plan) => {
      dc(`pro-${plan}-bullets`).find('li').should('have.length.at.most', 4);
    });
    dc('pro-free-bullets').should('not.contain.text', t('en', 'pro.compare.notIncluded'));
    dc('pro-premium-row-spins').should('contain.text', t('en', 'pro.compare.unlimited'));
  });

  it('the Free card shows its name once, with the price line "€0"', () => {
    stubPlans();
    mountConnected('en', createElement(ProPage));
    cy.wait('@getPlans');

    dc('pro-free-price').should('contain.text', t('en', 'pro.compare.freePrice'));
    dc('pro-plan-name-free').should('have.length', 1);
  });

  it('every price surface says the prices include VAT, and every paid card shows the trial badge', () => {
    stubPlans();
    mountConnected('en', createElement(ProPage));
    cy.wait('@getPlans');

    dc('pro-vat-note').should('have.text', t('en', 'plans.vatNote', {}));
    (['pro', 'premium', 'business'] as const).forEach((plan) => {
      dc(`pro-${plan}-vat`).should('have.text', t('en', 'pro.compare.inclVat', {}));
      dc(`pro-${plan}-trial`).should('have.text', t('en', 'pro.trial.badge', { count: 7 }));
    });
    dc('pro-free-price').should('not.contain.text', t('en', 'pro.compare.inclVat', {}));
  });

  it('a Free account has Free marked current, and Pro suggested when it is asked for (?plan=pro)', () => {
    stubPlans();
    mountConnected('en', createElement(ProPage), { user: USER, route: { path: '/:lang/pro', entry: '/en/pro?plan=pro' } });
    cy.wait('@getPlans');

    dc('pro-plan-free').find('[data-cy="pro-current"]').should('exist');
    dc('pro-plan-pro').find('[data-cy="pro-suggested"]').should('exist');
    dc('pro-plan-premium').find('[data-cy="pro-suggested"]').should('not.exist');
  });

  it('a Pro account has Pro marked current, Premium suggested (?plan=premium), and only Premium can be requested', () => {
    stubPlans();
    mountConnected('en', createElement(ProPage), { user: PRO_USER, route: { path: '/:lang/pro', entry: '/en/pro?plan=premium' } });
    cy.wait('@getPlans');

    dc('pro-plan-pro').find('[data-cy="pro-current"]').should('exist');
    dc('pro-plan-premium').find('[data-cy="pro-suggested"]').should('exist');
    dc('pro-request-premium').should('have.attr', 'href').and('contain', 'plan=premium');
    dc('pro-request-pro').should('not.exist');
  });

  it('skeletons stand in for the cards while /plans loads', () => {
    holdPlans(5_000);
    mountConnected('en', createElement(ProPage));

    dc('pro-plans-loading').should('exist');
  });

  it('the page has one h1, and the plan names are h2 (no skipped level)', () => {
    stubPlans();
    mountConnected('en', createElement(ProPage));
    cy.wait('@getPlans');

    cy.get('h1').should('have.length', 1);
    dc('pro-plan-name-pro').should('match', 'h2');
    cy.get('h3').should('have.length.at.most', 0);
  });
});

describe('Pro page: four plans, regions, Business and Shop the Fork', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: shows Free, Pro, Premium and Business, and no web search row anywhere`, () => {
      stubPlans();
      mountConnected(lang, createElement(ProPage));
      cy.wait('@getPlans');

      (['free', 'pro', 'premium', 'business'] as const).forEach((plan) => {
        dc(`pro-plan-name-${plan}`).should('have.text', t(lang, `pro.compare.planName.${plan}`));
      });
      dc('pro-compare').should('not.contain.text', 'web').and('not.contain.text', 'Web');
      cy.get('[data-cy$="-row-web"], [data-cy="pro-compare-row-web"]').should('not.exist');
    });
  });

  it('the Business card says "Talk to us", links to the partners form and has the onboarding note', () => {
    stubPlans();
    mountConnected('en', createElement(ProPage));
    cy.wait('@getPlans');

    dc('pro-business-talk').should('contain.text', t('en', 'pro.business.talk')).and('have.attr', 'href').and('match', /\/contact#partners$/);
    dc('pro-business-onboarding').should('contain.text', t('en', 'pro.business.onboarding'));
    dc('pro-business-price-monthly').should('contain.text', '99.99');
    dc('pro-request-business').should('not.exist');
  });

  it('the Shop the Fork row and the Business shopping benefit show only while shopTheForkEnabled', () => {
    stubPlans({ ...PLANS, shopTheForkEnabled: false });
    mountConnected('en', createElement(ProPage));
    cy.wait('@getPlans');
    dc('pro-compare-row-shop').should('not.exist');
    dc('pro-business-benefit-shop').should('not.exist');
    dc('pro-business-benefit-manage').should('exist');
  });

  it('with shopTheForkEnabled the row (included from Pro up, not in Free) and the Business benefit appear', () => {
    stubPlans({ ...PLANS, shopTheForkEnabled: true });
    mountConnected('en', createElement(ProPage));
    cy.wait('@getPlans');

    dc('pro-compare-shop-free').should('contain.text', t('en', 'pro.compare.notIncluded'));
    dc('pro-compare-shop-pro').should('contain.text', t('en', 'pro.compare.included'));
    dc('pro-compare-shop-business').should('contain.text', t('en', 'pro.compare.included'));
    dc('pro-business-benefit-shop').should('exist');
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: with shopTheForkEnabled the paid cards carry the Shop the Fork line, Free does not, and no card bullet repeats it`, () => {
      stubPlans({ ...PLANS, shopTheForkEnabled: true });
      mountConnected(lang, createElement(ProPage));
      cy.wait('@getPlans');

      (['pro', 'premium', 'business'] as const).forEach((plan) => {
        dc(`pro-${plan}-shop`).should('have.text', t(lang, 'plans.shopLine'));
        dc(`pro-${plan}-row-shop`).should('not.exist');
      });
      dc('pro-free-shop').should('not.exist');
      dc('pro-free-row-shop').should('not.exist');
    });
  });

  it('with shopTheForkEnabled off no card carries the Shop the Fork line', () => {
    stubPlans({ ...PLANS, shopTheForkEnabled: false });
    mountConnected('en', createElement(ProPage));
    cy.wait('@getPlans');

    (['free', 'pro', 'premium', 'business'] as const).forEach((plan) => {
      dc(`pro-${plan}-shop`).should('not.exist');
    });
  });

  it('the spins row is called Spin the Fork and its value reads "N for recipes + N for menus"', () => {
    stubPlans();
    mountConnected('en', createElement(ProPage));
    cy.wait('@getPlans');

    dc('pro-compare').should('contain.text', t('en', 'pro.compare.rows.spins')).and('not.contain.text', '(each)');
    dc('pro-compare-spins-pro').should('contain.text', t('en', 'pro.compare.spinsPair', { count: PLANS.limits.pro.recipeSpins }));
  });

  it('the Bulgaria price list is shown as the API sends it', () => {
    stubPlans(PLANS_BG);
    mountConnected('bg', createElement(ProPage));
    cy.wait('@getPlans');

    dc('pro-price-monthly').invoke('text').should('match', /2[.,]99/);
    dc('pro-premium-price-monthly').invoke('text').should('match', /5[.,]99/);
    dc('pro-business-price-monthly').invoke('text').should('match', /59[.,]99/);
  });

  it('the yearly toggle shows the yearly total, the monthly equivalent and the saving the server computed', () => {
    stubPlans();
    mountConnected('en', createElement(ProPage));
    cy.wait('@getPlans');

    dc('pro-billing-yearly').click();
    dc('pro-price-yearly').should('contain.text', '4.17');
    dc('pro-prices').should('contain.text', '49.99').and('contain.text', '17');
  });
});
