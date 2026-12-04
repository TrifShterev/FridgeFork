import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import type { ShoppingBasketResponse } from '../../api/generated/model/shoppingBasketResponse';
import { Button } from '../../ui/Button/Button';
import { BasketRow } from './BasketRow';
import { groupBasket, isIncluded } from './basketModel';
import styles from './ShoppingBasket.module.css';

export interface ReviewBasketProps {
  basket: ShoppingBasketResponse;
  overrides: ReadonlyMap<string, boolean>;
  edits: ReadonlyMap<string, string>;
  onInclude: (productId: string, included: boolean) => void;
  onTerm: (productId: string, term: string | null) => void;
  onBack: () => void;
  onContinue: () => void;
}

/** Step 2: one row per unchecked product, grouped Ready / Check pack size / No amount. Untick to leave a product out. */
export function ReviewBasket({ basket, overrides, edits, onInclude, onTerm, onBack, onContinue }: ReviewBasketProps) {
  const { t } = useTranslation();
  const groups = useMemo(() => groupBasket(basket.items), [basket.items]);
  const count = basket.items.filter((item) => isIncluded(item, overrides)).length;

  return (
    <section className={styles.panel} aria-labelledby="shopping-basket-review-title" data-cy="shopping-basket-review">
      <h2 id="shopping-basket-review-title" className={styles.sectionTitle}>
        {t('shoppingBasket.review.title', { shop: basket.retailer.name })}
      </h2>
      <p className={styles.hint}>{t('shoppingBasket.review.lead')}</p>
      {basket.skippedChecked > 0 ? (
        <p className={styles.hint} data-cy="shopping-basket-skipped">
          {t('shoppingBasket.review.skipped', { count: basket.skippedChecked })}
        </p>
      ) : null}

      {basket.items.length === 0 ? (
        <p className={styles.empty} data-cy="shopping-basket-nothing">
          {t('shoppingBasket.review.nothing')}
        </p>
      ) : (
        groups.map(({ group, items }) => (
          <div key={group} className={styles.group} data-cy={`shopping-basket-group-${group === 'checkPack' ? 'check-pack' : group === 'noAmount' ? 'no-amount' : 'ready'}`}>
            <h3 className={styles.groupTitle}>{t(`shoppingBasket.group.${group}`)}</h3>
            <p className={styles.hint}>{t(`shoppingBasket.group.${group}Hint`)}</p>
            <ul className={styles.rows}>
              {items.map((item) => (
                <BasketRow
                  key={item.productId}
                  item={item}
                  included={isIncluded(item, overrides)}
                  editedTerm={edits.get(item.productId)}
                  onInclude={onInclude}
                  onTerm={onTerm}
                />
              ))}
            </ul>
          </div>
        ))
      )}

      <div className={styles.actions}>
        <Button variant="outline" size="lg" onClick={onBack} data-cy="shopping-basket-back">
          {t('shoppingBasket.back')}
        </Button>
        <Button variant="primary" size="lg" disabled={count === 0} onClick={onContinue} data-cy="shopping-basket-review-continue">
          {t('shoppingBasket.review.continue', { count })}
        </Button>
      </div>
    </section>
  );
}
