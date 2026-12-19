import { useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { clearSession, setAccessToken, setIdleTimeoutMinutes, useIsSignedIn } from '../../api/authToken';
import { useLogout } from '../../api/generated/endpoints/auth/auth';
import { getGetCurrentUserQueryKey, useGetCurrentUser } from '../../api/generated/endpoints/me/me';
import type { CapabilitiesDto } from '../../api/generated/model/capabilitiesDto';
import type { CurrentUserDto } from '../../api/generated/model/currentUserDto';
import type { SessionResponse } from '../../api/generated/model/sessionResponse';

export const ADMIN_ROLE = 'Admin';

export function isAdminUser(user: CurrentUserDto | null | undefined): boolean {
  return user?.roles.includes(ADMIN_ROLE) === true;
}

/** The signed-in user from GET /me (null for guests and until it loads). */
export function useCurrentUser(): CurrentUserDto | null {
  const signedIn = useIsSignedIn();
  const query = useGetCurrentUser({ query: { enabled: signedIn, staleTime: 5 * 60_000 } });
  return signedIn ? (query.data ?? null) : null;
}

/** The /me request as a whole, for the places that must tell "still loading" from "failed" (and retry). */
export function useCurrentUserState(): { user: CurrentUserDto | null; failed: boolean; fetching: boolean; retry: () => void } {
  const signedIn = useIsSignedIn();
  const query = useGetCurrentUser({ query: { enabled: signedIn, staleTime: 5 * 60_000 } });
  return {
    user: signedIn ? (query.data ?? null) : null,
    failed: signedIn && query.isError && query.data === undefined,
    fetching: query.isFetching,
    retry: () => {
      void query.refetch();
    },
  };
}

/** Stores a fresh session: the token in memory, the idle limit, and the user for the header. */
export function useCompleteSignIn(): (session: SessionResponse) => void {
  const queryClient = useQueryClient();
  return useCallback(
    (session) => {
      setIdleTimeoutMinutes(session.idleTimeoutMinutes);
      setAccessToken(session.accessToken);
      queryClient.setQueryData(getGetCurrentUserQueryKey(), session.user);
    },
    [queryClient],
  );
}

/** What a guest may do: nothing that needs an account. */
export const GUEST_CAPABILITIES: CapabilitiesDto = {
  canSpinMenus: false,
  canSpinRecipes: false,
  recipeSpinLimit: 0,
  menuSpinLimit: 0,
  canSaveRecipes: false,
  savedRecipeLimit: null,
  canSaveMenus: false,
  savedMenuLimit: null,
  recipePrint: 'none',
  canPrintShoppingList: false,
  canUseShoppingList: false,
  canSubmitRecipes: false,
  canSearchCatalogue: false,
  canManageRecipes: false,
  canManageAi: false,
  canReviewNutrition: false,
  canManageUsers: false,
  canManageAdmins: false,
  canComment: false,
  canRateRecipes: false,
  canModerateComments: false,
  canSnapFridge: false,
  snapFridgeDailyLimit: 0,
  snapFridgeInBeta: false,
  canBuildMenus: false,
  customMenuLimit: 0,
  canUseCookbooks: false,
  cookbookLimit: 0,
  canUsePlanner: false,
  plannerDaysAhead: 0,
  canUseSmartBasket: false,
  smartBasketEnabled: false,
  canSaveFridges: false,
  extraFridgeLimit: 0,
  canManageCompanyUsers: false,
  canModerateCompanyRecipes: false,
  canManageOrganizations: false,
  hasBusinessPlan: false,
};

/** The signed-in user's capabilities from GET /me (guest defaults while signed out or loading). Never compare role strings for features. */
export function useCapabilities(): CapabilitiesDto {
  return useCurrentUser()?.capabilities ?? GUEST_CAPABILITIES;
}

/** True while signed in but GET /me has not answered: the capabilities are then only the guest defaults, so no limit or upsell may be decided. */
export function useCapabilitiesPending(): boolean {
  const user = useCurrentUser();
  const signedIn = useIsSignedIn();
  return signedIn && user === null;
}

/** Ends the session on the server (best effort), then forgets it here and drops every cached account query. */
export function useSignOut(): () => Promise<void> {
  const queryClient = useQueryClient();
  const { mutateAsync } = useLogout();
  return useCallback(async () => {
    try {
      await mutateAsync();
    } catch {
      // The server session may already be gone; the local session ends either way.
    }
    clearSession();
    queryClient.removeQueries();
  }, [mutateAsync, queryClient]);
}
