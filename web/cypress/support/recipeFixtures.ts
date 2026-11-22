// A recipe page body for component specs (no network). Owner: qa-test.
// The labels around the data come from the real i18n bundles; names and texts are plain English test data.
import { DietCode } from '../../src/api/generated/model/dietCode';
import { Difficulty } from '../../src/api/generated/model/difficulty';
import { ContentSource } from '../../src/api/generated/model/contentSource';
import { Course } from '../../src/api/generated/model/course';
import { Language } from '../../src/api/generated/model/language';
import { Origin } from '../../src/api/generated/model/origin';
import { ProductCategory } from '../../src/api/generated/model/productCategory';
import type { RecipeDetailDto } from '../../src/api/generated/model/recipeDetailDto';
import { Unit } from '../../src/api/generated/model/unit';
import { Visibility } from '../../src/api/generated/model/visibility';

export const ALL_DIETS: DietCode[] = [
  DietCode.vegetarian,
  DietCode.vegan,
  DietCode.glutenFree,
  DietCode.lactoseFree,
  DietCode.keto,
  DietCode.mediterranean,
  DietCode.pescatarian,
];

/** A small catalogue recipe. `diets` is what the API sends (always an array, in DietCodes.All order). */
export function recipeWith(diets: DietCode[], rest: Partial<RecipeDetailDto> = {}): RecipeDetailDto {
  return {
    id: 'r-soup',
    slug: 'tomato-soup',
    language: Language.en,
    title: 'Tomato soup',
    description: 'A quick weeknight soup.',
    origin: Origin.catalogue,
    visibility: Visibility.public,
    authorName: null,
    isMine: false,
    course: Course.starter,
    cuisine: 'italian',
    minutes: 30,
    prepMinutes: 10,
    cookMinutes: 20,
    difficulty: Difficulty.easy,
    baseServings: 4,
    servings: 4,
    sourceUrl: null,
    diets,
    languages: [Language.bg, Language.en, Language.fi],
    ingredients: [
      {
        productId: 'p-tomato',
        name: 'Tomato',
        category: ProductCategory.vegetables,
        isPantryStaple: false,
        quantity: { unit: Unit.gram, amount: 400 },
        isScaled: false,
        isOptional: false,
        note: null,
      },
      {
        productId: 'p-salt',
        name: 'Salt',
        category: ProductCategory.pantry,
        isPantryStaple: true,
        quantity: { unit: Unit.toTaste },
        isScaled: false,
        isOptional: false,
        note: null,
      },
    ],
    steps: [
      { number: 1, text: 'Chop the tomatoes.' },
      { number: 2, text: 'Simmer for twenty minutes.' },
    ],
    commentCount: 0,
    updatedAt: '2026-11-01T10:00:00Z',
    isIndexable: true,
    contentSource: ContentSource.gotvach,
    related: [],
    ...rest,
  };
}
