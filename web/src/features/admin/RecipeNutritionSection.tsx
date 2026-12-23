import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import {
  useGetAdminRecipeNutrition,
  useSetRecipeNutritionHidden,
} from '../../api/generated/endpoints/admin/admin';
import { isApiError } from '../../api/problem';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { formatDateTime } from '../../ui/format';
import { NutritionPanel } from '../../ui/NutritionPanel/NutritionPanel';
import { Skeleton } from '../../ui/Skeleton/Skeleton';
import { Tag } from '../../ui/Tag/Tag';
import { formatNumber } from './nutrition/nutritionHelpers';
import { describeReviewError } from './nutrition/recipeReviewText';
import { ReviewReasons } from './nutrition/ReviewReasons';
import { invalidateRecipeNutrition, useRecipeReview, type RecipeReviewOutcome } from './nutrition/useRecipeReview';
import { describeAdminError } from './adminErrors';
import { RecipeDishType } from './RecipeDishType';
import styles from './Admin.module.css';
import reviewStyles from './nutrition/NutritionRecipes.module.css';
import recipeStyles from './AdminRecipes.module.css';
import sectionStyles from './RecipeNutritionSection.module.css';

const KNOWN_REASONS: ReadonlySet<string> = new Set([
  'noAmount',
  'notMapped',
  'noMatch',
  'foodRetired',
  'foodEnergyFlagged',
  'dishNotConfirmed',
  'foodWithoutEnergy',
  'noDensity',
  'noUnitWeight',
  'optional',
]);

interface RecipeNutritionSectionProps {
  recipeId: string;
}

