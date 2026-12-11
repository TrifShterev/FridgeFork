// Pure helpers for the shop-missing-products flow: grouping, the include/leave-out rule, link re-check, the "opened" marks.
import type { TFunction } from 'i18next';
import type { ShoppingBasketItemDto } from '../../api/generated/model/shoppingBasketItemDto';
import { isApiError } from '../../api/problem';
import { formatAmount, formatQuantity } from '../../lib/quantity';
import { readSessionString, writeSessionString } from '../../lib/storage';
import { safeHttpsUrl } from '../../ui/format';

/** Ready = a pack estimate exists; checkPack = an amount but no comparable pack; noAmount = nothing to compare. */
export type BasketGroup = 'ready' | 'checkPack' | 'noAmount';

export const BASKET_GROUPS: readonly BasketGroup[] = ['ready', 'checkPack', 'noAmount'];

export function groupOf(item: ShoppingBasketItemDto): BasketGroup {
  if (item.toBuy === null) return 'noAmount';
  return item.packEstimate === null ? 'checkPack' : 'ready';
}

export function groupBasket(items: readonly ShoppingBasketItemDto[]): { group: BasketGroup; items: ShoppingBasketItemDto[] }[] {
  return BASKET_GROUPS.map((group) => ({ group, items: items.filter((item) => groupOf(item) === group) })).filter((entry) => entry.items.length > 0);
}

/** Pantry staples start left out (the user checks the pantry); everything else starts in. An override is the user's own choice. */
export function isIncluded(item: ShoppingBasketItemDto, overrides: ReadonlyMap<string, boolean>): boolean {
  return overrides.get(item.productId) ?? !item.isPantryStaple;
}

/** The search term to show and share: the session edit, or the server's term. */
export function termOf(item: ShoppingBasketItemDto, edits: ReadonlyMap<string, string>): string {
  const edited = edits.get(item.productId)?.trim();
  return edited === undefined || edited === '' ? item.searchTerm : edited;
}

/**
 * The server builds every link from an Admin-validated template. The client re-checks it anyway: https only, and the
 * host must be the retailer's own host. Anything else renders no link.
 */
export function retailerLink(href: string | null, homeUrl: string): string | null {
  const url = safeHttpsUrl(href);
  const home = safeHttpsUrl(homeUrl);
  if (url === null || home === null) return null;
  return new URL(url).hostname === new URL(home).hostname ? url : null;
}

/** encodeURIComponent plus `!'()*`, matching the server's Uri.EscapeDataString. */
function encodeTerm(term: string): string {
  return encodeURIComponent(term).replace(/[!'()*]/g, (c) => `%${c.charCodeAt(0).toString(16).toUpperCase()}`);
}

/** The shop search link for a word the user edited: the server's template with `{q}` replaced. Null without a template. */
export function searchLinkFor(template: string | null | undefined, term: string): string | null {
  if (template === null || template === undefined) return null;
  return template.replace('{q}', () => encodeTerm(term.trim()));
}

/** The link to open for an item: the server's link, or the template filled with the edited word. Re-checked as any link. */
export function itemSearchLink(
  item: ShoppingBasketItemDto,
  edits: ReadonlyMap<string, string>,
  template: string | null | undefined,
  homeUrl: string,
): string | null {
  const edited = edits.get(item.productId)?.trim();
  const isEdited = edited !== undefined && edited !== '' && edited !== item.searchTerm;
  // undefined = field absent (API older than the web): fall back to the server's link for the suggested word.
  const edit = template === undefined ? item.links.search : searchLinkFor(template, edited ?? '');
  return retailerLink(isEdited ? edit : item.links.search, homeUrl);
}

export type BasketErrorKind = 'requiresPro' | 'disabled' | 'notFound' | 'other';

export function basketErrorKind(error: unknown): BasketErrorKind {
  if (!isApiError(error)) return 'other';
  if (error.problem.code === 'feature-requires-pro') return 'requiresPro';
  if (error.problem.code === 'feature-disabled') return 'disabled';
  if (error.status === 404) return 'notFound';
  return 'other';
}

const OPENED_KEY = 'ff.shopBasket.opened.v1';

type OpenedMap = Record<string, string[]>;

function readAll(): OpenedMap {
  const raw = readSessionString(OPENED_KEY);
  if (raw === null) return {};
  try {
    const parsed: unknown = JSON.parse(raw);
    if (typeof parsed !== 'object' || parsed === null) return {};
    const result: OpenedMap = {};
    for (const [shop, ids] of Object.entries(parsed)) {
      if (Array.isArray(ids)) result[shop] = ids.filter((id): id is string => typeof id === 'string');
    }
    return result;
  } catch {
    return {};
  }
}

/** Products the user already opened at this shop in this browser tab session. */
export function readOpened(shopCode: string): ReadonlySet<string> {
  return new Set(readAll()[shopCode] ?? []);
}

export function markOpened(shopCode: string, productId: string): void {
  const all = readAll();
  const ids = new Set(all[shopCode] ?? []);
  ids.add(productId);
  all[shopCode] = [...ids];
  // Unavailable storage only loses the mark, which is a convenience.
  writeSessionString(OPENED_KEY, JSON.stringify(all));
}

/** "≈ 2 × 400 g, typical pack": packs times the typical pack. Empty for rows without an estimate. */
export function packText(t: TFunction, lang: string, item: ShoppingBasketItemDto): string {
  const estimate = item.packEstimate;
  if (estimate === null) return '';
  return t('shoppingBasket.review.pack', { packs: formatAmount(lang, estimate.packs), pack: formatQuantity(t, lang, estimate.pack) });
}
