import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';
import { Tabs } from '../../../ui/Tabs/Tabs';
import styles from '../Admin.module.css';
import { ProductsTab } from './ProductsTab';
import { RecipesTab } from './RecipesTab';

type NutritionTab = 'products' | 'recipes';

/**
 * Admin → Nutrition: the product matches (default) and the flagged recipes (`?tab=recipes`). Each tab has its own query
 * parameters and keeps them while the other is open.
 */
export function NutritionPage() {
  const { t } = useTranslation();
  const [searchParams, setSearchParams] = useSearchParams();
  const tab: NutritionTab = searchParams.get('tab') === 'recipes' ? 'recipes' : 'products';

  return (
    <div className={styles.page} data-cy="nutrition-page">
      <h1 className={styles.title} data-cy="nutrition-title">
        {t('admin.nutrition.title')}
      </h1>
      <Tabs<NutritionTab>
        label={t('admin.nutrition.tabs.label')}
        value={tab}
        onChange={(next) => {
          setSearchParams(
            (previous) => {
              const params = new URLSearchParams(previous);
              if (next === 'recipes') params.set('tab', next);
              else params.delete('tab');
              return params;
            },
            { replace: true },
          );
        }}
        items={[
          { id: 'products', label: t('admin.nutrition.tabs.products'), content: tab === 'products' ? <ProductsTab /> : null },
          { id: 'recipes', label: t('admin.nutrition.tabs.recipes'), content: tab === 'recipes' ? <RecipesTab /> : null },
        ]}
        data-cy="nutrition-recipe-tabs"
      />
    </div>
  );
}
