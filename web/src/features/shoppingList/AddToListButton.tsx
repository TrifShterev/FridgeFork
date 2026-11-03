import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import type { ButtonSize, ButtonVariant } from '../../ui/Button/buttonClasses';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { CheckIcon, ListIcon } from '../../ui/Icon/icons';
import { useSaveGate } from '../auth/saveGateContext';
import { isOnList } from './shoppingListModel';
import { useShoppingListIndex } from './useShoppingList';

export interface AddToListButtonProps {
  /** The recipes the products are missing from: one for a recipe card, three for a menu, many for "add all". */
  recipeIds: readonly string[];
  /** The missing products. Nothing renders when there are none. */
  productIds: readonly string[];
  /** The ids were cut to the API limits: the toast says so. */
  trimmed?: boolean;
  /** Portions to buy for; only for a single recipe, and only when they differ from the recipe's own. */
  servings?: number | undefined;
  /** Names the recipe or menu for screen readers (the accessible name says whose products these are). */
  title?: string;
  /** "count" = "Add N missing products to list"; "all" = "Add all missing to list"; "recipe" = "Add those to the shopping list". */
  label?: 'count' | 'all' | 'recipe';
  variant?: ButtonVariant;
  size?: ButtonSize;
  block?: boolean;
  className?: string;
  /** Selector for the button. When every product is already listed it turns into a link with `${data-cy}-on-list`. */
  'data-cy': string;
}

/**
 * "Add N missing to list". A guest gets the login modal and the add is replayed after login. Once every product is
 * on the list the button becomes an "On your list" link to it.
 */
export function AddToListButton({
  recipeIds,
  productIds,
  trimmed = false,
  servings,
  title,
  label = 'count',
  variant = 'outline',
  size = 'md',
  block = true,
  className,
  'data-cy': dataCy,
}: AddToListButtonProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { requestAddToList } = useSaveGate();
  const listed = useShoppingListIndex();
  const [busy, setBusy] = useState(false);

  if (productIds.length === 0) return null;

  if (isOnList(listed, productIds)) {
    return (
      <ButtonLink
        to={paths.shoppingList(lang)}
        variant="ghost"
        size={size}
        block={block}
        iconStart={<CheckIcon size={16} />}
        {...(className ? { className } : {})}
        data-cy={`${dataCy}-on-list`}
      >
        {t('shoppingList.onList')}
      </ButtonLink>
    );
  }

  const add = async () => {
    setBusy(true);
    try {
      await requestAddToList({
        recipeIds,
        productIds,
        ...(trimmed ? { trimmed } : {}),
        ...(servings !== undefined && recipeIds.length === 1 ? { servings } : {}),
      });
    } finally {
      setBusy(false);
    }
  };

  // The visible text. The accessible name must start with exactly this (WCAG 2.5.3 Label in Name), then add the context.
  const visibleLabel =
    label === 'recipe'
      ? t('recipe.listAdd')
      : label === 'all'
        ? t('shoppingList.addAllMissing')
        : t('shoppingList.addMissing', { count: productIds.length });

  return (
    <Button
      variant={variant}
      size={size}
      block={block}
      loading={busy}
      iconStart={<ListIcon size={18} />}
      {...(className ? { className } : {})}
      {...(title ? { 'aria-label': t('shoppingList.addMissingAria', { label: visibleLabel, title }) } : {})}
      onClick={() => {
        void add();
      }}
      data-cy={dataCy}
    >
      {visibleLabel}
    </Button>
  );
}
