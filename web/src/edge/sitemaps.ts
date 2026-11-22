import { HUB_PAGE_SIZE, hubRoutePath, isHubCourse, isHubCuisine, type HubKind } from '../features/hubs/hubSeo';
import { isLanguage, LANGUAGES, type Language } from '../i18n/languages';
import { buildAlternates, buildPageUrl } from '../seo/meta';
import { SITE_ORIGIN } from '../seo/siteConfig';
import { getFacets, getSitemapFeed } from './api';
import { assetExists, CACHE_SITEMAP, NO_STORE, xmlResponse } from './respond';
import type { EdgeContext, EdgeHandler } from './types';

/**
 * A sitemap file holds at most 5,000 `<loc>`. A recipe has one URL per language it is shown in (at most three), so 1,666
 * recipes per file stay under the limit.
 */
export const RECIPES_PER_SITEMAP = 1666;

/**
 * Sitemaps the build writes as static files, in index order. `blog.xml` arrives with the blog: until the file exists it
 * is left out of the index, and once the build writes it, it appears with no change here.
 */
const STATIC_SITEMAPS: readonly { file: string; optional: boolean }[] = [
  { file: 'static.xml', optional: false },
  { file: 'blog.xml', optional: true },
];

const NS = 'xmlns="http://www.sitemaps.org/schemas/sitemap/0.9" xmlns:xhtml="http://www.w3.org/1999/xhtml"';

function escapeXml(value: string): string {
  return value.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;').replace(/'/g, '&apos;');
}

/** One `<url>` per language the page exists in, each listing every language (itself included) and `x-default`. */
function urlEntries(path: string, languages: readonly Language[], lastmod?: string): string[] {
  const alternates = buildAlternates(path, languages)
    .map((alternate) => `    <xhtml:link rel="alternate" hreflang="${escapeXml(alternate.hreflang)}" href="${escapeXml(alternate.href)}"/>`)
    .join('\n');
  return languages.map(
    (language) =>
      `  <url>\n    <loc>${escapeXml(buildPageUrl(language, path))}</loc>\n${lastmod ? `    <lastmod>${lastmod}</lastmod>\n` : ''}${alternates}\n  </url>`,
  );
}

function urlset(entries: readonly string[]): string {
  return `<?xml version="1.0" encoding="UTF-8"?>\n<urlset ${NS}>\n${entries.join('\n')}\n</urlset>\n`;
}

function isoDate(value: string | null): string | undefined {
  if (value === null) return undefined;
  const time = Date.parse(value);
  return Number.isNaN(time) ? undefined : new Date(time).toISOString();
}

/** `/sitemap.xml`: the index of the static sitemaps (when they exist), the hubs and the recipe sitemaps. */
export const handleSitemapIndex: EdgeHandler = async (context) => {
  const locs: string[] = [];
  for (const entry of STATIC_SITEMAPS) {
    if (!entry.optional || (await assetExists(context, `/sitemaps/${entry.file}`, 'xml'))) locs.push(`${SITE_ORIGIN}/sitemaps/${entry.file}`);
  }

  // The feed answers 403 while the site is closed: then only the static open pages (and the blog) are listed.
  const feed = await getSitemapFeed(context.env, 1, 1);
  let cacheControl = CACHE_SITEMAP;
  if (feed.kind === 'ok') {
    locs.push(`${SITE_ORIGIN}/sitemaps/hubs.xml`);
    const files = Math.ceil(feed.data.totalCount / RECIPES_PER_SITEMAP);
    for (let n = 1; n <= files; n += 1) locs.push(`${SITE_ORIGIN}/sitemaps/recipes-${String(n)}.xml`);
  } else if (feed.kind === 'down') {
    // Do not let a short outage hide the recipes for six hours: the static part now, the full index again soon.
    cacheControl = 'public, max-age=300';
  }
  const body = locs.map((loc) => `  <sitemap>\n    <loc>${escapeXml(loc)}</loc>\n  </sitemap>`).join('\n');
  return xmlResponse(`<?xml version="1.0" encoding="UTF-8"?>\n<sitemapindex xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">\n${body}\n</sitemapindex>\n`, 200, cacheControl);
};

