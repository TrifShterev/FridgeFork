/// <reference types="cypress" />
// features/account/DeleteAccountSection (Security tab): the "Delete account" button and its confirm dialog. The password
// field appears only for an account that has a password (hasPassword), an empty password sends nothing, a wrong password
// and a lock-out show their own messages, Cancel sends nothing, and Admin and above never see the section. The API is
// stubbed with cy.intercept; the success path leaves the page, so it is covered by the E2E account-delete spec.
import { createElement } from 'react';
import type { CurrentUserDto } from '../../src/api/generated/model/currentUserDto';
import { DeleteAccountSection } from '../../src/features/account/DeleteAccountSection';
import { ADMIN_USER, problemResponse } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountConnected, USER } from '../support/mountConnected';

/** A Free account with a password (the normal sign-up). */
const WITH_PASSWORD: CurrentUserDto = { ...USER, hasPassword: true };
/** A social-only account: no password, so the dialog asks for none. */
const WITHOUT_PASSWORD: CurrentUserDto = { ...USER, hasPassword: false };

function mountSection(lang: Lang, user: CurrentUserDto) {
  mountConnected(lang, createElement(DeleteAccountSection, { user }), { user });
  cy.intercept({ method: 'DELETE', pathname: '/api/v1/me' }).as('deleteMe');
}

function openDialog() {
  dc('account-delete').click();
  dc('account-delete-dialog').should('be.visible');
}

describe('Delete account section', () => {
  it('the button opens the dialog with a password field; Delete stays disabled until a password is typed, and nothing is sent', () => {
    mountSection('en', WITH_PASSWORD);

    dc('account-delete-section').should('be.visible');
    dc('account-delete').should('have.text', t('en', 'account.delete.button'));
    openDialog();
    dc('account-delete-dialog').should('contain.text', t('en', 'account.delete.dialogTitle'));
    dc('account-delete-password').should('be.visible');
    dc('account-delete-confirm').should('be.disabled');
    dc('account-delete-confirm').click({ force: true });

    cy.get('@deleteMe.all').should('have.length', 0);
    dc('account-delete-dialog').should('be.visible');
  });

  it('Cancel closes the dialog and sends nothing', () => {
    mountSection('en', WITH_PASSWORD);
    openDialog();
    dc('account-delete-password').type('something');
    dc('account-delete-cancel').click();

    dc('account-delete-dialog').should('not.be.visible');
    cy.get('@deleteMe.all').should('have.length', 0);
  });

  it('a wrong password shows the wrong-password message and keeps the dialog open', () => {
    mountSection('en', WITH_PASSWORD);
    cy.intercept({ method: 'DELETE', pathname: '/api/v1/me' }, problemResponse(400, 'wrong-password', { code: 'wrong-password' })).as('deleteMe');
    openDialog();
    dc('account-delete-password').type('Wrong-passw0rd!');
    dc('account-delete-confirm').click();

    cy.wait('@deleteMe').its('request.body').should('deep.equal', { password: 'Wrong-passw0rd!' });
    dc('account-delete-password').should('have.attr', 'aria-invalid', 'true');
    dc('account-delete-dialog').should('contain.text', t('en', 'account.delete.errors.wrongPassword'));
    dc('account-delete-dialog').should('be.visible');
  });

  it('too many attempts shows the locked-out message', () => {
    mountSection('en', WITH_PASSWORD);
    cy.intercept({ method: 'DELETE', pathname: '/api/v1/me' }, problemResponse(429, 'too-many-requests', { code: 'too-many-requests' })).as('deleteMe');
    openDialog();
    dc('account-delete-password').type('Wrong-passw0rd!');
    dc('account-delete-confirm').click();

    dc('account-delete-error').should('have.text', t('en', 'account.delete.errors.lockedOut'));
  });

  it('a social-only account has no password field and sends the request with a null password', () => {
    mountSection('en', WITHOUT_PASSWORD);
    cy.intercept({ method: 'DELETE', pathname: '/api/v1/me' }, problemResponse(400, 'wrong-password', { code: 'wrong-password' })).as('deleteMe');
    openDialog();
    dc('account-delete-password').should('not.exist');
    dc('account-delete-confirm').should('be.disabled');
    dc('account-delete-loses').should('be.visible');
    dc('account-delete-word').type(t('en', 'account.delete.confirmWord'));
    dc('account-delete-confirm').click();

    cy.wait('@deleteMe').its('request.body').should('deep.equal', { password: null });
  });

  it('the dialog opens with Cancel focused (a danger dialog), and lists what is lost', () => {
    mountSection('en', WITH_PASSWORD);
    openDialog();

    dc('account-delete-cancel').should('have.focus');
    dc('account-delete-loses').should('be.visible');
  });

  it('an Admin does not see the section at all', () => {
    mountSection('en', ADMIN_USER);

    dc('account-delete-section').should('not.exist');
    dc('account-delete').should('not.exist');
  });

  LANGS.forEach((lang) => {
    it(`${lang}: the button and the dialog title follow the UI language`, () => {
      mountSection(lang, WITH_PASSWORD);

      dc('account-delete').should('have.text', t(lang, 'account.delete.button'));
      openDialog();
      dc('account-delete-dialog').should('contain.text', t(lang, 'account.delete.dialogTitle'));
      dc('account-delete-cancel').should('have.text', t(lang, 'account.delete.cancel'));
    });
  });
});
