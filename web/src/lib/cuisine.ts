import type { i18n as I18n, ParseKeys, TFunction } from 'i18next';

/**
 * Display name for an API cuisine code ("italian"). Known codes are translated (`cuisine.*`);
 * an unknown code is shown capitalised rather than hidden.
 */
export function cuisineName(i18n: I18n, t: TFunction, code: string): string {
  const lower = code.trim().toLowerCase();
  const key = `cuisine.${lower}`;
  if (i18n.exists(key)) return t(key as ParseKeys);
  return lower.charAt(0).toUpperCase() + lower.slice(1);
}
