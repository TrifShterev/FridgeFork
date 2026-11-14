import { createContext, useContext } from 'react';
import type { GateReason } from '../../app/paths';
import type { CurrentUserDto } from '../../api/generated/model/currentUserDto';

/**
 * What to add to the shopping list. `recipeIds` are the recipes the products are missing from (0 to 12; empty for a
 * product added by hand), `productIds` the products (1 to 100).
 */
export interface ShoppingListTarget {
  recipeIds: readonly string[];
  productIds: readonly string[];
  /** The ids were cut to the API limits: the toast says so. */
  trimmed?: boolean;
  /** The portions to buy for (1 to 50): only with exactly one recipe, and only when they differ from the recipe's own. */
  servings?: number;
}

/** What the user was trying to save when the "Log in to save" modal opened (replayed after login). */
export type PendingSave =
  | {
      kind: 'recipe';
      recipeId: string;
      slug: string;
      /** Products the recipe is missing at click time: they are added to the shopping list after the save. */
      missingProductIds?: readonly string[];
    }
  | {
      kind: 'menu';
      menuId: string;
      /** Starter, main and dessert recipe ids, in that order. */
      recipeIds: readonly [string, string, string];
      /** The menu card's cuisine, sent as the saved menu's theme. */
      theme: string | null;
      /** Products the menu is missing at click time: they are added to the shopping list after the save. */
      missingProductIds?: readonly string[];
    }
  | { kind: 'fridgeList' }
  | ({ kind: 'shoppingList' } & ShoppingListTarget);

export type UnsaveTarget = { kind: 'recipe'; recipeId: string } | { kind: 'menu'; menuId: string };

/** Why a guest is stopped: they tapped Save, "Spin the fork!", Search or Print. */
export type LoginReason = GateReason;

/** A Pro-only feature a signed-in user ran into: the upsell modal explains it and links to the Pro page. */
export type UpsellFeature = 'spinRecipes' | 'saveMenu' | 'print';

export interface SaveGateApi {
  /**
   * Call when the user taps a Save control. A guest is sent to the plans page with the log-in banner and the
   * request is remembered in memory (replayed after login); a signed-in user gets the save (idempotent on the server).
   */
  requestSave: (pending: PendingSave) => void;
  /**
   * Call when the user taps an "Add to shopping list" control. A guest is sent to the plans page and the add is
   * replayed after login (resolves false). A signed-in user gets the add and a summary toast; resolves true when it
   * went through, false when it was refused (the reason is already shown).
   */
  requestAddToList: (target: ShoppingListTarget) => Promise<boolean>;
  /** Removes a saved recipe or menu (the Saved toggle on a card that is already saved). */
  requestUnsave: (target: UnsaveTarget) => void;
  /** Sends a guest to the plans page (`/pro?gate=<reason>&next=<here>`) for an action that needs an account. */
  requestLogin: (reason: LoginReason) => void;
  /** Opens the Pro upsell for a feature the signed-in user's role does not include. */
  requestUpsell: (feature: UpsellFeature) => void;
  /** Right after sign-in: performs the save the guest asked for, with the new session's capabilities. */
  replayPendingSave: (user: CurrentUserDto) => void;
}

export const SaveGateContext = createContext<SaveGateApi | null>(null);

export function useSaveGate(): SaveGateApi {
  const api = useContext(SaveGateContext);
  if (!api) throw new Error('useSaveGate must be used inside <SaveGateProvider>');
  return api;
}

let pending: PendingSave | null = null;

export function rememberPendingSave(save: PendingSave | null): void {
  pending = save;
}

/** Returns the remembered save once and forgets it. */
export function takePendingSave(): PendingSave | null {
  const taken = pending;
  pending = null;
  return taken;
}
