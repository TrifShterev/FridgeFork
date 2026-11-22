import i18n from 'i18next';
import { initReactI18next } from 'react-i18next';
import { DEFAULT_LANGUAGE, LANGUAGES, isLanguage, type Language } from './languages';

type Bundle = Record<string, unknown>;

// Statically analysable loaders: Vite emits one small chunk per language,
// and a visitor downloads only the language they use.
const loaders: Record<Language, () => Promise<{ default: Bundle }>> = {
  bg: () => import('./bg.json'),
  en: () => import('./en.json'),
  fi: () => import('./fi.json'),
};

const loading = new Map<Language, Promise<void>>();

void i18n.use(initReactI18next).init({
  resources: {},
  partialBundledLanguages: true,
  supportedLngs: [...LANGUAGES],
  // Key parity is enforced by `npm run lint`, so no fallback bundle is needed.
  fallbackLng: false,
  initAsync: false,
  interpolation: { escapeValue: false }, // React already escapes text.
  react: { useSuspense: false },
});

i18n.on('languageChanged', (lng) => {
  // No document while prerendering on the server.
  if (isLanguage(lng) && typeof document !== 'undefined') document.documentElement.lang = lng;
});

function loadBundle(lang: Language): Promise<void> {
  let pending = loading.get(lang);
  if (!pending) {
    pending = loaders[lang]().then(
      (module) => {
        i18n.addResourceBundle(lang, 'translation', module.default, true, true);
      },
      (error: unknown) => {
        loading.delete(lang); // allow a retry after a failed chunk load
        throw error;
      },
    );
    loading.set(lang, pending);
  }
  return pending;
}

/** Loads the language bundle (once) and makes it the active language. */
export async function activateLanguage(lang: Language): Promise<void> {
  await loadBundle(lang);
  if (i18n.language !== lang) await i18n.changeLanguage(lang);
}

/** The active UI language, used for Accept-Language on API calls. */
export function currentLanguage(): Language {
  const lng = i18n.language;
  return isLanguage(lng) ? lng : DEFAULT_LANGUAGE;
}

export default i18n;
