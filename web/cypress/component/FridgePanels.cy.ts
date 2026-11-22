// The Kitchen fridge pieces: ExpiryEditor chips (the wording is spelled out, never colour alone), the FridgeItemsView stepper and
// phone cap, ReadyPanel (2, 3 and 6 products) and UseFirstPanel (guest, no dates, with dates). Owner: qa-test.
import { createElement } from 'react';
import type { ProductCategory } from '../../src/api/generated/model/productCategory';
import { Unit } from '../../src/api/generated/model/unit';
import { ExpiryEditor } from '../../src/features/fridge/ExpiryEditor';
import { FridgeItemsView } from '../../src/features/fridge/FridgeItemsView';
import { ReadyPanel } from '../../src/features/fridge/ReadyPanel';
import { UseFirstPanel } from '../../src/features/fridge/UseFirstPanel';
import { addProduct, clearFridge, type FridgeItem } from '../../src/features/fridge/fridgeStore';
import { formatIsoDate, toIsoDate } from '../../src/lib/dates';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountApp } from '../support/mountApp';
import { endSession, mountConnected, USER } from '../support/mountConnected';

/** Today plus `days`, as yyyy-MM-dd in local time (the app's own calendar). */
function inDays(days: number): string {
  const date = new Date();
  date.setDate(date.getDate() + days);
  return toIsoDate(date);
}

function product(n: number, category: ProductCategory = 'vegetables') {
  return { id: `p-${n}`, name: `Product ${n}`, category, isPantryStaple: false, matchedSynonym: null };
}

function item(n: number, patch: Partial<FridgeItem> = {}): FridgeItem {
  return { productId: `p-${n}`, name: `Product ${n}`, category: 'vegetables', isPantryStaple: false, ...patch };
}

afterEach(() => {
  endSession();
});

