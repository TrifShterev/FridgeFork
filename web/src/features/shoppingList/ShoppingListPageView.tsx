import { useEffect, useId, useMemo, useRef, useState, type ReactNode, type RefObject } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';
import type { ShoppingListItemDto } from '../../api/generated/model/shoppingListItemDto';
import type { ShoppingListResponse } from '../../api/generated/model/shoppingListResponse';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { ActionMenu, type ActionMenuItem } from '../../ui/ActionMenu/ActionMenu';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { cx } from '../../ui/cx';
import { CartIcon, CopyIcon, FridgeIcon, PrintIcon, TrashIcon } from '../../ui/Icon/icons';
import { Modal } from '../../ui/Modal/Modal';
import { useIsPhone } from '../../ui/useIsPhone';
import { VisuallyHidden } from '../../ui/VisuallyHidden/VisuallyHidden';
import { useCapabilities, useCapabilitiesPending } from '../auth/session';
import { FillFromPlannerCard } from './FillFromPlannerCard';
import { ShopMissingLocked } from './ShopMissingLocked';
import styles from './ShoppingPage.module.css';
import { ShoppingReceiptRow } from './ShoppingReceiptRow';

export interface ShoppingListPageViewProps {
  list: ShoppingListResponse;
  /** Shows Print (the capability from GET /me). */
  canPrint: boolean;
  /** The browser fridge has no products: the empty state then points at the fridge instead of at recipes. */
  fridgeEmpty: boolean;
  /** The "add a product" box. It needs the product search, so the container supplies it. */
  addProduct: ReactNode;
  /** The add-product suggestion list is open: the list actions are inert so nothing is hit by accident. */
  pickerOpen: boolean;
  onToggle: (productId: string, checked: boolean) => void;
  onRemove: (productId: string) => void;
  onMoveToFridge: () => void;
  onClearChecked: () => void;
  onCopy: () => void;
  /** Called after the user confirmed in the delete dialog. */
  onDeleteList: () => void;
}

/**
 * Ticking re-sorts the list and removing deletes a row, which can drop keyboard focus on the page. After the next
 * render, focus goes back to the row's checkbox (or the neighbour's, or the heading), but only if it was really lost.
 */
function useRefocus(list: RefObject<HTMLElement | null>, heading: RefObject<HTMLElement | null>) {
  const frame = useRef<number | null>(null);
  useEffect(
    () => () => {
      if (frame.current !== null) cancelAnimationFrame(frame.current);
    },
    [],
  );
  return useMemo(
    () => ({
      to: (target: string) => {
        if (frame.current !== null) cancelAnimationFrame(frame.current);
        const startedAt = performance.now();
        // The mutation settles and the list re-renders some frames after the click, so keep watching for a short
        // window: focus moves only once it was really lost (on <body>, or on an element that is gone or disabled).
        const step = () => {
          frame.current = null;
          if (performance.now() - startedAt > REFOCUS_WINDOW_MS) return;
          const active = document.activeElement;
          const lost = active === null || active === document.body || !active.isConnected || (active instanceof HTMLButtonElement && active.disabled);
          const element =
            target === 'heading' ? heading.current : list.current?.querySelector<HTMLElement>(`[data-product-id="${CSS.escape(target)}"] input`);
          if (lost && element) {
            element.focus();
            return;
          }
          frame.current = requestAnimationFrame(step);
        };
        frame.current = requestAnimationFrame(step);
      },
    }),
    [list, heading],
  );
}

/** A focus request older than this is stale: the user has moved on. */
const REFOCUS_WINDOW_MS = 1500;

/** Unbought products first, bought ones last; each keeps the server's order (oldest first). */
function flatOrder(items: readonly ShoppingListItemDto[]): ShoppingListItemDto[] {
  return [...items.filter((item) => !item.isChecked), ...items.filter((item) => item.isChecked)];
}

/**
 * The shopping list page body: a receipt (progress, add field, one flat list with a source line per product), the
 * "Done shopping?" and "Fill it from your planner" cards, and on a phone a ⋯ menu plus a sticky "move to fridge" button.
 * Presentational: the container passes the list and the actions.
 */