/** Admin+ only (the caller checks `canReviewNutrition`): the stored nutrition of one recipe, with the public hide toggle. */
export function RecipeNutritionSection({ recipeId }: RecipeNutritionSectionProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const queryClient = useQueryClient();
  const query = useGetAdminRecipeNutrition(recipeId, { lang }, { query: { staleTime: 0 } });
  const hide = useSetRecipeNutritionHidden({
    mutation: {
      // Refetch is simpler than an optimistic update, and shows the server's hiddenBy / hiddenAt.
      onSettled: () => invalidateRecipeNutrition(queryClient, recipeId),
    },
  });
  const [outcome, setOutcome] = useState<RecipeReviewOutcome | null>(null);
  const review = useRecipeReview(recipeId, setOutcome);

  // 404: the recipe is unknown to the nutrition store; show nothing.
  if (query.error && isApiError(query.error) && query.error.status === 404) return null;

  const data = query.data;
  const accepted = data?.needsReview === false && data.acceptedAt !== null;
  const notCalculatedFailure =
    hide.error && isApiError(hide.error) && hide.error.status === 409 && hide.error.problem.code === 'nutrition-not-calculated';

  return (
    <section
      className={recipeStyles.section}
      aria-label={t('admin.form.nutrition.title')}
      aria-busy={query.isPending}
      data-cy="admin-recipe-nutrition"
    >
      <h2 className={recipeStyles.sectionTitle}>{t('admin.form.nutrition.title')}</h2>

      {query.isPending ? <Skeleton shape="block" /> : null}
      {query.error ? (
        <p className={styles.bannerError} role="alert" data-cy="admin-recipe-nutrition-error">
          {describeAdminError(t, query.error)}
        </p>
      ) : null}

      {data && !data.isCalculated ? (
        <p className={styles.hint} data-cy="admin-recipe-nutrition-not-calculated">
          {t('admin.form.nutrition.notCalculated')}
        </p>
      ) : null}

      {data ? <RecipeDishType recipeId={recipeId} data={data} /> : null}

      {data?.isCalculated ? (
        <>
          <div className={sectionStyles.tags}>
            <Tag
              tone={data.status === 'high' ? 'success' : data.status === 'unavailable' || data.status === null ? 'missing' : 'notice'}
              data-cy="admin-recipe-nutrition-status"
            >
              {t(`admin.nutrition.preview.status.${data.status ?? 'unavailable'}`)}
            </Tag>
            <Tag tone={data.isShownToPublic ? 'success' : 'neutral'} data-cy="admin-recipe-nutrition-public">
              {data.isShownToPublic ? t('admin.form.nutrition.shown') : t('admin.form.nutrition.notShown')}
            </Tag>
            {data.needsReview ? (
              <Tag tone="notice" data-cy="admin-recipe-nutrition-needs-review">
                {t('admin.form.nutrition.needsReview')}
              </Tag>
            ) : null}
            {accepted ? (
              <Tag tone="success" data-cy="nutrition-recipe-section-accepted">
                {t('admin.nutrition.review.accepted')}
              </Tag>
            ) : null}
            {data.isStale ? (
              <Tag tone="notice" data-cy="admin-recipe-nutrition-stale">
                {t('admin.form.nutrition.stale')}
              </Tag>
            ) : null}
          </div>
          <p className={styles.hint} data-cy="admin-recipe-nutrition-lines">
            {t('admin.nutrition.preview.lines', { done: data.linesCalculated, total: data.linesTotal })}
          </p>

          {data.reasons.length > 0 ? (
            <div className={sectionStyles.block} data-cy="nutrition-recipe-section">
              <h3 className={sectionStyles.subTitle}>{t('admin.nutrition.review.why')}</h3>
              <ReviewReasons reasons={data.reasons} servings={data.nutrition?.baseServings ?? null} data-cy="nutrition-recipe-section-reasons" />
              {data.needsReview && data.acceptedAt !== null ? (
                <p className={styles.bannerInfo} data-cy="nutrition-recipe-section-lapsed">
                  {t('admin.nutrition.review.lapsed')}
                </p>
              ) : null}
              {data.needsReview && !data.canAccept && !data.isStale ? (
                <p className={styles.hint} data-cy="nutrition-recipe-section-not-acceptable">
                  {t('admin.nutrition.review.notAcceptable')}
                </p>
              ) : null}
              {accepted || data.canAccept ? (
                <div className={sectionStyles.actions}>
                  {/* One element for both actions, so that focus stays on it. */}
                  <Button
                    variant={accepted ? 'outline' : 'primary'}
                    loading={review.isPending}
                    onClick={() => {
                      setOutcome(null);
                      review.submit(!accepted, data.calculatedAt);
                    }}
                    data-cy={accepted ? 'nutrition-recipe-section-undo' : 'nutrition-recipe-section-accept'}
                  >
                    {accepted ? t('admin.nutrition.review.undo') : t('admin.nutrition.review.accept')}
                  </Button>
                </div>
              ) : null}
            </div>
          ) : null}

          {data.hiddenByAdmin ? (
            <p className={styles.hint} data-cy="admin-recipe-nutrition-hidden-info">
              {t('admin.form.nutrition.hiddenInfo', {
                who: data.hiddenBy ?? t('admin.form.nutrition.unknownAdmin'),
                when: data.hiddenAt ? formatDateTime(lang, data.hiddenAt) : '',
              })}
            </p>
          ) : null}

          {data.nutrition && data.nutrition.status !== 'unavailable' ? (
            <NutritionPanel nutrition={data.nutrition} lang={lang} shownServings={data.nutrition.baseServings} />
          ) : null}

          {data.nutrition && data.nutrition.excluded.length > 0 ? (
            <div data-cy="admin-recipe-nutrition-excluded">
              <h3 className={sectionStyles.subTitle}>{t('admin.form.nutrition.excluded')}</h3>
              <ul className={sectionStyles.list}>
                {data.nutrition.excluded.map((line) => (
                  <li key={`${line.position}-${line.productId}`} data-cy="admin-recipe-nutrition-excluded-line">
                    {t('admin.form.nutrition.excludedLine', {
                      position: line.position,
                      name: line.name,
                      reason: t(`admin.form.nutrition.reason.${KNOWN_REASONS.has(line.reason) ? line.reason : 'other'}`),
                    })}
                  </li>
                ))}
              </ul>
            </div>
          ) : null}

          {data.assumedLines.length > 0 ? (
            <div data-cy="admin-recipe-nutrition-assumed">
              <h3 className={sectionStyles.subTitle}>{t('admin.form.nutrition.assumed')}</h3>
              <ul className={sectionStyles.list}>
                {data.assumedLines.map((line) => (
                  <li key={`${line.position}-${line.productId}`} data-cy="admin-recipe-nutrition-assumed-line">
                    {t('admin.form.nutrition.assumedLine', {
                      position: line.position,
                      name: line.name,
                      grams: formatNumber(lang, line.grams, 1),
                      kcal: line.energyKcal === null ? '\u2014' : formatNumber(lang, line.energyKcal, 0),
                    })}{' '}
                    <span data-cy="admin-recipe-nutrition-assumed-path">({t(`admin.nutrition.units.path.${line.path}`)})</span>
                  </li>
                ))}
              </ul>
            </div>
          ) : null}

          <div className={sectionStyles.actions}>
            <Button
              variant="secondary"
              size="md"
              loading={hide.isPending}
              aria-pressed={data.hiddenByAdmin}
              onClick={() => {
                hide.mutate({ id: recipeId, data: { hidden: !data.hiddenByAdmin } });
              }}
              data-cy="admin-recipe-nutrition-hidden-toggle"
            >
              {data.hiddenByAdmin ? t('admin.form.nutrition.show') : t('admin.form.nutrition.hide')}
            </Button>
            <Link to={paths.adminNutrition(lang)} className={styles.inlineLink} data-cy="admin-recipe-nutrition-fix-link">
              {t('admin.form.nutrition.fixProducts')}
            </Link>
          </div>
        </>
      ) : null}

      <p
        className={outcome && outcome.error === undefined ? styles.bannerSuccess : reviewStyles.announce}
        role="status"
        data-cy="nutrition-recipe-section-result"
      >
        {outcome && outcome.error === undefined
          ? t(outcome.accepted ? 'admin.nutrition.review.sectionAccepted' : 'admin.nutrition.review.sectionUndone')
          : ''}
      </p>
      {outcome?.error === undefined ? null : (
        <p className={styles.bannerError} role="alert" data-cy="nutrition-recipe-section-error">
          {describeReviewError(t, outcome.error)}
        </p>
      )}

      {notCalculatedFailure ? (
        <p className={styles.bannerInfo} role="status" data-cy="admin-recipe-nutrition-hide-not-calculated">
          {t('admin.form.nutrition.notCalculated')}
        </p>
      ) : hide.error ? (
        <p className={styles.bannerError} role="alert" data-cy="admin-recipe-nutrition-hide-error">
          {describeAdminError(t, hide.error)}
        </p>
      ) : null}
    </section>
  );
}
