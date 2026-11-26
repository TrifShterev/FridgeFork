import type { RouteObject } from 'react-router';
import { stringsReady } from '../i18n/i18n';

/**
 * Makes every lazy route wait for the UI strings its chunk needs (the groups its modules use, see src/i18n/i18n.ts): the page
 * renders only when they are in i18next, so there is no missing-key flash, and the prerender and the edge render have them.
 */
export function withStrings(routes: RouteObject[]): RouteObject[] {
  return routes.map((route): RouteObject => {
    const load = route.lazy;
    const lazy =
      typeof load === 'function'
        ? async () => {
            const loaded = await load();
            await stringsReady();
            return loaded;
          }
        : load;
    const children = 'children' in route && route.children ? withStrings(route.children) : undefined;
    return { ...route, ...(lazy ? { lazy } : {}), ...(children ? { children } : {}) } as RouteObject;
  });
}
