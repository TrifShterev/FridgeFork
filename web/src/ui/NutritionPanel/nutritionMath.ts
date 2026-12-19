import type { NutritionDisplayValuesDto } from '../../api/generated/model/nutritionDisplayValuesDto';
import type { NutritionGramsDto } from '../../api/generated/model/nutritionGramsDto';

/** The six nutrients of a breakdown, in display order. */
export const NUTRIENTS = ['energy', 'protein', 'carbohydrate', 'fat', 'fibre', 'sugars'] as const;
export type NutrientKey = (typeof NUTRIENTS)[number];

/** Atwater factors (kcal per gram) for the macro-share bar. */
const KCAL_PER_G = { protein: 4, carbohydrate: 4, fat: 9 } as const;

/** Display rounding of the API (plan 5.4): whole grams from 10 g, half-gram steps below, "< 0.5 g" under that. */
function scaleGrams(grams: NutritionGramsDto | null, factor: number): NutritionGramsDto | null {
  if (grams === null) return null;
  // "Below half" carries no exact value: take the middle of the range it stands for.
  const exact = (grams.isBelowHalf ? 0.25 : grams.value) * factor;
  if (exact < 0.5) return { value: 0, isBelowHalf: true };
  const rounded = exact < 10 ? Math.round(exact * 2) / 2 : Math.round(exact);
  return { value: rounded, isBelowHalf: false };
}

/** Energy to the nearest 10 kcal (5 below 100), as the API rounds it. */
function scaleEnergy(kcal: number | null, factor: number): number | null {
  if (kcal === null) return null;
  const exact = kcal * factor;
  return exact < 100 ? Math.round(exact / 5) * 5 : Math.round(exact / 10) * 10;
}

/**
 * Per-serving values times a number of servings: what "whole recipe" shows while the request for new servings is
 * still pending. The per-serving values never change with servings; the API's own whole-recipe values replace this.
 */
export function scaleValues(values: NutritionDisplayValuesDto, factor: number): NutritionDisplayValuesDto {
  return {
    energyKcal: scaleEnergy(values.energyKcal, factor),
    proteinG: scaleGrams(values.proteinG, factor),
    carbohydrateG: scaleGrams(values.carbohydrateG, factor),
    fatG: scaleGrams(values.fatG, factor),
    fibreG: scaleGrams(values.fibreG, factor),
    sugarsG: scaleGrams(values.sugarsG, factor),
  };
}

/** One nutrient of a value set (energy is a plain number, the rest are grams). */
export function nutrientOf(values: NutritionDisplayValuesDto, key: NutrientKey): number | NutritionGramsDto | null {
  switch (key) {
    case 'energy':
      return values.energyKcal;
    case 'protein':
      return values.proteinG;
    case 'carbohydrate':
      return values.carbohydrateG;
    case 'fat':
      return values.fatG;
    case 'fibre':
      return values.fibreG;
    case 'sugars':
      return values.sugarsG;
  }
}

export interface MacroShares {
  protein: number;
  carbohydrate: number;
  fat: number;
}

/** Share of the macro energy (4/4/9 kcal per g) as fractions that sum to 1, or null when a macro is unknown or all are zero. */
export function macroShares(values: NutritionDisplayValuesDto): MacroShares | null {
  const { proteinG, carbohydrateG, fatG } = values;
  if (proteinG === null || carbohydrateG === null || fatG === null) return null;
  const protein = (proteinG.isBelowHalf ? 0 : proteinG.value) * KCAL_PER_G.protein;
  const carbohydrate = (carbohydrateG.isBelowHalf ? 0 : carbohydrateG.value) * KCAL_PER_G.carbohydrate;
  const fat = (fatG.isBelowHalf ? 0 : fatG.value) * KCAL_PER_G.fat;
  const total = protein + carbohydrate + fat;
  if (total <= 0) return null;
  return { protein: protein / total, carbohydrate: carbohydrate / total, fat: fat / total };
}

/** The source codes grouped into the credits to print: fineli, usda (any usda-*), ncpha, admin. */
export type SourceCredit = 'fineli' | 'usda' | 'ncpha' | 'admin';
const CREDIT_ORDER: readonly SourceCredit[] = ['fineli', 'usda', 'ncpha', 'admin'];

export function creditsFor(sources: readonly string[]): SourceCredit[] {
  const used = new Set<SourceCredit>();
  for (const code of sources) {
    if (code === 'fineli' || code === 'ncpha' || code === 'admin') used.add(code);
    else if (code.startsWith('usda')) used.add('usda');
  }
  return CREDIT_ORDER.filter((credit) => used.has(credit));
}
