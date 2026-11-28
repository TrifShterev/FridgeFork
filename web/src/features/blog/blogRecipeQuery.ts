import { getGetRecipeQueryKey } from '../../api/generated/endpoints/recipes/recipes';
import type { Language } from '../../i18n/languages';

/** Query key of one recipe card on a blog article. The prerender seeds it (a build-time snapshot) under exactly this key. */
export function blogRecipeQueryKey(slug: string, lang: Language): readonly unknown[] {
  return [...getGetRecipeQueryKey(encodeURIComponent(slug)), lang, 'blog'];
}
