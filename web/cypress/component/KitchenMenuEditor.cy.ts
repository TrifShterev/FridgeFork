/// <reference types="cypress" />
// The custom menu editor (MenuEditorModal): a name is required, at least one dish is required (both shown on submit
// with the bundle's messages in each language), the field keeps its error until it is fixed, and the editor opens empty
// for a new menu. The dish picker reads the dashboard, which is stubbed. Owner: qa-test.
import { createElement } from 'react';
import { MenuEditorModal } from '../../src/features/kitchen/menus/MenuEditorModal';
import { PRO_USER } from '../support/accountFixtures';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, EMPTY_DASHBOARD, mountConnected } from '../support/mountConnected';

function mountEditor(lang: Lang) {
  return mountConnected(lang, createElement(MenuEditorModal, { onClose: () => undefined }), {
    user: PRO_USER,
    dashboard: EMPTY_DASHBOARD,
  });
}

afterEach(() => {
  endSession();
});

describe('Menu editor: a new menu', () => {
  it('opens with an empty name and no dishes, and says a dish is needed', () => {
    mountEditor('en');

    cy.get('[data-cy="kitchen-menu-editor"]').should('be.visible');
    cy.get('[data-cy="kitchen-menu-editor-name"]').should('have.value', '');
    cy.get('[data-cy="kitchen-menu-editor-empty"]').should('be.visible');
    cy.get('[data-cy="kitchen-menu-editor-items"]').should('not.exist');
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: saving without a name shows the name message and no request is sent`, () => {
      cy.intercept('POST', '/api/v1/me/menus').as('createMenu');
      mountEditor(lang);

      cy.get('[data-cy="kitchen-menu-editor-save"]').click();

      cy.get('[data-cy="kitchen-menu-editor"]').should('contain.text', t(lang, 'kitchen.menuEditor.nameRequired'));
      cy.get('@createMenu.all').should('have.length', 0);
    });
  });

  it('saving with a name but no dish shows the dish message', () => {
    cy.intercept('POST', '/api/v1/me/menus').as('createMenu');
    mountEditor('en');

    cy.get('[data-cy="kitchen-menu-editor-name"]').type('Sunday lunch');
    cy.get('[data-cy="kitchen-menu-editor-save"]').click();

    cy.get('[data-cy="kitchen-menu-editor"]').should('contain.text', t('en', 'kitchen.menuEditor.itemsRequired'));
    cy.get('@createMenu.all').should('have.length', 0);
  });

  it('a name of only spaces counts as no name', () => {
    cy.intercept('POST', '/api/v1/me/menus').as('createMenu');
    mountEditor('en');

    cy.get('[data-cy="kitchen-menu-editor-name"]').type('     ');
    cy.get('[data-cy="kitchen-menu-editor-save"]').click();

    cy.get('[data-cy="kitchen-menu-editor"]').should('contain.text', t('en', 'kitchen.menuEditor.nameRequired'));
    cy.get('@createMenu.all').should('have.length', 0);
  });
});

describe('Menu editor: the name limit', () => {
  it('a name longer than 80 characters is not accepted by the field', () => {
    mountEditor('en');

    cy.get('[data-cy="kitchen-menu-editor-name"]').invoke('attr', 'maxlength').should('eq', '80');
  });
});
