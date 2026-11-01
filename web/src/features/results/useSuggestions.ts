import { useQuery } from '@tanstack/react-query';
import { useMemo } from 'react';
import { getSuggestions } from '../../api/generated/endpoints/suggestions/suggestions';
import type { SuggestionsRequest } from '../../api/generated/model/suggestionsRequest';
import { isApiError } from '../../api/problem';
import type { Language } from '../../i18n/languages';
import type { DietId } from '../../lib/diets';
import { timeBounds, type CookingTime } from '../../lib/cookingTime';
import type { FridgeItem } from '../fridge/fridgeStore';

/** Calls up to this many times while the catalogue loads (503 catalogue-not-ready, honouring Retry-After). */
const CATALOGUE_RETRIES = 6;

function toRequest(items: readonly FridgeItem[], time: CookingTime, diets: readonly DietId[]): SuggestionsRequest {
  return {
    items: items.map((item) => ({ productId: item.productId, ...(item.quantity ? { quantity: item.quantity } : {}) })),
    ...timeBounds(time),
    ...(diets.length > 0 ? { diets: [...diets] } : {}),
  };
}

/**
 * POST /suggestions as a query: it is a read, and a query gives caching, de-duplication and retries.
 * The call goes through the generated client function, so it still uses the shared mutator.
 */
export function useSuggestions(items: readonly FridgeItem[], lang: Language, time: CookingTime, diets: readonly DietId[]) {
  const request = useMemo(() => toRequest(items, time, diets), [items, time, diets]);
  const ids = items
    .map((item) => item.productId)
    .sort()
    .join(',');

  return useQuery({
    queryKey: [
      'suggestions',
      lang,
      ids,
      JSON.stringify(request.items.map((item) => item.quantity ?? null)),
      request.minMinutes ?? null,
      request.maxMinutes ?? null,
      [...diets].sort().join(','),
    ],
    queryFn: ({ signal }) => getSuggestions(request, { signal }),
    enabled: items.length > 0,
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
