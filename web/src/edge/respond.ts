import { SEO_INDEXABLE } from '../seo/siteConfig';
import type { EdgeContext, EdgeEnv } from './types';

/** The built `index.html` (the SPA shell) and the response headers the static host gives it (CSP and friends). */
export interface Shell {
  template: string;
  headers: Headers;
}

const SHELL_TTL_MS = 60_000;
/** Security headers of `_headers`: Function responses are not covered by that file, so they are copied from the shell. */
const COPIED_HEADERS = [
  'content-security-policy',
  'x-content-type-options',
  'x-frame-options',
  'referrer-policy',
  'permissions-policy',
  'strict-transport-security',
  'cross-origin-opener-policy',
];

export const CACHE_PAGE = 'public, s-maxage=86400, stale-while-revalidate=604800';
export const CACHE_HUB = 'public, s-maxage=21600, stale-while-revalidate=86400';
export const CACHE_SITEMAP = 'public, max-age=3600, s-maxage=21600';
/** A missing page: short, so a recipe that appears later is picked up soon. */
export const CACHE_NOT_FOUND = 'public, s-maxage=300';
export const NO_STORE = 'private, no-store';
const NOINDEX = 'noindex, nofollow, noarchive';

let cachedShell: { at: number; shell: Promise<Shell> } | undefined;

/** Fetches a static asset through the binding, following the redirects Pages makes (`/index.html` to `/`). */
async function fetchAsset(env: EdgeEnv, base: string, path: string): Promise<Response> {
  let url = new URL(path, base);
  for (let hop = 0; hop < 3; hop += 1) {
    const response = await env.ASSETS.fetch(url.toString());
    const location = response.headers.get('Location');
    if (response.status >= 300 && response.status < 400 && location) {
      url = new URL(location, url);
      continue;
    }
    return response;
  }
  throw new Error(`Too many redirects for ${path}`);
}

/** Whether a static file exists (used to list optional sitemaps). */
export async function assetExists(context: EdgeContext, path: string, type: string): Promise<boolean> {
  try {
    const response = await fetchAsset(context.env, context.request.url, path);
    const ok = response.status === 200 && (response.headers.get('Content-Type') ?? '').includes(type);
    await response.body?.cancel();
    return ok;
  } catch {
    return false;
  }
}

/** The SPA shell, remembered for a minute per isolate (a deploy replaces the isolates together with the files). */
export function loadShell(context: EdgeContext): Promise<Shell> {
  const now = Date.now();
  if (cachedShell && now - cachedShell.at < SHELL_TTL_MS) return cachedShell.shell;
  const shell = (async (): Promise<Shell> => {
    const response = await fetchAsset(context.env, context.request.url, '/index.html');
    if (!response.ok) throw new Error(`index.html answered ${String(response.status)}`);
    return { template: await response.text(), headers: response.headers };
  })();
  cachedShell = { at: now, shell };
  shell.catch(() => {
    if (cachedShell?.shell === shell) cachedShell = undefined;
  });
  return shell;
}

interface HeaderOptions {
  cacheControl: string;
  contentType: string;
  /** The page must stay out of search: `X-Robots-Tag: noindex, nofollow, noarchive`. */
  noindex?: boolean;
  language?: string;
}

/** Headers of a Function response. A staging build (not indexable) puts `X-Robots-Tag: noindex` on every response. */
export function buildHeaders(shell: Shell | undefined, options: HeaderOptions): Headers {
  const headers = new Headers();
  for (const name of COPIED_HEADERS) {
    const value = shell?.headers.get(name);
    if (value) headers.set(name, value);
  }
  headers.set('Content-Type', options.contentType);
  headers.set('Cache-Control', options.cacheControl);
  if (options.language) headers.set('Content-Language', options.language);
  if (options.noindex === true) headers.set('X-Robots-Tag', NOINDEX);
  else if (!SEO_INDEXABLE) headers.set('X-Robots-Tag', 'noindex, nofollow');
  return headers;
}

export function htmlResponse(html: string, status: number, shell: Shell, options: Omit<HeaderOptions, 'contentType'>): Response {
  return new Response(html, { status, headers: buildHeaders(shell, { ...options, contentType: 'text/html; charset=utf-8' }) });
}

export function xmlResponse(xml: string, status: number, cacheControl: string): Response {
  return new Response(xml, { status, headers: buildHeaders(undefined, { cacheControl, contentType: 'application/xml; charset=utf-8' }) });
}

