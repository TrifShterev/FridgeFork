import { useQueryClient } from '@tanstack/react-query';
import { useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { getGetAdminRecipeNutritionQueryKey, useSetRecipeDishType } from '../../api/generated/endpoints/admin/admin';
import type { AdminRecipeNutritionResponse } from '../../api/generated/model/adminRecipeNutritionResponse';
import { DishType } from '../../api/generated/model/dishType';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { Select } from '../../ui/Select/Select';
import { formatNumber } from './nutrition/nutritionHelpers';
import { describeAdminError } from './adminErrors';
import { labelLine } from './labelLine';
import styles from './Admin.module.css';
import sectionStyles from './RecipeNutritionSection.module.css';

const GROUPS = [
  { key: 'method', values: ['boil', 'steam', 'braise', 'panFry', 'oven', 'grill', 'deepFry'] },
  {
    key: 'dish',
    values: [
      'bread', 'cake', 'yeastCake', 'biscuits', 'flakyPastry', 'filledPastry', 'tart', 'cheesecake', 'pizza', 'pancakes',
      'waffles', 'doughnuts', 'stuffedVegetables', 'stuffedLeaves', 'milkPudding', 'ricePudding', 'semolinaPudding', 'jam', 'noCook',
    ],
  },
  { key: 'liquid', values: ['soup', 'stew', 'sauce'] },
] as const satisfies readonly { key: string; values: readonly DishType[] }[];

interface RecipeDishTypeProps {
  recipeId: string;
  data: AdminRecipeNutritionResponse;
}

/** The recipe's dish type and the finished weight estimated from it, with the admin override. */
export function RecipeDishType({ recipeId, data }: RecipeDishTypeProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const titleId = useId();
  const queryClient = useQueryClient();
  const save = useSetRecipeDishType();
  // null = show the stored label; '' = "not set".
  const [draft, setDraft] = useState<string | null>(null);

  const stored = data.dishType ?? '';
  const selected = draft ?? stored;
  // Saving the same label again confirms a rule or AI label as the admin's own.
  const canSave = selected !== stored || (data.dishType !== null && data.dishTypeSource !== 'admin');
  const ignored = data.dishType !== null && data.effectiveDishType !== data.dishType;

  const submit = () => {
    const dishType = Object.values(DishType).find((value) => value === selected) ?? null;
    save.mutate(
      { id: recipeId, data: { dishType }, params: { lang } },
      {
        onSuccess: (response) => {
          const queryKey = getGetAdminRecipeNutritionQueryKey(recipeId, { lang });
          // A read still in flight would put the old label back: cancel it first (cancelling reverts its state).
          void queryClient.cancelQueries({ queryKey }).then(() => {
            queryClient.setQueryData(queryKey, response);
            setDraft(null);
          });
        },
      },
    );
  };

  return (
    <div className={sectionStyles.block} role="group" aria-labelledby={titleId} data-cy="admin-nutrition-dish-type">
      <h3 id={titleId} className={sectionStyles.subTitle}>
        {t('admin.dishTypeBlock.title')}
      </h3>
      <p data-cy="admin-nutrition-dish-type-current">
        {data.dishType === null
          ? t('admin.dishTypeBlock.none')
          : labelLine(t, `admin.dishType.${data.dishType}`, data.dishTypeSource, data.dishTypeConfidence)}
      </p>
      {ignored ? (
        <p className={styles.hint} data-cy="admin-nutrition-dish-type-ignored">
          {t('admin.dishTypeBlock.ignored')}
        </p>
      ) : null}
      <div data-cy="admin-nutrition-estimate">
        {data.estimatedFinalWeightGrams !== null ? (
          <p>{t('admin.dishTypeBlock.estimate', { grams: formatNumber(lang, data.estimatedFinalWeightGrams, 0) })}</p>
        ) : data.estimateSkipReason !== null ? (
          <p className={styles.hint} data-cy="admin-nutrition-skip-reason">
            {t(`admin.estimateSkip.${data.estimateSkipReason}`)}
          </p>
        ) : (
          <p className={styles.hint}>{t('admin.dishTypeBlock.noEstimate')}</p>
        )}
      </div>
      <div className={sectionStyles.form}>
        <Select
          label={t('admin.dishTypeBlock.select')}
          value={selected}
          options={[{ value: '', label: t('admin.dishTypeBlock.notSet') }]}
          groups={GROUPS.map((group) => ({
            label: t(`admin.dishTypeBlock.group.${group.key}`),
            options: group.values.map((value) => ({ value, label: t(`admin.dishType.${value}`) })),
          }))}
          onChange={(event) => {
            save.reset();
            setDraft(event.target.value);
          }}
          data-cy="admin-nutrition-dish-type-select"
        />
        <Button variant="secondary" loading={save.isPending} disabled={!canSave} onClick={submit} data-cy="admin-nutrition-dish-type-save">
          {t('admin.dishTypeBlock.save')}
        </Button>
      </div>
      <p className={styles.hint}>{t('admin.dishTypeBlock.help')}</p>
      {save.isSuccess ? (
        <p className={styles.bannerInfo} role="status" data-cy="admin-nutrition-dish-type-saved">
          {t('admin.dishTypeBlock.saved')}
        </p>
      ) : null}
      {save.error ? (
        <p className={styles.bannerError} role="alert" data-cy="admin-nutrition-dish-type-error">
          {describeAdminError(t, save.error)}
        </p>
      ) : null}
    </div>
  );
}
