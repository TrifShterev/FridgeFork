import { paths } from '../../app/paths';
import type { Language } from '../../i18n/languages';
import { useRecipeFacets } from '../../lib/useRecipeFacets';

/**
 * Used until the facets arrive (or when they fail). Only a hub the facets confirmed is ever linked as a cuisine: there is no
 * safe cuisine to guess (a cuisine may have no indexable recipe, and an empty hub is a 404), so the cuisine link points at the
 * main-course hub until the facets say otherwise.
 */
const FALLBACK_COURSE = 'main';

export interface HubLinks {
  /** The largest cuisine hub (most recipes first, from GET /recipes/facets). */
  cuisine: string;
  /** The first course hub (course order: starter, main, dessert, ...). */
  course: string;
}

/** Targets of the "Recipes by cuisine" and "Recipes by course" links in the public header and footer, from the real facets. */
export function useHubLinks(lang: Language): HubLinks {
  const facets = useRecipeFacets(lang);
  const cuisine = facets?.cuisines[0]?.cuisine;
  const course = facets?.courses.find((entry) => entry.course === 'main')?.course ?? facets?.courses[0]?.course ?? FALLBACK_COURSE;
  const courseHref = paths.courseHub(lang, course);
  return { cuisine: cuisine === undefined ? courseHref : paths.cuisineHub(lang, cuisine), course: courseHref };
}
