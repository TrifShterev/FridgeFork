import { useCapabilities } from '../auth/session';
import { AddToListButton } from '../shoppingList/AddToListButton';

export interface KitchenAddToListProps {
  /** The recipes to add the missing ingredients of (a recipe: one id; a menu: its available course ids). */
  recipeIds: readonly string[];
  /** Portions to buy for; only with exactly one recipe. */
  servings?: number | undefined;
  /** Plain-text recipe or menu title, for screen readers. */
  title: string;
  'data-cy': string;
}

/**
 * "Add missing to list" for My Kitchen cards and rows: the server adds every ingredient that is not in the
 * fridge. Shown only on plans that include the shopping list; renders nothing when no recipe is available.
 */
export function KitchenAddToList({ recipeIds, servings, title, 'data-cy': dataCy }: KitchenAddToListProps) {
  const { canUseShoppingList } = useCapabilities();
  if (!canUseShoppingList || recipeIds.length === 0) return null;
  return <AddToListButton recipeIds={recipeIds} servings={servings} title={title} size="sm" block={false} data-cy={dataCy} />;
}
