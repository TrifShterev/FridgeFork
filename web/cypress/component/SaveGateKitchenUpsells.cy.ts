/// <reference types="cypress" />
// The Pro upsell dialog (the app's SaveGateProvider) for the kitchen features the recipe page can run into: the planner,
// a planner date past the plan's reach, cookbooks, and the saved-recipe cap. Each opens `pro-upsell` with its own title and
// body, the plan numbers come from GET /plans, the link goes to the Pro page and the dismiss button closes it. All three
// languages carry the copy. The network is stubbed. Owner: qa-test.
import { createElement } from 'react';
import { useSaveGate, type UpsellFeature } from '../../src/features/auth/saveGateContext';
import { holdPlans, PLAN_LIMITS, stubPlans } from '../support/accountFixtures';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected, USER } from '../support/mountConnected';

type KitchenFeature = Extract<UpsellFeature, 'planner' | 'plannerHorizon' | 'cookbooks' | 'savedRecipes'>;

function Trigger({ feature }: { feature: KitchenFeature }) {
  const gate = useSaveGate();
  return createElement(
    'button',
    {
      type: 'button',
      'data-cy': 'gate-trigger',
      onClick: () => {
        gate.requestUpsell(feature);
      },
    },
    'Trigger',
  );
}

const FEATURES: { feature: KitchenFeature; title: string; body: string; pick: 'plannerDaysAhead' | 'cookbooks' | 'savedRecipes' }[] = [
  { feature: 'planner', title: 'upsell.plannerTitle', body: 'upsell.plannerBody', pick: 'plannerDaysAhead' },
  { feature: 'plannerHorizon', title: 'upsell.plannerHorizonTitle', body: 'upsell.plannerHorizonBody', pick: 'plannerDaysAhead' },
  { feature: 'cookbooks', title: 'upsell.cookbooksTitle', body: 'upsell.cookbooksBody', pick: 'cookbooks' },
  { feature: 'savedRecipes', title: 'upsell.savedRecipesTitle', body: 'upsell.savedRecipesBody', pick: 'savedRecipes' },
];

afterEach(() => {
  endSession();
});

describe('Kitchen upsell dialogs', () => {
  LANGS.forEach((lang: Lang) => {
    FEATURES.forEach(({ feature, title, body, pick }) => {
      it(`/${lang} ${feature}: shows its title and the plan numbers from GET /plans, links to the Pro page and dismisses`, () => {
        stubPlans();
        mountConnected(lang, createElement(Trigger, { feature }), { user: USER, saveGate: 'real' });
        cy.get('[data-cy="gate-trigger"]').click();

        const numbers = { free: PLAN_LIMITS.free[pick] ?? 0, pro: PLAN_LIMITS.pro[pick] ?? 0, premium: PLAN_LIMITS.premium[pick] ?? 0 };
        cy.get('[data-cy="pro-upsell"]').should('be.visible').and('contain.text', t(lang, title)).and('contain.text', t(lang, body, numbers));
        cy.get('[data-cy="save-gate"]').should('not.exist');
        cy.get('[data-cy="pro-upsell-link"]').should('have.attr', 'href').and('include', `/${lang}/pro`);
        cy.get('[data-cy="pro-upsell-dismiss"]').click();
        cy.get('[data-cy="pro-upsell"]').should('not.exist');
      });
    });
  });

  it('while GET /plans is pending the dialog shows its title without the plan numbers', () => {
    holdPlans();
    mountConnected('en', createElement(Trigger, { feature: 'cookbooks' }), { user: USER, saveGate: 'real' });
    cy.get('[data-cy="gate-trigger"]').click();

    cy.get('[data-cy="pro-upsell"]').should('be.visible').and('contain.text', t('en', 'upsell.cookbooksTitle'));
    cy.get('[data-cy="pro-upsell"]').should('not.contain.text', 'Free 0');
  });
});
