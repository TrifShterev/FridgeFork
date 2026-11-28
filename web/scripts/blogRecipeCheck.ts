// Build gate for the recipes a blog article links (front-matter `recipes[]` and body links to /{lang}/recipes/{slug}):
// each must be indexable, which is exactly "listed in the API's sitemap feed" (GET /api/v1/recipes/sitemap-feed never returns
// gotvach.bg, unlisted, hidden or deleted recipes), and shown in the language of the article. This is also the rule that keeps
// gotvach.bg recipes out of the blog: the one article with `allowNonIndexableRecipes: true` (E3-BG, owner exception of
// 2026-11-19) is skipped, every other article that links a recipe outside the feed fails the build.
//
// The build may not reach the API (a build machine without it, a closed pre-launch API). Then:
//   - nothing to check (no non-draft article links a recipe): passes, no request is made;
//   - FRIDGEFORK_API_URL is not set / unreachable: a warning, unless BLOG_REQUIRE_API=1 (set it in CI and in the launch build),
//     which turns it into a failure.
// Hand-written fetch on purpose: this is a Node build script, outside the app (the Orval client needs the browser's token store).
import type { BlogPostSource } from '../src/blog/types.ts';

const PAGE_SIZE = 5000;
const TIMEOUT_MS = 15000;
const BODY_RECIPE_LINK = /\/(bg|en|fi)\/recipes\/([^/)#?\s]+)(?=[)#?\s]|$)/g;

interface FeedItem {
  slug: string;
  languages: string[];
}
interface FeedPage {
  items: FeedItem[];
  totalCount: number;
}

export interface RecipeReference {
  post: BlogPostSource;
  slug: string;
  where: 'recipes' | 'body';
}

/** Every recipe slug a published article links, from the front-matter list and from body links. */
export function recipeReferences(posts: readonly BlogPostSource[]): RecipeReference[] {
  const found: RecipeReference[] = [];
  for (const post of posts) {
    if (post.draft) continue;
    for (const slug of post.recipes) found.push({ post, slug, where: 'recipes' });
    for (const match of post.body.matchAll(BODY_RECIPE_LINK)) {
      const slug = match[2];
      if (slug !== undefined) found.push({ post, slug: decodeURIComponent(slug), where: 'body' });
    }
  }
  return found;
}

async function readFeed(origin: string): Promise<Map<string, ReadonlySet<string>>> {
  const feed = new Map<string, ReadonlySet<string>>();
  for (let page = 1; ; page += 1) {
    const response = await fetch(`${origin}/api/v1/recipes/sitemap-feed?page=${String(page)}&pageSize=${String(PAGE_SIZE)}`, {
      signal: AbortSignal.timeout(TIMEOUT_MS),
    });
    if (!response.ok) throw new Error(`the sitemap feed answered ${String(response.status)}`);
    const data = (await response.json()) as FeedPage;
    for (const item of data.items) feed.set(item.slug, new Set(item.languages));
    if (page * PAGE_SIZE >= data.totalCount || data.items.length === 0) return feed;
  }
}

export interface RecipeCheckOptions {
  /** API origin (FRIDGEFORK_API_URL), or undefined when the build has none. */
  apiOrigin: string | undefined;
  /** Fail (instead of warn) when the API cannot be reached. */
  required: boolean;
}

/** Returns the problems found (an empty list passes). Warnings go to the console. */
export async function checkBlogRecipes(posts: readonly BlogPostSource[], options: RecipeCheckOptions): Promise<string[]> {
  const references = recipeReferences(posts).filter((reference) => !reference.post.allowNonIndexableRecipes);
  if (references.length === 0) return [];

  const skip = (reason: string): string[] => {
    const message = `Blog recipe check skipped: ${reason}. ${String(references.length)} recipe link(s) were not verified as indexable (set FRIDGEFORK_API_URL and BLOG_REQUIRE_API=1 to enforce).`;
    if (options.required) return [message];
    console.warn(message);
    return [];
  };
  if (options.apiOrigin === undefined || options.apiOrigin === '') return skip('FRIDGEFORK_API_URL is not set');

  let feed: Map<string, ReadonlySet<string>>;
  try {
    feed = await readFeed(options.apiOrigin.replace(/\/+$/, ''));
  } catch (error) {
    return skip(`the API is not reachable (${error instanceof Error ? error.message : 'unknown error'})`);
  }

  const problems: string[] = [];
  for (const { post, slug, where } of references) {
    const languages = feed.get(slug);
    const label = `content/blog/${post.lang}/${post.slug}.md`;
    if (languages === undefined) {
      problems.push(`${label}: recipe "${slug}" (${where}) is not indexable (not in the sitemap feed; a gotvach.bg, unlisted or unknown recipe). Only an article with allowNonIndexableRecipes may link it`);
    } else if (!languages.has(post.lang)) {
      problems.push(`${label}: recipe "${slug}" (${where}) is not shown in "${post.lang}" (it exists in ${[...languages].join(', ')})`);
    }
  }
  return problems;
}
