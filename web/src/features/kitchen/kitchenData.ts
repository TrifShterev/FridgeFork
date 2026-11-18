import { keepPreviousData, useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { useIsSignedIn } from '../../api/authToken';
import {
  getGetDashboardQueryKey,
  getGetMyCookbookQueryKey,
  getGetMyMealPlanQueryKey,
  getListMyCookbooksQueryKey,
  getListMyMenusQueryKey,
  getSearchKitchenQueryKey,
  useGetMyCookbook,
  useGetMyMealPlan,
  useListMyCookbooks,
  useListMyMenus,
  useSearchKitchen,
} from '../../api/generated/endpoints/me/me';
import { useLanguage } from '../../i18n/useLanguage';

/** What a mutation changed; decides which cached lists are refetched. */
export type KitchenScope = 'saved' | 'menus' | 'cookbooks' | 'plan';

const SCOPE_KEYS: Record<KitchenScope, readonly (readonly unknown[])[]> = {
  // Saved recipes and menus: the dashboard, the menus list and the search results all show them.
  saved: [getGetDashboardQueryKey(), getListMyMenusQueryKey(), getSearchKitchenQueryKey()],
  // Menus show up inside cookbooks and planner entries, so those lists follow.
  menus: [getListMyMenusQueryKey(), getSearchKitchenQueryKey(), getListMyCookbooksQueryKey(), getGetMyMealPlanQueryKey()],
  cookbooks: [getListMyCookbooksQueryKey(), getSearchKitchenQueryKey()],
  plan: [getGetMyMealPlanQueryKey()],
};

/** A prefix test for the keys Orval builds from a path: `[path, ...params]`. A cookbook's detail path starts with the list path. */
function startsWithAny(key: readonly unknown[], prefixes: readonly string[]): boolean {
  const head = key[0];
  return typeof head === 'string' && prefixes.some((prefix) => head.startsWith(prefix));
}

/** Refetches the cached My Kitchen queries a change touches. */
export function useInvalidateKitchen(): (...scopes: readonly KitchenScope[]) => void {
  const queryClient = useQueryClient();
  return useCallback(
    (...scopes) => {
      const prefixes = scopes.flatMap((scope) => SCOPE_KEYS[scope].map((key) => String(key[0])));
      // The cookbook detail (`/me/cookbooks/{id}`) is covered by the list prefix; a menu rename also changes its entries.
      void queryClient.invalidateQueries({ predicate: (query) => startsWithAny(query.queryKey, prefixes) });
    },
    [queryClient],
  );
}

/** The menus list (saved and custom). The cards are in the request language, so the language is part of the key. */
export function useMyMenus(enabled: boolean) {
  const lang = useLanguage();
  return useListMyMenus({ query: { queryKey: [...getListMyMenusQueryKey(), lang], enabled, staleTime: 30_000 } });
}

export function useMyCookbooks(enabled: boolean) {
  const lang = useLanguage();
  return useListMyCookbooks({ query: { queryKey: [...getListMyCookbooksQueryKey(), lang], enabled, staleTime: 30_000 } });
}

export function useMyCookbook(cookbookId: string, enabled: boolean) {
  const lang = useLanguage();
  return useGetMyCookbook(cookbookId, {
    query: { queryKey: [...getGetMyCookbookQueryKey(cookbookId), lang], enabled, staleTime: 15_000 },
  });
}

/** The plan entries of the visible dates; the previous range stays on screen while the next one loads. */
export function useMealPlan(from: string, to: string, enabled: boolean) {
  const lang = useLanguage();
  const params = { from, to };
  return useGetMyMealPlan(params, {
    query: { queryKey: [...getGetMyMealPlanQueryKey(params), lang], enabled, staleTime: 15_000, placeholderData: keepPreviousData },
  });
}

export const MIN_SEARCH_LENGTH = 2;

/** Grouped search over saved and own recipes, menus and cookbooks (the query is already debounced and trimmed). */
export function useKitchenSearch(q: string) {
  const lang = useLanguage();
  const signedIn = useIsSignedIn();
  const params = { q };
  return useSearchKitchen(params, {
    query: {
      queryKey: [...getSearchKitchenQueryKey(params), lang],
      enabled: signedIn && q.length >= MIN_SEARCH_LENGTH,
      staleTime: 15_000,
      placeholderData: keepPreviousData,
    },
  });
}
