import { useMemo } from 'react';
import { useIsSignedIn } from '../../api/authToken';
import { useDashboard } from '../dashboard/useDashboard';
import { useCapabilities } from './session';

export interface SavedIds {
  recipes: ReadonlySet<string>;
  menus: ReadonlySet<string>;
}

const NONE: SavedIds = { recipes: new Set<string>(), menus: new Set<string>() };

/**
 * Which recipes and menus the signed-in user has saved, to show the saved state on cards and the recipe
 * page. It reuses the dashboard query (one cached GET /me/dashboard) and stays off for guests.
 */
export function useSavedIds(): SavedIds {
  const signedIn = useIsSignedIn();
  const { canSaveRecipes } = useCapabilities();
  const enabled = signedIn && canSaveRecipes;
  const query = useDashboard(enabled);
  const data = enabled ? query.data : undefined;
  return useMemo(
    () =>
      data === undefined
        ? NONE
        : {
            recipes: new Set([...data.recipes.map((saved) => saved.recipe.recipeId), ...data.unavailableRecipeIds]),
            menus: new Set(data.menus.map((menu) => menu.menuId)),
          },
    [data],
  );
}
