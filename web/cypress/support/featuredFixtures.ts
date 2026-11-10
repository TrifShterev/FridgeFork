// Stubs for GET /api/v1/recipes/featured (the landing page's random dishes). Owner: qa-test.
// The landing page asks for three cards in the request language (Accept-Language). A spec answers with the cards below
// (their photos are stubbed by recipePhotos.ts), or with one of the failures the page must hide the section for.
import { POTATO_EGG_RECIPE } from './e2eData';
import { LANGS, type Lang } from './i18n';

/** The request the landing page makes (the query string is not matched: `count` is the page's own choice). */
export const FEATURED_REQUEST = { method: 'GET', pathname: '/api/v1/recipes/featured' } as const;

/** The stub media key of one card: 32 lower-case hex, so the API's photo rule accepts it. */
function cardKey(index: number): string {
  return String(index + 1).repeat(32);
}

export interface FeaturedCardFixture {
  recipeId: string;
  slug: string;
  titles: Record<Lang, string>;
}

/** The first card: the seeded recipe of the E2E database, so a click on it opens a real recipe page. */
export const FIRST_CARD: FeaturedCardFixture = {
  recipeId: '00000000-0000-0000-0000-0000000000a1',
  slug: POTATO_EGG_RECIPE.slug,
  titles: POTATO_EGG_RECIPE.titles,
};

/** Three cards: the first is the seeded recipe (see FIRST_CARD); the other two are stubs with no recipe page behind them. */
export const FEATURED_CARDS: readonly FeaturedCardFixture[] = [
  FIRST_CARD,
  {
    recipeId: '00000000-0000-0000-0000-0000000000a2',
    slug: 'featured-stub-two',
    titles: { bg: 'Супа две', en: 'Stub soup two', fi: 'Keitto kaksi' },
  },
  {
    recipeId: '00000000-0000-0000-0000-0000000000a3',
    slug: 'featured-stub-three',
    titles: { bg: 'Баница три', en: 'Stub pie three', fi: 'Piirakka kolme' },
  },
];

/** The media path the API returns as `imageUrl` for card `index` (matched by recipePhotos.ts's stub). */
export function cardImagePath(index: number): string {
  return `/api/v1/media/recipes/${cardKey(index)}.webp`;
}

/** The three cards as the API answers them, in `lang`. */
export function featuredBody(lang: Lang) {
  return {
    items: FEATURED_CARDS.map((card, index) => ({
      recipeId: card.recipeId,
      slug: card.slug,
      title: card.titles[lang],
      language: lang,
      origin: 'catalogue',
      course: 'main',
      cuisine: 'bulgarian',
      minutes: 30,
      difficulty: 'easy',
      coverage: 0,
      requiredCount: 3,
      matchedCount: 0,
      usedProductIds: [],
      missing: [],
      imageUrl: cardImagePath(index),
    })),
  };
}

/** The language a request asks for in its Accept-Language header (default English). */
export function requestLanguage(header: string | string[] | undefined): Lang {
  const value = Array.isArray(header) ? header[0] : header;
  const match = /^\s*(bg|en|fi)\b/i.exec(value ?? '');
  const lang = match?.[1]?.toLowerCase();
  return LANGS.find((candidate) => candidate === lang) ?? 'en';
}

/** Answers every featured request with the three cards in the language the request asks for. */
export function stubFeatured(alias = 'featured'): void {
  cy.intercept(FEATURED_REQUEST, (req) => {
    req.reply({ statusCode: 200, body: featuredBody(requestLanguage(req.headers['accept-language'])) });
  }).as(alias);
}

/**
 * Answers every featured request only after `gate` resolves, so a spec can assert the loading state and then release it
 * (no timers). The reply is the cards in the request language.
 */
export function stubFeaturedGated(gate: Promise<void>, alias = 'featured'): void {
  cy.intercept(FEATURED_REQUEST, async (req) => {
    await gate;
    req.reply({ statusCode: 200, body: featuredBody(requestLanguage(req.headers['accept-language'])) });
  }).as(alias);
}

/** The failures the landing page must hide its dishes section for. */
export type FeaturedFailure = 'prelaunch-403' | 'not-ready-503' | 'network' | 'empty-list';

export const FEATURED_FAILURES: readonly FeaturedFailure[] = ['prelaunch-403', 'not-ready-503', 'network', 'empty-list'];

/** Answers every featured request with `failure` (see FeaturedFailure). */
export function stubFeaturedFailure(failure: FeaturedFailure, alias = 'featured'): void {
  const reply = {
    'prelaunch-403': { statusCode: 403, headers: { 'content-type': 'application/problem+json' }, body: { type: 'https://fridgefork.app/problems/prelaunch', title: 'Coming soon', status: 403 } },
    'not-ready-503': { statusCode: 503, headers: { 'content-type': 'application/problem+json' }, body: { type: 'https://fridgefork.app/problems/catalogue-not-ready', title: 'Catalogue not ready', status: 503 } },
    network: { forceNetworkError: true },
    'empty-list': { statusCode: 200, body: { items: [] } },
  } as const;
  cy.intercept(FEATURED_REQUEST, reply[failure]).as(alias);
}
