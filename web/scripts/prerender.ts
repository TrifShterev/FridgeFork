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
}
/** The parts of src/prerender/entry.ts this script uses. */
interface PrerenderBundle {
  PRERENDER_PAGES: readonly { path: string; modules: readonly string[] }[];
  PAGE_LANGUAGES: readonly Language[];
  NOT_FOUND_URL: string;
  SEO_INDEXABLE: boolean;
  SITE_ORIGIN: string;
  routes: RouteNode[];
  pageUrl: (language: Language, path: string) => string;
  pageFile: (language: Language, path: string) => string;
  renderAppPage: (url: string) => Promise<RenderResult>;
  renderBootSkeleton: () => string;
  resolvePageAssets: (manifest: Record<string, ManifestEntry>, modules: readonly string[], known: ReadonlySet<string>) => PageAssets;
  assemblePage: (options: {
    template: string;
    language: string;
    page: RenderedPage;
    assets: PageAssets;
    bootSkeleton?: string;
    home?: boolean;
  }) => string;
  validatePage: (html: string, expected: PageExpectation) => string[];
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
  const entryCss = [...known].filter((file) => file.endsWith('.css'));
  const entryCssText = (await Promise.all(entryCss.map(readCss))).join('\n');

  const problems: string[] = [];
  const sitemapEntries: { html: string }[] = [];
  const bootSkeleton = bundle.renderBootSkeleton();

  // 2. The public pages, in every language.
  for (const language of bundle.PAGE_LANGUAGES) {
    for (const spec of bundle.PRERENDER_PAGES) {
      const url = bundle.pageUrl(language, spec.path);
      const result = await bundle.renderAppPage(url);
      if (result.kind !== 'page' || result.page.status !== 200) {
        const got = result.kind === 'redirect' ? `a redirect to ${result.location}` : `status ${String(result.page.status)}`;
        problems.push(`${url}: expected a 200 page, got ${got}`);
        continue;
      }
      const assets = bundle.resolvePageAssets(manifest, spec.modules, known);
      const home = spec.path === '';
      const html = bundle.assemblePage({
        template,
        language,
        page: result.page,
        assets,
        ...(home ? { bootSkeleton, home: true } : {}),
      });
      const label = bundle.pageFile(language, spec.path);
      const css = `${entryCssText}\n${(await Promise.all(assets.stylesheets.map(readCss))).join('\n')}`;
      problems.push(...bundle.validatePage(html, { label, language, path: spec.path, indexable: true, seoIndexable, origin, css }));
      await write(label, html);
      sitemapEntries.push({ html });
    }
  }

  const prerenderedSegments = new Set(bundle.PRERENDER_PAGES.map((page) => page.path.split('/')[1] ?? '').filter((segment) => segment !== ''));
  const prefixes = appPrefixes(bundle.routes, prerenderedSegments);

  // 2b. The edge Functions (recipe, hubs, sitemaps, root): one bundle, with the chunk assets of the two pages they render.
  const edgeAssets = {
    recipe: bundle.resolvePageAssets(manifest, ['src/features/recipe/RecipePage.tsx'], known),
    hub: bundle.resolvePageAssets(manifest, ['src/features/hubs/HubPage.tsx'], known),
  };

  // 3. 404.html: one file for every unknown URL, in the default language, never indexed.
  const notFound = await bundle.renderAppPage(bundle.NOT_FOUND_URL);
  if (notFound.kind !== 'page') throw new Error('The 404 page redirected.');
  const notFoundHtml = bundle.assemblePage({ template, language: 'bg', page: notFound.page, assets: { stylesheets: [], scripts: [] } });
  problems.push(
    ...bundle.validatePage(notFoundHtml, { label: '404.html', language: 'bg', indexable: false, seoIndexable, origin, css: entryCssText }),
  );
  await write('404.html', notFoundHtml);

  if (problems.length > 0) {
    console.error(`\nPrerender gate failed (${String(problems.length)}):\n${problems.map((p) => `  - ${p}`).join('\n')}\n`);
    process.exitCode = 1;
    return;
  }

  // 4. sitemaps/static.xml: absolute URLs on the site origin, hreflang alternates (self and x-default) read back from
  // the rendered pages, so the sitemap and the page heads can never disagree.
  const urlEntries: string[] = [];
  for (const entry of sitemapEntries) {
    const links = [...entry.html.matchAll(/<link [^>]*rel="alternate"[^>]*>/g)].map((m) => m[0]);
    const canonical = /<link [^>]*rel="canonical"[^>]*href="([^"]+)"/.exec(entry.html)?.[1];
    if (canonical === undefined) continue;
    const alternates = links.flatMap((link) => {
      const hreflang = /hreflang="([^"]+)"/.exec(link)?.[1];
      const href = /href="([^"]+)"/.exec(link)?.[1];
      return hreflang && href ? [`    <xhtml:link rel="alternate" hreflang="${hreflang}" href="${href}"/>`] : [];
    });
    urlEntries.push(`  <url>\n    <loc>${canonical}</loc>\n${alternates.join('\n')}\n  </url>`);
  }
  await write(
    'sitemaps/static.xml',
    `<?xml version="1.0" encoding="UTF-8"?>\n<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9" xmlns:xhtml="http://www.w3.org/1999/xhtml">\n${urlEntries.join('\n')}\n</urlset>\n`,
  );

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

  // 6. _redirects and _routes.json. The SPA fallback is the `/{lang}/*` Function (src/edge/appRoutes.ts): the `/{lang}/{x}/* /index.html 200`
  // rewrite rules loop on Pages (/index.html is itself redirected to /), and `404.html` switches the automatic SPA mode off.
  // Prerendered files are excluded from the Functions, so they are served as static assets and always win; an unknown path
  // is passed on by the Function and gets 404.html with status 404.
  await write('_redirects', '# No rules: the SPA fallback for app routes is the /{lang}/* Function (generated by scripts/prerender.ts).\n');
  const staticPages = bundle.PAGE_LANGUAGES.flatMap((language) => bundle.PRERENDER_PAGES.map((page) => bundle.pageUrl(language, page.path)));
  const routesJson = {
    version: 1,
    include: ['/', '/sitemap.xml', '/sitemaps/*', ...bundle.PAGE_LANGUAGES.map((language) => `/${language}/*`)],
    exclude: staticPages,
  };
  await write('_routes.json', `${JSON.stringify(routesJson, null, 2)}
`);

  // 7. Staging: a noindex header on everything, on top of the robots meta and robots.txt.
  if (!seoIndexable) {
    const headers = await readFile(join(dist, '_headers'), 'utf8');
    await write('_headers', `${headers.trimEnd()}\n\n# Staging build: never indexed.\n/*\n  X-Robots-Tag: noindex, nofollow\n`);
  }

  // The manifest was only needed here; it is not part of the deployed site.
  await rm(join(dist, '.vite'), { recursive: true, force: true });
  const mode = seoIndexable ? 'indexable' : 'staging, noindex';
  console.log(`Prerendered ${String(sitemapEntries.length)} pages + 404.html (${mode}); wrote robots.txt, _redirects, _routes.json, sitemaps/static.xml and the Functions bundle.`);
}

await main();
