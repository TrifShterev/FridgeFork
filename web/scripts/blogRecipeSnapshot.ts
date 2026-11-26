// Build-time snapshot of the recipe cards under blog articles, so the prerendered HTML contains the recipe links (and the E3-BG
// plain nofollow cards) instead of skeletons. Read from the API when FRIDGEFORK_API_URL is set; without it, or when a recipe
// does not answer, that card is simply left out of the snapshot and the browser loads it as before (a skeleton in the HTML).
// Hand-written fetch on purpose: a Node build script, outside the app (same exception as scripts/blogRecipeCheck.ts).
import type { BlogPostSource } from '../src/blog/types.ts';

const TIMEOUT_MS = 15000;

/** The fields the cards read: kept small because the data is also written into the page as the seed. */
const CARD_FIELDS = ['id', 'slug', 'title', 'course', 'minutes', 'imageUrl', 'diets', 'sourceUrl'] as const;

export interface SnapshotEntry {
  slug: string;
  lang: string;
  data: Record<string, unknown>;
}

export interface BlogRecipeSnapshot {
  /** Cards to seed, per article (`lang/slug` of the article). */
  byPost: Map<string, SnapshotEntry[]>;
  /** Recipes requested and recipes found. */
  requested: number;
  found: number;
}

async function readCard(origin: string, slug: string, lang: string): Promise<Record<string, unknown> | undefined> {
  try {
    const response = await fetch(`${origin}/api/v1/recipes/${encodeURIComponent(slug)}`, {
      headers: { Accept: 'application/json', 'Accept-Language': lang },
      signal: AbortSignal.timeout(TIMEOUT_MS),
    });
    if (!response.ok) return undefined;
    const full = (await response.json()) as Record<string, unknown>;
    return Object.fromEntries(CARD_FIELDS.filter((field) => field in full).map((field) => [field, full[field]]));
  } catch {
    return undefined;
  }
}

export async function snapshotBlogRecipes(posts: readonly BlogPostSource[], apiOrigin: string | undefined): Promise<BlogRecipeSnapshot> {
  const snapshot: BlogRecipeSnapshot = { byPost: new Map(), requested: 0, found: 0 };
  const origin = (apiOrigin ?? '').trim().replace(/\/+$/, '');
  const wanted = posts.filter((post) => post.recipes.length > 0);
  if (origin === '' || wanted.length === 0) return snapshot;
  const cache = new Map<string, Promise<Record<string, unknown> | undefined>>();
  for (const post of wanted) {
    const entries = await Promise.all(
      post.recipes.map(async (slug): Promise<SnapshotEntry | undefined> => {
        const key = `${post.lang}/${slug}`;
        let pending = cache.get(key);
        if (!pending) {
          pending = readCard(origin, slug, post.lang);
          cache.set(key, pending);
          snapshot.requested += 1;
        }
        const data = await pending;
        return data ? { slug, lang: post.lang, data } : undefined;
      }),
    );
    snapshot.byPost.set(`${post.lang}/${post.slug}`, entries.flatMap((entry) => (entry ? [entry] : [])));
  }
  for (const pending of cache.values()) if ((await pending) !== undefined) snapshot.found += 1;
  return snapshot;
}
