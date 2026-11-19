/// <reference types="cypress" />
// The app's SaveGateProvider for a signed-in user: the log-in dialog after a 401 on a save (the session ended), and the
// Pro upsell dialog for a feature the plan does not include. The dialogs keep their data-cy (`save-gate`, `pro-upsell`)
// and render only while open. The network is stubbed; the plan numbers come from GET /plans. Each test stubs /plans
// itself: a static stub from a beforeEach would answer a held request first, so the pending state would not be real.
// Owner: qa-test.
import { createElement } from 'react';
import { useSaveGate, type PendingSave, type UpsellFeature } from '../../src/features/auth/saveGateContext';
import { LANGS, t, type Lang } from '../support/i18n';
import { holdPlans, PLAN_LIMITS, problemResponse, stubPlans } from '../support/accountFixtures';
import { endSession, mountConnected, USER } from '../support/mountConnected';

type Action = 'saveRecipe' | 'saveMenu' | 'spinRecipes' | 'print';

const RECIPE: PendingSave = { kind: 'recipe', recipeId: 'r-1', slug: 'potato-egg' };

/** A button that asks the save gate for one action when clicked (what a Save or Print control does). */
function GateTrigger({ action }: { action: Action }) {
  const gate = useSaveGate();
  const onClick = () => {
    if (action === 'saveRecipe') gate.requestSave(RECIPE);
    else gate.requestUpsell(action satisfies UpsellFeature);
  };
  return createElement('button', { type: 'button', 'data-cy': 'gate-trigger', onClick }, 'Trigger');
}

/** The plan numbers the upsell copy prints, from the same /plans answer the app reads. */
const COMPARE = {
  savedMenus: { free: PLAN_LIMITS.free.savedMenus, pro: PLAN_LIMITS.pro.savedMenus, premium: PLAN_LIMITS.premium.savedMenus ?? 0 },
  spins: { free: PLAN_LIMITS.free.recipeSpins, pro: PLAN_LIMITS.pro.recipeSpins, premium: PLAN_LIMITS.premium.recipeSpins ?? 0 },
};

afterEach(() => {
  endSession();
});

describe('Save gate for a signed-in user: the log-in dialog on a 401', () => {
  beforeEach(() => {
    stubPlans();
    cy.intercept({ method: 'PUT', pathname: '/api/v1/me/saved-recipes/r-1' }, problemResponse(401, 'unauthorized')).as('save');
    // The refresh that follows the 401 fails too: the session is gone.
    cy.intercept({ method: 'POST', pathname: '/api/v1/auth/refresh' }, problemResponse(401, 'unauthorized')).as('refresh');
  });

  it('the log-in dialog opens with its three actions, and it is dismissed', () => {
    mountConnected('en', createElement(GateTrigger, { action: 'saveRecipe' }), { user: USER, saveGate: 'real' });
    cy.get('[data-cy="gate-trigger"]').click();

    cy.get('[data-cy="save-gate"]').should('be.visible').and('contain.text', t('en', 'gate.title')).and('contain.text', t('en', 'gate.body'));
    cy.get('[data-cy="pro-upsell"]').should('not.exist');
    cy.get('[data-cy="save-gate-login"]').should('have.attr', 'href', '/en/login');
    cy.get('[data-cy="save-gate-signup"]').should('have.attr', 'href', '/en/signup');
    cy.get('@refresh.all').should('have.length.at.least', 1);

    cy.get('[data-cy="save-gate-dismiss"]').click();
    cy.get('[data-cy="save-gate"]').should('not.exist');
  });

  LANGS.forEach((lang: Lang) => {
    it(`/${lang}: the log-in dialog copy comes from the language bundle`, () => {
      mountConnected(lang, createElement(GateTrigger, { action: 'saveRecipe' }), { user: USER, saveGate: 'real' });
      cy.get('[data-cy="gate-trigger"]').click();

      cy.get('[data-cy="save-gate"]').should('contain.text', t(lang, 'gate.title'));
      cy.get('[data-cy="save-gate-login"]').should('contain.text', t(lang, 'gate.login'));
    });
  });
});

