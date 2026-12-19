import { useTranslation } from 'react-i18next';
import type { NutritionPreviewResponse } from '../../../api/generated/model/nutritionPreviewResponse';
import type { NutritionPreviewResultDto } from '../../../api/generated/model/nutritionPreviewResultDto';
import { useLanguage } from '../../../i18n/useLanguage';
import { Button } from '../../../ui/Button/Button';
import { Tag } from '../../../ui/Tag/Tag';
import userStyles from '../AdminUsers.module.css';
import { formatNumber } from './nutritionHelpers';
import styles from './Nutrition.module.css';

interface PreviewProps {
  /** The already translated name of the change that would be saved. */
  summary: string;
  loading: boolean;
  error: string | null;
  data: NutritionPreviewResponse | null;
  applying: boolean;
  onApply: () => void;
  onCancel: () => void;
}

function Result({ result }: { result: NutritionPreviewResultDto }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  return (
    <span>
      {result.perServing?.energyKcal == null
        ? t('admin.nutrition.preview.noValue')
        : t('admin.nutrition.preview.kcal', { value: formatNumber(lang, result.perServing.energyKcal, 0) })}{' '}
      <span className={styles.meta}>
        {t('admin.nutrition.preview.lines', { done: result.linesCalculated, total: result.linesTotal })}
      </span>{' '}
      <Tag tone={result.status === 'high' ? 'success' : result.status === 'unavailable' ? 'missing' : 'notice'}>
        {t(`admin.nutrition.preview.status.${result.status}`)}
      </Tag>
    </span>
  );
}

/** The read-only before / after of a change on up to five recipes. Nothing is saved until the admin applies it. */
export function NutritionPreview({ summary, loading, error, data, applying, onApply, onCancel }: PreviewProps) {
  const { t } = useTranslation();
  return (
    <section className={styles.preview} aria-labelledby="nutrition-preview-title" data-cy="nutrition-preview">
      <h3 id="nutrition-preview-title">{t('admin.nutrition.preview.title')}</h3>
      <p className={styles.meta} data-cy="nutrition-preview-summary">
        {summary}
      </p>
      {loading ? (
        <p role="status" data-cy="nutrition-preview-loading">
          {t('common.loading')}
        </p>
      ) : null}
      {error === null ? null : (
        <p className={userStyles.formError} role="alert" data-cy="nutrition-preview-error">
          {error}
        </p>
      )}
      {data === null ? null : data.recipes.length === 0 ? (
        <p className={styles.meta} data-cy="nutrition-preview-empty">
          {t('admin.nutrition.preview.empty')}
        </p>
      ) : (
        <ul className={styles.previewRecipe} data-cy="nutrition-preview-recipes">
          {data.recipes.map((recipe) => (
            <li key={recipe.recipeId} data-cy="nutrition-preview-recipe">
              <strong>{recipe.title}</strong>
              <div>
                <Result result={recipe.before} /> <span className={styles.arrow}>{t('admin.nutrition.preview.becomes')}</span>{' '}
                <Result result={recipe.after} />
              </div>
            </li>
          ))}
        </ul>
      )}
      <div className={styles.actions}>
        <Button variant="primary" loading={applying} disabled={loading || applying} onClick={onApply} data-cy="nutrition-preview-apply">
          {t('admin.nutrition.preview.apply')}
        </Button>
        <Button variant="ghost" disabled={applying} onClick={onCancel} data-cy="nutrition-preview-cancel">
          {t('common.cancel')}
        </Button>
      </div>
    </section>
  );
}
