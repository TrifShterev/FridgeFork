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

/** The JSON-LD nodes of the page: every `<script type="application/ld+json">`, arrays and `@graph` flattened. */
export function jsonLdBlocks(): Cypress.Chainable<Record<string, unknown>[]> {
  return cy.document().then((doc) => {
    const nodes: Record<string, unknown>[] = [];
    const add = (value: unknown): void => {
      if (Array.isArray(value)) {
        value.forEach(add);
        return;
      }
      if (value && typeof value === 'object') {
        const node = value as Record<string, unknown>;
        if (Array.isArray(node['@graph'])) add(node['@graph']);
        else nodes.push(node);
      }
    };
    doc.querySelectorAll('script[type="application/ld+json"]').forEach((script) => {
      add(JSON.parse(script.textContent ?? 'null'));
    });
    return nodes;
  });
}

/** The node of the given `@type` (a node may carry an array of types), or undefined. */
export function jsonLdNode(nodes: Record<string, unknown>[], type: string): Record<string, unknown> | undefined {
  return nodes.find((node) => {
    const t = node['@type'];
    return Array.isArray(t) ? t.includes(type) : t === type;
  });
}

/** Exactly one JSON-LD script in the head with an `@graph` that starts with Organization and WebSite; none in the body. */
export function expectOneJsonLdGraph(): void {
  cy.get('script[type="application/ld+json"]').should('have.length', 1);
  cy.get('head script[type="application/ld+json"]').should('have.length', 1);
  cy.get('body script[type="application/ld+json"]').should('not.exist');
  jsonLdBlocks().then((nodes) => {
    expect(jsonLdNode(nodes, 'Organization'), 'Organization').to.exist;
    expect(jsonLdNode(nodes, 'WebSite'), 'WebSite').to.exist;
    expect(nodes[0]!['@type'], 'Organization first').to.eq('Organization');
    expect(nodes[1]!['@type'], 'WebSite second').to.eq('WebSite');
  });
}

/** No horizontal scroll: the page is not wider than the viewport. */
export function expectNoHorizontalScroll(width: number): void {
  cy.document().then((doc) => {
    expect(doc.documentElement.scrollWidth, `scrollWidth at ${width}px`).to.be.at.most(width);
  });
}

export {};
