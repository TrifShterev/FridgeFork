import { useTranslation } from 'react-i18next';
import { useLanguage } from '../../../i18n/useLanguage';
import { formatIsoDate } from '../../../lib/dates';
import { usePlanLimitsOrUndefined } from '../../../lib/planLimits';
import { useCapabilities } from '../../auth/session';
import { UpsellPrompt } from '../../pro/UpsellPrompt';
import { useNextPlan } from '../../pro/useNextPlan';
import { useLastPlannable } from './plannerHorizon';

/** Inline upgrade prompt for a date beyond the plan's reach: its own days ahead and the next plan's. */
export function PlannerHorizonNotice() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { plannerDaysAhead } = useCapabilities();
  const lastPlannable = useLastPlannable();
  const limits = usePlanLimitsOrUndefined();
  const next = useNextPlan();
  if (lastPlannable === null || plannerDaysAhead === null) return null;
  const nextDays = next === null ? null : (limits?.[next].plannerDaysAhead ?? null);
  const params = { days: plannerDaysAhead, date: formatIsoDate(lang, lastPlannable), nextDays: nextDays ?? 0 };
  return (
    <UpsellPrompt
      role="status"
      message={t(nextDays === null ? 'kitchen.planner.horizonUpsellTop' : 'kitchen.planner.horizonUpsell', params)}
      plan={nextDays === null ? null : next}
      data-cy="kitchen-plan-horizon-upsell"
      ctaDataCy="kitchen-plan-horizon-upsell-cta"
    />
  );
}
