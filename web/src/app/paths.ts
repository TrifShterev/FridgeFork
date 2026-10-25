import type { Language } from '../i18n/languages';

/** Route builders. Every app route lives under its language prefix: /bg, /en or /fi. */
export const paths = {
  home: (lang: Language) => `/${lang}`,
  fridge: (lang: Language) => `/${lang}/fridge`,
  recipes: (lang: Language) => `/${lang}/recipes`,
  recipe: (lang: Language, slug: string) => `/${lang}/recipes/${encodeURIComponent(slug)}`,
  dashboard: (lang: Language) => `/${lang}/dashboard`,
  login: (lang: Language) => `/${lang}/login`,
  signup: (lang: Language) => `/${lang}/signup`,
} as const;
