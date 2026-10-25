/** Joins class names, skipping falsy parts (CSS Module lookups can be undefined). */
export function cx(...parts: (string | false | null | undefined)[]): string {
  return parts.filter(Boolean).join(' ');
}
