import { createContext, useContext } from 'react';
import type { CurrentUserDto } from '../../api/generated/model/currentUserDto';

/** What the user was trying to save when the "Log in to save" modal opened (replayed after login). */
export type PendingSave =
  | { kind: 'recipe'; recipeId: string; slug: string }
  | {
      kind: 'menu';
      menuId: string;
      /** Starter, main and dessert recipe ids, in that order. */
      recipeIds: readonly [string, string, string];
      /** The menu card's cuisine, sent as the saved menu's theme. */
      theme: string | null;
    }
  | { kind: 'fridgeList' };

export type UnsaveTarget = { kind: 'recipe'; recipeId: string } | { kind: 'menu'; menuId: string };

/** Why the login modal opens: a guest tapped Save, or tapped "Spin the fork!". */
export type LoginReason = 'save' | 'spin';

/** A Pro-only feature a signed-in user ran into: the upsell modal explains it and links to the Pro page. */
export type UpsellFeature = 'spinRecipes' | 'saveMenu';

export interface SaveGateApi {
  /**
   * Call when the user taps a Save control. A guest sees the "Log in to save" modal and the request is
   * remembered in memory; a signed-in user gets the save (idempotent on the server).
   */
  requestSave: (pending: PendingSave) => void;
  /** Removes a saved recipe or menu (the Saved toggle on a card that is already saved). */
  requestUnsave: (target: UnsaveTarget) => void;
  /** Opens the login modal for an action that needs an account but is not a save (e.g. "Spin the fork!"). */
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
