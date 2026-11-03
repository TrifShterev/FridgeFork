/// <reference types="cypress" />
// Component specs for the "Cooking time" filter: the UI kit component (both variants), its pure helpers and the
// localStorage-backed choice shared by home, fridge and results. Owner: qa-test.
//
// Lives in web/cypress/component (not beside the component) because qa-test only writes under web/cypress; the
// component specPattern in cypress.config.ts includes this folder. Written with createElement: no JSX setting needed.
import { createElement, useState, type ReactElement } from 'react';
import {
  COOKING_TIMES,
  parseCookingTime,
  timeBounds,
  widerCookingTime,
  type CookingTime,
} from '../../src/lib/cookingTime';
import {
  getCookingTime,
  resetCookingTimeStorage,
  setCookingTime,
  useCookingTime,
} from '../../src/features/search/cookingTimeStore';
import { CookingTimeFilter } from '../../src/ui/CookingTimeFilter/CookingTimeFilter';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountApp } from '../support/mountApp';

const STORAGE_KEY = 'ff.cookingTime';
const GROUP = 'cooking-time-group';

/** Selects by `data-cy` (the e2e-only `cy.dataCy` command is not registered for component specs). */
const dc = (name: string) => cy.get(`[data-cy="${name}"]`);

/** The filter with its own state; every `onChange` bucket is recorded on the `onChange` alias (a spy). */
function Harness(props: { variant?: 'chips' | 'select'; initial?: CookingTime; onSurface?: boolean; onChange: (time: CookingTime) => void }) {
  const [value, setValue] = useState<CookingTime>(props.initial ?? 'any');
  return createElement(CookingTimeFilter, {
    value,
    variant: props.variant ?? 'chips',
    onSurface: props.onSurface ?? false,
    onChange: (next: CookingTime) => {
      props.onChange(next);
      setValue(next);
    },
    'data-cy': GROUP,
  });
}

function mountFilter(lang: Lang, options: { variant?: 'chips' | 'select'; initial?: CookingTime; onSurface?: boolean } = {}) {
  const onChange = cy.stub().as('onChange');
  const element: ReactElement = createElement(Harness, { ...options, onChange });
  return mountApp(lang, element);
}

/** The store-backed filter, exactly as the landing page, the fridge panel and the results page wire it. */
function StoreHarness() {
  const [time, setTime] = useCookingTime();
  return createElement(
    'div',
    null,
    createElement(CookingTimeFilter, { value: time, onChange: setTime, 'data-cy': GROUP }),
    createElement('output', { 'data-cy': 'current' }, time),
  );
}

function checkedBuckets() {
  return cy.get(`[data-cy="${GROUP}"] input[type="radio"]:checked`);
}

describe('pure helpers (no mount)', () => {
  it('timeBounds: any → none, 15..120 → maxMinutes only, over120 → minMinutes 121 only', () => {
    expect(timeBounds('any')).to.deep.equal({});
    expect(timeBounds('15')).to.deep.equal({ maxMinutes: 15 });
    expect(timeBounds('30')).to.deep.equal({ maxMinutes: 30 });
    expect(timeBounds('60')).to.deep.equal({ maxMinutes: 60 });
    expect(timeBounds('120')).to.deep.equal({ maxMinutes: 120 });
    expect(timeBounds('over120')).to.deep.equal({ minMinutes: 121 });
  });

  it('the buckets are any, 15, 30, 60, 120, over120 in that order', () => {
    expect([...COOKING_TIMES]).to.deep.equal(['any', '15', '30', '60', '120', 'over120']);
  });

  it('parseCookingTime accepts a bucket and falls back to any for everything else', () => {
    COOKING_TIMES.forEach((bucket) => {
      expect(parseCookingTime(bucket)).to.equal(bucket);
    });
    [null, undefined, '', '45', '0', '-15', 'ANY', 'over 120', '15 ', '{}', 'null'].forEach((value) => {
      expect(parseCookingTime(value), `parse(${String(value)})`).to.equal('any');
    });
  });

  it('widerCookingTime moves to the next longer bucket; 120 and over120 widen to any; any has none', () => {
    expect(widerCookingTime('15')).to.equal('30');
    expect(widerCookingTime('30')).to.equal('60');
    expect(widerCookingTime('60')).to.equal('120');
    expect(widerCookingTime('120')).to.equal('any');
    expect(widerCookingTime('over120')).to.equal('any');
    expect(widerCookingTime('any')).to.equal(null);
  });
});

