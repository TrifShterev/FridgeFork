/** Local-time text for the SnapMyFridge quota reset. The API sends UTC; the user reads their own clock. */

/** "02:00" / "2:00 AM" in the UI language and the user's time zone. Empty text for an unparsable value. */
export function formatResetTime(lang: string, iso: string | undefined): string {
  if (iso === undefined) return '';
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return '';
  return new Intl.DateTimeFormat(lang, { hour: 'numeric', minute: '2-digit' }).format(date);
}

/** "12 Nov 2026, 14:05" for a history row. */
export function formatScanDate(lang: string, iso: string): string {
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return '';
  return new Intl.DateTimeFormat(lang, { dateStyle: 'medium', timeStyle: 'short' }).format(date);
}

/** "Tue, 14 Nov, 14:02" for a history row: weekday, day, month and time in the user's language and time zone. */
export function formatScanStamp(lang: string, iso: string): string {
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return '';
  return new Intl.DateTimeFormat(lang, { weekday: 'short', day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' }).format(date);
}

/** "Fri, 20 Nov" for the polaroid caption on the review step. */
export function formatCaptionDate(lang: string, iso: string): string {
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return '';
  return new Intl.DateTimeFormat(lang, { weekday: 'short', day: 'numeric', month: 'short' }).format(date);
}
