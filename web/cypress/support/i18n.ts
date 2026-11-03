// UI strings for assertions, read from the app's own language files, so a copy edit never breaks a spec and a
// missing key fails loudly. Plural keys follow i18next: `key_one` for a count of 1, `key_other` otherwise.
import bg from '../../src/i18n/bg.json';
import en from '../../src/i18n/en.json';
import fi from '../../src/i18n/fi.json';

export type Lang = 'bg' | 'en' | 'fi';

export const LANGS: readonly Lang[] = ['bg', 'en', 'fi'];

const bundles: Record<Lang, unknown> = { bg, en, fi };

function lookup(bundle: unknown, key: string): string | undefined {
  let node: unknown = bundle;
  for (const part of key.split('.')) {
    if (typeof node !== 'object' || node === null) return undefined;
    node = (node as Record<string, unknown>)[part];
  }
  return typeof node === 'string' ? node : undefined;
}

/** The text of `key` in `lang`, with `{{name}}` placeholders filled and the plural form chosen by `count`. */
export function t(lang: Lang, key: string, vars: Record<string, string | number> = {}): string {
  const bundle = bundles[lang];
  const plural = typeof vars.count === 'number' ? `${key}_${vars.count === 1 ? 'one' : 'other'}` : undefined;
  const text = (plural === undefined ? undefined : lookup(bundle, plural)) ?? lookup(bundle, key);
  if (text === undefined) throw new Error(`Missing i18n key "${key}" (${plural ?? 'no plural'}) in ${lang}`);
  return text.replace(/\{\{(\w+)\}\}/g, (_match, name: string) => String(vars[name] ?? `{{${name}}}`));
}
