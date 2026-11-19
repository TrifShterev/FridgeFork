import { useEffect, useRef, useState, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '../../ui/Button/Button';
import { Textarea } from '../../ui/Textarea/Textarea';
import { UnsavedChangesDialog } from '../../ui/UnsavedChanges/UnsavedChangesDialog';
import { useUnsavedChangesGuard } from '../../ui/UnsavedChanges/useUnsavedChangesGuard';
import styles from './Comments.module.css';

export const COMMENT_MAX_LENGTH = 2000;

export interface CommentFormProps {
  /** Selector prefix: the form is `${cy}-form`, the field `${cy}-input`, the buttons `${cy}-submit` / `${cy}-cancel`. */
  cy: string;
  /** Visible (and accessible) field label. */
  label: string;
  submitLabel: string;
  initialBody?: string;
  /** Sending: disables the buttons and shows the spinner. */
  pending: boolean;
  /** Server validation message to show under the field. */
  error?: string | undefined;
  /** Shows a Cancel button (reply and edit forms). */
  onCancel?: () => void;
  /** Moves focus into the field when the form appears (reply and edit forms). */
  focusOnOpen?: boolean;
  /** Called with the trimmed text. The parent clears the form (by changing its `key`) or closes it on success. */
  onSubmit: (body: string) => void;
}

/** A comment field with a character counter and Send / Cancel buttons. The text is plain text (max 2,000 characters). */
export function CommentForm({
  cy,
  label,
  submitLabel,
  initialBody = '',
  pending,
  error,
  onCancel,
  focusOnOpen = false,
  onSubmit,
}: CommentFormProps) {
  const { t } = useTranslation();
  const [body, setBody] = useState(initialBody);
  const fieldRef = useRef<HTMLTextAreaElement>(null);
  const trimmed = body.trim();
  // Unsent text asks before it is lost: on Cancel, and when the page is left.
  const dirty = body.trim() !== initialBody.trim();
  const guard = useUnsavedChangesGuard(dirty);
  const [confirmingCancel, setConfirmingCancel] = useState(false);

  useEffect(() => {
    if (focusOnOpen) fieldRef.current?.focus();
  }, [focusOnOpen]);

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    if (trimmed === '' || pending) return;
    onSubmit(trimmed);
  };

  return (
    <form className={styles.form} onSubmit={submit} noValidate data-cy={`${cy}-form`}>
      <Textarea
        ref={fieldRef}
        label={label}
        value={body}
        rows={3}
        maxLength={COMMENT_MAX_LENGTH}
        onChange={(event) => {
          setBody(event.target.value);
        }}
        hint={t('comments.counter', { count: body.length, max: COMMENT_MAX_LENGTH })}
        {...(error ? { error } : {})}
        data-cy={`${cy}-input`}
      />
      <div className={styles.formActions}>
        {onCancel ? (
          <Button variant="outline" size="sm" onClick={() => {
              if (dirty) setConfirmingCancel(true);
              else onCancel();
            }}
            disabled={pending} data-cy={`${cy}-cancel`}>
            {t('common.cancel')}
          </Button>
        ) : null}
        <Button type="submit" variant="primary" size="sm" loading={pending} disabled={trimmed === ''} data-cy={`${cy}-submit`}>
          {submitLabel}
        </Button>
      </div>
      {guard.dialog}
      <UnsavedChangesDialog
        open={confirmingCancel}
        onStay={() => {
          setConfirmingCancel(false);
        }}
        onLeave={() => {
          setConfirmingCancel(false);
          onCancel?.();
        }}
      />
    </form>
  );
}
