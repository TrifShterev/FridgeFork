/// <reference types="cypress" />
// SnapMyFridge failure mapper (features/snapFridge/snapErrors.ts): every Problem Details code, the quota message with
// and without its reset time, the status fallbacks, the timeout and network cases, and the poor-photo check. Pure: no
// mount. Owner: qa-test.
import type { TFunction } from 'i18next';
import { ApiError, type ProblemDetails } from '../../src/api/problem';
import { describeSnapFailure, isPoorPhoto, isTimeout, type SnapFailureKind } from '../../src/features/snapFridge/snapErrors';
import { formatResetTime } from '../../src/features/snapFridge/scanTime';
import { LANGS, t as text, type Lang } from '../support/i18n';

/** A TFunction that reads the real bundles, so a missing key throws and the messages are the app's own. */
function translator(lang: Lang): TFunction {
  return ((key: string, vars?: Record<string, string | number>) => text(lang, key, vars)) as unknown as TFunction;
}

const RESETS = '2026-11-13T00:00:00Z';

function apiError(status: number, problem: ProblemDetails, retryAfter: number | null = null): ApiError {
  return new ApiError(status, problem, `HTTP ${status}`, retryAfter);
}

function describe_(lang: Lang, error: unknown) {
  return describeSnapFailure(translator(lang), lang, error);
}

describe('snapErrors: quota', () => {
  it('scan-quota-exceeded with a limit and a reset time says how many were used and when it resets', () => {
    const failure = describe_('en', apiError(429, { code: 'scan-quota-exceeded', limit: 3, resetsAt: RESETS, type: 'https://fridgefork.app/problems/scan-quota-exceeded' }));

    const time = formatResetTime('en', RESETS);
    expect(time, 'the reset time formats').to.not.equal('');
    expect(failure.kind).to.equal('quota');
    expect(failure.message).to.equal(text('en', 'snap.errors.quota', { limit: 3, time }));
    expect(failure.offerUpgrade, 'the Go Premium link is offered').to.equal(true);
    expect(failure.retryable).to.equal(false);
  });

  it('scan-quota-exceeded with a limit and no reset time falls back to the midnight-UTC wording', () => {
    const failure = describe_('en', apiError(429, { code: 'scan-quota-exceeded', limit: 3 }));

    expect(failure.kind).to.equal('quota');
    expect(failure.message).to.equal(text('en', 'snap.errors.quotaNoTime', { limit: 3 }));
    expect(failure.offerUpgrade).to.equal(true);
  });

  it('scan-quota-exceeded with an unparsable reset time behaves as no reset time', () => {
    const failure = describe_('en', apiError(429, { code: 'scan-quota-exceeded', limit: 3, resetsAt: 'not a date' }));

    expect(failure.message).to.equal(text('en', 'snap.errors.quotaNoTime', { limit: 3 }));
  });

  it('scan-quota-exceeded without a limit uses the generic wording, even with a reset time', () => {
    const withTime = describe_('en', apiError(429, { code: 'scan-quota-exceeded', resetsAt: RESETS }));
    const bare = describe_('en', apiError(429, { code: 'scan-quota-exceeded' }));

    expect(withTime.message).to.equal(text('en', 'snap.errors.quotaGeneric'));
    expect(bare.message).to.equal(text('en', 'snap.errors.quotaGeneric'));
    expect(bare.kind).to.equal('quota');
  });

  it('the quota message is translated in every language', () => {
    for (const lang of LANGS) {
      const failure = describe_(lang, apiError(429, { code: 'scan-quota-exceeded', limit: 3, resetsAt: RESETS }));
      expect(failure.message, lang).to.equal(text(lang, 'snap.errors.quota', { limit: 3, time: formatResetTime(lang, RESETS) }));
    }
  });
});

