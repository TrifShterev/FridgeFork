// The required E2E smoke test (docs/implementation-plan.md, Phase 2): a guest adds products, gets recipes and opens one,
// in each of /bg, /en and /fi. No account, no mocks: the real app, API and seeded database.
import { THREE_PRODUCTS } from '../support/e2eData';
import { LANGS, t } from '../support/i18n';

describe('Guest smoke test', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: lands, adds three products, sees recipes and opens one → the recipe page shows ingredients and steps`, () => {
      cy.visit(`/${lang}`);
      cy.dataCy('landing').should('be.visible');
      cy.get('html').should('have.attr', 'lang', lang);

      // Landing → fridge
      cy.dataCy('landing-cta').click();
      cy.location('pathname').should('eq', `/${lang}/fridge`);
      cy.dataCy('fridge-empty').should('be.visible');

      // Fridge: three products, entered like a guest does.
      cy.addProducts(lang, THREE_PRODUCTS);
      cy.dataCy('fridge-count').should('have.text', t(lang, 'common.productCount', { count: 3 }));

      // Results: the three-product gate opens recipes (and not menus yet).
      cy.dataCy('fridge-find').click();
      cy.location('pathname').should('eq', `/${lang}/recipes`);
      cy.dataCy('results-recipes').should('be.visible');
      cy.dataCy('results-recipe').should('have.length', 3);
      cy.dataCy('results-menus').should('not.exist');
      cy.dataCy('results-menus-hint').should('contain.text', t(lang, 'results.menusHint', { count: 3 }));

      // Recipe: open the first one.
      cy.dataCy('results-recipe-title').first().invoke('text').then((title) => {
        cy.dataCy('results-recipe-view').first().click();
        cy.location('pathname').should('match', new RegExp(`^/${lang}/recipes/[a-z0-9-]+$`));
        cy.dataCy('recipe-page').should('be.visible');
        cy.dataCy('recipe-title').should('have.text', title.trim());
      });
      cy.dataCy('recipe-ingredient').should('have.length.greaterThan', 0);
      cy.dataCy('recipe-step').should('have.length.greaterThan', 0);
      cy.dataCy('recipe-back').click();
      cy.location('pathname').should('eq', `/${lang}/recipes`);
    });
  });
});
