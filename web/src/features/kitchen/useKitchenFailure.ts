import { useCallback } from 'react';
import { useTranslation } from 'react-i18next';
import { isApiError } from '../../api/problem';
import { useLanguage } from '../../i18n/useLanguage';
import { formatIsoDate } from '../../lib/dates';
import { useToast } from '../../ui/Toast/toastContext';
import { LIMIT_MESSAGE_KEY } from '../auth/limitMessages';
import { proPath, useNextPlan } from '../pro/useNextPlan';

/**
 * Returns a handler that turns a failed My Kitchen request into a toast: plan limit, plan does not include the feature,
 * planner horizon, full day, full shopping list, vanished item, network, anything else.
 */
export function useKitchenFailure(): (error: unknown) => void {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const nextPlan = useNextPlan();

  return useCallback(
    (error: unknown) => {
      const show = (message: string, withPlans = false) => {
        toast.show({
          message,
          tone: 'error',
          durationMs: withPlans ? 9000 : 6000,
          ...(withPlans ? { action: { label: t('saved.limitAction'), to: proPath(lang, nextPlan) } } : {}),
          'data-cy': 'kitchen-error-toast',
        });
      };
      if (!isApiError(error)) {
        show(t('errors.generic'));
        return;
      }
      const { problem } = error;
      if (error.status === 409 && problem.code === 'saved-limit-reached') {
        const { kind, limit } = problem;
        show(kind === undefined || limit === undefined ? t('saved.limitReached') : t(LIMIT_MESSAGE_KEY[kind], { limit }), true);
      } else if (error.status === 409 && problem.code === 'planner-horizon-exceeded') {
        const { plannerDaysAhead, lastPlannableDate } = problem;
        show(
          plannerDaysAhead === undefined || lastPlannableDate === undefined
            ? t('kitchen.errors.horizonGeneric')
            : t('kitchen.errors.horizon', { days: plannerDaysAhead, date: formatIsoDate(lang, lastPlannableDate) }),
          true,
        );
      } else if (error.status === 409 && problem.code === 'meal-plan-day-full') {
        show(t('kitchen.errors.dayFull'));
      } else if (error.status === 409 && problem.code === 'shopping-list-full') {
        show(problem.limit === undefined ? t('kitchen.errors.listFullGeneric') : t('shoppingList.full', { limit: problem.limit }));
      } else if (error.status === 403) {
        show(t('kitchen.errors.requiresPro'), true);
      } else if (error.status === 404) {
        show(t('kitchen.errors.notFound'));
      } else if (error.status === 401) {
        show(t('errors.sessionExpired'));
      } else if (error.kind === 'network') {
        show(t('errors.network'));
      } else {
        show(t('errors.generic'));
      }
    },
    [lang, nextPlan, t, toast],
  );
}
