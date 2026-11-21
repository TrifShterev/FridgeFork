import { DEFAULT_LANGUAGE, LANGUAGES, type Language } from '../i18n/languages';

const DEFAULT_ORIGIN = 'https://fridgefork.com';

/** Public origin without a trailing slash. Read from the build environment, never from `window`, so it is SSR-safe. */
export const SITE_ORIGIN: string = (import.meta.env.VITE_SITE_ORIGIN ?? '').trim().replace(/\/+$/, '') || DEFAULT_ORIGIN;

export const SITE_NAME = 'FridgeFork';

/** Pre-launch: pages are noindex unless the build sets VITE_SEO_INDEXABLE=true. */
export const SEO_INDEXABLE: boolean = import.meta.env.VITE_SEO_INDEXABLE === 'true';

export const SEO_LANGUAGES: readonly Language[] = LANGUAGES;
export const SEO_DEFAULT_LANGUAGE: Language = DEFAULT_LANGUAGE;

export const DEFAULT_OG_IMAGE = '/images/og-default.png';

export const OG_LOCALE: Record<Language, string> = { bg: 'bg_BG', en: 'en_US', fi: 'fi_FI' };
