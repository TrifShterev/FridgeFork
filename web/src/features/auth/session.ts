import { useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { clearSession, setAccessToken, setIdleTimeoutMinutes, useIsSignedIn } from '../../api/authToken';
import { useLogout } from '../../api/generated/endpoints/auth/auth';
import { getGetCurrentUserQueryKey, useGetCurrentUser } from '../../api/generated/endpoints/me/me';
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
