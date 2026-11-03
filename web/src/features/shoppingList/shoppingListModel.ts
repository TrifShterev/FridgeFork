// Pure helpers for the shopping list: no React, no network. Cypress component specs test them directly.
import type { TFunction } from 'i18next';
import type { QuantityDto } from '../../api/generated/model/quantityDto';
import type { RecipeIngredientDto } from '../../api/generated/model/recipeIngredientDto';
import type { ShoppingListItemDto } from '../../api/generated/model/shoppingListItemDto';
import type { ShoppingListResponse } from '../../api/generated/model/shoppingListResponse';
import { addQuantities, formatQuantity, hasAmount } from '../../lib/quantity';
import { PRODUCT_CATEGORIES, type ProductCategory } from '../../ui/catalogue';
import type { FridgeItem } from '../fridge/fridgeStore';

/** The API accepts at most this many recipes in one add. */
export const MAX_ADD_RECIPES = 12;
/** The API accepts at most this many products in one add. */
export const MAX_ADD_PRODUCTS = 100;

export interface ShoppingListGroup {
  category: ProductCategory;
  items: ShoppingListItemDto[];
}

const KNOWN_CATEGORIES: ReadonlySet<string> = new Set(PRODUCT_CATEGORIES);

/**
 * Items by category, in the fridge panel's order. Inside a group the products still to buy come first and the
 * bought ones sink to the end; both keep the server's order (oldest first).
 */
export function groupItems(items: readonly ShoppingListItemDto[]): ShoppingListGroup[] {
  const byCategory = new Map<ProductCategory, ShoppingListItemDto[]>();
  for (const item of items) {
    const category: ProductCategory = KNOWN_CATEGORIES.has(item.category) ? item.category : 'unclassified';
    const list = byCategory.get(category);
    if (list) list.push(item);
    else byCategory.set(category, [item]);
  }
  return PRODUCT_CATEGORIES.flatMap((category) => {
    const list = byCategory.get(category);
    if (!list) return [];
    const open = list.filter((item) => !item.isChecked);
    const bought = list.filter((item) => item.isChecked);
    return [{ category, items: [...open, ...bought] }];
  });
}

/** What every recipe asks of the product, added up per unit (units are never converted here). */
function amountsByUnit(item: ShoppingListItemDto): QuantityDto[] {
  const totals: QuantityDto[] = [];
  for (const source of item.sources) {
    for (const quantity of source.quantities) {
      if (!hasAmount(quantity)) continue;
      const at = totals.findIndex((total) => total.unit === quantity.unit);
      const current = totals[at];
      const sum = current ? addQuantities(current, quantity) : undefined;
      if (at >= 0 && sum) totals[at] = sum;
      else totals.push(quantity);
    }
  }
  return totals;
}

/**
 * The amount to show next to a product: the server's total when the units agree, otherwise the amounts per
 * unit ("200 g + 2 tbsp"). Empty text when no recipe gave an amount.
 */
export function amountLabel(t: TFunction, lang: string, item: ShoppingListItemDto): string {
  if (item.total) return formatQuantity(t, lang, item.total);
  return amountsByUnit(item)
    .map((quantity) => formatQuantity(t, lang, quantity))
    .filter((text) => text !== '')
    .join(' + ');
}

type IngredientFlags = Pick<RecipeIngredientDto, 'productId' | 'isPantryStaple' | 'isOptional'>;

/**
 * The product ids a recipe page flags as "Missing", worked out the way IngredientRow does: not in the fridge,
 * not a pantry staple, not optional. A product on several lines counts once.
 */
export function missingFromIngredients(ingredients: readonly IngredientFlags[], fridgeIds: ReadonlySet<string>): string[] {
  const missing = new Set<string>();
  for (const ingredient of ingredients) {
    if (fridgeIds.has(ingredient.productId) || ingredient.isPantryStaple || ingredient.isOptional) continue;
    missing.add(ingredient.productId);
  }
  return [...missing];
}

/** One card's worth of missing products: the recipes they belong to (a menu has three) and the product ids. */
export interface MissingEntry {
  recipeIds: readonly string[];
  productIds: readonly string[];
}

export interface CollectedMissing {
  recipeIds: string[];
  productIds: string[];
  /** Some recipes or products were left out to stay inside the API limits. */
  trimmed: boolean;
}

/**
 * Merges the missing products of several cards into one add request: no repeats, at most 12 recipes and 100
 * products. A card whose recipes do not fit is skipped whole (its products would have no recipe); extra products
 * are cut from the end. `trimmed` says something was left out so the UI can tell the user.
 */
