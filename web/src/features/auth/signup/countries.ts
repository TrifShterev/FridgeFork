import type { SelectOption } from '../../../ui/Select/Select';

/** ISO 3166-1 alpha-2 codes offered in the country field: the EU and EEA, neighbours and a few common others. */
const COUNTRY_CODES = [
  'AL', 'AT', 'AU', 'BA', 'BE', 'BG', 'CA', 'CH', 'CY', 'CZ', 'DE', 'DK', 'EE', 'ES', 'FI', 'FR', 'GB', 'GR', 'HR', 'HU', 'IE', 'IS', 'IT',
  'LT', 'LU', 'LV', 'MD', 'ME', 'MK', 'MT', 'NL', 'NO', 'PL', 'PT', 'RO', 'RS', 'SE', 'SI', 'SK', 'TR', 'UA', 'US', 'XK',
] as const;

/** Country options in the UI language, sorted by name, behind a disabled "Choose a country" placeholder (empty value). */
export function countryOptions(locale: string, placeholder: string): SelectOption[] {
  const names = new Intl.DisplayNames([locale], { type: 'region' });
  const options = COUNTRY_CODES.map((code) => ({ value: code, label: names.of(code) ?? code })).sort((a, b) =>
    a.label.localeCompare(b.label, locale),
  );
  return [{ value: '', label: placeholder, disabled: true }, ...options];
}
