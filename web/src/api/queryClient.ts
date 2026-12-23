import {
  MutationCache,
  notifyManager,
  QueryClient,
  type InvalidateOptions,
  type InvalidateQueryFilters,
  type Query,
  type QueryCache,
  type QueryKey,
} from '@tanstack/react-query';
import { getGetCurrentUserQueryKey } from './generated/endpoints/me/me';
import { isApiError, isLegalAcceptanceRequired } from './problem';

function shouldRetry(failureCount: number, error: unknown): boolean {
  // Client errors are final; network errors and 5xx (e.g. an API cold start) get two retries.
  if (isApiError(error) && error.status >= 400 && error.status < 500 && error.status !== 408) return false;
  return failureCount < 2;
}

/** Resolves once the query's first load is over: data, error, reverted, paused (offline) or removed from the cache. */
function firstLoadSettled(cache: QueryCache, query: Query): Promise<void> {
  const isLoading = () =>
    query.state.data === undefined && query.state.fetchStatus === 'fetching' && cache.get(query.queryHash) === query;
  if (!isLoading()) return Promise.resolve();
  return new Promise((resolve) => {
    // Cache listeners run as the state changes; a restart by a later invalidation leaves the query 'fetching'.
    const unsubscribe = cache.subscribe(() => {
      if (isLoading()) return;
      unsubscribe();
      resolve();
    });
  });
}

/**
 * A query whose first GET is still in flight has no data, and TanStack Query then reuses that request instead of sending a
 * new one: an answer from before a write would be cached as fresh. So invalidating first restarts such a load; queries
 * that have data are refetched as usual. This is the one place that handles it: after a write, callers just invalidate.
 * Awaiting it waits for a restarted load to end, also when a later invalidation restarts that load again.
 */
class AppQueryClient extends QueryClient {
  override invalidateQueries<TTaggedQueryKey extends QueryKey = QueryKey>(
    filters?: InvalidateQueryFilters<TTaggedQueryKey>,
    options?: InvalidateOptions,
  ): Promise<void> {
    return notifyManager.batch(() => {
      const cache = this.getQueryCache();
      const restarted: Query[] = [];
      for (const query of cache.findAll(filters)) {
        if (query.state.data !== undefined || query.state.fetchStatus === 'idle') continue;
        if (query.getObserversCount() > 0 && !query.isActive()) {
          // Every component using it has it disabled, so it must not be fetched: just drop the load.
          void query.cancel({ revert: true });
        } else {
          // Also without observers: somebody may be awaiting `queryClient.query(...)`. A silent cancel hands them the
          // new request's promise, so the fetch must follow at once, or the query would stay "fetching" for ever.
          void query.cancel({ silent: true });
          // A failure is kept in the query's state and reaches whoever awaits it.
          query.fetch().catch(() => undefined);
          restarted.push(query);
        }
      }
      const refetched = super.invalidateQueries(filters, options);
      if (restarted.length === 0 || filters?.refetchType === 'none') return refetched;
      // `refetched` follows the request it joined, and resolves early when a later invalidation replaces that request.
      return refetched
        .then(() => Promise.all(restarted.map((query) => firstLoadSettled(cache, query))))
        .then(() => undefined);
    });
  }
}

export function createQueryClient(): QueryClient {
  const client: QueryClient = new AppQueryClient({
    // Runs next to each mutation's own onError. A 403 `legal-acceptance-required` means /me is stale:
    // refetching it brings back `pendingLegal`, which opens the re-accept dialog.
    mutationCache: new MutationCache({
      onError: (error) => {
        if (isLegalAcceptanceRequired(error)) void client.invalidateQueries({ queryKey: getGetCurrentUserQueryKey() });
      },
    }),
    defaultOptions: {
      queries: {
        staleTime: 60_000,
        gcTime: 5 * 60_000,
        retry: shouldRetry,
        retryDelay: (attempt) => Math.min(1000 * 2 ** attempt, 8000),
        refetchOnWindowFocus: false,
      },
      mutations: {
        retry: false,
      },
    },
  });
  return client;
}
