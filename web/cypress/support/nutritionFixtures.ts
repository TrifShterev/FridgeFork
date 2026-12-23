// Fixtures for the nutrition component specs (panel, badge, tickets, admin section, recipe forms). Owner: qa-test.
// Values are the display values the API sends (already rounded). The labels around them come from the real i18n bundles.
import type { AdminRecipeNutritionResponse } from '../../src/api/generated/model/adminRecipeNutritionResponse';
import type { AdminRecipeResponse } from '../../src/api/generated/model/adminRecipeResponse';
import type { MyRecipeDto } from '../../src/api/generated/model/myRecipeDto';
import type { NutritionDisplayValuesDto } from '../../src/api/generated/model/nutritionDisplayValuesDto';
import type { NutritionExcludedLineDto } from '../../src/api/generated/model/nutritionExcludedLineDto';
import type { NutritionGramsDto } from '../../src/api/generated/model/nutritionGramsDto';
import type { RecipeNutritionDto } from '../../src/api/generated/model/recipeNutritionDto';

export const grams = (value: number, isBelowHalf = false): NutritionGramsDto => ({ value, isBelowHalf });

export function values(energyKcal: number | null, p: number, c: number, f: number, fibre: number | null, sugars: number): NutritionDisplayValuesDto {
  return {
    energyKcal,
    proteinG: grams(p),
    carbohydrateG: grams(c),
    fatG: grams(f),
    fibreG: fibre === null ? null : grams(fibre),
    sugarsG: grams(sugars),
  };
}

export function excludedLine(position: number, name: string, reason: NutritionExcludedLineDto['reason'] = 'notMapped'): NutritionExcludedLineDto {
  return { position, productId: `p-${String(position)}`, name, reason };
}

const BASE = {
  baseServings: 4,
  wholeRecipeServings: 4,
  calcVersion: 1,
  updatedAt: '2026-12-19T10:00:00Z',
  needsReview: false,
  hiddenByAdmin: false,
  jsonLd: null,
} as const;

/** Every line counted: no "≈", per 100 g known, Fineli only. 420 kcal per serving, 1,680 for the 4 servings. */
export const HIGH: RecipeNutritionDto = {
  ...BASE,
  status: 'high',
  perServing: values(420, 18, 52, 14, 6, 8),
  wholeRecipe: values(1680, 72, 208, 56, 24, 32),
  per100G: values(140, 6, 17, 5, 2, 3),
  per100GSource: 'entered',
  excludedCount: 0,
  excluded: [],
  optionalExcluded: [],
  sources: ['fineli'],
};

/** Some lines estimated: "≈", the "Estimated" line, an optional line left out, two USDA codes and Fineli. */
export const MEDIUM: RecipeNutritionDto = {
  ...BASE,
  status: 'medium',
  perServing: values(310, 12, 40, 9, 4, 6),
  wholeRecipe: values(1240, 48, 160, 36, 16, 24),
  per100G: values(120, 5, 15, 4, 1.5, 2),
  per100GSource: 'entered',
  excludedCount: 0,
  excluded: [],
  optionalExcluded: [excludedLine(7, 'Parsley', 'optional')],
  sources: ['fineli', 'usda-sr', 'usda-foundation'],
};

/**
 * Partial: six required lines left out (the list is capped at four names), no weight so no per 100 g, fat below half a
 * gram, fibre unknown.
 */
export const LOW: RecipeNutritionDto = {
  ...BASE,
  status: 'low',
  perServing: { ...values(180, 7, 22, 0, null, 3), fatG: grams(0, true) },
  wholeRecipe: { ...values(720, 28, 88, 0, null, 12), fatG: grams(0, true) },
  per100G: null,
  per100GSource: null,
  excludedCount: 6,
  excluded: [
    excludedLine(1, 'Flour', 'noMatch'),
    excludedLine(2, 'Butter', 'notMapped'),
    excludedLine(3, 'Sugar', 'noUnitWeight'),
    excludedLine(4, 'Milk', 'noDensity'),
    excludedLine(5, 'Vanilla', 'noAmount'),
    excludedLine(6, 'Cocoa', 'foodRetired'),
  ],
  optionalExcluded: [],
  sources: ['usda-fndds', 'admin'],
};

/** HIGH with per 100 g worked out from an estimated finished weight; its fat per 100 g is below half a gram. */
export const ESTIMATED: RecipeNutritionDto = {
  ...HIGH,
  per100G: { ...values(140, 6, 17, 0, 2, 3), fatG: grams(0, true) },
  per100GSource: 'estimated',
};

