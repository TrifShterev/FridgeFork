/** Number formatting for nutrition values. Decimal comma for bg and fi comes from `Intl`; the units (kcal, g) stay the same in every language. */

const formatters = new Map<string, Intl.NumberFormat>();

/** A cached `Intl.NumberFormat` (they are slow to create) with at most one decimal. */
function formatter(lang: string): Intl.NumberFormat {
  let found = formatters.get(lang);
  if (!found) {
    found = new Intl.NumberFormat(lang, { maximumFractionDigits: 1 });
    formatters.set(lang, found);
  }
  return found;
}

/** 420 → "420" (grouping and decimal separator of the language). */
export function formatNumber(lang: string, value: number): string {
  return formatter(lang).format(value);
}

/** The status values the API sends that carry a visible number on cards and tickets. */
export type BadgeStatus = 'high' | 'medium';

/** A card's or ticket's nutrition: energy per serving and how sure we are. Null/undefined = nothing to show. */
export interface CardNutrition {
  kcal: number;
  status: BadgeStatus;
}

/** Builds a `CardNutrition` from the API card fields. Null for Low, Unavailable, null or a missing value. */
export function toCardNutrition(kcal: number | null | undefined, status: string | null | undefined): CardNutrition | null {
  if (kcal === null || kcal === undefined) return null;
  if (status !== 'high' && status !== 'medium') return null;
  return { kcal, status };
}

const percentFormatters = new Map<string, Intl.NumberFormat>();

/** 0.2 → "20 %" (bg, fi) or "20%" (en). */
export function formatPercent(lang: string, fraction: number): string {
  let found = percentFormatters.get(lang);
  if (!found) {
    found = new Intl.NumberFormat(lang, { style: 'percent', maximumFractionDigits: 0 });
    percentFormatters.set(lang, found);
  }
  return found.format(fraction);
}
