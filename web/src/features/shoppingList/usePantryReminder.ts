import { useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { useTranslation } from 'react-i18next';
import {
  getGetShoppingListQueryKey,
  getPreviewShoppingListMissingQueryKey,
  useRemoveShoppingListItems,
} from '../../api/generated/endpoints/me/me';
import type { PantryStapleAddedDto } from '../../api/generated/model/pantryStapleAddedDto';
import { useLanguage } from '../../i18n/useLanguage';
import { useToast } from '../../ui/Toast/toastContext';
import { SHOPPING_LIST_SCOPE, useShoppingListFailure } from './useShoppingList';

/**
 * After a bulk "add missing", reminds the user which pantry staples (salt, oil) came along, with a "Remove them"
 * button. Call the returned function with the response's `pantryStaplesAdded`; null or empty does nothing.
 * The toast is a polite live region, stays at least 10 s (the action makes it sticky) and holds no focus.
 */
export function usePantryReminder(): (added: readonly PantryStapleAddedDto[] | null | undefined) => void {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const fail = useShoppingListFailure();
  const { mutateAsync: removeMany } = useRemoveShoppingListItems({ mutation: { scope: SHOPPING_LIST_SCOPE } });

  return useCallback(
    (added) => {
      if (!added || added.length === 0) return;
      const names = new Intl.ListFormat(lang, { style: 'long', type: 'conjunction' }).format(added.map((item) => item.name));
      const productIds = [...new Set(added.map((item) => item.productId))];
      toast.show({
        message: t('shoppingList.pantryAdded', { count: added.length, names }),
        tone: 'info',
        durationMs: 12_000,
        action: {
          label: t('shoppingList.pantryRemoveThem'),
          onClick: () => {
            removeMany({ data: { productIds } })
              .then(() => {
                void queryClient.invalidateQueries({ queryKey: getGetShoppingListQueryKey() });
                void queryClient.invalidateQueries({ queryKey: getPreviewShoppingListMissingQueryKey() });
                toast.show({
                  message: t('shoppingList.pantryRemoved', { count: productIds.length }),
                  tone: 'success',
                  'data-cy': 'shopping-list-pantry-removed-toast',
                });
              })
              .catch((error: unknown) => {
                fail(error);
              });
          },
          'data-cy': 'shopping-list-pantry-remove-them',
        },
        'data-cy': 'shopping-list-pantry-toast',
      });
    },
    [fail, lang, queryClient, removeMany, t, toast],
  );
}
