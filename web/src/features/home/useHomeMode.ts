import { useIsBootstrapping, useIsSignedIn } from '../../api/authToken';

export type HomeMode = 'landing' | 'kitchen' | 'loading';

/**
 * What `/:lang` shows. A signed-in user gets Kitchen Home and a guest gets the landing page. While the start-up refresh
 * is still running for a browser that had a session (the non-secret session hint is set), the answer is "loading": the
 * page shows a Kitchen skeleton instead of flashing the landing page.
 */
export function useHomeMode(): HomeMode {
  const signedIn = useIsSignedIn();
  const bootstrapping = useIsBootstrapping();
  if (signedIn) return 'kitchen';
  return bootstrapping ? 'loading' : 'landing';
}
