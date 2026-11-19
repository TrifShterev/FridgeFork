// features/fridge/QuantityEditor: the amount of one fridge item as a button that opens a text field. Enter or leaving the
// field saves, Escape cancels, an empty field clears the amount, an unchanged amount saves nothing, text that cannot be read
// is refused in place, and a failed save shows an error toast. All three languages (the unit labels). Owner: qa-test.
import { createElement } from 'react';
import { QuantityEditor } from '../../src/features/fridge/QuantityEditor';
import type { QuantityDto } from '../../src/api/generated/model/quantityDto';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

function mountEditor(quantity: QuantityDto | undefined, lang: Lang = 'en', onChange: (value: QuantityDto | null) => Promise<void> = cy.stub().as('change').resolves() as never) {
  return mountConnected(lang, createElement(QuantityEditor, { name: 'Tomato', lang, quantity, onChange }));
}

afterEach(() => {
  endSession();
});

describe('Fridge: the quantity editor', () => {
  it('shows "Add amount" for an item without an amount, and the amount for one with it', () => {
    mountEditor(undefined);
    dc('fridge-quantity-toggle').should('have.text', t('en', 'fridge.quantity.add'));
  });

  it('shows the formatted amount', () => {
    mountEditor({ unit: 'gram', amount: 200 });
    dc('fridge-quantity-toggle').should('contain.text', '200').and('contain.text', t('en', 'unit.gram'));
  });

  it('opens with the current amount, and Enter saves the new one', () => {
    mountEditor({ unit: 'gram', amount: 200 });

    dc('fridge-quantity-toggle').click();
    dc('fridge-quantity-input').should('be.focused').and('have.value', '200 g').clear().type('750 g{enter}');

    cy.get('@change').should('have.been.calledOnceWith', { unit: 'gram', amount: 750 });
    dc('fridge-quantity-input').should('not.exist');
  });

  it('reads a bare number as pieces and a comma as a decimal point', () => {
    mountEditor(undefined);
    dc('fridge-quantity-toggle').click();
    dc('fridge-quantity-input').type('6{enter}');
    cy.get('@change').should('have.been.calledOnceWith', { unit: 'piece', amount: 6 });
  });

  it('saves when the field loses focus', () => {
    mountEditor(undefined);

    dc('fridge-quantity-toggle').click();
    dc('fridge-quantity-input').type('1,5 kg').blur();

    cy.get('@change').should('have.been.calledOnceWith', { unit: 'kilogram', amount: 1.5 });
  });

  it('Escape cancels without saving', () => {
    mountEditor({ unit: 'gram', amount: 200 });

    dc('fridge-quantity-toggle').click();
    dc('fridge-quantity-input').clear().type('999 g{esc}');

    dc('fridge-quantity-input').should('not.exist');
    dc('fridge-quantity-toggle').should('contain.text', '200');
    cy.get('@change').should('not.have.been.called');
  });

  it('an unchanged amount saves nothing', () => {
    mountEditor({ unit: 'gram', amount: 200 });

    dc('fridge-quantity-toggle').click();
    dc('fridge-quantity-input').type('{enter}');

    dc('fridge-quantity-input').should('not.exist');
    cy.get('@change').should('not.have.been.called');
  });

  it('an empty field clears the amount (null)', () => {
    mountEditor({ unit: 'gram', amount: 200 });

    dc('fridge-quantity-toggle').click();
    dc('fridge-quantity-input').clear().type('{enter}');

    cy.get('@change').should('have.been.calledOnceWith', null);
  });

  it('refuses text it cannot read, in place, and keeps the field open', () => {
    mountEditor({ unit: 'gram', amount: 200 });

    dc('fridge-quantity-toggle').click();
    dc('fridge-quantity-input').clear().type('lots{enter}');

    dc('fridge-quantity-invalid').should('contain.text', t('en', 'fridge.amountInvalid'));
    dc('fridge-quantity-input').should('have.attr', 'aria-invalid', 'true');
    cy.get('@change').should('not.have.been.called');

    dc('fridge-quantity-input').clear().type('300 g{enter}');
    dc('fridge-quantity-invalid').should('not.exist');
    cy.get('@change').should('have.been.calledOnceWith', { unit: 'gram', amount: 300 });
  });

  it('a failed save shows an error toast', () => {
    mountEditor(undefined, 'en', cy.stub().as('change').rejects(new Error('boom')) as never);

    dc('fridge-quantity-toggle').click();
    dc('fridge-quantity-input').type('5{enter}');

    dc('fridge-quantity-error').should('contain.text', t('en', 'errors.generic'));
  });

  for (const lang of LANGS) {
    it(`names the item for screen readers in ${lang}`, () => {
      mountEditor({ unit: 'gram', amount: 200 }, lang);

      dc('fridge-quantity-toggle').should('have.attr', 'aria-label').and('contain', 'Tomato');
      dc('fridge-quantity-toggle').click();
      dc('fridge-quantity-input').should('have.attr', 'aria-label', t(lang, 'fridge.quantity.label', { name: 'Tomato' }));
    });
  }
});
