import { useTranslation } from 'react-i18next';
import { useLanguage } from '../../i18n/useLanguage';
import type { QuantityDto } from '../../api/generated/model/quantityDto';
import { formatQuantity } from '../../lib/quantity';
import { PRODUCT_CATEGORIES, type ProductCategory } from '../../ui/catalogue';
import { CategoryDot } from '../../ui/CategoryDot/CategoryDot';
import { CloseIcon } from '../../ui/Icon/icons';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import type { AddedSignal } from './addedSignal';
import { ExpiryEditor } from './ExpiryEditor';
import styles from './FridgePanel.module.css';
import { QuantityEditor } from './QuantityEditor';
import type { FridgeItem } from './fridgeStore';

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

export interface FridgeItemsViewProps {
  items: readonly FridgeItem[];
  loading?: boolean;
  /** Shows the expiry editor on each row (accounts only). */
  editExpiry?: boolean;
  /** The product that was just added: its row flashes. `seq` restarts the flash. */
  added?: AddedSignal;
  onRemove: (productId: string) => void;
  onSetExpiry?: (productId: string, expiresOn: string | null) => Promise<void>;
  /** Shows an amount editor on each row (used when someone edits another person's fridge). Null clears the amount. */
  onSetQuantity?: (productId: string, quantity: QuantityDto | null) => Promise<void>;
}

const NO_ADDED: AddedSignal = { productId: null, seq: 0 };

/**
 * The products of one fridge by category: loading skeleton, empty text, quantity, expiry and remove.
 * Props-driven with no data hooks, so it also serves screens that edit another person's fridge.
 */
export function FridgeItemsView({ items, loading = false, editExpiry = false, added = NO_ADDED, onRemove, onSetExpiry, onSetQuantity }: FridgeItemsViewProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const count = items.length;
  const groups = groupByCategory(items);
  return (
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
                      {editExpiry && onSetExpiry ? (
                        <ExpiryEditor
                          name={item.name}
                          lang={lang}
                          expiresOn={item.expiresOn}
                          onChange={(value) => onSetExpiry(item.productId, value)}
                        />
                      ) : null}
                    </div>
                    {onSetQuantity ? (
                      <span className={styles.amount} data-cy="fridge-item-amount">
                        <QuantityEditor
                          name={item.name}
                          lang={lang}
                          quantity={item.quantity}
                          onChange={(quantity) => onSetQuantity(item.productId, quantity)}
                        />
                      </span>
                    ) : amount ? (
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
                        onRemove(item.productId);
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
  );
}
