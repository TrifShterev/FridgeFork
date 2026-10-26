import { keepPreviousData, type QueryClient } from '@tanstack/react-query';
import {
  getSearchProductsQueryKey,
  searchProducts,
  useSearchProducts,
} from '../../api/generated/endpoints/products/products';
import type { SearchProductsParams } from '../../api/generated/model/searchProductsParams';
import type { Language } from '../../i18n/languages';

// Product names come back in the request language, so the language is part of every cache key.
function productsKey(params: SearchProductsParams, lang: Language) {
  return [...getSearchProductsQueryKey(params), lang] as const;
}

/** GET /products as a query. Keeps the previous list on screen while the next keystroke loads. */
export function useProductSearch(params: SearchProductsParams, lang: Language, enabled = true) {
  return useSearchProducts(params, {
    query: { queryKey: productsKey(params, lang), enabled, placeholderData: keepPreviousData, staleTime: 5 * 60_000 },
  });
}

/** One-off GET /products (the Add button), sharing the cache with useProductSearch. */
export function fetchProducts(queryClient: QueryClient, params: SearchProductsParams, lang: Language) {
  return queryClient.query({
    queryKey: productsKey(params, lang),
    queryFn: ({ signal }) => searchProducts(params, { signal }),
    staleTime: 5 * 60_000,
  });
}
