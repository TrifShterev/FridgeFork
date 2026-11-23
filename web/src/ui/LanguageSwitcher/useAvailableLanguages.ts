import { useQueryClient } from '@tanstack/react-query';
import { useCallback, useSyncExternalStore } from 'react';
import { getGetRecipeQueryKey } from '../../api/generated/endpoints/recipes/recipes';
import { isLanguage, LANGUAGES, type Language } from '../../i18n/languages';

const RECIPE_PATH = /^\/(?:bg|en|fi)\/recipes\/([^/]+)\/?$/;

/** The recipe slug in a `/{lang}/recipes/{slug}` path, in the form the recipe query keys use. */
function recipeSlug(pathname: string): string | undefined {
  const raw = RECIPE_PATH.exec(pathname)?.[1];
  if (raw === undefined) return undefined;
  try {
    return encodeURIComponent(decodeURIComponent(raw));
  } catch {
    return undefined;
  }
}

/**
 * The languages the current page exists in. Most pages exist in all three. A recipe page exists only in the languages of
 * `recipe.languages` (read from the recipe query in the cache: the page itself, or the edge Function's seed), so the switcher
 * never links a version that would be a 404. While the recipe is not loaded yet, every language is offered.
 * The current language is always included.
 */
export function useAvailableLanguages(pathname: string, current: Language): readonly Language[] {
  const client = useQueryClient();
  const slug = recipeSlug(pathname);
  const cache = client.getQueryCache();
  const read = (): string => {
    if (slug === undefined) return '';
    for (const query of cache.findAll({ queryKey: getGetRecipeQueryKey(slug) })) {
      const languages = (query.state.data as { languages?: unknown } | undefined)?.languages;
      if (Array.isArray(languages) && languages.length > 0) return languages.filter((entry): entry is string => typeof entry === 'string').join(',');
    }
    return '';
  };
  const subscribe = useCallback((notify: () => void) => cache.subscribe(notify), [cache]);
  const key = useSyncExternalStore(subscribe, read, read);
  if (key === '') return LANGUAGES;
  const known = new Set(key.split(',').filter(isLanguage));
  return LANGUAGES.filter((language) => language === current || known.has(language));
}
