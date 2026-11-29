// ui/TimeInput: the labelled time-of-day field. Its label is linked to the input, the value reaches the native time input,
// a picked time and a cleared time are reported as `HH:mm` and '', the hint and the error are linked to the input
// (aria-describedby, aria-invalid) and the error carries `${data-cy}-error`, and the hidden-label variant keeps the label
// for screen readers. Owner: qa-test.
import { createElement, useState } from 'react';
import { TimeInput } from '../../src/ui/TimeInput/TimeInput';
import { dc } from '../support/dc';
import { endSession, mountConnected } from '../support/mountConnected';

function Controlled(props: { hideLabel?: boolean; hint?: string; error?: string; initial?: string; onValueChange: (value: string) => void }) {
  const [value, setValue] = useState(props.initial ?? '19:30');
  return createElement(TimeInput, {
    label: 'Time',
    value,
    hideLabel: props.hideLabel,
    hint: props.hint,
    error: props.error,
    onValueChange: (next: string) => {
      setValue(next);
      props.onValueChange(next);
    },
    'data-cy': 'time-field',
  });
}

function setNativeValue(value: string) {
  dc('time-field').then(($input) => {
    const input = $input[0] as HTMLInputElement;
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')?.set?.call(input, value);
    input.dispatchEvent(new Event('input', { bubbles: true }));
  });
}

afterEach(() => {
  endSession();
});

describe('TimeInput', () => {
  it('is a labelled time field showing its value', () => {
    mountConnected('en', createElement(Controlled, { onValueChange: cy.stub().as('change') }));

    dc('time-field').should('have.attr', 'type', 'time').and('have.value', '19:30');
    cy.get('label').should('contain.text', 'Time');
    cy.get('label').invoke('attr', 'for').then((id) => {
      cy.get(`input#${String(id)}`).should('have.attr', 'data-cy', 'time-field');
    });
  });

  it('reports a picked time as HH:mm', () => {
    mountConnected('en', createElement(Controlled, { onValueChange: cy.stub().as('change') }));

    setNativeValue('08:05');

    cy.get('@change').should('have.been.calledWith', '08:05');
    dc('time-field').should('have.value', '08:05');
  });

  it('reports a cleared time as an empty string', () => {
    mountConnected('en', createElement(Controlled, { onValueChange: cy.stub().as('change') }));

    setNativeValue('');

    cy.get('@change').should('have.been.calledWith', '');
    dc('time-field').should('have.value', '');
  });

  it('shows no time when it starts empty', () => {
    mountConnected('en', createElement(Controlled, { initial: '', onValueChange: cy.stub().as('change') }));

    dc('time-field').should('have.value', '');
  });

  it('links the hint to the input', () => {
    mountConnected('en', createElement(Controlled, { hint: 'Optional', onValueChange: cy.stub().as('change') }));

    cy.contains('Optional').should('be.visible').invoke('attr', 'id').then((id) => {
      dc('time-field').should('have.attr', 'aria-describedby').and('include', String(id));
    });
    dc('time-field').should('not.have.attr', 'aria-invalid', 'true');
  });

  it('an error marks the input invalid, is linked to it and carries its own selector', () => {
    mountConnected('en', createElement(Controlled, { error: 'Pick a time', onValueChange: cy.stub().as('change') }));

    dc('time-field').should('have.attr', 'aria-invalid', 'true');
    dc('time-field-error').should('have.text', 'Pick a time').invoke('attr', 'id').then((id) => {
      dc('time-field').should('have.attr', 'aria-describedby').and('include', String(id));
    });
  });

  it('the hidden-label variant keeps the label for screen readers only', () => {
    mountConnected('en', createElement(Controlled, { hideLabel: true, onValueChange: cy.stub().as('change') }));

    cy.get('label').should('contain.text', 'Time');
    cy.get('label span').then(($label) => {
      const box = $label[0].getBoundingClientRect();
      expect(box.width, 'visually hidden label text width').to.be.at.most(2);
    });
  });
});
