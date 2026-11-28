import type { ComponentType } from 'react';
import { stringsReady } from '../../i18n/i18n';

interface LandingModule {
  default: ComponentType;
}

let loaded: ComponentType | undefined;

/** Imports the landing page (once) and remembers it. */
async function importLanding(): Promise<LandingModule> {
  const component = (await import('../landing/LandingPage')).LandingPage;
  await stringsReady();
  loaded = component;
  return { default: component };
}

/**
 * The loader of the lazy landing page. Once the page has been loaded it answers with an already-settled thenable:
 * React.lazy then resolves in the same render, with no suspended frame (a native Promise always settles one tick later).
 * That matters for the prerender (renderToString does not wait) and for the takeover of the prerendered landing page.
 */
export function loadLanding(): Promise<LandingModule> {
  const component = loaded;
  if (component === undefined) return importLanding();
  const settled = {
    then(onFulfilled: (module: LandingModule) => void): void {
      onFulfilled({ default: component });
    },
  };
  // React.lazy only calls `.then(onFulfilled, onRejected)`; a full Promise is not needed.
  return settled as unknown as Promise<LandingModule>;
}

/** Loads the landing page early: the prerendered landing is replaced only after this, so nothing flashes in between. */
export async function preloadLanding(): Promise<void> {
  await importLanding();
}
