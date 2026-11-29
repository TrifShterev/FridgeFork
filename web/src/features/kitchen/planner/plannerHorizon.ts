import { todayIso } from '../../../lib/dates';
import { useCapabilities, useCapabilitiesPending } from '../../auth/session';
import { addDays } from './plannerDates';

/** The last day the user's plan can plan on; null = no limit (also while /me is still loading: the server enforces it anyway). */
export function useLastPlannable(): string | null {
  const { plannerDaysAhead } = useCapabilities();
  const pending = useCapabilitiesPending();
  return pending || plannerDaysAhead === null ? null : addDays(todayIso(), plannerDaysAhead);
}

/** True when `date` is past what the plan reaches. */
export function isBeyondHorizon(date: string, lastPlannable: string | null): boolean {
  return lastPlannable !== null && date !== '' && date > lastPlannable;
}
