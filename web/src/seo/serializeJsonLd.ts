/**
 * Serialises structured data for a `<script type="application/ld+json">`. Escapes `<`, `>`, `&`, U+2028 and U+2029
 * so the text can never close the script tag.
 */
export function serializeJsonLd(data: unknown): string {
  // JSON.stringify returns undefined at runtime for undefined, functions and symbols, although it is typed as string.
  const json = JSON.stringify(data) as string | undefined;
  return (json ?? 'null')
    .replaceAll('<', '\u003c')
    .replaceAll('>', '\u003e')
    .replaceAll('&', '\u0026')
    .replaceAll(' ', '\u2028')
    .replaceAll(' ', '\u2029');
}