describe('snapErrors: every API code', () => {
  const cases: { code: string; kind: SnapFailureKind; status: number; key: string; flags?: Partial<Record<'offerUpgrade' | 'showTips' | 'retryable' | 'refreshFridge', boolean>> }[] = [
    { code: 'scan-unavailable', kind: 'unavailable', status: 503, key: 'snap.errors.unavailable', flags: { retryable: true } },
    { code: 'feature-in-beta', kind: 'beta', status: 403, key: 'snap.errors.beta' },
    { code: 'feature-requires-pro', kind: 'locked', status: 403, key: 'snap.errors.locked' },
    { code: 'feature-disabled', kind: 'locked', status: 404, key: 'snap.errors.locked' },
    { code: 'image-too-large', kind: 'tooLarge', status: 413, key: 'snap.errors.tooLarge' },
    { code: 'unsupported-image', kind: 'unsupported', status: 415, key: 'snap.errors.unsupported' },
    { code: 'invalid-image', kind: 'invalid', status: 400, key: 'snap.errors.invalid', flags: { showTips: true } },
    { code: 'image-empty', kind: 'invalid', status: 400, key: 'snap.errors.invalid', flags: { showTips: true } },
    { code: 'scan-already-confirmed', kind: 'alreadyConfirmed', status: 409, key: 'snap.errors.alreadyConfirmed', flags: { refreshFridge: true } },
    { code: 'scan-not-confirmable', kind: 'notConfirmable', status: 409, key: 'snap.errors.notConfirmable' },
    { code: 'fridge-full', kind: 'fridgeFull', status: 409, key: 'snap.errors.fridgeFull' },
  ];

  cases.forEach(({ code, kind, status, key, flags = {} }) => {
    it(`${code} (${String(status)}) maps to ${kind}`, () => {
      const failure = describe_('en', apiError(status, { code }));

      expect(failure.kind).to.equal(kind);
      expect(failure.message).to.equal(text('en', key));
      expect(failure.offerUpgrade).to.equal(flags.offerUpgrade ?? false);
      expect(failure.showTips).to.equal(flags.showTips ?? false);
      expect(failure.retryable).to.equal(flags.retryable ?? false);
      expect(failure.refreshFridge).to.equal(flags.refreshFridge ?? false);
    });
  });

  it('every code message exists in all three languages', () => {
    const keys = ['snap.errors.unavailable', 'snap.errors.locked', 'snap.errors.tooLarge', 'snap.errors.unsupported', 'snap.errors.invalid', 'snap.errors.alreadyConfirmed', 'snap.errors.notConfirmable', 'snap.errors.fridgeFull', 'snap.errors.notFound', 'snap.errors.rateLimit', 'snap.errors.generic', 'snap.errors.timeout'];
    for (const lang of LANGS) {
      for (const key of keys) {
        expect(text(lang, key).length, `${lang} ${key}`).to.be.greaterThan(0);
      }
    }
  });
});

describe('snapErrors: status fallbacks and transport', () => {
  it('404 without a code is "not found"', () => {
    expect(describe_('en', apiError(404, {})).kind).to.equal('notFound');
  });

  it('413 and 415 without a code are the size and type messages', () => {
    expect(describe_('en', apiError(413, {})).kind).to.equal('tooLarge');
    expect(describe_('en', apiError(415, {})).kind).to.equal('unsupported');
  });

  it('429 without a quota code is a rate limit and can be retried', () => {
    const failure = describe_('en', apiError(429, {}, 30));

    expect(failure.kind).to.equal('rateLimit');
    expect(failure.retryable).to.equal(true);
    expect(failure.offerUpgrade, 'only the quota offers the upgrade').to.equal(false);
  });

  it('503 without a code is "unavailable" and can be retried', () => {
    const failure = describe_('en', apiError(503, {}));

    expect(failure.kind).to.equal('unavailable');
    expect(failure.retryable).to.equal(true);
  });

  it('an unknown code and status is generic and can be retried', () => {
    const failure = describe_('en', apiError(500, { code: 'something-new' }));

    expect(failure.kind).to.equal('generic');
    expect(failure.message).to.equal(text('en', 'snap.errors.generic'));
    expect(failure.retryable).to.equal(true);
  });

  it('a client timeout (AbortError) is a timeout the user can retry', () => {
    const abort = new DOMException('aborted', 'AbortError');
    const failure = describe_('en', abort);

    expect(isTimeout(abort)).to.equal(true);
    expect(failure.kind).to.equal('timeout');
    expect(failure.message).to.equal(text('en', 'snap.errors.timeout'));
    expect(failure.retryable).to.equal(true);
  });

  it('a network failure (status 0) uses the shared network message', () => {
    const failure = describe_('en', apiError(0, {}));

    expect(failure.kind).to.equal('network');
    expect(failure.message).to.equal(text('en', 'errors.network'));
    expect(failure.retryable).to.equal(true);
  });

  it('anything that is not an API error is generic', () => {
    expect(describe_('en', new Error('boom')).kind).to.equal('generic');
    expect(isTimeout(new Error('boom'))).to.equal(false);
  });
});

describe('snapErrors: poor photos', () => {
  it('only a photo problem (anything but none) counts as poor', () => {
    expect(isPoorPhoto('none')).to.equal(false);
    expect(isPoorPhoto('blurry')).to.equal(true);
    expect(isPoorPhoto('tooDark')).to.equal(true);
    expect(isPoorPhoto('noFoodVisible')).to.equal(true);
    expect(isPoorPhoto('partlyVisible')).to.equal(true);
  });
});
