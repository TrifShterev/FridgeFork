import { createBrowserRouter, type RouteObject } from 'react-router';
import type { ParseKeys } from 'i18next';
import type { PlaceholderHandle } from '../features/placeholder/handle';
import { AppShell } from './AppShell';
import { NotFoundPage } from './NotFoundPage';
import { RouteErrorPage } from './RouteErrorPage';
import { adminIndexLoader, languageLoader, rootRedirectLoader } from './routeLoaders';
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
          { path: 'diets', lazy: async () => ({ Component: (await import('../features/diets/DietsPage')).DietsPage }) },
          { path: 'dashboard', lazy: async () => ({ Component: (await import('../features/dashboard/DashboardPage')).DashboardPage }) },
          {
            path: 'shopping-list/print',
            lazy: async () => ({ Component: (await import('../features/shoppingList/ShoppingListPrintPage')).ShoppingListPrintPage }),
          },
          {
            path: 'my-recipes',
            lazy: async () => ({ Component: (await import('../features/userRecipes/MyRecipesPage')).MyRecipesPage }),
          },
          {
            path: 'my-recipes/new',
            lazy: async () => ({ Component: (await import('../features/userRecipes/UserRecipeFormPage')).UserRecipeFormPage }),
          },
          {
            path: 'my-recipes/:id/edit',
            lazy: async () => ({ Component: (await import('../features/userRecipes/UserRecipeFormPage')).UserRecipeFormPage }),
          },
          { path: 'search', lazy: async () => ({ Component: (await import('../features/search/SearchPage')).SearchPage }) },
          { path: 'pro', lazy: async () => ({ Component: (await import('../features/pro/ProPage')).ProPage }) },
          { path: 'login', lazy: async () => ({ Component: (await import('../features/auth/LoginPage')).LoginPage }) },
          { path: 'signup', ...placeholder('nav.signup') },
          {
            path: 'forgot-password',
            lazy: async () => ({ Component: (await import('../features/auth/ForgotPasswordPage')).ForgotPasswordPage }),
          },
          {
            path: 'reset-password',
            lazy: async () => ({ Component: (await import('../features/auth/ResetPasswordPage')).ResetPasswordPage }),
          },
          {
            // The admin area is one lazy chunk group; AdminLayout is the route guard (login, 403, idle timeout).
            path: 'admin',
            lazy: async () => ({ Component: (await import('../features/admin/AdminLayout')).AdminLayout }),
            children: [
              { index: true, loader: adminIndexLoader },
              {
                path: 'review',
                lazy: async () => ({ Component: (await import('../features/admin/ReviewQueuePage')).ReviewQueuePage }),
              },
              {
                path: 'review/:id',
                lazy: async () => ({ Component: (await import('../features/admin/RecipeReviewPage')).RecipeReviewPage }),
              },
              {
                path: 'review/submissions/:id',
                lazy: async () => ({ Component: (await import('../features/admin/SubmissionReviewPage')).SubmissionReviewPage }),
              },
              {
                path: 'recipes',
                lazy: async () => ({ Component: (await import('../features/admin/RecipeListPage')).RecipeListPage }),
              },
              {
                path: 'recipes/new',
                lazy: async () => ({ Component: (await import('../features/admin/RecipeFormPage')).RecipeFormPage }),
              },
              {
                path: 'recipes/:id',
                lazy: async () => ({ Component: (await import('../features/admin/RecipeFormPage')).RecipeFormPage }),
              },
              {
                path: 'users',
                lazy: async () => ({ Component: (await import('../features/admin/UsersPage')).UsersPage }),
              },
              {
                path: 'comments',
                lazy: async () => ({ Component: (await import('../features/admin/CommentsPage')).CommentsPage }),
              },
              {
                path: 'go-live',
                lazy: async () => ({ Component: (await import('../features/admin/GoLivePage')).GoLivePage }),
              },
            ],
          },
          // Static: the error boundary renders it too, so it is in the main chunk anyway.
          { path: '*', Component: NotFoundPage },
        ],
      },
    ],
  },
];

export const router = createBrowserRouter(routes);
