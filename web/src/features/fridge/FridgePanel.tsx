import { useTranslation } from 'react-i18next';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { formatQuantity } from '../../lib/quantity';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { PRODUCT_CATEGORIES, type ProductCategory } from '../../ui/catalogue';
import { CategoryDot } from '../../ui/CategoryDot/CategoryDot';
import { CookingTimeFilter } from '../../ui/CookingTimeFilter/CookingTimeFilter';
import { DietFilter } from '../../ui/DietFilter/DietFilter';
import { CloseIcon, LockIcon } from '../../ui/Icon/icons';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { useToast } from '../../ui/Toast/toastContext';
import { ProgressBar } from '../../ui/ProgressBar/ProgressBar';
import { useSaveGate } from '../auth/saveGateContext';
import { useCookingTime } from '../search/cookingTimeStore';
import { useDiets } from '../search/dietStore';
import styles from './FridgePanel.module.css';
import { ExpiryEditor } from './ExpiryEditor';
import type { FridgeItem } from './fridgeStore';
import { MENUS_AT, RECIPES_AT } from './gates';
import { useFridge } from './useFridge';

function groupByCategory(items: readonly FridgeItem[]): [ProductCategory, FridgeItem[]][] {
  const groups = new Map<ProductCategory, FridgeItem[]>();
  for (const item of items) {
    const list = groups.get(item.category);
    if (list) list.push(item);
    else groups.set(item.category, [item]);
  }
  return PRODUCT_CATEGORIES.flatMap((category) => {
    const list = groups.get(category);
    return list ? [[category, list] as [ProductCategory, FridgeItem[]]] : [];
  });
}

/** "In your fridge": the guest's products by category, the two gate progress bars and the actions. */
export function FridgePanel() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { requestSave } = useSaveGate();
  const { items, loading, isAccount, remove, clear, setExpiry } = useFridge();
  const toast = useToast();
  const [cookingTime, setCookingTime] = useCookingTime();
  const [diets, setDiets] = useDiets();
  const count = items.length;
  const groups = groupByCategory(items);
  const showError = () => {
    toast.show({ message: t('errors.generic'), tone: 'error', 'data-cy': 'fridge-error' });
  };

  return (
    <aside className={styles.panel} aria-labelledby="fridge-panel-title" data-cy="fridge-panel">
      <div className={styles.head}>
        <h2 id="fridge-panel-title" className={styles.title}>
          {t('fridge.panelTitle')}
        </h2>
        <span className={styles.count} data-cy="fridge-count">
          {t('common.productCount', { count })}
        </span>
      </div>

      <div className={styles.list}>
        {loading ? (
          <SkeletonGroup label={t('common.loading')} data-cy="fridge-loading">
            <Skeleton shape="text" width="lg" />
            <Skeleton shape="text" width="md" />
            <Skeleton shape="text" width="lg" />
          </SkeletonGroup>
        ) : count === 0 ? (
          <p className={styles.empty} data-cy="fridge-empty">
            {t('fridge.empty')}
          </p>
        ) : (
          groups.map(([category, list]) => (
            <section key={category} className={styles.group} aria-labelledby={`fridge-group-${category}`} data-cy="fridge-group">
              <h3 id={`fridge-group-${category}`} className={styles.groupTitle}>
                <CategoryDot category={category} />
                {t(`category.${category}`)}
              </h3>
              <ul className={styles.items}>
                {list.map((item) => {
                  const amount = formatQuantity(t, lang, item.quantity);
                  return (
                    <li key={item.productId} className={styles.item} data-cy="fridge-item">
                      <div className={styles.nameBlock}>
                        <span className={styles.name} data-cy="fridge-item-name">
                          {item.name}
                        </span>
                        {isAccount ? (
                          <ExpiryEditor
                            name={item.name}
                            lang={lang}
                            expiresOn={item.expiresOn}
                            onChange={(value) => setExpiry(item.productId, value)}
                          />
                        ) : null}
                      </div>
                      {amount ? (
                        <span className={styles.amount} data-cy="fridge-item-amount">
                          {amount}
                        </span>
                      ) : null}
                      <button
                        type="button"
                        className={styles.remove}
                        aria-label={t('common.remove', { name: item.name })}
                        onClick={() => {
                          remove(item.productId).catch(showError);
                        }}
                        data-cy="fridge-item-remove"
                      >
                        <CloseIcon size={14} />
                      </button>
                    </li>
                  );
                })}
              </ul>
            </section>
          ))
        )}
      </div>

      <div className={styles.footer}>
        <div className={styles.gates}>
          <ProgressBar
            label={t('fridge.gateRecipes')}
            value={Math.min(count, RECIPES_AT)}
            max={RECIPES_AT}
            tone="success"
            hint={count >= RECIPES_AT ? t('fridge.enoughRecipes') : t('fridge.needMoreRecipes', { count: RECIPES_AT - count })}
            data-cy="fridge-gate-recipes"
          />
          <ProgressBar
            label={t('fridge.gateMenus')}
            value={Math.min(count, MENUS_AT)}
            max={MENUS_AT}
            tone="accent"
            hint={count >= MENUS_AT ? t('fridge.enoughMenus') : t('fridge.needMoreMenus', { count: MENUS_AT - count })}
            data-cy="fridge-gate-menus"
          />
        </div>

        <CookingTimeFilter value={cookingTime} onChange={setCookingTime} data-cy="fridge-cooking-time" />

        <DietFilter value={diets} onChange={setDiets} data-cy="fridge-diets" />

        {count > 0 ? (
          <ButtonLink to={paths.recipes(lang)} variant="primary" size="xl" block data-cy="fridge-find">
            {t('fridge.find')}
          </ButtonLink>
        ) : (
          <Button variant="primary" size="xl" block disabled data-cy="fridge-find">
            {t('fridge.find')}
          </Button>
        )}

        <div className={styles.secondary}>
          <Button
            variant="outline"
            size="lg"
            block
            iconStart={<LockIcon size={16} />}
            disabled={count === 0}
            onClick={() => {
              requestSave({ kind: 'fridgeList' });
            }}
            data-cy="fridge-save-list"
          >
            {t('fridge.saveList')}
          </Button>
          <Button variant="outline" size="lg" block disabled={count === 0} onClick={() => {
              clear().catch(showError);
            }} data-cy="fridge-clear">
            {t('fridge.clear')}
          </Button>
        </div>
      </div>
    </aside>
  );
}
