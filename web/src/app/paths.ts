import type { Language } from '../i18n/languages';

/** Why a guest was sent to the plans page (the search, the spin, a save or the shopping list, or print). */
export type GateReason = 'search' | 'spin' | 'save' | 'print' | 'rate';

export const GATE_REASONS: readonly GateReason[] = ['search', 'spin', 'save', 'print', 'rate'];

/** Route builders. Every app route lives under its language prefix: /bg, /en or /fi. */
export const paths = {
  home: (lang: Language) => `/${lang}`,
  fridge: (lang: Language) => `/${lang}/fridge`,
  /** SnapMyFridge scan history (Pro and above). */
  snapHistory: (lang: Language) => `/${lang}/fridge/scans`,
  recipes: (lang: Language) => `/${lang}/recipes`,
  recipe: (lang: Language, slug: string) => `/${lang}/recipes/${encodeURIComponent(slug)}`,
  diets: (lang: Language) => `/${lang}/diets`,
  dashboard: (lang: Language) => `/${lang}/dashboard`,
  /** My Kitchen on one of its tabs. */
  kitchen: (lang: Language, tab: 'recipes' | 'menus' | 'cookbooks' | 'planner') => `/${lang}/dashboard?tab=${tab}`,
  /** One cookbook of My Kitchen. */
  cookbook: (lang: Language, id: string) => `/${lang}/dashboard/cookbooks/${encodeURIComponent(id)}`,
  /** The shopping list page. */
  shoppingList: (lang: Language) => `/${lang}/shopping-list`,
  /** The SnapMyFridge photo flow inside the app (the public marketing page is `snapMyFridge`). */
  snap: (lang: Language) => `/${lang}/fridge/snap`,
  /** The public SnapMyFridge landing page. */
  snapMyFridge: (lang: Language) => `/${lang}/snap-my-fridge`,
  /** Recipe hubs: the indexable recipes of one cuisine or one course. */
  cuisineHub: (lang: Language, cuisine: string) => `/${lang}/recipes/cuisine/${encodeURIComponent(cuisine)}`,
  courseHub: (lang: Language, course: string) => `/${lang}/recipes/course/${encodeURIComponent(course)}`,
  blog: (lang: Language) => `/${lang}/blog`,
  /** Page `page` of the blog index: `/blog` for page 1, `/blog/page/N` after that. */
  blogPage: (lang: Language, page: number) => (page > 1 ? `/${lang}/blog/page/${String(page)}` : `/${lang}/blog`),
  blogPost: (lang: Language, slug: string) => `/${lang}/blog/${encodeURIComponent(slug)}`,
  /** Shop missing products: pick a shop, review, hand off (Pro and above). */
  shoppingBasket: (lang: Language) => `/${lang}/shopping-list/shop`,
  shoppingListPrint: (lang: Language) => `/${lang}/shopping-list/print`,
  myRecipes: (lang: Language) => `/${lang}/my-recipes`,
  myRecipeNew: (lang: Language) => `/${lang}/my-recipes/new`,
  myRecipeEdit: (lang: Language, id: string) => `/${lang}/my-recipes/${encodeURIComponent(id)}/edit`,
  search: (lang: Language) => `/${lang}/search`,
  /**
   * The plans page. A guest stopped by a gate arrives with `gate` (why) and `next` (the localized path to come back to
   * after logging in or signing up); the page validates `next` with safeNext. `plan` highlights that plan on the page.
   */
  pro: (lang: Language, params?: { gate?: GateReason; next?: string; plan?: 'pro' | 'premium' }) => {
    const query = new URLSearchParams();
    if (params?.plan) query.set('plan', params.plan);
    if (params?.gate) query.set('gate', params.gate);
    if (params?.next) query.set('next', params.next);
    const text = query.toString();
    return text === '' ? `/${lang}/pro` : `/${lang}/pro?${text}`;
  },
  /** Checkout for a paid plan (`plan` is a PlanChoice: proMonthly ... premiumYearly). */
  checkout: (lang: Language, plan?: string) => (plan ? `/${lang}/checkout?plan=${encodeURIComponent(plan)}` : `/${lang}/checkout`),
  /** Where the payment provider sends the customer back to (`session_id` is added by the provider). */
  checkoutReturn: (lang: Language) => `/${lang}/checkout/return`,
  /** The public online withdrawal form. */
  withdraw: (lang: Language) => `/${lang}/withdraw`,
  login: (lang: Language) => `/${lang}/login`,
  signup: (lang: Language) => `/${lang}/signup`,
  terms: (lang: Language) => `/${lang}/terms`,
  privacy: (lang: Language) => `/${lang}/privacy`,
  about: (lang: Language) => `/${lang}/about`,
  contact: (lang: Language) => `/${lang}/contact`,
  /** The business-partnerships block of the Contact page (the page scrolls to the hash). */
  partners: (lang: Language) => `/${lang}/contact#partners`,
  account: (lang: Language) => `/${lang}/account`,
  confirmEmail: (lang: Language) => `/${lang}/confirm-email`,
  forgotPassword: (lang: Language) => `/${lang}/forgot-password`,
  resetPassword: (lang: Language) => `/${lang}/reset-password`,
  admin: (lang: Language) => `/${lang}/admin`,
  adminReview: (lang: Language) => `/${lang}/admin/review`,
  adminRecipe: (lang: Language, id: string) => `/${lang}/admin/review/${encodeURIComponent(id)}`,
  /** The review queue's "User recipes" tab. */
  adminSubmissions: (lang: Language) => `/${lang}/admin/review?status=submissions`,
  adminSubmission: (lang: Language, id: string) => `/${lang}/admin/review/submissions/${encodeURIComponent(id)}`,
  adminRecipes: (lang: Language) => `/${lang}/admin/recipes`,
  adminRecipeNew: (lang: Language) => `/${lang}/admin/recipes/new`,
  adminRecipeEdit: (lang: Language, id: string) => `/${lang}/admin/recipes/${encodeURIComponent(id)}`,
  /** The edit form opened from a submission page: it offers a way back to that submission. */
  adminRecipeEditFromSubmission: (lang: Language, id: string) => `/${lang}/admin/recipes/${encodeURIComponent(id)}?from=submission`,
  adminUsers: (lang: Language) => `/${lang}/admin/users`,
  adminComments: (lang: Language) => `/${lang}/admin/comments`,
  adminScanStats: (lang: Language) => `/${lang}/admin/scans`,
  adminGoLive: (lang: Language) => `/${lang}/admin/go-live`,
  /** CompanyAdmin area. */
  company: (lang: Language) => `/${lang}/company`,
  companyUsers: (lang: Language) => `/${lang}/company/users`,
  companyUser: (lang: Language, id: string) => `/${lang}/company/users/${encodeURIComponent(id)}`,
  companySubmissions: (lang: Language) => `/${lang}/company/submissions`,
  companySubmission: (lang: Language, id: string) => `/${lang}/company/submissions/${encodeURIComponent(id)}`,
  adminRetailers: (lang: Language) => `/${lang}/admin/retailers`,
  adminRetailerNew: (lang: Language) => `/${lang}/admin/retailers/new`,
  adminRetailer: (lang: Language, id: string) => `/${lang}/admin/retailers/${encodeURIComponent(id)}`,
  adminFeatures: (lang: Language) => `/${lang}/admin/features`,
  adminShopHints: (lang: Language) => `/${lang}/admin/shop-hints`,
  adminAllergens: (lang: Language) => `/${lang}/admin/allergens`,
  adminNutrition: (lang: Language) => `/${lang}/admin/nutrition`,
  adminOrganizations: (lang: Language) => `/${lang}/admin/organizations`,
  adminOrganization: (lang: Language, id: string) => `/${lang}/admin/organizations/${encodeURIComponent(id)}`,
  adminAi: (lang: Language) => `/${lang}/admin/ai`,
  adminWithdrawals: (lang: Language) => `/${lang}/admin/withdrawals`,
  adminAudit: (lang: Language) => `/${lang}/admin/audit`,
} as const;
