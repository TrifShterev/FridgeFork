import { parseIsoDate, toIsoDate, todayIso } from '../../../lib/dates';

export const PLANNER_VIEWS = ['day', 'week', 'month', 'quarter'] as const;
export type PlannerView = (typeof PLANNER_VIEWS)[number];

export const MEAL_SLOTS = ['breakfast', 'lunch', 'dinner', 'snack'] as const;

export function toPlannerView(value: string | null): PlannerView {
  return PLANNER_VIEWS.find((view) => view === value) ?? 'week';
}

/** A valid `yyyy-MM-dd` from the address, else today. */
export function toAnchor(value: string | null): string {
  const date = value === null ? null : parseIsoDate(value);
  return date ? toIsoDate(date) : todayIso();
}

function local(iso: string): Date {
  return parseIsoDate(iso) ?? new Date();
}

export function addDays(iso: string, days: number): string {
  const date = local(iso);
  return toIsoDate(new Date(date.getFullYear(), date.getMonth(), date.getDate() + days));
}

/** The first day of the month, `months` away; the day of month is kept when the target month is long enough. */
export function addMonths(iso: string, months: number): string {
  const date = local(iso);
  const target = new Date(date.getFullYear(), date.getMonth() + months, 1);
  const last = new Date(target.getFullYear(), target.getMonth() + 1, 0).getDate();
  return toIsoDate(new Date(target.getFullYear(), target.getMonth(), Math.min(date.getDate(), last)));
}

/** The Monday of the week that holds the date. */
export function startOfWeek(iso: string): string {
  const date = local(iso);
  const sinceMonday = (date.getDay() + 6) % 7;
  return addDays(iso, -sinceMonday);
}

export function monthStart(iso: string): string {
  const date = local(iso);
  return toIsoDate(new Date(date.getFullYear(), date.getMonth(), 1));
}

export function monthEnd(iso: string): string {
  const date = local(iso);
  return toIsoDate(new Date(date.getFullYear(), date.getMonth() + 1, 0));
}

/** The first day of the first month of the calendar quarter that holds the date. */
export function quarterStart(iso: string): string {
  const date = local(iso);
  return toIsoDate(new Date(date.getFullYear(), Math.floor(date.getMonth() / 3) * 3, 1));
}

/** The first day of each of the three months of the quarter that holds the date. */
export function quarterMonths(iso: string): string[] {
  const first = quarterStart(iso);
  return [first, addMonths(first, 1), addMonths(first, 2)];
}

export interface DateRange {
  from: string;
  to: string;
}

/** The dates to fetch for a view (a quarter is about 92 days, under the API's 100-day cap). */
export function visibleRange(view: PlannerView, anchor: string): DateRange {
  switch (view) {
    case 'day':
      return { from: anchor, to: anchor };
    case 'week': {
      const from = startOfWeek(anchor);
      return { from, to: addDays(from, 6) };
    }
    case 'month':
      return { from: monthStart(anchor), to: monthEnd(anchor) };
    case 'quarter': {
      const months = quarterMonths(anchor);
      return { from: quarterStart(anchor), to: monthEnd(months[2] ?? anchor) };
    }
  }
}

/** The anchor one step before (-1) or after (1) the current one. */
export function stepAnchor(view: PlannerView, anchor: string, direction: 1 | -1): string {
  switch (view) {
    case 'day':
      return addDays(anchor, direction);
    case 'week':
      return addDays(anchor, 7 * direction);
    case 'month':
      return addMonths(anchor, direction);
    case 'quarter':
      return addMonths(anchor, 3 * direction);
  }
}

export function daysOf(range: DateRange): string[] {
  const out: string[] = [];
  for (let day = range.from; day <= range.to; day = addDays(day, 1)) out.push(day);
  return out;
}

/** The weeks of a month, Monday first; days of the neighbouring months are null. */
export function monthWeeks(monthIso: string): (string | null)[][] {
  const first = monthStart(monthIso);
  const last = monthEnd(monthIso);
  const gridStart = startOfWeek(first);
  const weeks: (string | null)[][] = [];
  for (let weekStart = gridStart; weekStart <= last; weekStart = addDays(weekStart, 7)) {
    weeks.push(Array.from({ length: 7 }, (_, index) => {
      const day = addDays(weekStart, index);
      return day >= first && day <= last ? day : null;
    }));
  }
  return weeks;
}

/** Monday-first weekday names ("Mon" / "пн" / "ma"). */
export function weekdayNames(locale: string, width: 'short' | 'narrow'): string[] {
  const formatter = new Intl.DateTimeFormat(locale, { weekday: width });
  // 2024-01-01 was a Monday.
  return Array.from({ length: 7 }, (_, index) => formatter.format(new Date(2024, 0, 1 + index)));
}

export function formatDay(locale: string, iso: string, style: Intl.DateTimeFormatOptions): string {
  return new Intl.DateTimeFormat(locale, style).format(local(iso));
}

/** The title above the calendar: "Wednesday, 18 November 2026", "16 – 22 Nov 2026", "November 2026", "Oct – Dec 2026". */
export function formatRangeTitle(locale: string, view: PlannerView, anchor: string): string {
  switch (view) {
    case 'day':
      return formatDay(locale, anchor, { dateStyle: 'full' });
    case 'week': {
      const { from, to } = visibleRange('week', anchor);
      return new Intl.DateTimeFormat(locale, { dateStyle: 'medium' }).formatRange(local(from), local(to));
    }
    case 'month':
      return formatDay(locale, anchor, { month: 'long', year: 'numeric' });
    case 'quarter': {
      const months = quarterMonths(anchor);
      const first = months[0] ?? anchor;
      const last = months[2] ?? anchor;
      return new Intl.DateTimeFormat(locale, { month: 'long', year: 'numeric' }).formatRange(local(first), local(last));
    }
  }
}

/** "HH:mm:ss" from the API → "HH:mm" for the time field ('' for no time). */
export function toTimeFieldValue(time: string | null | undefined): string {
  return time ? time.slice(0, 5) : '';
}

/** "HH:mm" from the time field → the "HH:mm:00" the API takes (null for no time). */
export function toApiTime(value: string): string | null {
  return /^\d{2}:\d{2}$/.test(value) ? `${value}:00` : null;
}

/** The meal slot a time of day usually belongs to: before 11:00 breakfast, to 15:00 lunch, to 17:30 snack, else dinner. */
export function suggestSlot(value: string): (typeof MEAL_SLOTS)[number] | null {
  const match = /^(\d{2}):(\d{2})/.exec(value);
  if (!match) return null;
  const minutes = Number(match[1]) * 60 + Number(match[2]);
  if (minutes < 11 * 60) return 'breakfast';
  if (minutes < 15 * 60) return 'lunch';
  if (minutes < 17 * 60 + 30) return 'snack';
  return 'dinner';
}

/** An entry's time in the UI language's short format ("18:30" / "6:30 PM"); '' for an entry without a time. */
export function formatEntryTime(locale: string, time: string | null | undefined): string {
  const match = time ? /^(\d{2}):(\d{2})/.exec(time) : null;
  if (!match) return '';
  const date = new Date(2000, 0, 1, Number(match[1]), Number(match[2]));
  return new Intl.DateTimeFormat(locale, { timeStyle: 'short' }).format(date);
}
