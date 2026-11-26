import { serializeJsonLd } from '../seo/serializeJsonLd';
import { PRERENDER_ATTR, type RenderedPage, type SeedEntry } from './render';

/** One entry of the client build's `.vite/manifest.json`. */
export interface ManifestEntry {
  file: string;
  src?: string;
  css?: string[];
  imports?: string[];
  dynamicImports?: string[];
}
export type ClientManifest = Record<string, ManifestEntry>;

/** Id of the script element that carries the seed (read by src/app/seed.ts). */
export const SEED_ID = 'ff-seed';

export function escapeAttr(value: string): string {
  return value.replace(/&/g, '&amp;').replace(/"/g, '&quot;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
}

export interface PageAssets {
  /** Hashed CSS files (`assets/x.css`) the page's lazy chunks need and the entry document does not already load. */
  stylesheets: string[];
  /** Hashed JS chunks (`assets/x.js`) to modulepreload. */
  scripts: string[];
  /** The UI strings the page needs, per language (the core and the groups its chunks wait for): preloaded in the language of the page. */
  i18n?: Record<string, string[]>;
}

/**
 * CSS and JS of the lazy chunks a page uses, found through the client manifest: the module itself and everything it
 * imports statically. Files the entry document already loads (`knownFiles`) are left out.
 */
export function resolvePageAssets(manifest: ClientManifest, modules: readonly string[], knownFiles: ReadonlySet<string>): PageAssets {
  const stylesheets = new Set<string>();
  const scripts = new Set<string>();
  const seen = new Set<string>();
  const visit = (key: string): void => {
    if (seen.has(key)) return;
    seen.add(key);
    const entry = manifest[key];
    if (!entry) throw new Error(`Module "${key}" is not in the client manifest (renamed? update src/prerender/pages.ts).`);
    if (!knownFiles.has(entry.file)) scripts.add(entry.file);
    for (const css of entry.css ?? []) if (!knownFiles.has(css)) stylesheets.add(css);
    for (const imported of entry.imports ?? []) visit(imported);
  };
  for (const module of modules) visit(module);
  return { stylesheets: [...stylesheets], scripts: [...scripts] };
}

/** Removes the static defaults of index.html that a prerendered page replaces with its own head tags. */
function stripFallbackTags(template: string): string {
  return template
    .replace(/<title data-ff-fallback[^>]*>[\s\S]*?<\/title>\s*/g, '')
    .replace(/<meta data-ff-fallback\b[^>]*>\s*/g, '');
}

export interface AssembleOptions {
  /** `index.html` of the client build. */
  template: string;
  language: string;
  page: RenderedPage;
  assets: PageAssets;
  /** The first-paint skeleton markup, for the landing page only (signed-in browsers see it instead of the page). */
  bootSkeleton?: string;
  /** Marks `#root` as the landing page, so browsers with a session hint can hide it (global.css). */
  home?: boolean;
  /** Query data the page rendered from: written as `<script id="ff-seed" type="application/json">` for the client. */
  seed?: readonly SeedEntry[];
}

/** Writes a rendered page into the built `index.html` (hashed asset tags stay as they are). */
export function assemblePage(options: AssembleOptions): string {
  const { page, assets } = options;
  let html = stripFallbackTags(options.template);
  html = html.replace(/<html lang="[^"]*"/, `<html lang="${escapeAttr(options.language)}"`);

  const strings = assets.i18n?.[options.language] ?? [];
  // The LCP photo of the page (React hoists its preload hint into the head tags) goes first in the head, before every script and
  // module preload: the browser starts requests in document order, and on a slow link a photo that comes after the 30 to 70
  // module preloads waits for every one of them.
  const isImagePreload = (tag: string): boolean => /^<link\b/.test(tag) && /\brel="preload"/.test(tag) && /\bas="image"/.test(tag);
  // React writes the hint twice (the <link> of the component and the one it adds for a high-priority <img>): once is enough.
  const imagePreloads = [...new Set(page.headTags.filter(isImagePreload))];
  const otherHeadTags = page.headTags.filter((tag) => !isImagePreload(tag));
  const stylesheets = assets.stylesheets.map((file) => `<link rel="stylesheet" crossorigin href="/${escapeAttr(file)}">`);
  const modulePreloads = [...assets.scripts, ...strings].map((file) => `<link rel="modulepreload" crossorigin href="/${escapeAttr(file)}">`);
  // A JSON data block is never executed (so the CSP does not apply), and every `<`, `>` and `&` in it is escaped.
  const seed =
    options.seed && options.seed.length > 0
      ? [`<script id="${SEED_ID}" type="application/json" ${PRERENDER_ATTR}>${serializeJsonLd(options.seed)}</script>`]
      : [];
  const lines = (tags: string[]): string => tags.map((tag) => `    ${tag}\n`).join('');
  const head = lines([...stylesheets, ...modulePreloads, ...otherHeadTags, ...page.jsonLd, ...seed]);
  if (!html.includes('</head>')) throw new Error('The template has no </head>');
  html = html.replace('</head>', () => `${head}  </head>`);
  // The photo goes in front of the template's own scripts and module preloads (the entry and its 30 dependencies).
  if (imagePreloads.length > 0) {
    const firstScript = html.indexOf('<script');
    const at = firstScript !== -1 && firstScript < html.indexOf('</head>') ? firstScript : html.indexOf('</head>');
    const lineStart = html.lastIndexOf('\n', at) + 1;
    html = `${html.slice(0, lineStart)}${lines(imagePreloads)}${html.slice(lineStart)}`;
  }

  const homeAttr = options.home === true ? ' data-ff-home' : '';
  const boot = options.bootSkeleton ? `<div id="ff-boot" aria-hidden="true" ${PRERENDER_ATTR}>${options.bootSkeleton}</div>\n    ` : '';
  const root = `<div id="root" data-ff-prerendered${homeAttr} inert>${page.body}</div>`;
  if (!html.includes('<div id="root"></div>')) throw new Error('The template has no empty #root');
  html = html.replace('<div id="root"></div>', () => `${boot}${root}`);
  return html;
}
