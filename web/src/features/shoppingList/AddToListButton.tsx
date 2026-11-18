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
import { useListedRecipeIds, useShoppingListIndex } from './useShoppingList';

export interface AddToListButtonProps {
  /** The recipes to add from: one for a recipe card, a menu's courses, many for "add all". */
  recipeIds: readonly string[];
  /**
   * Chosen products (each a line of one of the recipes). Omit for missing mode: the server adds every ingredient
   * that is not in the user's fridge. Nothing renders when it is an empty array.
   */
  productIds?: readonly string[];
  /** Missing mode only: product ids used just to show "On your list" once all of them are listed. */
  onListIds?: readonly string[];
  /** Portions to buy for; only for a single recipe, and only when they differ from the recipe's own. */
  servings?: number | undefined;
  /** Names the recipe or menu for screen readers (the accessible name says whose products these are). */
  title?: string;
  /** "missing" = "Add missing to list" (count-free); "count" = "Add N products to list" (chosen mode); "all" = "Add all missing to list"; "recipe" = "Add those to the shopping list". */
  label?: 'missing' | 'count' | 'all' | 'recipe';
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
  onListIds,
  servings,
  title,
  label = 'missing',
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
  const listedRecipes = useListedRecipeIds();
  const [busy, setBusy] = useState(false);

  if (productIds?.length === 0 || (recipeIds.length === 0 && productIds === undefined)) return null;

  // Missing mode: the server picks the products, so "on the list" means every recipe already has items sourced from it.
  const onList =
    productIds !== undefined || onListIds !== undefined
      ? isOnList(listed, productIds ?? onListIds ?? [])
      : listedRecipes !== undefined && recipeIds.length > 0 && recipeIds.every((id) => listedRecipes.has(id));

  if (onList) {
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
        ...(productIds !== undefined ? { productIds } : {}),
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
        : label === 'count' && productIds !== undefined
          ? t('shoppingList.addMissing', { count: productIds.length })
          : t('shoppingList.addMissingToList');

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
