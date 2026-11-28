import { DEFAULT_LANGUAGE, isLanguage, type Language } from '../i18n/languages';
import { redirectResponse } from './respond';
import type { EdgeHandler } from './types';

/** The first supported language of an `Accept-Language` header, best quality first; Bulgarian when none matches. */
export function pickLanguage(header: string | null): Language {
  const choices = (header ?? '')
    .split(',')
    .map((part, index) => {
      const [tag = '', ...params] = part.trim().split(';');
      const q = params.map((param) => /^\s*q=([\d.]+)\s*$/.exec(param)?.[1]).find((value) => value !== undefined);
      return { primary: tag.toLowerCase().split('-')[0] ?? '', q: q === undefined ? 1 : Number(q), index };
    })
    .filter((choice) => choice.primary !== '' && choice.q > 0)
    .sort((a, b) => b.q - a.q || a.index - b.index);
  for (const choice of choices) {
    if (isLanguage(choice.primary)) return choice.primary;
  }
  return DEFAULT_LANGUAGE;
}

/**
 * `/`: a 302 to the language home by `Accept-Language` (Bulgarian by default). It depends on the request header, so it
 * says `Vary: Accept-Language` and is never cached; `/` is the hreflang `x-default` target of the home pages.
 */
export const handleRoot: EdgeHandler = (context) => {
  const language = pickLanguage(context.request.headers.get('Accept-Language'));
  return Promise.resolve(redirectResponse(`/${language}`, 302, { Vary: 'Accept-Language' }));
};
