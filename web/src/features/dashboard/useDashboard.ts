import { getGetDashboardQueryKey, useGetDashboard } from '../../api/generated/endpoints/me/me';
import { useLanguage } from '../../i18n/useLanguage';

/**
 * GET /me/dashboard. The cards are in the request language, so the language is part of the key.
 * Invalidate with getGetDashboardQueryKey(): it is a prefix of every language's key.
 */
export function useDashboard(enabled: boolean) {
  const lang = useLanguage();
  return useGetDashboard({
    query: { queryKey: [...getGetDashboardQueryKey(), lang], enabled, staleTime: 60_000, refetchOnMount: 'always' },
  });
}
