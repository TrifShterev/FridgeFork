import { useId, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { formatQuantity } from '../../lib/quantity';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { PRODUCT_CATEGORIES, type ProductCategory } from '../../ui/catalogue';
import { CategoryDot } from '../../ui/CategoryDot/CategoryDot';
import { cx } from '../../ui/cx';
import { CookingTimeFilter } from '../../ui/CookingTimeFilter/CookingTimeFilter';
import { DietFilter } from '../../ui/DietFilter/DietFilter';
import { Modal } from '../../ui/Modal/Modal';
import { CloseIcon, LockIcon } from '../../ui/Icon/icons';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { useToast } from '../../ui/Toast/toastContext';
import { ProgressBar } from '../../ui/ProgressBar/ProgressBar';
import { LIMIT_MESSAGE_KEY } from '../auth/limitMessages';
import { useSaveGate } from '../auth/saveGateContext';
import { useCapabilities } from '../auth/session';
import { proPath, useNextPlan } from '../pro/useNextPlan';
import { useCookingTime } from '../search/cookingTimeStore';
import { useDiets } from '../search/dietStore';
import styles from './FridgePanel.module.css';
import { useAddedSignal } from './addedSignal';
import { ExpiryEditor } from './ExpiryEditor';
import type { FridgeItem } from './fridgeStore';
import { MENUS_AT, RECIPES_AT } from './gates';
import { FridgeSwitcher } from './FridgeSwitcher';
import { useFridge } from './useFridge';
import { useFridges } from './useFridges';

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

/**
 * Before an item disappears, moves focus to the remove button of the next (else previous) item, or to the
 * panel title when it was the last one, so keyboard users do not land on the page top.
 */
function focusNeighbour(button: HTMLElement) {
  const row = button.closest('li');
  const neighbour = row?.nextElementSibling ?? row?.previousElementSibling ?? null;
  const target =
    neighbour?.querySelector<HTMLElement>('button[data-cy="fridge-item-remove"]') ??
    button.closest('aside')?.querySelector<HTMLElement>('#fridge-panel-title');
  if (!target) return;
  if (!target.hasAttribute('tabindex') && target.tagName !== 'BUTTON') target.setAttribute('tabindex', '-1');
  target.focus({ preventScroll: true });
}

/** "In your fridge": the guest's products by category, the two gate progress bars and the actions. */
export function FridgePanel() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { requestSave } = useSaveGate();
  const { canSaveFridges } = useCapabilities();
  const fridges = useFridges();
  const nextPlan = useNextPlan();
  const { items, loading, isAccount, remove, clear, restore, setExpiry } = useFridge();
  const [confirmingClear, setConfirmingClear] = useState(false);
  const cancelRef = useRef<HTMLButtonElement>(null);
  const toast = useToast();
  const [cookingTime, setCookingTime] = useCookingTime();
  const [diets, setDiets] = useDiets();
  const added = useAddedSignal();
  const findReasonId = useId();
  const count = items.length;
  const missing = Math.max(RECIPES_AT - count, 0);
  const groups = groupByCategory(items);
  const showError = () => {
    toast.show({ message: t('errors.generic'), tone: 'error', 'data-cy': 'fridge-error' });
  };

  /** After clearing, focus goes to the product field (the next thing to do), else the panel title. */
  const focusAfterClear = () => {
    window.requestAnimationFrame(() => {
      const field = document.querySelector<HTMLElement>('[data-cy="fridge-product"]');
      const title = document.getElementById('fridge-panel-title');
      if (field) field.focus({ preventScroll: true });
      else if (title) {
        title.setAttribute('tabindex', '-1');
        title.focus({ preventScroll: true });
      }
    });
  };

  /** The cap is known from GET /me/fridges: say so without asking the server. */
  const saveFridge = () => {
    if (canSaveFridges && fridges.atLimit) {
      toast.show({
        message: t(LIMIT_MESSAGE_KEY.fridge, { limit: fridges.data?.extraFridgeLimit ?? 0 }),
        tone: 'info',
        durationMs: 9000,
        action: { label: t('saved.limitAction'), to: proPath(lang, nextPlan) },
        'data-cy': 'saved-limit-toast',
      });
      return;
    }
    requestSave({ kind: 'fridge' });
  };

  const confirmClear = () => {
    const previous = items;
    setConfirmingClear(false);
    clear()
      .then(() => {
        toast.show({
          message: t('fridge.cleared', { count: previous.length }),
          tone: 'success',
          'data-cy': 'fridge-cleared',
          action: {
            label: t('common.undo'),
            onClick: () => {
              restore(previous).catch(showError);
            },
          },
        });
        focusAfterClear();
      })
      .catch(showError);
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

      <FridgeSwitcher />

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
                      {added.productId === item.productId ? (
                        <span key={added.seq} className={styles.flash} aria-hidden="true" data-cy="fridge-item-added" />
                      ) : null}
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
                        onClick={(event) => {
                          focusNeighbour(event.currentTarget);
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
            hint={count >= RECIPES_AT ? t('fridge.enoughRecipes', { count: 3 }) : t('fridge.needMoreRecipes', { count: RECIPES_AT - count })}
            data-cy="fridge-gate-recipes"
          />
          <ProgressBar
            label={t('fridge.gateMenus')}
            value={Math.min(count, MENUS_AT)}
            max={MENUS_AT}
            tone="accent"
            hint={count >= MENUS_AT ? t('fridge.enoughMenus', { count: 3 }) : t('fridge.needMoreMenus', { count: MENUS_AT - count })}
            data-cy="fridge-gate-menus"
          />
        </div>

        <CookingTimeFilter value={cookingTime} onChange={setCookingTime} data-cy="fridge-cooking-time" />

        <DietFilter value={diets} onChange={setDiets} data-cy="fridge-diets" />

        {/* On a phone the button stays at the bottom of the screen, above the tab bar. Below `RECIPES_AT` products it says why it is off, instead of leading to a dead-end page. */}
        <div className={cx(styles.find, count > 0 && styles.findSticky)} data-cy="fridge-find-wrap">
          {missing === 0 ? (
            <ButtonLink to={paths.recipes(lang)} variant="primary" size="xl" block data-cy="fridge-find">
              {t('fridge.find')}
            </ButtonLink>
          ) : (
            <>
              <Button variant="primary" size="xl" block aria-disabled="true" aria-describedby={findReasonId} data-cy="fridge-find">
                {t('fridge.find')}
              </Button>
              <p id={findReasonId} className={styles.findReason} data-cy="fridge-find-reason">
                {count === 0 ? t('fridge.findNeedsProducts', { min: RECIPES_AT }) : t('fridge.findNeedsMore', { count: missing })}
              </p>
            </>
          )}
        </div>

        <div className={styles.secondary}>
          <Button
            variant="outline"
            size="lg"
            block
            {...(canSaveFridges ? {} : { iconStart: <LockIcon size={16} /> })}
            disabled={count === 0}
            onClick={saveFridge}
            data-cy="fridge-save-list"
          >
            {t('fridge.saveFridge')}
          </Button>
          <Button
            variant="outline"
            size="lg"
            block
            disabled={count === 0}
            onClick={() => {
              setConfirmingClear(true);
            }}
            data-cy="fridge-clear"
          >
            {t('fridge.clear')}
          </Button>
        </div>
      </div>

      <Modal
        open={confirmingClear}
        onClose={() => {
          setConfirmingClear(false);
        }}
        title={t('fridge.clearConfirm.title')}
        description={t('fridge.clearConfirm.body', { count })}
        initialFocusRef={cancelRef}
        data-cy="fridge-clear-dialog"
      >
        <div className={styles.confirmActions}>
          <Button
            ref={cancelRef}
            variant="outline"
            onClick={() => {
              setConfirmingClear(false);
            }}
            data-cy="fridge-clear-cancel"
          >
            {t('common.cancel')}
          </Button>
          <Button variant="danger" onClick={confirmClear} data-cy="fridge-clear-confirm">
            {t('fridge.clearConfirm.confirm')}
          </Button>
        </div>
      </Modal>
    </aside>
  );
}
