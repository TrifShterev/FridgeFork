// Fixtures of the shopping list for component specs (no network). Owner: qa-test.
// Product and recipe names are plain English test data; the labels around them come from the real i18n bundles.
import type { QuantityDto } from '../../src/api/generated/model/quantityDto';
import type { ShoppingListItemDto } from '../../src/api/generated/model/shoppingListItemDto';
import type { AddShoppingListItemsResponse } from '../../src/api/generated/model/addShoppingListItemsResponse';
import type { ShoppingListResponse } from '../../src/api/generated/model/shoppingListResponse';
import type { ShoppingListSourceDto } from '../../src/api/generated/model/shoppingListSourceDto';
import { ProductCategory } from '../../src/api/generated/model/productCategory';
import { Unit } from '../../src/api/generated/model/unit';

export const grams = (amount: number, amountMax?: number): QuantityDto => ({ unit: Unit.gram, amount, ...(amountMax === undefined ? {} : { amountMax }) });
export const millilitres = (amount: number): QuantityDto => ({ unit: Unit.millilitre, amount });
export const tablespoons = (amount: number, amountMax?: number): QuantityDto => ({ unit: Unit.tablespoon, amount, ...(amountMax === undefined ? {} : { amountMax }) });
export const pieces = (amount: number): QuantityDto => ({ unit: Unit.piece, amount });
export const toTaste: QuantityDto = { unit: Unit.toTaste };

/** A recipe a product is on the list for. */
export function source(recipeId: string, title: string, ...quantities: QuantityDto[]): ShoppingListSourceDto {
  return { recipeId, slug: title.toLowerCase().replace(/\s+/g, '-'), title, quantities, servings: 4, baseServings: 4, menuName: null, menuTheme: null };
}

/** The same, bought for other portions than the recipe is written for (`servings` differs from `baseServings`). */
export function scaledSource(
  recipeId: string,
  title: string,
  servings: number,
  baseServings: number,
  ...quantities: QuantityDto[]
): ShoppingListSourceDto {
  return { ...source(recipeId, title, ...quantities), servings, baseServings };
}

/** A recipe that is no longer listed: no slug, no title, but the copied amount. */
export function goneSource(recipeId: string, ...quantities: QuantityDto[]): ShoppingListSourceDto {
  return { recipeId, slug: null, title: null, quantities, servings: 4, baseServings: 4, menuName: null, menuTheme: null };
}

export function item(
  productId: string,
  name: string,
  category: ProductCategory,
  rest: Partial<Omit<ShoppingListItemDto, 'productId' | 'name' | 'category'>> = {},
): ShoppingListItemDto {
  return {
    productId,
    name,
    category,
    isPantryStaple: false,
    isChecked: false,
    isManual: false,
    addedAt: '2026-11-01T10:00:00Z',
    total: null,
    inFridge: null,
    sources: [],
    ...rest,
  };
}

/** The answer of an add: every count, zero unless given (the fields the client reads, `inFridgeCount` included). */
export function addResult(parts: Partial<AddShoppingListItemsResponse> = {}): AddShoppingListItemsResponse {
  return { added: 0, updated: 0, alreadyOnList: 0, totalCount: 0, limit: 200, inFridgeCount: 0, partlyInFridgeCount: 0, ...parts };
}

/** A response whose counts follow the items. */
export function listOf(items: ShoppingListItemDto[], limit = 200): ShoppingListResponse {
  return { items, totalCount: items.length, checkedCount: items.filter((entry) => entry.isChecked).length, limit };
}

const C = ProductCategory;

export const MILK = item('p-milk', 'Milk', C.dairyAndEggs, {
  total: millilitres(600),
  sources: [source('r-pancakes', 'Sweet pancakes', millilitres(300)), source('r-crepes', 'Crepes', millilitres(300))],
});
export const BUTTER = item('p-butter', 'Butter', C.dairyAndEggs, { isChecked: true, total: grams(100), sources: [source('r-crepes', 'Crepes', grams(100))] });
export const TOMATO = item('p-tomato', 'Tomato', C.vegetables, {
  total: grams(350),
  sources: [source('r-soup', 'Tomato soup', grams(200)), source('r-pasta', 'Creamy pasta', grams(150))],
});
export const OLIVES = item('p-olives', 'Olives', C.vegetables, { isManual: true });
// The recipe vanished after the add: the source has no slug or title, but its copied amount still counts in the total.
export const SALMON = item('p-salmon', 'Salmon', C.meatAndFish, { total: grams(300), sources: [goneSource('r-gone', grams(300))] });
export const CHICKEN = item('p-chicken', 'Chicken breast', C.meatAndFish, {
  sources: [source('r-lemon', 'Lemon chicken', grams(400)), source('r-stew', 'Stew', tablespoons(2))],
});
export const FLOUR = item('p-flour', 'Flour', C.pantry, {
  isPantryStaple: true,
  isManual: true,
  total: grams(500),
  sources: [source('r-bread', 'Bread', grams(500))],
});
export const SPICE = item('p-spice', 'Mystery spice', C.unclassified, { sources: [source('r-soup', 'Tomato soup', toTaste)] });

/** One of every kind: all five groups, a checked item, a manual item, a vanished recipe, mixed units, no amount. */
export const RICH_ITEMS: ShoppingListItemDto[] = [MILK, BUTTER, TOMATO, OLIVES, SALMON, CHICKEN, FLOUR, SPICE];
