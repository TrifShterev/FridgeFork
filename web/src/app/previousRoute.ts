import type { Location } from 'react-router';

export interface RouteRef {
  pathname: string;
  search: string;
}

let tracked: { key: string; here: RouteRef; before: RouteRef | null } | null = null;

/**
 * Remembers the in-app route the user came from. Called while AppShell renders (before the page does); it is
 * idempotent per history entry (`location.key`), so a repeated render changes nothing.
 */
export function trackRoute(location: Location): void {
  if (tracked?.key === location.key) return;
  const here = { pathname: location.pathname, search: location.search };
  tracked = { key: location.key, here, before: tracked && tracked.here.pathname !== here.pathname ? tracked.here : (tracked?.before ?? null) };
}

/** The route the user came from inside the app, or null when this page was opened directly. */
export function previousRoute(): RouteRef | null {
  return tracked?.before ?? null;
}

export type BackLabel = 'home' | 'results' | 'fridge' | 'kitchen' | 'search' | 'diets' | 'myRecipes' | 'previous';

const LABELS: Record<string, BackLabel> = {
  '': 'home',
  recipes: 'results',
  fridge: 'fridge',
  dashboard: 'kitchen',
  search: 'search',
  diets: 'diets',
  'my-recipes': 'myRecipes',
};

/** Key under `recipe.backTo.*` that names the destination ("previous" when it has no better name). */
export function backLabelKey(route: RouteRef | null): BackLabel {
  if (route === null) return 'results';
  const segment = route.pathname.split('/')[2] ?? '';
  return LABELS[segment] ?? 'previous';
}
