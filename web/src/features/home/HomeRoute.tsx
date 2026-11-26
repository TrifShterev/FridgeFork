import { lazy, Suspense } from 'react';
import { stringsReady } from '../../i18n/i18n';
import { KitchenSkeleton } from './KitchenSkeleton';
import { loadLanding } from './landingLoader';
import { useHomeMode } from './useHomeMode';

// Each side loads only for the visitors who need it.
const LandingPage = lazy(loadLanding);
const KitchenHome = lazy(async () => {
  const { KitchenHome: component } = await import('./KitchenHome');
  await stringsReady();
  return { default: component };
});

/** `/:lang`: the landing page for guests, Kitchen Home for signed-in users, a skeleton while the session is restored. */
export function HomeRoute() {
  const mode = useHomeMode();
  if (mode === 'loading') return <KitchenSkeleton />;
  return <Suspense fallback={<KitchenSkeleton />}>{mode === 'kitchen' ? <KitchenHome /> : <LandingPage />}</Suspense>;
}
