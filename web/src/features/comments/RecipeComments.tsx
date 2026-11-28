import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useLocation } from 'react-router';
import { useIsBootstrapping, useIsSignedIn } from '../../api/authToken';
import { getGetCurrentUserQueryKey, useUpdateMyPreferences } from '../../api/generated/endpoints/me/me';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { cx } from '../../ui/cx';
import { Checkbox } from '../../ui/Checkbox/Checkbox';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { useToast } from '../../ui/Toast/toastContext';
import { useCapabilities, useCurrentUser } from '../auth/session';
import { CommentForm } from './CommentForm';
import { CommentThread } from './CommentThread';
import styles from './Comments.module.css';
import { usePostComment } from './useCommentActions';
import { useRecipeCommentsPage } from './useRecipeComments';

const SECTION_ID = 'comments';

interface NewCommentProps {
  recipeId: string;
}

/** The "write a comment" form for a new thread; it clears itself after a successful post. */
function NewComment({ recipeId }: NewCommentProps) {
  const { t } = useTranslation();
  const [formKey, setFormKey] = useState(0);
  const { post, pending, fieldError } = usePostComment(recipeId, null);

  return (
    <CommentForm
      key={formKey}
      cy="recipe-comment"
      label={t('comments.newLabel')}
      submitLabel={t('comments.send')}
      pending={pending}
      error={fieldError}
      onSubmit={(body) => {
        post(body, () => {
          setFormKey((key) => key + 1);
        });
      }}
    />
  );
}

/** "E-mail me when someone replies" (PUT /me/preferences). */
function EmailToggle() {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  const user = useCurrentUser();
  const mutation = useUpdateMyPreferences();

  if (user === null) return null;

  return (
    <Checkbox
      checked={user.commentEmails}
      disabled={mutation.isPending}
      label={t('comments.emailToggle')}
      description={t('comments.emailToggleHint')}
      onChange={(checked) => {
        mutation.mutate(
          { data: { commentEmails: checked } },
          {
            onSuccess: (updated) => {
              queryClient.setQueryData(getGetCurrentUserQueryKey(), updated);
            },
            onError: () => {
              toast.show({ message: t('errors.generic'), tone: 'error', 'data-cy': 'recipe-comments-error-toast' });
            },
          },
        );
      }}
      data-cy="recipe-comments-email-toggle"
    />
  );
}

interface PageProps {
  recipeId: string;
  page: number;
  isLast: boolean;
  canComment: boolean;
  onMore: () => void;
}

/** One page of threads. The last loaded page also owns the "Show more" button. */
function CommentsPage({ recipeId, page, isLast, canComment, onMore }: PageProps) {
  const { t } = useTranslation();
  const { hash } = useLocation();
  const query = useRecipeCommentsPage(recipeId, page);
  const scrolledTo = useRef<string | null>(null);

  // A link like #comment-{id} (from an e-mail or Admin) scrolls to that comment once its page has loaded.
  const loaded = query.data !== undefined;
  useEffect(() => {
    if (!loaded || !hash.startsWith('#comment') || scrolledTo.current === hash) return;
    const target = document.getElementById(hash.slice(1));
    if (!target) return;
    scrolledTo.current = hash;
    target.scrollIntoView({ block: 'center' });
  }, [loaded, hash]);

  if (query.isPending) {
    return (
      <SkeletonGroup label={t('common.loading')} className={styles.skeleton} data-cy="recipe-comments-loading">
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  }

  if (query.isError) {
    return (
      <div className={styles.loadError} role="alert" data-cy="recipe-comments-error">
        <p>{t('comments.loadError')}</p>
        <Button
          variant="outline"
          size="sm"
          onClick={() => {
            void query.refetch();
          }}
          data-cy="recipe-comments-retry"
        >
          {t('errors.retry')}
        </Button>
      </div>
    );
  }

  if (page === 1 && query.data.threads.length === 0) {
    return (
      <p className={styles.empty} data-cy="recipe-comments-empty">
        {t('comments.empty')}
      </p>
    );
  }

  return (
    <>
      <ul className={styles.threads} aria-busy={query.isFetching} data-cy="recipe-comments-list">
        {query.data.threads.map((thread) => (
          <CommentThread key={thread.root.id} recipeId={recipeId} thread={thread} canComment={canComment} />
        ))}
      </ul>
      {isLast && query.data.hasMore ? (
        <Button variant="outline" size="md" onClick={onMore} data-cy="recipe-comments-more">
          {t('comments.showMore')}
        </Button>
      ) : null}
    </>
  );
}

export interface RecipeCommentsProps {
  recipeId: string;
  /** Public comment count from the recipe (shown in the heading as "Comments · N"). Undefined: the plain heading. */
  count?: number;
  className?: string;
}

/**
 * The comments section of the recipe page. Everyone can read; signed-in users can write, reply, edit and delete their
 * own comments; guests get a "Log in to comment" link that brings them back here.
 */
export function RecipeComments({ recipeId, count, className }: RecipeCommentsProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const location = useLocation();
  const signedIn = useIsSignedIn();
  const bootstrapping = useIsBootstrapping();
  const { canComment } = useCapabilities();
  const user = useCurrentUser();
  const [pages, setPages] = useState(1);

  const next = encodeURIComponent(`${location.pathname}${location.search}#${SECTION_ID}`);

  let composer;
  if (bootstrapping || (signedIn && user === null)) {
    composer = (
      <SkeletonGroup label={t('common.loading')} data-cy="recipe-comments-form-loading">
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  } else if (!signedIn) {
    composer = (
      <p className={styles.loginPrompt} data-cy="recipe-comments-login-prompt">
        <Link to={`${paths.login(lang)}?next=${next}`} className={styles.loginLink} data-cy="recipe-comment-login">
          {t('comments.loginToComment')}
        </Link>
        <span>{t('comments.loginHint')}</span>
      </p>
    );
  } else if (canComment) {
    composer = (
      <div className={styles.composer}>
        <NewComment recipeId={recipeId} />
        <EmailToggle />
      </div>
    );
  } else {
    composer = null;
  }

  return (
    <section id={SECTION_ID} className={cx(styles.section, className)} aria-labelledby="recipe-comments-title" data-cy="recipe-comments">
      <h2 id="recipe-comments-title" className={styles.title}>
        {count === undefined ? t('comments.title') : t('recipe.commentsTitle', { count })}
      </h2>
      {composer}
      {Array.from({ length: pages }, (_, index) => index + 1).map((page) => (
        <CommentsPage
          key={page}
          recipeId={recipeId}
          page={page}
          isLast={page === pages}
          canComment={signedIn && canComment}
          onMore={() => {
            setPages((count) => count + 1);
          }}
        />
      ))}
    </section>
  );
}
