import { paths } from '../../app/paths';
import type { Language } from '../../i18n/languages';
import { useRecipeFacets } from '../../lib/useRecipeFacets';

/** Used until the facets arrive (or when they fail): the biggest hubs of the catalogue. */
const FALLBACK_CUISINE = 'bulgarian';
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
  const cuisine = facets?.cuisines[0]?.cuisine ?? FALLBACK_CUISINE;
  const course = facets?.courses.find((entry) => entry.course === 'main')?.course ?? facets?.courses[0]?.course ?? FALLBACK_COURSE;
  return { cuisine: paths.cuisineHub(lang, cuisine), course: paths.courseHub(lang, course) };
}
