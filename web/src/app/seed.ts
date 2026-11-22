import type { QueryClient } from '@tanstack/react-query';

/** Id of the JSON block an edge Function writes into the page (see src/prerender/assemble.ts). */
const SEED_ID = 'ff-seed';

interface SeedEntry {
  k: unknown[];
  d: unknown;
}

function isSeedEntry(value: unknown): value is SeedEntry {
  if (typeof value !== 'object' || value === null) return false;
  const { k } = value as { k?: unknown };
  // Only API query keys: the block is data, never a way to write arbitrary cache entries.
  return Array.isArray(k) && typeof k[0] === 'string' && (k[0].startsWith('/api/v1/') || k[0].startsWith('ff:'));
}

/**
 * Puts the data the edge Function rendered the page from into the query cache before the first render, so the page the
 * visitor already sees is not fetched again (no `hydrateRoot`: React renders the page itself). Missing or broken seed
 * data is ignored; the queries then simply load as usual. Entries are stored as fresh (their age is "now").
 */
export function applySeed(client: QueryClient): void {
  const element = document.getElementById(SEED_ID);
  if (!element) return;
  try {
    const entries = JSON.parse(element.textContent) as unknown;
    if (Array.isArray(entries)) {
      for (const entry of entries as unknown[]) {
        if (isSeedEntry(entry)) client.setQueryData(entry.k, entry.d);
      }
    }
  } catch {
    // Not valid JSON: nothing to seed.
  }
  element.remove();
}
