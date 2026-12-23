import { useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { refreshAccessToken } from '../../api/http';
import {
  getGetCurrentUserQueryKey,
  getGetDashboardQueryKey,
  getGetMyScanQuotaQueryKey,
  getGetSpinQuotaQueryKey,
} from '../../api/generated/endpoints/me/me';
import { getGetMySubscriptionQueryKey } from '../../api/generated/endpoints/billing/billing';

/**
 * After a plan change by the server (a subscription started, a withdrawal): a new access token carries the new role,
 * then /me, the plan quotas and the subscription are fetched again.
 */
export function useRefreshAccount(): () => Promise<void> {
  const queryClient = useQueryClient();
  return useCallback(async () => {
    await refreshAccessToken();
    const queryKeys = [
      getGetCurrentUserQueryKey(),
      getGetDashboardQueryKey(),
      getGetSpinQuotaQueryKey(),
      getGetMyScanQuotaQueryKey(),
      getGetMySubscriptionQueryKey(),
    ];
    await Promise.all(
      queryKeys.map(async (queryKey) => {
        // Cancel first: a first GET still in flight has no data yet, so invalidating would reuse its old-plan answer.
        await queryClient.cancelQueries({ queryKey });
        await queryClient.invalidateQueries({ queryKey });
      }),
    );
  }, [queryClient]);
}
