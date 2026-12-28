// Build step after `vite build`: writes the public pages as static HTML (per language), plus 404.html, robots.txt,
// _redirects, sitemaps/static.xml and the staging headers, fails the build if a page breaks the SEO rules, and bundles the
// Cloudflare Pages Functions (vite.functions.config.ts into functions-dist/).
//
// How it works: Vite builds an SSR bundle of src/prerender/entry.ts (the real route table, so layouts and pages are
// the ones the browser shows), the bundle renders each URL with react-dom/server, and the output is written into
// dist/index.html's template so the hashed asset tags stay. Run with Node's built-in TypeScript support.
import { mkdir, readFile, rm, writeFile } from 'node:fs/promises';
import { dirname, join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { build, createLogger } from 'vite';
import { loadBlogContent } from './blogContent.ts';
import { checkBlogRecipes } from './blogRecipeCheck.ts';
import { snapshotBlogRecipes } from './blogRecipeSnapshot.ts';
import { snapshotFacets } from './facetsSnapshot.ts';

type Language = 'bg' | 'en' | 'fi';

interface RenderedPage {
  status: number;
  body: string;
  headTags: string[];
  jsonLd: string[];
}
type RenderResult = { kind: 'page'; page: RenderedPage } | { kind: 'redirect'; location: string; status: number };
interface ManifestEntry {
  file: string;
  css?: string[];
  imports?: string[];
}
interface PageAssets {
  stylesheets: string[];
  scripts: string[];
  i18n?: Record<string, string[]>;
}
interface SeedEntry {
  k: readonly unknown[];
  d: unknown;
}
interface RouteNode {
  path?: string;
  handle?: unknown;
  children?: RouteNode[];
}
interface PageExpectation {
  label: string;
  language: string;
  path?: string;
  indexable: boolean;
  seoIndexable: boolean;
  origin: string;
  css?: string;
  alternates?: Record<string, string>;
}
interface BlogPageExpectation {
  label: string;
  kind: 'index' | 'post';
  draft: boolean;
  imageSrc: string | null;
  hasFaq: boolean;
  publishedPaths: ReadonlySet<string>;
  recipeLinks?: readonly { href: string; nofollow: boolean }[];
}
/** The parts of src/prerender/entry.ts this script uses. */
interface PrerenderBundle {
  PRERENDER_PAGES: readonly { path: string; modules: readonly string[] }[];
  PAGE_LANGUAGES: readonly Language[];
  BLOG_INDEX_MODULES: readonly string[];
  BLOG_POST_MODULES: readonly string[];
  NOT_FOUND_URL: string;
  SEO_INDEXABLE: boolean;
  SITE_ORIGIN: string;
  routes: RouteNode[];
  pageUrl: (language: Language, path: string) => string;
  pageFile: (language: Language, path: string) => string;
  renderAppPage: (url: string, seed?: readonly SeedEntry[]) => Promise<RenderResult>;
  blogRecipeQueryKey: (slug: string, lang: Language) => readonly unknown[];
  blogListing: (lang: Language, page: number) => { totalPages: number } | null;
  facetsQueryKey: (lang: Language) => readonly unknown[];
  renderBootSkeleton: () => string;
  resolvePageAssets: (manifest: Record<string, ManifestEntry>, modules: readonly string[], known: ReadonlySet<string>) => PageAssets;
  assemblePage: (options: {
    template: string;
    language: string;
    page: RenderedPage;
    assets: PageAssets;
    bootSkeleton?: string;
    home?: boolean;
    seed?: readonly SeedEntry[];
  }) => string;
  validatePage: (html: string, expected: PageExpectation) => string[];
  validateBlogPage: (html: string, expected: BlogPageExpectation) => string[];
}

const root = resolve(import.meta.dirname, '..');
const dist = join(root, 'dist');
const ssrDir = join(root, 'node_modules', '.cache', 'prerender-ssr');

async function write(relative: string, content: string): Promise<void> {
  const file = join(dist, relative);
  await mkdir(dirname(file), { recursive: true });
  await writeFile(file, content);
}

/** First segments of the app routes that are not prerendered: they need the SPA fallback. */
function appPrefixes(routes: RouteNode[], prerendered: ReadonlySet<string>): string[] {
  const found = new Set<string>();
  const walk = (nodes: RouteNode[], underLang: boolean): void => {
    for (const node of nodes) {
      if (node.path === '/:lang') {
        walk(node.children ?? [], true);
        continue;
      }
      if (underLang && node.path !== undefined && node.path !== '*') {
        const first = node.path.split('/')[0] ?? '';
        if (first !== '' && !first.startsWith(':') && !prerendered.has(first)) found.add(first);
        continue; // deeper segments are covered by the splat rule
      }
      walk(node.children ?? [], underLang);
    }
  };
  walk(routes, false);
  return [...found].sort();
}

/** Paths of the routes marked noindex (private pages), cut before the first parameter. */
function privatePaths(routes: RouteNode[]): string[] {
  const found = new Set<string>();
  const isNoIndex = (value: unknown): boolean =>
    typeof value === 'object' && value !== null && (value as { noindex?: unknown }).noindex === true;
  const walk = (nodes: RouteNode[], prefix: string): void => {
    for (const node of nodes) {
      if (node.path === '/:lang') {
        walk(node.children ?? [], '');
        continue;
      }
      const own = node.path ?? '';
      const full = prefix === '' || own === '' ? `${prefix}${own}` : `${prefix}/${own}`;
      if (isNoIndex(node.handle) && node.path !== undefined && !full.includes('*')) {
        const segments = full.split('/');
        const cut = segments.findIndex((segment) => segment.startsWith(':'));
        found.add(cut === -1 ? full : segments.slice(0, cut).join('/'));
        continue;
      }
      walk(node.children ?? [], full);
    }
  };
  walk(routes, '');
  found.delete('');
  // A rule for "dashboard" already covers "dashboard/cookbooks".
  return [...found].filter((path) => ![...found].some((other) => other !== path && path.startsWith(`${other}/`))).sort();
}

/** One `<url>` of a sitemap: the canonical and the hreflang alternates are read back from the rendered page, so they can never disagree. */
function sitemapUrl(html: string, lastmod?: string): string | undefined {
  const canonical = /<link [^>]*rel="canonical"[^>]*href="([^"]+)"/.exec(html)?.[1];
  if (canonical === undefined) return undefined;
  const alternates = [...html.matchAll(/<link [^>]*rel="alternate"[^>]*>/g)].flatMap((match) => {
    const hreflang = /hreflang="([^"]+)"/.exec(match[0])?.[1];
    const href = /href="([^"]+)"/.exec(match[0])?.[1];
    return hreflang && href ? [`    <xhtml:link rel="alternate" hreflang="${hreflang}" href="${href}"/>`] : [];
  });
  const lastmodTag = lastmod === undefined ? '' : `    <lastmod>${lastmod}</lastmod>\n`;
  return `  <url>\n    <loc>${canonical}</loc>\n${lastmodTag}${alternates.join('\n')}\n  </url>`;
}

