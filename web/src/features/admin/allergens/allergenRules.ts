/** Cereals that make a product "contain gluten" (the detail codes under `gluten`). */
export const CEREAL_CODES = ['wheat', 'rye', 'barley', 'oats', 'spelt', 'khorasan'] as const;
/** Tree nuts under `nuts`. */
export const NUT_CODES = ['almond', 'hazelnut', 'walnut', 'cashew', 'pecan', 'brazilNut', 'pistachio', 'macadamia'] as const;
/** The 14 EU Annex II categories. */
export const CATEGORY_CODES = ['gluten', 'crustaceans', 'eggs', 'fish', 'peanuts', 'soy', 'milk', 'nuts', 'celery', 'mustard', 'sesame', 'sulphites', 'lupin', 'molluscs'] as const;

const CEREAL_SET: ReadonlySet<string> = new Set(CEREAL_CODES);
const NUT_SET: ReadonlySet<string> = new Set(NUT_CODES);

/** Toggles a code: a detail code ticks its category; clearing a category clears its details. */
export function toggleAllergen(current: readonly string[], code: string): string[] {
  const next = new Set(current);
  if (next.has(code)) {
    next.delete(code);
    if (code === 'gluten') for (const c of CEREAL_CODES) next.delete(c);
    if (code === 'nuts') for (const n of NUT_CODES) next.delete(n);
  } else {
    next.add(code);
    if (CEREAL_SET.has(code)) next.add('gluten');
    if (NUT_SET.has(code)) next.add('nuts');
  }
  return [...next];
}

/** The category that is ticked without its required detail (the server rejects it), or null. */
export function missingDetail(selected: readonly string[]): 'gluten' | 'nuts' | null {
  if (selected.includes('gluten') && !selected.some((c) => CEREAL_SET.has(c))) return 'gluten';
  if (selected.includes('nuts') && !selected.some((c) => NUT_SET.has(c))) return 'nuts';
  return null;
}
