// Pure helpers for the shopping list: no React, no network. Cypress component specs test them directly.
import type { TFunction } from 'i18next';
import type { QuantityDto } from '../../api/generated/model/quantityDto';
import type { RecipeIngredientDto } from '../../api/generated/model/recipeIngredientDto';
import type { ShoppingListItemDto } from '../../api/generated/model/shoppingListItemDto';
import type { ShoppingListResponse } from '../../api/generated/model/shoppingListResponse';
import { addQuantities, formatQuantity, hasAmount } from '../../lib/quantity';
import { PRODUCT_CATEGORIES, type ProductCategory } from '../../ui/catalogue';
import type { FridgeItem } from '../fridge/fridgeStore';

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
/** The fridge covers the whole need: the total to buy is 0. */
export function isCovered(item: ShoppingListItemDto): boolean {
  return item.total?.amount === 0 && item.inFridge !== null;
}

export function amountLabel(t: TFunction, lang: string, item: ShoppingListItemDto): string {
  if (item.total) return isCovered(item) ? '' : formatQuantity(t, lang, item.total);
  return amountsByUnit(item)
    .map((quantity) => formatQuantity(t, lang, quantity))
    .filter((text) => text !== '')
    .join(' + ');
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
 * The lines the recipe page lists as missing: every ingredient not in the fridge, pantry staples and optional ones included. The ingredients
 * are the ones GET /recipes/{slug} already scaled to the servings on screen, so the amounts follow the stepper.
 * A product on several lines appears once, with its amounts added up.
 */
export function recipeListLines(
  ingredients: readonly Pick<RecipeIngredientDto, 'productId' | 'name' | 'isPantryStaple' | 'isOptional' | 'quantity'>[],
  fridgeIds: ReadonlySet<string>,
  /** true: the pantry staples (salt, oil) the recipe uses, which are not in the fridge; false: the other missing products. */
  pantry = false,
): RecipeListLine[] {
  const lines = new Map<string, RecipeListLine>();
  for (const ingredient of ingredients) {
    // A pantry staple counts as available (the ingredients list marks it "Pantry"): it is never a missing product, but it is
    // offered on its own, because we do not know whether the user has it.
    if (ingredient.isPantryStaple !== pantry || fridgeIds.has(ingredient.productId)) continue;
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

/** The ids of every recipe that has at least one item on the list (the recipe is among the item's sources). */
export function listedRecipeIds(list: ShoppingListResponse): ReadonlySet<string> {
  const ids = new Set<string>();
  for (const item of list.items) for (const source of item.sources) ids.add(source.recipeId);
  return ids;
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
