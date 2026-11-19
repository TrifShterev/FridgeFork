/// <reference types="cypress" />
// UnsavedChangesDialog: focus starts on the safe choice ("Keep editing"), Escape stays, the confirm button leaves. Owner: qa-test.
import { createElement } from 'react';
import { UnsavedChangesDialog } from '../../src/ui/UnsavedChanges/UnsavedChangesDialog';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountApp } from '../support/mountApp';

function mountOpen(lang: Lang = 'en') {
  const onStay = cy.stub().as('onStay');
  const onLeave = cy.stub().as('onLeave');
  mountApp(lang, createElement(UnsavedChangesDialog, { open: true, onStay, onLeave }));
  dc('unsaved-dialog').should('be.visible');
}

describe('UnsavedChangesDialog', () => {
  it('focus starts on "Keep editing"', () => {
    mountOpen();
    dc('unsaved-stay').should('have.focus');
  });

  it('Escape stays and does not leave', () => {
    mountOpen();
    dc('unsaved-dialog').trigger('cancel'); // what the browser fires on Escape for a native dialog
    cy.get('@onStay').should('have.been.calledOnce');
    cy.get('@onLeave').should('not.have.been.called');
  });

  it('the stay button stays', () => {
    mountOpen();
    dc('unsaved-stay').click();
    cy.get('@onStay').should('have.been.calledOnce');
    cy.get('@onLeave').should('not.have.been.called');
  });

  it('the confirm button leaves', () => {
    mountOpen();
    dc('unsaved-confirm').click();
    cy.get('@onLeave').should('have.been.calledOnce');
    cy.get('@onStay').should('not.have.been.called');
  });

  it('closed: nothing is rendered', () => {
    mountApp('en', createElement(UnsavedChangesDialog, { open: false, onStay: () => undefined, onLeave: () => undefined }));
    dc('unsaved-dialog').should('not.be.visible');
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: the copy comes from the bundle`, () => {
      mountOpen(lang);
      dc('unsaved-stay').should('have.text', t(lang, 'unsaved.stay'));
      dc('unsaved-confirm').should('have.text', t(lang, 'unsaved.leave'));
    });
  });
});
