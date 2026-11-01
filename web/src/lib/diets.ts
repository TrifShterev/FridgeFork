import type { DietCode } from '../api/generated/model/dietCode';

/**
 * The diets a guest can filter by. Ids match the API's diet codes exactly.
 * A recipe must fit ALL chosen diets.
 */
export const DIETS = ['vegetarian', 'vegan', 'glutenFree', 'lactoseFree', 'keto', 'mediterranean', 'pescatarian'] as const satisfies readonly DietCode[];

export type DietId = DietCode;

// Compile-time drift guard: fails typecheck if the API adds a diet code missing from DIETS.
type MissingDietCodes = Exclude<DietCode, (typeof DIETS)[number]>;
export type DietCodesComplete = [MissingDietCodes] extends [never] ? true : never;
export const dietCodesComplete: DietCodesComplete = true;

export function isDietId(value: unknown): value is DietId {
  return typeof value === 'string' && (DIETS as readonly string[]).includes(value);
}

/** Validates unknown input: drops unknown ids and duplicates, and returns the rest in canonical order. */
export function parseDiets(value: unknown): DietId[] {
  if (!Array.isArray(value)) return [];
  const chosen = new Set<DietId>();
  for (const entry of value as unknown[]) {
    if (isDietId(entry)) chosen.add(entry);
  }
  return DIETS.filter((diet) => chosen.has(diet));
}
