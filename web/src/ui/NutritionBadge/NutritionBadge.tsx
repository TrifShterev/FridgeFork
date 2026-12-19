import { useTranslation } from 'react-i18next';
import { cx } from '../cx';
import { formatNumber, type CardNutrition } from '../nutritionFormat';
import { VisuallyHidden } from '../VisuallyHidden/VisuallyHidden';
import styles from './NutritionBadge.module.css';

export interface NutritionBadgeProps {
  /** Null or undefined renders nothing (feature off, Low, Unavailable, no value). */
  nutrition: CardNutrition | null | undefined;
  className?: string;
  /** Selector (default "nutrition-badge"). */
  'data-cy'?: string;
}

/** "420 kcal" pill (per serving). Medium adds "≈" (read as "approximately") and an "Estimated" title. */
export function NutritionBadge({ nutrition, className, 'data-cy': dataCy = 'nutrition-badge' }: NutritionBadgeProps) {
  const { t, i18n } = useTranslation();
  if (!nutrition) return null;
  const estimated = nutrition.status === 'medium';
  const value = formatNumber(i18n.language, nutrition.kcal);
  return (
    <span
      className={cx(styles.badge, estimated && styles.estimated, className)}
      title={estimated ? t('nutrition.estimated') : undefined}
      data-cy={dataCy}
    >
      {estimated ? (
        <>
          <span aria-hidden="true">≈ </span>
          <VisuallyHidden>{t('nutrition.approximately')} </VisuallyHidden>
        </>
      ) : null}
      {t('nutrition.kcalValue', { value })}
      <VisuallyHidden> {t('nutrition.perServingShort')}</VisuallyHidden>
    </span>
  );
}
