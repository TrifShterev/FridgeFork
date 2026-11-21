import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useIsSignedIn } from '../../api/authToken';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { cx } from '../../ui/cx';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { useToast } from '../../ui/Toast/toastContext';
import { useCapabilities } from '../auth/session';
import { isFridgeFull, useFridge } from '../fridge/useFridge';
import { toFridgeItem } from './shoppingListModel';
import { formatShoppingListText } from './shoppingListText';
import styles from './ShoppingList.module.css';
import pageStyles from './ShoppingPage.module.css';
import { ShoppingListAddProduct } from './ShoppingListAddProduct';
import { ShoppingListPageView } from './ShoppingListPageView';
import { ShoppingListView, type ShoppingListCollapse } from './ShoppingListView';
import { useShoppingList, useShoppingListActions } from './useShoppingList';

export interface ShoppingListProps {
  /** section = wide block; card = narrow card beside the fridge; page = the whole /shopping-list page (head included). */
  variant: 'section' | 'card' | 'page';
  /** See ShoppingListView: the host has a fixed height and the products scroll inside. */
  fill?: boolean;
  /** See ShoppingListView: scroll to the list and focus its heading when this is set or changes. */
  focusToken?: string;
  /** See ShoppingListView: adds the show/hide toggle (My Kitchen section only). */
  collapse?: ShoppingListCollapse;
}

function ShoppingListSkeleton({ label, variant }: { label: string; variant: 'section' | 'card' | 'page' }) {
  return (
    <SkeletonGroup
      label={label}
      className={cx(styles.root, variant === 'card' ? styles.card : styles.section)}
      data-cy="shopping-list-loading"
    >
      <Skeleton shape="heading" width="md" />
      <Skeleton width="lg" />
      <Skeleton width="full" />
      <Skeleton width="full" />
      <Skeleton width="md" />
    </SkeletonGroup>
  );
}

/**
 * The signed-in user's shopping list (My Dashboard and My Fridge). Loads GET /me/shopping-list and wires the view's
 * actions: ticks and removes are optimistic, copy goes to the clipboard, "move to fridge" fills the browser
 * fridge and then drops those products from the list. Render it for signed-in users only.
 */
