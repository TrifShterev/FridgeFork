import { getGetRecipeQueryKey } from '../../api/generated/endpoints/recipes/recipes';
import type { GetRecipeParams } from '../../api/generated/model/getRecipeParams';
import type { Language } from '../../i18n/languages';

/**
 * The query key of the recipe page. The language is part of the key (it is sent as Accept-Language) and so is whether
 * the viewer is signed in (a signed-in response carries `isMine` and the viewer's rating). The edge Function seeds the
 * key of a guest, so the SPA and the Function must build it in one place.
 */
export function recipeQueryKey(slug: string, params: GetRecipeParams | undefined, lang: Language, signedIn: boolean) {
  return [...getGetRecipeQueryKey(encodeURIComponent(slug), params), lang, signedIn] as const;
}
