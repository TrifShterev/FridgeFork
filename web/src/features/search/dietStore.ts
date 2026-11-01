import { useSyncExternalStore } from 'react';
import { isDietId, parseDiets, type DietId } from '../../lib/diets';
import { readVersioned, removeKey, writeVersioned } from '../../lib/storage';

const STORAGE_KEY = 'ff.diet';
/** Bump when the stored shape changes; older data is dropped (see readVersioned). */
const SCHEMA_VERSION = 1;

function isDietList(value: unknown): value is DietId[] {
  return Array.isArray(value) && (value as unknown[]).every(isDietId);
}

const NONE: readonly DietId[] = [];

// Cached in memory: storage is read once per page load (js-cache-storage) and on cross-tab changes.
// The array identity only changes on a write, so it is a stable useSyncExternalStore snapshot.
let current: readonly DietId[] | null = null;
const listeners = new Set<() => void>();

export function getDiets(): readonly DietId[] {
  current ??= parseDiets(readVersioned(STORAGE_KEY, SCHEMA_VERSION, isDietList) ?? NONE);
  return current;
}

export function setDiets(diets: readonly DietId[]): void {
  const next = parseDiets(diets);
  current = next;
  if (next.length === 0) removeKey(STORAGE_KEY);
  else writeVersioned(STORAGE_KEY, SCHEMA_VERSION, next);
  for (const listener of listeners) listener();
}

export function addDiet(diet: DietId): void {
  const now = getDiets();
  if (!now.includes(diet)) setDiets([...now, diet]);
}

export function toggleDiet(diet: DietId): void {
  const now = getDiets();
  setDiets(now.includes(diet) ? now.filter((d) => d !== diet) : [...now, diet]);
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
export function resetDietStorage(): void {
  current = null;
  removeKey(STORAGE_KEY);
  for (const listener of listeners) listener();
}

/** The shared diet choice for fridge and results, live (also across tabs). */
export function useDiets(): [readonly DietId[], (diets: readonly DietId[]) => void] {
  const diets = useSyncExternalStore(subscribe, getDiets, getDiets);
  return [diets, setDiets];
}
