// The suggestion gates for guests: fewer than 3 products give a hint, 3-5 give 3 recipes, 6 or more also give 3 menus.
// The fridge panel's "Ready" / "N more" hints and the results page must agree with the API.
import { SIX_PRODUCTS, THREE_PRODUCTS } from '../support/e2eData';
import type { ProductKey } from '../support/e2eData';
import { LANGS, t, type Lang } from '../support/i18n';

const ONE_BY_ONE: readonly ProductKey[] = ['egg', 'potato', 'sirene', 'onion', 'tomato', 'cucumber'];

/** Expected hints of the two "Ready" / "N more" hints for a fridge with `count` products (web/src/features/fridge/gates.ts: 3 and 6). */
function gateHints(lang: Lang, count: number) {
  return {
    recipes: count >= 3 ? t(lang, 'fridge.ready.ready') : t(lang, 'fridge.ready.more', { count: 3 - count }),
    menus: count >= 6 ? t(lang, 'fridge.ready.ready') : t(lang, 'fridge.ready.more', { count: 6 - count }),
  };
}

describe('Guest gates on the fridge page', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: adding products one by one → the hints count down to 3 recipes, then 6 menus`, () => {
      cy.visit(`/${lang}/fridge`);

      // Empty fridge: both gates closed, nothing to search with.
      cy.dataCy('fridge-gate-recipes-hint').should('have.text', gateHints(lang, 0).recipes);
      cy.dataCy('fridge-gate-menus-hint').should('have.text', gateHints(lang, 0).menus);
      cy.dataCy('fridge-find').should('have.attr', 'aria-disabled', 'true');
      cy.dataCy('fridge-save-list').should('be.disabled');

      ONE_BY_ONE.forEach((key, index) => {
        const count = index + 1;
        cy.addProducts(lang, [key], index);
        cy.dataCy('fridge-count').should('have.text', t(lang, 'common.productCount', { count }));
        cy.dataCy('fridge-gate-recipes-hint').should('have.text', gateHints(lang, count).recipes);
        cy.dataCy('fridge-gate-menus-hint').should('have.text', gateHints(lang, count).menus);
        if (count < 3) cy.dataCy('fridge-find').should('have.attr', 'aria-disabled', 'true');
        else cy.dataCy('fridge-find').should('not.have.attr', 'aria-disabled', 'true').and('have.attr', 'href');
      });

      // Both gates read "Ready" at 3 (recipes) and 6 (menus).
      cy.dataCy('fridge-gate-recipes-hint').should('have.text', t(lang, 'fridge.ready.ready'));
      cy.dataCy('fridge-gate-menus-hint').should('have.text', t(lang, 'fridge.ready.ready'));
    });
  });

  it('removing a product below a gate → the hint comes back', () => {
    cy.visitWithFridge('/en/fridge', 'en', SIX_PRODUCTS);
    cy.dataCy('fridge-gate-menus-hint').should('have.text', gateHints('en', 6).menus);

    cy.dataCy('fridge-item-remove').first().click();
    cy.dataCy('fridge-gate-menus-hint').should('have.text', gateHints('en', 5).menus);

    cy.dataCy('fridge-item-remove').first().click();
    cy.dataCy('fridge-item-remove').first().click();
    cy.dataCy('fridge-count').should('have.text', t('en', 'common.productCount', { count: 3 }));
    cy.dataCy('fridge-gate-recipes-hint').should('have.text', gateHints('en', 3).recipes);

    cy.dataCy('fridge-item-remove').first().click();
    cy.dataCy('fridge-gate-recipes-hint').should('have.text', gateHints('en', 2).recipes);
  });
});

describe('Guest gates on the results page', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: two products → a hint and no results`, () => {
      cy.visitWithFridge(`/${lang}/recipes`, lang, ['egg', 'potato']);

      cy.dataCy('results-hint').should('be.visible');
      cy.dataCy('results-hint').should('contain.text', t(lang, 'results.hintTitle', { count: 1 }));
      cy.dataCy('results-hint-cta').should('have.attr', 'href', `/${lang}/fridge`);
      cy.dataCy('results-recipe').should('not.exist');
      cy.dataCy('menu-card').should('not.exist');
    });

    it(`/${lang}: three products → three recipe cards, no menus yet`, () => {
      cy.visitWithFridge(`/${lang}/recipes`, lang, THREE_PRODUCTS);

      cy.dataCy('results-subtitle').should('contain.text', t(lang, 'results.basedOn', { count: 3 }));
      cy.dataCy('results-recipe').should('have.length', 3);
      cy.dataCy('results-recipes').should('contain.text', t(lang, 'results.recipesCount', { count: 3 }));
      // Each card says how many of the guest's products it uses.
      cy.dataCy('results-recipe-uses').each(($uses) => {
        expect($uses.text()).to.match(/\d/);
      });
      cy.dataCy('menu-card').should('not.exist');
      cy.dataCy('results-menus-hint').should('have.text', t(lang, 'results.menusHint', { count: 3 }));
    });

    it(`/${lang}: six products → three recipes and three three-course menus`, () => {
      cy.visitWithFridge(`/${lang}/recipes`, lang, SIX_PRODUCTS);

      cy.dataCy('results-recipe').should('have.length', 3);
      cy.dataCy('results-menus').should('be.visible');
      cy.dataCy('menu-card').should('have.length', 3);
      cy.dataCy('results-menus-hint').should('not.exist');
      cy.dataCy('results-menus').should('contain.text', t(lang, 'results.menusCount', { count: 3 }));

      cy.dataCy('menu-card').each(($card) => {
        cy.wrap($card).within(() => {
          // Starter, main and dessert, each a link to its recipe page.
          cy.dataCy('menu-card-course-starter').find('[data-cy="menu-card-recipe"]').should('have.length', 1);
          cy.dataCy('menu-card-course-main').find('[data-cy="menu-card-recipe"]').should('have.length', 1);
          cy.dataCy('menu-card-course-dessert').find('[data-cy="menu-card-recipe"]').should('have.length', 1);
          cy.dataCy('menu-card-total').invoke('text').should('match', new RegExp(`^${t(lang, 'results.total', { time: '' }).trim()}`));
          cy.dataCy('menu-card-missing').invoke('text').should('not.be.empty');
        });
      });
    });
  });

  it('a menu card → its dish opens the recipe page', () => {
    cy.visitWithFridge('/en/recipes', 'en', SIX_PRODUCTS);

    cy.dataCy('menu-card').first().find('[data-cy="menu-card-course-main"] [data-cy="menu-card-recipe"]').then(($link) => {
      const title = $link.text().trim();
      cy.wrap($link).click();
      cy.dataCy('recipe-title').should('have.text', title);
    });
    cy.location('pathname').should('match', /^\/en\/recipes\/[a-z0-9-]+$/);
  });

  it('an empty fridge → the results page sends the guest back to the fridge', () => {
    cy.visit('/en/recipes');

    cy.dataCy('results-empty').should('be.visible');
    cy.dataCy('results-empty-cta').click();
    cy.location('pathname').should('eq', '/en/fridge');
  });

  it('there is no web search button (web recipe search was removed)', () => {
    cy.visitWithFridge('/en/recipes', 'en', SIX_PRODUCTS);

    cy.dataCy('results-recipe').should('have.length', 3);
    cy.dataCy('results-web-search').should('not.exist');
  });
});
