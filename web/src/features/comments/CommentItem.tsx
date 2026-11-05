import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import type { CommentDto } from '../../api/generated/model/commentDto';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { formatDateTime, formatRelative } from '../../ui/format';
import { Tag } from '../../ui/Tag/Tag';
import styles from './Comments.module.css';

export interface CommentItemProps {
  comment: CommentDto;
  /** Shows the Reply button. */
  onReply?: () => void;
  /** Shows the Edit button (pass it only when `comment.canEdit`). */
  onEdit?: () => void;
  /** Shows the Delete button (pass it only when `comment.canDelete`). */
  onDelete?: () => void;
  /** Replaces the body while the comment is being edited (the edit form). */
  editor?: ReactNode;
  /** True for a reply (it shows "replying to"); false for a thread's root. */
  isReply?: boolean;
}

/**
 * One comment: author, Author badge, relative time, "edited" mark, plain-text body (never HTML) and its actions.
 * A removed comment (deleted or hidden) is only the "Comment deleted" placeholder; its replies stay under it.
 */
export function CommentItem({ comment, onReply, onEdit, onDelete, editor, isReply = false }: CommentItemProps) {
  const { t } = useTranslation();
  const lang = useLanguage();

  const authorName = comment.isAuthorDeleted ? t('comments.deletedUser') : (comment.authorName ?? t('comments.anonymous'));
  const showReplyingTo = isReply && comment.replyToId !== null;
  const replyingToName = comment.replyToName ?? t('comments.replyingToGeneric');
  const hasActions = onReply !== undefined || onEdit !== undefined || onDelete !== undefined;

  return (
    <article
      id={`comment-${comment.id}`}
      className={styles.comment}
      data-removed={comment.isRemoved ? 'true' : undefined}
      aria-label={comment.isRemoved ? t('comments.removed') : t('comments.by', { name: authorName })}
      data-cy="recipe-comment"
    >
      {comment.isRemoved ? (
        <p className={styles.removed} data-cy="recipe-comment-removed">
          {t('comments.removed')}
        </p>
      ) : (
        <>
          <header className={styles.meta}>
            <span className={styles.author} data-cy="recipe-comment-author">
              {authorName}
            </span>
            {comment.isRecipeAuthor ? (
              <Tag tone="success" data-cy="recipe-comment-author-badge">
                {t('comments.authorBadge')}
              </Tag>
            ) : null}
            <time
              className={styles.time}
              dateTime={comment.createdAt}
              title={formatDateTime(lang, comment.createdAt)}
              data-cy="recipe-comment-time"
            >
              {formatRelative(lang, comment.createdAt)}
            </time>
            {comment.editedAt !== null ? (
              <span className={styles.edited} title={formatDateTime(lang, comment.editedAt)} data-cy="recipe-comment-edited">
                {t('comments.edited')}
              </span>
            ) : null}
          </header>
          {showReplyingTo ? (
            <p className={styles.replyingTo} data-cy="recipe-comment-replying-to">
              <span aria-hidden="true">{'↪ '}</span>
              {t('comments.replyingTo', { name: replyingToName })}
            </p>
          ) : null}
          {editor ?? (
            // Plain text only: comment text is never rendered as HTML; line breaks come from `white-space: pre-wrap`.
            <p className={styles.body} data-cy="recipe-comment-body">
              {comment.body}
            </p>
          )}
          {editor === undefined && hasActions ? (
            <div className={styles.actions}>
              {onReply ? (
                <Button
                  variant="link"
                  size="sm"
                  onClick={onReply}
                  aria-label={t('comments.replyTo', { name: authorName })}
                  data-cy="recipe-comment-reply"
                >
                  {t('comments.reply')}
                </Button>
              ) : null}
              {onEdit ? (
                <Button variant="link" size="sm" onClick={onEdit} data-cy="recipe-comment-edit">
                  {t('comments.edit')}
                </Button>
              ) : null}
              {onDelete ? (
                <Button variant="link" size="sm" onClick={onDelete} data-cy="recipe-comment-delete">
                  {t('comments.delete')}
                </Button>
              ) : null}
            </div>
          ) : null}
        </>
      )}
    </article>
  );
}
