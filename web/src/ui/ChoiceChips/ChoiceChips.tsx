import { useId } from 'react';
import { cx } from '../cx';
import styles from './ChoiceChips.module.css';

export interface ChoiceChipOption<TValue extends string> {
  value: TValue;
  label: string;
  /** Selector of this option's radio input. */
  'data-cy'?: string;
}

export interface ChoiceChipsProps<TValue extends string> {
  /** Visible label above the chips; also the accessible name of the group. */
  label: string;
  options: readonly ChoiceChipOption<TValue>[];
  value: TValue;
  onChange: (value: TValue) => void;
  /** Marks the group as required (adds the ARIA state; the caller shows any text). */
  required?: boolean;
  invalid?: boolean;
  /** Id of an element that describes the group (hint or error). */
  describedBy?: string;
  className?: string;
  /** Group selector. */
  'data-cy'?: string;
}

/** A single-select group shown as pills: native radios (arrow keys, form semantics) with the pill as their face. */
export function ChoiceChips<TValue extends string>({
  label,
  options,
  value,
  onChange,
  required,
  invalid,
  describedBy,
  className,
  'data-cy': dataCy,
}: ChoiceChipsProps<TValue>) {
  const name = useId();
  const labelId = useId();
  return (
    <div
      role="radiogroup"
      aria-labelledby={labelId}
      aria-required={required ? true : undefined}
      aria-invalid={invalid ? true : undefined}
      aria-describedby={describedBy}
      className={cx(styles.group, className)}
      data-cy={dataCy}
    >
      <span id={labelId} className={styles.label}>
        {label}
      </span>
      <div className={styles.options}>
        {options.map((option) => (
          <label key={option.value} className={styles.option}>
            <input
              type="radio"
              name={name}
              value={option.value}
              checked={value === option.value}
              className={styles.input}
              onChange={() => {
                onChange(option.value);
              }}
              data-cy={option['data-cy']}
            />
            <span className={styles.pill}>{option.label}</span>
          </label>
        ))}
      </div>
    </div>
  );
}
