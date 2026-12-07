import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { DIETS, type DietId } from '../../lib/diets';
import { cx } from '../cx';
import { DietAllergyNote } from '../DietAllergyNote/DietAllergyNote';
import styles from './DietFilter.module.css';

export interface DietFilterProps {
  value: readonly DietId[];
  onChange: (diets: DietId[]) => void;
  /** Hero placement: pills sit on a tinted surface. */
  onSurface?: boolean;
  /** One line of chips with the legend only for assistive tech (the Suggestions page). */
  compact?: boolean;
  className?: string;
  /** Root selector. Options get `diet-option-<id>`, the info link `diet-filter-info`. */
  'data-cy'?: string;
}

/** Multi-select diet pills: a recipe must fit every chosen diet. */
export function DietFilter({ value, onChange, onSurface = false, compact = false, className, 'data-cy': dataCy }: DietFilterProps) {
  const { t } = useTranslation();
  const lang = useLanguage();

  return (
    <fieldset className={cx(styles.group, onSurface && styles.onSurface, compact && styles.compact, className)} data-cy={dataCy}>
      <legend className={styles.label}>{t('dietFilter.legend')}</legend>
      <div className={styles.options}>
        {DIETS.map((diet) => {
          const checked = value.includes(diet);
          return (
            <label key={diet} className={styles.option}>
              <input
                type="checkbox"
                value={diet}
                checked={checked}
                className={styles.input}
                onChange={() => {
                  onChange(checked ? value.filter((d) => d !== diet) : [...value, diet]);
                }}
                data-cy={`diet-option-${diet}`}
              />
              <span className={styles.pill}>{t(`diets.${diet}.title`)}</span>
            </label>
          );
        })}
      </div>
      <Link to={paths.diets(lang)} className={styles.info} data-cy="diet-filter-info">
        {t('dietFilter.info')}
      </Link>
      <DietAllergyNote compact />
    </fieldset>
  );
}
