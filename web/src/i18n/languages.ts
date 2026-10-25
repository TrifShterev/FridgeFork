/** Supported UI languages, in the order the language switcher shows them (as in the design). */
export const LANGUAGES = ['en', 'bg', 'fi'] as const;

export type Language = (typeof LANGUAGES)[number];

export const DEFAULT_LANGUAGE: Language = 'bg';

export function isLanguage(value: unknown): value is Language {
  return typeof value === 'string' && (LANGUAGES as readonly string[]).includes(value);
}

/** First supported language from the browser preferences, else Bulgarian. */
export function detectBrowserLanguage(): Language {
  const preferred = typeof navigator === 'undefined' ? [] : navigator.languages;
  for (const tag of preferred) {
    const primary = tag.toLowerCase().split('-')[0];
    if (isLanguage(primary)) return primary;
  }
  return DEFAULT_LANGUAGE;
}

/** Swaps the language prefix of a path: /en/recipes/x → /fi/recipes/x. */
export function switchLanguageInPath(pathname: string, to: Language): string {
  const segments = pathname.split('/');
  if (isLanguage(segments[1])) {
    segments[1] = to;
    return segments.join('/');
  }
  return `/${to}${pathname === '/' ? '' : pathname}`;
}
