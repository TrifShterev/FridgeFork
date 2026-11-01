import type { Language } from '../i18n/languages';

/** Route builders. Every app route lives under its language prefix: /bg, /en or /fi. */
export const paths = {
  home: (lang: Language) => `/${lang}`,
  fridge: (lang: Language) => `/${lang}/fridge`,
  recipes: (lang: Language) => `/${lang}/recipes`,
  recipe: (lang: Language, slug: string) => `/${lang}/recipes/${encodeURIComponent(slug)}`,
  diets: (lang: Language) => `/${lang}/diets`,
  dashboard: (lang: Language) => `/${lang}/dashboard`,
  login: (lang: Language) => `/${lang}/login`,
  signup: (lang: Language) => `/${lang}/signup`,
  admin: (lang: Language) => `/${lang}/admin`,
  adminReview: (lang: Language) => `/${lang}/admin/review`,
  adminRecipe: (lang: Language, id: string) => `/${lang}/admin/review/${encodeURIComponent(id)}`,
  adminRecipes: (lang: Language) => `/${lang}/admin/recipes`,
  adminRecipeNew: (lang: Language) => `/${lang}/admin/recipes/new`,
  adminRecipeEdit: (lang: Language, id: string) => `/${lang}/admin/recipes/${encodeURIComponent(id)}`,
  adminGoLive: (lang: Language) => `/${lang}/admin/go-live`,
} as const;
