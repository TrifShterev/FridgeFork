import type { Language } from '../i18n/languages';
import { DEFAULT_OG_IMAGE, OG_LOCALE, SEO_DEFAULT_LANGUAGE, SEO_INDEXABLE, SEO_LANGUAGES, SITE_NAME, SITE_ORIGIN } from './siteConfig';

export interface Alternate {
  /** BCP 47 language tag, or "x-default". */
  hreflang: string;
  href: string;
}

/** Documented size of the blog share image (`ogImage`). */
export const OG_IMAGE_SIZE = { width: 1200, height: 630 } as const;

/** Normalises a route path: leading slash, no trailing slash; "/" becomes "". */
export function normalizePath(path: string): string {
  const withSlash = path.startsWith('/') ? path : `/${path}`;
  return withSlash.replace(/\/+$/, '');
}

/** Absolute URL of a language-prefixed page, with no trailing slash. `path` is the route without the language prefix. */
export function buildPageUrl(language: Language, path: string): string {
  return `${SITE_ORIGIN}/${language}${normalizePath(path)}`;
}

/** Makes a site-relative image path absolute. */
export function absoluteUrl(pathOrUrl: string): string {
  if (/^https?:\/\//i.test(pathOrUrl)) return pathOrUrl;
  return `${SITE_ORIGIN}${pathOrUrl.startsWith('/') ? '' : '/'}${pathOrUrl}`;
}

/** hreflang alternates: one per language that has this page (self included), plus x-default pointing at the default language. */
export function buildAlternates(path: string, languages: readonly Language[] = SEO_LANGUAGES): Alternate[] {
  const alternates: Alternate[] = languages.map((language) => ({ hreflang: language, href: buildPageUrl(language, path) }));
  const fallback = languages.includes(SEO_DEFAULT_LANGUAGE) ? SEO_DEFAULT_LANGUAGE : languages[0];
  if (fallback !== undefined) alternates.push({ hreflang: 'x-default', href: buildPageUrl(fallback, path) });
  return alternates;
}

export interface PageMetaInput {
  /** Page title without the brand. Empty: the title is the brand alone. */
  title: string;
  description: string;
  /** Route path without the language prefix, e.g. '/about' ('' or '/' for the home page). */
  path: string;
  language: Language;
  /** Languages this page exists in (default: all). */
  languages?: readonly Language[];
  /** A complete document title, brand included (the blog's seoTitle). Without it the title is `{title} · FridgeFork`. */
  fullTitle?: string;
  /** hreflang alternates when the languages do not share one path (the blog: every language has its own slug). Empty: none. */
  alternates?: readonly Alternate[];
  /** Image path or URL for Open Graph and Twitter. */
  image?: string;
  imageAlt?: string;
  /** Pixel size of `image` for og:image:width/height (the blog's 1200x630 share image). */
  imageSize?: { width: number; height: number };
  /** og:type. Default "website". */
  type?: 'website' | 'article';
  /** Forces noindex for this page (private, empty or thin pages). */
  noindex?: boolean;
}

export interface PageMetaResult {
  title: string;
  description: string;
  canonical: string;
  alternates: Alternate[];
  robots: string;
  og: {
    title: string;
    description: string;
    url: string;
    type: string;
    siteName: string;
    locale: string;
    localeAlternates: string[];
    image: string;
    imageAlt?: string;
    imageSize?: { width: number; height: number };
  };
  twitter: { card: 'summary_large_image'; title: string; description: string; image: string };
}

/** Pure builder behind SeoHead. */
export function buildPageMeta(input: PageMetaInput): PageMetaResult {
  const languages = input.languages ?? SEO_LANGUAGES;
  const title = input.fullTitle ?? (input.title ? `${input.title} · ${SITE_NAME}` : SITE_NAME);
  const canonical = buildPageUrl(input.language, input.path);
  const image = absoluteUrl(input.image ?? DEFAULT_OG_IMAGE);
  const indexable = SEO_INDEXABLE && input.noindex !== true;
  return {
    title,
    description: input.description,
    canonical,
    alternates: input.alternates ? [...input.alternates] : buildAlternates(input.path, languages),
    robots: indexable ? 'index,follow,max-image-preview:large' : 'noindex,nofollow',
    og: {
      title,
      description: input.description,
      url: canonical,
      type: input.type ?? 'website',
      siteName: SITE_NAME,
      locale: OG_LOCALE[input.language],
      localeAlternates: languages.filter((language) => language !== input.language).map((language) => OG_LOCALE[language]),
      image,
      imageAlt: input.imageAlt,
      imageSize: input.imageSize,
    },
    twitter: { card: 'summary_large_image', title, description: input.description, image },
  };
}
