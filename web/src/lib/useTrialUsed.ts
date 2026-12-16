import { useIsSignedIn } from '../api/authToken';
import { useGetMySubscription } from '../api/generated/endpoints/billing/billing';
import { useCurrentUser } from '../features/auth/session';

/**
 * True when a signed-in account has already used its free trial, so the "Try it free" notes must not be shown.
 * Primary rule: `trialUsedAt` of GET /me is set. A subscription record also counts as used (one trial per account). Guests and fresh accounts: false.
 */
export function useTrialUsed(): boolean {
  const signedIn = useIsSignedIn();
  const user = useCurrentUser(); 
  const subscription = useGetMySubscription({ query: { enabled: signedIn, staleTime: 60_000 } });
  if (!signedIn) return false;
  if (user?.trialUsedAt != null) return true;
  return subscription.data?.subscription != null;
}
