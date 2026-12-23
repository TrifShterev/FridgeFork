import { useId, type Ref, type SelectHTMLAttributes } from 'react';
import { cx } from '../cx';
import styles from './Select.module.css';

export interface SelectOption {
  value: string;
  label: string;
  /** A disabled option can be shown (as a placeholder) but not chosen. */
  disabled?: boolean;
}

export interface SelectOptionGroup {
  label: string;
  options: readonly SelectOption[];
}

export interface SelectProps extends Omit<SelectHTMLAttributes<HTMLSelectElement>, 'size' | 'children'> {
  label: string;
  options: readonly SelectOption[];
  /** Labelled `<optgroup>`s shown after `options`. */
  groups?: readonly SelectOptionGroup[];
  hint?: string;
  /** Error text; also sets aria-invalid. */
  error?: string;
  ref?: Ref<HTMLSelectElement>;
  /** Select selector; the error text gets `${data-cy}-error`. */
  'data-cy'?: string;
}

function renderOption(option: SelectOption) {
  return (
    <option key={option.value} value={option.value} disabled={option.disabled}>
      {option.label}
    </option>
  );
}

/** Labelled native select (keyboard and screen-reader support for free), styled like Input. */
export function Select({ label, options, groups, hint, error, id, className, ref, required, 'data-cy': dataCy, ...rest }: SelectProps) {
  const autoId = useId();
  const selectId = id ?? autoId;
  const hintId = hint ? `${selectId}-hint` : undefined;
  const errorId = error ? `${selectId}-error` : undefined;
  const describedBy = cx(hintId, errorId) || undefined;

  return (
    <div className={cx(styles.field, className)}>
      <label htmlFor={selectId} className={styles.label}>
        {label}
        {required ? (
          <span className={styles.required} aria-hidden="true">
            {' *'}
          </span>
        ) : null}
      </label>
      <select
        {...rest}
        ref={ref}
        id={selectId}
        required={required}
        className={styles.select}
        aria-invalid={error ? true : undefined}
        aria-describedby={describedBy}
        data-cy={dataCy}
      >
        {options.map(renderOption)}
        {groups?.map((group) => (
          <optgroup key={group.label} label={group.label}>
            {group.options.map(renderOption)}
          </optgroup>
        ))}
      </select>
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
