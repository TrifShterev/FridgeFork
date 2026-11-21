import { useSyncExternalStore } from 'react';
import type { ProductCategory } from '../../api/generated/model/productCategory';
import type { ProductDto } from '../../api/generated/model/productDto';
import type { QuantityDto } from '../../api/generated/model/quantityDto';
import { addQuantities } from '../../lib/quantity';
import { readVersioned, removeKey, writeVersioned } from '../../lib/storage';
import { PRODUCT_CATEGORIES } from '../../ui/catalogue';

/** One product in the guest fridge. Name and category are a snapshot so the panel renders without a request. */
export interface FridgeItem {
  productId: string;
  name: string;
  category: ProductCategory;
  isPantryStaple: boolean;
  quantity?: QuantityDto;
  /** yyyy-MM-dd. Signed-in fridge only: the guest store never sets it. */
  expiresOn?: string;
}

export interface FridgeState {
  /** Random id for this browser (never an account id); used when the fridge is uploaded after sign-up. */
  clientId: string;
  items: readonly FridgeItem[];
}

/** The API accepts at most 100 products per request. */
export const MAX_FRIDGE_ITEMS = 100;

const STORAGE_KEY = 'ff.fridge';
/** Bump when the stored shape changes; older data is dropped (see readVersioned). */
const SCHEMA_VERSION = 1;

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null;
}

function isQuantity(value: unknown): value is QuantityDto {
  return isRecord(value) && typeof value.unit === 'string';
}

function isItem(value: unknown): value is FridgeItem {
  return (
    isRecord(value) &&
    typeof value.productId === 'string' &&
    typeof value.name === 'string' &&
    typeof value.category === 'string' &&
    (PRODUCT_CATEGORIES as readonly string[]).includes(value.category) &&
    typeof value.isPantryStaple === 'boolean' &&
    (value.quantity === undefined || isQuantity(value.quantity))
  );
}

function isState(value: unknown): value is FridgeState {
  return isRecord(value) && typeof value.clientId === 'string' && Array.isArray(value.items) && value.items.every(isItem);
}

function newClientId(): string {
  if (typeof crypto.randomUUID === 'function') return crypto.randomUUID();
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  return Array.from(bytes, (byte) => byte.toString(16).padStart(2, '0')).join('');
}

// Cached in memory: storage is read once per page load (js-cache-storage) and on cross-tab changes.
let state: FridgeState | null = null;
const listeners = new Set<() => void>();

function load(): FridgeState {
  const stored = readVersioned(STORAGE_KEY, SCHEMA_VERSION, isState);
  const loaded: FridgeState = stored ?? { clientId: newClientId(), items: [] };
  if (stored === null) writeVersioned(STORAGE_KEY, SCHEMA_VERSION, loaded);
  return loaded;
}

export function getFridge(): FridgeState {
  state ??= load();
  return state;
}

function commit(next: FridgeState): void {
  state = next;
  writeVersioned(STORAGE_KEY, SCHEMA_VERSION, next);
  for (const listener of listeners) listener();
}

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  const onStorage = (event: StorageEvent) => {
    if (event.key !== STORAGE_KEY) return;
    state = null; // another tab changed it: re-read on the next snapshot
    listener();
  };
  window.addEventListener('storage', onStorage);
  return () => {
    listeners.delete(listener);
    window.removeEventListener('storage', onStorage);
  };
}

/** Adds a product (or updates its amount when it is already there). Returns false when the fridge is full. */
export function addProduct(product: ProductDto, quantity?: QuantityDto): boolean {
  const current = getFridge();
  const existing = current.items.find((item) => item.productId === product.id);
  if (!existing && current.items.length >= MAX_FRIDGE_ITEMS) return false;
  const merged = quantity ?? existing?.quantity;
  const item: FridgeItem = {
    productId: product.id,
    name: product.name,
    category: product.category,
    isPantryStaple: product.isPantryStaple,
    ...(merged ? { quantity: merged } : {}),
  };
  const items = existing
    ? current.items.map((candidate) => (candidate.productId === product.id ? item : candidate))
    : [...current.items, item];
  commit({ ...current, items });
  return true;
}

export interface BoughtProductsResult {
  /** Product ids now in the fridge (added, or merged into what was there). */
  moved: string[];
  /** Product ids left out because the fridge is full. */
  skipped: string[];
}

/**
 * Merges bought shopping-list products into a fridge. Products already there keep their place; the amounts are
 * added only when the units match, otherwise the fridge amount stays. Respects `max`. Pure: used by the guest
 * store and by the signed-in fridge (which sends the summed amounts, because the server replaces).
 */
export function mergeBought(current: readonly FridgeItem[], bought: readonly FridgeItem[], max: number): BoughtMerge {
  const items = [...current];
  const positions = new Map(items.map((item, position) => [item.productId, position]));
  const moved: string[] = [];
  const skipped: string[] = [];
  for (const incoming of bought) {
    const position = positions.get(incoming.productId);
    const existing = position === undefined ? undefined : items[position];
    if (position !== undefined && existing) {
      const sum = existing.quantity && incoming.quantity ? addQuantities(existing.quantity, incoming.quantity) : undefined;
      const quantity = sum ?? existing.quantity ?? incoming.quantity;
      items[position] = quantity ? { ...existing, quantity } : existing;
      moved.push(incoming.productId);
    } else if (items.length >= max) {
      skipped.push(incoming.productId);
    } else {
      positions.set(incoming.productId, items.length);
      items.push(incoming);
      moved.push(incoming.productId);
    }
  }
  return { items, moved, skipped };
}

export interface BoughtMerge extends BoughtProductsResult {
  items: FridgeItem[];
}

/** Puts bought shopping-list products into the guest fridge in one write. */
export function addBoughtProducts(bought: readonly FridgeItem[]): BoughtProductsResult {
  const current = getFridge();
  const { items, moved, skipped } = mergeBought(current.items, bought, MAX_FRIDGE_ITEMS);
  if (moved.length > 0) commit({ ...current, items });
  return { moved, skipped };
}

export function removeProduct(productId: string): void {
  const current = getFridge();
  commit({ ...current, items: current.items.filter((item) => item.productId !== productId) });
}

/** Drops several products at once (the part of a guest fridge that reached the account). */
export function removeProducts(productIds: ReadonlySet<string>): void {
  const current = getFridge();
  commit({ ...current, items: current.items.filter((item) => !productIds.has(item.productId)) });
}

/** Puts back items removed by "Clear all" (Undo): they go first, in their old order; products added since stay. */
export function restoreProducts(previous: readonly FridgeItem[]): void {
  const current = getFridge();
  const have = new Set(current.items.map((item) => item.productId));
  const items = [...previous.filter((item) => !have.has(item.productId)), ...current.items].slice(0, MAX_FRIDGE_ITEMS);
  commit({ ...current, items });
}

export function clearFridge(): void {
  commit({ ...getFridge(), items: [] });
}

/** Forgets the fridge and the client id (for sign-out on a shared device, and for tests). */
export function resetFridgeStorage(): void {
  state = null;
  removeKey(STORAGE_KEY);
  for (const listener of listeners) listener();
}

/** The guest fridge, live. Re-renders on every change, including from another tab. */
export function useGuestFridge(): FridgeState {
  return useSyncExternalStore(subscribe, getFridge, getFridge);
}
