import { useQueryClient, type QueryClient } from '@tanstack/react-query';
import { useCallback, useMemo } from 'react';
import { getAccessToken, useIsSignedIn } from '../../api/authToken';
import {
  getGetMyFridgeQueryKey,
  getPreviewShoppingListMissingQueryKey,
  useAddMyFridgeItems,
  useClearMyFridge,
  useGetMyFridge,
  useRemoveMyFridgeItem,
  useUpdateMyFridgeItem,
} from '../../api/generated/endpoints/me/me';
import type { AddFridgeItemDto } from '../../api/generated/model/addFridgeItemDto';
import type { FridgeResponse } from '../../api/generated/model/fridgeResponse';
import type { ProductDto } from '../../api/generated/model/productDto';
import type { QuantityDto } from '../../api/generated/model/quantityDto';
import type { UserFridgeItemDto } from '../../api/generated/model/userFridgeItemDto';
import { isApiError } from '../../api/problem';
import {
  addBoughtProducts,
  addProduct,
  clearFridge,
  getFridge,
  mergeBought,
  restoreProducts,
  MAX_FRIDGE_ITEMS,
  removeProduct,
  useGuestFridge,
  type BoughtProductsResult,
  type FridgeItem,
} from './fridgeStore';

/** The fridge as components see it, for a guest (localStorage) and a signed-in user (server) alike. */
export interface FridgeApi {
  items: readonly FridgeItem[];
  /** 100 for guests; `maxItems` from the server when signed in. */
  maxItems: number;
  /** Signed in and the first load has not finished: `items` is empty only because nothing arrived yet. */
  loading: boolean;
  /** True for the account fridge; expiry dates exist only there. */
  isAccount: boolean;
  /** Adds a product (or replaces its amount). `'full'` when the fridge has no room. Rejects on other failures. */
  add: (product: ProductDto, quantity?: QuantityDto) => Promise<'ok' | 'full'>;
  remove: (productId: string) => Promise<void>;
  clear: () => Promise<void>;
  /**
   * Puts items back after "Clear all" (Undo). Guests: the localStorage store. Signed in: the add mutation keeps the
   * amounts, then the best-before dates are re-applied with one PATCH per dated item.
   */
  restore: (previous: readonly FridgeItem[]) => Promise<void>;
  /** Sets (`yyyy-MM-dd`) or clears (`null`) the best-before date. Account fridge only. */
  setExpiry: (productId: string, expiresOn: string | null) => Promise<void>;
  /** Moves bought shopping-list products in; amounts are summed here because the server replaces. */
  addBought: (bought: readonly FridgeItem[]) => Promise<BoughtProductsResult>;
}

const EMPTY: readonly FridgeItem[] = [];

function fromDto(dto: UserFridgeItemDto): FridgeItem {
  return {
    productId: dto.productId,
    name: dto.name,
    category: dto.category,
    isPantryStaple: dto.isPantryStaple,
    ...(dto.quantity ? { quantity: dto.quantity } : {}),
    ...(dto.expiresOn ? { expiresOn: dto.expiresOn } : {}),
  };
}

function toDto(item: FridgeItem, previous?: UserFridgeItemDto): UserFridgeItemDto {
  return {
    productId: item.productId,
    name: item.name,
    category: item.category,
    isPantryStaple: item.isPantryStaple,
    quantity: item.quantity ?? null,
    expiresOn: item.expiresOn ?? null,
    source: previous?.source ?? 'manual',
    addedAt: previous?.addedAt ?? new Date().toISOString(),
  };
}

/** True when the API refused because the fridge is at its limit. */
export function isFridgeFull(error: unknown): boolean {
  return isApiError(error) && error.status === 409 && error.problem.code === 'fridge-full';
}

// The guest-fridge upload of the current session. `GuestFridgeMerge` registers it; it stays set (settled) until sign-out.
let mergeRun: Promise<void> | null = null;
let mergeWaiters: (() => void)[] = [];

