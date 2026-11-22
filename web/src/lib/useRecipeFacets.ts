import { getGetRecipeFacetsQueryKey, useGetRecipeFacets } from '../api/generated/endpoints/recipes/recipes';
import type { RecipeFacetsResponse } from '../api/generated/model/recipeFacetsResponse';
import type { Language } from '../i18n/languages';

const FACETS_STALE_MS = 10 * 60_000;

/** The query key of the facets (shared with the edge Function that seeds it). */
export function facetsQueryKey(lang: Language) {
  return [...getGetRecipeFacetsQueryKey(), lang] as const;
}

/**
 * The cuisine and course hubs with their counts. The language is part of the key (it is sent as Accept-Language), and
 * every caller shares one query, so the header, footer and landing page cost a single request. A failure leaves `data`
 * undefined: callers show their fallback.
 */
export function useRecipeFacets(lang: Language): RecipeFacetsResponse | undefined {
  const query = useGetRecipeFacets(undefined, {
    query: {
      queryKey: facetsQueryKey(lang),
      staleTime: FACETS_STALE_MS,
      refetchOnWindowFocus: false,
      retry: false,
    },
  });
  return query.data;
}
