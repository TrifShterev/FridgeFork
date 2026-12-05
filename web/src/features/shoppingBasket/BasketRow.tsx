import { memo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { ShoppingBasketItemDto } from '../../api/generated/model/shoppingBasketItemDto';
import { useLanguage } from '../../i18n/useLanguage';
import { formatQuantity } from '../../lib/quantity';
import { Button } from '../../ui/Button/Button';
import { Checkbox } from '../../ui/Checkbox/Checkbox';
import { cx } from '../../ui/cx';
import { Input } from '../../ui/Input/Input';
import { Tag } from '../../ui/Tag/Tag';
import { packText } from './basketModel';
import styles from './ShoppingBasket.module.css';

const MAX_TERM_LENGTH = 80;

export interface BasketRowProps {
  item: ShoppingBasketItemDto;
  included: boolean;
  /** The session-only edit of the search term, when there is one. */
  editedTerm: string | undefined;
  onInclude: (productId: string, included: boolean) => void;
  onTerm: (productId: string, term: string | null) => void;
}

/** One product of the review step: tick to include, the amount, the search term (editable for this session), the pack estimate. */
export const BasketRow = memo(function BasketRow({ item, included, editedTerm, onInclude, onTerm }: BasketRowProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const [editing, setEditing] = useState(false);
  const term = editedTerm ?? item.searchTerm;
  const amount = formatQuantity(t, lang, item.toBuy);
  const pack = packText(t, lang, item);

  return (
    <li className={cx(styles.row, !included && styles.rowOff)} data-cy="shopping-basket-row" data-product-id={item.productId}>
      <Checkbox
        checked={included}
        onChange={(checked) => {
          onInclude(item.productId, checked);
        }}
        label={item.name}
        description={amount === '' ? undefined : amount}
        data-cy="shopping-basket-row-include"
      />
      <div className={styles.rowMeta}>
        <span>{t('shoppingBasket.review.searchFor')}</span>
        <span className={styles.term} data-cy="shopping-basket-row-term">
          {term}
        </span>
        {item.searchTermReviewed ? null : (
          <Tag tone="neutral" data-cy="shopping-basket-row-unreviewed">
            {t('shoppingBasket.review.unreviewed')}
          </Tag>
        )}
        {editedTerm === undefined ? null : (
          <Tag tone="notice" data-cy="shopping-basket-row-edited">
            {t('shoppingBasket.review.edited')}
          </Tag>
        )}
        {pack === '' ? null : (
          <Tag tone="pantry" data-cy="shopping-basket-row-pack">
            {pack}
          </Tag>
        )}
        {item.isPantryStaple ? (
          <Tag tone="neutral" data-cy="shopping-basket-row-pantry">
            {t('shoppingBasket.review.pantry')}
          </Tag>
        ) : null}
      </div>
      {item.isPantryStaple && !included ? <p className={styles.hint}>{t('shoppingBasket.review.pantryNote')}</p> : null}
      {editing ? (
        <div className={styles.rowTools}>
          <Input
            className={styles.termInput}
            label={t('shoppingBasket.review.editLabel', { name: item.name })}
            value={term}
            maxLength={MAX_TERM_LENGTH}
            autoComplete="off"
            onChange={(event) => {
              onTerm(item.productId, event.target.value);
            }}
            data-cy="shopping-basket-row-term-input"
          />
          <Button
            variant="outline"
            size="sm"
            onClick={() => {
              setEditing(false);
              if (term.trim() === '' || term.trim() === item.searchTerm) onTerm(item.productId, null);
            }}
            data-cy="shopping-basket-row-term-done"
          >
            {t('shoppingBasket.review.editDone')}
          </Button>
          {editedTerm === undefined ? null : (
            <Button
              variant="ghost"
              size="sm"
              onClick={() => {
                setEditing(false);
                onTerm(item.productId, null);
              }}
              data-cy="shopping-basket-row-term-reset"
            >
              {t('shoppingBasket.review.editReset')}
            </Button>
          )}
        </div>
      ) : (
        <div className={styles.rowTools}>
          <Button
            variant="ghost"
            size="sm"
            onClick={() => {
              setEditing(true);
            }}
            data-cy="shopping-basket-row-term-edit"
          >
            {t('shoppingBasket.review.editTerm')}
          </Button>
        </div>
      )}
    </li>
  );
});
