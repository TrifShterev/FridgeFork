/// <reference types="cypress" />
// My Kitchen shopping list show/hide: expanded by default, a "Hide list / Show list" disclosure, a "Shopping list - N to
// buy" summary while collapsed, the choice kept in localStorage (ff.kitchen.shoppingListCollapsed.v1), a #shopping-list
// deep link that opens it without overwriting the stored choice, and a blocked localStorage. Other ShoppingListView hosts
// have an always-visible `shopping-list-body`. Stubbed network. Owner: qa-test.
import { createElement } from 'react';
import { DashboardPage } from '../../src/features/dashboard/DashboardPage';
import { ShoppingList } from '../../src/features/shoppingList/ShoppingList';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected, USER } from '../support/mountConnected';
import { BUTTER, MILK, OLIVES, TOMATO, listOf } from '../support/shoppingListFixtures';

const KEY = 'ff.kitchen.shoppingListCollapsed.v1';
// BUTTER is bought: 3 of 4 products are still to buy.
const LIST = listOf([MILK, BUTTER, TOMATO, OLIVES]);

function mountKitchen(lang: Lang = 'en', hash = '') {
  mountConnected(lang, createElement(DashboardPage), {
    user: USER,
    list: LIST,
    route: { path: '/:lang/dashboard', entry: `/${lang}/dashboard${hash}` },
  });
  dc('dashboard-list-collapse').should('exist');
}

// The body is display: contents (no box of its own), so openness is read from the hidden attribute and from its products.
function bodyOpen(name: string) {
  dc(name).should('not.have.attr', 'hidden');
  dc(name).find('[data-cy="shopping-list-item"]').first().should('be.visible');
}

function bodyHidden() {
  dc('dashboard-list-body').should('have.attr', 'hidden');
  dc('dashboard-list-body').should('have.css', 'display', 'none');
  dc('dashboard-list-body').find('[data-cy="shopping-list-item"]').first().should('not.be.visible');
}

beforeEach(() => {
  cy.window().then((win) => win.localStorage.removeItem(KEY));
});
afterEach(endSession);

describe('Dashboard shopping list: show and hide', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: expanded by default; the toggle collapses it and shows the summary, then reopens it`, () => {
      mountKitchen(lang);

      dc('dashboard-list-collapse')
        .should('have.attr', 'aria-expanded', 'true')
        .and('contain.text', t(lang, 'shoppingList.collapseHide'));
      bodyOpen('dashboard-list-body');
      dc('dashboard-list-collapsed-summary').should('not.exist');

      dc('dashboard-list-collapse').click();

      dc('dashboard-list-collapse')
        .should('have.attr', 'aria-expanded', 'false')
        .and('contain.text', t(lang, 'shoppingList.collapseShow'));
      bodyHidden();
      dc('dashboard-list-collapsed-summary').should('have.text', t(lang, 'shoppingList.collapsedSummary', { count: 3 }));
      cy.window().then((win) => expect(win.localStorage.getItem(KEY)).to.eq('1'));

      dc('dashboard-list-collapse').click();

      bodyOpen('dashboard-list-body');
      dc('dashboard-list-collapsed-summary').should('not.exist');
      cy.window().then((win) => expect(win.localStorage.getItem(KEY)).to.eq(null));
    });
  });

  it('aria-controls points at the body', () => {
    mountKitchen();

    dc('dashboard-list-collapse')
      .invoke('attr', 'aria-controls')
      .then((id) => {
        expect(id).to.be.a('string').and.not.be.empty;
        dc('dashboard-list-body').should('have.attr', 'id', id);
      });
  });

  // Enter and Space come from the browser for a native button. Cypress cannot press them on a button in headless Electron
  // (tested: neither type('{enter}') nor cy.press(Enter) fires a click there), so the test pins what makes them work.
  it('keyboard: the toggle is a native, focusable button that is not removed from the tab order', () => {
    mountKitchen();

    dc('dashboard-list-collapse')
      .should('match', 'button')
      .and('have.attr', 'type', 'button')
      .and('not.be.disabled')
      .and('not.have.attr', 'tabindex', '-1');
    dc('dashboard-list-collapse').focus().should('have.focus');
    dc('dashboard-list-collapse').click().should('have.focus');
  });

  it('a stored collapsed choice is restored on the next visit', () => {
    cy.window().then((win) => win.localStorage.setItem(KEY, '1'));
    mountKitchen();

    dc('dashboard-list-collapse').should('have.attr', 'aria-expanded', 'false');
    bodyHidden();
  });

  it('#shopping-list forces it open and leaves the stored choice alone', () => {
    cy.window().then((win) => win.localStorage.setItem(KEY, '1'));
    mountKitchen('en', '#shopping-list');

    dc('dashboard-list-collapse').should('have.attr', 'aria-expanded', 'true');
    bodyOpen('dashboard-list-body');
    cy.window().then((win) => expect(win.localStorage.getItem(KEY)).to.eq('1'));
  });

  it('#shopping-list: the toggle works at once with the hash still present, and only the clicks reach storage', () => {
    cy.window().then((win) => win.localStorage.setItem(KEY, '1'));
    mountKitchen('en', '#shopping-list');

    dc('dashboard-list-collapse').should('have.attr', 'aria-expanded', 'true');
    bodyOpen('dashboard-list-body');
    cy.window().then((win) => expect(win.localStorage.getItem(KEY), 'arrival alone').to.eq('1'));

    dc('dashboard-list-collapse').click().should('have.focus');
    dc('dashboard-list-collapse').should('have.attr', 'aria-expanded', 'false');
    bodyHidden();
    dc('dashboard-list-collapsed-summary').should('have.text', t('en', 'shoppingList.collapsedSummary', { count: 3 }));
    cy.window().then((win) => expect(win.localStorage.getItem(KEY), 'after first click').to.eq('1'));

    dc('dashboard-list-collapse').click().should('have.focus');
    dc('dashboard-list-collapse').should('have.attr', 'aria-expanded', 'true');
    bodyOpen('dashboard-list-body');
    cy.window().then((win) => expect(win.localStorage.getItem(KEY), 'after second click').to.eq(null));
  });

  it('#shopping-list with nothing stored: arrival writes nothing', () => {
    mountKitchen('en', '#shopping-list');

    bodyOpen('dashboard-list-body');
    cy.window().then((win) => expect(win.localStorage.getItem(KEY)).to.eq(null));
  });

  it('works with localStorage blocked: it expands, toggles for the session, and nothing throws', () => {
    cy.window().then((win) => {
      cy.stub(win.Storage.prototype, 'getItem').throws(new Error('blocked'));
      cy.stub(win.Storage.prototype, 'setItem').throws(new Error('blocked'));
      cy.stub(win.Storage.prototype, 'removeItem').throws(new Error('blocked'));
    });
    mountKitchen();

    bodyOpen('dashboard-list-body');
    dc('dashboard-list-collapse').click();
    dc('dashboard-list-collapse').should('have.attr', 'aria-expanded', 'false');
    dc('dashboard-list-collapsed-summary').should('be.visible');
    dc('dashboard-list-collapse').click();
    bodyOpen('dashboard-list-body');
  });
});

describe('Other shopping list hosts', () => {
  it('have no toggle and an always-visible shopping-list-body', () => {
    mountConnected('en', createElement(ShoppingList, { variant: 'card' }), { list: LIST });

    bodyOpen('shopping-list-body');
    dc('dashboard-list-collapse').should('not.exist');
    dc('dashboard-list-body').should('not.exist');
  });
});
