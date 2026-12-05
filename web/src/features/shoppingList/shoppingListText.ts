// Text builders for the shopping list: the copy-as-text export and the "added" summary. Pure, tested directly.
import type { TFunction } from 'i18next';
import type { AddShoppingListItemsResponse } from '../../api/generated/model/addShoppingListItemsResponse';
import type { ShoppingListItemDto } from '../../api/generated/model/shoppingListItemDto';
import { formatQuantity } from '../../lib/quantity';
import { amountLabel, groupItems, isCovered } from './shoppingListModel';

const SEPARATOR = ' · ';

/**
 * The products still to buy as plain text, grouped by category:
 *
 *     Shopping list
 *
 *     Vegetables
 *     - Onion · 2
 *     - Tomato
 *
 * Returns '' when everything is bought (or the list is empty), so the caller can say there is nothing to copy.
 */
export function formatShoppingListText(t: TFunction, lang: string, items: readonly ShoppingListItemDto[]): string {
  const open = items.filter((item) => !item.isChecked);
  if (open.length === 0) return '';
  const blocks = groupItems(open).map(({ category, items: group }) => {
    const lines = group.map((item) => {
      const amount = amountLabel(t, lang, item);
      if (isCovered(item)) return `- ${item.name}${SEPARATOR}${t('shoppingList.coveredByFridge')}`;
      const note = item.inFridge ? ` (${t('shoppingList.inFridgeNote', { amount: formatQuantity(t, lang, item.inFridge) })})` : '';
      return amount === '' ? `- ${item.name}${note}` : `- ${item.name}${SEPARATOR}${amount}${note}`;
    });
    return [t(`category.${category}`), ...lines].join('\n');
  });
  return [t('shoppingList.title'), ...blocks].join('\n\n');
}

/**
 * "3 products added · 1 already on list · 2 in your fridge" for an add that went through. When nothing new landed
 * it says so in one sentence: everything in the fridge, or everything already on the list.
 */
export function addSummary(t: TFunction, result: AddShoppingListItemsResponse): string {
  const changed = result.added + result.updated;
  const inFridge = result.inFridgeCount;
  if (changed + result.alreadyOnList === 0 && inFridge > 0) return t('shoppingList.toastAllInFridge');
  const parts =
    changed === 0
      ? [t('shoppingList.toastNothing')]
      : [
          result.added > 0 ? t('shoppingList.toastAdded', { count: result.added }) : '',
          result.updated > 0 ? t('shoppingList.toastUpdated', { count: result.updated }) : '',
          result.alreadyOnList > 0 ? t('shoppingList.toastAlready', { count: result.alreadyOnList }) : '',
          result.partlyInFridgeCount > 0 ? t('shoppingList.toastPartlyInFridge', { count: result.partlyInFridgeCount }) : '',
          inFridge > 0 ? t('shoppingList.toastInFridge', { count: inFridge }) : '',
        ].filter((part) => part !== '');
  return parts.join(SEPARATOR);
}

const PLACEHOLDER = '\u0001';

/**
 * Renders a translation that has a `{{name}}` slot for something that is not text (a link): the string comes back
 * split around the slot, so the caller can put the element between the two halves.
 */
export function splitAroundSlot(render: (slot: string) => string): [before: string, after: string] {
  const text = render(PLACEHOLDER);
  const at = text.indexOf(PLACEHOLDER);
  return at < 0 ? [text, ''] : [text.slice(0, at), text.slice(at + PLACEHOLDER.length)];
}

export interface ShopListLine {
  /** What to search for at the shop (the session-edited term, or the server's). */
  term: string;
  /** "2 × 400 g" or "1 l", already formatted; '' when there is no amount. */
  amount: string;
}

/**
 * The products picked for a shop as plain text: a title with the shop, one line per product. No prices, no links.
 *
 *     Shopping list · K-Ruoka
 *     - milk · 1 l
 */
export function formatShopListText(t: TFunction, shopName: string, lines: readonly ShopListLine[]): string {
  if (lines.length === 0) return '';
  const rows = lines.map((line) => (line.amount === '' ? `- ${line.term}` : `- ${line.term}${SEPARATOR}${line.amount}`));
  return [`${t('shoppingList.title')}${SEPARATOR}${shopName}`, ...rows].join('\n');
}
