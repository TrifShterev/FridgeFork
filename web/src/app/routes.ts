import type { RouteObject } from 'react-router';
import { HomeLayout } from '../features/home/HomeLayout';
import { AppLayout } from './AppLayout';
import { AppShell } from './AppShell';
import { NotFoundPage } from './NotFoundPage';
import { PublicLayout } from './PublicLayout';
import { RouteErrorPage } from './RouteErrorPage';
import { AUTH_PAGE, NOINDEX } from './routeHandles';
import { adminIndexLoader, companyIndexLoader, languageLoader, rootRedirectLoader } from './routeLoaders';
import { ShellSkeleton } from './ShellSkeleton';
import { withStrings } from './withStrings';

// Every page is a lazy route: its code loads in parallel with the language loader.
//
// Routes are grouped by layout:
// - PublicLayout (top header and footer): auth, legal, about, contact, the SnapMyFridge landing, the recipe hubs, the blog.
// - AppLayout (sidebar, top bar, tab bar): every other page, including admin and company, which keep their own sub-navigation.
// - HomeLayout: `/:lang` only. Guests get the landing page in PublicLayout, signed-in users get Kitchen Home in AppLayout.
//
// `handle: NOINDEX` marks a private or empty page: the shell renders noindex,nofollow for it.

/** Public pages. */
const publicRoutes: RouteObject[] = [
  { path: 'login', handle: AUTH_PAGE, lazy: async () => ({ Component: (await import('../features/auth/LoginPage')).LoginPage }) },
  { path: 'signup', handle: AUTH_PAGE, lazy: async () => ({ Component: (await import('../features/auth/signup/SignUpPage')).SignUpPage }) },
  {
    path: 'forgot-password',
    handle: AUTH_PAGE,
    lazy: async () => ({ Component: (await import('../features/auth/ForgotPasswordPage')).ForgotPasswordPage }),
  },
  {
    path: 'reset-password',
    handle: AUTH_PAGE,
    lazy: async () => ({ Component: (await import('../features/auth/ResetPasswordPage')).ResetPasswordPage }),
  },
  {
    path: 'confirm-email',
    handle: AUTH_PAGE,
    lazy: async () => ({ Component: (await import('../features/auth/ConfirmEmailPage')).ConfirmEmailPage }),
  },
  {
    path: 'auth/external/done',
    handle: AUTH_PAGE,
    lazy: async () => ({ Component: (await import('../features/auth/AuthExternalDonePage')).AuthExternalDonePage }),
  },
  { path: 'terms', lazy: async () => ({ Component: (await import('../features/legal/TermsPage')).TermsPage }) },
  { path: 'privacy', lazy: async () => ({ Component: (await import('../features/legal/PrivacyPage')).PrivacyPage }) },
  { path: 'withdraw', lazy: async () => ({ Component: (await import('../features/billing/WithdrawPage')).WithdrawPage }) },
  { path: 'about', lazy: async () => ({ Component: (await import('../features/about/AboutPage')).AboutPage }) },
  { path: 'contact', lazy: async () => ({ Component: (await import('../features/contact/ContactPage')).ContactPage }) },
  // The SnapMyFridge landing and the recipe hubs. The blog: an index and the articles (src/features/blog).
  {
    path: 'snap-my-fridge',
    lazy: async () => ({ Component: (await import('../features/landing/SnapLandingPage')).SnapLandingPage }),
  },
  // Static two-segment paths: they never collide with `recipes/:slug`.
  {
    path: 'recipes/cuisine/:c',
    lazy: async () => ({ Component: (await import('../features/hubs/HubPage')).CuisineHubPage }),
  },
  {
    path: 'recipes/course/:c',
    lazy: async () => ({ Component: (await import('../features/hubs/HubPage')).CourseHubPage }),
  },
  { path: 'blog', lazy: async () => ({ Component: (await import('../features/blog/BlogIndexPage')).BlogIndexPage }) },
  // Page 2 and later of the blog index are paths (not `?page=`), so each is a prerendered file with its own canonical.
  { path: 'blog/page/:page', lazy: async () => ({ Component: (await import('../features/blog/BlogIndexPage')).BlogIndexPage }) },
  {
    // The article loads in the route loader, so the prerender and the browser both have it before the page renders.
    path: 'blog/:slug',
    lazy: async () => {
      const [page, data] = await Promise.all([import('../features/blog/BlogPostPage'), import('../features/blog/blogPostLoader')]);
      return { Component: page.BlogPostPage, loader: data.blogPostLoader };
    },
  },
  // Static: the error boundary renders it too, so it is in the main chunk anyway.
  { path: '*', handle: NOINDEX, Component: NotFoundPage },
];

