import { useId } from 'react';
import { cx } from '../cx';
import styles from './ProgressBar.module.css';

export interface ProgressBarProps {
  value: number;
  max: number;
  /** Visible label, e.g. "Recipes". Also the accessible name. */
  label: string;
  /** Visible value text, e.g. "3/3". Defaults to `${value}/${max}`. */
  valueText?: string;
  /** Status line under the bar, e.g. "Enough for 3 recipes". */
  hint?: string;
  tone?: 'success' | 'accent';
  className?: string;
  /** Root selector. Bar: `${data-cy}-bar`, hint: `${data-cy}-hint`. */
  'data-cy'?: string;
}

/** Labelled progress bar on the native <progress> element (no inline styles needed). */
export function ProgressBar({ value, max, label, valueText, hint, tone = 'success', className, 'data-cy': dataCy }: ProgressBarProps) {
  const labelId = useId();
  const hintId = useId();
  const clamped = Math.min(Math.max(value, 0), max);
  const text = valueText ?? `${clamped}/${max}`;
  const sel = (suffix: string) => (dataCy ? `${dataCy}-${suffix}` : undefined);

  return (
    <div className={cx(styles.root, styles[tone], className)} data-cy={dataCy}>
      <div className={styles.header}>
        <span id={labelId}>{label}</span>
        <span aria-hidden="true">{text}</span>
      </div>
      <progress
        className={styles.bar}
        value={clamped}
        max={max}
        aria-labelledby={labelId}
        aria-valuetext={text}
        aria-describedby={hint ? hintId : undefined}
        data-cy={sel('bar')}
      />
      {hint ? (
        <span id={hintId} className={styles.hint} data-cy={sel('hint')}>
          {hint}
        </span>
      ) : null}
    </div>
  );
}
