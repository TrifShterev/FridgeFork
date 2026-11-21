/// <reference types="cypress" />
// FridgeNameDialog: create (success toast with "Switch to it"), name taken (inline error), the limit toast, the upsell on 403,
// the required error, and rename (renamed toast). Stubbed network and a stubbed save gate. Owner: qa-test.
import { createElement } from 'react';
import { FridgeNameDialog } from '../../src/features/fridge/FridgeNameDialog';
import { PRO_USER, problemResponse } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { COTTAGE_FRIDGE, fridgesBody, MAIN_FRIDGE, stubFridges } from '../support/fridgeFixtures';
import { t } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

function mountCreate() {
  const onClose = cy.stub().as('onClose');
  mountConnected('en', createElement(FridgeNameDialog, { mode: 'create', open: true, onClose }), { user: PRO_USER });
  dc('fridge-save-dialog').should('be.visible');
}

beforeEach(() => {
  stubFridges(fridgesBody([MAIN_FRIDGE], 'f-main'));
});

afterEach(() => {
  endSession();
});

describe('FridgeNameDialog: create', () => {
  it('success: POST with the trimmed name, dialog closes, the toast offers "Switch to it"', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/me/fridges' }, { statusCode: 201, body: COTTAGE_FRIDGE }).as('create');
    mountCreate();
    dc('fridge-save-name').type('  Cottage  ');
    dc('fridge-save-submit').click();

    cy.wait('@create').its('request.body').should('deep.equal', { name: 'Cottage' });
    cy.get('@onClose').should('have.been.calledOnce');
    dc('fridge-saved-toast').should('be.visible').and('contain.text', t('en', 'fridge.savedToast', { name: 'Cottage' }));
    dc('fridge-saved-switch').should('be.visible').and('contain.text', t('en', 'fridge.switchToIt'));
  });

  it('"Switch to it" activates the new fridge and shows the switched toast', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/me/fridges' }, { statusCode: 201, body: COTTAGE_FRIDGE }).as('create');
    cy.intercept({ method: 'PUT', pathname: '/api/v1/me/fridges/active' }, { body: fridgesBody([MAIN_FRIDGE, COTTAGE_FRIDGE], 'f-cottage') }).as('setActive');
    mountCreate();
    dc('fridge-save-name').type('Cottage');
    dc('fridge-save-submit').click();
    dc('fridge-saved-switch').click();
    cy.wait('@setActive').its('request.body').should('deep.equal', { fridgeId: 'f-cottage' });
    dc('fridge-switched-toast').should('be.visible');
  });

  it('name taken (409 fridge-name-taken): inline error, the dialog stays open', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/me/fridges' }, problemResponse(409, 'conflict', { code: 'fridge-name-taken' })).as('create');
    mountCreate();
    dc('fridge-save-name').type('Cottage');
    dc('fridge-save-submit').click();
    cy.wait('@create');
    dc('fridge-save-name').should('have.attr', 'aria-invalid', 'true');
    dc('fridge-save-name-error').should('contain.text', t('en', 'fridge.nameDialog.nameTaken'));
    cy.get('@onClose').should('not.have.been.called');
    dc('fridge-saved-toast').should('not.exist');
  });

  it('limit reached (409 saved-limit-reached): closes and shows the limit toast', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/me/fridges' }, problemResponse(409, 'conflict', { code: 'saved-limit-reached', kind: 'fridge', limit: 1 })).as('create');
    mountCreate();
    dc('fridge-save-name').type('Boat');
    dc('fridge-save-submit').click();
    cy.wait('@create');
    cy.get('@onClose').should('have.been.calledOnce');
    dc('saved-limit-toast').should('be.visible').and('contain.text', t('en', 'saved.limitReachedFridge', { limit: 1 }));
  });

  it('403 (the plan has no extra fridges): closes and asks for the extra-fridges upsell', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/me/fridges' }, problemResponse(403, 'forbidden')).as('create');
    mountCreate();
    dc('fridge-save-name').type('Boat');
    dc('fridge-save-submit').click();
    cy.wait('@create');
    cy.get('@onClose').should('have.been.calledOnce');
    cy.get('@requestUpsell').should('have.been.calledWith', 'extraFridges');
  });

  it('an empty (or blank) name shows the required error and sends nothing', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/me/fridges' }, { statusCode: 201, body: COTTAGE_FRIDGE }).as('create');
    mountCreate();
    dc('fridge-save-name').type('   ');
    dc('fridge-save-submit').click();
    dc('fridge-save-name-error').should('contain.text', t('en', 'fridge.nameDialog.required'));
    cy.get('@create.all').should('have.length', 0);
  });

  it('typing clears the error', () => {
    mountCreate();
    dc('fridge-save-submit').click();
    dc('fridge-save-name-error').should('exist');
    dc('fridge-save-name').type('C');
    dc('fridge-save-name-error').should('not.exist');
  });
});

describe('FridgeNameDialog: rename', () => {
  it('starts with the current name, sends PATCH, closes and shows the renamed toast', () => {
    cy.intercept({ method: 'PATCH', pathname: '/api/v1/me/fridges/f-cottage' }, { body: { ...COTTAGE_FRIDGE, name: 'Lake house' } }).as('rename');
    const onClose = cy.stub().as('onClose');
    mountConnected('en', createElement(FridgeNameDialog, { mode: 'rename', open: true, onClose, fridgeId: 'f-cottage', currentName: 'Cottage' }), { user: PRO_USER });

    dc('fridge-save-name').should('have.value', 'Cottage').clear();
    dc('fridge-save-name').type('Lake house');
    dc('fridge-save-submit').click();
    cy.wait('@rename').its('request.body').should('deep.equal', { name: 'Lake house' });
    cy.get('@onClose').should('have.been.calledOnce');
    dc('fridge-renamed-toast').should('be.visible').and('contain.text', t('en', 'fridge.renamed', { name: 'Lake house' }));
  });
});
