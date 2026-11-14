/// <reference types="cypress" />
// The pure countdown helpers (lib/countdown.ts, shared by the sign-in throttle and the spin and SnapMyFridge quota waits)
// and the failure mapping that feeds them (authErrors.ts), tested without mounting anything (Cypress is the only UI test tool).
import type { TFunction } from 'i18next';
import { describeAuthError } from '../../src/features/auth/authErrors';
import { deadlineIn, formatCountdown, secondsUntil } from '../../src/lib/countdown';
import { ApiError } from '../../src/api/problem';
import i18n, { activateLanguage } from '../../src/i18n/i18n';
import { LANGS, t as text, type Lang } from '../support/i18n';

function tFor(lang: Lang): Cypress.Chainable<TFunction> {
  return cy.then(() => activateLanguage(lang)).then(() => i18n.t.bind(i18n) as TFunction);
}

function lockedOutError(retryAfterSeconds: number | null): ApiError {
  return new ApiError(
    429,
    { type: 'https://fridgefork.app/problems/locked-out', title: 'Locked', status: 429 },
    'Locked',
    retryAfterSeconds,
  );
}

describe('formatCountdown', () => {
  [
    [0, '0:00'],
    [-5, '0:00'],
    [1, '0:01'],
    [27, '0:27'],
    [30, '0:30'],
    [59, '0:59'],
    [60, '1:00'],
    [61, '1:01'],
    [600, '10:00'],
    [3599, '59:59'],
    [26.2, '0:27'], // fractions round up: never show a wait shorter than it is
  ].forEach(([seconds, expected]) => {
    it(`${String(seconds)} s reads "${String(expected)}" (m:ss under one hour)`, () => {
      tFor('en').then((t) => {
        expect(formatCountdown(t, Number(seconds))).to.equal(expected);
      });
    });
  });

  [
    [3600, '1 h'],
    [3601, '1 h 1 min'], // rounds the minutes up
    [5400, '1 h 30 min'],
    [7200, '2 h'],
    [86_400, '24 h'],
  ].forEach(([seconds, expected]) => {
    it(`${String(seconds)} s reads "${String(expected)}" (hours from one hour)`, () => {
      tFor('en').then((t) => {
        expect(formatCountdown(t, Number(seconds))).to.equal(expected);
      });
    });
  });

  LANGS.forEach((lang) => {
    it(`${lang}: the hours come from the shared time.* keys`, () => {
      tFor(lang).then((t) => {
        expect(formatCountdown(t, 7200)).to.equal(text(lang, 'time.hours', { h: 2 }));
        expect(formatCountdown(t, 5400)).to.equal(text(lang, 'time.hoursMinutes', { h: 1, m: 30 }));
      });
    });
  });
});

describe('secondsUntil and deadlineIn', () => {
  beforeEach(() => {
    cy.clock(new Date('2026-11-06T10:00:00Z').getTime(), ['Date']);
  });

  it('no deadline means no wait', () => {
    expect(secondsUntil(null)).to.equal(0);
  });

  it('a deadline in the past means no wait', () => {
    expect(secondsUntil(Date.now() - 5_000)).to.equal(0);
  });

  it('counts whole seconds, rounding up', () => {
    expect(secondsUntil(Date.now() + 27_000)).to.equal(27);
    expect(secondsUntil(Date.now() + 26_001)).to.equal(27);
    expect(secondsUntil(Date.now() + 1)).to.equal(1);
  });

  it('deadlineIn(n) is n seconds from now and is never shorter than one second', () => {
    expect(deadlineIn(27) - Date.now()).to.equal(27_000);
    expect(deadlineIn(0.2) - Date.now()).to.equal(1_000);
    expect(deadlineIn(0) - Date.now()).to.equal(1_000);
    expect(deadlineIn(-3) - Date.now()).to.equal(1_000);
  });

  it('follows the clock, not a tick count', () => {
    const deadline = deadlineIn(90);
    cy.tick(61_000).then(() => {
      expect(secondsUntil(deadline)).to.equal(29);
    });
    cy.tick(40_000).then(() => {
      expect(secondsUntil(deadline)).to.equal(0);
    });
  });
});

describe('describeAuthError for a locked-out answer', () => {
  it('a password-step lock never restarts, however long, and reports the wait', () => {
    tFor('en').then((t) => {
      [1, 30, 281, 3600, 86_400].forEach((seconds) => {
        const view = describeAuthError(t, lockedOutError(seconds), { step: 'password' });
        expect(view.restart, `${String(seconds)} s`).to.equal(false);
        expect(view.retryAfterSeconds).to.equal(seconds);
      });
    });
  });

  it('a code-step lock restarts only when the wait outlives the 5-minute challenge (over 280 s)', () => {
    tFor('en').then((t) => {
      expect(describeAuthError(t, lockedOutError(30), { step: 'code' }).restart).to.equal(false);
      expect(describeAuthError(t, lockedOutError(280), { step: 'code' }).restart).to.equal(false);
      expect(describeAuthError(t, lockedOutError(281), { step: 'code' }).restart).to.equal(true);
      expect(describeAuthError(t, lockedOutError(600), { step: 'code' }).restart).to.equal(true);
    });
  });

  it('a missing Retry-After falls back to 30 s; a fraction rounds up; zero or negative becomes at least 1 s', () => {
    tFor('en').then((t) => {
      expect(describeAuthError(t, lockedOutError(null)).retryAfterSeconds).to.equal(30);
      expect(describeAuthError(t, lockedOutError(26.2)).retryAfterSeconds).to.equal(27);
      expect(describeAuthError(t, lockedOutError(0)).retryAfterSeconds).to.equal(1);
      expect(describeAuthError(t, lockedOutError(-4)).retryAfterSeconds).to.equal(1);
    });
  });

  it('the message is the localised countdown sentence', () => {
    tFor('en').then((t) => {
      expect(describeAuthError(t, lockedOutError(27)).message).to.equal(text('en', 'auth.errors.lockedOutCountdown', { time: '0:27' }));
    });
  });

  it('other failures carry no wait', () => {
    tFor('en').then((t) => {
      const invalid = new ApiError(401, { type: 'https://fridgefork.app/problems/invalid-credentials', status: 401 }, 'x');
      expect(describeAuthError(t, invalid).retryAfterSeconds).to.equal(undefined);
      expect(describeAuthError(t, new Error('boom')).retryAfterSeconds).to.equal(undefined);
    });
  });
});
