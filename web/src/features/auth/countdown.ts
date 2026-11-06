import type { TFunction } from 'i18next';

const SECONDS_PER_MINUTE = 60;
const SECONDS_PER_HOUR = 3600;

/** Whole seconds left until a wall-clock deadline (ms since epoch); 0 when there is none or it has passed. */
export function secondsUntil(deadline: number | null): number {
  if (deadline === null) return 0;
  return Math.max(0, Math.ceil((deadline - Date.now()) / 1000));
}

/** A wall-clock deadline `seconds` from now. Call from event handlers, not during render. */
export function deadlineIn(seconds: number): number {
  return Date.now() + Math.max(1, Math.ceil(seconds)) * 1000;
}

/** "m:ss" under one hour, otherwise "Xh Ym" (localised through the shared `time.*` keys). */
export function formatCountdown(t: TFunction, totalSeconds: number): string {
  const seconds = Math.max(0, Math.ceil(totalSeconds));
  if (seconds < SECONDS_PER_HOUR) {
    const minutes = Math.floor(seconds / SECONDS_PER_MINUTE);
    const rest = String(seconds % SECONDS_PER_MINUTE).padStart(2, '0');
    return `${String(minutes)}:${rest}`;
  }
  const totalMinutes = Math.ceil(seconds / SECONDS_PER_MINUTE);
  const h = Math.floor(totalMinutes / SECONDS_PER_MINUTE);
  const m = totalMinutes % SECONDS_PER_MINUTE;
  return m === 0 ? t('time.hours', { h }) : t('time.hoursMinutes', { h, m });
}
