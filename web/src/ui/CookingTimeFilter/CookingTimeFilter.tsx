import { useId } from 'react';
import { useTranslation } from 'react-i18next';
import { COOKING_TIMES, type CookingTime } from '../../lib/cookingTime';
import { cx } from '../cx';
import { Select } from '../Select/Select';
import styles from './CookingTimeFilter.module.css';

export interface CookingTimeFilterProps {
  value: CookingTime;
  onChange: (time: CookingTime) => void;
  /** `chips` is a radio group of pills (guest pages); `select` is a labelled dropdown (admin filter bars). */
  variant?: 'chips' | 'select';
  /** Hero placement: pills sit on a tinted surface. */
  onSurface?: boolean;
  /** One line of chips with the label only for assistive tech (the Suggestions page). */
  compact?: boolean;
  className?: string;
  /** Root selector. Chip options get `cooking-time-option-<bucket>`. */
  'data-cy'?: string;
}

/** The "Cooking time" filter: one component, two presentations, the same buckets and labels everywhere. */
export function CookingTimeFilter({
  value,
  onChange,
  variant = 'chips',
  onSurface = false,
  compact = false,
  className,
  'data-cy': dataCy,
}: CookingTimeFilterProps) {
  const { t } = useTranslation();
  const name = useId();

  if (variant === 'select') {
    return (
      <Select
        label={t('cookingTime.label')}
        value={value}
        options={COOKING_TIMES.map((time) => ({ value: time, label: t(`cookingTime.option.${time}`) }))}
        onChange={(event) => {
          const next = COOKING_TIMES.find((candidate) => candidate === event.target.value);
          if (next) onChange(next);
        }}
        {...(className ? { className } : {})}
        data-cy={dataCy}
      />
    );
  }

  return (
    <div
      role="radiogroup"
      aria-label={t('cookingTime.label')}
      className={cx(styles.group, onSurface && styles.onSurface, compact && styles.compact, className)}
      data-cy={dataCy}
    >
      <span className={styles.label} aria-hidden="true">
        {t('cookingTime.label')}
      </span>
      <div className={styles.options}>
        {COOKING_TIMES.map((time) => (
          <label key={time} className={styles.option}>
            <input
              type="radio"
              name={name}
              value={time}
              checked={value === time}
              className={styles.input}
              onChange={() => {
                onChange(time);
              }}
              data-cy={`cooking-time-option-${time}`}
            />
            <span className={styles.pill}>{t(`cookingTime.option.${time}`)}</span>
          </label>
        ))}
      </div>
    </div>
  );
}
