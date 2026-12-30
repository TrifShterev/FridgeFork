// Custom commands shared by the E2E specs. Owner: qa-test.
import { PRODUCTS, type ProductKey } from './e2eData';
import { typeStable } from './typeStable';
import type { Lang } from './i18n';

/** The localStorage entry of the guest fridge (web/src/features/fridge/fridgeStore.ts): schema-versioned envelope. */
const FRIDGE_STORAGE_KEY = 'ff.fridge';
const FRIDGE_SCHEMA_VERSION = 1;

interface ApiProduct {
  id: string;
  name: string;
  category: string;
  isPantryStaple: boolean;
}

declare global {
  // eslint-disable-next-line @typescript-eslint/no-namespace -- Cypress's documented way to type custom commands
  namespace Cypress {
    interface Chainable {
      /** Selects by `data-cy` (kebab-case, e.g. `fridge-add-product`). */
      dataCy(name: string, options?: Partial<Loggable & Timeoutable & Withinable & Shadow>): Chainable<JQuery<HTMLElement>>;

      /**
       * Adds the products through the UI (type the name, press Add) and waits for each to appear in the fridge panel.
       * `alreadyInFridge` is the number of products the fridge holds before the first one.
       */
      addProducts(lang: Lang, keys: readonly ProductKey[], alreadyInFridge?: number): Chainable<void>;

      /**
       * Visits `path` with the guest fridge already holding `keys`. The ids come from the API (never hard-coded), the
       * entry is written into localStorage before the app starts, like a returning guest.
       */
      visitWithFridge(path: string, lang: Lang, keys: readonly ProductKey[]): Chainable<void>;

      /** Runs axe on the page (or `context`) and fails on serious and critical violations. */
      checkPageA11y(context?: string): Chainable<void>;

      /**
       * Picks `lang` in the header language dropdown: opens the toggle (`header-lang-toggle`) if it is closed, then
       * clicks the link `header-lang-<lang>`. The navigation keeps the page, its query and its hash.
       */
      switchLanguage(lang: Lang): Chainable<void>;

      /** Signs out: opens the avatar menu (`header-avatar`) and clicks `header-logout`. */
      logOut(): Chainable<void>;

      /** Opens My Kitchen (`/dashboard`) from the sidebar: the Kitchen link goes to Kitchen Home, whose Kitchen card links on. */
      openKitchen(): Chainable<void>;
    }
  }
}

Cypress.Commands.add('dataCy', (name, options) => cy.get(`[data-cy="${name}"]`, options));

Cypress.Commands.add('addProducts', (lang, keys, alreadyInFridge = 0) => {
  keys.forEach((key, index) => {
    const name = PRODUCTS[key][lang];
    // The previous add empties the field when it settles; typing before that loses the text, and so does a re-render under the keystrokes.
    typeStable('[data-cy="fridge-product-input"]', name);
    cy.dataCy('fridge-add-product').click();
    cy.dataCy('fridge-item').should('have.length', alreadyInFridge + index + 1);
    cy.dataCy('fridge-item-name').should('contain.text', name);
    cy.dataCy('fridge-product-input').should('have.value', '');
  });
});

Cypress.Commands.add('visitWithFridge', (path, lang, keys) => {
  const found: ApiProduct[] = [];
  keys.forEach((key) => {
    const name = PRODUCTS[key][lang];
    cy.request<{ items: ApiProduct[] }>({ url: '/api/v1/products', qs: { search: name, lang, limit: 8 } }).then((response) => {
      const exact = response.body.items.find((item) => item.name.toLowerCase() === name.toLowerCase());
      expect(exact, `seeded product "${name}" in ${lang}`).to.exist;
      found.push(exact as ApiProduct);
    });
  });

  cy.then(() => {
    const items = found.map((product) => ({
      productId: product.id,
      name: product.name,
      category: product.category,
      isPantryStaple: product.isPantryStaple,
    }));
    const envelope = { v: FRIDGE_SCHEMA_VERSION, data: { clientId: 'e2e-client', items } };
    cy.visit(path, {
      onBeforeLoad(win) {
        win.localStorage.setItem(FRIDGE_STORAGE_KEY, JSON.stringify(envelope));
      },
    });
  });
});

/** A finite animation or transition that is running or waiting to start. Endless ones (skeletons, spinners) are not counted. */
function isFiniteAndActive(animation: Animation): boolean {
  if (animation.playState !== 'running' && !animation.pending) return false;
  const timing = animation.effect?.getComputedTiming();
  return timing !== undefined && Number.isFinite(timing.endTime);
}

function nameOf(animation: Animation): string {
  return (animation as CSSAnimation).animationName || `transition of ${(animation as CSSTransition).transitionProperty ?? 'a property'}`;
}

Cypress.Commands.add('checkPageA11y', (context) => {
  // axe reads the colours that are on screen now: a fade still running (a dialog starts at opacity 0) can fail a contrast rule
  // that holds once it has settled. Retry until no finite animation or transition is left, without freezing or changing styles.
  cy.document({ log: false }).should((doc) => {
    expect(doc.getAnimations().filter(isFiniteAndActive).map(nameOf), 'finite animations still running').to.deep.equal([]);
  });
  cy.injectAxe();
  cy.checkA11y(context ?? undefined, { includedImpacts: ['serious', 'critical'] }, (violations) => {
    // One readable line per violation in the terminal; the assertion then fails with axe's own message.
    cy.task(
      'log',
      violations.map((v) => `${v.impact ?? '?'} ${v.id}: ${v.help} (${v.nodes.length} nodes) ${v.nodes.map((n) => n.target.join(' ')).join(' | ')}`),
      { log: false },
    );
  });
});

Cypress.Commands.add('switchLanguage', (lang) => {
  cy.dataCy('header-lang-toggle').then(($toggle) => {
    if ($toggle.attr('aria-expanded') !== 'true') cy.wrap($toggle).click();
  });
  cy.dataCy('header-lang-toggle').should('have.attr', 'aria-expanded', 'true');
  cy.dataCy(`header-lang-${lang}`).click();
});

Cypress.Commands.add('logOut', () => {
  // A sign-in shows the avatar before the login page has navigated away: a menu opened meanwhile is closed by that navigation.
  // Wait for the login route to be left, and for the page that follows to finish loading.
  cy.location('pathname').should('not.match', /\/(login|signup)(\/|$)/);
  cy.get('[data-cy$="-loading"], [data-cy$="-skeleton"]', { timeout: 20000 }).should('not.exist');
  cy.dataCy('header-avatar').click();
  cy.dataCy('header-logout').click();
});

Cypress.Commands.add('openKitchen', () => {
  cy.dataCy('header-nav-dashboard').click();
  cy.dataCy('home-card-kitchen-link').click();
  cy.dataCy('dashboard-page').should('be.visible');
});

export {};
