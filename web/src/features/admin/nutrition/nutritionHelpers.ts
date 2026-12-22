import type { TFunction } from 'i18next';
import { isApiError } from '../../../api/problem';
import { Unit } from '../../../api/generated/model/unit';
import type { NutritionValuesDto } from '../../../api/generated/model/nutritionValuesDto';
import type { NutritionBulkSkipReason } from '../../../api/generated/model/nutritionBulkSkipReason';
import type { Language } from '../../../i18n/languages';
import { describeAdminError } from '../adminErrors';

/** Units a unit weight can be set for: volume-like and countable ones. Mass units, "as needed" and "to taste" are never offered. */
export const UNIT_WEIGHT_UNITS: readonly Unit[] = Object.values(Unit).filter(
  (unit) =>
    unit !== Unit.gram &&
    unit !== Unit.kilogram &&
    unit !== Unit.millilitre &&
    unit !== Unit.litre &&
    unit !== Unit.unspecified &&
    unit !== Unit.toTaste,
);

export const MAX_BULK = 100;

/** The name in the UI language first, then the others in a fixed order. Returns the text and its language. */
export function pickName(names: Record<Language, string | null>, lang: Language): { text: string; lang: Language } | null {
  const order: Language[] = [lang, ...(['bg', 'en', 'fi'] as const).filter((code) => code !== lang)];
  for (const code of order) {
    const text = names[code];
    if (text) return { text, lang: code };
  }
  return null;
}

export function otherNames(names: Record<Language, string | null>, lang: Language): { text: string; lang: Language }[] {
  const shown = pickName(names, lang);
  return (['bg', 'en', 'fi'] as const)
    .filter((code) => code !== shown?.lang && names[code])
    .map((code) => ({ text: names[code] ?? '', lang: code }));
}

export function formatNumber(lang: Language, value: number | null | undefined, digits = 1): string {
  if (value === null || value === undefined) return '\u2014';
  return new Intl.NumberFormat(lang, { maximumFractionDigits: digits }).format(value);
}

/** "52 kcal . P 0.3 . C 14 . F 0.2" per 100 g, in the UI language. */
export function valuesLine(t: TFunction, lang: Language, values: NutritionValuesDto): string {
  return t('admin.nutrition.valuesLine', {
    kcal: formatNumber(lang, values.energyKcal, 0),
    p: formatNumber(lang, values.proteinG),
    c: formatNumber(lang, values.carbohydrateG),
    f: formatNumber(lang, values.fatG),
  });
}

/** Parses a decimal typed with a comma or a dot. Returns null for empty or invalid text. */
export function parseDecimal(text: string): number | null {
  const trimmed = text.trim().replace(',', '.');
  if (trimmed === '') return null;
  const value = Number(trimmed);
  return Number.isFinite(value) ? value : null;
}

const SKIP_KEYS = {
  notSuggested: 'admin.nutrition.bulk.reason.notSuggested',
  alreadyReviewed: 'admin.nutrition.bulk.reason.alreadyReviewed',
  foodUnusable: 'admin.nutrition.bulk.reason.foodUnusable',
  conflict: 'admin.nutrition.bulk.reason.conflict',
} as const satisfies Record<NutritionBulkSkipReason, string>;

export function skipReasonKey(reason: NutritionBulkSkipReason): (typeof SKIP_KEYS)[NutritionBulkSkipReason] {
  return SKIP_KEYS[reason];
}

/** A translated message for a failed nutrition review call. Branches on `code` and status, never on `title`. */
export function describeNutritionError(t: TFunction, error: unknown): string {
  if (isApiError(error)) {
    if (error.status === 412 || error.kind === 'precondition-failed') return t('admin.nutrition.errors.stale');
    if (error.status === 409 && error.problem.code === 'nutrition-nothing-to-confirm') return t('admin.nutrition.errors.nothingToConfirm');
    if (error.status === 409 && error.problem.code === 'nutrition-no-profile') return t('admin.nutrition.errors.noProfile');
    if (error.status === 409 && error.problem.code === 'nutrition-food-unusable') return t('admin.nutrition.errors.foodUnusable');
    if (error.status === 503 && error.problem.code === 'nutrition-review-unavailable') return t('admin.nutrition.errors.unavailable');
  }
  return describeAdminError(t, error);
}

export function isStale(error: unknown): boolean {
  return isApiError(error) && (error.status === 412 || error.kind === 'precondition-failed');
}
