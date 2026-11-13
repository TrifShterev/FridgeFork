import type { TFunction } from 'i18next';
import type { ScanImageQuality } from '../../api/generated/model/scanImageQuality';
import { isApiError } from '../../api/problem';
import { formatResetTime } from './scanTime';

export type SnapFailureKind =
  | 'quota'
  | 'rateLimit'
  | 'unavailable'
  | 'tooLarge'
  | 'unsupported'
  | 'invalid'
  | 'locked'
  | 'beta'
  | 'timeout'
  | 'network'
  | 'fridgeFull'
  | 'alreadyConfirmed'
  | 'notConfirmable'
  | 'notFound'
  | 'generic';

/** What the UI shows and does after a failed SnapMyFridge call. */
export interface SnapFailure {
  kind: SnapFailureKind;
  /** Translated, plain-text message. */
  message: string;
  /** Show the "Go Premium" link (the Pro daily limit is used up). */
  offerUpgrade: boolean;
  /** Show the photo tips again. */
  showTips: boolean;
  /** The same photo may be sent again with the same Idempotency-Key. */
  retryable: boolean;
  /** The fridge changed on the server: refetch it. */
  refreshFridge: boolean;
}

function failure(kind: SnapFailureKind, message: string, extra: Partial<Omit<SnapFailure, 'kind' | 'message'>> = {}): SnapFailure {
  return { kind, message, offerUpgrade: false, showTips: false, retryable: false, refreshFridge: false, ...extra };
}

/** True when the request was cancelled by the client timeout (an AbortError, not an ApiError). */
export function isTimeout(error: unknown): boolean {
  return error instanceof DOMException && error.name === 'AbortError';
}

/**
 * Maps a failed scan, confirm, history or delete call to what the user sees. Branches on the status and the
 * Problem Details `code`, never on `title` (modelled on `describeAvatarFailure`).
 */
export function describeSnapFailure(t: TFunction, lang: string, error: unknown): SnapFailure {
  if (isTimeout(error)) return failure('timeout', t('snap.errors.timeout'), { retryable: true });
  if (!isApiError(error)) return failure('generic', t('snap.errors.generic'), { retryable: true });
  if (error.kind === 'network') return failure('network', t('errors.network'), { retryable: true });

  switch (error.problem.code) {
    case 'scan-quota-exceeded': {
      const limit = error.problem.limit;
      const time = formatResetTime(lang, error.problem.resetsAt);
      const message =
        limit !== undefined && time !== ''
          ? t('snap.errors.quota', { limit, time })
          : limit !== undefined
            ? t('snap.errors.quotaNoTime', { limit })
            : t('snap.errors.quotaGeneric');
      return failure('quota', message, { offerUpgrade: true });
    }
    case 'scan-unavailable':
      return failure('unavailable', t('snap.errors.unavailable'), { retryable: true });
    case 'feature-in-beta':
      return failure('beta', t('snap.errors.beta'));
    case 'feature-requires-pro':
    case 'feature-disabled':
      return failure('locked', t('snap.errors.locked'));
    case 'image-too-large':
      return failure('tooLarge', t('snap.errors.tooLarge'));
    case 'unsupported-image':
      return failure('unsupported', t('snap.errors.unsupported'));
    case 'invalid-image':
    case 'image-empty':
      return failure('invalid', t('snap.errors.invalid'), { showTips: true });
    case 'scan-already-confirmed':
      return failure('alreadyConfirmed', t('snap.errors.alreadyConfirmed'), { refreshFridge: true });
    case 'scan-not-confirmable':
      return failure('notConfirmable', t('snap.errors.notConfirmable'));
    case 'fridge-full':
      return failure('fridgeFull', t('snap.errors.fridgeFull'));
    default:
      break;
  }

  if (error.status === 413) return failure('tooLarge', t('snap.errors.tooLarge'));
  if (error.status === 415) return failure('unsupported', t('snap.errors.unsupported'));
  if (error.status === 404) return failure('notFound', t('snap.errors.notFound'));
  if (error.status === 429 || error.kind === 'too-many-requests') return failure('rateLimit', t('snap.errors.rateLimit'), { retryable: true });
  if (error.status === 503) return failure('unavailable', t('snap.errors.unavailable'), { retryable: true });
  return failure('generic', t('snap.errors.generic'), { retryable: true });
}

/** A photo problem the AI reported (anything but `none`): the UI shows the tips again, with a matching hint. */
export function isPoorPhoto(imageQuality: ScanImageQuality): imageQuality is Exclude<ScanImageQuality, 'none'> {
  return imageQuality !== 'none';
}
