/// <reference types="cypress" />
// FridgeSwitcher: hidden or shown by the plan and the fridge count, the two-step switch (the Select only picks, the go
// button switches), aria-disabled (never disabled) while busy, focus back on the Select, no rename or delete for the main
// fridge, and the delete dialog (Cancel focused first). Stubbed network. Owner: qa-test.
import { createElement } from 'react';
import { FridgeSwitcher } from '../../src/features/fridge/FridgeSwitcher';
import { PRO_USER, problemResponse } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { COTTAGE_FRIDGE, fridgesBody, MAIN_FRIDGE, stubFridges } from '../support/fridgeFixtures';
import { t } from '../support/i18n';
import { endSession, mountConnected, USER } from '../support/mountConnected';

afterEach(() => {
  endSession();
});

describe('FridgeSwitcher: when it shows', () => {
  it('a Free account with one fridge and nothing hidden sees no switcher', () => {
    stubFridges(fridgesBody([MAIN_FRIDGE], 'f-main', { extraFridgeLimit: 0 }));
    mountConnected('en', createElement(FridgeSwitcher), { user: USER });
    cy.wait('@getFridges');
    dc('fridge-switcher-wrap').should('not.exist');
  });

  it('a downgraded account with hidden fridges still sees the note, with the plans link', () => {
    stubFridges(fridgesBody([MAIN_FRIDGE], 'f-main', { extraFridgeLimit: 0, hiddenCount: 2 }));
    mountConnected('en', createElement(FridgeSwitcher), { user: USER });
    dc('fridge-hidden-note').should('be.visible').and('contain.text', t('en', 'fridge.hiddenNote', { count: 2 }));
    dc('fridge-hidden-note').find('a').should('have.attr', 'href').and('include', '/en/pro');
  });

  it('a Pro account with only the main fridge sees the switcher and no hidden note', () => {
    stubFridges(fridgesBody([MAIN_FRIDGE], 'f-main'));
    mountConnected('en', createElement(FridgeSwitcher), { user: PRO_USER });
    dc('fridge-switcher').should('be.visible');
    dc('fridge-hidden-note').should('not.exist');
  });
});

describe('FridgeSwitcher: the two-step switch', () => {
  beforeEach(() => {
    stubFridges(fridgesBody([MAIN_FRIDGE, COTTAGE_FRIDGE], 'f-main'));
  });

  it('picking in the Select makes no API call and shows the go button only while the pick differs', () => {
    cy.intercept({ method: 'PUT', pathname: '/api/v1/me/fridges/active' }, { body: fridgesBody([MAIN_FRIDGE, COTTAGE_FRIDGE], 'f-cottage') }).as('setActive');
    mountConnected('en', createElement(FridgeSwitcher), { user: PRO_USER });
    dc('fridge-switcher').should('be.visible');
    dc('fridge-switch-go').should('not.exist');

    dc('fridge-switcher').select('f-cottage');
    dc('fridge-switch-go').should('be.visible').and('contain.text', t('en', 'fridge.switcher.go'));
    cy.get('@setActive.all').should('have.length', 0);

    dc('fridge-switcher').select('f-main');
    dc('fridge-switch-go').should('not.exist');
    cy.get('@setActive.all').should('have.length', 0);
  });

  it('the go button calls PUT active, shows the switched toast, hides itself and returns focus to the Select', () => {
    cy.intercept({ method: 'PUT', pathname: '/api/v1/me/fridges/active' }, { body: fridgesBody([MAIN_FRIDGE, COTTAGE_FRIDGE], 'f-cottage') }).as('setActive');
    mountConnected('en', createElement(FridgeSwitcher), { user: PRO_USER });
    dc('fridge-switcher').select('f-cottage');
    dc('fridge-switch-go').click();

    cy.wait('@setActive').its('request.body').should('deep.equal', { fridgeId: 'f-cottage' });
    dc('fridge-switched-toast').should('be.visible').and('contain.text', t('en', 'fridge.switchedTo', { name: 'Cottage' }));
    dc('fridge-switch-go').should('not.exist');
    dc('fridge-switcher').should('have.focus').and('have.value', 'f-cottage');
  });

  it('while the switch runs the Select and the go button use aria-disabled (never disabled)', () => {
    cy.intercept({ method: 'PUT', pathname: '/api/v1/me/fridges/active' }, (req) => {
      req.reply({ delay: 800, body: fridgesBody([MAIN_FRIDGE, COTTAGE_FRIDGE], 'f-cottage') });
    }).as('setActive');
    mountConnected('en', createElement(FridgeSwitcher), { user: PRO_USER });
    dc('fridge-switcher').select('f-cottage');
    dc('fridge-switch-go').click();

    dc('fridge-switcher').should('have.attr', 'aria-disabled', 'true').and('not.be.disabled');
    dc('fridge-switch-go').should('have.attr', 'aria-disabled', 'true').and('not.be.disabled');
    cy.wait('@setActive');
    dc('fridge-switched-toast').should('be.visible');
    dc('fridge-switcher').should('not.have.attr', 'aria-disabled');
  });

  it('a failed switch shows the error toast and keeps the active fridge', () => {
    cy.intercept({ method: 'PUT', pathname: '/api/v1/me/fridges/active' }, problemResponse(500, 'server-error')).as('setActive');
    mountConnected('en', createElement(FridgeSwitcher), { user: PRO_USER });
    dc('fridge-switcher').select('f-cottage');
    dc('fridge-switch-go').click();
    cy.wait('@setActive');
    dc('fridge-error').should('be.visible');
    dc('fridge-switched-toast').should('not.exist');
  });
});

