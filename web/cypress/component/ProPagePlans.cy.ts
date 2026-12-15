// features/pro, the plan cards: the row values (null is Unlimited, 0 is Not included, numbers as given), the current plan and the
// suggested next plan, the VAT note on every price surface, the skeletons while /plans loads, the heading order and the
// request links. Stubbed network. Owner: qa-test.
import { createElement } from 'react';
import { ProPage } from '../../src/features/pro/ProPage';
import { holdPlans, money, PLANS, PLANS_BG, PRO_USER, stubPlans } from '../support/accountFixtures';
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

  it('Pro and Premium say the price includes VAT, Business says excl. VAT, and every paid card shows the trial badge', () => {
    stubPlans();
    mountConnected('en', createElement(ProPage));
    cy.wait('@getPlans');

    dc('pro-vat-note').should('have.text', t('en', 'plans.vatNoteMixed', {}));
    (['pro', 'premium', 'business'] as const).forEach((plan) => {
      dc(`pro-${plan}-vat`).should('have.text', t('en', plan === 'business' ? 'pro.compare.exclVat' : 'pro.compare.inclVat', {}));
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

describe('Pro page: Business is listed excluding VAT (decision L)', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: the Business card says excl. VAT, and Pro and Premium keep incl. VAT`, () => {
      stubPlans();
      mountConnected(lang, createElement(ProPage));
      cy.wait('@getPlans');

      dc('pro-business-vat').should('have.text', t(lang, 'pro.compare.exclVat', {}));
      dc('pro-pro-vat').should('have.text', t(lang, 'pro.compare.inclVat', {}));
      dc('pro-premium-vat').should('have.text', t(lang, 'pro.compare.inclVat', {}));
    });
  });

  it('en: the Business exclusion note reads "excl. VAT, VAT added where it applies"', () => {
    stubPlans();
    mountConnected('en', createElement(ProPage));
    cy.wait('@getPlans');

    dc('pro-business-vat').should('have.text', 'excl. VAT, VAT added where it applies');
  });

  it('yearly billing: Business says "Billed yearly ... excl. VAT", Pro and Premium keep "Billed yearly"', () => {
    stubPlans();
    mountConnected('en', createElement(ProPage));
    cy.wait('@getPlans');

    dc('pro-billing-yearly').click();

    dc('pro-business-prices').should('contain.text', t('en', 'pro.billedYearlyExcl', { total: money('en', PLANS.businessYearly.price), percent: PLANS.businessYearly.savePercent ?? 0 }));
    dc('pro-business-prices').invoke('text').should('contain', 'excl. VAT');
    dc('pro-prices').should('contain.text', t('en', 'pro.billedYearly', { total: money('en', PLANS.proYearly.price), percent: PLANS.proYearly.savePercent ?? 0 }));
    dc('pro-prices').invoke('text').should('not.contain', 'excl. VAT');
    dc('pro-premium-prices').invoke('text').should('not.contain', 'excl. VAT');
  });

  it('the wording follows taxInclusive from the API, not the plan name', () => {
    stubPlans({
      ...PLANS,
      proMonthly: { ...PLANS.proMonthly, taxInclusive: false },
      proYearly: { ...PLANS.proYearly, taxInclusive: false },
      businessMonthly: { ...PLANS.businessMonthly, taxInclusive: true },
      businessYearly: { ...PLANS.businessYearly, taxInclusive: true },
    });
    mountConnected('en', createElement(ProPage));
    cy.wait('@getPlans');

    dc('pro-pro-vat').should('have.text', t('en', 'pro.compare.exclVat', {}));
    dc('pro-business-vat').should('have.text', t('en', 'pro.compare.inclVat', {}));
  });

  it('an API answer without taxInclusive keeps the old "incl. VAT" wording on every card', () => {
    const plain = (p: object) => {
      const { taxInclusive: _ignored, ...rest } = p as { taxInclusive?: boolean };
      return rest;
    };
    stubPlans({
      ...PLANS,
      proMonthly: plain(PLANS.proMonthly),
      proYearly: plain(PLANS.proYearly),
      premiumMonthly: plain(PLANS.premiumMonthly),
      premiumYearly: plain(PLANS.premiumYearly),
      businessMonthly: plain(PLANS.businessMonthly),
      businessYearly: plain(PLANS.businessYearly),
    } as never);
    mountConnected('en', createElement(ProPage));
    cy.wait('@getPlans');

    (['pro', 'premium', 'business'] as const).forEach((plan) => {
      dc(`pro-${plan}-vat`).should('have.text', t('en', 'pro.compare.inclVat', {}));
    });
  });
});

describe('Pro page: the VAT note follows taxInclusive of the shown prices', () => {
  const ALL_INCLUSIVE = {
    ...PLANS,
    businessMonthly: { ...PLANS.businessMonthly, taxInclusive: true },
    businessYearly: { ...PLANS.businessYearly, taxInclusive: true },
  };

  it('en: with Business prices excluding VAT the note reads the mixed text', () => {
    stubPlans();
    mountConnected('en', createElement(ProPage));
    cy.wait('@getPlans');

    dc('pro-vat-note').should(
      'have.text',
      'Pro and Premium prices include VAT. Business prices exclude VAT; VAT is added where it applies.',
    );
  });

  it('en: when every shown price includes VAT the note reads "All prices include VAT."', () => {
    stubPlans(ALL_INCLUSIVE);
    mountConnected('en', createElement(ProPage));
    cy.wait('@getPlans');

    dc('pro-vat-note').should('have.text', 'All prices include VAT.');
  });

  it('the yearly toggle does not change which note is shown', () => {
    stubPlans();
    mountConnected('en', createElement(ProPage));
    cy.wait('@getPlans');

    dc('pro-billing-yearly').click();
    dc('pro-vat-note').should('have.text', t('en', 'plans.vatNoteMixed', {}));
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: mixed prices render the translated mixed note`, () => {
      stubPlans();
      mountConnected(lang, createElement(ProPage));
      cy.wait('@getPlans');

      dc('pro-vat-note')
        .should('have.text', t(lang, 'plans.vatNoteMixed', {}))
        .and('not.have.text', t(lang, 'plans.vatNote', {}))
        .invoke('text')
        .should('not.match', /plans\./);
    });

    it(`/${lang}: all prices including VAT render the plain note`, () => {
      stubPlans(ALL_INCLUSIVE);
      mountConnected(lang, createElement(ProPage));
      cy.wait('@getPlans');

      dc('pro-vat-note').should('have.text', t(lang, 'plans.vatNote', {}));
    });
  });
});
