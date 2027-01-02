import type { PostProcessorModule } from 'i18next';

// A Bulgarian date ends in "г." (some engines end a time in "ч."), so a sentence that ends with "{{date}}." would show
// "г..". One full stop stays, also when closing tags for <Trans> sit between the two. A real ellipsis ("г...") is left alone.
const DOUBLE_STOP = /(\d\s?[гч]\.)((?:<\/?\w+\s*\/?>)*)\.(?!\.)/g;

export function fixBulgarianDateStop(text: string): string {
  return text.replace(DOUBLE_STOP, '$1$2');
}

/** Runs on every translated string (also the ones <Trans> renders), after interpolation and plurals. */
export const bulgarianDateStop: PostProcessorModule = {
  type: 'postProcessor',
  name: 'bulgarianDateStop',
  process(value, _key, options, translator: { language?: string }) {
    const language = (options as { lng?: string }).lng ?? translator.language;
    return language === 'bg' && typeof value === 'string' ? fixBulgarianDateStop(value) : value;
  },
};
