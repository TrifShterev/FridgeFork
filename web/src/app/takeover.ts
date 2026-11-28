import { isLanguage } from '../i18n/languages';
import { preloadLanding } from '../features/home/landingLoader';
import { router } from './router';

/** The server wrote this attribute on `#root`: the page is already on screen as static HTML. */
const ROOT_ATTR = 'data-ff-prerendered';
/** Marks every head tag and helper element the server wrote (see src/prerender). */
const SERVER_TAGS = '[data-ff-prerender]';
/** Past this the app mounts anyway: a slow chunk must not keep the static page dead. */
const MAX_WAIT_MS = 8000;

export function isPrerendered(container: HTMLElement): boolean {
  return container.hasAttribute(ROOT_ATTR);
}

async function routerReady(): Promise<void> {
  await new Promise<void>((resolve) => {
    const stop = router.subscribe((state) => {
      if (state.initialized) {
        stop();
        resolve();
      }
    });
    if (router.state.initialized) {
      stop();
      resolve();
    }
  });
}

/**
 * Waits until the first route (language bundle, page chunk, landing chunk) is ready, so that the first React render
 * already has the page and replaces the prerendered markup in one step, with no skeleton in between.
 */
export async function waitForFirstRoute(): Promise<void> {
  const segments = window.location.pathname.split('/').filter((segment) => segment !== '');
  const isHome = segments.length === 1 && isLanguage(segments[0]);
  const work = Promise.all([routerReady(), isHome ? preloadLanding() : Promise.resolve()]);
  await Promise.race([work, new Promise<void>((resolve) => window.setTimeout(resolve, MAX_WAIT_MS))]);
}

/**
 * Called from an effect of the first render: React has now put its own head tags and content in place, so the
 * server's copies go (the page's own SeoHead re-creates every tag, so none are left twice).
 */
export function dropServerTags(container: HTMLElement): void {
  document.querySelectorAll(SERVER_TAGS).forEach((element) => {
    element.remove();
  });
  container.removeAttribute(ROOT_ATTR);
  // The static page was inert (nothing to click or type into) until now; the live app takes the place.
  container.removeAttribute('inert');
  container.removeAttribute('data-ff-home');
}
