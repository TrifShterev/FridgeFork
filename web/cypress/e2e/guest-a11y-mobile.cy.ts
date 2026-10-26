// Accessibility (axe: serious and critical violations fail) and the 390 px mobile layout for the guest screens.
import { POTATO_EGG_RECIPE, SIX_PRODUCTS, THREE_PRODUCTS } from '../support/e2eData';
import { LANGS, t } from '../support/i18n';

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

  // DEFECT (frontend), reported in the Wave 2.3 handoff: the short language links are named "English" / "Български" /
  // "Suomi" but read "EN" / "BG" / "FI", so a voice-control user saying "click EN" fails (WCAG 2.5.3). Fix: drop the
  // aria-label (the `lang` attribute and the visible code are enough) or start it with the visible text.
  // Un-skip when fixed and remove the rule from KNOWN_AXE_DEFECTS in support/commands.ts.
  it.skip('DEFECT label-content-name-mismatch: the header language links name matches their visible text', () => {
    cy.visit('/en');
    cy.injectAxe();
    cy.checkA11y('[data-cy="header-lang"]', { runOnly: ['label-content-name-mismatch'] });
  });

  it('the Log in to save modal passes axe and its controls are reachable by keyboard', () => {
    cy.visit(`/en/recipes/${POTATO_EGG_RECIPE.slug}`);
    cy.dataCy('recipe-save').click();
    cy.dataCy('save-gate').should('be.visible');

    cy.checkPageA11y('[data-cy="save-gate"]');
    // Focus moved into the dialog, and Tab walks its controls (the native <dialog> hides the page behind it).
    cy.focused().closest('[data-cy="save-gate"]').should('exist');
    for (let press = 0; press < 3; press += 1) {
      cy.press(Cypress.Keyboard.Keys.TAB);
      cy.focused().closest('[data-cy="save-gate"]').should('exist');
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
    it(`/${lang}: the bottom tab bar replaces the header navigation, and the pages do not scroll sideways`, () => {
      cy.visit(`/${lang}`);

      cy.dataCy('tabbar').should('be.visible');
      cy.dataCy('header-nav').should('not.be.visible');
      cy.dataCy('tabbar-home').should('have.attr', 'aria-current', 'page');
      cy.dataCy('tabbar-saved').should('have.attr', 'href', `/${lang}/login`);
      cy.document().then((doc) => {
        expect(doc.documentElement.scrollWidth, 'landing page width').to.be.at.most(MOBILE[0]);
      });

      cy.dataCy('tabbar-fridge').click();
      cy.location('pathname').should('eq', `/${lang}/fridge`);
      cy.dataCy('tabbar-fridge').should('have.attr', 'aria-current', 'page');
      cy.document().then((doc) => {
        expect(doc.documentElement.scrollWidth, 'fridge page width').to.be.at.most(MOBILE[0]);
      });

      cy.dataCy('tabbar-recipes').click();
      cy.location('pathname').should('eq', `/${lang}/recipes`);
    });
  });

  it('smoke on a phone: tab bar → fridge → three products → recipes → a recipe', () => {
    cy.visit('/en');
    cy.dataCy('tabbar-fridge').click();

    cy.addProducts('en', THREE_PRODUCTS);
    cy.dataCy('fridge-find').scrollIntoView().click();

    cy.dataCy('results-recipe').should('have.length', 3);
    cy.dataCy('results-recipe-view').first().click();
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

  it('the Log in to save modal fits a phone and can be dismissed', () => {
    cy.visit(`/en/recipes/${POTATO_EGG_RECIPE.slug}`);

    cy.dataCy('recipe-save').click();
    cy.dataCy('save-gate').should('be.visible').then(($dialog) => {
      const box = $dialog[0]?.getBoundingClientRect();
      expect(box?.left ?? -1, 'dialog left').to.be.at.least(0);
      expect(box?.right ?? 999, 'dialog right').to.be.at.most(MOBILE[0]);
    });
    cy.dataCy('save-gate-dismiss').click();
    cy.dataCy('save-gate').should('not.be.visible');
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
    cy.visit('/en');

    cy.dataCy('tabbar').should('not.be.visible');
    cy.dataCy('header-nav').should('be.visible');
    cy.dataCy('landing-cta').should('contain.text', t('en', 'landing.cta'));
  });
});
