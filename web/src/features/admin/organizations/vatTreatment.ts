/** The EU member states by ISO 3166-1 code (Greece is `GR` here; its VAT numbers start with `EL`). */
const EU_COUNTRIES: ReadonlySet<string> = new Set([
  'AT', 'BE', 'BG', 'CY', 'CZ', 'DE', 'DK', 'EE', 'ES', 'FI', 'FR', 'GR', 'HR', 'HU', 'IE', 'IT', 'LT', 'LU', 'LV', 'MT', 'NL', 'PL', 'PT',
  'RO', 'SE', 'SI', 'SK',
]);

/**
 * Which sentence about VAT fits a company before its checkout link is sent. Wording only: the payment provider works
 * the VAT out, the web app never computes it.
 */
export type VatTreatment = 'finland' | 'reverseCharge' | 'numberMissing' | 'elsewhere';

export function vatTreatment(countryCode: string | null | undefined, vatNumber: string | null | undefined): VatTreatment {
  const country = countryCode?.toUpperCase() ?? '';
  if (country === 'FI') return 'finland';
  if (!EU_COUNTRIES.has(country)) return 'elsewhere';
  return vatNumber ? 'reverseCharge' : 'numberMissing';
}
