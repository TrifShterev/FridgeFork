import { parseIsoDate } from '../../lib/dates';

/** The longest meal-plan range the company API accepts, in days. */
export const MAX_RANGE_DAYS = 100;

export interface DateRange {
  from: string;
  to: string;
}

/** Why a range cannot be sent, or null when it is fine. */
export function rangeProblem(range: DateRange): 'missing' | 'order' | 'long' | null {
  const from = parseIsoDate(range.from);
  const to = parseIsoDate(range.to);
  if (from === null || to === null) return 'missing';
  if (to.getTime() < from.getTime()) return 'order';
  const days = Math.round((to.getTime() - from.getTime()) / 86_400_000) + 1;
  return days > MAX_RANGE_DAYS ? 'long' : null;
}
