import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { trackShoppingListCreated } from '../../../analytics/events';
import { getGetDashboardQueryKey, getGetShoppingListQueryKey, useAddMyMealPlanToShoppingList } from '../../../api/generated/endpoints/me/me';
import { paths } from '../../../app/paths';
import { useLanguage } from '../../../i18n/useLanguage';
import { useToast } from '../../../ui/Toast/toastContext';
import { usePantryReminder } from '../../shoppingList/usePantryReminder';
import { useKitchenFailure } from '../useKitchenFailure';
import type { DateRange } from './plannerDates';

/** "Add this week to the shopping list": the request for a date range, the refreshed caches and the result toast. */
export function usePlanToShoppingList(): { run: (range: DateRange) => void; pending: boolean } {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const failed = useKitchenFailure();
  const remindPantry = usePantryReminder();
  const toList = useAddMyMealPlanToShoppingList();

  const run = (range: DateRange) => {
    toList.mutate(
      { data: range },
      {
        onSuccess: (result) => {
          trackShoppingListCreated('planner');
          void queryClient.invalidateQueries({ queryKey: getGetShoppingListQueryKey() });
          void queryClient.invalidateQueries({ queryKey: getGetDashboardQueryKey() });
          toast.show({
            message: [
              t('kitchen.planner.listAdded', {
                added: result.added,
                updated: result.updated,
                skipped: result.skippedCount,
                recipes: result.recipeCount,
              }),
              result.partlyInFridgeCount > 0 ? t('kitchen.planner.listPartlyInFridge', { count: result.partlyInFridgeCount }) : '',
              result.inFridgeCount > 0 ? t('kitchen.planner.listInFridge', { count: result.inFridgeCount }) : '',
            ]
              .filter((part) => part !== '')
              .join(' '),
            tone: 'success',
            durationMs: 9000,
            action: { label: t('shoppingList.viewList'), to: paths.shoppingList(lang) },
            'data-cy': 'kitchen-planner-list-toast',
          });
          remindPantry(result.pantryStaplesAdded);
        },
        onError: failed,
      },
    );
  };
  return { run, pending: toList.isPending };
}