describe('CookingTimeFilter, chips variant', () => {
  LANGS.forEach((lang) => {
    it(`${lang}: a radio group named "Cooking time" with six options, "any" checked`, () => {
      mountFilter(lang);

      dc(GROUP).should('have.attr', 'role', 'radiogroup').and('have.attr', 'aria-label', t(lang, 'cookingTime.label'));
      cy.get(`[data-cy="${GROUP}"] input[type="radio"]`).should('have.length', 6);
      COOKING_TIMES.forEach((bucket) => {
        dc(`cooking-time-option-${bucket}`)
          .parent('label')
          .should('contain.text', t(lang, `cookingTime.option.${bucket}`));
      });
      checkedBuckets().should('have.length', 1);
      dc('cooking-time-option-any').should('be.checked');
    });
  });

  it('every option is an input in the same group (so the browser owns arrow-key movement)', () => {
    mountFilter('en');

    cy.get(`[data-cy="${GROUP}"] input[type="radio"]`).then(($radios) => {
      const names = new Set($radios.toArray().map((radio) => (radio as HTMLInputElement).name));
      expect(names.size, 'one radio group').to.equal(1);
      expect([...names][0]).to.not.equal('');
    });
  });

  COOKING_TIMES.forEach((bucket) => {
    it(`clicking "${bucket}" checks exactly that radio and reports the bucket once`, () => {
      mountFilter('en', { initial: bucket === 'any' ? '60' : 'any' });

      dc(`cooking-time-option-${bucket}`).check({ force: true });

      checkedBuckets().should('have.length', 1);
      dc(`cooking-time-option-${bucket}`).should('be.checked');
      cy.get('@onChange').should('have.been.calledOnceWithExactly', bucket);
    });
  });

  it('shows the initial value as the one checked radio', () => {
    mountFilter('en', { initial: '120' });

    checkedBuckets().should('have.length', 1);
    dc('cooking-time-option-120').should('be.checked');
    cy.get('@onChange').should('not.have.been.called');
  });

  it('arrow keys move the choice and report each bucket', () => {
    mountFilter('en', { initial: '15' });
    dc('cooking-time-option-15').focus();

    cy.press(Cypress.Keyboard.Keys.RIGHT);
    dc('cooking-time-option-30').should('be.checked').and('have.focus');
    cy.press(Cypress.Keyboard.Keys.DOWN);
    dc('cooking-time-option-60').should('be.checked').and('have.focus');
    cy.press(Cypress.Keyboard.Keys.LEFT);
    dc('cooking-time-option-30').should('be.checked');
    cy.press(Cypress.Keyboard.Keys.UP);
    dc('cooking-time-option-15').should('be.checked');

    checkedBuckets().should('have.length', 1);
    cy.get('@onChange').should('have.callCount', 4);
    cy.get('@onChange').invoke('getCalls').then((calls: { args: unknown[] }[]) => {
      expect(calls.map((call) => String(call.args[0]))).to.deep.equal(['30', '60', '30', '15']);
    });
  });

  it('arrow keys wrap around inside the group', () => {
    mountFilter('en', { initial: 'over120' });
    dc('cooking-time-option-over120').focus();

    cy.press(Cypress.Keyboard.Keys.RIGHT);
    dc('cooking-time-option-any').should('be.checked');
    cy.press(Cypress.Keyboard.Keys.LEFT);
    dc('cooking-time-option-over120').should('be.checked');
  });

  it('a hero placement (onSurface) behaves the same', () => {
    mountFilter('en', { onSurface: true });

    dc('cooking-time-option-60').check({ force: true });

    cy.get('@onChange').should('have.been.calledOnceWithExactly', '60');
    dc('cooking-time-option-60').should('be.checked');
  });

  it('passes axe (both placements) and keeps each pill at least 24 px tall', () => {
    mountFilter('en');
    cy.injectAxe();
    cy.checkA11y(`[data-cy="${GROUP}"]`, { includedImpacts: ['serious', 'critical'] });
    cy.get(`[data-cy="${GROUP}"] label`).each(($label) => {
      expect($label.outerHeight(), 'pill height').to.be.at.least(24);
    });
  });
});