export function collectMissing(entries: readonly MissingEntry[]): CollectedMissing {
  const recipeIds = new Set<string>();
  const productIds = new Set<string>();
  let trimmed = false;
  for (const entry of entries) {
    if (entry.productIds.length === 0) continue;
    const newRecipes = entry.recipeIds.filter((id) => !recipeIds.has(id));
    if (recipeIds.size + newRecipes.length > MAX_ADD_RECIPES) {
      trimmed = true;
      continue;
    }
    for (const id of newRecipes) recipeIds.add(id);
    for (const id of entry.productIds) {
      if (productIds.has(id)) continue;
      if (productIds.size >= MAX_ADD_PRODUCTS) {
        trimmed = true;
        continue;
      }
      productIds.add(id);
    }
  }
  return { recipeIds: [...recipeIds], productIds: [...productIds], trimmed };
}

/** True when there is something to add and every one of the products is already on the list. */
export function isOnList(listed: ReadonlySet<string> | undefined, productIds: readonly string[]): boolean {
  return listed !== undefined && productIds.length > 0 && productIds.every((id) => listed.has(id));
}

/** Bought products as fridge items (the list's total becomes the fridge amount when there is one). */
export function toFridgeItem(item: ShoppingListItemDto): FridgeItem {
  return {
    productId: item.productId,
    name: item.name,
    category: item.category,
    isPantryStaple: item.isPantryStaple,
    ...(item.total ? { quantity: item.total } : {}),
  };
}

// --- Optimistic edits of the cached list (what the server will do, applied before it answers) ---

function recount(items: ShoppingListItemDto[], limit: number): ShoppingListResponse {
  return { items, totalCount: items.length, checkedCount: items.filter((item) => item.isChecked).length, limit };
}

export function withChecked(list: ShoppingListResponse, productId: string, isChecked: boolean): ShoppingListResponse {
  return recount(
    list.items.map((item) => (item.productId === productId && item.isChecked !== isChecked ? { ...item, isChecked } : item)),
    list.limit,
  );
}

export function withoutProducts(list: ShoppingListResponse, productIds: readonly string[]): ShoppingListResponse {
  const removed = new Set(productIds);
  return recount(
    list.items.filter((item) => !removed.has(item.productId)),
    list.limit,
  );
}

/** The list with one recipe's servings changed. Amounts stay as they are: the refetch brings the rescaled ones. */
export function withRecipeServings(list: ShoppingListResponse, recipeId: string, servings: number): ShoppingListResponse {
  return {
    ...list,
    items: list.items.map((item) =>
      item.sources.some((source) => source.recipeId === recipeId)
        ? { ...item, sources: item.sources.map((source) => (source.recipeId === recipeId ? { ...source, servings } : source)) }
        : item,
    ),
  };
}

/** The servings the list holds for the recipe (found by its slug), or undefined when it is not on the list. */
export function listedServings(list: ShoppingListResponse | undefined, slug: string): number | undefined {
  if (!list) return undefined;
  for (const item of list.items) {
    const source = item.sources.find((candidate) => candidate.slug === slug);
    if (source) return source.servings;
  }
  return undefined;
}

export function emptied(list: ShoppingListResponse): ShoppingListResponse {
  return recount([], list.limit);
}

// --- The recipe page's own list: the missing products of one recipe, at the servings on screen ---

/** One missing product of a recipe, with the amounts its lines add up to (per unit; units are never converted). */
export interface RecipeListLine {
  productId: string;
  name: string;
  amounts: QuantityDto[];
}

/**
 * The lines the recipe page lists as missing: not in the fridge, not a pantry staple, not optional. The ingredients
 * are the ones GET /recipes/{slug} already scaled to the servings on screen, so the amounts follow the stepper.
 * A product on several lines appears once, with its amounts added up.
 */
export function recipeListLines(
  ingredients: readonly Pick<RecipeIngredientDto, 'productId' | 'name' | 'isPantryStaple' | 'isOptional' | 'quantity'>[],
  fridgeIds: ReadonlySet<string>,
): RecipeListLine[] {
  const lines = new Map<string, RecipeListLine>();
  for (const ingredient of ingredients) {
    if (fridgeIds.has(ingredient.productId) || ingredient.isPantryStaple || ingredient.isOptional) continue;
    const line = lines.get(ingredient.productId) ?? { productId: ingredient.productId, name: ingredient.name, amounts: [] };
    if (hasAmount(ingredient.quantity)) {
      const at = line.amounts.findIndex((amount) => amount.unit === ingredient.quantity.unit);
      const current = line.amounts[at];
      const sum = current ? addQuantities(current, ingredient.quantity) : undefined;
      if (at >= 0 && sum) line.amounts[at] = sum;
      else line.amounts.push(ingredient.quantity);
    }
    lines.set(ingredient.productId, line);
  }
  return [...lines.values()];
}

/** The product ids on the list that were added for this recipe (the list item has the recipe among its sources). */
export function listedForRecipe(list: ShoppingListResponse | undefined, recipeId: string): ReadonlySet<string> {
  const ids = new Set<string>();
  if (!list) return ids;
  for (const item of list.items) {
    if (item.sources.some((source) => source.recipeId === recipeId)) ids.add(item.productId);
  }
  return ids;
}
