import type { TFunction } from 'i18next';
import type { QuantityDto } from '../api/generated/model/quantityDto';
import { Unit } from '../api/generated/model/unit';

/** Units whose label is shown after the amount; `piece` and `unspecified` show the bare number. */
const BARE_UNITS: ReadonlySet<Unit> = new Set([Unit.piece, Unit.unspecified]);

// Hoisted: compiled once (js-hoist-regexp).
const AMOUNT_PATTERN = /^\s*(\d+(?:[.,]\d+)?)\s*([\p{L}.]+)?\s*$/u;

/** Typed unit abbreviations (all three UI languages) → API unit. Lower-case, no trailing dot. */
const UNIT_ALIASES: Readonly<Record<string, Unit>> = {
  g: Unit.gram,
  gr: Unit.gram,
  'г': Unit.gram,
  'гр': Unit.gram,
  kg: Unit.kilogram,
  'кг': Unit.kilogram,
  ml: Unit.millilitre,
  'мл': Unit.millilitre,
  l: Unit.litre,
  lt: Unit.litre,
  'л': Unit.litre,
  tsp: Unit.teaspoon,
  tl: Unit.teaspoon,
  'чл': Unit.teaspoon,
  'ч.л': Unit.teaspoon,
  tbsp: Unit.tablespoon,
  rkl: Unit.tablespoon,
  'сл': Unit.tablespoon,
  'с.л': Unit.tablespoon,
  pcs: Unit.piece,
  pc: Unit.piece,
  kpl: Unit.piece,
  'бр': Unit.piece,
};

const MAX_AMOUNT = 100_000;

/**
 * Parses what a guest types in the amount field: "200 g", "1,5 kg", "6". A bare number means pieces.
 * Returns `undefined` for an empty field (no quantity) and `null` when the text cannot be understood.
 */
export function parseQuantity(text: string): QuantityDto | undefined | null {
  if (text.trim() === '') return undefined;
  const match = AMOUNT_PATTERN.exec(text);
  if (!match) return null;
  const amount = Number((match[1] ?? '').replace(',', '.'));
  if (!Number.isFinite(amount) || amount <= 0 || amount > MAX_AMOUNT) return null;
  const alias = (match[2] ?? '').toLowerCase().replace(/\.$/, '');
  if (alias === '') return { unit: Unit.piece, amount };
  const unit = UNIT_ALIASES[alias];
  return unit === undefined ? null : { unit, amount };
}

/** Number text in the UI language, at most two decimals ("1,5" in Bulgarian and Finnish). */
export function formatAmount(lang: string, amount: number): string {
  return new Intl.NumberFormat(lang, { maximumFractionDigits: 2 }).format(amount);
}

/**
 * "200 g", "2–3 tbsp", "6", "to taste". Returns '' when there is nothing to show.
 * Texts come from the `unit.*` strings, so every language is covered.
 */
export function formatQuantity(t: TFunction, lang: string, quantity: QuantityDto | null | undefined): string {
  if (!quantity) return '';
  if (quantity.unit === Unit.toTaste) return t('unit.toTaste');
  const { amount, amountMax } = quantity;
  if (amount === null || amount === undefined) return quantity.unit === Unit.unspecified ? '' : t(`unit.${quantity.unit}`);
  const range =
    amountMax !== null && amountMax !== undefined && amountMax > amount
      ? `${formatAmount(lang, amount)}–${formatAmount(lang, amountMax)}`
      : formatAmount(lang, amount);
  return BARE_UNITS.has(quantity.unit) ? range : `${range} ${t(`unit.${quantity.unit}`)}`;
}

/** True when the quantity carries a number (not "to taste" or "as needed"). */
export function hasAmount(quantity: QuantityDto | null | undefined): quantity is QuantityDto & { amount: number } {
  return quantity !== null && quantity !== undefined && typeof quantity.amount === 'number';
}

/**
 * Adds two amounts of the same unit (ranges add their bounds). Returns `undefined` when they cannot be added:
 * different units (spoons and cups are never converted here) or an amount missing on either side.
 */
export function addQuantities(a: QuantityDto, b: QuantityDto): QuantityDto | undefined {
  if (a.unit !== b.unit || !hasAmount(a) || !hasAmount(b)) return undefined;
  const low = a.amount + b.amount;
  const high = (a.amountMax ?? a.amount) + (b.amountMax ?? b.amount);
  return high > low ? { unit: a.unit, amount: low, amountMax: high } : { unit: a.unit, amount: low };
}
