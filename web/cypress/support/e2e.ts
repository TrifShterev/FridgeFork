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

// Consent banner (W7a): without `ff.consent` the banner covers the page. Every visit of every spec starts with the choice
// "denied" already made, once, here. A spec that tests the banner itself calls `cy.withConsentBanner()` first.
const CONSENT_KEY = 'ff.consent';
const CONSENT_DENIED = JSON.stringify({ v: 1, data: 'denied' });
let consentBanner = false;

Cypress.Commands.overwrite('visit', (original, first: string | (Partial<Cypress.VisitOptions> & { url: string }), second?: Partial<Cypress.VisitOptions>) => {
  const options: Partial<Cypress.VisitOptions> = typeof first === 'string' ? { ...second } : { ...first };
  const userOnBeforeLoad = options.onBeforeLoad;
  options.onBeforeLoad = (win) => {
    if (!consentBanner && win.localStorage.getItem(CONSENT_KEY) === null) {
      win.localStorage.setItem(CONSENT_KEY, CONSENT_DENIED);
    }
    userOnBeforeLoad?.(win);
  };
  const visit = original as (urlOrOptions: string | (Partial<Cypress.VisitOptions> & { url: string }), options?: Partial<Cypress.VisitOptions>) => Cypress.Chainable<Cypress.AUTWindow>;
  const chain = typeof first === 'string' ? visit(first, options) : visit({ ...options, url: first.url });
  return chain.then((win) => awaitTakeover(win));
});

// W8a: public pages are prerendered; `#root` carries `data-ff-prerendered` (and `inert`) until the client takes over.
// A plain promise (no cy commands inside) polls the visited window, so the original visit still yields its own window.
// Resolves at once on pages that are not prerendered, and after 15s regardless (the spec then fails on its own assertion).
function awaitTakeover(win: Cypress.AUTWindow): Promise<Cypress.AUTWindow> {
  return (
    new Cypress.Promise<Cypress.AUTWindow>((resolve) => {
      const started = Date.now();
      const poll = () => {
        const root = win.document.getElementById('root');
        if (!root || !root.hasAttribute('data-ff-prerendered') || Date.now() - started > 15000) resolve(win);
        else win.setTimeout(poll, 25);
      };
      poll();
    })
  );
}

Cypress.Commands.overwrite('reload', (original, ...args: unknown[]) => {
  const reload = original as (...a: unknown[]) => Cypress.Chainable<Cypress.AUTWindow>;
  return reload(...args).then((win) => awaitTakeover(win));
});

declare global {
  // eslint-disable-next-line @typescript-eslint/no-namespace -- Cypress's documented way to type custom commands
  namespace Cypress {
    interface Chainable {
      /** Switches the global `ff.consent` pre-seed off for the rest of the spec, so the consent banner shows. */
      withConsentBanner(): Chainable<void>;
    }
  }
}

Cypress.Commands.add('withConsentBanner', () => {
  consentBanner = true;
});

beforeEach(() => {
  consentBanner = false;
});
