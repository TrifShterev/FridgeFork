import { useTranslation } from 'react-i18next';
import type { AdminRecipeReviewReasonDto } from '../../../api/generated/model/adminRecipeReviewReasonDto';
import { useLanguage } from '../../../i18n/useLanguage';
import { reviewReasonText } from './recipeReviewText';
import styles from './NutritionRecipes.module.css';

interface ReviewReasonsProps {
  reasons: readonly AdminRecipeReviewReasonDto[];
  servings: number | null;
  'data-cy': string;
}

/** The plausibility rules that fired, in words. */
export function ReviewReasons({ reasons, servings, 'data-cy': dataCy }: ReviewReasonsProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  return (
    <ul className={styles.reasons} data-cy={dataCy}>
      {reasons.map((reason) => (
        <li key={reason.rule} data-cy={`${dataCy}-item`} data-rule={reason.rule}>
          {reviewReasonText(t, lang, reason, servings)}
        </li>
      ))}
    </ul>
  );
}
