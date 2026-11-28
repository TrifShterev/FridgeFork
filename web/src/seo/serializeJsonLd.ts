/**
 * Serialises structured data for a `<script type="application/ld+json">`. Escapes `<`, `>`, `&`, U+2028 and U+2029
 * as six-character JSON escapes so the text can never close the script tag; `JSON.parse` still round-trips it.
 */
const LS = String.fromCharCode(0x2028);
const PS = String.fromCharCode(0x2029);

const ESCAPES: Record<string, string> = {
  '<': '\\u003c',
  '>': '\\u003e',
  '&': '\\u0026',
  [LS]: '\\u2028',
  [PS]: '\\u2029',
};

const UNSAFE = new RegExp(`[<>&${LS}${PS}]`, 'g');

export function serializeJsonLd(data: unknown): string {
  // JSON.stringify returns undefined at runtime for undefined, functions and symbols, although it is typed as string.
  const json = JSON.stringify(data) as string | undefined;
  return (json ?? 'null').replace(UNSAFE, (ch) => ESCAPES[ch] ?? ch);
}
