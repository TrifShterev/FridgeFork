import { isLanguage } from '../i18n/languages';
import { handleRoot } from './root';
import { handleSitemapFile, handleSitemapIndex } from './sitemaps';
import { appShellResponse, languageNotFoundResponse, redirectResponse } from './respond';
import type { EdgeHandler } from './types';

/** First path segments of the app routes that have no static file (set by scripts/prerender.ts from the route table). */
declare const __APP_PREFIXES__: string[];

/**
 * `/{lang}/*` catch-all. Static files (prerendered pages) are excluded from the Functions in `_routes.json`, so what arrives
 * here is an app route or an unknown path. An app route (`/en/dashboard/cookbooks/1`, `/en/fridge`, ...) that Pages has no
 * file for gets the SPA shell with a 200; anything else is passed on and gets `404.html` with a 404.
 */
export const handleAppRoute: EdgeHandler = async (context) => {
  const pathname = new URL(context.request.url).pathname;
  // The route order puts this catch-all before the specific root-level Functions (`/sitemap.xml` matches it with
  // lang = "sitemap.xml"), so those paths are delegated here instead of relying on the order.
  if (pathname === '/') return handleRoot(context);
  if (pathname === '/sitemap.xml') return handleSitemapIndex(context);
  if (pathname.startsWith('/sitemaps/')) return handleSitemapFile(context);
  const [, lang, first, ...rest] = pathname.split('/');
  if (!isLanguage(lang) || first === undefined) return context.next();
  // The blog index keeps one address per page: the old `/en/blog?page=2` goes to `/en/blog/page/2` (page 1 is `/en/blog`).
  if (first === 'blog' && (rest.length === 0 || (rest.length === 1 && rest[0] === ''))) {
    const page = new URL(context.request.url).searchParams.get('page');
    if (page !== null && /^[1-9]\d{0,5}$/.test(page)) return redirectResponse(Number(page) > 1 ? `/${lang}/blog/page/${page}` : `/${lang}/blog`, 301);
    return context.next();
  }
  if (__APP_PREFIXES__.includes(first)) return appShellResponse(context, lang);
  // Not an app route and not a file: the 404 page in the language of the URL.
  return (await languageNotFoundResponse(context, lang)) ?? context.next();
};
