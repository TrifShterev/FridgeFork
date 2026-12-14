/**
 * The spin rounds a signed-in user has reached, kept in localStorage so a remount, reload or new tab continues from the
 * round the user was on. The server counts a round once and replays rounds already reached for free, so asking for rounds
 * 1..n again after a reset would never move the quota counter.
 */
import { readString, writeString } from '../../lib/storage';

export interface SpinRounds {
  scope: string;
  recipes: number;
  menus: number;
  maxRecipes: number;
  maxMenus: number;
}

interface StoredRounds extends SpinRounds {
  savedAt: number;
}

const KEY = 'ff.spinRounds.v1';
/** The spin quota window: an older entry no longer says anything about what was charged. */
const WINDOW_MS = 24 * 60 * 60 * 1000;

export function emptySpinRounds(scope: string): SpinRounds {
  return { scope, recipes: 0, menus: 0, maxRecipes: 0, maxMenus: 0 };
}

function readAll(): Record<string, StoredRounds> {
  try {
    const raw = readString(KEY);
    if (raw === null) return {};
    const parsed: unknown = JSON.parse(raw);
    return typeof parsed === 'object' && parsed !== null && !Array.isArray(parsed) ? (parsed as Record<string, StoredRounds>) : {};
  } catch {
    return {};
  }
}

function count(value: unknown): number {
  return typeof value === 'number' && Number.isInteger(value) && value >= 0 && value <= 20 ? value : 0;
}

/** The saved rounds of this owner for this scope, or zeros (no owner, other scope, too old, unreadable storage). */
export function loadSpinRounds(owner: string | null, scope: string): SpinRounds {
  if (owner === null) return emptySpinRounds(scope);
  const entry = readAll()[owner];
  if (
    typeof entry !== 'object' ||
    entry.scope !== scope ||
    typeof entry.savedAt !== 'number' ||
    Date.now() - entry.savedAt > WINDOW_MS
  ) {
    return emptySpinRounds(scope);
  }
  return { scope, recipes: count(entry.recipes), menus: count(entry.menus), maxRecipes: count(entry.maxRecipes), maxMenus: count(entry.maxMenus) };
}

/** Keeps only the latest scope of this owner. */
export function saveSpinRounds(owner: string, rounds: SpinRounds): void {
  try {
    const all = readAll();
    all[owner] = { ...rounds, savedAt: Date.now() };
    writeString(KEY, JSON.stringify(all));
  } catch {
    // Storage is blocked or full: the rounds then live only in memory.
  }
}
