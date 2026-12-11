// Fixtures of the Smart Shopping Basket for component specs (no network). Owner: qa-test.
// Names are plain English test data; the labels around them come from the real i18n bundles.
import type { AdminRetailerDto } from '../../src/api/generated/model/adminRetailerDto';
import { Language } from '../../src/api/generated/model/language';
import type { QuantityDto } from '../../src/api/generated/model/quantityDto';
import { ProductCategory } from '../../src/api/generated/model/productCategory';
import { RetailerCapability } from '../../src/api/generated/model/retailerCapability';
import { RetailerKind } from '../../src/api/generated/model/retailerKind';
import { RetailerVisibility } from '../../src/api/generated/model/retailerVisibility';
import type { ShopRetailerDto } from '../../src/api/generated/model/shopRetailerDto';
import type { ShopRetailersResponse } from '../../src/api/generated/model/shopRetailersResponse';
import type { ShoppingBasketItemDto } from '../../src/api/generated/model/shoppingBasketItemDto';
import type { ShoppingBasketResponse } from '../../src/api/generated/model/shoppingBasketResponse';
import { Unit } from '../../src/api/generated/model/unit';

export const SHOP_HOME = 'https://shop.e2e.test/';

export function shop(code: string, name: string, kind: RetailerKind = RetailerKind.consumer, homeUrl = `https://${code}.e2e.test/`): ShopRetailerDto {
  return { code, name, countryCode: 'FI', kind, homeUrl, searchLanguage: Language.fi, capabilities: [RetailerCapability.searchLink] };
}

export const SHOP_A = shop('shop-a', 'Shop A');
export const SHOP_B = shop('shop-b', 'Shop B');
export const WHOLESALE = shop('wholesale', 'Wholesale Co', RetailerKind.wholesale);

export function retailersResponse(partial: Partial<ShopRetailersResponse> = {}): ShopRetailersResponse {
  return { country: 'FI', countries: ['BG', 'FI'], retailers: [SHOP_A, SHOP_B, WHOLESALE], preferredRetailerCode: null, ...partial };
}

export const grams = (amount: number): QuantityDto => ({ unit: Unit.gram, amount });
export const litres = (amount: number): QuantityDto => ({ unit: Unit.litre, amount });

export function basketItem(productId: string, name: string, overrides: Partial<ShoppingBasketItemDto> = {}): ShoppingBasketItemDto {
  return {
    productId,
    name,
    category: ProductCategory.pantry,
    isPantryStaple: false,
    toBuy: grams(350),
    sourceCount: 1,
    searchTerm: `${name.toLowerCase()}-fi`,
    searchTermReviewed: true,
    packEstimate: null,
    links: { search: `https://shop-a.e2e.test/search?q=${encodeURIComponent(`${name.toLowerCase()}-fi`)}`, product: null },
    ...overrides,
  };
}

/** Ready: an amount and a pack estimate. */
export const FLOUR = basketItem('p-flour', 'Flour', {
  toBuy: grams(550),
  packEstimate: { pack: grams(500), packs: 2, buys: { unit: Unit.kilogram, amount: 1 } },
});
/** Check pack size: an amount, no estimate, a suggested (unreviewed) word. */
export const TOMATO = basketItem('p-tomato', 'Tomato', { searchTermReviewed: false });
/** No amount: "to taste" is not a total; a pantry staple. */
export const SALT = basketItem('p-salt', 'Salt', { toBuy: null, isPantryStaple: true });

/** The search template the server sends for Shop A (exactly one `{q}`); null when the retailer has no usable search link. */
export const SHOP_A_TEMPLATE = 'https://shop-a.e2e.test/search?q={q}';

export function basketResponse(items: ShoppingBasketItemDto[], overrides: Partial<ShoppingBasketResponse> = {}): ShoppingBasketResponse {
  return { retailer: SHOP_A, searchUrlTemplate: SHOP_A_TEMPLATE, items, skippedChecked: 0, ...overrides };
}

/** A basket of a retailer whose template failed the server's checks: no template and no item search links. */
export function basketWithoutTemplate(items: ShoppingBasketItemDto[]): ShoppingBasketResponse {
  return basketResponse(
    items.map((item) => ({ ...item, links: { ...item.links, search: null } })),
    { searchUrlTemplate: null },
  );
}

/** A basket from an API older than the web: the `searchUrlTemplate` key is absent (not null). Item links are kept. */
export function basketWithoutTemplateKey(items: ShoppingBasketItemDto[]): ShoppingBasketResponse {
  const basket = basketResponse(items);
  delete (basket as Partial<ShoppingBasketResponse>).searchUrlTemplate;
  return basket;
}

export function adminRetailer(overrides: Partial<AdminRetailerDto> = {}): AdminRetailerDto {
  return {
    id: 'r-1',
    code: 'shop-a',
    name: 'Shop A',
    countryCode: 'FI',
    kind: RetailerKind.consumer,
    visibility: RetailerVisibility.public,
    isEnabled: true,
    sortOrder: 1,
    homeUrl: 'https://shop-a.e2e.test/',
    searchUrlTemplate: 'https://shop-a.e2e.test/search?q={q}',
    productUrlTemplate: null,
    searchLanguage: Language.fi,
    capabilities: [RetailerCapability.searchLink],
    grantCount: 0,
    createdAt: '2026-12-01T10:00:00Z',
    updatedAt: '2026-12-01T10:00:00Z',
    ...overrides,
  };
}
