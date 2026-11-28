import { getBrowseRecipesQueryKey } from '../../api/generated/endpoints/recipes/recipes';
import type { BrowseRecipesParams } from '../../api/generated/model/browseRecipesParams';
import type { Language } from '../../i18n/languages';
import { HUB_PAGE_SIZE, type HubKind } from './hubSeo';

/** The `browse` parameters of one hub page. `code` must already be validated (see `HubPage`). */
export function hubBrowseParams(kind: HubKind, code: string, page: number): BrowseRecipesParams {
  return { ...(kind === 'cuisine' ? { cuisine: code } : { course: code as BrowseRecipesParams['course'] }), page, pageSize: HUB_PAGE_SIZE };
}

/** The query key of one hub page (shared with the edge Function that seeds it). */
export function hubQueryKey(params: BrowseRecipesParams | undefined, lang: Language) {
  return [...getBrowseRecipesQueryKey(params), lang] as const;
}

/**
 * Key of the (seed-only, never fetched) list of languages this hub page exists in. Hub sizes differ per language, so page
 * N may exist in one language and not in another; the Function works that out and seeds it, and the page uses it for the
 * hreflang alternates. Without the seed (client-side navigation) every language is listed.
 */
export function hubLanguagesKey(kind: HubKind, code: string, page: number) {
  return ['ff:hub-languages', kind, code, page] as const;
}
