/**
 * The route-level fallback `<title>` (the one in index.html, kept up to date by the route announcer) and the pages that
 * render their own `<title>` (SeoHead, NoIndexHead with a title). Exactly one title may exist: while a page owns the
 * title the fallback element is taken out of the document, and put back when the last owner goes away.
 */
const FALLBACK_ATTR = 'data-ff-fallback';

let owners = 0;
let fallbackText = '';
/** The static meta tags of index.html (description, og:site_name, og:type) taken out while a page owns the head. */
let parkedMeta: HTMLMetaElement[] = [];

function fallbackElement(): HTMLTitleElement | null {
  return document.head.querySelector<HTMLTitleElement>(`title[${FALLBACK_ATTR}]`);
}

/** Set the fallback title text (a no-op for the document while a page owns the title). */
export function setFallbackTitle(text: string): void {
  fallbackText = text;
  if (owners > 0) return;
  let element = fallbackElement();
  if (!element) {
    // Our own element only: a title rendered by a page (React puts it in the head too) is never taken over.
    element = document.createElement('title');
    element.setAttribute(FALLBACK_ATTR, '');
    document.head.append(element);
  }
  element.textContent = text;
}

/** A page started rendering its own `<title>`: drop the fallback. Returns the release function. */
export function claimTitle(ownsDescription = false): () => void {
  owners += 1;
  fallbackElement()?.remove();
  // Only a page that renders its own description and og tags (SeoHead) takes the static ones away.
  for (const meta of ownsDescription ? document.head.querySelectorAll<HTMLMetaElement>(`meta[${FALLBACK_ATTR}]`) : []) {
    meta.remove();
    parkedMeta.push(meta);
  }
  return () => {
    owners -= 1;
    if (owners === 0) {
      document.head.append(...parkedMeta);
      parkedMeta = [];
    }
    if (owners === 0 && fallbackText !== '') setFallbackTitle(fallbackText);
  };
}
