import type { RouteObject } from 'react-router';
import { AppLayout } from '../app/AppLayout';
import { AppShell } from '../app/AppShell';
import { NotFoundPage } from '../app/NotFoundPage';
import { PublicLayout } from '../app/PublicLayout';
import { RouteErrorPage } from '../app/RouteErrorPage';
import { NOINDEX } from '../app/routeHandles';
import { languageLoader } from '../app/routeLoaders';
import { ShellSkeleton } from '../app/ShellSkeleton';
import { withStrings } from '../app/withStrings';

// The route table of the edge Functions: the same shell and layouts as src/app/routes.ts, but only the pages a Function
// renders (a recipe, the two hubs and the 404). The full table would pull every lazy page (admin included) into the
// Functions bundle. Keep the layout nesting in step with routes.ts.
export const edgeRoutes: RouteObject[] = withStrings([
  {
    path: '/:lang',
    loader: languageLoader,
    Component: AppShell,
    HydrateFallback: ShellSkeleton,
    children: [
      {
        Component: PublicLayout,
        children: [
          {
            ErrorBoundary: RouteErrorPage,
            children: [
              {
                path: 'recipes/cuisine/:c',
                lazy: async () => ({ Component: (await import('../features/hubs/HubPage')).CuisineHubPage }),
              },
              {
                path: 'recipes/course/:c',
                lazy: async () => ({ Component: (await import('../features/hubs/HubPage')).CourseHubPage }),
              },
              { path: '*', handle: NOINDEX, Component: NotFoundPage },
            ],
          },
        ],
      },
      {
        Component: AppLayout,
        children: [
          {
            ErrorBoundary: RouteErrorPage,
            children: [{ path: 'recipes/:slug', lazy: async () => ({ Component: (await import('../features/recipe/RecipePage')).RecipePage }) }],
          },
        ],
      },
    ],
  },
]);
