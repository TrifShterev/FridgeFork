import { useId, type Ref, type TextareaHTMLAttributes } from 'react';
import { cx } from '../cx';
import styles from './Textarea.module.css';

export interface TextareaProps extends TextareaHTMLAttributes<HTMLTextAreaElement> {
  label: string;
  hint?: string;
  error?: string;
  ref?: Ref<HTMLTextAreaElement>;
  /** Textarea selector; the error text gets `${data-cy}-error`. */
  'data-cy'?: string;
}

/** Labelled multi-line text field. Content is plain text only. */
export function Textarea({ label, hint, error, id, className, ref, rows = 3, required, 'data-cy': dataCy, ...rest }: TextareaProps) {
  const autoId = useId();
  const fieldId = id ?? autoId;
  const hintId = hint ? `${fieldId}-hint` : undefined;
  const errorId = error ? `${fieldId}-error` : undefined;
  const describedBy = cx(hintId, errorId) || undefined;

  return (
    <div className={cx(styles.field, className)}>
      <label htmlFor={fieldId} className={styles.label}>
        {label}
        {required ? (
          <span className={styles.required} aria-hidden="true">
            {' *'}
          </span>
        ) : null}
      </label>
      <textarea
        {...rest}
        ref={ref}
        id={fieldId}
        required={required}
        rows={rows}
        className={styles.textarea}
        aria-invalid={error ? true : undefined}
        aria-describedby={describedBy}
        data-cy={dataCy}
      />
      {hint ? (
        <span id={hintId} className={styles.hint}>
          {hint}
        </span>
      ) : null}
      {error ? (
        <span id={errorId} className={styles.error} data-cy={dataCy ? `${dataCy}-error` : undefined}>
          {error}
        </span>
      ) : null}
    </div>
  );
}
