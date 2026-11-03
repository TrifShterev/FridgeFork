/// <reference types="cypress" />
// `cy.get('[data-cy="..."]')` for component specs (the `cy.dataCy` command is registered for E2E only). Owner: qa-test.
export function dc(name: string): Cypress.Chainable<JQuery<HTMLElement>> {
  return cy.get(`[data-cy="${name}"]`);
}
