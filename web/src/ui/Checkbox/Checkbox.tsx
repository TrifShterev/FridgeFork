import { useEffect, useId, useRef, type ReactNode } from 'react';
import { cx } from '../cx';
import { CheckIcon } from '../Icon/icons';
import styles from './Checkbox.module.css';

export interface CheckboxProps {
  checked: boolean;
  /** Called with the new state when the user toggles the box (click on the box or the label, or Space). */
  onChange: (checked: boolean) => void;
  /** Visible label. It is the accessible name, and clicking it toggles the box. */
  label: ReactNode;
  /**
   * Secondary text under the label (amounts, sources). It sits outside the `<label>`, so it is
   * announced as the description and may hold links without nesting them in the label.
   */
  description?: ReactNode;
  /** Error text under the box; also sets aria-invalid. */
  error?: string;
  /** Mixed state (some of a group are ticked): shown as a dash; the next click calls onChange(true). */
  indeterminate?: boolean;
  disabled?: boolean;
  id?: string;
  /** Extra ids to describe the checkbox; the description id is added to them. */
  'aria-describedby'?: string;
  className?: string;
  /** Selector for the native input; the label gets `${data-cy}-label`, the description `${data-cy}-description`, the error `${data-cy}-error`. */
  'data-cy'?: string;
}

/** A native checkbox in a 44px hit target, with a styled box, a tick and a visible focus ring. */
export function Checkbox({
  checked,
  onChange,
  label,
  description,
  error,
  indeterminate = false,
  disabled = false,
  id,
  'aria-describedby': ariaDescribedBy,
  className,
  'data-cy': dataCy,
}: CheckboxProps) {
  const autoId = useId();
  const inputRef = useRef<HTMLInputElement>(null);
  useEffect(() => {
    if (inputRef.current) inputRef.current.indeterminate = indeterminate && !checked;
  }, [indeterminate, checked]);
  const inputId = id ?? autoId;
  const descriptionId = description ? `${inputId}-description` : undefined;
  const errorId = error ? `${inputId}-error` : undefined;
  const describedBy = cx(ariaDescribedBy, descriptionId, errorId) || undefined;

  return (
    <div className={cx(styles.root, className)}>
      <label className={cx(styles.row, disabled && styles.disabled)} data-cy={dataCy ? `${dataCy}-label` : undefined}>
        {/* The native input sits over the box: it stays clickable, focusable and Space-operable. */}
        <input
          ref={inputRef}
          type="checkbox"
          id={inputId}
          className={styles.input}
          checked={checked}
          disabled={disabled}
          aria-describedby={describedBy}
          aria-invalid={error ? true : undefined}
          onChange={(event) => {
            onChange(event.target.checked);
          }}
          data-cy={dataCy}
        />
        <span className={styles.box} aria-hidden="true">
          <CheckIcon size={16} className={styles.tick} />
        </span>
        <span className={styles.label}>{label}</span>
      </label>
      {description ? (
        <div id={descriptionId} className={styles.description} data-cy={dataCy ? `${dataCy}-description` : undefined}>
          {description}
        </div>
      ) : null}
      {error ? (
        <div id={errorId} className={styles.error} data-cy={dataCy ? `${dataCy}-error` : undefined}>
          {error}
        </div>
      ) : null}
    </div>
  );
}