describe('Save gate for a signed-in user: the Pro upsell dialog', () => {
  it('a Free account asked to keep a fourth menu sees the upsell with the plan numbers from GET /plans', () => {
    stubPlans();
    mountConnected('en', createElement(GateTrigger, { action: 'saveMenu' }), { user: USER, saveGate: 'real' });
    cy.get('[data-cy="gate-trigger"]').click();

    cy.get('[data-cy="pro-upsell"]').should('be.visible').and('contain.text', t('en', 'upsell.saveMenuTitle'));
    cy.get('[data-cy="pro-upsell"]').should(
      'contain.text',
      t('en', 'upsell.saveMenuBody', { free: COMPARE.savedMenus.free, pro: COMPARE.savedMenus.pro, premium: COMPARE.savedMenus.premium }),
    );
    cy.get('[data-cy="save-gate"]').should('not.exist');
    cy.get('[data-cy="pro-upsell-link"]').should('have.attr', 'href', '/en/pro?plan=pro');
    cy.get('[data-cy="pro-upsell-dismiss"]').click();
    cy.get('[data-cy="pro-upsell"]').should('not.exist');
  });

  it('the spin upsell prints the Free and Pro spin numbers', () => {
    stubPlans();
    mountConnected('en', createElement(GateTrigger, { action: 'spinRecipes' }), { user: USER, saveGate: 'real' });
    cy.get('[data-cy="gate-trigger"]').click();

    cy.get('[data-cy="pro-upsell"]').should('be.visible').and('contain.text', t('en', 'upsell.spinRecipesTitle'));
    cy.get('[data-cy="pro-upsell"]').should(
      'contain.text',
      t('en', 'upsell.spinRecipesBody', { free: COMPARE.spins.free, pro: COMPARE.spins.pro, premium: COMPARE.spins.premium }),
    );
  });

  it('the print upsell needs no plan numbers: its copy shows while GET /plans is still pending', () => {
    holdPlans();
    mountConnected('en', createElement(GateTrigger, { action: 'print' }), { user: USER, saveGate: 'real' });
    cy.get('[data-cy="gate-trigger"]').click();

    cy.get('[data-cy="pro-upsell"]').should('be.visible').and('contain.text', t('en', 'upsell.printBody'));
    cy.wait('@getPlans');
  });

  it('while GET /plans is pending, the menu upsell leaves out the numbers, and shows them once it answers', () => {
    holdPlans();
    mountConnected('en', createElement(GateTrigger, { action: 'saveMenu' }), { user: USER, saveGate: 'real' });
    cy.get('[data-cy="gate-trigger"]').click();

    cy.get('[data-cy="pro-upsell"]').should('be.visible').and('contain.text', t('en', 'upsell.saveMenuTitle'));
    cy.get('[data-cy="pro-upsell"]').should('not.contain.text', 'Free keeps');
    cy.get('[data-cy="pro-upsell"]').should('not.contain.text', t('en', 'upsell.saveMenuBody', { free: 0, pro: 0, premium: 0 }));

    cy.wait('@getPlans');
    cy.get('[data-cy="pro-upsell"]').should(
      'contain.text',
      t('en', 'upsell.saveMenuBody', { free: COMPARE.savedMenus.free, pro: COMPARE.savedMenus.pro, premium: COMPARE.savedMenus.premium }),
    );
  });

  it('when GET /plans fails, the spin upsell shows its title and no plan numbers', () => {
    stubPlans(null);
    mountConnected('en', createElement(GateTrigger, { action: 'spinRecipes' }), { user: USER, saveGate: 'real' });
    cy.get('[data-cy="gate-trigger"]').click();

    cy.get('[data-cy="pro-upsell"]').should('be.visible').and('contain.text', t('en', 'upsell.spinRecipesTitle'));
    cy.get('[data-cy="pro-upsell"]').should('not.contain.text', 'Free accounts get');
    cy.get('[data-cy="pro-upsell"]').should('not.contain.text', t('en', 'upsell.spinRecipesBody', { free: 0, pro: 0, premium: 0 }));
  });
});
