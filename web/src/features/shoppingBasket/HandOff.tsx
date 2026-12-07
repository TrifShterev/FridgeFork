import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { ShoppingBasketResponse } from '../../api/generated/model/shoppingBasketResponse';
import { useLanguage } from '../../i18n/useLanguage';
import { BLOG_ARTICLE } from '../../blog/articles';
import { formatQuantity } from '../../lib/quantity';
import { BlogLink } from '../blog/BlogLink';
import { Button } from '../../ui/Button/Button';
import { CheckCircleIcon, CopyIcon } from '../../ui/Icon/icons';
import { SourceLink } from '../../ui/SourceLink/SourceLink';
import { Tag } from '../../ui/Tag/Tag';
import { useToast } from '../../ui/Toast/toastContext';
import { formatShopListText, type ShopListLine } from '../shoppingList/shoppingListText';
import { markOpened, packText, readOpened, retailerLink, termOf } from './basketModel';
import styles from './ShoppingBasket.module.css';
import type { ShoppingBasketItemDto } from '../../api/generated/model/shoppingBasketItemDto';

export interface HandOffProps {
  basket: ShoppingBasketResponse;
  /** The products still ticked in the review step, in list order. */
  items: readonly ShoppingBasketItemDto[];
  edits: ReadonlyMap<string, string>;
  onBack: () => void;
}

/**
 * Step 3: nothing is sent anywhere. Each product opens the shop's own search in a new tab (the server built the link
 * from an Admin-validated template); the list can also be copied or shared as plain text. Nothing is ticked or removed.
 */
export function HandOff({ basket, items, edits, onBack }: HandOffProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const shop = basket.retailer;
  const [opened, setOpened] = useState<ReadonlySet<string>>(() => readOpened(shop.code));

  const lines: ShopListLine[] = items.map((item) => {
    const amount = formatQuantity(t, lang, item.toBuy);
    const pack = packText(t, lang, item);
    return { term: termOf(item, edits), amount: pack === '' ? amount : amount === '' ? pack : `${amount} (${pack})` };
  });
  const text = formatShopListText(t, shop.name, lines);

  const copy = async (): Promise<boolean> => {
    try {
      await navigator.clipboard.writeText(text);
      toast.show({ message: t('shoppingBasket.handoff.copied'), tone: 'success', 'data-cy': 'shopping-basket-copied-toast' });
      return true;
    } catch {
      toast.show({ message: t('shoppingList.copyFailed'), tone: 'error', 'data-cy': 'shopping-basket-error-toast' });
      return false;
    }
  };

  const share = async () => {
    if (typeof navigator.share !== 'function') {
      await copy();
      return;
    }
    try {
      await navigator.share({ title: t('shoppingList.title'), text });
    } catch (error) {
      // The user closing the share sheet is not a failure; any other failure falls back to copying.
      if (error instanceof DOMException && error.name === 'AbortError') return;
      await copy();
    }
  };

  const open = (productId: string) => {
    markOpened(shop.code, productId);
    setOpened((previous) => new Set(previous).add(productId));
  };

  return (
    <section className={styles.panel} aria-labelledby="shopping-basket-handoff-title" data-cy="shopping-basket-handoff">
      <h2 id="shopping-basket-handoff-title" className={styles.sectionTitle}>
        {t('shoppingBasket.handoff.title', { shop: shop.name })}
      </h2>
      <p className={styles.notice} role="note" data-cy="shopping-basket-notice">
        {t('shoppingBasket.handoff.notice', { shop: shop.name })}
      </p>
      <BlogLink article={BLOG_ARTICLE.marketsAndSuppliers} textKey="blogLinks.shopHandoff" data-cy="shop-handoff-blog-link" />
      {shop.kind === 'wholesale' ? (
        <p className={styles.hint} data-cy="shopping-basket-wholesale-hint">
          {t('shoppingBasket.handoff.wholesale', { shop: shop.name })}
        </p>
      ) : null}

      <ul className={styles.rows} data-cy="shopping-basket-handoff-list">
        {items.map((item) => {
          const link = retailerLink(item.links.search, shop.homeUrl);
          const done = opened.has(item.productId);
          return (
            <li key={item.productId} className={styles.handoffRow} data-cy="shopping-basket-handoff-row" data-product-id={item.productId}>
              <div className={styles.handoffText}>
                <span className={styles.handoffName}>{item.name}</span>
                <span className={styles.hint}>
                  {[formatQuantity(t, lang, item.toBuy), packText(t, lang, item)].filter((part) => part !== '').join(' · ')}
                </span>
                <span className={styles.term}>{termOf(item, edits)}</span>
                {edits.has(item.productId) && termOf(item, edits) !== item.searchTerm ? (
                  <span className={styles.hint} data-cy="shopping-basket-handoff-edited-note">
                    {t('shoppingBasket.handoff.editedNote', { term: item.searchTerm })}
                  </span>
                ) : null}
              </div>
              <div className={styles.handoffLink}>
                {done ? (
                  <Tag tone="success" icon={<CheckCircleIcon size={14} />} data-cy="shopping-basket-opened">
                    {t('shoppingBasket.handoff.opened')}
                  </Tag>
                ) : null}
                {link === null ? (
                  <span className={styles.hint} data-cy="shopping-basket-no-link">
                    {t('shoppingBasket.handoff.noLink')}
                  </span>
                ) : (
                  <SourceLink
                    href={link}
                    kind="retailer"
                    label={t('shoppingBasket.handoff.openIn', { shop: shop.name })}
                    onOpen={() => {
                      open(item.productId);
                    }}
                    data-cy="shopping-basket-open"
                  />
                )}
              </div>
            </li>
          );
        })}
      </ul>

      <div className={styles.actions}>
        <Button
          variant="outline"
          size="md"
          iconStart={<CopyIcon size={16} />}
          onClick={() => {
            void copy();
          }}
          data-cy="shopping-basket-copy"
        >
          {t('shoppingBasket.handoff.copy')}
        </Button>
        <Button
          variant="outline"
          size="md"
          onClick={() => {
            void share();
          }}
          data-cy="shopping-basket-share"
        >
          {t('shoppingBasket.handoff.share')}
        </Button>
        <SourceLink
          href={shop.homeUrl}
          kind="retailer"
          label={t('shoppingBasket.handoff.goTo', { shop: shop.name })}
          data-cy="shopping-basket-go-to-shop"
        />
        <Button variant="ghost" size="md" onClick={onBack} data-cy="shopping-basket-handoff-back">
          {t('shoppingBasket.handoff.backToReview')}
        </Button>
      </div>
    </section>
  );
}
