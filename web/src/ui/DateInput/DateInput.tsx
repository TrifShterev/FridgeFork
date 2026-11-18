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
  ref?: Ref<HTMLInputElement>;
  'data-cy'?: string;
}

/** Labelled calendar date field (native picker, so it follows the browser's keyboard and touch behaviour). */
export function DateInput({ label, value, onValueChange, hideLabel = false, id, className, ref, 'data-cy': dataCy, ...rest }: DateInputProps) {
  const autoId = useId();
  const inputId = id ?? autoId;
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
        onChange={(event) => {
          onValueChange(event.target.value);
        }}
        data-cy={dataCy}
      />
    </div>
  );
}
