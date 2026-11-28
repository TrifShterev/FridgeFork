// Accessibility (axe: serious and critical violations fail) and the 390 px mobile layout for the guest screens.
import { POTATO_EGG_RECIPE, PRODUCTS, SIX_PRODUCTS, THREE_PRODUCTS } from '../support/e2eData';
import { LANGS } from '../support/i18n';

/** iPhone 12-14 portrait: the width the mobile boards are drawn for. */
const MOBILE = [390, 844] as const;

describe('Accessibility of the guest screens (desktop)', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: landing, fridge, results and recipe pass axe`, () => {
      cy.visit(`/${lang}`);
      cy.dataCy('landing').should('be.visible');
      cy.checkPageA11y();

      cy.visitWithFridge(`/${lang}/fridge`, lang, SIX_PRODUCTS);
      cy.dataCy('fridge-item').should('have.length', 6);
      cy.checkPageA11y();

      cy.visitWithFridge(`/${lang}/recipes`, lang, SIX_PRODUCTS);
      cy.dataCy('menu-card').should('have.length', 3);
      cy.checkPageA11y();

      cy.visitWithFridge(`/${lang}/recipes/${POTATO_EGG_RECIPE.slug}`, lang, THREE_PRODUCTS);
      cy.dataCy('recipe-step').should('have.length.greaterThan', 0);
      cy.checkPageA11y();
    });
  });

  // Regression guard for WCAG 2.5.3 (Label in Name): the short language links ("EN" / "BG" / "FI") must have an
  // accessible name that starts with their visible text, so voice control ("click EN") works. The dropdown is opened
  // first: axe skips hidden content, so the links in the panel are only checked while it is open.
  it('label-content-name-mismatch: the header language toggle and links name match their visible text', () => {
    cy.visit('/en');
    cy.dataCy('header-lang-toggle').click();
    cy.dataCy('header-lang-panel').should('be.visible');
    cy.injectAxe();
    cy.checkA11y('[data-cy="header-lang"]', { runOnly: ['label-content-name-mismatch'] });
  });

  // A guest's Save goes to the plans gate page (/pro?gate=save), not to a modal (the save gate dialog is for signed-in
  // users whose session ended). The gate page passes axe, and its two actions are reachable by keyboard.
  it('a guest Save lands on the plans gate page, which passes axe and whose actions are reachable by keyboard', () => {
    cy.visit(`/en/recipes/${POTATO_EGG_RECIPE.slug}`);
    cy.dataCy('recipe-save').click();
    cy.location('pathname').should('eq', '/en/pro');
    cy.location('search').should('contain', 'gate=save');
    cy.dataCy('pro-gate').should('be.visible');
    cy.dataCy('save-gate').should('not.exist');

    cy.checkPageA11y();
    // Tab walks the page's controls from the top: each stop is a visible, focusable element.
    for (let press = 0; press < 3; press += 1) {
      cy.press(Cypress.Keyboard.Keys.TAB);
      cy.focused().should('be.visible');
    }
  });

  it('the 404 page and the Coming soon page pass axe', () => {
    cy.visit('/en/no-such-page');
    cy.dataCy('not-found').should('be.visible');
    cy.checkPageA11y();

    cy.intercept('GET', '/api/v1/site-status', { body: { isPublic: false, catalogueReady: true } });
    cy.visit('/fi');
    cy.dataCy('coming-soon').should('be.visible');
    cy.checkPageA11y();
  });

  it('the page has one h1, a skip link and a main landmark', () => {
    cy.visit('/en/fridge');

    cy.get('h1').should('have.length', 1);
    cy.dataCy('skip-to-content').should('have.attr', 'href', '#main');
    cy.get('main#main').should('exist');
    cy.get('html').should('have.attr', 'lang', 'en');
  });

  it('keyboard only → the first Tab stop is the skip link and Enter jumps to the main content', () => {
    cy.visit('/en/fridge');
    cy.dataCy('fridge-page').should('be.visible');

    cy.press(Cypress.Keyboard.Keys.TAB);
    cy.focused().should('have.attr', 'data-cy', 'skip-to-content');
    cy.press(Cypress.Keyboard.Keys.ENTER);

    cy.location('hash').should('eq', '#main');
  });
});

describe(`Mobile layout at ${MOBILE[0]} px`, () => {
  beforeEach(() => {
    cy.viewport(...MOBILE);
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: the landing page has no tab bar; app pages have it, replacing the sidebar, and nothing scrolls sideways`, () => {
      cy.visit(`/${lang}`);
      cy.dataCy('landing').should('be.visible');
      cy.dataCy('tabbar').should('not.exist');
      cy.dataCy('public-menu-open').should('be.visible');
      cy.document().then((doc) => {
        expect(doc.documentElement.scrollWidth, 'landing page width').to.be.at.most(MOBILE[0]);
      });

      cy.visit(`/${lang}/fridge`);
      cy.dataCy('tabbar').should('be.visible');
      cy.dataCy('header-nav').should('not.be.visible');
      cy.dataCy('tabbar-more').click();
      cy.dataCy('more-login').should('have.attr', 'href', `/${lang}/login`);
      cy.dataCy('more-dashboard').should('not.exist');
      cy.dataCy('more-sheet-close').click();
      cy.dataCy('more-sheet').should('not.have.attr', 'open');
      cy.dataCy('tabbar-fridge').should('have.attr', 'aria-current', 'page');
      cy.document().then((doc) => {
        expect(doc.documentElement.scrollWidth, 'fridge page width').to.be.at.most(MOBILE[0]);
      });

      cy.dataCy('tabbar-recipes').click();
      cy.location('pathname').should('eq', `/${lang}/recipes`);
    });
  });

  it('on a phone the Add button stays clickable while the suggestion list is open', () => {
    cy.visit('/en/fridge');
    cy.dataCy('tabbar-fridge').click();
    cy.dataCy('fridge-product-input').type(PRODUCTS.egg.en);
    cy.dataCy('fridge-product-listbox').should('be.visible');

    // Cypress clicks the centre of Add: when an option sat over it, the click would pick the option and the field would keep its text.
    cy.dataCy('fridge-add-product').click();
    cy.dataCy('fridge-item').should('have.length', 1);
    cy.dataCy('fridge-item-name').should('contain.text', PRODUCTS.egg.en);
  });

  it('smoke on a phone: tab bar → fridge → three products → recipes → a recipe', () => {
    cy.visit('/en/fridge');
    cy.dataCy('tabbar-fridge').click();

    cy.addProducts('en', THREE_PRODUCTS);
    cy.dataCy('fridge-find').scrollIntoView().click();

    cy.dataCy('results-recipe').should('have.length', 3);
    cy.dataCy('results-recipe-link').first().click();
    cy.dataCy('recipe-page').should('be.visible');
    cy.dataCy('recipe-step').should('have.length.greaterThan', 0);
    cy.dataCy('tabbar').should('be.visible');
  });

  it('six products on a phone → the menu cards fit the screen', () => {
    cy.visitWithFridge('/en/recipes', 'en', SIX_PRODUCTS);

    cy.dataCy('menu-card').should('have.length', 3);
    cy.dataCy('menu-card').each(($card) => {
      expect($card[0]?.getBoundingClientRect().right ?? 0, 'card right edge').to.be.at.most(MOBILE[0]);
    });
    cy.document().then((doc) => {
      expect(doc.documentElement.scrollWidth, 'results page width').to.be.at.most(MOBILE[0]);
    });
  });

  it('the servings stepper and the Save button are reachable by thumb (at least 40 px tall)', () => {
    cy.visit(`/en/recipes/${POTATO_EGG_RECIPE.slug}`);

    cy.dataCy('recipe-servings-increment').invoke('outerHeight').should('be.at.least', 40);
    cy.dataCy('recipe-servings-decrement').invoke('outerHeight').should('be.at.least', 40);
    cy.dataCy('recipe-save').invoke('outerHeight').should('be.at.least', 40);
  });

  it('the plans gate reached by a guest Save fits a phone, and its actions are at least 40 px tall', () => {
    cy.visit(`/en/recipes/${POTATO_EGG_RECIPE.slug}`);

    cy.dataCy('recipe-save').click();
    cy.location('pathname').should('eq', '/en/pro');
    cy.dataCy('pro-gate').should('be.visible').then(($gate) => {
      const box = $gate[0]?.getBoundingClientRect();
      expect(box?.left ?? -1, 'gate left').to.be.at.least(0);
      expect(box?.right ?? 999, 'gate right').to.be.at.most(MOBILE[0]);
    });
    cy.dataCy('pro-signup').invoke('outerHeight').should('be.at.least', 40);
    cy.dataCy('pro-login').invoke('outerHeight').should('be.at.least', 40);
  });

  it('accessibility at 390 px: fridge, results and recipe pass axe', () => {
    cy.visitWithFridge('/en/fridge', 'en', SIX_PRODUCTS);
    cy.dataCy('fridge-item').should('have.length', 6);
    cy.checkPageA11y();

    cy.visitWithFridge('/en/recipes', 'en', SIX_PRODUCTS);
    cy.dataCy('menu-card').should('have.length', 3);
    cy.checkPageA11y();

    cy.visit(`/en/recipes/${POTATO_EGG_RECIPE.slug}`);
    cy.dataCy('recipe-step').should('have.length.greaterThan', 0);
    cy.checkPageA11y();
  });

  it('on desktop the tab bar is not shown', () => {
    cy.viewport(1280, 800);
    cy.visit('/en/fridge');

    cy.dataCy('tabbar').should('not.be.visible');
    cy.dataCy('header-nav').should('be.visible');
  });
});