/** App pages (the sidebar shell). */
const appRoutes: RouteObject[] = [
  { path: 'fridge', lazy: async () => ({ Component: (await import('../features/fridge/FridgePage')).FridgePage }) },
  {
    path: 'fridge/scans',
    handle: NOINDEX,
    lazy: async () => ({ Component: (await import('../features/snapFridge/SnapHistoryPage')).SnapHistoryPage }),
  },
  {
    path: 'fridge/snap',
    handle: NOINDEX,
    lazy: async () => ({ Component: (await import('../features/snapFridge/SnapPage')).SnapPage }),
  },
  {
    path: 'recipes',
    handle: NOINDEX,
    lazy: async () => ({ Component: (await import('../features/results/ResultsPage')).ResultsPage }),
  },
  { path: 'recipes/:slug', lazy: async () => ({ Component: (await import('../features/recipe/RecipePage')).RecipePage }) },
  { path: 'diets', lazy: async () => ({ Component: (await import('../features/diets/DietsPage')).DietsPage }) },
  {
    path: 'dashboard',
    handle: NOINDEX,
    lazy: async () => ({ Component: (await import('../features/dashboard/DashboardPage')).DashboardPage }),
  },
  {
    path: 'dashboard/cookbooks/:cookbookId',
    handle: NOINDEX,
    lazy: async () => ({ Component: (await import('../features/kitchen/cookbooks/CookbookPage')).CookbookPage }),
  },
  {
    path: 'shopping-list',
    handle: NOINDEX,
    lazy: async () => ({ Component: (await import('../features/shoppingList/ShoppingListPage')).ShoppingListPage }),
  },
  {
    path: 'shopping-list/shop',
    handle: NOINDEX,
    lazy: async () => ({ Component: (await import('../features/shoppingBasket/ShoppingBasketPage')).ShoppingBasketPage }),
  },
  {
    path: 'shopping-list/print',
    handle: NOINDEX,
    lazy: async () => ({ Component: (await import('../features/shoppingList/ShoppingListPrintPage')).ShoppingListPrintPage }),
  },
  {
    path: 'my-recipes',
    handle: NOINDEX,
    lazy: async () => ({ Component: (await import('../features/userRecipes/MyRecipesPage')).MyRecipesPage }),
  },
  {
    path: 'my-recipes/new',
    handle: NOINDEX,
    lazy: async () => ({ Component: (await import('../features/userRecipes/UserRecipeFormPage')).UserRecipeFormPage }),
  },
  {
    path: 'my-recipes/:id/edit',
    handle: NOINDEX,
    lazy: async () => ({ Component: (await import('../features/userRecipes/UserRecipeFormPage')).UserRecipeFormPage }),
  },
  { path: 'search', handle: NOINDEX, lazy: async () => ({ Component: (await import('../features/search/SearchPage')).SearchPage }) },
  { path: 'pro', lazy: async () => ({ Component: (await import('../features/pro/ProPage')).ProPage }) },
  {
    path: 'checkout',
    handle: NOINDEX,
    lazy: async () => ({ Component: (await import('../features/billing/CheckoutPage')).CheckoutPage }),
  },
  {
    path: 'checkout/return',
    handle: NOINDEX,
    lazy: async () => ({ Component: (await import('../features/billing/CheckoutReturnPage')).CheckoutReturnPage }),
  },
  { path: 'account', handle: NOINDEX, lazy: async () => ({ Component: (await import('../features/account/AccountPage')).AccountPage }) },
  {
    // The admin area is one lazy chunk group; AdminLayout is the route guard (login, 403, idle timeout).
    path: 'admin',
    handle: NOINDEX,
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
        path: 'withdrawals',
        lazy: async () => ({ Component: (await import('../features/admin/WithdrawalsPage')).WithdrawalsPage }),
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
        path: 'retailers',
        lazy: async () => ({ Component: (await import('../features/admin/retailers/RetailersPage')).RetailersPage }),
      },
      {
        path: 'retailers/new',
        lazy: async () => ({ Component: (await import('../features/admin/retailers/RetailerPage')).RetailerPage }),
      },
      {
        path: 'retailers/:id',
        lazy: async () => ({ Component: (await import('../features/admin/retailers/RetailerPage')).RetailerPage }),
      },
      {
        path: 'features',
        lazy: async () => ({ Component: (await import('../features/admin/features/FeaturesPage')).FeaturesPage }),
      },
      {
        path: 'shop-hints',
        lazy: async () => ({ Component: (await import('../features/admin/retailers/ShopHintsPage')).ShopHintsPage }),
      },
      {
        path: 'allergens',
        lazy: async () => ({ Component: (await import('../features/admin/allergens/AllergensPage')).AllergensPage }),
      },
      {
        path: 'nutrition',
        lazy: async () => ({ Component: (await import('../features/admin/nutrition/NutritionPage')).NutritionPage }),
      },
      {
        path: 'ai',
        lazy: async () => ({ Component: (await import('../features/admin/ai/AiPage')).AiPage }),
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
    handle: NOINDEX,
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
];

// withStrings: a lazy page renders only when the UI strings of its chunk are loaded (src/i18n/i18n.ts).
export const routes: RouteObject[] = withStrings([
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
        // `/:lang`: the landing page for guests (PublicLayout), Kitchen Home for signed-in users (AppLayout).
        Component: HomeLayout,
        children: [
          {
            // Pathless layout so page errors render inside the shell (header or sidebar stay).
            ErrorBoundary: RouteErrorPage,
            children: [
              { index: true, lazy: async () => ({ Component: (await import('../features/home/HomeRoute')).HomeRoute }) },
            ],
          },
        ],
      },
      { Component: PublicLayout, children: [{ ErrorBoundary: RouteErrorPage, children: publicRoutes }] },
      { Component: AppLayout, children: [{ ErrorBoundary: RouteErrorPage, children: appRoutes }] },
    ],
  },
]);
