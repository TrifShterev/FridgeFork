import { useId, type Ref, type SelectHTMLAttributes } from 'react';
import { cx } from '../cx';
import styles from './Select.module.css';

export interface SelectOption {
  value: string;
  label: string;
}

export interface SelectProps extends Omit<SelectHTMLAttributes<HTMLSelectElement>, 'size' | 'children'> {
  label: string;
  options: readonly SelectOption[];
  hint?: string;
  ref?: Ref<HTMLSelectElement>;
  /** Select selector. */
  'data-cy'?: string;
}

/** Labelled native select (keyboard and screen-reader support for free), styled like Input. */
export function Select({ label, options, hint, id, className, ref, 'data-cy': dataCy, ...rest }: SelectProps) {
  const autoId = useId();
  const selectId = id ?? autoId;
  const hintId = hint ? `${selectId}-hint` : undefined;

  return (
    <div className={cx(styles.field, className)}>
      <label htmlFor={selectId} className={styles.label}>
        {label}
      </label>
      <select {...rest} ref={ref} id={selectId} className={styles.select} aria-describedby={hintId} data-cy={dataCy}>
        {options.map((option) => (
          <option key={option.value} value={option.value}>
            {option.label}
          </option>
        ))}
      </select>
      {hint ? (
        <span id={hintId} className={styles.hint}>
          {hint}
        </span>
      ) : null}
    </div>
  );
}
