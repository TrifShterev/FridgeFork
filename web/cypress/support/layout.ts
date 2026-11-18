// Layout checks shared by the component and E2E specs (DOM geometry, not pixels). Owner: qa-test.

/** Distinct rows the text of an element occupies: 1 for a label on one line, more when it wraps. */
export function lineBoxCount(element: HTMLElement): number {
  const range = element.ownerDocument.createRange();
  range.selectNodeContents(element);
  const rows = new Set<number>();
  Array.from(range.getClientRects()).forEach((rect) => {
    if (rect.width > 0 && rect.height > 0) rows.add(Math.round(rect.top));
  });
  return rows.size;
}

/** Asserts the page (the document, not a scroll box inside it) has no horizontal scroll. */
export function assertNoPageScroll(): void {
  cy.document().then((doc) => {
    expect(doc.documentElement.scrollWidth, 'document scrollWidth').to.be.at.most(doc.documentElement.clientWidth);
  });
}
