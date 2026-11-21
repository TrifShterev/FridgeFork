import { readString, removeKey, writeString } from '../../lib/storage';

// The My Kitchen shopping list can be collapsed; the choice is remembered in this browser (the lib/storage wrappers
// are try/catch-safe: when storage is blocked the list simply stays expanded).
const KEY = 'ff.kitchen.shoppingListCollapsed.v1';

export function readListCollapsed(): boolean {
  return readString(KEY) === '1';
}

export function writeListCollapsed(collapsed: boolean): void {
  if (collapsed) writeString(KEY, '1');
  else removeKey(KEY);
}
