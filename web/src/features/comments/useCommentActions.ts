import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { usePostRecipeComment } from '../../api/generated/endpoints/comments/comments';
import { isApiError } from '../../api/problem';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { useToast } from '../../ui/Toast/toastContext';
import {
  commentValidationMessages,
  describeCommentError,
  isCommentGone,
  isCommentLimit,
  isCommentUnavailable,
} from './commentErrors';
import { useRefreshRecipeComments } from './useRecipeComments';

/**
 * Shows a failed comment call as a toast (429 with the wait time, 409 "no longer available", expired session with a
 * login link) and reloads the list when the comment changed under the user. Returns the 400 messages for the field.
 */
export function useCommentFailure(recipeId: string): (error: unknown) => string | undefined {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const refresh = useRefreshRecipeComments(recipeId);

  return (error) => {
    if (isApiError(error) && error.status === 400) {
      const messages = commentValidationMessages(error);
      return messages.length > 0 ? messages.join(' ') : t('comments.errors.invalid');
    }
    const message = describeCommentError(t, error);
    if (isCommentLimit(error)) {
      toast.show({ message, tone: 'error', 'data-cy': 'recipe-comments-limit-toast' });
    } else if (isCommentUnavailable(error) || isCommentGone(error)) {
      toast.show({ message, tone: 'error', 'data-cy': 'recipe-comments-unavailable-toast' });
      void refresh();
    } else if (isApiError(error) && error.status === 401) {
      const next = encodeURIComponent(`${window.location.pathname}${window.location.search}`);
      toast.show({
        message,
        tone: 'error',
        action: { label: t('comments.loginShort'), to: `${paths.login(lang)}?next=${next}` },
        'data-cy': 'recipe-comments-session-toast',
      });
    } else {
      toast.show({ message, tone: 'error', 'data-cy': 'recipe-comments-error-toast' });
    }
    return undefined;
  };
}

export interface PostCommentApi {
  /** Posts `body` (as a reply when `replyToId` is set); `onPosted` runs after the list reloads. */
  post: (body: string, onPosted: () => void) => void;
  pending: boolean;
  /** The server's validation message for the field, if the last attempt was rejected as invalid. */
  fieldError: string | undefined;
}

/** POST /recipes/{id}/comments for a new comment or a reply. */
export function usePostComment(recipeId: string, replyToId: string | null): PostCommentApi {
  const { t } = useTranslation();
  const toast = useToast();
  const mutation = usePostRecipeComment();
  const refresh = useRefreshRecipeComments(recipeId);
  const fail = useCommentFailure(recipeId);
  const [fieldError, setFieldError] = useState<string | undefined>(undefined);

  const post = (body: string, onPosted: () => void) => {
    setFieldError(undefined);
    mutation.mutate(
      { recipeId, data: { body, replyToId } },
      {
        onSuccess: () => {
          void refresh().then(() => {
            toast.show({ message: t('comments.posted'), tone: 'success', durationMs: 3000, 'data-cy': 'recipe-comments-posted-toast' });
            onPosted();
          });
        },
        onError: (error) => {
          setFieldError(fail(error));
        },
      },
    );
  };

  return { post, pending: mutation.isPending, fieldError };
}