/** Every hub page of every language, with `?page=N` for the later pages and alternates only where the page exists. */
async function hubsSitemap(context: EdgeContext): Promise<Response> {
  const facets = await Promise.all(LANGUAGES.map(async (language) => ({ language, result: await getFacets(context.env, language) })));
  if (facets.some((entry) => entry.result.kind === 'prelaunch')) return xmlResponse('', 404, NO_STORE);
  if (facets.some((entry) => entry.result.kind === 'down')) return xmlResponse('', 503, NO_STORE);

  const counts = new Map<string, Map<Language, number>>();
  const add = (kind: HubKind, code: string, language: Language, count: number): void => {
    if (count < 1 || !(kind === 'cuisine' ? isHubCuisine(code) : isHubCourse(code))) return;
    const key = `${kind}/${code}`;
    const perLanguage = counts.get(key) ?? new Map<Language, number>();
    perLanguage.set(language, count);
    counts.set(key, perLanguage);
  };
  for (const { language, result } of facets) {
    if (result.kind !== 'ok') continue;
    for (const cuisine of result.data.cuisines) add('cuisine', cuisine.cuisine, language, cuisine.count);
    for (const course of result.data.courses) add('course', course.course, language, course.count);
  }

  const entries: string[] = [];
  for (const [key, perLanguage] of [...counts].sort(([a], [b]) => a.localeCompare(b))) {
    const [kind, code] = key.split('/') as [HubKind, string];
    const pages = Math.ceil(Math.max(...perLanguage.values()) / HUB_PAGE_SIZE);
    for (let page = 1; page <= pages; page += 1) {
      const languages = LANGUAGES.filter((language) => (perLanguage.get(language) ?? 0) > (page - 1) * HUB_PAGE_SIZE);
      entries.push(...urlEntries(hubRoutePath(kind, code, page), languages));
    }
  }
  return xmlResponse(urlset(entries), 200, CACHE_SITEMAP);
}

/** The guard on top of the feed (which already leaves out gotvach.bg, unlisted and deleted recipes). */
function isListable(item: { slug: string; languages: readonly string[] }): boolean {
  const extra = item as { isIndexable?: unknown; contentSource?: unknown };
  if (extra.isIndexable === false || extra.contentSource === 'gotvach') return false;
  return item.slug !== '' && !item.slug.includes('/') && item.languages.some(isLanguage);
}

/** `recipes-{n}.xml`: one page of the sitemap feed. */
async function recipesSitemap(context: EdgeContext, n: number): Promise<Response> {
  const feed = await getSitemapFeed(context.env, n, RECIPES_PER_SITEMAP);
  if (feed.kind === 'prelaunch' || feed.kind === 'notFound') return xmlResponse('', 404, NO_STORE);
  if (feed.kind === 'down') return xmlResponse('', 503, NO_STORE);
  if (feed.data.items.length === 0) return xmlResponse('', 404, NO_STORE);

  const entries: string[] = [];
  for (const item of feed.data.items) {
    if (!isListable(item)) continue;
    const languages = LANGUAGES.filter((language) => item.languages.includes(language));
    entries.push(...urlEntries(`/recipes/${encodeURIComponent(item.slug)}`, languages, isoDate(item.updatedAt)));
  }
  return xmlResponse(urlset(entries), 200, CACHE_SITEMAP);
}

/**
 * `/sitemaps/{file}`: `hubs.xml` and `recipes-{n}.xml` are built here. Every other name (`static.xml`, `blog.xml`) is a
 * static file of the build and is passed on to the static host.
 */
export const handleSitemapFile: EdgeHandler = (context) => {
  const file = new URL(context.request.url).pathname.split('/').pop() ?? '';
  if (file === 'hubs.xml') return hubsSitemap(context);
  const recipes = /^recipes-([1-9]\d{0,5})\.xml$/.exec(file);
  if (recipes?.[1] !== undefined) return recipesSitemap(context, Number(recipes[1]));
  return context.next();
};
