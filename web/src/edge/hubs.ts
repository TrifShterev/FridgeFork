import { facetsQueryKey } from '../lib/useRecipeFacets';
import { hubBrowseParams, hubLanguagesKey, hubQueryKey } from '../features/hubs/hubQuery';
import { HUB_PAGE_SIZE, hubRoutePath, isHubCourse, isHubCuisine, parseHubPage, type HubKind } from '../features/hubs/hubSeo';
import { isLanguage, LANGUAGES, type Language } from '../i18n/languages';
import type { SeedEntry } from '../prerender/render';
import { SITE_ORIGIN } from '../seo/siteConfig';
import { browseRecipes, getFacets } from './api';
import { notFoundResponse, renderEdgePage } from './page';
import { CACHE_HUB, cached, htmlResponse, loadShell, redirectResponse, shellResponse } from './respond';
import type { EdgeHandler } from './types';

/** `/{lang}/recipes/{kind}/{code}`: the language and the (decoded) hub code, or undefined for any other path. */
function parseHubPath(pathname: string, kind: HubKind): { lang: Language; code: string; trailingSlash: boolean } | undefined {
  const trailingSlash = pathname.length > 1 && pathname.endsWith('/');
  const [, lang, section, hub, raw, ...rest] = pathname.replace(/\/+$/, '').split('/');
  if (!isLanguage(lang) || section !== 'recipes' || hub !== kind || raw === undefined || raw === '' || rest.length > 0) return undefined;
  try {
    return { lang, code: decodeURIComponent(raw), trailingSlash };
  } catch {
    return undefined;
  }
}

/**
 * `/{lang}/recipes/cuisine/{code}` and `/{lang}/recipes/course/{code}`, with `?page=N`. Rendered with the app's own hub
 * page. A bad code, a bad or out-of-range page and an empty hub are real 404s. Hub sizes differ per language, so the
 * hreflang alternates list only the languages where this page number exists.
 */
function hubHandler(kind: HubKind): EdgeHandler {
  return async (context) => {
    const url = new URL(context.request.url);
    const parsed = parseHubPath(url.pathname, kind);
    if (!parsed) return context.next();
    const { lang, code } = parsed;
    const base = `/${lang}/recipes/${kind}/${encodeURIComponent(code)}`;
    if (parsed.trailingSlash) return redirectResponse(`${base}${url.search}`, 301);

    const parsedPage = parseHubPage(url.searchParams.get('page'));
    const valid = parsedPage !== null && (kind === 'cuisine' ? isHubCuisine(code) : isHubCourse(code));
    const page = parsedPage ?? 1;

    try {
      // An invalid address is answered before the cache is asked: its key would be the key of a real page.
      if (!valid) return await notFoundResponse(await loadShell(context), lang);

      const pagePath = `/${lang}${hubRoutePath(kind, code, page)}`;
      return await cached(context, `${SITE_ORIGIN}${pagePath}`, async () => {
        const shell = await loadShell(context);

        const query = { ...(kind === 'cuisine' ? { cuisine: code } : { course: code }), page, pageSize: HUB_PAGE_SIZE };
        const others = LANGUAGES.filter((language) => language !== lang);
        const [browse, facets, ...elsewhere] = await Promise.all([
          browseRecipes(context.env, query, lang),
          getFacets(context.env, lang),
          // Only the size of the hub in the other languages is needed: one card per page is enough.
          ...others.map((language) => browseRecipes(context.env, { ...query, page: 1, pageSize: 1 }, language)),
        ]);
        if (browse.kind === 'notFound') return notFoundResponse(shell, lang);
        // Pre-launch (the API is closed) or down: the hub pages are open in the app while the site is closed, so the app
        // shows whatever the API allows; the edge has nothing to render.
        if (browse.kind !== 'ok') return shellResponse(context, lang);
        const totalPages = Math.max(1, Math.ceil(browse.data.totalCount / HUB_PAGE_SIZE));
        if (browse.data.totalCount === 0 || page > totalPages) return notFoundResponse(shell, lang);

        // The page exists in another language when that language's hub has enough recipes to reach it.
        const hasPage = (language: Language): boolean => {
          const other = elsewhere[others.indexOf(language)];
          return other?.kind === 'ok' && other.data.totalCount > (page - 1) * HUB_PAGE_SIZE;
        };
        const languages = LANGUAGES.filter((language) => language === lang || hasPage(language));

        const seed: SeedEntry[] = [
          { k: hubQueryKey(hubBrowseParams(kind, code, page), lang), d: browse.data },
          { k: hubLanguagesKey(kind, code, page), d: languages },
        ];
        if (facets.kind === 'ok') seed.push({ k: facetsQueryKey(lang), d: facets.data });

        const rendered = await renderEdgePage(shell, {
          url: pagePath,
          language: lang,
          assets: __PAGE_ASSETS__.hub,
          seed,
        });
        if (rendered.status !== 200) return shellResponse(context, lang);
        return htmlResponse(rendered.html, 200, shell, { cacheControl: CACHE_HUB, language: lang });
      });
    } catch {
      return shellResponse(context, lang);
    }
  };
}

export const handleCuisineHub: EdgeHandler = hubHandler('cuisine');
export const handleCourseHub: EdgeHandler = hubHandler('course');
