import { useId, type InputHTMLAttributes, type Ref } from 'react';
import { cx } from '../cx';
import { VisuallyHidden } from '../VisuallyHidden/VisuallyHidden';
import styles from './DateInput.module.css';

export interface DateInputProps extends Omit<InputHTMLAttributes<HTMLInputElement>, 'size' | 'type' | 'value' | 'onChange'> {
  label: string;
  /** `yyyy-MM-dd`, or '' for no date. */
  value: string;
  onValueChange: (value: string) => void;
  /** `yyyy-MM-dd` bounds. */
  min?: string;
  max?: string;
  /** Keep the label for screen readers only (compact rows). */
  hideLabel?: boolean;
  hint?: string;
  /** Error text; also sets aria-invalid. */
  error?: string;
  ref?: Ref<HTMLInputElement>;
  /** Input selector; the error text gets `${data-cy}-error`. */
  'data-cy'?: string;
}

/** Labelled calendar date field (native picker, so it follows the browser's keyboard and touch behaviour). */
export function DateInput({
  label,
  value,
  onValueChange,
  hideLabel = false,
  hint,
  error,
  id,
  className,
  ref,
  'data-cy': dataCy,
  'aria-describedby': describedByProp,
  ...rest
}: DateInputProps) {
  const autoId = useId();
  const inputId = id ?? autoId;
  const hintId = hint ? `${inputId}-hint` : undefined;
  const errorId = error ? `${inputId}-error` : undefined;
  const describedBy = cx(describedByProp, hintId, errorId) || undefined;
  return (
    <div className={cx(styles.field, className)}>
      <label htmlFor={inputId} className={styles.label}>
        {hideLabel ? <VisuallyHidden>{label}</VisuallyHidden> : label}
      </label>
      <input
        {...rest}
        ref={ref}
        id={inputId}
        type="date"
        className={styles.input}
        value={value}
        aria-invalid={error ? true : rest['aria-invalid']}
        aria-describedby={describedBy}
        onChange={(event) => {
          onValueChange(event.target.value);
        }}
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
