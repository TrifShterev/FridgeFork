// `useSpinShow` analytics events: `spin_started` on every run, `spin_skipped` with reason `user` on a skip, and with reason
// `reduced_motion` under reduced motion. The events go through src/analytics/ga.ts into `window.dataLayer` once consent is
// granted. The component build carries a dummy GA id (cypress.config.ts) and every Google host is stubbed, so nothing leaves
// the machine. Owner: qa-test.
import { createElement } from 'react';
import { startAnalytics } from '../../src/analytics/ga';
import { resetConsent, setConsent } from '../../src/features/consent/consentStore';
import { useSpinShow, type SpinKind } from '../../src/features/spin/useSpinShow';
import { dc } from '../support/dc';
import { mountApp } from '../support/mountApp';
import { setReducedMotion } from '../support/reducedMotion';

interface Recorded {
  name: string;
  params: Record<string, unknown>;
}

function Harness({ kind }: { kind?: SpinKind }) {
  const show = useSpinShow(kind === undefined ? {} : { kind });
  // The skip zone is a sibling of the run button: a click on a child would bubble into the zone and count as a skip.
  return createElement(
    'div',
    null,
    createElement(
      'button',
      {
        type: 'button',
        'data-cy': 'run',
        onClick: () => {
          // A request that never answers: the show stays on, so a skip is possible.
          void show.run(new Promise<string>(() => undefined)).catch(() => undefined);
        },
      },
      'run',
    ),
    createElement('button', { type: 'button', 'data-cy': 'skip', onClick: show.skip }, 'skip'),
    createElement('div', { 'data-cy': 'zone', ...show.skipProps }, 'zone'),
    createElement('output', { 'data-cy': 'phase' }, show.phase),
  );
}

/** The `gtag('event', name, params)` calls in the data layer after `from`. */
function eventsSince(from: number): Cypress.Chainable<Recorded[]> {
  return cy.window().then((win) => {
    const layer = (win.dataLayer ?? []).slice(from);
    return layer
      .map((entry) => Array.from(entry as ArrayLike<unknown>))
      .filter((args) => args[0] === 'event')
      .map((args) => ({ name: String(args[1]), params: (args[2] ?? {}) as Record<string, unknown> }));
  });
}

describe('useSpinShow analytics events', () => {
  let mark = 0;

  beforeEach(() => {
    cy.intercept({ hostname: /(googletagmanager|google-analytics|analytics\.google)\.com$/ }, { statusCode: 204, body: '' });
    cy.then(() => {
      resetConsent();
      startAnalytics();
      setConsent('granted');
    });
    cy.window().then((win) => {
      mark = (win.dataLayer ?? []).length;
    });
  });

  afterEach(() => {
    cy.then(() => {
      setConsent('denied');
    });
  });

  it('a run reports spin_started with the kind (recipes by default)', () => {
    cy.clock();
    mountApp('en', createElement(Harness));

    dc('run').click();

    eventsSince(mark).should('deep.equal', [{ name: 'spin_started', params: { kind: 'recipes' } }]);
  });

  it('a run of the menus show reports kind "menus"', () => {
    cy.clock();
    mountApp('en', createElement(Harness, { kind: 'menus' }));

    dc('run').click();

    eventsSince(mark).should('deep.equal', [{ name: 'spin_started', params: { kind: 'menus' } }]);
  });

  it('Skip reports spin_started, then spin_skipped with reason "user"', () => {
    cy.clock();
    mountApp('en', createElement(Harness));

    dc('run').click();
    dc('skip').click();

    eventsSince(mark).should('deep.equal', [
      { name: 'spin_started', params: { kind: 'recipes' } },
      { name: 'spin_skipped', params: { kind: 'recipes', reason: 'user' } },
    ]);
  });

  it('a second skip of the same show is not counted twice', () => {
    cy.clock();
    mountApp('en', createElement(Harness));

    dc('run').click();
    dc('skip').click();
    dc('skip').click();

    eventsSince(mark).should('have.length', 2);
  });

  it('a skip with no show on reports nothing', () => {
    mountApp('en', createElement(Harness));

    dc('skip').click();

    eventsSince(mark).should('deep.equal', []);
  });

  it('under reduced motion a run reports spin_started, then spin_skipped with reason "reduced_motion"', () => {
    setReducedMotion(true);
    mountApp('en', createElement(Harness));

    dc('run').click();

    eventsSince(mark).should('deep.equal', [
      { name: 'spin_started', params: { kind: 'recipes' } },
      { name: 'spin_skipped', params: { kind: 'recipes', reason: 'reduced_motion' } },
    ]);
  });

  it('without consent no event reaches the data layer', () => {
    cy.then(() => {
      setConsent('denied');
    });
    cy.clock();
    mountApp('en', createElement(Harness));

    dc('run').click();
    dc('skip').click();

    cy.window().then((win) => {
      const sent = (win.dataLayer ?? [])
        .slice(mark)
        .map((entry) => Array.from(entry as ArrayLike<unknown>))
        .filter((args) => args[0] === 'event');
      expect(sent, 'events after denial').to.deep.equal([]);
    });
  });
});
