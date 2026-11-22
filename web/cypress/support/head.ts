// Helpers for the document head (SEO round). Owner: qa-test.

/** Exactly one `<title>` and one `meta[name=description]` in the head (React 19 hoists the page's own tags there). */
export function expectOneTitleAndDescription(): void {
  cy.get('head title').should('have.length', 1);
  cy.get('head meta[name="description"]').should('have.length', 1).and('have.attr', 'content').and('not.be.empty');
  cy.title().should('not.be.empty');
}

/** Every robots meta of the page says `noindex`. */
export function expectNoIndex(): void {
  cy.get('head meta[name="robots"]').should('have.length.at.least', 1);
  cy.get('head meta[name="robots"]').each(($meta) => {
    expect($meta.attr('content')).to.contain('noindex');
  });
}

/** The page is open to search engines: a robots meta exists and none says noindex. */
export function expectIndexable(): void {
  cy.get('head meta[name="robots"]').should('have.length.at.least', 1);
  cy.get('head meta[name="robots"]').each(($meta) => {
    expect($meta.attr('content')).not.to.contain('noindex');
  });
}

/** The parsed JSON-LD blocks of the page (each `<script type="application/ld+json">`, arrays flattened). */
export function jsonLdBlocks(): Cypress.Chainable<Record<string, unknown>[]> {
  return cy.document().then((doc) => {
    const blocks: Record<string, unknown>[] = [];
    doc.querySelectorAll('script[type="application/ld+json"]').forEach((script) => {
      const parsed: unknown = JSON.parse(script.textContent ?? 'null');
      (Array.isArray(parsed) ? parsed : [parsed]).forEach((block) => blocks.push(block as Record<string, unknown>));
    });
    return blocks;
  });
}

/** No horizontal scroll: the page is not wider than the viewport. */
export function expectNoHorizontalScroll(width: number): void {
  cy.document().then((doc) => {
    expect(doc.documentElement.scrollWidth, `scrollWidth at ${width}px`).to.be.at.most(width);
  });
}

export {};
