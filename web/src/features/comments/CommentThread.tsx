import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useDeleteMyComment, useEditMyComment } from '../../api/generated/endpoints/comments/comments';
import type { CommentDto } from '../../api/generated/model/commentDto';
import type { CommentThreadDto } from '../../api/generated/model/commentThreadDto';
import { Button } from '../../ui/Button/Button';
import { Modal } from '../../ui/Modal/Modal';
import { CommentForm } from './CommentForm';
import { CommentItem } from './CommentItem';
import styles from './Comments.module.css';
import { useCommentFailure, usePostComment } from './useCommentActions';
import { useRefreshRecipeComments } from './useRecipeComments';

interface EditFormProps {
  recipeId: string;
  comment: CommentDto;
  onDone: () => void;
}

/** Inline editor for the caller's own comment (PUT /me/comments/{id}). */
function EditForm({ recipeId, comment, onDone }: EditFormProps) {
  const { t } = useTranslation();
  const mutation = useEditMyComment();
  const refresh = useRefreshRecipeComments(recipeId);
  const fail = useCommentFailure(recipeId);
  const [fieldError, setFieldError] = useState<string | undefined>(undefined);

  return (
    <CommentForm
      cy="recipe-comment-edit"
      label={t('comments.editLabel')}
      submitLabel={t('comments.saveEdit')}
      initialBody={comment.body ?? ''}
      pending={mutation.isPending}
      error={fieldError}
      focusOnOpen
      onCancel={onDone}
      onSubmit={(body) => {
        setFieldError(undefined);
        mutation.mutate(
          { id: comment.id, data: { body } },
          {
            onSuccess: () => {
              void refresh().then(onDone);
            },
            onError: (error) => {
              const message = fail(error);
              setFieldError(message);
              // The comment is gone or locked: leave the editor, the reloaded list shows its real state.
              if (message === undefined) onDone();
            },
          },
        );
      }}
    />
  );
}

interface ReplyFormProps {
  recipeId: string;
  target: CommentDto;
  onDone: () => void;
}

/** Inline reply form at the bottom of a thread; the reply joins the thread whichever comment it answers. */
function ReplyForm({ recipeId, target, onDone }: ReplyFormProps) {
  const { t } = useTranslation();
  const { post, pending, fieldError } = usePostComment(recipeId, target.id);
  const name = target.isAuthorDeleted ? t('comments.deletedUser') : (target.authorName ?? t('comments.replyingToGeneric'));

  return (
    <div className={styles.replyForm} data-cy="recipe-comment-reply-box">
      <p className={styles.replyingTo} data-cy="recipe-comment-reply-target">
        <span aria-hidden="true">{'↪ '}</span>
        {t('comments.replyingTo', { name })}
      </p>
      <CommentForm
        cy="recipe-comment-reply"
        label={t('comments.replyLabel')}
        submitLabel={t('comments.send')}
        pending={pending}
        error={fieldError}
        focusOnOpen
        onCancel={onDone}
        onSubmit={(body) => {
          post(body, onDone);
        }}
      />
    </div>
  );
}

interface DeleteDialogProps {
  recipeId: string;
  comment: CommentDto | null;
  onClose: () => void;
}

/** "Delete this comment?" confirmation (DELETE /me/comments/{id}). */
function DeleteDialog({ recipeId, comment, onClose }: DeleteDialogProps) {
  const { t } = useTranslation();
  const mutation = useDeleteMyComment();
  const refresh = useRefreshRecipeComments(recipeId);
  const fail = useCommentFailure(recipeId);
  const cancelRef = useRef<HTMLButtonElement>(null);

  return (
    <Modal
      open={comment !== null}
      onClose={onClose}
      title={t('comments.deleteTitle')}
      description={t('comments.deleteBody')}
      initialFocusRef={cancelRef}
      data-cy="recipe-comment-delete-dialog"
    >
      <div className={styles.dialogActions}>
        <Button ref={cancelRef} variant="outline" onClick={onClose} disabled={mutation.isPending} data-cy="recipe-comment-delete-cancel">
          {t('common.cancel')}
        </Button>
        <Button
          variant="danger"
          loading={mutation.isPending}
          onClick={() => {
            if (comment === null) return;
            mutation.mutate(
              { id: comment.id },
              {
                onSuccess: () => {
                  void refresh().then(onClose);
                },
                onError: (error) => {
                  fail(error);
                  onClose();
                },
              },
            );
          }}
          data-cy="recipe-comment-delete-confirm"
        >
          {t('comments.deleteConfirm')}
        </Button>
      </div>
    </Modal>
  );
}

export interface CommentThreadProps {
  recipeId: string;
  thread: CommentThreadDto;
  /** The caller may post (signed in): shows the Reply buttons. */
  canComment: boolean;
}

/** A root comment with its replies in one flat list (oldest first) and an inline reply form at the bottom. */
export function CommentThread({ recipeId, thread, canComment }: CommentThreadProps) {
  const [replyTo, setReplyTo] = useState<CommentDto | null>(null);
  const [editingId, setEditingId] = useState<string | null>(null);
  const [deleting, setDeleting] = useState<CommentDto | null>(null);

  const renderItem = (comment: CommentDto, isReply: boolean) => (
    <CommentItem
      comment={comment}
      isReply={isReply}
      {...(canComment && !comment.isRemoved
        ? {
            onReply: () => {
              setEditingId(null);
              setReplyTo(comment);
            },
          }
        : {})}
      {...(comment.canEdit
        ? {
            onEdit: () => {
              setReplyTo(null);
              setEditingId(comment.id);
            },
          }
        : {})}
      {...(comment.canDelete
        ? {
            onDelete: () => {
              setDeleting(comment);
            },
          }
        : {})}
      {...(editingId === comment.id
        ? {
            editor: (
              <EditForm
                recipeId={recipeId}
                comment={comment}
                onDone={() => {
                  setEditingId(null);
                }}
              />
            ),
          }
        : {})}
    />
  );

  return (
    <li className={styles.thread} data-cy="recipe-comment-thread">
      {renderItem(thread.root, false)}
      {thread.replies.length > 0 ? (
        <ol className={styles.replies} data-cy="recipe-comment-replies">
          {thread.replies.map((reply) => (
            <li key={reply.id} className={styles.reply}>
              {renderItem(reply, true)}
            </li>
          ))}
        </ol>
      ) : null}
      {replyTo !== null ? (
        <ReplyForm
          key={replyTo.id}
          recipeId={recipeId}
          target={replyTo}
          onDone={() => {
            setReplyTo(null);
          }}
        />
      ) : null}
      <DeleteDialog
        recipeId={recipeId}
        comment={deleting}
        onClose={() => {
          setDeleting(null);
        }}
      />
    </li>
  );
}