describe('ExpiryEditor chips', () => {
  function mountExpiry(lang: Lang, expiresOn: string | undefined) {
    // The editor toasts when a save fails, so it needs the ToastProvider of the connected mount.
    mountConnected(lang, createElement(ExpiryEditor, { name: 'Milk', lang, expiresOn, onChange: () => Promise.resolve() }));
  }

  it('no date offers "Add expiry date" as a plain link, with no clock', () => {
    mountExpiry('en', undefined);

    dc('fridge-expiry-toggle').should('have.text', t('en', 'fridge.expiry.add')).find('svg').should('not.exist');
  });

  it('today and tomorrow are spelled out and carry a clock icon', () => {
    mountExpiry('en', inDays(0));
    dc('fridge-expiry-toggle').should('contain.text', t('en', 'fridge.expiry.today')).find('svg').should('have.length', 1);

    mountExpiry('en', inDays(1));
    dc('fridge-expiry-toggle').should('contain.text', t('en', 'fridge.expiry.tomorrow')).find('svg').should('have.length', 1);
  });

  it('a past date says "Expired {date}"', () => {
    mountExpiry('en', inDays(-3));

    dc('fridge-expiry-toggle').should('contain.text', t('en', 'fridge.expiry.expired', { date: formatIsoDate('en', inDays(-3)) }));
  });

  it('a date within a week and a later date both say "Expires {date}", the near one with the clock', () => {
    mountExpiry('en', inDays(5));
    dc('fridge-expiry-toggle').should('contain.text', t('en', 'fridge.expiry.expires', { date: formatIsoDate('en', inDays(5)) })).find('svg').should('have.length', 1);

    mountExpiry('en', inDays(40));
    dc('fridge-expiry-toggle').should('contain.text', t('en', 'fridge.expiry.expires', { date: formatIsoDate('en', inDays(40)) })).find('svg').should('not.exist');
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: the accessible name carries the item name`, () => {
      mountExpiry(lang, inDays(1));

      dc('fridge-expiry-toggle').should('have.attr', 'aria-label', `${t(lang, 'fridge.expiry.tomorrow')}: Milk`);
    });
  });
});

describe('FridgeItemsView', () => {
  it('pieces step by 1, grams and millilitres by 50', () => {
    const onStep = cy.stub().as('step').resolves(undefined);
    mountApp(
      'en',
      createElement(FridgeItemsView, {
        items: [
          item(1, { name: 'Eggs', quantity: { unit: Unit.piece, amount: 6 } }),
          item(2, { name: 'Flour', quantity: { unit: Unit.gram, amount: 500 } }),
          item(3, { name: 'Milk', quantity: { unit: Unit.millilitre, amount: 1000 } }),
        ],
        onRemove: () => undefined,
        onStepQuantity: onStep,
      }),
    );

    dc('fridge-item-stepper').should('have.length', 3);
    cy.get('[data-cy="fridge-item"]').eq(0).find('[data-cy="fridge-item-stepper-increment"]').click();
    cy.get('@step').should('have.been.calledWithMatch', Cypress.sinon.match({ productId: 'p-1' }), { unit: 'piece', amount: 7 });
    cy.get('[data-cy="fridge-item"]').eq(1).find('[data-cy="fridge-item-stepper-increment"]').click();
    cy.get('@step').should('have.been.calledWithMatch', Cypress.sinon.match({ productId: 'p-2' }), { unit: 'gram', amount: 550 });
    cy.get('[data-cy="fridge-item"]').eq(2).find('[data-cy="fridge-item-stepper-decrement"]').click();
    cy.get('@step').should('have.been.calledWithMatch', Cypress.sinon.match({ productId: 'p-3' }), { unit: 'millilitre', amount: 950 });
  });

  it('the stepper group and its buttons are named after the product', () => {
    mountApp(
      'en',
      createElement(FridgeItemsView, {
        items: [item(1, { name: 'Eggs', quantity: { unit: Unit.piece, amount: 6 } })],
        onRemove: () => undefined,
        onStepQuantity: () => Promise.resolve(),
      }),
    );

    dc('fridge-item-stepper').should('have.attr', 'role', 'group').and('have.attr', 'aria-label', t('en', 'fridge.stepper.group', { name: 'Eggs' }));
    dc('fridge-item-stepper-decrement').should('have.attr', 'aria-label', t('en', 'fridge.stepper.less', { name: 'Eggs' }));
    dc('fridge-item-stepper-increment').should('have.attr', 'aria-label', t('en', 'fridge.stepper.more', { name: 'Eggs' }));
  });

  it('a range, a spoon or "to taste" has no stepper, and no stepper without onStepQuantity', () => {
    mountApp(
      'en',
      createElement(FridgeItemsView, {
        items: [
          item(1, { name: 'Salt', quantity: { unit: Unit.toTaste } }),
          item(2, { name: 'Rice', quantity: { unit: Unit.gram, amount: 100, amountMax: 200 } }),
        ],
        onRemove: () => undefined,
        onStepQuantity: () => Promise.resolve(),
      }),
    );
    dc('fridge-item-stepper').should('not.exist');

    mountApp(
      'en',
      createElement(FridgeItemsView, { items: [item(1, { quantity: { unit: Unit.piece, amount: 2 } })], onRemove: () => undefined }),
    );
    dc('fridge-item-stepper').should('not.exist');
    dc('fridge-item-amount').should('exist');
  });

  it('the phone cap hides the rows after the fifth and the "+ N more" button reveals them', () => {
    cy.viewport(390, 844);
    mountApp(
      'en',
      createElement(FridgeItemsView, { items: [1, 2, 3, 4, 5, 6, 7].map((n) => item(n)), onRemove: () => undefined, capOnPhone: true }),
    );

    dc('fridge-item').should('have.length', 7);
    dc('fridge-item').eq(4).should('be.visible');
    dc('fridge-item').eq(5).should('not.be.visible');
    dc('fridge-item').eq(6).should('not.be.visible');
    dc('fridge-more').should('have.text', t('en', 'fridge.moreProducts', { count: 2 })).and('have.attr', 'aria-expanded', 'false');

    dc('fridge-more').click();

    dc('fridge-item').eq(6).should('be.visible');
    dc('fridge-more').should('have.text', t('en', 'fridge.fewerProducts')).and('have.attr', 'aria-expanded', 'true');
    dc('fridge-more').click();
    dc('fridge-item').eq(6).should('not.be.visible');
  });

  it('at the cap or below there is no "+ N more" button; without capOnPhone there never is', () => {
    cy.viewport(390, 844);
    mountApp('en', createElement(FridgeItemsView, { items: [1, 2, 3, 4, 5].map((n) => item(n)), onRemove: () => undefined, capOnPhone: true }));
    dc('fridge-more').should('not.exist');

    mountApp('en', createElement(FridgeItemsView, { items: [1, 2, 3, 4, 5, 6, 7].map((n) => item(n)), onRemove: () => undefined }));
    dc('fridge-more').should('not.exist');
    dc('fridge-item').eq(6).should('be.visible');
  });

  it('on a desktop every row shows even with the cap on', () => {
    cy.viewport(1280, 900);
    mountApp('en', createElement(FridgeItemsView, { items: [1, 2, 3, 4, 5, 6, 7].map((n) => item(n)), onRemove: () => undefined, capOnPhone: true }));

    dc('fridge-item').eq(6).should('be.visible');
    dc('fridge-more').should('not.be.visible');
  });
});

describe('ReadyPanel', () => {
  function mountReady(count: number, lang: Lang = 'en') {
    cy.then(() => {
      clearFridge();
      for (let n = 1; n <= count; n += 1) addProduct(product(n));
    });
    mountApp(lang, createElement(ReadyPanel));
  }

  after(() => {
    clearFridge();
  });

  it('2 products: neither gate is ready, the hints count what is missing, and Find is off with its reason', () => {
    mountReady(2);

    dc('fridge-gate-recipes-hint').should('have.text', t('en', 'fridge.ready.more', { count: 1 }));
    dc('fridge-gate-menus-hint').should('have.text', t('en', 'fridge.ready.more', { count: 4 }));
    dc('fridge-find').should('have.attr', 'aria-disabled', 'true').and('match', 'button');
    dc('fridge-find-reason').should('contain.text', t('en', 'fridge.findNeedsMore', { count: 1 }));
    dc('fridge-find').invoke('attr', 'aria-describedby').then((id) => {
      cy.get(`[id="${id}"]`).should('exist');
    });
  });

  it('no products: the reason asks for at least 3', () => {
    mountReady(0);

    dc('fridge-find-reason').should('have.text', t('en', 'fridge.findNeedsProducts', { min: 3 }));
  });

  it('3 products: recipes are ready, menus still need 3 more, and Find is a link to the suggestions', () => {
    mountReady(3);

    dc('fridge-gate-recipes-hint').should('have.text', t('en', 'fridge.ready.ready'));
    dc('fridge-gate-menus-hint').should('have.text', t('en', 'fridge.ready.more', { count: 3 }));
    dc('fridge-find').should('match', 'a').and('have.attr', 'href', '/en/recipes');
    dc('fridge-find-reason').should('not.exist');
  });

  it('6 products: both gates are ready', () => {
    mountReady(6);

    dc('fridge-gate-recipes-hint').should('have.text', t('en', 'fridge.ready.ready'));
    dc('fridge-gate-menus-hint').should('have.text', t('en', 'fridge.ready.ready'));
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: the gate labels carry the product minimums`, () => {
      mountReady(2, lang);

      dc('fridge-gate-recipes').should('contain.text', t(lang, 'fridge.ready.recipes', { count: 3 }));
      dc('fridge-gate-menus').should('contain.text', t(lang, 'fridge.ready.menus', { count: 6 }));
    });
  });
});

