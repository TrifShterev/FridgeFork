import { getGetSiteStatusQueryKey } from '../api/generated/endpoints/site/site';
import type { SiteStatusResponse } from '../api/generated/model/siteStatusResponse';
import type { Language } from '../i18n/languages';
import { assemblePage, type PageAssets } from '../prerender/assemble';
import { renderRoutes, type SeedEntry } from '../prerender/render';
import { jsonLdProblems } from '../prerender/validate';
import { edgeRoutes } from './edgeRoutes';
import { htmlResponse, CACHE_NOT_FOUND, NO_STORE, type Shell } from './respond';

const NO_ASSETS: PageAssets = { stylesheets: [], scripts: [] };

// The i18n instance and the lazy route modules are shared by every request an isolate handles, and the language is set
// by the route loader before the page renders. Requests are rendered one at a time, so a page can never be written in
// the language of a request that ran in between. A render takes a few milliseconds; the API calls happen outside this.
let queue: Promise<unknown> = Promise.resolve();

function exclusive<T>(task: () => Promise<T>): Promise<T> {
  const run = queue.then(task, task);
  queue = run.catch(() => undefined);
  return run;
}

export interface EdgePage {
  status: number;
  html: string;
}

/** Renders one app URL with the edge route table into the shell's template. Throws when the page cannot be rendered. */
export async function renderEdgePage(
  shell: Shell,
  options: { url: string; language: Language; seed?: readonly SeedEntry[]; assets?: PageAssets },
): Promise<EdgePage> {
  const seed = options.seed ?? [];
  const result = await exclusive(() => renderRoutes(edgeRoutes, options.url, { seed }));
  if (result.kind !== 'page') throw new Error(`Rendering ${options.url} redirected to ${result.location}`);
  const html = assemblePage({
    template: shell.template,
    language: options.language,
    page: result.page,
    assets: options.assets ?? NO_ASSETS,
    seed,
  });
  // Structured data must be one valid graph in the head; anything else falls back to the shell (the callers catch this).
  const problems = jsonLdProblems(html, options.url, false);
  if (problems.length > 0) throw new Error(problems.join("; "));
  return { status: result.page.status, html };
}

/** The 404 page (NotFound inside the public layout) with status 404, in the requested language. */
export async function notFoundResponse(shell: Shell, language: Language): Promise<Response> {
  const page = await renderEdgePage(shell, { url: `/${language}/page-not-found`, language });
  return htmlResponse(page.html, 404, shell, { cacheControl: CACHE_NOT_FOUND, noindex: true, language });
}

/** Coming Soon (the site is closed): the app's own pre-launch screen, rendered by seeding "the site is not public". */
export async function comingSoonResponse(shell: Shell, language: Language, url: string): Promise<Response> {
  const status: SiteStatusResponse = { isPublic: false, catalogueReady: true };
  const seed: SeedEntry[] = [{ k: getGetSiteStatusQueryKey(), d: status }];
  const page = await renderEdgePage(shell, { url, language, seed });
  return htmlResponse(page.html, 200, shell, { cacheControl: NO_STORE, noindex: true, language });
}
