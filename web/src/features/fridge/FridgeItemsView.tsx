import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { BLOG_ARTICLE } from '../../blog/articles';
import { BlogLink } from '../blog/BlogLink';
import { useLanguage } from '../../i18n/useLanguage';
import type { QuantityDto } from '../../api/generated/model/quantityDto';
import { formatQuantity } from '../../lib/quantity';
import { PRODUCT_CATEGORIES, type ProductCategory } from '../../ui/catalogue';
import { CategoryDot } from '../../ui/CategoryDot/CategoryDot';
import { CategoryTile } from '../../ui/CategoryTile/CategoryTile';
import { CloseIcon } from '../../ui/Icon/icons';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Stepper } from '../../ui/Stepper/Stepper';
import type { AddedSignal } from './addedSignal';
import { ExpiryEditor } from './ExpiryEditor';
import styles from './FridgeItemsView.module.css';
import { QuantityEditor } from './QuantityEditor';
import type { FridgeItem } from './fridgeStore';

/** On a phone the list shows this many rows, then "+ N more products". */
const PHONE_ROWS = 5;
/** The largest amount the stepper goes up to. */
const STEPPER_MAX = 99_999;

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

/** Whole-number units step by 1, grams and millilitres by 50. Anything else (ranges, spoons, "to taste") has no stepper. */
function stepFor(quantity: QuantityDto | undefined): number | null {
  if (!quantity || typeof quantity.amount !== 'number') return null;
  if (quantity.amountMax !== null && quantity.amountMax !== undefined && quantity.amountMax > quantity.amount) return null;
  if (quantity.unit === 'piece') return 1;
  if (quantity.unit === 'gram' || quantity.unit === 'millilitre') return 50;
  return null;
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
    button.closest('[data-cy="fridge-panel"]')?.querySelector<HTMLElement>('#fridge-panel-title');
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
  /** Shows a stepper on rows whose amount is a whole number of pieces, grams or millilitres. */
  onStepQuantity?: (item: FridgeItem, quantity: QuantityDto) => Promise<void>;
  /** On a phone, show only the first rows and a "+ N more products" button. */
  capOnPhone?: boolean;
}

const NO_ADDED: AddedSignal = { productId: null, seq: 0 };

/**
 * The products of one fridge by category: loading skeleton, empty text, a category tile, amount, expiry and remove.
 * Props-driven with no data hooks, so it also serves screens that edit another person's fridge.
 */
export function FridgeItemsView({
  items,
  loading = false,
  editExpiry = false,
  added = NO_ADDED,
  onRemove,
  onSetExpiry,
  onSetQuantity,
  onStepQuantity,
  capOnPhone = false,
}: FridgeItemsViewProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const [expanded, setExpanded] = useState(false);
  const count = items.length;
  const groups = groupByCategory(items);
  const capped = capOnPhone && count > PHONE_ROWS;
  // Position of each item in the whole list, for the phone cap (derived, groups keep their order).
  let position = 0;

  return (
    <div className={styles.list} data-expanded={expanded || undefined}>
      {loading ? (
        <SkeletonGroup label={t('common.loading')} data-cy="fridge-loading">
          <Skeleton shape="text" width="lg" />
          <Skeleton shape="text" width="md" />
          <Skeleton shape="text" width="lg" />
        </SkeletonGroup>
      ) : count === 0 ? (
        <>
          <p className={styles.empty} data-cy="fridge-empty">
            {t('fridge.empty')}
          </p>
          <BlogLink article={BLOG_ARTICLE.whatToCook} textKey="blogLinks.fridgeEmpty" data-cy="fridge-empty-blog-link" />
        </>
      ) : (
        groups.map(([category, list]) => {
          const firstPosition = position;
          position += list.length;
          return (
            <section
              key={category}
              className={styles.group}
              aria-labelledby={`fridge-group-${category}`}
              data-overflow={capped && firstPosition >= PHONE_ROWS ? 'true' : undefined}
              data-cy="fridge-group"
            >
              <h3 id={`fridge-group-${category}`} className={styles.groupTitle}>
                <CategoryDot category={category} />
                {t(`category.${category}`)}
                <span className={styles.groupCount}>{list.length}</span>
              </h3>
              <ul className={styles.items}>
                {list.map((item, offset) => {
                  const amount = formatQuantity(t, lang, item.quantity);
                  const step = onStepQuantity ? stepFor(item.quantity) : null;
                  const quantity = item.quantity;
                  return (
                    <li
                      key={item.productId}
                      className={styles.item}
                      data-overflow={capped && firstPosition + offset >= PHONE_ROWS ? 'true' : undefined}
                      data-cy="fridge-item"
                    >
                      {added.productId === item.productId ? (
                        <span key={added.seq} className={styles.flash} aria-hidden="true" data-cy="fridge-item-added" />
                      ) : null}
                      <CategoryTile category={item.category} size="md" />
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
                            onChange={(next) => onSetQuantity(item.productId, next)}
                          />
                        </span>
                      ) : step !== null && quantity && onStepQuantity ? (
                        <Stepper
                          className={styles.stepper}
                          value={quantity.amount ?? step}
                          step={step}
                          min={step}
                          max={STEPPER_MAX}
                          label={t('fridge.stepper.group', { name: item.name })}
                          decrementLabel={t('fridge.stepper.less', { name: item.name })}
                          incrementLabel={t('fridge.stepper.more', { name: item.name })}
                          formatValue={(value) => formatQuantity(t, lang, { ...quantity, amount: value })}
                          onChange={(value) => {
                            void onStepQuantity(item, { unit: quantity.unit, amount: value }).catch(() => undefined);
                          }}
                          data-cy="fridge-item-stepper"
                        />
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
          );
        })
      )}
      {capped && !loading ? (
        <button
          type="button"
          className={styles.more}
          aria-expanded={expanded}
          onClick={() => {
            setExpanded((current) => !current);
          }}
          data-cy="fridge-more"
        >
          {expanded ? t('fridge.fewerProducts') : t('fridge.moreProducts', { count: count - PHONE_ROWS })}
        </button>
      ) : null}
    </div>
  );
}
