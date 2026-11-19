// features/pro, the plan cards: the row values (null is Unlimited, 0 is Not included, numbers as given), the current plan and the
// suggested next plan, the VAT note on every price surface, the skeletons while /plans loads, the heading order and the
// request links. Stubbed network. Owner: qa-test.
import { createElement } from 'react';
import { ProPage } from '../../src/features/pro/ProPage';
import { holdPlans, PLANS, PRO_USER, stubPlans } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t } from '../support/i18n';
import { endSession, mountConnected, USER } from '../support/mountConnected';

afterEach(() => {
  endSession();
});

describe('Pro page: the plan cards', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: null limits read Unlimited, zero reads Not included, numbers are shown as the API sends them`, () => {
      stubPlans({ ...PLANS, snapFridgeAvailable: true });
      mountConnected(lang, createElement(ProPage));
      cy.wait('@getPlans');

      dc('pro-free-row-customMenus').should('contain.text', t(lang, 'pro.compare.notIncluded'));
      dc('pro-pro-row-savedRecipes').should('contain.text', '3');
      dc('pro-premium-row-spins').should('contain.text', t(lang, 'pro.compare.unlimited'));
      dc('pro-premium-row-snap').should('contain.text', t(lang, 'pro.compare.unlimited'));
      dc('pro-pro-row-planner').should('contain.text', t(lang, 'pro.compare.days', { count: 14 }));
    });
  });

  it('every price surface says the prices exclude VAT', () => {
    stubPlans();
    mountConnected('en', createElement(ProPage));
    cy.wait('@getPlans');

    dc('pro-vat-note').should('have.text', t('en', 'plans.vatNote'));
    dc('pro-pro-vat').should('have.text', t('en', 'pro.compare.exclVat'));
    dc('pro-premium-vat').should('have.text', t('en', 'pro.compare.exclVat'));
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
