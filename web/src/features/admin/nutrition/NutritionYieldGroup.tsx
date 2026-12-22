import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { NutritionProfileDto } from '../../../api/generated/model/nutritionProfileDto';
import { YieldGroup } from '../../../api/generated/model/yieldGroup';
import { Button } from '../../../ui/Button/Button';
import { Select } from '../../../ui/Select/Select';
import userStyles from '../AdminUsers.module.css';
import { labelLine } from '../labelLine';
import styles from './Nutrition.module.css';

const GROUPS = [
  { key: 'meatFish', values: ['redMeat', 'poultry', 'mincedMeat', 'processedMeat', 'offal', 'fish'] },
  { key: 'eggs', values: ['eggs'] },
  { key: 'vegetables', values: ['vegetables', 'fruitVegetables', 'potatoes', 'mushrooms'] },
  {
    key: 'dryStarches',
    values: ['dryBeans', 'dryLentils', 'dryPeas', 'rice', 'pasta', 'eggPasta', 'barley', 'buckwheat', 'millet', 'quinoa', 'oats', 'wheatGrain', 'meal'],
  },
  { key: 'fruit', values: ['fruit'] },
  { key: 'other', values: ['noChange', 'cookingLiquid'] },
] as const satisfies readonly { key: string; values: readonly YieldGroup[] }[];

interface NutritionYieldGroupProps {
  profile: NutritionProfileDto;
  busy: boolean;
  saving: boolean;
  error: string | null;
  onSave: (value: YieldGroup | null, onSaved: () => void) => void;
}

/** The product's food group for cooking yields, with the admin override. Saved at once: it has no preview. */
export function NutritionYieldGroup({ profile, busy, saving, error, onSave }: NutritionYieldGroupProps) {
  const { t } = useTranslation();
  // null = show the stored group; '' = "not set".
  const [draft, setDraft] = useState<string | null>(null);
  const stored = profile.yieldGroup ?? '';
  const selected = draft ?? stored;
  // Saving the same group again confirms a rule or AI label as the admin's own.
  const canSave = selected !== stored || (profile.yieldGroup !== null && profile.yieldGroupSource !== 'admin');

  return (
    <section className={styles.section} aria-labelledby="nutrition-yield-group-title" data-cy="nutrition-review-yield-group">
      <h3 id="nutrition-yield-group-title">{t('admin.nutrition.yieldGroup.title')}</h3>
      <p data-cy="nutrition-review-yield-group-current">
        {profile.yieldGroup === null
          ? t('admin.nutrition.yieldGroup.none')
          : labelLine(t, `admin.yieldGroup.${profile.yieldGroup}`, profile.yieldGroupSource, profile.yieldGroupConfidence)}
      </p>
      <div className={styles.inlineForm}>
        <Select
          label={t('admin.nutrition.yieldGroup.select')}
          hint={t('admin.nutrition.yieldGroup.hint')}
          value={selected}
          options={[{ value: '', label: t('admin.nutrition.yieldGroup.notSet') }]}
          groups={GROUPS.map((group) => ({
            label: t(`admin.nutrition.yieldGroup.group.${group.key}`),
            options: group.values.map((value) => ({ value, label: t(`admin.yieldGroup.${value}`) })),
          }))}
          onChange={(event) => {
            setDraft(event.target.value);
          }}
          data-cy="nutrition-review-yield-group-select"
        />
        <Button
          variant="secondary"
          loading={saving}
          disabled={busy || !canSave}
          onClick={() => {
            onSave(Object.values(YieldGroup).find((value) => value === selected) ?? null, () => {
              setDraft(null);
            });
          }}
          data-cy="nutrition-review-yield-group-save"
        >
          {t('admin.nutrition.yieldGroup.save')}
        </Button>
      </div>
      {error ? (
        <p className={userStyles.formError} role="alert" data-cy="nutrition-review-yield-group-error">
          {error}
        </p>
      ) : null}
    </section>
  );
}
