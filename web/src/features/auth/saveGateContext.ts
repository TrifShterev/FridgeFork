import { createContext, useContext } from 'react';

/** What the guest was trying to save when the "Log in to save" modal opened (replayed after login). */
export type PendingSave =
  | { kind: 'recipe'; recipeId: string; slug: string }
  | { kind: 'menu'; menuId: string; recipeIds: readonly string[] }
  | { kind: 'fridgeList' };

export interface SaveGateApi {
  /**
   * Call when the user taps a Save control. A guest sees the "Log in to save" modal and the request is
   * remembered in memory; a signed-in user gets the save (accounts arrive in Phase 3).
   */
  requestSave: (pending: PendingSave) => void;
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

/** Returns the remembered save once and forgets it. The login flow (Wave 2.3 / Phase 3) calls this to replay it. */
export function takePendingSave(): PendingSave | null {
  const taken = pending;
  pending = null;
  return taken;
}