/** Called by `GuestFridgeMerge`: `run` is the upload of this sign-in; `null` resets it on sign-out. */
export function registerGuestMerge(run: Promise<void> | null): void {
  mergeRun = run;
  if (run) {
    const waiters = mergeWaiters;
    mergeWaiters = [];
    for (const wake of waiters) wake();
  }
}

export function hasMergeRun(): boolean {
  return mergeRun !== null;
}

/**
 * Resolves once the guest fridge has been uploaded to the account (or the upload failed). Resolves at once for
 * guests and when the browser holds no guest items. Needed because a replayed save can run in the same commit
 * that signs the user in, before the merge effect has started.
 */
export async function whenFridgeMerged(): Promise<void> {
  if (getAccessToken() === null || getFridge().items.length === 0) return;
  if (!mergeRun) await new Promise<void>((resolve) => mergeWaiters.push(resolve));
  try {
    await mergeRun;
  } catch {
    // A failed merge must not block the replay.
  }
}

// Writes in flight: the cache is refetched once the last one settles, so quick successive edits do not flicker.
let inFlight = 0;

/** Resolves once no fridge write is in flight (gives up after 5 s), so a server-side "missing" add sees the final fridge. */
export async function whenFridgeIdle(): Promise<void> {
  await whenFridgeMerged();
  const deadline = Date.now() + 5000;
  while (inFlight > 0 && Date.now() < deadline) {
    await new Promise((resolve) => setTimeout(resolve, 50));
  }
}

/**
 * Optimistic edit of the cached fridge: applies `apply` at once, calls the server, rolls back on failure and
 * refetches when the last write settles.
 */
async function optimistic(
  queryClient: QueryClient,
  apply: (current: FridgeResponse) => FridgeResponse,
  send: () => Promise<unknown>,
): Promise<void> {
  const key = getGetMyFridgeQueryKey();
  await queryClient.cancelQueries({ queryKey: key });
  const previous = queryClient.getQueryData<FridgeResponse>(key);
  if (previous) queryClient.setQueryData<FridgeResponse>(key, apply(previous));
  inFlight += 1;
  try {
    await send();
  } catch (error) {
    if (previous) queryClient.setQueryData<FridgeResponse>(key, previous);
    throw error;
  } finally {
    inFlight -= 1;
    if (inFlight === 0) {
      void queryClient.invalidateQueries({ queryKey: key });
      void queryClient.invalidateQueries({ queryKey: getPreviewShoppingListMissingQueryKey() });
    }
  }
}

/**
 * One hook for every component that shows or edits the fridge. Guests: the localStorage store, unchanged.
 * Signed in: GET/POST/PATCH/DELETE /me/fridge through the generated hooks, with optimistic updates.
 */
