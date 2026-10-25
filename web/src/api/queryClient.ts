import { QueryClient } from '@tanstack/react-query';
import { isApiError } from './problem';

function shouldRetry(failureCount: number, error: unknown): boolean {
  // Client errors are final; network errors and 5xx (e.g. an API cold start) get two retries.
  if (isApiError(error) && error.status >= 400 && error.status < 500 && error.status !== 408) return false;
  return failureCount < 2;
}

export function createQueryClient(): QueryClient {
  return new QueryClient({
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
}
