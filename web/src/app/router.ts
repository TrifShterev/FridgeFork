import { createBrowserRouter, type RouteObject } from 'react-router';
import type { ParseKeys } from 'i18next';
import type { PlaceholderHandle } from '../features/placeholder/handle';
import { AppShell } from './AppShell';
import { NotFoundPage } from './NotFoundPage';
import { RouteErrorPage } from './RouteErrorPage';
import { languageLoader, rootRedirectLoader } from './routeLoaders';
import { ShellSkeleton } from './ShellSkeleton';

// Every page is a lazy route: its code loads in parallel with the language loader.
const placeholder = (titleKey: ParseKeys): Pick<RouteObject, 'lazy' | 'handle'> => ({
  handle: { titleKey } satisfies PlaceholderHandle,
  lazy: async () => ({ Component: (await import('../features/placeholder/PlaceholderPage')).PlaceholderPage }),
});

const routes: RouteObject[] = [
  {
    path: '/',
    loader: rootRedirectLoader,
    HydrateFallback: ShellSkeleton,
  },
  {
    path: '/:lang',
    loader: languageLoader,
    Component: AppShell,
    HydrateFallback: ShellSkeleton,
    children: [
      {
        // Pathless layout so page errors render inside the shell (header and tab bar stay).
        ErrorBoundary: RouteErrorPage,
        children: [
          {
            index: true,
            lazy: async () => ({ Component: (await import('../features/landing/LandingPage')).LandingPage }),
          },
          { path: 'fridge', lazy: async () => ({ Component: (await import('../features/fridge/FridgePage')).FridgePage }) },
          { path: 'recipes', lazy: async () => ({ Component: (await import('../features/results/ResultsPage')).ResultsPage }) },
          { path: 'recipes/:slug', lazy: async () => ({ Component: (await import('../features/recipe/RecipePage')).RecipePage }) },
          { path: 'dashboard/*', ...placeholder('nav.dashboard') },
          { path: 'login', ...placeholder('nav.login') },
          { path: 'signup', ...placeholder('nav.signup') },
          // Static: the error boundary renders it too, so it is in the main chunk anyway.
          { path: '*', Component: NotFoundPage },
        ],
      },
    ],
  },
];

export const router = createBrowserRouter(routes);
