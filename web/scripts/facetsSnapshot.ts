// Build-time snapshot of GET /recipes/facets (the cuisine and course hubs with their counts), one per language, so the prerendered
// pages carry real hub links in the header, footer and landing page instead of links that only appear once the browser has loaded
// the data. Read from the API when FRIDGEFORK_API_URL is set; without it, or when the API does not answer, the language is simply
// left out (a warning is logged) and the pages link the recipes page until the browser loads the facets.
// Hand-written fetch on purpose: a Node build script, outside the app (same exception as scripts/blogRecipeSnapshot.ts).
const TIMEOUT_MS = 15000;

type Language = 'bg' | 'en' | 'fi';

export interface FacetsSnapshot {
  /** The facets response per language that answered. */
  byLanguage: Map<Language, unknown>;
}

async function readFacets(origin: string, lang: Language): Promise<unknown> {
  try {
    const response = await fetch(`${origin}/api/v1/recipes/facets`, {
      headers: { Accept: 'application/json', 'Accept-Language': lang },
      signal: AbortSignal.timeout(TIMEOUT_MS),
    });
    if (!response.ok) return undefined;
    const body = (await response.json()) as { cuisines?: unknown; courses?: unknown };
    return Array.isArray(body.cuisines) && Array.isArray(body.courses) ? body : undefined;
  } catch {
    return undefined;
  }
}

export async function snapshotFacets(languages: readonly Language[], apiOrigin: string | undefined): Promise<FacetsSnapshot> {
  const byLanguage = new Map<Language, unknown>();
  const origin = (apiOrigin ?? '').trim().replace(/\/+$/, '');
  if (origin === '') {
    console.warn('Hub links are not in the prerendered HTML: FRIDGEFORK_API_URL is not set (the browser loads the facets as before).');
    return { byLanguage };
  }
  const results = await Promise.all(languages.map(async (language) => ({ language, data: await readFacets(origin, language) })));
  for (const { language, data } of results) {
    if (data === undefined) console.warn(`Hub links for ${language} are not in the prerendered HTML: GET /recipes/facets did not answer.`);
    else byLanguage.set(language, data);
  }
  return { byLanguage };
}
