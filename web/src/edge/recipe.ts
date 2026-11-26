import { isLanguage, type Language } from '../i18n/languages';
import { recipeQueryKey } from '../features/recipe/recipeQuery';
import { facetsQueryKey } from '../lib/useRecipeFacets';
import type { SeedEntry } from '../prerender/render';
import { getFacets, getRecipe } from './api';
import { comingSoonResponse, renderEdgePage } from './page';
import { CACHE_PAGE, cached, htmlResponse, loadShell, redirectResponse, shellResponse } from './respond';
import type { EdgeContext } from './types';
import { SITE_ORIGIN } from '../seo/siteConfig';

/** `/{lang}/recipes/{slug}`: the language and the (decoded) slug, or undefined for any other path. */
function parseRecipePath(pathname: string): { lang: Language; slug: string; trailingSlash: boolean } | undefined {
  const trailingSlash = pathname.length > 1 && pathname.endsWith('/');
  const segments = pathname.replace(/\/+$/, '').split('/');
  const [, lang, section, raw, ...rest] = segments;
  if (!isLanguage(lang) || section !== 'recipes' || raw === undefined || raw === '' || rest.length > 0) return undefined;
  try {
    return { lang, slug: decodeURIComponent(raw), trailingSlash };
  } catch {
    return undefined;
  }
}

/**
 * `/{lang}/recipes/{slug}`. An indexable recipe is rendered with the app's own components (AppLayout, RecipeArticle,
 * SeoHead, JSON-LD) and the data it used is embedded as `ff-seed`. A gotvach.bg recipe, or one that is not shown in the
 * requested language, gets the plain SPA shell with `noindex` and none of its content. Everything that goes wrong
 * (API down, render error) also ends in the shell, never in an error page with content.
 */
export async function handleRecipe(context: EdgeContext): Promise<Response> {
  const url = new URL(context.request.url);
  const parsed = parseRecipePath(url.pathname);
  if (!parsed) return context.next();
  const { lang, slug } = parsed;
  const canonicalPath = `/${lang}/recipes/${encodeURIComponent(slug)}`;
  // No trailing slashes anywhere: the canonical URL is the one without.
  if (parsed.trailingSlash) return redirectResponse(`${canonicalPath}${url.search}`, 301);

  try {
    // Query strings (`?print=1`, `?servings=4`) do not change the page the crawler sees: one cache entry per recipe.
    return await cached(context, `${SITE_ORIGIN}${canonicalPath}`, async () => {
      const [result, shell, facets] = await Promise.all([getRecipe(context.env, slug, lang), loadShell(context), getFacets(context.env, lang)]);
      switch (result.kind) {
        case 'down':
          return shellResponse(context, lang);
        case 'prelaunch':
          return comingSoonResponse(shell, lang, canonicalPath);
        case 'notFound':
          // A hard 404 for crawlers, with the plain shell as the body: the author or an admin may own a non-public recipe
          // the guest cannot see, and the SPA then shows it (or NotFound) with no flash of an error page.
          return shellResponse(context, lang, 404);
        case 'ok':
          break;
      }
      const recipe = result.data;
      // One rule decides: the API's `isIndexable` (listed and not gotvach.bg); the content source and the language are
      // checked again here so a mistake on one side cannot put a gotvach.bg page or a wrong-language copy in the index.
      if (!recipe.isIndexable || recipe.contentSource === 'gotvach' || recipe.language !== lang || !recipe.languages.includes(lang)) {
        return shellResponse(context, lang);
      }
      const page = await renderEdgePage(shell, {
        url: canonicalPath,
        language: lang,
        assets: __PAGE_ASSETS__.recipe,
        // A guest's copy (no token was sent), under the key the page asks for as a guest.
        // The hub list too, so the header and footer of the static HTML link real cuisine and course hubs.
        seed: [
          { k: recipeQueryKey(slug, undefined, lang, false), d: recipe },
          ...(facets.kind === 'ok' ? [{ k: facetsQueryKey(lang), d: facets.data } satisfies SeedEntry] : []),
        ],
      });
      if (page.status !== 200) return shellResponse(context, lang);
      return htmlResponse(page.html, 200, shell, { cacheControl: CACHE_PAGE, language: lang });
    });
  } catch {
    return shellResponse(context, lang);
  }
}