export function ShoppingListPageView({
  list,
  canPrint,
  fridgeEmpty,
  addProduct,
  pickerOpen,
  onToggle,
  onRemove,
  onMoveToFridge,
  onClearChecked,
  onCopy,
  onDeleteList,
}: ShoppingListPageViewProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const navigate = useNavigate();
  const phone = useIsPhone();
  const baseId = useId();
  const listRef = useRef<HTMLDivElement>(null);
  const headingRef = useRef<HTMLHeadingElement>(null);
  const deleteCancelRef = useRef<HTMLButtonElement>(null);
  const [announcement, setAnnouncement] = useState('');
  const [deleteOpen, setDeleteOpen] = useState(false);
  const refocus = useRefocus(listRef, headingRef);
  // Shop missing products: nothing while the capabilities load (they are guest defaults until GET /me answers).
  const capabilitiesPending = useCapabilitiesPending();
  const { canUseSmartBasket, smartBasketEnabled } = useCapabilities();

  const ordered = useMemo(() => flatOrder(list.items), [list.items]);
  const empty = list.totalCount === 0;
  const full = list.totalCount >= list.limit;
  const bought = list.checkedCount;
  const percent = list.totalCount === 0 ? 0 : Math.round((bought / list.totalCount) * 100);
  const progressText = t('shoppingList.progress', {
    checked: bought,
    total: list.totalCount,
  });

  const toggle = (item: ShoppingListItemDto, checked: boolean) => {
    setAnnouncement(t(checked ? 'shoppingList.announceChecked' : 'shoppingList.announceUnchecked', { name: item.name }));
    refocus.to(item.productId);
    onToggle(item.productId, checked);
  };
  const remove = (item: ShoppingListItemDto) => {
    const at = ordered.findIndex((candidate) => candidate.productId === item.productId);
    const neighbour = ordered[at + 1] ?? ordered[at - 1];
    setAnnouncement(t('shoppingList.removed', { name: item.name }));
    refocus.to(neighbour ? neighbour.productId : 'heading');
    onRemove(item.productId);
  };
  const moveBought = () => {
    refocus.to('heading');
    onMoveToFridge();
  };
  const clearBought = () => {
    refocus.to('heading');
    onClearChecked();
  };
  const confirmDelete = () => {
    setDeleteOpen(false);
    refocus.to('heading');
    onDeleteList();
  };
  const askDelete = () => {
    setDeleteOpen(true);
  };

  const canShop = !capabilitiesPending && smartBasketEnabled && canUseSmartBasket && list.totalCount - list.checkedCount > 0;
  const shopLocked = !capabilitiesPending && smartBasketEnabled && !canUseSmartBasket && !empty;

  const menuItems: ActionMenuItem[] = [
    {
      key: 'copy',
      label: t('shoppingList.copy'),
      icon: <CopyIcon size={18} />,
      onSelect: onCopy,
      'data-cy': 'shopping-list-copy',
    },
  ];
  if (canShop) {
    menuItems.unshift({
      key: 'shop',
      label: t('shoppingBasket.entry'),
      icon: <CartIcon size={18} />,
      onSelect: () => {
        void navigate(paths.shoppingBasket(lang));
      },
      'data-cy': 'shopping-basket-entry',
    });
  }
  if (canPrint) {
    menuItems.push({
      key: 'print',
      label: t('shoppingList.print'),
      icon: <PrintIcon size={18} />,
      onSelect: () => {
        void navigate(paths.shoppingListPrint(lang));
      },
      'data-cy': 'shopping-list-print',
    });
  }
  if (bought > 0)
    menuItems.push({
      key: 'clear',
      label: t('shoppingList.clearChecked'),
      onSelect: clearBought,
      'data-cy': 'shopping-list-clear-checked',
    });
  menuItems.push({
    key: 'delete',
    label: t('shoppingList.deleteList'),
    icon: <TrashIcon size={18} />,
    tone: 'danger',
    onSelect: askDelete,
    'data-cy': 'shopping-list-delete',
  });

  return (
    <>
      <div className={styles.head}>
        <div className={styles.headText}>
          <h1 ref={headingRef} tabIndex={-1} className={styles.title} data-cy="shopping-list-page-title">
            {t('shoppingListPage.title')}
          </h1>
          <p className={styles.lead}>{t('shoppingList.lead')}</p>
        </div>
        {phone ? (
          empty ? null : <ActionMenu label={t('shoppingList.moreActions')} items={menuItems} data-cy="shopping-list-menu" />
        ) : empty ? null : (
          <div className={styles.headActions} inert={pickerOpen}>
            {canShop ? (
              <ButtonLink to={paths.shoppingBasket(lang)} variant="primary" size="md" iconStart={<CartIcon size={16} />} data-cy="shopping-basket-entry">
                {t('shoppingBasket.entry')}
              </ButtonLink>
            ) : null}
            <Button variant="outline" size="md" iconStart={<CopyIcon size={16} />} onClick={onCopy} data-cy="shopping-list-copy">
              {t('shoppingList.copy')}
            </Button>
            {canPrint ? (
              <ButtonLink
                to={paths.shoppingListPrint(lang)}
                variant="outline"
                size="md"
                iconStart={<PrintIcon size={16} />}
                data-cy="shopping-list-print"
              >
                {t('shoppingList.print')}
              </ButtonLink>
            ) : null}
          </div>
        )}
      </div>

      <div className={styles.layout}>
        <section className={styles.main} aria-labelledby={`${baseId}-main`} data-cy="shopping-list" data-variant="page">
          <h2 id={`${baseId}-main`} className={styles.srOnly}>
            {t('shoppingList.title')}
          </h2>
          {empty ? null : (
            <div className={styles.progress} data-cy="shopping-list-progress">
              <progress
                className={styles.bar}
                value={bought}
                max={list.totalCount}
                aria-label={t('shoppingList.progressLabel')}
                aria-valuetext={progressText}
                data-cy="shopping-list-progress-bar"
              />
              <span className={styles.count} data-percent={percent} data-cy="shopping-list-count">
                {progressText}
              </span>
            </div>
          )}

          {full ? (
            <p className={styles.full} role="status" data-cy="shopping-list-full">
              {t('shoppingList.full', { limit: list.limit })}
            </p>
          ) : null}

          <div className={styles.add}>{addProduct}</div>

          {empty ? (
            <div className={styles.empty} data-cy="shopping-list-empty">
              <h2 className={styles.emptyTitle}>{t('shoppingList.emptyTitle')}</h2>
              <p className={styles.emptyBody}>{t('shoppingList.emptyBody')}</p>
              <ButtonLink
                to={fridgeEmpty ? paths.fridge(lang) : paths.recipes(lang)}
                variant="primary"
                size="lg"
                data-cy="shopping-list-empty-cta"
              >
                {fridgeEmpty ? t('shoppingList.emptyCtaFridge') : t('shoppingList.emptyCta')}
              </ButtonLink>
            </div>
          ) : (
            <div ref={listRef} className={styles.receipt} inert={pickerOpen} data-cy="shopping-list-receipt">
              <div className={styles.paper}>
                <ul className={styles.items} data-cy="shopping-list-items">
                  {ordered.map((item) => (
                    <ShoppingReceiptRow key={item.productId} item={item} onToggle={toggle} onRemove={remove} />
                  ))}
                </ul>
                {phone ? null : (
                  <div className={styles.receiptActions} data-cy="shopping-list-toolbar">
                    {bought > 0 ? (
                      <Button variant="outline" size="md" onClick={clearBought} data-cy="shopping-list-clear-checked">
                        {t('shoppingList.clearChecked')}
                      </Button>
                    ) : null}
                    <Button
                      variant="ghost"
                      size="md"
                      iconStart={<TrashIcon size={16} />}
                      onClick={askDelete}
                      data-cy="shopping-list-delete"
                    >
                      {t('shoppingList.deleteList')}
                    </Button>
                  </div>
                )}
              </div>
            </div>
          )}
        </section>

        <aside className={styles.side} aria-label={t('shoppingList.title')}>
          {phone || empty ? null : (
            <section className={cx(styles.card, styles.done)} data-cy="shopping-list-done">
              <h2 className={styles.cardTitle}>{t('shoppingList.doneTitle')}</h2>
              <p className={styles.cardBody}>{bought > 0 ? t('shoppingList.doneBody') : t('shoppingList.doneHint')}</p>
              <Button
                variant="dark"
                size="md"
                block
                disabled={bought === 0}
                iconStart={<FridgeIcon size={18} />}
                onClick={moveBought}
                data-cy="shopping-list-move"
              >
                {bought === 0 ? t('shoppingList.moveToFridgeNone') : t('shoppingList.moveToFridgeShort', { count: bought })}
              </Button>
            </section>
          )}
          {shopLocked ? <ShopMissingLocked /> : null}
          <FillFromPlannerCard />
        </aside>
      </div>

      {phone && bought > 0 ? (
        <div className={styles.sticky} data-cy="shopping-list-sticky">
          <Button variant="dark" size="lg" block iconStart={<FridgeIcon size={18} />} onClick={moveBought} data-cy="shopping-list-move">
            {t('shoppingList.moveToFridgeShort', { count: bought })}
          </Button>
        </div>
      ) : null}

      <VisuallyHidden role="status" aria-live="polite" data-cy="shopping-list-announcement">
        {announcement}
      </VisuallyHidden>

      <Modal
        open={deleteOpen}
        onClose={() => {
          setDeleteOpen(false);
        }}
        title={t('shoppingList.deleteTitle')}
        description={t('shoppingList.deleteBody', { count: list.totalCount })}
        icon={<TrashIcon size={24} />}
        initialFocusRef={deleteCancelRef}
        data-cy="shopping-list-delete-modal"
      >
        <div className={styles.modalActions}>
          <Button variant="danger" size="lg" block onClick={confirmDelete} data-cy="shopping-list-delete-confirm">
            {t('shoppingList.deleteConfirm')}
          </Button>
          <Button
            ref={deleteCancelRef}
            variant="ghost"
            size="md"
            block
            onClick={() => {
              setDeleteOpen(false);
            }}
            data-cy="shopping-list-delete-cancel"
          >
            {t('common.cancel')}
          </Button>
        </div>
      </Modal>
    </>
  );
}