describe('CookingTimeFilter, select variant', () => {
  LANGS.forEach((lang) => {
    it(`${lang}: a labelled select named "Cooking time" with the six options, "any" selected`, () => {
      mountFilter(lang, { variant: 'select' });

      dc(GROUP).should('match', 'select').and('have.value', 'any');
      dc(GROUP).invoke('attr', 'id').then((id) => {
        cy.get(`label[for="${id ?? ''}"]`).should('have.text', t(lang, 'cookingTime.label'));
      });
      cy.get(`[data-cy="${GROUP}"] option`).should('have.length', 6);
      COOKING_TIMES.forEach((bucket) => {
        cy.get(`[data-cy="${GROUP}"] option[value="${bucket}"]`).should('have.text', t(lang, `cookingTime.option.${bucket}`));
      });
    });
  });

  COOKING_TIMES.filter((bucket) => bucket !== 'any').forEach((bucket) => {
    it(`choosing "${bucket}" reports the bucket`, () => {
      mountFilter('en', { variant: 'select' });

      dc(GROUP).select(bucket);

      dc(GROUP).should('have.value', bucket);
      cy.get('@onChange').should('have.been.calledOnceWithExactly', bucket);
    });
  });

  it('choosing "any" again reports any', () => {
    mountFilter('en', { variant: 'select', initial: '30' });

    dc(GROUP).select('any');

    cy.get('@onChange').should('have.been.calledOnceWithExactly', 'any');
  });

  it('passes axe', () => {
    mountFilter('en', { variant: 'select' });
    cy.injectAxe();
    cy.checkA11y(`[data-cy="${GROUP}"]`, { includedImpacts: ['serious', 'critical'] });
  });
});

describe('the saved choice (ff.cookingTime)', () => {
  beforeEach(() => {
    resetCookingTimeStorage();
  });

  afterEach(() => {
    resetCookingTimeStorage();
  });

  function stored() {
    return cy.window().then<string | null>((win) => win.localStorage.getItem(STORAGE_KEY));
  }

  it('nothing saved → any, and nothing is written', () => {
    mountApp('en', createElement(StoreHarness));

    dc('cooking-time-option-any').should('be.checked');
    dc('current').should('have.text', 'any');
    stored().should('equal', null);
  });

  it('picking a bucket saves the versioned envelope; picking any removes the key', () => {
    mountApp('en', createElement(StoreHarness));

    dc('cooking-time-option-30').check({ force: true });
    dc('current').should('have.text', '30');
    cy.window().should((win) => {
      expect(JSON.parse(win.localStorage.getItem(STORAGE_KEY) ?? 'null')).to.deep.equal({ v: 1, data: '30' });
    });

    dc('cooking-time-option-any').check({ force: true });
    dc('current').should('have.text', 'any');
    stored().should('equal', null);
  });

  COOKING_TIMES.filter((bucket) => bucket !== 'any').forEach((bucket) => {
    it(`a saved "${bucket}" is restored on load`, () => {
      cy.window().then((win) => {
        win.localStorage.setItem(STORAGE_KEY, JSON.stringify({ v: 1, data: bucket }));
      });

      mountApp('en', createElement(StoreHarness));

      dc(`cooking-time-option-${bucket}`).should('be.checked');
      dc('current').should('have.text', bucket);
    });
  });

  [
    ['not JSON', 'not json at all'],
    ['truncated JSON', '{"v":1,"data":"3'],
    ['an unknown bucket', JSON.stringify({ v: 1, data: '45' })],
    ['a number', JSON.stringify({ v: 1, data: 30 })],
    ['another schema version', JSON.stringify({ v: 2, data: '30' })],
    ['no envelope', JSON.stringify('30')],
    ['an empty object', '{}'],
    ['null', 'null'],
  ].forEach(([what, raw]) => {
    it(`corrupt storage (${what}) → any, no crash`, () => {
      cy.window().then((win) => {
        win.localStorage.setItem(STORAGE_KEY, raw as string);
      });

      mountApp('en', createElement(StoreHarness));

      dc('cooking-time-option-any').should('be.checked');
      dc('current').should('have.text', 'any');
      expect(getCookingTime()).to.equal('any');
    });
  });

  it('setCookingTime updates a mounted filter live', () => {
    mountApp('en', createElement(StoreHarness));
    dc('cooking-time-option-any').should('be.checked');

    cy.then(() => {
      setCookingTime('60');
    });

    dc('cooking-time-option-60').should('be.checked');
    dc('current').should('have.text', '60');
  });
});
