import { createBrowserRouter, type RouteObject } from 'react-router';
import { AppShell } from './AppShell';
import { NotFoundPage } from './NotFoundPage';
import { RouteErrorPage } from './RouteErrorPage';
import { adminIndexLoader, companyIndexLoader, languageLoader, rootRedirectLoader } from './routeLoaders';
import { ShellSkeleton } from './ShellSkeleton';

// Every page is a lazy route: its code loads in parallel with the language loader.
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
          {
            path: 'fridge/scans',
            lazy: async () => ({ Component: (await import('../features/snapFridge/SnapHistoryPage')).SnapHistoryPage }),
          },
          { path: 'recipes', lazy: async () => ({ Component: (await import('../features/results/ResultsPage')).ResultsPage }) },
          { path: 'recipes/:slug', lazy: async () => ({ Component: (await import('../features/recipe/RecipePage')).RecipePage }) },
          { path: 'diets', lazy: async () => ({ Component: (await import('../features/diets/DietsPage')).DietsPage }) },
          { path: 'dashboard', lazy: async () => ({ Component: (await import('../features/dashboard/DashboardPage')).DashboardPage }) },
          {
            path: 'dashboard/cookbooks/:cookbookId',
            lazy: async () => ({ Component: (await import('../features/kitchen/cookbooks/CookbookPage')).CookbookPage }),
          },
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
          { path: 'signup', lazy: async () => ({ Component: (await import('../features/auth/signup/SignUpPage')).SignUpPage }) },
          {
            path: 'account',
            lazy: async () => ({ Component: (await import('../features/account/AccountPage')).AccountPage }),
          },
          {
            path: 'confirm-email',
            lazy: async () => ({ Component: (await import('../features/auth/ConfirmEmailPage')).ConfirmEmailPage }),
          },
          {
            path: 'auth/external/done',
            lazy: async () => ({ Component: (await import('../features/auth/AuthExternalDonePage')).AuthExternalDonePage }),
          },
          { path: 'terms', lazy: async () => ({ Component: (await import('../features/legal/TermsPage')).TermsPage }) },
          { path: 'privacy', lazy: async () => ({ Component: (await import('../features/legal/PrivacyPage')).PrivacyPage }) },
          { path: 'about', lazy: async () => ({ Component: (await import('../features/about/AboutPage')).AboutPage }) },
          { path: 'contact', lazy: async () => ({ Component: (await import('../features/contact/ContactPage')).ContactPage }) },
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
                path: 'scans',
                lazy: async () => ({ Component: (await import('../features/admin/ScanStatsPage')).ScanStatsPage }),
              },
              {
                path: 'audit',
                lazy: async () => ({ Component: (await import('../features/admin/AuditLogPage')).AuditLogPage }),
              },
              {
                path: 'go-live',
                lazy: async () => ({ Component: (await import('../features/admin/GoLivePage')).GoLivePage }),
              },
              {
                path: 'organizations',
                lazy: async () => ({
                  Component: (await import('../features/admin/organizations/OrganizationsPage')).OrganizationsPage,
                }),
              },
              {
                path: 'organizations/:id',
                lazy: async () => ({
                  Component: (await import('../features/admin/organizations/OrganizationDetailPage')).OrganizationDetailPage,
                }),
              },
            ],
          },
          {
            // The company area is its own lazy group: CompanyLayout is the route guard (login, 403, inactive company). A normal session: no admin idle timeout.
            path: 'company',
            lazy: async () => ({ Component: (await import('../features/company/CompanyLayout')).CompanyLayout }),
            children: [
              { index: true, loader: companyIndexLoader },
              {
                path: 'users',
                lazy: async () => ({ Component: (await import('../features/company/CompanyUsersPage')).CompanyUsersPage }),
              },
              {
                path: 'users/:id',
                lazy: async () => ({ Component: (await import('../features/company/CompanyUserDetailPage')).CompanyUserDetailPage }),
              },
              {
                path: 'submissions',
                lazy: async () => ({ Component: (await import('../features/company/CompanySubmissionsPage')).CompanySubmissionsPage }),
              },
              {
                path: 'submissions/:id',
                lazy: async () => ({
                  Component: (await import('../features/company/CompanySubmissionReviewPage')).CompanySubmissionReviewPage,
                }),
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
