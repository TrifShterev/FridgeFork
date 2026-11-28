import { links } from 'virtual:blog/links';
import { teasers } from 'virtual:blog/teasers';
import { switchLanguageInPath, type Language } from '../i18n/languages';
import { paths } from '../app/paths';
import type { BlogArticleId } from './articles';
import type { BlogPostMeta } from './types';

/**
 * The path of a published article in `lang`, or null. A link to an article is shown only in a language where that
 * article exists and is published (not a draft): there is no fallback to another language, the link is simply hidden.
 */
export function blogArticlePath(lang: Language, id: BlogArticleId): string | null {
  const slug = (links as Record<string, Partial<Record<Language, string>> | undefined>)[id]?.[lang];
  return slug === undefined ? null : paths.blogPost(lang, slug);
}

const BLOG_ARTICLE_PATH = /^\/(bg|en|fi)\/blog\/([^/]+)\/?$/;
const BLOG_INDEX_PATH = /^\/(bg|en|fi)\/blog(?:\/page\/\d+)?\/?$/;

/**
 * Where the language switcher goes from `pathname`. Every page keeps its path and query (`/en/recipes/x` to `/fi/recipes/x`), except
 * the blog: each language version of an article has its own slug, so it goes to the sibling article when it exists and is published,
 * and to the blog index of that language when it does not (a draft, or an article that is only written in one language).
 * The blog index drops the page number (`/blog/page/2`), since the other language may have fewer pages.
 */
export function switchLanguageHref(pathname: string, search: string, hash: string, to: Language): string {
  const article = BLOG_ARTICLE_PATH.exec(pathname);
  if (article !== null) {
    const from = article[1] as Language;
    const slug = decodeURIComponent(article[2] ?? '');
    const id = Object.entries(links as Record<string, Partial<Record<Language, string>>>).find(([, versions]) => versions[from] === slug)?.[0];
    const target = id === undefined ? undefined : (links as Record<string, Partial<Record<Language, string>>>)[id]?.[to];
    return target === undefined ? paths.blog(to) : `${paths.blogPost(to, target)}${hash}`;
  }
  if (BLOG_INDEX_PATH.test(pathname)) return `${paths.blog(to)}${hash}`;
  return `${switchLanguageInPath(pathname, to)}${search}${hash}`;
}

/** The card data of a published article that cards outside the blog show (see BLOG_TEASER_IDS), or undefined. */
export function blogTeaser(lang: Language, id: BlogArticleId): BlogPostMeta | undefined {
  return teasers.find((post) => post.id === id && post.lang === lang);
}
