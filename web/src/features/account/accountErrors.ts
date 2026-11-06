import type { TFunction } from 'i18next';
import { isApiError } from '../../api/problem';

/**
 * Translated message for a failed two-factor call (`/me/2fa/*`). Branches on the status and the Problem
 * Details `code`, never on `title`.
 */
export function describeTwoFactorFailure(t: TFunction, failure: unknown): string {
  if (!isApiError(failure)) return t('account.security.twoFactor.errors.generic');
  if (failure.kind === 'network') return t('errors.network');
  // wrong-password and wrong-code are Problem Details types (so `kind`); the rest are 403/409 `code` values.
  if (failure.kind === 'wrong-password') return t('account.security.twoFactor.errors.wrongPassword');
  if (failure.kind === 'wrong-code') return t('account.security.twoFactor.errors.wrongCode');
  switch (failure.problem.code) {
    case 'reauthentication-required':
      return t('account.security.twoFactor.errors.reauth');
    case 'two-factor-required-for-role':
      return t('account.security.twoFactor.errors.requiredForRole');
    case 'two-factor-already-enabled':
      return t('account.security.twoFactor.errors.alreadyEnabled');
    case 'two-factor-not-enabled':
      return t('account.security.twoFactor.errors.notEnabled');
    default:
      break;
  }
  if (failure.kind === 'invalid-code') return t('account.security.twoFactor.errors.wrongCode');
  if (failure.kind === 'invalid-credentials') return t('account.security.twoFactor.errors.wrongPassword');
  if (failure.kind === 'too-many-requests') return t('auth.errors.tooManyRequests');
  return t('account.security.twoFactor.errors.generic');
}

/** Message for a failed avatar upload: 413 too large, 415 not an image the server accepts. */
export function describeAvatarFailure(t: TFunction, failure: unknown): string {
  if (isApiError(failure)) {
    if (failure.kind === 'network') return t('errors.network');
    if (failure.status === 413) return t('account.profile.avatarErrors.tooLarge');
    if (failure.status === 415 || failure.problem.code === 'unsupported-image' || failure.problem.code === 'invalid-image') {
      return t('account.profile.avatarErrors.unsupported');
    }
  }
  return t('account.profile.avatarErrors.generic');
}

/** Message for a failed profile save: 409 `phone-used-for-two-factor`, network, else generic. */
export function describeProfileFailure(t: TFunction, failure: unknown): string {
  if (isApiError(failure)) {
    if (failure.kind === 'network') return t('errors.network');
    if (failure.problem.code === 'phone-used-for-two-factor') return t('account.profile.phoneUsedForTwoFactor');
  }
  return t('account.profile.error');
}