export function ShoppingList({ variant, fill = false, focusToken, collapse }: ShoppingListProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const signedIn = useIsSignedIn();
  const { canPrintShoppingList: canPrint } = useCapabilities();
  const { items: fridgeItems, addBought, maxItems } = useFridge();
  const query = useShoppingList(signedIn);
  const actions = useShoppingListActions();
  const list = query.data;
  const [pickerOpen, setPickerOpen] = useState(false);

  const pageHead =
    variant === 'page' ? (
      <h1 className={pageStyles.title} data-cy="shopping-list-page-title">
        {t('shoppingListPage.title')}
      </h1>
    ) : null;

  if (query.isError && !list) {
    return (
      <>
        {pageHead}
        <section className={cx(styles.root, variant === 'card' ? styles.card : styles.section)} data-cy="shopping-list-error">
          <h2 className={styles.title}>{t('shoppingList.title')}</h2>
          <p role="alert">{t('shoppingList.error')}</p>
          <div className={styles.toolbar}>
            <Button
              variant="primary"
              size="md"
              onClick={() => {
                void query.refetch();
              }}
              data-cy="shopping-list-retry"
            >
              {t('errors.retry')}
            </Button>
          </div>
        </section>
      </>
    );
  }
  if (!list) {
    return (
      <>
        {pageHead}
        <ShoppingListSkeleton label={t('common.loading')} variant={variant} />
      </>
    );
  }

  const copy = async () => {
    const text = formatShoppingListText(t, lang, list.items);
    if (text === '') {
      toast.show({
        message: t('shoppingList.copyNothing'),
        tone: 'info',
        'data-cy': 'shopping-list-copied-toast',
      });
      return;
    }
    try {
      await navigator.clipboard.writeText(text);
      toast.show({
        message: t('shoppingList.copied'),
        tone: 'success',
        'data-cy': 'shopping-list-copied-toast',
      });
    } catch {
      // No clipboard (insecure page, permission denied): say so instead of failing silently.
      toast.show({
        message: t('shoppingList.copyFailed'),
        tone: 'error',
        'data-cy': 'shopping-list-error-toast',
      });
    }
  };

  const moveToFridge = async () => {
    const bought = list.items.filter((item) => item.isChecked);
    if (bought.length === 0) return;
    let result;
    try {
      result = await addBought(bought.map(toFridgeItem));
    } catch (error) {
      toast.show({
        message: isFridgeFull(error) ? t('fridge.full', { max: maxItems }) : t('errors.generic'),
        tone: 'error',
        'data-cy': 'shopping-list-error-toast',
      });
      return;
    }
    const { moved, skipped } = result;
    if (moved.length > 0) actions.removeMany(moved);
    const movedText = moved.length > 0 ? t('shoppingList.moved', { count: moved.length }) : '';
    const fullText = skipped.length > 0 ? t('shoppingList.movedSomeFull', { count: skipped.length }) : '';
    toast.show({
      message: [movedText, fullText].filter((text) => text !== '').join(' '),
      tone: skipped.length > 0 ? 'error' : 'success',
      'data-cy': 'shopping-list-moved-toast',
    });
  };

  const clearChecked = () => {
    const cleared = list.items.filter((item) => item.isChecked);
    const ids = cleared.map((item) => item.productId);
    if (ids.length === 0) return;
    actions.removeMany(ids, (removedCount) => {
      toast.show({
        message: t('shoppingList.cleared', { count: removedCount }),
        tone: 'success',
        'data-cy': 'shopping-list-cleared-toast',
        action: {
          label: t('common.undo'),
          onClick: () => {
            actions.restore(cleared);
          },
        },
      });
    });
  };

  const removeOne = (productId: string) => {
    const item = list.items.find((candidate) => candidate.productId === productId);
    actions.remove(
      productId,
      item
        ? () => {
            toast.show({
              message: t('shoppingList.removedToast', { name: item.name }),
              tone: 'success',
              'data-cy': 'shopping-list-removed-toast',
              action: {
                label: t('common.undo'),
                onClick: () => {
                  actions.restore([item]);
                },
              },
            });
          }
        : undefined,
    );
  };

  const deleteList = () => {
    actions.deleteList(() => {
      toast.show({
        message: t('shoppingList.deleted'),
        tone: 'success',
        'data-cy': 'shopping-list-deleted-toast',
      });
    });
  };

  if (variant === 'page') {
    return (
      <ShoppingListPageView
        list={list}
        canPrint={canPrint}
        fridgeEmpty={fridgeItems.length === 0}
        addProduct={<ShoppingListAddProduct onExpandedChange={setPickerOpen} />}
        pickerOpen={pickerOpen}
        onToggle={actions.setChecked}
        onRemove={removeOne}
        onMoveToFridge={() => {
          void moveToFridge();
        }}
        onClearChecked={clearChecked}
        onCopy={() => {
          void copy();
        }}
        onDeleteList={deleteList}
      />
    );
  }

  return (
    <ShoppingListView
      list={list}
      variant={variant}
      fill={fill}
      canPrint={canPrint}
      fridgeEmpty={fridgeItems.length === 0}
      addProduct={<ShoppingListAddProduct onExpandedChange={setPickerOpen} />}
      pickerOpen={pickerOpen}
      {...(focusToken === undefined ? {} : { focusToken })}
      {...(collapse === undefined ? {} : { collapse })}
      onToggle={actions.setChecked}
      onRemove={removeOne}
      onMoveToFridge={() => {
        void moveToFridge();
      }}
      onClearChecked={clearChecked}
      onCopy={() => {
        void copy();
      }}
      onDeleteList={deleteList}
    />
  );
}
