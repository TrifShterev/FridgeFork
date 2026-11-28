/// <reference types="cypress" />
// Makes `matchMedia('(prefers-reduced-motion: reduce)')` match (or not) in the spec window. Call it BEFORE `mountApp`:
// `useReducedMotion` reads the query in an effect. Every other media query keeps answering "no match". Owner: qa-test.

export function setReducedMotion(reduce: boolean): Cypress.Chainable {
  return cy.window().then((win) => {
    cy.stub(win, 'matchMedia').callsFake((query: string) => ({
      matches: reduce && query.includes('prefers-reduced-motion'),
      media: query,
      onchange: null,
      addEventListener: () => undefined,
      removeEventListener: () => undefined,
      addListener: () => undefined,
      removeListener: () => undefined,
      dispatchEvent: () => false,
    }));
  });
}
