// features/fridge, ExpiryEditor: typing a date by hand. A partial year (0002, 0020, 0202) is a valid value for the browser but
// not for the API, so typing is saved only on Enter or when the field loses focus, once; a pick from the calendar saves at
// once; an invalid value shows the hint and is never sent. Stubbed: the component calls back with the date. Owner: qa-test.
import { createElement } from 'react';
import { ExpiryEditor } from '../../src/features/fridge/ExpiryEditor';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

/** One step of typing: a digit key goes down, then the browser reports the field's new value. */
function typeStep(value: string) {
  dc('fridge-expiry-input').then(($input) => {
    const input = $input[0] as HTMLInputElement;
    input.dispatchEvent(new KeyboardEvent('keydown', { key: '2', bubbles: true }));
    const setValue = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')?.set;
    setValue?.call(input, value);
    input.dispatchEvent(new Event('input', { bubbles: true }));
    input.dispatchEvent(new Event('change', { bubbles: true }));
  });
}

/** A change with no key before it: what the calendar popup does. */
function calendarPick(value: string) {
  dc('fridge-expiry-input').then(($input) => {
    const input = $input[0] as HTMLInputElement;
    const setValue = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')?.set;
    setValue?.call(input, value);
    input.dispatchEvent(new Event('input', { bubbles: true }));
    input.dispatchEvent(new Event('change', { bubbles: true }));
  });
}

function open() {
  mountConnected('en', createElement(ExpiryEditor, { name: 'Milk', lang: 'en', expiresOn: undefined, onChange: cy.stub().as('onChange').resolves(null) }));
  dc('fridge-expiry-toggle').click();
}

afterEach(() => {
  endSession();
});

describe('ExpiryEditor: typing a date', () => {
  it('partial years typed on the way to a full date are never saved', () => {
    open();

    typeStep('0002-03-01');
    typeStep('0020-03-01');
    typeStep('0202-03-01');

    cy.get('@onChange').should('not.have.been.called');
    dc('fridge-expiry-input').should('be.visible');
  });

  it('Enter saves a complete valid date once', () => {
    open();

    typeStep('2027-03-01');
    cy.get('@onChange').should('not.have.been.called');
    dc('fridge-expiry-input').trigger('keydown', { key: 'Enter' });

    cy.get('@onChange').should('have.been.calledOnceWithExactly', '2027-03-01');
    dc('fridge-expiry-input').should('not.exist');
  });

  it('leaving the field saves a complete valid date once', () => {
    open();

    typeStep('2027-03-01');
    dc('fridge-expiry-input').blur();

    cy.get('@onChange').should('have.been.calledOnceWithExactly', '2027-03-01');
  });

  it('0202 plus Enter shows the hint and saves nothing; typing again hides the hint', () => {
    open();

    typeStep('0202-03-01');
    dc('fridge-expiry-input').trigger('keydown', { key: 'Enter' });

    dc('fridge-expiry-invalid').should('have.text', t('en', 'fridge.expiry.invalid'));
    dc('fridge-expiry-input').should('have.attr', 'aria-invalid', 'true');
    cy.get('@onChange').should('not.have.been.called');

    typeStep('2027-03-01');
    dc('fridge-expiry-invalid').should('not.exist');
  });

  it('a calendar pick saves at once, without Enter', () => {
    open();

    calendarPick('2027-05-20');

    cy.get('@onChange').should('have.been.calledOnceWithExactly', '2027-05-20');
  });

  it('an out-of-window calendar pick shows the hint and is not sent', () => {
    open();

    calendarPick('0202-03-01');

    dc('fridge-expiry-invalid').should('be.visible');
    cy.get('@onChange').should('not.have.been.called');
  });

  it('Escape after typing discards the draft', () => {
    open();

    typeStep('2027-03-01');
    dc('fridge-expiry-input').trigger('keydown', { key: 'Escape' });

    dc('fridge-expiry-input').should('not.exist');
    cy.get('@onChange').should('not.have.been.called');
  });
});
