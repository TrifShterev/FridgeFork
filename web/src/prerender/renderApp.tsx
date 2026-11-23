import { renderToString } from 'react-dom/server';
import { routes } from '../app/routes';
import { ShellSkeleton } from '../app/ShellSkeleton';
import { preloadLanding } from '../features/home/landingLoader';
import { renderRoutes, type RenderResult, type SeedEntry } from './render';

/** Renders one app URL (e.g. `/en/about`) with the real route table. The landing page must already be loaded. */
export function renderAppPage(url: string, seed?: readonly SeedEntry[]): Promise<RenderResult> {
  return renderRoutes(routes, url, { preload: preloadLanding, ...(seed ? { seed } : {}) });
}

/** Markup of the first-paint skeleton, shown instead of the page to browsers that had a session (see global.css). */
export function renderBootSkeleton(): string {
  return renderToString(<ShellSkeleton />);
}