describe('UseFirstPanel', () => {
  function stubFridge(items: unknown[]) {
    cy.intercept({ method: 'GET', pathname: '/api/v1/me/fridge' }, { body: { items, maxItems: 100 } }).as('getFridge');
  }

  function accountItem(n: number, expiresOn: string | null) {
    return {
      productId: `p-${n}`,
      name: `Product ${n}`,
      category: 'vegetables',
      isPantryStaple: false,
      quantity: null,
      expiresOn,
      source: 'manual',
      addedAt: '2026-11-01T00:00:00Z',
    };
  }

  it('a guest is told expiry dates need an account', () => {
    cy.then(() => {
      clearFridge();
    });
    mountApp('en', createElement(UseFirstPanel));

    dc('fridge-use-first-empty').should('have.text', t('en', 'fridge.useFirst.guest'));
    dc('fridge-use-first-item').should('not.exist');
  });

  it('an account with no dates is asked to add some', () => {
    stubFridge([accountItem(1, null), accountItem(2, null)]);
    mountConnected('en', createElement(UseFirstPanel), { user: USER });

    cy.wait('@getFridge');
    dc('fridge-use-first-empty').should('have.text', t('en', 'fridge.useFirst.empty'));
  });

  it('with dates it lists the three soonest, in date order, with spelled-out relative dates', () => {
    stubFridge([accountItem(1, inDays(30)), accountItem(2, inDays(1)), accountItem(3, inDays(-2)), accountItem(4, inDays(0)), accountItem(5, null)]);
    mountConnected('en', createElement(UseFirstPanel), { user: USER });

    cy.wait('@getFridge');
    dc('fridge-use-first-item').should('have.length', 3);
    dc('fridge-use-first-item').eq(0).should('contain.text', 'Product 3').and('contain.text', t('en', 'fridge.useFirst.expired'));
    dc('fridge-use-first-item').eq(1).should('contain.text', 'Product 4').and('contain.text', t('en', 'fridge.useFirst.today'));
    dc('fridge-use-first-item').eq(2).should('contain.text', 'Product 2').and('contain.text', t('en', 'fridge.useFirst.tomorrow'));
    dc('fridge-use-first').should('not.contain.text', 'Product 1');
  });

  it('a date beyond a week shows the day and month; one within a week the weekday', () => {
    stubFridge([accountItem(1, inDays(4)), accountItem(2, inDays(20))]);
    mountConnected('en', createElement(UseFirstPanel), { user: USER });

    cy.wait('@getFridge');
    const near = new Intl.DateTimeFormat('en', { weekday: 'short' }).format(new Date(`${inDays(4)}T00:00:00`));
    const far = new Intl.DateTimeFormat('en', { day: 'numeric', month: 'short' }).format(new Date(`${inDays(20)}T00:00:00`));
    dc('fridge-use-first-item').eq(0).should('contain.text', near);
    dc('fridge-use-first-item').eq(1).should('contain.text', far);
  });
});
