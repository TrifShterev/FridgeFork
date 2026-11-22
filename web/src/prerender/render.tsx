import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { renderToString } from 'react-dom/server';
import { createStaticHandler, createStaticRouter, StaticRouterProvider, type RouteObject } from 'react-router';

/** Marks every head tag the server wrote, so the client can remove them when React takes the page over. */
export const PRERENDER_ATTR = 'data-ff-prerender';

export interface RenderedPage {
  /** HTTP status the page should be served with. */
  status: number;
  /** Markup of the page (what goes inside `#root`), without the head tags React hoisted. */
  body: string;
  /** Head tags: the hoisted title, meta and link tags, each marked with `data-ff-prerender`. */
  headTags: string[];
  /** JSON-LD scripts taken out of the body so they can live in the head, marked with `data-ff-prerender`. */
  jsonLd: string[];
}

export type RenderResult = { kind: 'page'; page: RenderedPage } | { kind: 'redirect'; location: string; status: number };

/** One piece of data the page rendered from, to be put in the client's query cache (see `ff-seed`). */
export interface SeedEntry {
  /** The TanStack Query key exactly as the page's hook builds it. */
  k: readonly unknown[];
  /** JSON-safe response data. Functions render as a guest, so this never holds anything user-specific. */
  d: unknown;
}

export interface RenderOptions {
  /** Query data the page needs: nothing is fetched while rendering, queries read it from here. */
  seed?: readonly SeedEntry[];
  /** Runs before the render, for lazy components that must be loaded (renderToString does not wait for them). */
  preload?: () => Promise<void>;
}

// The routes (with their lazy page modules) do not change between renders, so a handler is built once per route table.
const handlers = new WeakMap<RouteObject[], ReturnType<typeof createStaticHandler>>();

/** The leading tags React hoists out of the tree: title, then meta and link tags. */
const HOISTED = /^(?:<title>[\s\S]*?<\/title>|<(?:meta|link)\b[^>]*>)/;
const JSON_LD = /<script type="application\/ld\+json">[\s\S]*?<\/script>/g;
const TAG_START = /^<(title|meta|link|script)\b/;

function mark(tag: string): string {
  // React writes the camel-case DOM names; HTML (and every crawler regex) expects the lower-case attribute names.
  return tag
    .replace(TAG_START, `<$1 ${PRERENDER_ATTR}`)
    .replace(/ hrefLang=/g, ' hreflang=')
    .replace(/ fetchPriority=/g, ' fetchpriority=')
    .replace(/ imageSrcSet=/g, ' imagesrcset=')
    .replace(/ imageSizes=/g, ' imagesizes=');
}

/**
 * Splits `renderToString` output into the head tags React hoisted to the front, the JSON-LD blocks and the body.
 * JSON-LD is inline (React only hoists async scripts), so it is lifted out by its type; `serializeJsonLd` escapes
 * every `<`, so the closing tag can never appear inside the data.
 */
export function splitRenderedHtml(html: string): Pick<RenderedPage, 'body' | 'headTags' | 'jsonLd'> {
  const headTags: string[] = [];
  let rest = html;
  for (;;) {
    const match = HOISTED.exec(rest);
    if (!match) break;
    headTags.push(mark(match[0]));
    rest = rest.slice(match[0].length);
  }
  const jsonLd = (rest.match(JSON_LD) ?? []).map(mark);
  return { body: rest.replace(JSON_LD, ''), headTags, jsonLd };
}

/**
 * Renders one app URL (e.g. `/en/about`) to HTML with a route table, in the language of the URL prefix.
 * Shared by the build-time prerender (the real route table) and by the edge Functions (a small one). Nothing here
 * touches `window` or `document`. A fresh QueryClient per call: no data is fetched on the server; a query renders the
 * `seed` data it was given, or its loading state.
 */
export async function renderRoutes(routes: RouteObject[], url: string, options: RenderOptions = {}): Promise<RenderResult> {
  let handler = handlers.get(routes);
  if (!handler) {
    handler = createStaticHandler(routes);
    handlers.set(routes, handler);
  }
  await options.preload?.();
  const request = new Request(new URL(url, 'http://prerender.invalid'));
  const context = await handler.query(request);
  if (context instanceof Response) {
    return { kind: 'redirect', location: context.headers.get('Location') ?? '/', status: context.status };
  }
  const router = createStaticRouter(handler.dataRoutes, context);
  const queryClient = new QueryClient();
  for (const entry of options.seed ?? []) queryClient.setQueryData(entry.k, entry.d);
  const html = renderToString(
    <QueryClientProvider client={queryClient}>
      <StaticRouterProvider router={router} context={context} hydrate={false} />
    </QueryClientProvider>,
  );
  // A suspended boundary leaves a client-render marker: the page would ship as a skeleton, so fail loudly.
  if (html.includes('<!--$!-->')) throw new Error(`Rendering ${url} suspended: a lazy component was not preloaded.`);
  return { kind: 'page', page: { status: context.statusCode, ...splitRenderedHtml(html) } };
}
