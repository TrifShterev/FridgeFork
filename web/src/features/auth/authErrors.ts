import type { TFunction } from 'i18next';
import { isApiError } from '../../api/problem';
import { formatCountdown } from '../../lib/countdown';

/** The 2FA challenge lives 5 minutes; a longer wait means the challenge dies first, so the user must start over. */
const CHALLENGE_LIFETIME_SECONDS = 280;
/** Wait assumed when a locked-out response carries no Retry-After (the shortest throttle step). */
const DEFAULT_RETRY_AFTER_SECONDS = 30;

/** Where the login flow goes after an error: stay on the step, or start over (the challenge is dead). */
export interface AuthErrorView {
  message: string;
  restart: boolean;
  /** The Turnstile token is single-use: reset the widget after a failed attempt. */
  resetTurnstile: boolean;
  /**
   * Set for a `locked-out` failure: the wait (seconds) before another attempt is allowed.
   * When `restart` is false the caller shows a live countdown and disables submit instead of `message`.
   */
  retryAfterSeconds?: number;
}

export interface DescribeAuthErrorOptions {
  /**
   * Where the failure happened. On the password step a throttled attempt never restarts (the user waits on the form).
   * On a code step it restarts only when the wait outlives the 2FA challenge.
   */
  step?: 'password' | 'code';
}

/** Maps an auth failure to a translated message. Branches on the Problem Details `type`, never on `title`. */
export function describeAuthError(
  t: TFunction,
  error: unknown,
  { step = 'password' }: DescribeAuthErrorOptions = {},
): AuthErrorView {
  if (!isApiError(error)) return { message: t('auth.errors.generic'), restart: false, resetTurnstile: true };
  switch (error.kind) {
    case 'invalid-credentials':
      return { message: t('auth.errors.invalidCredentials'), restart: false, resetTurnstile: true };
    case 'invalid-code':
      return { message: t('auth.errors.invalidCode'), restart: false, resetTurnstile: false };
    case 'invalid-challenge':
    case 'session-expired':
      return { message: t('auth.errors.challengeExpired'), restart: true, resetTurnstile: true };
    case 'turnstile-failed':
      return { message: t('auth.errors.turnstileFailed'), restart: false, resetTurnstile: true };
    case 'locked-out': {
      const retryAfterSeconds = Math.max(1, Math.ceil(error.retryAfterSeconds ?? DEFAULT_RETRY_AFTER_SECONDS));
      return {
        message: t('auth.errors.lockedOutCountdown', { time: formatCountdown(t, retryAfterSeconds) }),
        restart: step === 'code' && retryAfterSeconds > CHALLENGE_LIFETIME_SECONDS,
        resetTurnstile: true,
        retryAfterSeconds,
      };
    }
    case 'too-many-requests':
      return { message: t('auth.errors.tooManyRequests'), restart: false, resetTurnstile: true };
    case 'invalid-origin':
      return { message: t('auth.errors.invalidOrigin'), restart: false, resetTurnstile: true };
    case 'network':
      return { message: t('errors.network'), restart: false, resetTurnstile: false };
    case 'validation':
      return { message: t('auth.errors.validation'), restart: false, resetTurnstile: true };
    default:
      return { message: t('auth.errors.generic'), restart: false, resetTurnstile: true };
  }
}

const EXTERNAL_ERROR_KEYS = {
  'external-email-exists': 'auth.externalErrors.externalEmailExists',
  'external-refused': 'auth.externalErrors.externalRefused',
  'external-email-missing': 'auth.externalErrors.externalEmailMissing',
  'locked-out': 'auth.externalErrors.lockedOut',
  'external-failed': 'auth.externalErrors.externalFailed',
} as const;

/** The message for the `?error=<code>` the Google/Facebook/Apple callback adds to the login URL (null when there is no error). */
export function describeExternalError(t: TFunction, code: string | null): string | null {
  if (code === null || code === '') return null;
  const key = Object.hasOwn(EXTERNAL_ERROR_KEYS, code) ? EXTERNAL_ERROR_KEYS[code as keyof typeof EXTERNAL_ERROR_KEYS] : null;
  return key === null ? t('auth.externalErrors.externalFailed') : t(key);
}
