import { useSyncExternalStore } from 'react';
import { COOKING_TIMES, DEFAULT_COOKING_TIME, type CookingTime } from '../../lib/cookingTime';
import { readVersioned, removeKey, writeVersioned } from '../../lib/storage';

const STORAGE_KEY = 'ff.cookingTime';
/** Bump when the stored shape changes; older data is dropped (see readVersioned). */
const SCHEMA_VERSION = 1;

function isCookingTime(value: unknown): value is CookingTime {
  return typeof value === 'string' && (COOKING_TIMES as readonly string[]).includes(value);
}

// Cached in memory: storage is read once per page load (js-cache-storage) and on cross-tab changes.
let current: CookingTime | null = null;
const listeners = new Set<() => void>();

export function getCookingTime(): CookingTime {
  current ??= readVersioned(STORAGE_KEY, SCHEMA_VERSION, isCookingTime) ?? DEFAULT_COOKING_TIME;
  return current;
}

export function setCookingTime(time: CookingTime): void {
  current = time;
  if (time === DEFAULT_COOKING_TIME) removeKey(STORAGE_KEY);
  else writeVersioned(STORAGE_KEY, SCHEMA_VERSION, time);
  for (const listener of listeners) listener();
}

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  const onStorage = (event: StorageEvent) => {
    if (event.key !== STORAGE_KEY) return;
    current = null; // another tab changed it: re-read on the next snapshot
    listener();
  };
  window.addEventListener('storage', onStorage);
  return () => {
    listeners.delete(listener);
    window.removeEventListener('storage', onStorage);
  };
}

/** Forgets the saved preference (for tests). */
export function resetCookingTimeStorage(): void {
  current = null;
  removeKey(STORAGE_KEY);
  for (const listener of listeners) listener();
}

/** The shared cooking-time choice for home, fridge and results, live (also across tabs). */
export function useCookingTime(): [CookingTime, (time: CookingTime) => void] {
  const time = useSyncExternalStore(subscribe, getCookingTime, getCookingTime);
  return [time, setCookingTime];
}