describe('FridgeSwitcher: rename and delete', () => {
  it('the main fridge has neither a rename nor a delete button', () => {
    stubFridges(fridgesBody([MAIN_FRIDGE, COTTAGE_FRIDGE], 'f-main'));
    mountConnected('en', createElement(FridgeSwitcher), { user: PRO_USER });
    dc('fridge-switcher').should('be.visible');
    dc('fridge-rename').should('not.exist');
    dc('fridge-delete').should('not.exist');
  });

  it('an extra fridge has both, and rename opens the name dialog', () => {
    stubFridges(fridgesBody([MAIN_FRIDGE, COTTAGE_FRIDGE], 'f-cottage'));
    mountConnected('en', createElement(FridgeSwitcher), { user: PRO_USER });
    dc('fridge-rename').should('be.visible').and('have.attr', 'aria-label', t('en', 'fridge.switcher.rename', { name: 'Cottage' }));
    dc('fridge-delete').should('be.visible');
    dc('fridge-rename').click();
    dc('fridge-save-dialog').should('be.visible');
    dc('fridge-save-name').should('have.value', 'Cottage');
  });

  it('delete: Cancel is focused first and deletes nothing; confirm calls DELETE and shows the deleted toast', () => {
    const holder = stubFridges(fridgesBody([MAIN_FRIDGE, COTTAGE_FRIDGE], 'f-cottage'));
    cy.intercept({ method: 'DELETE', pathname: '/api/v1/me/fridges/f-cottage' }, (req) => {
      holder.body = fridgesBody([MAIN_FRIDGE], 'f-main');
      req.reply({ statusCode: 204 });
    }).as('remove');
    mountConnected('en', createElement(FridgeSwitcher), { user: PRO_USER });

    dc('fridge-delete').click();
    dc('fridge-delete-dialog').should('be.visible');
    dc('fridge-delete-cancel').should('have.focus');
    dc('fridge-delete-cancel').click();
    dc('fridge-delete-dialog').should('not.be.visible');
    cy.get('@remove.all').should('have.length', 0);

    dc('fridge-delete').click();
    dc('fridge-delete-confirm').click();
    cy.wait('@remove');
    dc('fridge-deleted-toast').should('be.visible').and('contain.text', t('en', 'fridge.deleted', { name: 'Cottage' }));
    dc('fridge-delete').should('not.exist');
  });
});
