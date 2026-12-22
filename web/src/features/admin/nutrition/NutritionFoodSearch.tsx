import { keepPreviousData } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useListNutritionSources, useSearchNutritionFoods } from '../../../api/generated/endpoints/admin/admin';
import type { NutritionFoodSummaryDto } from '../../../api/generated/model/nutritionFoodSummaryDto';
import { useLanguage } from '../../../i18n/useLanguage';
import { useDebouncedValue } from '../../../lib/useDebouncedValue';
import { Button } from '../../../ui/Button/Button';
import { Checkbox } from '../../../ui/Checkbox/Checkbox';
import { Input } from '../../../ui/Input/Input';
import { Select } from '../../../ui/Select/Select';
import { Tag } from '../../../ui/Tag/Tag';
import { describeNutritionError, pickName, valuesLine } from './nutritionHelpers';
import userStyles from '../AdminUsers.module.css';
import styles from './Nutrition.module.css';

/** One food as a line: name, source badge, dish tag and values per 100 g. */
export function FoodSummaryLine({ food }: { food: NutritionFoodSummaryDto }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const name = pickName(food.names, lang);
  return (
    <span>
      <strong lang={name?.lang}>{name?.text ?? food.sourceFoodId}</strong>{' '}
      <Tag tone="neutral" data-cy="nutrition-food-source">
        {food.source}
      </Tag>{' '}
      {food.isDish ? (
        <Tag tone="notice" className={styles.dishTag} data-cy="nutrition-food-dish">
          {t('admin.nutrition.food.dish')}
        </Tag>
      ) : null}{' '}
      {food.isUsable ? null : (
        <Tag tone="missing" data-cy="nutrition-food-unusable">
          {t('admin.nutrition.food.unusable')}
        </Tag>
      )}
      <span className={styles.meta}> {valuesLine(t, lang, food.per100G)}</span>
    </span>
  );
}

interface FoodSearchProps {
  onPick: (food: NutritionFoodSummaryDto) => void;
}

/** Search the unified food table and pick a food to map the product to. */
export function NutritionFoodSearch({ onPick }: FoodSearchProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const [text, setText] = useState('');
  const [source, setSource] = useState('');
  const [includeUnusable, setIncludeUnusable] = useState(false);
  const q = useDebouncedValue(text.trim(), 300);
  const sources = useListNutritionSources({ query: { staleTime: 60_000 } });
  const search = useSearchNutritionFoods(
    { q, lang, includeUnusable, pageSize: 10, ...(source === '' ? {} : { source }) },
    { query: { enabled: q.length >= 2, placeholderData: keepPreviousData } },
  );

  return (
    <div className={styles.section} data-cy="nutrition-food-search">
      <h3>{t('admin.nutrition.food.searchTitle')}</h3>
      <div className={styles.inlineForm}>
        <Input
          label={t('admin.nutrition.food.search')}
          type="search"
          value={text}
          maxLength={100}
          autoComplete="off"
          onChange={(event) => {
            setText(event.target.value);
          }}
          data-cy="nutrition-food-search-input"
        />
        <Select
          label={t('admin.nutrition.filters.source')}
          value={source}
          options={[
            { value: '', label: t('admin.nutrition.filters.any') },
            ...(sources.data?.items ?? []).map((item) => ({ value: item.code, label: item.name })),
          ]}
          onChange={(event) => {
            setSource(event.target.value);
          }}
          data-cy="nutrition-food-search-source"
        />
      </div>
      <Checkbox
        checked={includeUnusable}
        onChange={setIncludeUnusable}
        label={t('admin.nutrition.food.includeUnusable')}
        data-cy="nutrition-food-search-unusable"
      />
      {q.length < 2 ? (
        <p className={styles.meta}>{t('admin.nutrition.food.searchHint')}</p>
      ) : search.isError ? (
        <p className={userStyles.formError} role="alert" data-cy="nutrition-food-search-error">
          {describeNutritionError(t, search.error)}
        </p>
      ) : search.data?.items.length === 0 ? (
        <p className={styles.meta} data-cy="nutrition-food-search-empty">
          {t('admin.nutrition.food.noResults')}
        </p>
      ) : (
        <ul className={styles.candidates} data-cy="nutrition-food-search-results">
          {(search.data?.items ?? []).map((hit) => (
            <li key={hit.food.foodId} className={styles.candidate} data-cy="nutrition-food-search-result">
              <FoodSummaryLine food={hit.food} />
              <Button
                variant="secondary"
                size="sm"
                disabled={!hit.food.isUsable}
                onClick={() => {
                  onPick(hit.food);
                }}
                data-cy="nutrition-food-pick"
              >
                {t('admin.nutrition.food.pick')}
              </Button>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
