import i18n from 'i18next';
import { initReactI18next } from 'react-i18next';
import { bulgarianDateStop } from './bulgarianDates';
import groupsConfig from './groups.json';
import { DEFAULT_LANGUAGE, LANGUAGES, isLanguage, type Language } from './languages';

// The strings are split into a small "core" (shell, navigation, shared UI) and per-feature groups (src/i18n/groups.json).
// Vite (scripts/i18nBundles.ts) emits one small chunk per language and group, so a page downloads its own language and
// only the groups its code mentions: every source file that uses a key of a group imports `virtual:i18n/group/<name>`,
// a module that starts loading the group when the chunk is evaluated. The route table (src/app/withStrings.ts) and the
// lazy components wait for `stringsReady()` before they render, so there is no missing-key flash on navigation, and the
// server render has the strings too. (Not a top-level await: it makes the bundler split the shared chunks into many files.)

type Bundle = Record<string, unknown>;

/** The names of the groups (everything but "core"): src/i18n/groups.json. */
const GROUPS = Object.keys(groupsConfig.groups);

// One loader per group and language, each giving the JSON text. `?raw&i18n=<group>` makes the Vite plugin (scripts/i18nBundles.ts)
// answer with only that group's strings; without the plugin (the component test dev server) the query is ignored and the whole
// file loads (it is `?raw`, so it works for any Vite setup), which also works.
// Keep this list in step with groups.json (`npm run lint` checks it).
const loaders: Record<string, Record<string, () => Promise<string>>> = {
  core: import.meta.glob<string>('./{bg,en,fi}.json', { query: '?raw&i18n=core', import: 'default' }),
  admin: import.meta.glob<string>('./{bg,en,fi}.json', { query: '?raw&i18n=admin', import: 'default' }),
  company: import.meta.glob<string>('./{bg,en,fi}.json', { query: '?raw&i18n=company', import: 'default' }),
  legal: import.meta.glob<string>('./{bg,en,fi}.json', { query: '?raw&i18n=legal', import: 'default' }),
  auth: import.meta.glob<string>('./{bg,en,fi}.json', { query: '?raw&i18n=auth', import: 'default' }),
  account: import.meta.glob<string>('./{bg,en,fi}.json', { query: '?raw&i18n=account', import: 'default' }),
  snap: import.meta.glob<string>('./{bg,en,fi}.json', { query: '?raw&i18n=snap', import: 'default' }),
  kitchen: import.meta.glob<string>('./{bg,en,fi}.json', { query: '?raw&i18n=kitchen', import: 'default' }),
  fridge: import.meta.glob<string>('./{bg,en,fi}.json', { query: '?raw&i18n=fridge', import: 'default' }),
  landing: import.meta.glob<string>('./{bg,en,fi}.json', { query: '?raw&i18n=landing', import: 'default' }),
  pro: import.meta.glob<string>('./{bg,en,fi}.json', { query: '?raw&i18n=pro', import: 'default' }),
  info: import.meta.glob<string>('./{bg,en,fi}.json', { query: '?raw&i18n=info', import: 'default' }),
  hub: import.meta.glob<string>('./{bg,en,fi}.json', { query: '?raw&i18n=hub', import: 'default' }),
  comments: import.meta.glob<string>('./{bg,en,fi}.json', { query: '?raw&i18n=comments', import: 'default' }),
  spin: import.meta.glob<string>('./{bg,en,fi}.json', { query: '?raw&i18n=spin', import: 'default' }),
  shop: import.meta.glob<string>('./{bg,en,fi}.json', { query: '?raw&i18n=shop', import: 'default' }),
};

const loading = new Map<string, Promise<void>>();
/** Group loads started by chunks that were evaluated; `stringsReady()` waits for them. */
const inflight = new Set<Promise<void>>();
/** Groups some loaded module has asked for. A language switch loads these for the new language. */
const wanted = new Set<string>();
/** The language being activated (set synchronously by the route loader), so a chunk that evaluates meanwhile loads that one. */
let target: Language | undefined;

