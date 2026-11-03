import type { Language } from '../i18n/languages';

/** Route builders. Every app route lives under its language prefix: /bg, /en or /fi. */
export const paths = {
  home: (lang: Language) => `/${lang}`,
  fridge: (lang: Language) => `/${lang}/fridge`,
  recipes: (lang: Language) => `/${lang}/recipes`,
  recipe: (lang: Language, slug: string) => `/${lang}/recipes/${encodeURIComponent(slug)}`,
  diets: (lang: Language) => `/${lang}/diets`,
  dashboard: (lang: Language) => `/${lang}/dashboard`,
  /** The shopping list section of My Dashboard (the dashboard scrolls to the hash). */
  shoppingList: (lang: Language) => `/${lang}/dashboard#shopping-list`,
  shoppingListPrint: (lang: Language) => `/${lang}/shopping-list/print`,
  search: (lang: Language) => `/${lang}/search`,
  pro: (lang: Language) => `/${lang}/pro`,
  login: (lang: Language) => `/${lang}/login`,
  signup: (lang: Language) => `/${lang}/signup`,
  forgotPassword: (lang: Language) => `/${lang}/forgot-password`,
  resetPassword: (lang: Language) => `/${lang}/reset-password`,
  admin: (lang: Language) => `/${lang}/admin`,
  adminReview: (lang: Language) => `/${lang}/admin/review`,
  adminRecipe: (lang: Language, id: string) => `/${lang}/admin/review/${encodeURIComponent(id)}`,
  adminRecipes: (lang: Language) => `/${lang}/admin/recipes`,
  adminRecipeNew: (lang: Language) => `/${lang}/admin/recipes/new`,
  adminRecipeEdit: (lang: Language, id: string) => `/${lang}/admin/recipes/${encodeURIComponent(id)}`,
  adminUsers: (lang: Language) => `/${lang}/admin/users`,
  adminGoLive: (lang: Language) => `/${lang}/admin/go-live`,
} as const;
