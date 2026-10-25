// UI-side names for catalogue enums. They mirror the C# enum names (PascalCase), which is how the
// API serialises them. Once the enums appear in openapi/v1.json, the generated model types replace these.

export const PRODUCT_CATEGORIES = ['DairyEggs', 'Vegetables', 'MeatFish', 'Pantry'] as const;
export type ProductCategory = (typeof PRODUCT_CATEGORIES)[number];

export const COURSES = ['Starter', 'Main', 'Dessert', 'Other'] as const;
export type Course = (typeof COURSES)[number];

export const DIFFICULTIES = ['Easy', 'Medium', 'Hard'] as const;
export type Difficulty = (typeof DIFFICULTIES)[number];

/** Maps any course name from the API onto one of the four tinted panel styles. */
export function toCourse(value: string | null | undefined): Course {
  return (COURSES as readonly string[]).includes(value ?? '') ? (value as Course) : 'Other';
}
