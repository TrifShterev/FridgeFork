// Types the `cy.mount` command registered in component.ts. Owner: qa-test.
import type { mount } from 'cypress/react';

declare global {
  // eslint-disable-next-line @typescript-eslint/no-namespace -- Cypress's documented way to type custom commands
  namespace Cypress {
    interface Chainable {
      /** Mounts a React element (Cypress component testing). */
      mount: typeof mount;
    }
  }
}