const URLSET_OPEN =
  '<?xml version="1.0" encoding="UTF-8"?>\n<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9" xmlns:xhtml="http://www.w3.org/1999/xhtml">';

/** The render code is imported statically here and lazily by the route table: the bundler's note about it is expected. */
function quietLogger(): ReturnType<typeof createLogger> {
  const logger = createLogger('warn');
  const warn = logger.warn.bind(logger);
  logger.warn = (message, options) => {
    if (!message.includes('INEFFECTIVE_DYNAMIC_IMPORT')) warn(message, options);
  };
  return logger;
}

async function main(): Promise<void> {
  const template = await readFile(join(dist, 'index.html'), 'utf8').catch(() => {
    throw new Error('dist/index.html is missing: run `vite build` before the prerender.');
  });
  const manifest = JSON.parse(await readFile(join(dist, '.vite', 'manifest.json'), 'utf8')) as Record<string, ManifestEntry>;

  // 1. SSR bundle of the real route table.
  await build({
    root,
    customLogger: quietLogger(),
    publicDir: false,
    build: { ssr: 'src/prerender/entry.ts', outDir: ssrDir, emptyOutDir: true, sourcemap: false, manifest: false, minify: false },
  });
  const bundle = (await import(pathToFileURL(join(ssrDir, 'entry.js')).href)) as PrerenderBundle;
  const { SITE_ORIGIN: origin, SEO_INDEXABLE: seoIndexable } = bundle;

  // Files index.html already loads (the entry chunk, its CSS, fonts): page chunks add only what is missing.
  const known = new Set<string>([...template.matchAll(/(?:href|src)="\/(assets\/[^"]+)"/g)].map((m) => m[1] ?? ''));

  const cssCache = new Map<string, string>();
  const readCss = async (file: string): Promise<string> => {
    let css = cssCache.get(file);
    if (css === undefined) {
      css = await readFile(join(dist, file), 'utf8');
      cssCache.set(file, css);
    }
    return css;
  };
  // The UI strings a page needs (the groups its chunks use, see scripts/i18nBundles.ts) are preloaded with the page, in its
  // language, so the browser does not find them only after the page chunk has run.
  // Which UI-string groups each chunk uses, written by the build (scripts/i18nBundles.ts).
  const groupsOfChunk = JSON.parse(await readFile(join(dist, '.vite', 'i18n-groups.json'), 'utf8')) as Record<string, string[]>;
  const i18nFile = (language: string, group: string): string => {
    const file = manifest[`src/i18n/${language}.json?raw&i18n=${group}`]?.file;
    if (file === undefined) throw new Error(`The client build has no strings chunk for ${language}/${group}.`);
    return file;
  };
  /** Adds the strings chunks the page's code waits for, for every language. */
  const withStrings = (assets: PageAssets): PageAssets => {
    const groups = new Set<string>();
    for (const file of [...known, ...assets.scripts]) for (const group of groupsOfChunk[file] ?? []) groups.add(group);
    const i18n: Record<string, string[]> = {};
    for (const language of bundle.PAGE_LANGUAGES) i18n[language] = ['core', ...[...groups].sort()].map((group) => i18nFile(language, group));
    return { ...assets, i18n };
  };

  const entryCss = [...known].filter((file) => file.endsWith('.css'));
  const entryCssText = (await Promise.all(entryCss.map(readCss))).join('\n');

  // The hub list (GET /recipes/facets) per language, seeded into every public page so the header, footer and landing page carry real
  // cuisine and course links in the static HTML. Skipped with a warning when the API is not reachable at build time.
  const facets = await snapshotFacets(bundle.PAGE_LANGUAGES, process.env.FRIDGEFORK_API_URL);
  const facetSeed = (language: Language): SeedEntry[] => {
    const data = facets.byLanguage.get(language);
    return data === undefined ? [] : [{ k: bundle.facetsQueryKey(language), d: data }];
  };

  const problems: string[] = [];
  const sitemapEntries: { html: string }[] = [];
  const bootSkeleton = bundle.renderBootSkeleton();

  // 2. The public pages, in every language.
  for (const language of bundle.PAGE_LANGUAGES) {
    for (const spec of bundle.PRERENDER_PAGES) {
      const url = bundle.pageUrl(language, spec.path);
      const seed = facetSeed(language);
      const result = await bundle.renderAppPage(url, seed);
      if (result.kind !== 'page' || result.page.status !== 200) {
        const got = result.kind === 'redirect' ? `a redirect to ${result.location}` : `status ${String(result.page.status)}`;
        problems.push(`${url}: expected a 200 page, got ${got}`);
        continue;
      }
      const assets = withStrings(bundle.resolvePageAssets(manifest, spec.modules, known));
      const home = spec.path === '';
      const html = bundle.assemblePage({
        template,
        language,
        page: result.page,
        assets,
        seed,
        ...(home ? { bootSkeleton, home: true } : {}),
      });
      const label = bundle.pageFile(language, spec.path);
      const css = `${entryCssText}\n${(await Promise.all(assets.stylesheets.map(readCss))).join('\n')}`;
      problems.push(...bundle.validatePage(html, { label, language, path: spec.path, indexable: true, seoIndexable, origin, css }));
      await write(label, html);
      sitemapEntries.push({ html });
    }
  }

  // 2a. The blog: the index of each language and every article. A draft is built and reachable by URL but is noindex, has no
  // hreflang, is not listed anywhere and stays out of the sitemap. The content is validated by the Vite plugin as well (front-matter
  // limits); here the cross-file rules run: recipe slugs are indexable, internal blog links resolve, images have a size.
  const blog = loadBlogContent(root);
  problems.push(...blog.errors.map((error) => `blog: ${error}`));
  problems.push(
    ...(await checkBlogRecipes(blog.posts, { apiOrigin: process.env.FRIDGEFORK_API_URL, required: process.env.BLOG_REQUIRE_API === '1' })),
  );
  const recipeSnapshot = await snapshotBlogRecipes(blog.posts, process.env.FRIDGEFORK_API_URL);
  if (recipeSnapshot.requested > 0) {
    console.log(`Blog recipe cards: ${String(recipeSnapshot.found)} of ${String(recipeSnapshot.requested)} recipes snapshotted into the article HTML.`);
  } else if (blog.posts.some((post) => post.recipes.length > 0)) {
    console.warn('Blog recipe cards are not in the prerendered HTML: FRIDGEFORK_API_URL is not set (the browser loads them as before).');
  }
  const published = blog.posts.filter((post) => !post.draft);
  const publishedPaths = new Set(published.map((post) => `/${post.lang}/blog/${post.slug}`));
  const hasArticles = (language: Language): boolean => published.some((post) => post.lang === language);
  const indexLanguages = bundle.PAGE_LANGUAGES.filter(hasArticles);
  const blogSitemap: { html: string; lastmod: string }[] = [];
  /** URLs of the prerendered files below `/{lang}/blog` (pages and articles), excluded one by one from the Functions in _routes.json. */
  const blogFileUrls: string[] = [];

  /** The hreflang set of a page: every listed version (self included) and x-default (Bulgarian when it exists, else the first). */
  const alternatesOf = (versions: readonly { language: Language; path: string }[]): Record<string, string> => {
    const sorted = versions.toSorted((a, b) => bundle.PAGE_LANGUAGES.indexOf(a.language) - bundle.PAGE_LANGUAGES.indexOf(b.language));
    const fallback = sorted.find((version) => version.language === 'bg') ?? sorted[0];
    const entries: [string, string][] = sorted.map((version) => [version.language, `${origin}/${version.language}${version.path}`]);
    if (fallback !== undefined) entries.push(['x-default', `${origin}/${fallback.language}${fallback.path}`]);
    return Object.fromEntries(entries);
  };

  const emitBlogPage = async (
    language: Language,
    path: string,
    modules: readonly string[],
    options: { indexable: boolean; alternates: Record<string, string>; blog: Omit<BlogPageExpectation, 'label' | 'publishedPaths'> },
    pageSeed: readonly SeedEntry[] = [],
  ): Promise<string | undefined> => {
    const seed = [...facetSeed(language), ...pageSeed];
    const url = bundle.pageUrl(language, path);
    const result = await bundle.renderAppPage(url, seed);
    if (result.kind !== 'page' || result.page.status !== 200) {
      problems.push(`${url}: expected a 200 page`);
      return undefined;
    }
    const assets = withStrings(bundle.resolvePageAssets(manifest, modules, known));
    const html = bundle.assemblePage({ template, language, page: result.page, assets, seed });
    const label = bundle.pageFile(language, path);
    const css = `${entryCssText}\n${(await Promise.all(assets.stylesheets.map(readCss))).join('\n')}`;
    problems.push(
      ...bundle.validatePage(html, { label, language, path, indexable: options.indexable, seoIndexable, origin, css, alternates: options.alternates }),
      ...bundle.validateBlogPage(html, { label, publishedPaths, ...options.blog }),
    );
    await write(label, html);
    return html;
  };

  for (const language of bundle.PAGE_LANGUAGES) {
    const listed = hasArticles(language);
    const indexHtml = await emitBlogPage(language, '/blog', bundle.BLOG_INDEX_MODULES, {
      indexable: listed,
      alternates: listed ? alternatesOf(indexLanguages.map((entry) => ({ language: entry, path: '/blog' }))) : {},
      blog: { kind: 'index', draft: false, imageSrc: null, hasFaq: false },
    });
    // Page 2 and later are path-based files (/en/blog/page/2) with a self-canonical, so a crawler can read every page; `?page=N` is
    // redirected to this form by the edge (src/edge/appRoutes.ts) and by the app.
    const indexPages = bundle.blogListing(language, 1)?.totalPages ?? 1;
    for (let blogPage = 2; blogPage <= indexPages; blogPage += 1) {
      blogFileUrls.push(`/${language}/blog/page/${String(blogPage)}`);
      await emitBlogPage(language, `/blog/page/${String(blogPage)}`, bundle.BLOG_INDEX_MODULES, {
        indexable: listed,
        alternates: {},
        blog: { kind: 'index', draft: false, imageSrc: null, hasFaq: false },
      });
    }
    const newest = published.filter((post) => post.lang === language).map((post) => post.updated).toSorted().at(-1);
    if (indexHtml !== undefined && listed && newest !== undefined) blogSitemap.push({ html: indexHtml, lastmod: newest });

    for (const post of blog.posts.filter((entry) => entry.lang === language)) {
      blogFileUrls.push(`/${language}/blog/${post.slug}`);
      const versions = published.filter((entry) => entry.id === post.id);
      const html = await emitBlogPage(language, `/blog/${post.slug}`, bundle.BLOG_POST_MODULES, {
        indexable: !post.draft,
        alternates: post.draft ? {} : alternatesOf(versions.map((entry) => ({ language: entry.lang, path: `/blog/${entry.slug}` }))),
        blog: { kind: 'post', draft: post.draft, imageSrc: post.ogImage ?? post.image?.src ?? null, hasFaq: post.faq.length > 0,
          recipeLinks: (recipeSnapshot.byPost.get(`${post.lang}/${post.slug}`) ?? []).map((entry) => ({
            href: `/${language}/recipes/${encodeURIComponent(entry.slug)}`,
            nofollow: post.allowNonIndexableRecipes,
          })),
        },
      }, (recipeSnapshot.byPost.get(`${post.lang}/${post.slug}`) ?? []).map((entry) => ({ k: bundle.blogRecipeQueryKey(entry.slug, language), d: entry.data })));
      if (html !== undefined && !post.draft) blogSitemap.push({ html, lastmod: post.updated });
    }
  }

  const prerenderedSegments = new Set(bundle.PRERENDER_PAGES.map((page) => page.path.split('/')[1] ?? '').filter((segment) => segment !== ''));
  const prefixes = appPrefixes(bundle.routes, prerenderedSegments);

  // 2b. The edge Functions (recipe, hubs, sitemaps, root): one bundle, with the chunk assets of the two pages they render.
  const edgeAssets = {
    recipe: withStrings(bundle.resolvePageAssets(manifest, ['src/features/recipe/RecipePage.tsx'], known)),
    hub: withStrings(bundle.resolvePageAssets(manifest, ['src/features/hubs/HubPage.tsx'], known)),
  };

  // 3. 404.html (default language) and {lang}/404.html: never indexed.
  // Pages serves it for a URL with no file. The /{lang}/* Function (src/edge/appRoutes.ts) serves `/{lang}/404.html` instead, with
  // status 404, for an unknown path under a language, so an English visitor never gets the Bulgarian page.
  for (const language of bundle.PAGE_LANGUAGES) {
    const seed = facetSeed(language);
    const notFound = await bundle.renderAppPage(`/${language}/page-not-found`, seed);
    if (notFound.kind !== 'page') throw new Error('The 404 page redirected.');
    const notFoundHtml = bundle.assemblePage({ template, language, page: notFound.page, assets: { stylesheets: [], scripts: [] }, seed });
    const label = `${language}/404.html`;
    problems.push(...bundle.validatePage(notFoundHtml, { label, language, indexable: false, seoIndexable, origin, css: entryCssText }));
    await write(label, notFoundHtml);
    if (language === 'bg') await write('404.html', notFoundHtml);
  }

  if (problems.length > 0) {
    console.error(`\nPrerender gate failed (${String(problems.length)}):\n${problems.map((p) => `  - ${p}`).join('\n')}\n`);
    process.exitCode = 1;
    return;
  }

  // 4. sitemaps/static.xml: absolute URLs on the site origin, hreflang alternates (self and x-default) read back from
  // the rendered pages, so the sitemap and the page heads can never disagree.
  const urlEntries = sitemapEntries.flatMap((entry) => sitemapUrl(entry.html) ?? []);
  await write('sitemaps/static.xml', `${URLSET_OPEN}\n${urlEntries.join('\n')}\n</urlset>\n`);

  // 4a. sitemaps/blog.xml: the blog index of each language that has articles, and every published article (never a draft),
  // with `lastmod` from the front-matter `updated`. With nothing published there is no file (the sitemap index leaves it out).
  if (blogSitemap.length > 0) {
    const entries = blogSitemap.flatMap((entry) => sitemapUrl(entry.html, entry.lastmod) ?? []);
    await write('sitemaps/blog.xml', `${URLSET_OPEN}\n${entries.join('\n')}\n</urlset>\n`);
  }

  // 4b. The Functions bundle, written to functions-dist/ (wrangler picks web/functions/** up and bundles it from there).
  await build({
    root,
    configFile: join(root, 'vite.functions.config.ts'),
    customLogger: quietLogger(),
    define: { __PAGE_ASSETS__: JSON.stringify(edgeAssets), __APP_PREFIXES__: JSON.stringify(prefixes) },
  });

  // 5. robots.txt. AI crawlers stay allowed (no per-bot groups); gotvach.bg recipes rely on their noindex meta.
  const disallow: string[] = ['/api/'];
  for (const language of bundle.PAGE_LANGUAGES) {
    for (const path of privatePaths(bundle.routes)) {
      // `recipes` is the (private) results page; a prefix rule would also block every recipe under it.
      disallow.push(path === 'recipes' ? `/${language}/recipes$` : `/${language}/${path}`);
    }
  }
  const robots = seoIndexable
    ? ['User-agent: *', 'Allow: /', ...disallow.map((rule) => `Disallow: ${rule}`), '', `Sitemap: ${origin}/sitemap.xml`, '']
    : ['# Staging: keep every page out of search engines.', 'User-agent: *', 'Disallow: /', ''];
  await write('robots.txt', robots.join('\n'));

  // 5b. llms.txt: the public file lists the main guides once they are published (English versions; nothing is listed for a draft).
  const llmsGuides = ['what-to-cook-with-whats-in-your-fridge', 'how-to-stop-wasting-food', 'meal-planning-for-beginners', 'manage-restaurant-kitchens', 'from-shopping-list-to-local-markets-and-suppliers', 'connect-local-food-markets-to-fridgefork', 'ai-food-photo-test', 'best-before-vs-use-by']
    .flatMap((id) => published.filter((post) => post.lang === 'en' && post.id === id))
    .map((post) => `- ${post.title}: ${origin}/en/blog/${post.slug}`);
  // The recipe hubs (indexable, allowed by robots.txt) come from the facets snapshot: the course hubs and the biggest cuisine hubs.
  const enFacets = facets.byLanguage.get('en') as { cuisines: { cuisine: string }[]; courses: { course: string }[] } | undefined;
  const llmsHubs = [
    ...(enFacets?.courses ?? []).map((entry) => `${origin}/en/recipes/course/${encodeURIComponent(entry.course)}`),
    ...(enFacets?.cuisines ?? []).slice(0, 8).map((entry) => `${origin}/en/recipes/cuisine/${encodeURIComponent(entry.cuisine)}`),
  ].map((url) => `- ${url}`);
  if (llmsGuides.length > 0 || llmsHubs.length > 0) {
    const llms = await readFile(join(dist, 'llms.txt'), 'utf8');
    const sections = [
      ...(llmsHubs.length > 0 ? [`## Recipe hubs (English)\n\n${llmsHubs.join('\n')}`] : []),
      ...(llmsGuides.length > 0 ? [`## Guides (English)\n\n${llmsGuides.join('\n')}`] : []),
    ];
    await write('llms.txt', `${llms.trimEnd()}\n\n${sections.join('\n\n')}\n`);
  }

  // 6. _redirects and _routes.json. The SPA fallback is the `/{lang}/*` Function (src/edge/appRoutes.ts): the `/{lang}/{x}/* /index.html 200`
  // rewrite rules loop on Pages (/index.html is itself redirected to /), and `404.html` switches the automatic SPA mode off.
  // Prerendered files are excluded from the Functions, so they are served as static assets and always win; an unknown path
  // is passed on by the Function and gets 404.html with status 404.
  await write('_redirects', '# No rules: the SPA fallback for app routes is the /{lang}/* Function (generated by scripts/prerender.ts).\n');
  const staticPages = bundle.PAGE_LANGUAGES.flatMap((language) => bundle.PRERENDER_PAGES.map((page) => bundle.pageUrl(language, page.path)));
  const routesJson = {
    version: 1,
    include: ['/', '/sitemap.xml', '/sitemaps/*', ...bundle.PAGE_LANGUAGES.map((language) => `/${language}/*`)],
    // The blog: every page and article is a static file, so each is excluded by its own URL. A `/{lang}/blog/*` wildcard would also
    // match `/{lang}/blog` itself (Pages and wrangler both), and that index must reach the Function, which redirects the old
    // `?page=N` form (src/edge/appRoutes.ts) and otherwise serves the static file.
    exclude: [...staticPages, ...blogFileUrls],
  };
  // _routes.json allows 100 rules at most. Past that, fall back to the wildcard: articles stay static, `?page=N` is then only redirected by the app.
  if (routesJson.include.length + routesJson.exclude.length > 100) {
    routesJson.exclude = [...staticPages, ...bundle.PAGE_LANGUAGES.map((language) => `/${language}/blog/*`)];
    console.warn('_routes.json: more than 100 rules, the blog uses /{lang}/blog/* wildcards (the edge ?page=N redirect is off).');
  }
  await write('_routes.json', `${JSON.stringify(routesJson, null, 2)}
`);

  // 7. `_headers`. Cloudflare keeps one rule per path (a second block replaces the first, it does not add to it), so the
  // staging noindex header goes inside the existing `/*` block, next to the security headers.
  const headers = await readFile(join(dist, '_headers'), 'utf8');
  const allPaths = /^\/\*[ \t]*\r?\n/m;
  if (!allPaths.test(headers)) throw new Error('dist/_headers has no `/*` block: the security headers belong there (see public/_headers).');
  const paths = headers.split(/\r?\n/).filter((line) => /^[^\s#]/.test(line)).map((line) => line.trimEnd());
  const repeated = paths.find((path, index) => paths.indexOf(path) !== index);
  if (repeated !== undefined) throw new Error(`dist/_headers has two \`${repeated}\` blocks, and only one would apply. Merge them in public/_headers.`);
  if (!seoIndexable) {
    const eol = headers.includes('\r\n') ? '\r\n' : '\n';
    await write('_headers', headers.replace(allPaths, (line) => `${line}  X-Robots-Tag: noindex, nofollow${eol}`));
  }

  // The manifest was only needed here; it is not part of the deployed site.
  await rm(join(dist, '.vite'), { recursive: true, force: true });
  const mode = seoIndexable ? 'indexable' : 'staging, noindex';
  const draftCount = blog.posts.length - published.length;
  console.log(`Prerendered ${String(sitemapEntries.length)} pages + ${String(bundle.PAGE_LANGUAGES.length)} blog indexes + ${String(published.length)} articles + ${String(draftCount)} drafts (noindex) + 404.html (${mode}); wrote robots.txt, _redirects, _routes.json, sitemaps/static.xml${blogSitemap.length > 0 ? ', sitemaps/blog.xml' : ''} and the Functions bundle.`);
}

await main();
