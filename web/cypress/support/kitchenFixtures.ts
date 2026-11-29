// Builders for My Kitchen fixtures (component and E2E-with-stubs specs): recipe cards, menus, cookbooks, plan entries and
// the stubs that answer the kitchen's list queries. Plain objects shaped like the generated DTOs; nothing here reaches a
// server. Owner: qa-test.
import type { CookbookDto } from '../../src/api/generated/model/cookbookDto';
import type { CookbookSummaryDto } from '../../src/api/generated/model/cookbookSummaryDto';
import type { KitchenMenuDto } from '../../src/api/generated/model/kitchenMenuDto';
import type { KitchenTargetDto } from '../../src/api/generated/model/kitchenTargetDto';
import type { MealPlanEntryDto } from '../../src/api/generated/model/mealPlanEntryDto';
import type { RecipeCardDto } from '../../src/api/generated/model/recipeCardDto';
import { KitchenMenuKind } from '../../src/api/generated/model/kitchenMenuKind';
import { KitchenTargetKind } from '../../src/api/generated/model/kitchenTargetKind';
import type { MealSlot } from '../../src/api/generated/model/mealSlot';
import type { Course } from '../../src/api/generated/model/course';

/** The planner's "today" in the component specs (cy.clock pins Date to it). */
export const PINNED_NOW = '2026-11-15T10:00:00Z';

export function recipeCard(id: string, title: string, course: Course = 'main', minutes = 30): RecipeCardDto {
  return {
    recipeId: id,
    slug: `slug-${id}`,
    title,
    language: 'en',
    origin: 'catalogue',
    course,
    cuisine: 'bulgarian',
    minutes,
    difficulty: 'easy',
    coverage: 1,
    requiredCount: 1,
    matchedCount: 1,
    usedProductIds: [],
    missing: [],
    diets: [],
    commentCount: 0,
    imageUrl: null,
  };
}

/** A dashboard (GET /me/dashboard) holding the given saved recipes; the picker reads its recipes. */
export function dashboardWith(recipes: RecipeCardDto[]) {
  return {
    recipes: recipes.map((recipe) => ({ recipe, savedAt: '2026-11-01T09:00:00Z' })),
    unavailableRecipeIds: [],
    menus: [],
    savedRecipeCount: recipes.length,
    savedRecipeLimit: 3,
    savedMenuCount: 0,
    savedMenuLimit: 3,
    hiddenCount: { recipes: 0, menus: 0, total: 0 },
  };
}

export function customMenu(id: string, name: string, items: { recipe: RecipeCardDto; course: Course }[]): KitchenMenuDto {
  return {
    id,
    kind: KitchenMenuKind.custom,
    name,
    theme: null,
    items: items.map(({ recipe, course }) => ({ course, recipeId: recipe.recipeId, recipe })),
    totalMinutes: items.reduce((sum, item) => sum + item.recipe.minutes, 0),
    isComplete: true,
    createdAt: '2026-11-01T09:00:00Z',
    updatedAt: '2026-11-01T09:00:00Z',
    missing: [],
  };
}

/** GET /me/menus. Custom menus count against the Pro cap (3). */
export function menusResponse(menus: KitchenMenuDto[] = [], customMenuLimit: number | null = 3) {
  return {
    menus,
    savedMenuCount: 0,
    savedMenuLimit: 3,
    customMenuCount: menus.filter((menu) => menu.kind === KitchenMenuKind.custom).length,
    customMenuLimit,
    hiddenCustomMenuCount: 0,
  };
}

export function recipeTarget(recipe: RecipeCardDto): KitchenTargetDto {
  return { kind: KitchenTargetKind.recipe, id: recipe.recipeId, isAvailable: true, recipe, menu: null };
}

export function cookbookEntry(id: string): KitchenTargetDto {
  return { kind: KitchenTargetKind.recipe, id, isAvailable: true, recipe: null, menu: null };
}

export function cookbook(id: string, name: string, entries: KitchenTargetDto[] = []): CookbookDto {
  return {
    id,
    name,
    description: null,
    entries,
    createdAt: '2026-11-01T09:00:00Z',
    updatedAt: '2026-11-01T09:00:00Z',
  };
}

export function cookbookSummary(id: string, name: string, entryCount = 0): CookbookSummaryDto {
  return { id, name, description: null, entryCount, coverImageUrl: null, coverImageUrls: [], createdAt: '2026-11-01T09:00:00Z', updatedAt: '2026-11-01T09:00:00Z' };
}

/** GET /me/cookbooks. */
export function cookbooksResponse(books: CookbookSummaryDto[], limit: number | null = 2) {
  return { cookbooks: books, count: books.length, limit, hiddenCount: 0 };
}

export function planEntry(
  id: string,
  date: string,
  slot: MealSlot,
  position: number,
  recipe: RecipeCardDto,
  servings: number | null = null,
  time: string | null = null,
): MealPlanEntryDto {
  return {
    id,
    date,
    slot,
    position,
    servings,
    target: recipeTarget(recipe),
    createdAt: '2026-11-10T09:00:00Z',
    time,
  };
}

/** GET /me/meal-plan for a range, with the planner horizon the account has (14 days for Pro). */
export function planResponse(from: string, to: string, entries: MealPlanEntryDto[] = [], plannerDaysAhead: number | null = 14, lastPlannableDate: string | null = '2026-11-29') {
  return { from, to, entries, plannerDaysAhead, lastPlannableDate };
}
