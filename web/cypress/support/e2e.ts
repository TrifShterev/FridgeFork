// Support file loaded before every E2E spec. Owner: qa-test.
import 'cypress-axe';
import '@pixsame/cypress-plugin-visual-regression-diff';
import './commands';

// A native print dialog blocks the Electron renderer, and so the whole run, until it is closed. Some pages call
// window.print() on their own (the shopping-list print page on mount). Every page's print is a no-op here; a spec that
// checks the print calls stubs window.print itself (print-rules.cy.ts), which replaces this one for that test.
Cypress.on('window:before:load', (win) => {
  win.print = () => undefined;
});
