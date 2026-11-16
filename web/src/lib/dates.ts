/** Calendar dates as the API sends them: `yyyy-MM-dd`, no time zone. Everything here works in local time. */

function pad(value: number): string {
  return String(value).padStart(2, '0');
}

export function toIsoDate(date: Date): string {
  return `${String(date.getFullYear())}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
}

export function todayIso(): string {
  return toIsoDate(new Date());
}

/** Today plus `years`, as `yyyy-MM-dd`. */
export function inYearsIso(years: number): string {
  const date = new Date();
  date.setFullYear(date.getFullYear() + years);
  return toIsoDate(date);
}

// Hoisted: compiled once (js-hoist-regexp).
const ISO_DATE = /^(\d{4})-(\d{2})-(\d{2})$/;

export function parseIsoDate(iso: string): Date | null {
  const match = ISO_DATE.exec(iso);
  if (!match) return null;
  const date = new Date(Number(match[1]), Number(match[2]) - 1, Number(match[3]));
  return Number.isNaN(date.getTime()) ? null : date;
}

/** "2026-11-15" → "15 Nov 2026" in the UI language (empty text for an unparsable value). */
export function formatIsoDate(locale: string, iso: string): string {
  const date = parseIsoDate(iso);
  return date ? new Intl.DateTimeFormat(locale, { dateStyle: 'medium' }).format(date) : '';
}

/** True when the date is before today. */
export function isBeforeToday(iso: string): boolean {
  return iso < todayIso();
}
