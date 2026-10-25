import type { ParseKeys } from 'i18next';

/** Route handle for screens that are not built yet: the i18n key of the page title. */
export interface PlaceholderHandle {
  titleKey: ParseKeys;
}

export function isPlaceholderHandle(value: unknown): value is PlaceholderHandle {
  return typeof value === 'object' && value !== null && typeof (value as { titleKey?: unknown }).titleKey === 'string';
}
