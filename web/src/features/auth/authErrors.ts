import type { TFunction } from 'i18next';
import { isApiError } from '../../api/problem';

/** Where the login flow goes after an error: stay on the step, or start over (the challenge is dead). */
export interface AuthErrorView {
  message: string;
  restart: boolean;
  /** The Turnstile token is single-use: reset the widget after a failed attempt. */
  resetTurnstile: boolean;
}

/** Maps an auth failure to a translated message. Branches on the Problem Details `type`, never on `title`. */
export function describeAuthError(t: TFunction, error: unknown): AuthErrorView {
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
      const minutes = Math.max(1, Math.ceil((error.retryAfterSeconds ?? 60) / 60));
      return { message: t('auth.errors.lockedOut', { count: minutes }), restart: true, resetTurnstile: true };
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
