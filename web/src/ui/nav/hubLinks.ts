import { paths } from '../../app/paths';
import type { Language } from '../../i18n/languages';
import { useRecipeFacets } from '../../lib/useRecipeFacets';

/**
 * Used for the course link until the facets arrive (or when they fail): the main-course hub always exists. There is no safe
 * cuisine to guess (a cuisine may have no indexable recipe, and an empty hub is a 404), so the cuisine link never falls back to a
 * course page: without facets it points at the recipes page. The prerender and the edge Functions seed the facets, so crawlers
 * see real hub links.
 */
const FALLBACK_COURSE = 'main';

export interface HubLinks {
  /** The largest cuisine hub (most recipes first, from GET /recipes/facets); the recipes page while the facets are unknown. */
  cuisine: string;
  /** The first course hub (course order: starter, main, dessert, ...). */
  course: string;
}

/** Targets of the "Recipes by cuisine" and "Recipes by course" links in the public header and footer, from the real facets. */
export function useHubLinks(lang: Language): HubLinks {
  const facets = useRecipeFacets(lang);
  const cuisine = facets?.cuisines[0]?.cuisine;
  const course = facets?.courses.find((entry) => entry.course === 'main')?.course ?? facets?.courses[0]?.course ?? FALLBACK_COURSE;
  return {
    cuisine: cuisine === undefined ? paths.recipes(lang) : paths.cuisineHub(lang, cuisine),
    course: paths.courseHub(lang, course),
  };
}
