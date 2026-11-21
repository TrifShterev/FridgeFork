import { lazy, Suspense } from 'react';
import { KitchenSkeleton } from './KitchenSkeleton';
import { useHomeMode } from './useHomeMode';

// Each side loads only for the visitors who need it.
const LandingPage = lazy(async () => ({ default: (await import('../landing/LandingPage')).LandingPage }));
const KitchenHome = lazy(async () => ({ default: (await import('./KitchenHome')).KitchenHome }));

/** `/:lang`: the landing page for guests, Kitchen Home for signed-in users, a skeleton while the session is restored. */
export function HomeRoute() {
  const mode = useHomeMode();
  if (mode === 'loading') return <KitchenSkeleton />;
  return <Suspense fallback={<KitchenSkeleton />}>{mode === 'kitchen' ? <KitchenHome /> : <LandingPage />}</Suspense>;
}
