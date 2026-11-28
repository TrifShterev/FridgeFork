// Heading ids and the contents list. Pure and import-free: the plugin (Node) and the renderer (browser, server) both use it,
// so the ids in the contents always match the ids on the headings.

/** Makes an anchor id from heading text; keeps letters and digits of every script (Cyrillic too). */
export function slugifyHeading(text: string): string {
  const slug = text
    .toLowerCase()
    .replace(/[^\p{L}\p{N}]+/gu, '-')
    .replace(/^-+|-+$/g, '');
  return slug === '' ? 'section' : slug;
}

/** Gives each id once: the second "Sources" becomes "sources-2". */
export function createIdAllocator(): (base: string) => string {
  const seen = new Map<string, number>();
  return (base) => {
    const count = (seen.get(base) ?? 0) + 1;
    seen.set(base, count);
    return count === 1 ? base : `${base}-${String(count)}`;
  };
}

/** The visible text of a heading line: markdown links, emphasis and code marks removed. */
export function plainHeadingText(markdown: string): string {
  return markdown
    .replace(/!?\[([^\]]*)\]\([^)]*\)/g, '$1')
    .replace(/[*_`]/g, '')
    .replace(/\s+#+\s*$/, '')
    .trim();
}

/** The level-2 headings of a markdown body (outside code fences), in order, with their ids. */
export function extractHeadings(body: string): { id: string; text: string }[] {
  const allocate = createIdAllocator();
  const headings: { id: string; text: string }[] = [];
  let fence = false;
  for (const line of body.split(/\r?\n/)) {
    if (/^\s*(```|~~~)/.test(line)) {
      fence = !fence;
      continue;
    }
    if (fence) continue;
    const match = /^##\s+(.+)$/.exec(line);
    if (!match) continue;
    const text = plainHeadingText(match[1] ?? '');
    if (text === '') continue;
    headings.push({ id: allocate(slugifyHeading(text)), text });
  }
  return headings;
}
