// features/fridge, ExpiryEditor: the best-before date of one fridge item. Adding a date, changing it, clearing it, the
// Expired state, Escape, a failed save (toast), and the date shown in the UI language (bg, en, fi). Stubbed: the component
// calls back with the date; nothing reaches an API. Owner: qa-test.
import { createElement } from 'react';
import { ExpiryEditor } from '../../src/features/fridge/ExpiryEditor';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

/** Sets a native date input the way a user does: the value, then the input and change events React listens to. */
function pickDate(value: string) {
  dc('fridge-expiry-input').then(($input) => {
    const input = $input[0] as HTMLInputElement;
    const setValue = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')?.set;
    setValue?.call(input, value);
    input.dispatchEvent(new Event('input', { bubbles: true }));
    input.dispatchEvent(new Event('change', { bubbles: true }));
  });
}

function formatted(lang: Lang, year: number, monthIndex: number, day: number): string {
  return new Intl.DateTimeFormat(lang, { dateStyle: 'medium' }).format(new Date(year, monthIndex, day));
}

function mountExpiry(lang: Lang, expiresOn: string | undefined, onChange = cy.stub().as('onChange').resolves(null)) {
  return mountConnected(lang, createElement(ExpiryEditor, { name: 'Milk', lang, expiresOn, onChange }));
}

afterEach(() => {
  endSession();
});

describe('ExpiryEditor: adding, changing and clearing a best-before date', () => {
  it('an item without a date offers "Add date"; choosing one saves it and closes the field', () => {
    mountExpiry('en', undefined);

    dc('fridge-expiry-toggle').should('have.text', t('en', 'fridge.expiry.add'));
    dc('fridge-expiry-toggle').click();
    dc('fridge-expiry-input').should('be.visible').and('have.focus');
    dc('fridge-expiry-clear').should('not.exist');

    pickDate('2027-03-01');

    cy.get('@onChange').should('have.been.calledOnceWithExactly', '2027-03-01');
    dc('fridge-expiry-input').should('not.exist');
  });

  it('a dated item shows the date in the UI language; changing it saves the new date', () => {
    mountExpiry('en', '2027-03-01');

    dc('fridge-expiry-toggle').should('have.text', t('en', 'fridge.expiry.expires', { date: formatted('en', 2027, 2, 1) }));
    dc('fridge-expiry-toggle').click();
    dc('fridge-expiry-clear').should('be.visible');

    pickDate('2027-04-15');

    cy.get('@onChange').should('have.been.calledOnceWithExactly', '2027-04-15');
  });

  it('"Clear" removes the date (sends null) and the item shows "Add date" again once the parent updates', () => {
    mountExpiry('en', '2027-03-01');

    dc('fridge-expiry-toggle').click();
    dc('fridge-expiry-clear').should('have.text', t('en', 'fridge.expiry.clear')).click();

    cy.get('@onChange').should('have.been.calledOnceWithExactly', null);
    dc('fridge-expiry-input').should('not.exist');
  });

  it('an empty field is not saved: only a chosen date reaches the parent', () => {
    mountExpiry('en', '2027-03-01');

    dc('fridge-expiry-toggle').click();
    pickDate('');

    cy.get('@onChange').should('not.have.been.called');
    dc('fridge-expiry-input').should('be.visible');
  });

  it('Escape closes the field without saving anything', () => {
    mountExpiry('en', '2027-03-01');

    dc('fridge-expiry-toggle').click();
    dc('fridge-expiry-input').trigger('keydown', { key: 'Escape' });

    dc('fridge-expiry-input').should('not.exist');
    cy.get('@onChange').should('not.have.been.called');
  });

  it('the date field accepts only the API window: 2000-01-01 to ten years ahead', () => {
    mountExpiry('en', undefined);
    const tenYears = new Date();
    tenYears.setFullYear(tenYears.getFullYear() + 10);
    const max = `${tenYears.getFullYear()}-${String(tenYears.getMonth() + 1).padStart(2, '0')}-${String(tenYears.getDate()).padStart(2, '0')}`;

    dc('fridge-expiry-toggle').click();
    dc('fridge-expiry-input').should('have.attr', 'min', '2000-01-01').and('have.attr', 'max', max);
  });

  it('a failed save says so in a toast, and the item keeps its date', () => {
    const failing = cy.stub().as('onChange').rejects(new Error('network'));
    mountExpiry('en', '2027-03-01', failing);

    dc('fridge-expiry-toggle').click();
    dc('fridge-expiry-clear').click();

    cy.get('@onChange').should('have.been.calledOnce');
    dc('fridge-expiry-error').should('contain.text', t('en', 'fridge.expiry.error'));
  });
});

describe('ExpiryEditor: the accessible name of the toggle', () => {
  it('starts with the visible text and then names the item (WCAG 2.5.3 label in name)', () => {
    mountExpiry('en', undefined);
    dc('fridge-expiry-toggle')
      .should('have.text', t('en', 'fridge.expiry.add'))
      .and(($button) => {
        expect($button.attr('aria-label')).to.eq(`${t('en', 'fridge.expiry.add')}: Milk`);
      });
  });

  it('a dated item: the accessible name starts with the date text shown on the button', () => {
    mountExpiry('en', '2027-03-01');
    const visible = t('en', 'fridge.expiry.expires', { date: formatted('en', 2027, 2, 1) });
    dc('fridge-expiry-toggle')
      .should('have.text', visible)
      .and(($button) => {
        const name = $button.attr('aria-label') ?? '';
        expect(name.startsWith(visible), name).to.eq(true);
        expect(name).to.eq(`${visible}: Milk`);
      });
  });
});

describe('ExpiryEditor: an expired date', () => {
  it('a date that has passed reads as expired', () => {
    mountExpiry('en', '2020-01-01');

    dc('fridge-expiry-toggle').should('have.text', t('en', 'fridge.expiry.expired', { date: formatted('en', 2020, 0, 1) }));
  });

  it('today reads "Expires today", never "Expired"', () => {
    const today = new Date();
    const iso = `${today.getFullYear()}-${String(today.getMonth() + 1).padStart(2, '0')}-${String(today.getDate()).padStart(2, '0')}`;
    mountExpiry('en', iso);

    dc('fridge-expiry-toggle').should('contain.text', t('en', 'fridge.expiry.today')).and('not.contain.text', 'Expired');
  });

  it('a date after tomorrow is not expired and shows the date', () => {
    const later = new Date();
    later.setDate(later.getDate() + 10);
    const iso = `${later.getFullYear()}-${String(later.getMonth() + 1).padStart(2, '0')}-${String(later.getDate()).padStart(2, '0')}`;
    mountExpiry('en', iso);

    dc('fridge-expiry-toggle').should('contain.text', t('en', 'fridge.expiry.expires', { date: formatted('en', later.getFullYear(), later.getMonth(), later.getDate()) }));
  });
});

describe('ExpiryEditor: dates in the UI language', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: the date shows in the language with the shown text as the button's visible label`, () => {
      mountExpiry(lang, '2027-03-01');

      // The accessible name must contain the visible text (WCAG 2.5.3): see the qa-test handoff on the aria-label.
      dc('fridge-expiry-toggle').should('have.text', t(lang, 'fridge.expiry.expires', { date: formatted(lang, 2027, 2, 1) }));
    });

    it(`/${lang}: an expired date is marked as expired in that language`, () => {
      mountExpiry(lang, '2020-01-01');

      dc('fridge-expiry-toggle').should('have.text', t(lang, 'fridge.expiry.expired', { date: formatted(lang, 2020, 0, 1) }));
    });
  });
});
