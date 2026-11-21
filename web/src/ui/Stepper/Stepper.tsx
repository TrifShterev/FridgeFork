import { useTranslation } from 'react-i18next';
import { cx } from '../cx';
import { MinusIcon, PlusIcon } from '../Icon/icons';
import styles from './Stepper.module.css';

export interface StepperProps {
  value: number;
  onChange: (value: number) => void;
  min?: number;
  max?: number;
  step?: number;
  /** Accessible name of the group, e.g. "Servings". */
  label: string;
  /** Visible value text, e.g. (n) => t('recipeCard.servings', { count: n }). Defaults to the number. */
  formatValue?: (value: number) => string;
  decrementLabel?: string;
  incrementLabel?: string;
  disabled?: boolean;
  className?: string;
  /** Root selector. Buttons: `${data-cy}-decrement` / `${data-cy}-increment`; value: `${data-cy}-value`. */
  'data-cy'?: string;
}

/** "− 4 servings +" number stepper. The value is announced politely when it changes. */
export function Stepper({
  value,
  onChange,
  min = 1,
  max = 99,
  step = 1,
  label,
  formatValue,
  decrementLabel,
  incrementLabel,
  disabled = false,
  className,
  'data-cy': dataCy,
}: StepperProps) {
  const { t } = useTranslation();
  const sel = (suffix: string) => (dataCy ? `${dataCy}-${suffix}` : undefined);
  const canDecrement = !disabled && value - step >= min;
  const canIncrement = !disabled && value + step <= max;

  return (
    <div role="group" aria-label={label} className={cx(styles.stepper, className)} data-cy={dataCy}>
      <button
        type="button"
        className={styles.step}
        onClick={() => {
          if (canDecrement) onChange(Math.max(min, value - step));
        }}
        aria-disabled={!canDecrement || undefined}
        aria-label={decrementLabel ?? t('stepper.decrease')}
        data-cy={sel('decrement')}
      >
        <MinusIcon />
      </button>
      <output className={styles.value} aria-live="polite" data-cy={sel('value')}>
        {formatValue ? formatValue(value) : value}
      </output>
      <button
        type="button"
        className={styles.step}
        onClick={() => {
          if (canIncrement) onChange(Math.min(max, value + step));
        }}
        aria-disabled={!canIncrement || undefined}
        aria-label={incrementLabel ?? t('stepper.increase')}
        data-cy={sel('increment')}
      >
        <PlusIcon />
      </button>
    </div>
  );
}
