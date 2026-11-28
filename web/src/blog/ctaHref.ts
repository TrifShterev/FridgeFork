import { isLanguage, type Language } from '../i18n/languages';
import { SEO_INDEXABLE } from '../seo/siteConfig';

/** First path segments of the app screens (they sit behind the launch). */
const APP_SEGMENTS: ReadonlySet<string> = new Set(['fridge', 'dashboard', 'my-recipes', 'shopping-list', 'search', 'account', 'recipes']);

/** Before launch the app is closed to the public. Only the launch build (VITE_SEO_INDEXABLE=true) links into it. */
export const APP_IS_OPEN: boolean = SEO_INDEXABLE;

/**
 * The href a blog link really uses on a page in `lang`:
 * - a language prefix is replaced with the page language (a copy of an article keeps working in any language);
 * - before launch, a link into the closed app (/fridge, /dashboard, /my-recipes, ...) becomes /snap-my-fridge.
 * External links, hashes and other paths are returned unchanged.
 */
export function resolveBlogHref(href: string, lang: Language, appOpen: boolean = APP_IS_OPEN): string {
  if (!href.startsWith('/') || href.startsWith('//')) return href;
  const [first = '', ...rest] = href.slice(1).split('/');
  if (!isLanguage(first)) return href;
  const path = rest.join('/');
  const segment = (rest[0] ?? '').split(/[?#]/)[0] ?? '';
  // The cuisine and course hubs are public; every other /recipes path is the closed results page or a recipe page.
  const isHub = /^recipes\/(cuisine|course)\//.test(path);
  const closed = !appOpen && APP_SEGMENTS.has(segment) && !isHub;
  return closed ? `/${lang}/snap-my-fridge` : `/${lang}${path === '' ? '' : `/${path}`}`;
}