void i18n.use(initReactI18next).use(bulgarianDateStop).init({
  resources: {},
  partialBundledLanguages: true,
  supportedLngs: [...LANGUAGES],
  // Key parity is enforced by `npm run lint`, so no fallback bundle is needed.
  fallbackLng: false,
  initAsync: false,
  postProcess: [bulgarianDateStop.name],
  interpolation: { escapeValue: false }, // React already escapes text.
  // A bundle added after the first render (a late chunk) re-renders the components that were waiting for it.
  react: { useSuspense: false, bindI18nStore: 'added' },
});

i18n.on('languageChanged', (lng) => {
  // No document while prerendering on the server.
  if (isLanguage(lng) && typeof document !== 'undefined') document.documentElement.lang = lng;
});

function loadBundle(lang: Language, group: string): Promise<void> {
  const key = `${lang}/${group}`;
  let pending = loading.get(key);
  if (!pending) {
    const loader = loaders[group]?.[`./${lang}.json`];
    if (!loader) throw new Error(`Unknown i18n group "${group}"`);
    pending = loader().then(
      (text) => {
        const strings = JSON.parse(text) as Bundle;
        i18n.addResourceBundle(lang, 'translation', strings, true, true);
        // No plugin: the file came whole, so every group is loaded already.
        if (group === 'core' && GROUPS.every((name) => name in strings)) for (const name of GROUPS) loading.set(`${lang}/${name}`, Promise.resolve());
      },
      (error: unknown) => {
        loading.delete(key); // allow a retry after a failed chunk load
        throw error;
      },
    );
    loading.set(key, pending);
  }
  return pending;
}

/** The language a chunk that is evaluated right now should load its strings for. */
function targetLanguage(): Language {
  if (target !== undefined) return target;
  if (isLanguage(i18n.language)) return i18n.language;
  // First load, before the route loader has run: the URL prefix says which language the page is in.
  const first = typeof location === 'undefined' ? undefined : location.pathname.split('/')[1];
  return isLanguage(first) ? first : DEFAULT_LANGUAGE;
}

/** Called by `virtual:i18n/group/<name>` when a chunk that uses the group is evaluated: starts loading it. */
export function ensureGroup(group: string): void {
  wanted.add(group);
  const pending = loadBundle(targetLanguage(), group);
  inflight.add(pending);
  // A failure is reported by `stringsReady()` (the route or component that waits); this only keeps it from being "unhandled".
  pending.catch(() => undefined);
}

/**
 * Resolves when every group that evaluated chunks asked for is in i18next. Routes and lazy components call it after their
 * chunk has loaded (see `withStrings`), so the first render already has its strings.
 */
export async function stringsReady(): Promise<void> {
  while (inflight.size > 0) {
    const batch = [...inflight];
    try {
      await Promise.all(batch);
    } finally {
      for (const pending of batch) inflight.delete(pending);
    }
  }
}

/**
 * Route loaders: loads the core and the groups the code loaded so far uses, then makes `lang` the active language.
 * A group a page needs later arrives with that page's chunk (see above).
 */
export async function activateRouteLanguage(lang: Language): Promise<void> {
  target = lang;
  try {
    await loadBundle(lang, 'core');
    // A chunk may ask for another group while these load: repeat until nothing new is wanted.
    for (let count = -1; count !== wanted.size; ) {
      count = wanted.size;
      await Promise.all([...wanted].map((group) => loadBundle(lang, group)));
    }
    if (i18n.language !== lang) await i18n.changeLanguage(lang);
  } finally {
    if (target === lang) target = undefined;
  }
}

/** Loads every string of a language (core and all groups) and makes it the active language. Used by the component test setup. */
export async function activateLanguage(lang: Language): Promise<void> {
  for (const group of GROUPS) wanted.add(group);
  await activateRouteLanguage(lang);
}

/** The active UI language, used for Accept-Language on API calls. */
export function currentLanguage(): Language {
  const lng = i18n.language;
  return isLanguage(lng) ? lng : DEFAULT_LANGUAGE;
}

export default i18n;
