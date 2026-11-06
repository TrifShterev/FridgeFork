/** Only same-app, same-language paths are accepted as a post-login destination (no open redirect). */
export function safeNext(next: string | null, lang: string): string | null {
  if (next === null || !next.startsWith(`/${lang}/`) || next.startsWith('//') || next.includes('\\')) return null;
  return next;
}
