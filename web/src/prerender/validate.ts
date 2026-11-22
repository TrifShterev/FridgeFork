import { SEO_LANGUAGES } from '../seo/siteConfig';

export interface PageExpectation {
  /** Label for messages, e.g. "en/about.html". */
  label: string;
  language: string;
  /** Route path without the language prefix; undefined for pages that have no canonical (404). */
  path?: string;
  /** True when the page must be indexable (index,follow) in an indexable build. */
  indexable: boolean;
  /** The build is the launch configuration (VITE_SEO_INDEXABLE=true). */
  seoIndexable: boolean;
  /** Public origin for the canonical and hreflang URLs. */
  origin: string;
  /**
   * The exact hreflang set the page must have (hreflang -> absolute href), for pages whose languages have different paths
   * (the blog: one slug per language). An empty object means no hreflang at all (a draft). Without it every language is expected.
   */
  alternates?: Record<string, string>;
  /** All CSS the page links, concatenated: every class used in the body must exist in it. */
  css?: string;
}

const TAG = /<(title|meta|link|script)\b([^>]*)>/g;

function attrs(source: string): Record<string, string> {
  const result: Record<string, string> = {};
  for (const match of source.matchAll(/([a-zA-Z:-]+)(?:="([^"]*)")?/g)) {
    const name = match[1];
    if (name !== undefined) result[name] = match[2] ?? '';
  }
  return result;
}

/** Keys that may legitimately appear more than once. */
const REPEATABLE = new Set(['meta:property=og:locale:alternate', 'meta:property=og:image:alt']);

/** Returns the problems found in a finished page (an empty list means it passes the build gate). */
export function validatePage(html: string, expected: PageExpectation): string[] {
  const problems: string[] = [];
  const fail = (message: string): number => problems.push(`${expected.label}: ${message}`);

  const headMatch = /<head>([\s\S]*?)<\/head>/.exec(html);
  if (!headMatch) return [`${expected.label}: no <head>`];
  const head = headMatch[1] ?? '';

  if (!html.includes(`<html lang="${expected.language}"`)) fail(`<html lang> is not "${expected.language}"`);
  if (html.includes('data-ff-fallback')) fail('index.html fallback tags (data-ff-fallback) are still present');

  const counts = new Map<string, number>();
  const metas: Record<string, string>[] = [];
  const links: Record<string, string>[] = [];
  let title = '';
  for (const match of head.matchAll(TAG)) {
    const tag = match[1] ?? '';
    const a = attrs(match[2] ?? '');
    let key = '';
    if (tag === 'title') {
      key = 'title';
      title = /<title[^>]*>([\s\S]*?)<\/title>/.exec(head.slice(match.index))?.[1] ?? '';
    } else if (tag === 'meta') {
      metas.push(a);
      if (a.name !== undefined) key = `meta:name=${a.name}`;
      else if (a.property !== undefined) key = `meta:property=${a.property}`;
    } else if (tag === 'link') {
      links.push(a);
      const rel = a.rel ?? '';
      if (rel === 'alternate' && a.hreflang !== undefined) key = `link:alternate=${a.hreflang}`;
      else if (rel === 'canonical' || rel === 'manifest' || rel === 'apple-touch-icon') key = `link:${rel}`;
    }
    if (key !== '' && !REPEATABLE.has(key)) counts.set(key, (counts.get(key) ?? 0) + 1);
  }
  for (const [key, count] of counts) if (count > 1) fail(`duplicate head tag ${key} (x${count})`);

  if (title.trim() === '') fail('missing or empty <title>');
  const robots = metas.find((m) => m.name === 'robots')?.content ?? '';
  const noindex = /noindex/i.test(robots);
  if (expected.seoIndexable && expected.indexable && noindex) fail(`indexable page has a noindex robots meta ("${robots}")`);
  if (!expected.seoIndexable && !noindex) fail('staging build page is missing noindex');
  if (!expected.indexable && !noindex) fail('private/empty page is missing noindex');

  if (expected.path !== undefined) {
    const description = metas.find((m) => m.name === 'description')?.content ?? '';
    if (description.trim() === '') fail('missing meta description');
    const base = `${expected.origin}/${expected.language}${expected.path}`;
    const canonical = links.find((l) => l.rel === 'canonical')?.href;
    if (canonical !== base) fail(`canonical is "${canonical ?? ''}", expected "${base}"`);
    if (expected.alternates !== undefined) {
      const found = new Map(links.filter((l) => l.rel === 'alternate' && l.hreflang !== undefined).map((l) => [l.hreflang ?? '', l.href ?? '']));
      for (const [hreflang, href] of Object.entries(expected.alternates)) {
        if (found.get(hreflang) !== href) fail(`hreflang "${hreflang}" is "${found.get(hreflang) ?? ''}", expected "${href}"`);
      }
      for (const hreflang of found.keys()) if (!(hreflang in expected.alternates)) fail(`unexpected hreflang "${hreflang}"`);
    } else {
      for (const language of SEO_LANGUAGES) {
        const href = links.find((l) => l.rel === 'alternate' && l.hreflang === language)?.href;
        if (href !== `${expected.origin}/${language}${expected.path}`) fail(`hreflang "${language}" is "${href ?? ''}"`);
      }
      if (!links.some((l) => l.rel === 'alternate' && l.hreflang === 'x-default')) fail('missing hreflang x-default');
    }
    for (const property of ['og:title', 'og:description', 'og:url', 'og:image']) {
      if (!metas.some((m) => m.property === property && (m.content ?? '') !== '')) fail(`missing ${property}`);
    }
  }

  for (const block of head.matchAll(/<script [^>]*type="application\/ld\+json"[^>]*>([\s\S]*?)<\/script>/g)) {
    try {
      JSON.parse(block[1] ?? '');
    } catch {
      fail('JSON-LD is not valid JSON');
    }
  }
  if (/<body[\s\S]*<script [^>]*type="application\/ld\+json"/.test(html.slice(html.indexOf('</head>')))) {
    fail('JSON-LD left in the body (it belongs in the head)');
  }

  const root = /<div id="root"[^>]*>([\s\S]*?)<\/div>\s*(?:<script|<\/body>)/.exec(html)?.[1] ?? '';
  if (!/<h1[\s>]/.test(root)) fail('the body has no <h1> (real content is missing)');

  if (expected.css !== undefined) {
    const missing = new Set<string>();
    for (const match of root.matchAll(/\bclass="([^"]*)"/g)) {
      for (const token of (match[1] ?? '').split(/\s+/)) {
        if (token !== '' && !expected.css.includes(token)) missing.add(token);
      }
    }
    if (missing.size > 0) fail(`classes with no linked CSS (stylesheet missing?): ${[...missing].slice(0, 5).join(', ')}`);
  }
  return problems;
}

