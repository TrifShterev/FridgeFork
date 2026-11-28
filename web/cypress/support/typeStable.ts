/// <reference types="cypress" />
// Types into an input and makes sure the whole text arrived. In a loaded container the app can re-render the field under the
// typing (a late session or list response), and Cypress then drops the rest of the keystrokes. This clears and types again
// (up to `attempts` times) until the field holds exactly the text. Owner: qa-test.
export function typeStable(selector: string, text: string, attempts = 4): void {
  cy.get(selector).then(($input) => {
    cy.wrap($input, { log: false })
      .clear()
      .type(text, { delay: 5 })
      .then(($typed) => {
        if ($typed.val() !== text && attempts > 1) typeStable(selector, text, attempts - 1);
      });
  });
  cy.get(selector).should('have.value', text);
}
