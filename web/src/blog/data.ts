import { authors, loaders, posts as published } from 'virtual:blog';
import type { Language } from '../i18n/languages';
import type { BlogAuthor, BlogPostData, BlogPostMeta } from './types';

/** Articles per page of the blog index. */
export const BLOG_PAGE_SIZE = 12;
/** Related articles under a post. */
export const RELATED_COUNT = 3;

const newestFirst = (a: BlogPostMeta, b: BlogPostMeta): number => b.date.localeCompare(a.date) || a.slug.localeCompare(b.slug);

/** Published articles in one language. Drafts are never in this list (they are not listed, linked or in the sitemap). */
export function postsIn(lang: Language): BlogPostMeta[] {
  return published.filter((post) => post.lang === lang).toSorted(newestFirst);
}

export interface BlogListing {
  /** Main (pillar) articles, newest first: shown at the top of page 1. */
  featured: BlogPostMeta[];
  /** The other articles of this page. */
  items: BlogPostMeta[];
  page: number;
  totalPages: number;
  /** Count of the paged articles (not the main ones). */
  totalItems: number;
}

/** Main articles first, then the rest newest first, `BLOG_PAGE_SIZE` per page. Pages past the end give null. */
export function listing(lang: Language, page: number): BlogListing | null {
  const all = postsIn(lang);
  const featured = all.filter((post) => post.pillar);
  const rest = all.filter((post) => !post.pillar);
  const totalPages = Math.max(1, Math.ceil(rest.length / BLOG_PAGE_SIZE));
  if (page < 1 || page > totalPages) return null;
  const from = (page - 1) * BLOG_PAGE_SIZE;
  return { featured: page === 1 ? featured : [], items: rest.slice(from, from + BLOG_PAGE_SIZE), page, totalPages, totalItems: rest.length };
}

/** The languages a published article exists in, each with its own slug (the hreflang set). */
export function publishedVersions(id: string): { lang: Language; slug: string }[] {
  return published.filter((post) => post.id === id).map((post) => ({ lang: post.lang, slug: post.slug }));
}

/** Up to `RELATED_COUNT` published articles of the same language: the same group first, then shared tags, then the newest. */
export function relatedPosts(post: BlogPostMeta): BlogPostMeta[] {
  const group = post.pillar ? post.id : post.pillarId;
  const score = (other: BlogPostMeta): number => {
    let points = 0;
    if (group !== null && (other.pillarId === group || other.id === group)) points += 10;
    if (post.pillarId !== null && other.pillar && other.id === post.pillarId) points += 5;
    points += other.tags.filter((tag) => post.tags.includes(tag)).length;
    return points;
  };
  return postsIn(post.lang)
    .filter((other) => other.id !== post.id)
    .map((other) => ({ other, points: score(other) }))
    .toSorted((a, b) => b.points - a.points || newestFirst(a.other, b.other))
    .slice(0, RELATED_COUNT)
    .map((entry) => entry.other);
}

export function authorOf(id: string): BlogAuthor | undefined {
  return authors[id];
}

/** The meta of one published article. */
export function findPublished(lang: Language, slug: string): BlogPostMeta | undefined {
  return published.find((post) => post.lang === lang && post.slug === slug);
}

/** Loads one article in full (drafts too: they are reachable by URL). Null for an unknown slug. */
export async function loadPost(lang: Language, slug: string): Promise<BlogPostData | null> {
  const load = (loaders as Record<string, (typeof loaders)[string] | undefined>)[`${lang}/${slug}`];
  return load ? (await load()).default : null;
}
