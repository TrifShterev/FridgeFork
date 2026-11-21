import { queryOptions, useQuery, type QueryKey } from '@tanstack/react-query';
import { getSuggestions } from '../../api/generated/endpoints/suggestions/suggestions';
import type { SuggestionsRequest } from '../../api/generated/model/suggestionsRequest';
import { isApiError } from '../../api/problem';
import type { Language } from '../../i18n/languages';
import type { DietId } from '../../lib/diets';
import { timeBounds, type CookingTime } from '../../lib/cookingTime';
import type { FridgeItem } from '../fridge/fridgeStore';

/** Calls up to this many times while the catalogue loads (503 catalogue-not-ready, honouring Retry-After). */
const CATALOGUE_RETRIES = 6;

function toRequest(
  items: readonly FridgeItem[],
  time: CookingTime,
  diets: readonly DietId[],
  recipeRound: number,
  menuRound: number,
): SuggestionsRequest {
  return {
    items: items.map((item) => ({ productId: item.productId, ...(item.quantity ? { quantity: item.quantity } : {}) })),
    ...timeBounds(time),
    ...(diets.length > 0 ? { diets: [...diets] } : {}),
    recipeRound,
    menuRound,
  };
}

/**
 * Identifies the fridge, cooking time and diets a result belongs to. "Spin the fork!" rounds only
 * make sense for one scope, so they reset to 0 when this changes.
 */
export function suggestionsScope(items: readonly FridgeItem[], time: CookingTime, diets: readonly DietId[]): string {
  const ids = items
    .map((item) => `${item.productId}:${JSON.stringify(item.quantity ?? null)}`)
    .sort()
    .join(',');
  return `${ids}|${time}|${[...diets].sort().join(',')}`;
}

/** Number of leading query-key parts that identify the scope (everything before the two rounds). */
const SCOPE_KEY_PARTS = 7;

function sameScope(a: QueryKey, b: QueryKey): boolean {
  return a.slice(0, SCOPE_KEY_PARTS).every((part, index) => part === b[index]);
}

/**
 * The query of one (fridge, filters, recipe round, menu round) set. Shared by `useSuggestions` and by the spin show,
 * which starts the same fetch (`queryClient.query`) so it can wait for the answer; React Query de-duplicates the
 * two while one is in flight, and the cache serves the hook afterwards.
 */
export function suggestionsQueryOptions(
  items: readonly FridgeItem[],
  lang: Language,
  time: CookingTime,
  diets: readonly DietId[],
  recipeRound = 0,
  menuRound = 0,
) {
  const request = toRequest(items, time, diets, recipeRound, menuRound);
  const ids = items
    .map((item) => item.productId)
    .sort()
    .join(',');
  return queryOptions({
    queryKey: [
      'suggestions',
      lang,
      ids,
      JSON.stringify(request.items.map((item) => item.quantity ?? null)),
      request.minMinutes ?? null,
      request.maxMinutes ?? null,
      [...diets].sort().join(','),
      recipeRound,
      menuRound,
    ] as const,
    queryFn: ({ signal }) => getSuggestions(request, { signal }),
    retry: (failureCount, error) => {
      if (isApiError(error)) {
        if (error.kind === 'catalogue-not-ready') return failureCount < CATALOGUE_RETRIES;
        if (error.status >= 400 && error.status < 500) return false;
      }
      return failureCount < 2;
    },
    retryDelay: (attempt, error) =>
      isApiError(error) && error.retryAfterSeconds !== null
        ? Math.min(error.retryAfterSeconds, 10) * 1000
        : Math.min(1000 * 2 ** attempt, 8000),
  });
}

/**
 * POST /suggestions as a query: it is a read, and a query gives caching, de-duplication and retries.
 * The call goes through the generated client function, so it still uses the shared mutator.
 *
 * The rounds are part of the query key, so a round that was shown before ("Rewind") comes straight from
 * the cache. The recipes section is read from a query at (recipeRound, 0) and the menus section from one
 * at (0, menuRound): each section's cache is independent, so spinning one never disturbs the other.
 * While the next round loads, the previous one stays on screen (`isPlaceholderData`).
 */
export function useSuggestions(
  items: readonly FridgeItem[],
  lang: Language,
  time: CookingTime,
  diets: readonly DietId[],
  recipeRound = 0,
  menuRound = 0,
) {
  const options = suggestionsQueryOptions(items, lang, time, diets, recipeRound, menuRound);
  const queryKey = options.queryKey;

  return useQuery({
    ...options,
    enabled: items.length > 0,
    // Keep the previous round on screen while the next one loads, but never another fridge's results.
    placeholderData: (previousData, previousQuery) =>
      previousQuery !== undefined && sameScope(previousQuery.queryKey, queryKey) ? previousData : undefined,
  });
}
