import { useMemo } from 'react';
import { useIsSignedIn } from '../../api/authToken';
import { useListMyRecipes } from '../../api/generated/endpoints/me/me';
import { KitchenMenuKind } from '../../api/generated/model/kitchenMenuKind';
import { KitchenTargetKind } from '../../api/generated/model/kitchenTargetKind';
import { MyRecipeStatus } from '../../api/generated/model/myRecipeStatus';
import { toCourse, type Course } from '../../ui/catalogue';
import { useCapabilities } from '../auth/session';
import { useDashboard } from '../dashboard/useDashboard';
import { useMyMenus } from './kitchenData';
import { useMenuTitle } from './kitchenText';

/** One thing the user can put into a menu, cookbook or plan: a saved or own recipe, or a saved or custom menu. */
export interface PickItem {
  /** `${kind}:${id}`: unique across kinds. */
  key: string;
  kind: KitchenTargetKind;
  id: string;
  title: string;
  /** Recipes only. */
  course: Course | null;
}

export function pickKey(kind: KitchenTargetKind, id: string): string {
  return `${kind}:${id}`;
}

export interface Pickables {
  items: readonly PickItem[];
  isLoading: boolean;
}

/**
 * What the user may pick from: saved recipes, their own approved recipes and, when asked for, their menus.
 * Everything comes from queries the page already holds (dashboard, my recipes, menus list).
 */
export function usePickables(include: { menus: boolean }): Pickables {
  const signedIn = useIsSignedIn();
  const { canSubmitRecipes } = useCapabilities();
  const dashboard = useDashboard(signedIn);
  const mine = useListMyRecipes({ query: { enabled: signedIn && canSubmitRecipes, staleTime: 30_000 } });
  const menus = useMyMenus(signedIn && include.menus);
  const menuTitle = useMenuTitle();

  const dashboardData = dashboard.data;
  const mineItems = mine.data?.items;
  const menuItems = menus.data?.menus;
  const items = useMemo(() => {
    const out: PickItem[] = [];
    const seen = new Set<string>();
    for (const { recipe } of dashboardData?.recipes ?? []) {
      seen.add(recipe.recipeId);
      out.push({ key: pickKey(KitchenTargetKind.recipe, recipe.recipeId), kind: KitchenTargetKind.recipe, id: recipe.recipeId, title: recipe.title, course: toCourse(recipe.course) });
    }
    for (const own of mineItems ?? []) {
      if ((own.status !== MyRecipeStatus.public && own.status !== MyRecipeStatus.private) || seen.has(own.id)) continue;
      out.push({ key: pickKey(KitchenTargetKind.recipe, own.id), kind: KitchenTargetKind.recipe, id: own.id, title: own.title, course: toCourse(own.course) });
    }
    if (include.menus) {
      for (const menu of menuItems ?? []) {
        const kind = menu.kind === KitchenMenuKind.custom ? KitchenTargetKind.customMenu : KitchenTargetKind.savedMenu;
        out.push({ key: pickKey(kind, menu.id), kind, id: menu.id, title: menuTitle(menu), course: null });
      }
    }
    return out;
  }, [dashboardData, include.menus, menuItems, menuTitle, mineItems]);

  return { items, isLoading: dashboard.isPending || (include.menus && menus.isPending) };
}
