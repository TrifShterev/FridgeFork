import { useId, type InputHTMLAttributes, type ReactNode, type Ref } from 'react';
import { cx } from '../cx';
import styles from './Input.module.css';

export interface InputProps extends Omit<InputHTMLAttributes<HTMLInputElement>, 'size'> {
  label: string;
  /** Extra content on the label row, e.g. a "Forgot password?" link. */
  labelAside?: ReactNode;
  hint?: string;
  /** Error text; also sets aria-invalid. */
  error?: string;
  ref?: Ref<HTMLInputElement>;
  /** Input selector; the error text gets `${data-cy}-error` unless `errorDataCy` is given. */
  'data-cy'?: string;
  errorDataCy?: string;
  /** Selector of the hint text, when a test reads it. */
  hintDataCy?: string;
}

/** Labelled text input with optional hint and error, wired with aria-describedby. */
export function Input({ label, labelAside, hint, error, id, className, ref, required, 'data-cy': dataCy, errorDataCy, hintDataCy, ...rest }: InputProps) {
  const autoId = useId();
  const inputId = id ?? autoId;
  const hintId = hint ? `${inputId}-hint` : undefined;
  const errorId = error ? `${inputId}-error` : undefined;
  const describedBy = cx(hintId, errorId) || undefined;

  return (
    <div className={cx(styles.field, className)}>
      <div className={styles.labelRow}>
        <label htmlFor={inputId} className={styles.label}>
          {label}
          {required ? (
            <span className={styles.required} aria-hidden="true">
              {' *'}
            </span>
          ) : null}
        </label>
        {labelAside}
      </div>
      <input
        {...rest}
        ref={ref}
        id={inputId}
        required={required}
        className={styles.input}
        aria-invalid={error ? true : undefined}
        aria-describedby={describedBy}
        data-cy={dataCy}
      />
      {hint ? (
        <span id={hintId} className={styles.hint} data-cy={hintDataCy}>
          {hint}
        </span>
      ) : null}
      {error ? (
        <span id={errorId} className={styles.error} data-cy={errorDataCy ?? (dataCy ? `${dataCy}-error` : undefined)}>
          {error}
        </span>
      ) : null}
    </div>
  );
}