export function adminNutrition(patch: Partial<AdminRecipeNutritionResponse> = {}): AdminRecipeNutritionResponse {
  return {
    recipeId: ADMIN_RECIPE_ID,
    slug: 'nutrition-soup',
    isDeleted: false,
    isCalculated: true,
    status: 'high',
    isShownToPublic: true,
    needsReview: false,
    hiddenByAdmin: false,
    hiddenAt: null,
    hiddenBy: null,
    isStale: false,
    staleSince: null,
    currentVersion: 2,
    linesTotal: 6,
    linesCalculated: 6,
    nutrition: HIGH,
    assumedLines: [],
    dishType: null,
    dishTypeSource: null,
    dishTypeConfidence: null,
    effectiveDishType: null,
    estimatedFinalWeightGrams: null,
    estimateSkipReason: 'noDishType',
    per100GSource: null,
    calculatedAt: CALCULATED_AT,
    acceptedAt: null,
    canAccept: false,
    reasons: [],
    ...patch,
  };
}

/** A `calculatedAt` with 7 decimals, as the API sends it: an accept has to return it byte for byte. */
export const CALCULATED_AT = '2026-12-20T08:00:00.1234567Z';

export const ADMIN_RECIPE_ID = '00000000-0000-0000-0000-0000000000c1';
export const ADMIN_ETAG = '"etag-nutrition-1"';

/** A catalogue recipe as the admin edit page loads it: one translation, one ingredient and one step, so Save passes validation. */
export function adminRecipe(patch: Partial<AdminRecipeResponse> = {}): AdminRecipeResponse {
  return {
    id: ADMIN_RECIPE_ID,
    slug: 'nutrition-soup',
    origin: 'catalogue',
    sourceLang: 'en',
    visibility: 'public',
    requestedVisibility: null,
    authorId: null,
    externalId: null,
    course: 'main',
    cuisine: 'bulgarian',
    classification: 'confirmed',
    difficulty: 'easy',
    sourceCategory: null,
    sourceUrl: null,
    minutes: 30,
    prepMinutes: null,
    cookMinutes: null,
    baseServings: 4,
    finalWeightGrams: 1200,
    hasImage: false,
    imageUrl: null,
    imageCredit: null,
    imageCreditUrl: null,
    imageSource: 'none',
    moderationNote: null,
    createdAt: '2026-11-01T10:00:00Z',
    updatedAt: '2026-11-01T10:00:00Z',
    adminEditedAt: null,
    deletedAt: null,
    etag: ADMIN_ETAG,
    translations: [
      { lang: 'en', title: 'Nutrition soup', description: 'A soup.', status: 'source', reviewedBy: null, reviewedAt: null, approvalBatchId: null, etag: '"t-en"' },
    ],
    ingredients: [
      {
        ingredientId: 'i-1',
        position: 1,
        productId: 'p-potato',
        category: 'vegetables',
        isPantryStaple: false,
        quantity: { unit: 'gram', amount: 400 },
        isOptional: false,
        productNames: [{ lang: 'en', name: 'Potato', status: 'source' }],
        notes: [],
      },
    ],
    steps: [{ order: 1, texts: [{ lang: 'en', text: 'Boil the potatoes.' }] }],
    ...patch,
  } as AdminRecipeResponse;
}

export const MY_RECIPE_ID = '00000000-0000-0000-0000-0000000000d1';

/** The user's own recipe as GET /me/recipes/{id} returns it. */
export function myRecipeDto(patch: Partial<MyRecipeDto> = {}): MyRecipeDto {
  return {
    id: MY_RECIPE_ID,
    slug: 'my-nutrition-soup',
    status: 'private',
    moderationNote: null,
    translationMissing: false,
    canEdit: true,
    sourceLang: 'en',
    languages: [{ lang: 'en', status: 'source' }],
    title: 'My nutrition soup',
    description: 'A soup.',
    baseServings: 4,
    finalWeightGrams: 900,
    minutes: 30,
    prepMinutes: null,
    cookMinutes: null,
    difficulty: 'easy',
    course: 'main',
    cuisine: null,
    ingredients: [{ productId: 'p-potato', productName: 'Potato', quantity: { unit: 'gram', amount: 400 }, isOptional: false, note: null }],
    steps: ['Boil the potatoes.'],
    createdAt: '2026-11-01T10:00:00Z',
    updatedAt: '2026-11-01T10:00:00Z',
    etag: '"my-v1"',
    requestedVisibility: null,
    canRequestVisibilityChange: false,
    ...patch,
  } as MyRecipeDto;
}
