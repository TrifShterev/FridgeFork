// ui/DateInput: the labelled calendar field. Its label is linked to the input, the value and the bounds reach the native
// date input, a picked date and a cleared date are reported, and the hidden-label variant keeps the label for screen
// readers. Owner: qa-test.
import { createElement, useState } from 'react';
import { DateInput } from '../../src/ui/DateInput/DateInput';
import { dc } from '../support/dc';
import { endSession, mountConnected } from '../support/mountConnected';

/** A controlled wrapper, so the field behaves like it does in a form: the value follows what the user picked. */
function Controlled(props: { hideLabel?: boolean; min?: string; max?: string; onValueChange: (value: string) => void }) {
  const [value, setValue] = useState('2027-03-01');
  return createElement(DateInput, {
    label: 'Best before',
    value,
    min: props.min,
    max: props.max,
    hideLabel: props.hideLabel,
    onValueChange: (next: string) => {
      setValue(next);
      props.onValueChange(next);
    },
    'data-cy': 'date-field',
  });
}

function setNativeValue(value: string) {
  dc('date-field').then(($input) => {
    const input = $input[0] as HTMLInputElement;
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')?.set?.call(input, value);
    input.dispatchEvent(new Event('input', { bubbles: true }));
  });
}

afterEach(() => {
  endSession();
});

describe('DateInput', () => {
  it('is a labelled date field showing its value', () => {
    mountConnected('en', createElement(Controlled, { onValueChange: cy.stub().as('change') }));

    dc('date-field').should('have.attr', 'type', 'date').and('have.value', '2027-03-01');
    cy.get('label').should('contain.text', 'Best before');
    cy.get('label').invoke('attr', 'for').then((id) => {
      cy.get(`input#${String(id)}`).should('have.attr', 'data-cy', 'date-field');
    });
  });

  it('reports a picked date', () => {
    const onValueChange = cy.stub().as('change');
    mountConnected('en', createElement(Controlled, { onValueChange }));

    setNativeValue('2028-12-31');

    cy.get('@change').should('have.been.calledWith', '2028-12-31');
    dc('date-field').should('have.value', '2028-12-31');
  });

  it('reports a cleared date as an empty string', () => {
    const onValueChange = cy.stub().as('change');
    mountConnected('en', createElement(Controlled, { onValueChange }));

    setNativeValue('');

    cy.get('@change').should('have.been.calledWith', '');
  });

  it('passes the bounds to the native input', () => {
    mountConnected('en', createElement(Controlled, { min: '2000-01-01', max: '2036-11-12', onValueChange: cy.stub() }));

    dc('date-field').should('have.attr', 'min', '2000-01-01').and('have.attr', 'max', '2036-11-12');
  });

  it('with hideLabel the label is kept for screen readers but not drawn', () => {
    mountConnected('en', createElement(Controlled, { hideLabel: true, onValueChange: cy.stub() }));

    cy.get('label').should('contain.text', 'Best before');
    // The text sits in a visually hidden span (clipped, not display:none), so screen readers still announce it.
    cy.get('label span').should('contain.text', 'Best before').and('have.css', 'position', 'absolute');
  });
});
