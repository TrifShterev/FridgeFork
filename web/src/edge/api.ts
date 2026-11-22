import type { BrowseRecipesResponse } from '../api/generated/model/browseRecipesResponse';
import type { RecipeDetailDto } from '../api/generated/model/recipeDetailDto';
import type { RecipeFacetsResponse } from '../api/generated/model/recipeFacetsResponse';
import type { SitemapFeedResponse } from '../api/generated/model/sitemapFeedResponse';
import type { Language } from '../i18n/languages';
import type { EdgeEnv } from './types';

// The edge Functions run on Cloudflare, outside the browser app: the Orval mutator (src/api/http.ts) depends on the
// in-memory access token and on `window`, so the Functions make their own anonymous GET requests here. Types come from
// the generated models; nothing user-specific is ever sent (no cookies, no Authorization header).
// Accepted exception (coordinator, 2026-11-22): this is the only hand-written fetch besides src/api/http.ts.
const TIMEOUT_MS = 6000;

export type ApiResult<T> =
  | { kind: 'ok'; data: T }
  | { kind: 'notFound' }
  /** 403 with the `prelaunch` Problem Details: the site is closed to the public. */
  | { kind: 'prelaunch' }
  /** Network error, timeout, 5xx or anything unexpected. */
  | { kind: 'down' };

function isPrelaunch(body: unknown): boolean {
  if (typeof body !== 'object' || body === null) return false;
  const { type } = body as { type?: unknown };
  return typeof type === 'string' && type.replace(/\/+$/, '').endsWith('/prelaunch');
}

/** GET `path` (with its query) from the API in `lang`, as an anonymous visitor. Never throws. */
export async function apiGet<T>(env: EdgeEnv, path: string, lang: Language): Promise<ApiResult<T>> {
  const origin = (env.API_ORIGIN ?? '').trim().replace(/\/+$/, '');
  if (origin === '') return { kind: 'down' };
  try {
    const response = await fetch(`${origin}${path}`, {
      headers: { Accept: 'application/json, application/problem+json', 'Accept-Language': lang },
      signal: AbortSignal.timeout(TIMEOUT_MS),
    });
    if (response.ok) return { kind: 'ok', data: (await response.json()) as T };
    if (response.status === 404 || response.status === 400) return { kind: 'notFound' };
    if (response.status === 403) {
      const body: unknown = await response.json().catch(() => undefined);
      return isPrelaunch(body) ? { kind: 'prelaunch' } : { kind: 'down' };
    }
    return { kind: 'down' };
  } catch {
    return { kind: 'down' };
  }
}

export function getRecipe(env: EdgeEnv, slug: string, lang: Language): Promise<ApiResult<RecipeDetailDto>> {
  return apiGet<RecipeDetailDto>(env, `/api/v1/recipes/${encodeURIComponent(slug)}`, lang);
}

export function browseRecipes(
  env: EdgeEnv,
  query: { cuisine?: string; course?: string; page: number; pageSize: number },
  lang: Language,
): Promise<ApiResult<BrowseRecipesResponse>> {
  const params = new URLSearchParams();
  if (query.cuisine !== undefined) params.set('cuisine', query.cuisine);
  if (query.course !== undefined) params.set('course', query.course);
  params.set('page', String(query.page));
  params.set('pageSize', String(query.pageSize));
  return apiGet<BrowseRecipesResponse>(env, `/api/v1/recipes/browse?${params.toString()}`, lang);
}

export function getFacets(env: EdgeEnv, lang: Language): Promise<ApiResult<RecipeFacetsResponse>> {
  return apiGet<RecipeFacetsResponse>(env, '/api/v1/recipes/facets', lang);
}

export function getSitemapFeed(env: EdgeEnv, page: number, pageSize: number): Promise<ApiResult<SitemapFeedResponse>> {
  return apiGet<SitemapFeedResponse>(env, `/api/v1/recipes/sitemap-feed?page=${String(page)}&pageSize=${String(pageSize)}`, 'bg');
}
