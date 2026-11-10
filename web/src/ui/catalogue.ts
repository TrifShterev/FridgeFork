// UI-side names for catalogue enums. The values are the camelCase strings the API serialises
// (see openapi/v1.json), re-exported from the generated model so the two can never drift.
import { Course as ApiCourse } from '../api/generated/model/course';
import { Difficulty as ApiDifficulty } from '../api/generated/model/difficulty';
import { ProductCategory as ApiProductCategory } from '../api/generated/model/productCategory';

export type ProductCategory = ApiProductCategory;
/** Categories in display order. `unclassified` sorts last. */
export const PRODUCT_CATEGORIES = [
  ApiProductCategory.dairyAndEggs,
  ApiProductCategory.vegetables,
  ApiProductCategory.meatAndFish,
  ApiProductCategory.pantry,
  ApiProductCategory.unclassified,
] as const;

/** The five API courses plus `other` for recipes with no course. */
export type Course = ApiCourse | 'other';
export const COURSES = [ApiCourse.starter, ApiCourse.main, ApiCourse.dessert, ApiCourse.side, ApiCourse.drink, 'other'] as const;

export type Difficulty = ApiDifficulty;
export const DIFFICULTIES = [ApiDifficulty.easy, ApiDifficulty.medium, ApiDifficulty.hard] as const;

/** Maps a (nullable) API course onto one of the tinted panel styles. */
export function toCourse(value: string | null | undefined): Course {
  return (COURSES as readonly string[]).includes(value ?? '') ? (value as Course) : 'other';
}
