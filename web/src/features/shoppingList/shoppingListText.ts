// Text builders for the shopping list: the copy-as-text export and the "added" summary. Pure, tested directly.
import type { TFunction } from 'i18next';
import type { AddShoppingListItemsResponse } from '../../api/generated/model/addShoppingListItemsResponse';
import type { ShoppingListItemDto } from '../../api/generated/model/shoppingListItemDto';
import { amountLabel, groupItems } from './shoppingListModel';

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
      return amount === '' ? `- ${item.name}` : `- ${item.name}${SEPARATOR}${amount}`;
    });
    return [t(`category.${category}`), ...lines].join('\n');
  });
  return [t('shoppingList.title'), ...blocks].join('\n\n');
}

/**
 * "3 products added · 1 already on list" for an add that went through. When nothing new landed (everything was
 * on the list already) it says so in one sentence. `trimmedTo` appends the "only the first N were added" note.
 */
export function addSummary(t: TFunction, result: AddShoppingListItemsResponse, trimmedTo?: number): string {
  const changed = result.added + result.updated;
  const parts =
    changed === 0
      ? [t('shoppingList.toastNothing')]
      : [
          result.added > 0 ? t('shoppingList.toastAdded', { count: result.added }) : '',
          result.updated > 0 ? t('shoppingList.toastUpdated', { count: result.updated }) : '',
          result.alreadyOnList > 0 ? t('shoppingList.toastAlready', { count: result.alreadyOnList }) : '',
        ].filter((part) => part !== '');
  const summary = parts.join(SEPARATOR);
  return trimmedTo === undefined ? summary : `${summary}. ${t('shoppingList.trimmed', { count: trimmedTo })}`;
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
