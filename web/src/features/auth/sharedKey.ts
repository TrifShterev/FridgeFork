/** Splits the shared key into groups of four for manual entry: "ABCD EFGH ...". */
export function groupKey(sharedKey: string): string {
  return (sharedKey.replace(/\s+/g, '').match(/.{1,4}/g) ?? []).join(' ');
}
