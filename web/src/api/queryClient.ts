import { MutationCache, QueryClient } from '@tanstack/react-query';
import { getGetCurrentUserQueryKey } from './generated/endpoints/me/me';
import { isApiError, isLegalAcceptanceRequired } from './problem';

function shouldRetry(failureCount: number, error: unknown): boolean {
  // Client errors are final; network errors and 5xx (e.g. an API cold start) get two retries.
  if (isApiError(error) && error.status >= 400 && error.status < 500 && error.status !== 408) return false;
  return failureCount < 2;
}

export function createQueryClient(): QueryClient {
  const client: QueryClient = new QueryClient({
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
