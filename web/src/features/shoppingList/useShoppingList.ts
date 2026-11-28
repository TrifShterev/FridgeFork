import { useQueryClient, type Mutation, type QueryClient } from '@tanstack/react-query';
import { useCallback, useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { trackShoppingListCreated } from '../../analytics/events';
import { useIsSignedIn } from '../../api/authToken';
import {
  getGetShoppingListQueryKey,
  getPreviewShoppingListMissingQueryKey,
  useAddShoppingListItems,
  useDeleteShoppingList,
  useGetShoppingList,
  useRemoveShoppingListItem,
  useRemoveShoppingListItems,
  useSetShoppingListItemChecked,
  useSetShoppingListRecipeServings,
} from '../../api/generated/endpoints/me/me';
import type { ShoppingListItemDto } from '../../api/generated/model/shoppingListItemDto';
import type { ShoppingListResponse } from '../../api/generated/model/shoppingListResponse';
import { isApiError } from '../../api/problem';
import { useLanguage } from '../../i18n/useLanguage';
import { useToast } from '../../ui/Toast/toastContext';
import { useCapabilities } from '../auth/session';
import { emptied, listedRecipeIds, listedServings, withChecked, withoutProducts, withRecipeServings } from './shoppingListModel';

/** Every shopping-list write shares this scope, so TanStack Query runs them one after the other, in click order. */
export const SHOPPING_LIST_SCOPE = { id: 'shopping-list' } as const;

/** Used for the "list is full" message when no list is cached to read the limit from. */
const DEFAULT_LIST_LIMIT = 200;

/**
 * GET /me/shopping-list. Names and recipe titles come back in the request language, so the language is part of
 * the key. Invalidate or edit with getGetShoppingListQueryKey(): it is a prefix of every language's key.
 */
export function useShoppingList(enabled: boolean) {
  const lang = useLanguage();
  return useGetShoppingList({
    query: { queryKey: [...getGetShoppingListQueryKey(), lang], enabled, staleTime: 60_000 },
  });
}

const selectProductIds = (list: ShoppingListResponse): ReadonlySet<string> => new Set(list.items.map((item) => item.productId));

/**
 * The product ids on the signed-in user's list (undefined until known, and for guests), for the "On your list"
 * state of the add buttons. Shares the cached list with useShoppingList: one request per page.
 */
export function useShoppingListIndex(): ReadonlySet<string> | undefined {
  const lang = useLanguage();
  const signedIn = useIsSignedIn();
  const { canUseShoppingList } = useCapabilities();
  const enabled = signedIn && canUseShoppingList;
  const query = useGetShoppingList({
    query: { queryKey: [...getGetShoppingListQueryKey(), lang], enabled, staleTime: 60_000, select: selectProductIds },
  });
  return enabled ? query.data : undefined;
}

/** The ids of the recipes that have items on the signed-in user's list (undefined until known, and for guests). */
export function useListedRecipeIds(): ReadonlySet<string> | undefined {
  const lang = useLanguage();
  const signedIn = useIsSignedIn();
  const { canUseShoppingList } = useCapabilities();
  const enabled = signedIn && canUseShoppingList;
  const query = useGetShoppingList({
    query: { queryKey: [...getGetShoppingListQueryKey(), lang], enabled, staleTime: 60_000, select: listedRecipeIds },
  });
  return enabled ? query.data : undefined;
}

function isListMutation(mutation: Mutation<unknown, unknown>): boolean {
  return mutation.options.scope?.id === SHOPPING_LIST_SCOPE.id;
}

/**
 * Refetches the list once the last queued write is done, so a burst of ticks costs one request. The write that is
 * settling still counts as pending while this runs, hence "more than one".
 */
function settle(queryClient: QueryClient): void {
  if (queryClient.isMutating({ predicate: isListMutation }) > 1) return;
  void queryClient.invalidateQueries({ queryKey: getGetShoppingListQueryKey() });
  void queryClient.invalidateQueries({ queryKey: getPreviewShoppingListMissingQueryKey() });
}

/**
 * Toast for a failed list write. `kind: 'add'` means a recipe or product was not found (404): the recipe may have
 * been taken off the site since the card was shown.
 */
export function useShoppingListFailure(): (error: unknown, kind?: 'add') => void {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  return useCallback(
    (error, kind) => {
      if (isApiError(error)) {
        if (error.status === 409 && error.problem.code === 'shopping-list-full') {
          const cached = queryClient.getQueriesData<ShoppingListResponse>({ queryKey: getGetShoppingListQueryKey() });
          const limit = cached.find(([, list]) => list !== undefined)?.[1]?.limit ?? DEFAULT_LIST_LIMIT;
          toast.show({ message: t('shoppingList.full', { limit }), tone: 'error', 'data-cy': 'shopping-list-full-toast' });
          return;
        }
        if (error.kind === 'network') {
          toast.show({ message: t('errors.network'), tone: 'error', 'data-cy': 'shopping-list-error-toast' });
          return;
        }
        if (error.status === 404 && kind === 'add') {
          toast.show({ message: t('saved.notListed'), tone: 'error', 'data-cy': 'shopping-list-error-toast' });
          return;
        }
      }
      toast.show({ message: t('shoppingList.error'), tone: 'error', 'data-cy': 'shopping-list-error-toast' });
    },
    [queryClient, t, toast],
  );
}

/** POST /me/shopping-list/items, queued with the other list writes and followed by a refetch of the list. */
export function useAddToShoppingList() {
  const queryClient = useQueryClient();
  return useAddShoppingListItems({
    mutation: {
      scope: SHOPPING_LIST_SCOPE,
      onSuccess: () => {
        trackShoppingListCreated('recipes');
      },
      onSettled: () => {
        settle(queryClient);
      },
    },
  });
}

type Snapshot = [queryKey: readonly unknown[], list: ShoppingListResponse | undefined][];

/**
 * Options that make a write optimistic: the cached list (every language) is edited at once, put back if the
 * server refuses, and refetched when the queue of writes is empty.
 */
function useOptimisticWrite<TVariables>(edit: (list: ShoppingListResponse, variables: TVariables) => ShoppingListResponse) {
  const queryClient = useQueryClient();
  const fail = useShoppingListFailure();
  return {
    scope: SHOPPING_LIST_SCOPE,
    onMutate: async (variables: TVariables): Promise<Snapshot> => {
      // A refetch that is already in flight would overwrite the edit with the old list.
      await queryClient.cancelQueries({ queryKey: getGetShoppingListQueryKey() });
      const snapshot = queryClient.getQueriesData<ShoppingListResponse>({ queryKey: getGetShoppingListQueryKey() });
      queryClient.setQueriesData<ShoppingListResponse>({ queryKey: getGetShoppingListQueryKey() }, (list) =>
        list ? edit(list, variables) : list,
      );
      return snapshot;
    },
    onError: (error: unknown, _variables: TVariables, snapshot: Snapshot | undefined) => {
      for (const [key, list] of snapshot ?? []) queryClient.setQueryData(key, list);
      fail(error);
    },
    onSettled: () => {
      settle(queryClient);
    },
  };
}

/**
 * PUT /me/shopping-list/recipes/{recipeId}/servings: optimistic, queued with the other writes. A 404 means the recipe
 * left the list meanwhile: nothing to tell, the refetch that follows shows the list as it is.
 */
export function useSetRecipeListServings() {
  const write = useOptimisticWrite((list, variables: { recipeId: string; data: { servings: number } }) =>
    withRecipeServings(list, variables.recipeId, variables.data.servings),
  );
  const { onError } = write;
  return useSetShoppingListRecipeServings({
    mutation: {
      ...write,
      onError: (error, variables, snapshot) => {
        if (isApiError(error) && error.status === 404) return;
        onError(error, variables, snapshot);
      },
    },
  });
}

/** The servings the user's list holds for a recipe (undefined: not on the list, a guest, or still loading). */
export function useListedServings(slug: string): number | undefined {
  const lang = useLanguage();
  const signedIn = useIsSignedIn();
  const { canUseShoppingList } = useCapabilities();
  const enabled = signedIn && canUseShoppingList && slug !== '';
  const select = useCallback((list: ShoppingListResponse) => listedServings(list, slug), [slug]);
  const query = useGetShoppingList({
    query: { queryKey: [...getGetShoppingListQueryKey(), lang], enabled, staleTime: 60_000, select },
  });
  return enabled ? query.data : undefined;
}

export interface ShoppingListActions {
  setChecked: (productId: string, isChecked: boolean) => void;
  /** Removes one product; `onDone` runs once the server has done it. */
  remove: (productId: string, onDone?: () => void) => void;
  /** Removes the products (bought ones moved to the fridge, or cleared); `onDone` gets how many were on the list. */
  removeMany: (productIds: readonly string[], onDone?: (removedCount: number) => void) => void;
  deleteList: (onDone?: () => void) => void;
  /**
   * Undo for a removal: puts the products back as manual entries (the API has no way to re-attach them to a recipe,
   * so amounts that came from recipes are not restored) and re-ticks the ones that were bought.
   */
  restore: (items: readonly ShoppingListItemDto[]) => void;
}

/** The list's writes. Each updates the screen first and reports a failure with a toast after rolling back. */
export function useShoppingListActions(): ShoppingListActions {
  const check = useSetShoppingListItemChecked({
    mutation: useOptimisticWrite((list, variables: { productId: string; data: { isChecked: boolean } }) =>
      withChecked(list, variables.productId, variables.data.isChecked),
    ),
  });
  const remove = useRemoveShoppingListItem({
    mutation: useOptimisticWrite((list, variables: { productId: string }) => withoutProducts(list, [variables.productId])),
  });
  const removeMany = useRemoveShoppingListItems({
    mutation: useOptimisticWrite((list, variables: { data: { productIds: string[] } }) => withoutProducts(list, variables.data.productIds)),
  });
  const deleteList = useDeleteShoppingList({
    mutation: useOptimisticWrite((list) => emptied(list)),
  });

  const add = useAddToShoppingList();
  const { mutate: mutateAdd } = add;
  const { mutate: mutateCheck } = check;
  const { mutate: mutateRemove } = remove;
  const { mutate: mutateRemoveMany } = removeMany;
  const { mutate: mutateDelete } = deleteList;

  return useMemo<ShoppingListActions>(
    () => ({
      setChecked: (productId, isChecked) => {
        mutateCheck({ productId, data: { isChecked } });
      },
      remove: (productId, onDone) => {
        mutateRemove(
          { productId },
          onDone
            ? {
                onSuccess: () => {
                  onDone();
                },
              }
            : undefined,
        );
      },
      restore: (items) => {
        if (items.length === 0) return;
        mutateAdd({ data: { recipeIds: [], productIds: items.map((item) => item.productId) } });
        // Writes share one queue, so the ticks run after the add.
        for (const item of items) {
          if (item.isChecked) mutateCheck({ productId: item.productId, data: { isChecked: true } });
        }
      },
      removeMany: (productIds, onDone) => {
        mutateRemoveMany(
          { data: { productIds: [...productIds] } },
          onDone
            ? {
                onSuccess: (result) => {
                  onDone(result.removedCount);
                },
              }
            : undefined,
        );
      },
      deleteList: (onDone) => {
        mutateDelete(
          undefined,
          onDone
            ? {
                onSuccess: () => {
                  onDone();
                },
              }
            : undefined,
        );
      },
    }),
    [mutateAdd, mutateCheck, mutateDelete, mutateRemove, mutateRemoveMany],
  );
}