export interface BlogPageExpectation {
  /** Label for messages, e.g. "en/blog/best-before-vs-use-by.html". */
  label: string;
  kind: 'index' | 'post';
  /** A draft: noindex, no hreflang, and nothing links to it. */
  draft: boolean;
  /** The article's hero file exists (then og:image is that file; otherwise it is the site default, never a placeholder). */
  imageSrc: string | null;
  hasFaq: boolean;
  /** Site paths (`/en/blog/slug`) of every published article: an internal blog link on a page must point at one of them. */
  publishedPaths: ReadonlySet<string>;
}

const OG_DEFAULT = '/images/og-default.png';

/** Extra build checks for the blog pages (on top of `validatePage`): images, links, structured data and the draft rules. */
export function validateBlogPage(html: string, expected: BlogPageExpectation): string[] {
  const problems: string[] = [];
  const fail = (message: string): number => problems.push(`${expected.label}: ${message}`);
  const root = /<div id="root"[^>]*>([\s\S]*?)<\/div>\s*(?:<script|<\/body>)/.exec(html)?.[1] ?? '';
  const head = /<head>([\s\S]*?)<\/head>/.exec(html)?.[1] ?? '';

  for (const match of root.matchAll(/<img\b([^>]*)>/g)) {
    const a = attrs(match[1] ?? '');
    if (a.width === undefined || a.height === undefined) fail(`an <img> has no width and height (${a.src ?? '?'})`);
    if (a.alt === undefined) fail(`an <img> has no alt (${a.src ?? '?'})`);
  }
  for (const match of root.matchAll(/<a\b([^>]*)>/g)) {
    const a = attrs(match[1] ?? '');
    if (/^https?:\/\//i.test(a.href ?? '') && !/\bnoopener\b/.test(a.rel ?? '')) fail(`external link without rel="noopener": ${a.href ?? ''}`);
    const target = /^(\/(?:bg|en|fi)\/blog\/[^/?#]+)/.exec(a.href ?? '')?.[1];
    if (target !== undefined && !expected.draft && !expected.publishedPaths.has(target)) {
      fail(`links to ${target}, which is not a published article (a draft or a missing one)`);
    }
  }

  const types = [...head.matchAll(/<script [^>]*type="application\/ld\+json"[^>]*>([\s\S]*?)<\/script>/g)].flatMap((m) => {
    try {
      const data = JSON.parse(m[1] ?? '') as { '@type'?: string };
      return data['@type'] === undefined ? [] : [data['@type']];
    } catch {
      return [];
    }
  });
  if (expected.kind === 'post') {
    if (!types.includes('BlogPosting')) fail('missing BlogPosting JSON-LD');
    if (!types.includes('BreadcrumbList')) fail('missing BreadcrumbList JSON-LD');
    if (expected.hasFaq !== types.includes('FAQPage')) fail(expected.hasFaq ? 'missing FAQPage JSON-LD' : 'FAQPage JSON-LD without a FAQ');
    const og = /<meta [^>]*property="og:image"[^>]*content="([^"]*)"/.exec(head)?.[1] ?? '';
    if (expected.imageSrc === null ? !og.endsWith(OG_DEFAULT) : !og.endsWith(expected.imageSrc)) fail(`og:image is "${og}"`);
    if (!/<h1[\s>]/.test(root)) fail('no <h1>');
  } else if (!types.includes('CollectionPage')) {
    fail('missing CollectionPage JSON-LD');
  }
  return problems;
}
