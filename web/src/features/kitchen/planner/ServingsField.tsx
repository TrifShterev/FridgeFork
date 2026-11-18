import { useTranslation } from 'react-i18next';
import { Button } from '../../../ui/Button/Button';
import { Stepper } from '../../../ui/Stepper/Stepper';
import styles from './Planner.module.css';

/** The most servings the API takes for one planned entry. */
export const MAX_PLAN_SERVINGS = 24;
/** The count offered when the user starts choosing their own servings. */
const STARTING_SERVINGS = 4;

export interface ServingsFieldProps {
  /** null: the recipe's own servings. */
  value: number | null;
  onChange: (value: number | null) => void;
  /** Selector prefix: `-set`, `-reset`, and the stepper's `-stepper`. */
  'data-cy': string;
}

/** Optional servings for a planned entry: the recipe's own, or a number chosen with a stepper. */
export function ServingsField({ value, onChange, 'data-cy': dataCy }: ServingsFieldProps) {
  const { t } = useTranslation();
  if (value === null) {
    return (
      <div className={styles.servingsField}>
        <span className={styles.fieldLabel}>{t('kitchen.planner.servings')}</span>
        <div className={styles.servingsRow}>
          <span className={styles.muted}>{t('kitchen.planner.servingsDefault')}</span>
          <Button
            variant="outline"
            size="sm"
            onClick={() => {
              onChange(STARTING_SERVINGS);
            }}
            data-cy={`${dataCy}-set`}
          >
            {t('kitchen.planner.servingsSet')}
          </Button>
        </div>
      </div>
    );
  }
  return (
    <div className={styles.servingsField}>
      <span className={styles.fieldLabel}>{t('kitchen.planner.servings')}</span>
      <div className={styles.servingsRow}>
        <Stepper
          value={value}
          onChange={onChange}
          min={1}
          max={MAX_PLAN_SERVINGS}
          label={t('kitchen.planner.servings')}
          formatValue={(count) => t('recipeCard.servings', { count })}
          data-cy={`${dataCy}-stepper`}
        />
        <Button
          variant="ghost"
          size="sm"
          onClick={() => {
            onChange(null);
          }}
          data-cy={`${dataCy}-reset`}
        >
          {t('kitchen.planner.servingsReset')}
        </Button>
      </div>
    </div>
  );
}
