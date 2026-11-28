import { LANGUAGES, type Language } from '../i18n/languages';
import { buildPageUrl, type Alternate } from '../seo/meta';
import { SEO_DEFAULT_LANGUAGE } from '../seo/siteConfig';
import { postsIn, publishedVersions } from './data';

/** The hreflang set of a published article: only the versions that exist and are not drafts, self included, plus x-default. */
export function blogPostAlternates(id: string): Alternate[] {
  const versions = publishedVersions(id).toSorted((a, b) => LANGUAGES.indexOf(a.lang) - LANGUAGES.indexOf(b.lang));
  const href = (version: { lang: Language; slug: string }): string => buildPageUrl(version.lang, `/blog/${encodeURIComponent(version.slug)}`);
  const alternates: Alternate[] = versions.map((version) => ({ hreflang: version.lang, href: href(version) }));
  const fallback = versions.find((version) => version.lang === SEO_DEFAULT_LANGUAGE) ?? versions[0];
  if (fallback) alternates.push({ hreflang: 'x-default', href: href(fallback) });
  return alternates;
}

/** Languages whose blog index has at least one published article (the others are noindex and have no hreflang). */
export function blogIndexLanguages(): Language[] {
  return LANGUAGES.filter((lang) => postsIn(lang).length > 0);
}

/** "2026-12-01" as a long date in the page language. Fixed to UTC so the server and the browser agree. */
export function formatBlogDate(iso: string, lang: Language): string {
  return new Intl.DateTimeFormat(lang, { dateStyle: 'long', timeZone: 'UTC' }).format(new Date(`${iso}T00:00:00Z`));
}
