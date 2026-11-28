import { useCallback, useEffect, useId, useMemo, useRef, useState, type ReactNode, type RefObject } from 'react';
import { useTranslation } from 'react-i18next';
import { BLOG_ARTICLE } from '../../blog/articles';
import { BlogLink } from '../blog/BlogLink';
import type { ShoppingListItemDto } from '../../api/generated/model/shoppingListItemDto';
import type { ShoppingListResponse } from '../../api/generated/model/shoppingListResponse';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { CategoryDot } from '../../ui/CategoryDot/CategoryDot';
import { cx } from '../../ui/cx';
import { ChevronDownIcon, CopyIcon, PrintIcon, TrashIcon } from '../../ui/Icon/icons';
import { Modal } from '../../ui/Modal/Modal';
import { ProgressBar } from '../../ui/ProgressBar/ProgressBar';
import { VisuallyHidden } from '../../ui/VisuallyHidden/VisuallyHidden';
import { groupItems } from './shoppingListModel';
import styles from './ShoppingList.module.css';
import { ShoppingListItemRow } from './ShoppingListItemRow';

/** Show / hide the list body (the heading, the count and the toggle stay). */
export interface ShoppingListCollapse {
  collapsed: boolean;
  onToggle: () => void;
}

export interface ShoppingListViewProps {
  /** Adds a "Hide list / Show list" disclosure button to the heading. */
  collapse?: ShoppingListCollapse;
  list: ShoppingListResponse;
  /** section = wide block on the dashboard (groups side by side); card = narrow card beside the fridge (scrolls inside). */
  variant: 'section' | 'card';
  /** The host has a fixed height (the floating panel): the products fill it and scroll inside. */
  fill?: boolean;
  /** Shows the Print button (the capability from GET /me). */
  canPrint: boolean;
  /** The browser fridge has no products: the empty state then points at the fridge instead of at recipes. */
  fridgeEmpty: boolean;
  /** The "add a product" box. It needs the product search, so the container supplies it. */
  addProduct?: ReactNode;
  /** The add-product suggestion list is open: the toolbar (copy, print, delete) is inert so nothing is hit by accident. */
  pickerOpen?: boolean;
  /**
   * Scrolls the list into view and focuses its heading when this value is set or changes (the dashboard passes the
   * navigation key when the URL says #shopping-list). Leave undefined to do nothing.
   */
  focusToken?: string;
  /** Shows the list as plain information: no toolbar, no ticking, no removing (someone else's list). The actions are then not needed. */
  readOnly?: boolean;
  /** The user ticked (true) or un-ticked (false) a product. */
  onToggle?: (productId: string, checked: boolean) => void;
  onRemove?: (productId: string) => void;
  onMoveToFridge?: () => void;
  onClearChecked?: () => void;
  onCopy?: () => void;
  /** Called after the user confirmed in the delete dialog. */
  onDeleteList?: () => void;
}

function noop(): void {
  // Read-only views pass no actions.
}

type FocusTarget = { kind: 'item'; productId: string } | { kind: 'title' };

/** A focus request older than this is stale: the user has moved on. */
const REFOCUS_WINDOW_MS = 1500;

/**
 * Ticking an item re-sorts the list and removing one deletes its row, and both can drop keyboard focus on the
 * page. This hook gives focus back (to the same checkbox, a neighbour or the heading) right after the re-render,
 * but only when focus really was lost.
 */
function useRefocus(root: RefObject<HTMLElement | null>, title: RefObject<HTMLElement | null>) {
  const frame = useRef<number | null>(null);
  useEffect(
    () => () => {
      if (frame.current !== null) cancelAnimationFrame(frame.current);
    },
    [],
  );

  // Watches frame by frame for a short window (the re-render may come after the mutation settles) and moves focus
  // only once it was really lost: on <body>, or on an element that is gone or disabled.
  const watch = useCallback(
    (target: FocusTarget) => {
      if (frame.current !== null) cancelAnimationFrame(frame.current);
      const startedAt = performance.now();
      const step = () => {
        frame.current = null;
        if (performance.now() - startedAt > REFOCUS_WINDOW_MS) return;
        const active = document.activeElement;
        const lost = active === null || active === document.body || !active.isConnected || (active instanceof HTMLButtonElement && active.disabled);
        const element =
          target.kind === 'title'
            ? title.current
            : root.current?.querySelector<HTMLElement>(`[data-product-id="${CSS.escape(target.productId)}"] input`);
        if (lost && element) {
          element.focus();
          return;
        }
        frame.current = requestAnimationFrame(step);
      };
      frame.current = requestAnimationFrame(step);
    },
    [root, title],
  );

  return useMemo(
    () => ({
      toItem: (productId: string) => {
        watch({ kind: 'item', productId });
      },
      toTitle: () => {
        watch({ kind: 'title' });
      },
    }),
    [watch],
  );
}

