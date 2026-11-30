import type { TFunction } from 'i18next';

/** 75 → "1 h 15 min" (localised units). */
export function formatDuration(t: TFunction, totalMinutes: number): string {
  const minutes = Math.max(0, Math.round(totalMinutes));
  const h = Math.floor(minutes / 60);
  const m = minutes % 60;
  if (h === 0) return t('time.minutes', { m });
  if (m === 0) return t('time.hours', { h });
  return t('time.hoursMinutes', { h, m });
}

/** Accepts only absolute https URLs (AI and web sources must never be http or javascript:). */
export function safeHttpsUrl(value: string | null | undefined): string | null {
  if (!value) return null;
  try {
    const url = new URL(value);
    return url.protocol === 'https:' ? url.href : null;
  } catch {
    return null;
  }
}

/** Checkout redirect: https, or same origin as this app (the Fake provider's local/E2E return page). */
export function safeCheckoutRedirect(value: string | null | undefined): string | null {
  if (!value) return null;
  try {
    const url = new URL(value);
    const ok = url.protocol === 'https:' || (url.protocol === 'http:' && url.origin === window.location.origin);
    return ok ? url.href : null;
  } catch {
    return null;
  }
}

/** "2026-11-01T10:00:00Z" → "1 Nov 2026" in the UI language (empty text for an unparsable value). */
export function formatDate(locale: string, iso: string): string {
  const date = new Date(iso);
  return Number.isNaN(date.getTime()) ? '' : new Intl.DateTimeFormat(locale, { dateStyle: 'medium' }).format(date);
}

/** "2026-11-01T10:00:00Z" → "1 Nov 2026, 10:00" in the UI language (empty text for an unparsable value). */
export function formatDateTime(locale: string, iso: string): string {
  const date = new Date(iso);
  return Number.isNaN(date.getTime())
    ? ''
    : new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeStyle: 'short' }).format(date);
}

const MINUTE_S = 60;
const HOUR_S = 60 * MINUTE_S;
const DAY_S = 24 * HOUR_S;
const MONTH_S = 30 * DAY_S;
const YEAR_S = 365 * DAY_S;

/**
 * "2026-11-01T10:00:00Z" → "2 hours ago" / "yesterday" / "3 months ago" in the UI language, relative to `now`
 * (empty text for an unparsable value). Future times (clock skew) count as "now".
 */
export function formatRelative(locale: string, iso: string, now: number = Date.now()): string {
  const time = new Date(iso).getTime();
  if (Number.isNaN(time)) return '';
  const seconds = Math.max(0, Math.round((now - time) / 1000));
  const rtf = new Intl.RelativeTimeFormat(locale, { numeric: 'auto' });
  if (seconds < MINUTE_S) return rtf.format(0, 'second');
  if (seconds < HOUR_S) return rtf.format(-Math.floor(seconds / MINUTE_S), 'minute');
  if (seconds < DAY_S) return rtf.format(-Math.floor(seconds / HOUR_S), 'hour');
  if (seconds < MONTH_S) return rtf.format(-Math.floor(seconds / DAY_S), 'day');
  if (seconds < YEAR_S) return rtf.format(-Math.floor(seconds / MONTH_S), 'month');
  return rtf.format(-Math.floor(seconds / YEAR_S), 'year');
}