export function useFridge(): FridgeApi {
  const signedIn = useIsSignedIn();
  const guest = useGuestFridge();
  const queryClient = useQueryClient();
  const query = useGetMyFridge({ query: { enabled: signedIn, staleTime: 60_000 } });
  const { mutateAsync: addItems } = useAddMyFridgeItems();
  const { mutateAsync: updateItem } = useUpdateMyFridgeItem();
  const { mutateAsync: removeItem } = useRemoveMyFridgeItem();
  const { mutateAsync: clearAll } = useClearMyFridge();

  const server = signedIn ? query.data : undefined;
  const accountItems = useMemo(() => (server ? server.items.map(fromDto) : EMPTY), [server]);
  const items = signedIn ? accountItems : guest.items;
  const maxItems = server?.maxItems ?? MAX_FRIDGE_ITEMS;

  const add = useCallback(
    async (product: ProductDto, quantity?: QuantityDto): Promise<'ok' | 'full'> => {
      if (!signedIn) return addProduct(product, quantity) ? 'ok' : 'full';
      const existing = items.find((item) => item.productId === product.id);
      if (!existing && items.length >= maxItems) return 'full';
      const incoming: FridgeItem = {
        productId: product.id,
        name: product.name,
        category: product.category,
        isPantryStaple: product.isPantryStaple,
        ...(quantity ? { quantity } : {}),
      };
      try {
        await optimistic(
          queryClient,
          (current) => ({
            ...current,
            items: existing
              ? current.items.map((dto) =>
                  dto.productId === product.id ? { ...dto, quantity: quantity ?? dto.quantity } : dto,
                )
              : [...current.items, toDto(incoming)],
          }),
          () => addItems({ data: { items: [{ productId: product.id, ...(quantity ? { quantity } : {}) }] } }),
        );
        return 'ok';
      } catch (error) {
        if (isFridgeFull(error)) return 'full';
        throw error;
      }
    },
    [addItems, items, maxItems, queryClient, signedIn],
  );

  const remove = useCallback(
    async (productId: string): Promise<void> => {
      if (!signedIn) {
        removeProduct(productId);
        return;
      }
      await optimistic(
        queryClient,
        (current) => ({ ...current, items: current.items.filter((dto) => dto.productId !== productId) }),
        () => removeItem({ productId }),
      );
    },
    [queryClient, removeItem, signedIn],
  );

  const clear = useCallback(async (): Promise<void> => {
    if (!signedIn) {
      clearFridge();
      return;
    }
    await optimistic(queryClient, (current) => ({ ...current, items: [] }), () => clearAll());
  }, [clearAll, queryClient, signedIn]);

  const restore = useCallback(
    async (previous: readonly FridgeItem[]): Promise<void> => {
      if (previous.length === 0) return;
      if (!signedIn) {
        restoreProducts(previous);
        return;
      }
      const body: AddFridgeItemDto[] = previous.map((item) => ({
        productId: item.productId,
        ...(item.quantity ? { quantity: item.quantity } : {}),
      }));
      await optimistic(
        queryClient,
        (current) => {
          const have = new Set(current.items.map((dto) => dto.productId));
          return { ...current, items: [...previous.filter((item) => !have.has(item.productId)).map((item) => toDto(item)), ...current.items] };
        },
        async () => {
          await addItems({ data: { items: body } });
          // Best-before dates are not part of the add request: they go back through the PATCH.
          await Promise.all(
            previous.flatMap((item) =>
              item.expiresOn ? [updateItem({ productId: item.productId, data: { expiresOn: item.expiresOn } })] : [],
            ),
          );
        },
      );
    },
    [addItems, queryClient, signedIn, updateItem],
  );

  const setExpiry = useCallback(
    async (productId: string, expiresOn: string | null): Promise<void> => {
      if (!signedIn) return;
      await optimistic(
        queryClient,
        (current) => ({
          ...current,
          items: current.items.map((dto) => (dto.productId === productId ? { ...dto, expiresOn } : dto)),
        }),
        () => updateItem({ productId, data: expiresOn === null ? { clearExpiresOn: true } : { expiresOn } }),
      );
    },
    [queryClient, signedIn, updateItem],
  );

  const addBought = useCallback(
    async (bought: readonly FridgeItem[]): Promise<BoughtProductsResult> => {
      if (!signedIn) return addBoughtProducts(bought);
      // The server replaces an amount it is given, so the summed amount is computed here.
      const merge = mergeBought(items, bought, maxItems);
      if (merge.moved.length === 0) return { moved: merge.moved, skipped: merge.skipped };
      const byId = new Map(merge.items.map((item) => [item.productId, item]));
      const body: AddFridgeItemDto[] = merge.moved.flatMap((productId) => {
        const item = byId.get(productId);
        return item ? [{ productId, ...(item.quantity ? { quantity: item.quantity } : {}) }] : [];
      });
      const previous = new Map(server?.items.map((dto) => [dto.productId, dto]));
      await optimistic(
        queryClient,
        (current) => ({ ...current, items: merge.items.map((item) => toDto(item, previous.get(item.productId))) }),
        () => addItems({ data: { items: body } }),
      );
      return { moved: merge.moved, skipped: merge.skipped };
    },
    [addItems, items, maxItems, queryClient, server, signedIn],
  );

  const loading = signedIn && query.isPending;

  return useMemo(
    () => ({ items, maxItems, loading, isAccount: signedIn, add, remove, clear, restore, setExpiry, addBought }),
    [add, addBought, clear, restore, items, loading, maxItems, remove, setExpiry, signedIn],
  );
}