/**
 * The shopping list itself: progress, toolbar and the products by category. Presentational: the container passes
 * the list and the actions, so a Cypress component test can mount it with fixtures.
 */
export function ShoppingListView({
  list,
  variant,
  fill = false,
  canPrint,
  fridgeEmpty,
  addProduct,
  pickerOpen = false,
  focusToken,
  collapse,
  readOnly = false,
  onToggle = noop,
  onRemove = noop,
  onMoveToFridge = noop,
  onClearChecked = noop,
  onCopy = noop,
  onDeleteList = noop,
}: ShoppingListViewProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const baseId = useId();
  const titleId = `${baseId}-title`;
  const rootRef = useRef<HTMLElement>(null);
  const titleRef = useRef<HTMLHeadingElement>(null);
  const refocus = useRefocus(rootRef, titleRef);
  const [announcement, setAnnouncement] = useState('');
  const [deleteOpen, setDeleteOpen] = useState(false);
  const deleteCancelRef = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    if (focusToken === undefined) return;
    rootRef.current?.scrollIntoView({ block: 'start' });
    titleRef.current?.focus({ preventScroll: true });
  }, [focusToken]);

  const groups = groupItems(list.items);
  const empty = list.totalCount === 0;
  const full = list.totalCount >= list.limit;
  const bought = list.checkedCount;
  const collapsed = collapse?.collapsed ?? false;
  const bodyId = `${baseId}-body`;
  const toBuy = list.totalCount - bought;

  const toggle = (item: ShoppingListItemDto, checked: boolean) => {
    setAnnouncement(t(checked ? 'shoppingList.announceChecked' : 'shoppingList.announceUnchecked', { name: item.name }));
    refocus.toItem(item.productId);
    onToggle(item.productId, checked);
  };

  const remove = (item: ShoppingListItemDto) => {
    const visible = groups.flatMap((group) => group.items);
    const at = visible.findIndex((candidate) => candidate.productId === item.productId);
    const neighbour = visible[at + 1] ?? visible[at - 1];
    setAnnouncement(t('shoppingList.removed', { name: item.name }));
    if (neighbour) refocus.toItem(neighbour.productId);
    else refocus.toTitle();
    onRemove(item.productId);
  };

  // These buttons disappear with the bought items, so focus goes to the heading.
  const clearBought = () => {
    refocus.toTitle();
    onClearChecked();
  };
  const moveBought = () => {
    refocus.toTitle();
    onMoveToFridge();
  };
  const confirmDelete = () => {
    setDeleteOpen(false);
    refocus.toTitle();
    onDeleteList();
  };

  return (
    <section
      ref={rootRef}
      className={cx(styles.root, variant === 'card' ? styles.card : styles.section, fill && styles.fill)}
      aria-labelledby={titleId}
      data-cy="shopping-list"
      data-variant={variant}
    >
      <header className={styles.head}>
        <div className={styles.headRow}>
          <h2 id={titleId} ref={titleRef} tabIndex={-1} className={styles.title} data-cy="shopping-list-title">
            {t('shoppingList.title')}
          </h2>
          <span className={styles.count} data-cy="shopping-list-count">
            {t('common.productCount', { count: list.totalCount })}
          </span>
          {collapse ? (
            <button
              type="button"
              className={styles.collapseToggle}
              aria-expanded={!collapsed}
              aria-controls={bodyId}
              onClick={collapse.onToggle}
              data-cy="dashboard-list-collapse"
            >
              <ChevronDownIcon size={16} className={cx(styles.chevron, !collapsed && styles.chevronOpen)} />
              {collapsed ? t('shoppingList.collapseShow') : t('shoppingList.collapseHide')}
            </button>
          ) : null}
        </div>
        {collapsed ? (
          <p className={styles.collapsedSummary} data-cy="dashboard-list-collapsed-summary">
            {t('shoppingList.collapsedSummary', { count: toBuy })}
          </p>
        ) : null}
        {variant === 'section' && !collapsed ? <p className={styles.lead}>{t('shoppingList.lead')}</p> : null}
        {empty || collapsed ? null : (
          <ProgressBar
            label={t('shoppingList.progress', { checked: bought, total: list.totalCount })}
            valueText=""
            value={bought}
            max={list.totalCount}
            tone="success"
            data-cy="shopping-list-progress"
          />
        )}
      </header>

      <div id={bodyId} className={styles.body} hidden={collapsed} data-cy={collapse ? 'dashboard-list-body' : 'shopping-list-body'}>
      {full ? (
        <p className={styles.full} role="status" data-cy="shopping-list-full">
          {t('shoppingList.full', { limit: list.limit })}
        </p>
      ) : null}

      {empty ? (
        <div className={styles.empty} data-cy="shopping-list-empty">
          <h3 className={styles.emptyTitle}>{t('shoppingList.emptyTitle')}</h3>
          {readOnly ? null : <p className={styles.emptyBody}>{t('shoppingList.emptyBody')}</p>}
          {readOnly ? null : <BlogLink article={BLOG_ARTICLE.budgetPlan} textKey="blogLinks.budgetWeek" data-cy="shopping-list-empty-blog-link" />}
          {readOnly ? null : (
          <ButtonLink
            to={fridgeEmpty ? paths.fridge(lang) : paths.recipes(lang)}
            variant="primary"
            size="lg"
            data-cy="shopping-list-empty-cta"
          >
            {fridgeEmpty ? t('shoppingList.emptyCtaFridge') : t('shoppingList.emptyCta')}
          </ButtonLink>
          )}
        </div>
      ) : null}

      {addProduct ? <div className={styles.add}>{addProduct}</div> : null}

      {empty ? null : (
        <>
          {readOnly ? null : (
          <div
            className={cx(styles.toolbar, pickerOpen && styles.toolbarLocked)}
            inert={pickerOpen}
            data-locked={pickerOpen ? 'true' : undefined}
            data-cy="shopping-list-toolbar"
          >
            {bought > 0 ? (
              <>
                <Button variant="dark" size="md" onClick={moveBought} data-cy="shopping-list-move">
                  {t('shoppingList.moveToFridge', { count: bought })}
                </Button>
                <Button variant="outline" size="md" onClick={clearBought} data-cy="shopping-list-clear-checked">
                  {t('shoppingList.clearChecked')}
                </Button>
              </>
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
            <Button
              variant="ghost"
              size="md"
              iconStart={<TrashIcon size={16} />}
              onClick={() => {
                setDeleteOpen(true);
              }}
              data-cy="shopping-list-delete"
            >
              {t('shoppingList.deleteList')}
            </Button>
          </div>
          )}

          <div className={styles.groups} data-cy="shopping-list-groups">
            {groups.map(({ category, items }) => (
              <section
                key={category}
                className={styles.group}
                aria-labelledby={`${baseId}-group-${category}`}
                data-cy="shopping-list-group"
                data-category={category}
              >
                <h3 id={`${baseId}-group-${category}`} className={styles.groupTitle} data-cy="shopping-list-group-title">
                  <CategoryDot category={category} />
                  {t(`category.${category}`)}
                </h3>
                <ul className={styles.items}>
                  {items.map((item) => (
                    <ShoppingListItemRow key={item.productId} item={item} onToggle={toggle} onRemove={remove} readOnly={readOnly} />
                  ))}
                </ul>
              </section>
            ))}
          </div>
        </>
      )}
      </div>

      <VisuallyHidden role="status" aria-live="polite" data-cy="shopping-list-announcement">
        {announcement}
      </VisuallyHidden>

      {readOnly ? null : (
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
      )}
    </section>
  );
}
