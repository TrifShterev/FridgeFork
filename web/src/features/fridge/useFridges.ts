import { useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { useIsSignedIn } from '../../api/authToken';
import {
  getGetMyFridgeQueryKey,
  getGetMyFridgesQueryKey,
  getPreviewShoppingListMissingQueryKey,
  useCreateMyFridge,
  useDeleteMyFridge,
  useGetMyFridges,
  useRenameMyFridge,
  useSetMyActiveFridge,
} from '../../api/generated/endpoints/me/me';
import type { FridgesResponse } from '../../api/generated/model/fridgesResponse';
import type { FridgeSummaryDto } from '../../api/generated/model/fridgeSummaryDto';
import { whenFridgeIdle } from './useFridge';

const SCANS_URL = '/api/v1/me/fridge/scans';

export interface FridgesApi {
  /** The caller's fridges; `undefined` for a guest and while the first load runs. */
  data: FridgesResponse | undefined;
  /** True when the list is known and the extra-fridge cap is reached (no cap = never). */
  atLimit: boolean;
  /** True while a switch or a delete of the active fridge is on its way. */
  switching: boolean;
  create: (name: string) => Promise<FridgeSummaryDto>;
  rename: (fridgeId: string, name: string) => Promise<FridgeSummaryDto>;
  /** Makes the fridge the active one and reloads everything that follows it. */
  activate: (fridgeId: string) => Promise<void>;
  remove: (fridgeId: string) => Promise<void>;
}

/**
 * The account's fridges (GET /me/fridges) and their actions. The active fridge decides what `/me/fridge`, the
 * shopping list's missing mode and SnapMyFridge read and write, so a switch resets those caches.
 */
export function useFridges(): FridgesApi {
  const signedIn = useIsSignedIn();
  const queryClient = useQueryClient();
  const query = useGetMyFridges({ query: { enabled: signedIn, staleTime: 60_000 } });
  const { mutateAsync: createFridge } = useCreateMyFridge();
  const { mutateAsync: renameFridge } = useRenameMyFridge();
  const { mutateAsync: deleteFridge } = useDeleteMyFridge();
  const { mutateAsync: setActive, isPending: switchPending } = useSetMyActiveFridge();

  const data = signedIn ? query.data : undefined;
  const atLimit = data !== undefined && data.extraFridgeLimit !== null && data.extraFridgeCount >= data.extraFridgeLimit;

  /** The fridge contents now belong to another fridge: drop them (reset, so no stale list flashes) and refetch what follows. */
  const followActiveChange = useCallback(async () => {
    await queryClient.resetQueries({ queryKey: getGetMyFridgeQueryKey() });
    void queryClient.invalidateQueries({ queryKey: getPreviewShoppingListMissingQueryKey() });
    // Scan lists, details and the quota live under /me/fridge/scans.
    void queryClient.invalidateQueries({
      predicate: (q) => typeof q.queryKey[0] === 'string' && q.queryKey[0].startsWith(SCANS_URL),
    });
  }, [queryClient]);

  const create = useCallback(
    async (name: string) => {
      // The copy is taken on the server from the saved fridge: let an edit that is still on its way land first.
      await whenFridgeIdle();
      const created = await createFridge({ data: { name } });
      await queryClient.invalidateQueries({ queryKey: getGetMyFridgesQueryKey() });
      return created;
    },
    [createFridge, queryClient],
  );

  const rename = useCallback(
    async (fridgeId: string, name: string) => {
      const renamed = await renameFridge({ fridgeId, data: { name } });
      await queryClient.invalidateQueries({ queryKey: getGetMyFridgesQueryKey() });
      return renamed;
    },
    [queryClient, renameFridge],
  );

  const activate = useCallback(
    async (fridgeId: string) => {
      await whenFridgeIdle();
      const response = await setActive({ data: { fridgeId } });
      queryClient.setQueryData<FridgesResponse>(getGetMyFridgesQueryKey(), response);
      await followActiveChange();
    },
    [followActiveChange, queryClient, setActive],
  );

  const remove = useCallback(
    async (fridgeId: string) => {
      const wasActive = data?.activeFridgeId === fridgeId;
      await whenFridgeIdle();
      await deleteFridge({ fridgeId });
      await queryClient.invalidateQueries({ queryKey: getGetMyFridgesQueryKey() });
      // Deleting the active fridge hands the role to the main fridge.
      if (wasActive) await followActiveChange();
    },
    [data?.activeFridgeId, deleteFridge, followActiveChange, queryClient],
  );

  return { data, atLimit, switching: switchPending, create, rename, activate, remove };
}