export function redirectResponse(location: string, status: number, extra: Record<string, string> = {}): Response {
  const headers = buildHeaders(undefined, { cacheControl: NO_STORE, contentType: 'text/plain; charset=utf-8' });
  for (const [name, value] of Object.entries(extra)) headers.set(name, value);
  headers.set('Location', location);
  return new Response(null, { status, headers });
}

/**
 * The SPA shell for a page that must not be indexed or cannot be rendered here (gotvach.bg recipe, API down, pre-launch
 * hub): the plain `index.html` with a `noindex` meta, no content, never cached. A browser still loads the app, which
 * fetches the page itself.
 */
export async function shellResponse(context: EdgeContext, language: string, status = 200): Promise<Response> {
  try {
    const shell = await loadShell(context);
    const meta = '<meta name="robots" content="noindex, nofollow" data-ff-prerender>';
    const html = shell.template
      .replace(/<html lang="[^"]*"/, `<html lang="${language}"`)
      .replace('</head>', () => `    ${meta}\n  </head>`);
    return htmlResponse(html, status, shell, { cacheControl: NO_STORE, noindex: true, language });
  } catch {
    // Not even the shell: an empty answer that asks the client to retry. No content, nothing cacheable.
    return new Response(null, { status: 503, headers: { 'Retry-After': '30', 'Cache-Control': NO_STORE, 'X-Robots-Tag': NOINDEX } });
  }
}

/**
 * The plain SPA shell with a 200, for an app route that has no static file (/en/dashboard/cookbooks/1, /en/fridge, ...).
 * No noindex header is added: the app puts `noindex` on its private routes itself.
 */
export async function appShellResponse(context: EdgeContext, language: string): Promise<Response> {
  try {
    const shell = await loadShell(context);
    const html = shell.template.replace(/<html lang="[^"]*"/, `<html lang="${language}"`);
    return htmlResponse(html, 200, shell, { cacheControl: 'no-cache', language });
  } catch {
    return new Response(null, { status: 503, headers: { 'Retry-After': '30', 'Cache-Control': NO_STORE } });
  }
}

/**
 * The prerendered 404 page of a language (`/{lang}/404.html`) with status 404, `noindex`, so an unknown `/en/...` URL gets English
 * copy and `<html lang="en">`. Undefined when the file is missing (then the caller lets Pages serve its own 404.html).
 */
export async function languageNotFoundResponse(context: EdgeContext, language: string): Promise<Response | undefined> {
  try {
    const [shell, page] = await Promise.all([loadShell(context), fetchAsset(context.env, context.request.url, `/${language}/404.html`)]);
    if (!page.ok || !(page.headers.get('Content-Type') ?? '').includes('html')) {
      await page.body?.cancel();
      return undefined;
    }
    return htmlResponse(await page.text(), 404, shell, { cacheControl: CACHE_NOT_FOUND, noindex: true, language });
  } catch {
    return undefined;
  }
}

interface EdgeCache {
  match(request: Request): Promise<Response | undefined>;
  put(request: Request, response: Response): Promise<void>;
}

function edgeCache(): EdgeCache | undefined {
  // Only exists on Cloudflare (and wrangler); it needs a custom domain to take effect, and does nothing on *.pages.dev.
  return (globalThis as unknown as { caches?: { default?: EdgeCache } }).caches?.default;
}

/**
 * Serves a cacheable answer from the data-centre cache, and stores a fresh one. Only successful, cacheable responses are
 * stored. The key carries the name of the build's entry script: the HTML names hashed chunks that a later deploy no longer
 * has, so a page cached by one build must never be served by the next.
 */
export async function cached(context: EdgeContext, key: string, produce: () => Promise<Response>): Promise<Response> {
  const cache = edgeCache();
  const shell = cache ? await loadShell(context).catch(() => undefined) : undefined;
  const build = shell ? (/\/assets\/(index-[^"'.]+)\.js/.exec(shell.template)?.[1] ?? 'dev') : undefined;
  if (!cache || build === undefined) return produce();
  const request = new Request(`${key}${key.includes('?') ? '&' : '?'}ff-build=${build}`);
  const hit = await cache.match(request).catch(() => undefined);
  if (hit) {
    const response = new Response(hit.body, hit);
    response.headers.set('X-FF-Cache', 'HIT');
    return response;
  }
  const response = await produce();
  if (response.status === 200 && (response.headers.get('Cache-Control') ?? '').includes('s-maxage=')) {
    context.waitUntil(cache.put(request, response.clone()).catch(() => undefined));
  }
  response.headers.set('X-FF-Cache', 'MISS');
  return response;
}
