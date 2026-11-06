import type { TFunction } from 'i18next';
import { isApiError } from '../../api/problem';

/** The server's own validation messages (already in the request language), a few at most. */
export function commentValidationMessages(error: unknown): string[] {
  if (!isApiError(error) || error.problem.errors === undefined) return [];
  return Object.values(error.problem.errors).flat().slice(0, 3);
}

/** A 409 on a comment call: the comment (or the one replied to) was deleted or hidden meanwhile. */
export function isCommentUnavailable(error: unknown): boolean {
  return isApiError(error) && error.status === 409;
}

/** A 404 on a comment call: the comment or the recipe is gone. */
export function isCommentGone(error: unknown): boolean {
  return isApiError(error) && error.status === 404;
}

/** A 429 `comment-limit`: too many comments in the posting window. */
export function isCommentLimit(error: unknown): boolean {
  return isApiError(error) && (error.kind === 'comment-limit' || error.status === 429);
}

/** Whole minutes to wait before the next comment (at least 1), from the problem body, else Retry-After. */
export function commentWaitMinutes(error: unknown): number {
  if (!isApiError(error)) return 1;
  const seconds = error.problem.retryAfterSeconds ?? error.retryAfterSeconds ?? (error.problem.windowMinutes ?? 1) * 60;
  return Math.max(1, Math.ceil(seconds / 60));
}

/**
 * Translated message for a failed comment call. Branches on the Problem Details `type` and status, never on `title`.
 * Validation (400) is shown next to the field instead, so it falls back to the generic text here.
 */
export function describeCommentError(t: TFunction, error: unknown): string {
  if (!isApiError(error)) return t('errors.generic');
  if (error.kind === 'network') return t('errors.network');
  if (isCommentLimit(error)) return t('comments.errors.limit', { count: commentWaitMinutes(error) });
  if (isCommentUnavailable(error)) return t('comments.errors.unavailable');
  if (isCommentGone(error)) return t('comments.errors.gone');
  if (error.status === 401) return t('errors.sessionExpired');
  if (error.status === 403) return t('comments.errors.forbidden');
  return t('errors.generic');
}
