// The "Spin the Fork" show: HandBell, ForkLoader, TicketPrinter, TicketRail, useSpinShow and SpinHero.
// Timing runs on cy.clock (no fixed waits). Reduced motion is switched through the stubbed matchMedia. Owner: qa-test.
import { createElement, useState, type ReactNode } from 'react';
import { ForkLoader } from '../../src/features/spin/ForkLoader';
import { HandBell } from '../../src/features/spin/HandBell';
import { SpinHero } from '../../src/features/spin/SpinHero';
import { TicketPrinter } from '../../src/features/spin/TicketPrinter';
import { TicketRail } from '../../src/features/spin/TicketRail';
import { SPIN_MIN_MS, useSpinShow, type SpinKind, type SpinPhase } from '../../src/features/spin/useSpinShow';
import { RecipeTicket } from '../../src/ui/RecipeTicket/RecipeTicket';
import { dc } from '../support/dc';
import { LANGS, t } from '../support/i18n';
import { mountApp } from '../support/mountApp';
import { setReducedMotion } from '../support/reducedMotion';

describe('HandBell', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: is a real button whose text holds the note and the label`, () => {
      mountApp(lang, createElement(HandBell, { onRing: cy.stub() }));

      dc('spin-bell').should('match', 'button').and('contain.text', t(lang, 'spin.bell.note')).and('contain.text', t(lang, 'spin.bell.label'));
      dc('spin-bell').should('not.have.attr', 'aria-label');
    });
  });

  it('a click rings it, and onRing fires after the swing, not before', () => {
    cy.clock();
    const onRing = cy.stub().as('ring');
    mountApp('en', createElement(HandBell, { onRing }));

    dc('spin-bell').click();
    cy.get('@ring').should('not.have.been.called');
    cy.tick(449);
    cy.get('@ring').should('not.have.been.called');
    cy.tick(2);
    cy.get('@ring').should('have.been.calledOnce');
  });

  it('Space rings it from the keyboard (Enter is the browser button behaviour, which a simulated key cannot trigger)', () => {
    cy.clock();
    const onRing = cy.stub().as('ring');
    mountApp('en', createElement(HandBell, { onRing }));

    dc('spin-bell').focus();
    cy.press(Cypress.Keyboard.Keys.SPACE);
    cy.tick(500);

    cy.get('@ring').should('have.been.calledOnce');
  });

  it('a second click during the swing does not ring twice', () => {
    cy.clock();
    const onRing = cy.stub().as('ring');
    mountApp('en', createElement(HandBell, { onRing }));

    dc('spin-bell').click().click();
    cy.tick(600);

    cy.get('@ring').should('have.been.calledOnce');
  });

  it('under reduced motion onRing fires at once', () => {
    setReducedMotion(true);
    const onRing = cy.stub().as('ring');
    mountApp('en', createElement(HandBell, { onRing }));

    dc('spin-bell').click();

    cy.get('@ring').should('have.been.calledOnce');
  });

  it('a reason keeps the bell focusable with aria-disabled, shows the reason and never rings', () => {
    cy.clock();
    const onRing = cy.stub().as('ring');
    mountApp('en', createElement(HandBell, { onRing, reason: 'Next spin in 2 h 10 min' }));

    dc('spin-bell').should('have.attr', 'aria-disabled', 'true').and('not.be.disabled');
    dc('spin-bell-reason').should('have.text', 'Next spin in 2 h 10 min');
    dc('spin-bell').invoke('attr', 'aria-describedby').then((id) => {
      cy.get(`[id="${id}"]`).should('have.text', 'Next spin in 2 h 10 min');
    });
    dc('spin-bell').focus().should('have.focus').click();
    cy.tick(1000);
    cy.get('@ring').should('not.have.been.called');
  });

  it('disabled uses the native attribute and never rings', () => {
    const onRing = cy.stub().as('ring');
    mountApp('en', createElement(HandBell, { onRing, disabled: true }));

    dc('spin-bell').should('be.disabled').and('not.have.attr', 'aria-disabled');
    dc('spin-bell').click({ force: true });
    cy.get('@ring').should('not.have.been.called');
  });

  it('the sm size renders and is smaller than lg', () => {
    mountApp(
      'en',
      createElement(
        'div',
        null,
        createElement(HandBell, { onRing: cy.stub(), size: 'lg', 'data-cy': 'bell-lg' }),
        createElement(HandBell, { onRing: cy.stub(), size: 'sm', 'data-cy': 'bell-sm' }),
      ),
    );

    dc('bell-lg').then(($lg) => {
      const large = $lg[0]!.getBoundingClientRect().height;
      dc('bell-sm').should(($sm) => {
        expect($sm[0]!.getBoundingClientRect().height).to.be.lessThan(large);
      });
    });
  });
});

describe('ForkLoader', () => {
  it('is a polite status region that announces only the first line', () => {
    mountApp('en', createElement(ForkLoader, { progress: 0.5 }));

    dc('spin-loader').should('have.attr', 'role', 'status').and('have.attr', 'aria-live', 'polite');
    dc('spin-loader').should('contain.text', t('en', 'spin.loader.opening'));
    dc('spin-loader-line').should('have.attr', 'aria-hidden', 'true');
  });

  it('the rolling line follows the progress', () => {
    const lines: [number, string][] = [
      [0, 'opening'],
      [0.3, 'eggs'],
      [0.55, 'cheese'],
      [0.99, 'kale'],
    ];
    lines.forEach(([progress, key]) => {
      mountApp('en', createElement(ForkLoader, { progress }));
      dc('spin-loader-line').should('have.text', t('en', `spin.loader.${key}`));
    });
  });

  it('the Skip button calls onSkip and has its own accessible name', () => {
    const onSkip = cy.stub().as('onSkipStub');
    mountApp('en', createElement(ForkLoader, { progress: 0.2, onSkip }));

    dc('spin-skip').should('have.attr', 'aria-label', t('en', 'spin.skipLabel')).and('contain.text', t('en', 'spin.skip')).click();
    cy.get('@onSkipStub').should('have.been.calledOnce');
  });

  it('there is no Skip button without onSkip', () => {
    mountApp('en', createElement(ForkLoader, { progress: 0.2 }));

    dc('spin-skip').should('not.exist');
  });

  it('under reduced motion it says "Finding recipes…", with an indeterminate bar and no rolling line', () => {
    setReducedMotion(true);
    mountApp('en', createElement(ForkLoader, { progress: 0.7 }));

    dc('spin-loader').should('contain.text', t('en', 'spin.finding'));
    dc('spin-loader-line').should('have.text', t('en', 'spin.finding'));
    dc('spin-loader').find('progress').should('not.have.attr', 'value');
  });

  it('with motion the bar shows the progress', () => {
    mountApp('en', createElement(ForkLoader, { progress: 0.7 }));

    dc('spin-loader').find('progress').should('have.attr', 'value', '0.7');
  });
});

describe('TicketPrinter', () => {
  it('is hidden from assistive technology', () => {
    mountApp('en', createElement(TicketPrinter, { titles: ['Soup', 'Stew', 'Pie'] }));

    dc('spin-printer').should('have.attr', 'aria-hidden', 'true');
  });

  it('prints dashes for a missing title and the numbered lines', () => {
    mountApp('en', createElement(TicketPrinter, { titles: ['Soup', null] }));

    dc('spin-printer-paper').find('li').should('have.length', 3);
    dc('spin-printer-paper').find('li').eq(0).should('contain.text', '#01').and('contain.text', 'Soup');
    dc('spin-printer-paper').find('li').eq(1).should('contain.text', '#02').and('contain.text', '- - -');
    dc('spin-printer-paper').find('li').eq(2).should('contain.text', '#03').and('contain.text', '- - -');
  });

  it('a title longer than 22 characters ends with an ellipsis, a short one is untouched', () => {
    const long = 'Slow cooked beef stew with red wine';
    mountApp('en', createElement(TicketPrinter, { titles: [long, 'Soup'] }));

    dc('spin-printer-paper').find('li').eq(0).should('contain.text', `${Array.from(long).slice(0, 21).join('')}…`).and('not.contain.text', 'wine');
    dc('spin-printer-paper').find('li').eq(1).should('contain.text', 'Soup').and('not.contain.text', '…');
  });

  it('prints the name in upper case, or the guest wording when there is no name', () => {
    mountApp('en', createElement(TicketPrinter, { titles: [], name: 'Ann' }));
    dc('spin-printer-paper').should('contain.text', t('en', 'spin.printer.order', { name: 'ANN' }));

    mountApp('en', createElement(TicketPrinter, { titles: [], name: '  ' }));
    dc('spin-printer-paper').should('contain.text', t('en', 'spin.printer.order', { name: t('en', 'spin.printer.guest').toLocaleUpperCase() }));
  });

  it('the line count follows the lines prop', () => {
    mountApp('en', createElement(TicketPrinter, { titles: ['A'], lines: 5 }));

    dc('spin-printer-paper').find('li').should('have.length', 5);
  });
});

function RailHarness({ count, startPhase = 'done', cause = 'none' }: { count: number; startPhase?: SpinPhase; cause?: 'none' | 'auto' }) {
  const [phase, setPhase] = useState<SpinPhase>(startPhase);
  const tickets: ReactNode[] = Array.from({ length: count }, (_, index) =>
    createElement(RecipeTicket, { key: index, title: `Dish ${index + 1}`, href: `/en/recipes/dish-${index + 1}`, course: 'main', 'data-cy': 'ticket' }),
  );
  return createElement(
    'div',
    { style: { width: 700 } },
    createElement(
      'button',
      {
        type: 'button',
        'data-cy': 'start',
        onClick: () => {
          setPhase('spinning');
          if (cause === 'auto') window.setTimeout(() => setPhase('done'), 200);
        },
      },
      'start',
    ),
    createElement(
      TicketRail,
      {
        phase,
        count,
        headingId: 'rail-title',
        title: 'Your tickets',
        doneTitle: 'Order up!',
        printingTitle: 'Printing…',
        printer: createElement(TicketPrinter, { titles: ['A'] }),
        headingDataCy: 'rail-heading',
        gridDataCy: 'rail-grid',
        'data-cy': 'rail',
        children: tickets,
      },
    ),
  );
}

describe('TicketRail', () => {
  it('the heading changes per phase: title when idle, printing title during the show, done title after', () => {
    mountApp('en', createElement(RailHarness, { count: 3, startPhase: 'idle', cause: 'auto' }));

    dc('rail-heading').should('have.text', 'Your tickets');
    dc('start').click();
    dc('rail-heading').should('have.text', 'Printing…');
    dc('rail-heading').should('have.text', 'Order up!');
  });

  it('the printer shows only during the show and the tickets only outside it', () => {
    mountApp('en', createElement(RailHarness, { count: 3, startPhase: 'idle' }));

    dc('spin-printer').should('not.exist');
    dc('rail-grid').find('li').should('have.length', 3);
    dc('rail').should('have.attr', 'aria-busy', 'false');

    dc('start').click();

    dc('spin-printer').should('exist');
    dc('rail-grid').should('not.exist');
    dc('rail').should('have.attr', 'aria-busy', 'true');
  });

  it('tickets drop in only after a show, not when they are simply there', () => {
    mountApp('en', createElement(RailHarness, { count: 3, startPhase: 'done' }));
    dc('rail-grid').invoke('attr', 'class').should('not.match', /drop/);

    mountApp('en', createElement(RailHarness, { count: 3, startPhase: 'idle', cause: 'auto' }));
    dc('start').click();
    dc('rail-grid').invoke('attr', 'class').should('match', /drop/);
  });

  it('with 3 tickets or fewer the list is a plain grid, with tilted tickets on a wide screen', () => {
    cy.viewport(1100, 800);
    mountApp('en', createElement(RailHarness, { count: 3 }));

    dc('rail-grid-track').should('not.have.attr', 'role');
    dc('rail-grid-track').should('not.have.attr', 'tabindex');
    dc('ticket').first().should(($ticket) => {
      expect(getComputedStyle($ticket[0]!).transform, 'first ticket tilts').not.to.match(/^(none|matrix\(1, 0, 0, 1, 0, 0\))$/);
    });
  });

  it('with more than 3 tickets it is one focusable, sideways scroller and the tickets lie flat', () => {
    cy.viewport(1100, 800);
    mountApp('en', createElement(RailHarness, { count: 6 }));

    dc('rail-grid-track').should('have.attr', 'role', 'region').and('have.attr', 'tabindex', '0').and('have.attr', 'aria-label', 'Order up!');
    dc('rail-grid-track').should(($track) => {
      expect($track[0]!.scrollWidth, 'content wider than the rail').to.be.greaterThan($track[0]!.clientWidth);
    });
    dc('ticket').each(($ticket) => {
      expect(getComputedStyle($ticket[0]!).transform).to.match(/^(none|matrix\(1, 0, 0, 1, 0, 0\))$/);
    });
  });

  /**
   * The options of the script focus that moved to the heading. A spy on `focus` rather than `:focus-visible`, because the
   * browser decides the ring from its own input history and Cypress's simulated click leaves that history empty.
   */
  function headingFocusOptions(): Cypress.Chainable<unknown> {
    return cy.get('@focus').then((spy) => {
      const calls = (spy as unknown as { getCalls: () => { thisValue: HTMLElement; args: unknown[] }[] }).getCalls();
      return calls.find((call) => call.thisValue.id === 'rail-title')?.args[0];
    });
  }

  it('after the show the heading takes focus; a mouse start asks for no focus ring', () => {
    cy.window().then((win) => {
      cy.spy(win.HTMLElement.prototype, 'focus').as('focus');
    });
    mountApp('en', createElement(RailHarness, { count: 3, startPhase: 'idle', cause: 'auto' }));

    dc('start').click();

    dc('rail-heading').should('have.focus');
    headingFocusOptions().should('deep.equal', { focusVisible: false });
  });

  it('after the show the heading takes focus; a keyboard start asks for the focus ring', () => {
    cy.window().then((win) => {
      cy.spy(win.HTMLElement.prototype, 'focus').as('focus');
    });
    mountApp('en', createElement(RailHarness, { count: 3, startPhase: 'idle', cause: 'auto' }));

    // A real Tab key reaches the start button (the page records that the keyboard is in use), then Space starts the show.
    cy.press(Cypress.Keyboard.Keys.TAB);
    dc('start').should('have.focus');
    cy.press(Cypress.Keyboard.Keys.SPACE);

    dc('rail-heading').should('have.focus');
    headingFocusOptions().should('deep.equal', { focusVisible: true });
  });
});

interface ShowHarnessProps {
  kind?: SpinKind;
  makeRequest: () => Promise<string>;
  onStarted?: (kind: SpinKind) => void;
  onSkipped?: (kind: SpinKind) => void;
}

/** The controls sit beside the "zone" that carries skipProps (in the app the bell is outside the hero's skip area while idle). */
function ShowHarness({ kind, makeRequest, onStarted, onSkipped }: ShowHarnessProps) {
  const show = useSpinShow({
    ...(kind ? { kind } : {}),
    ...(onStarted ? { onSpinStarted: onStarted } : {}),
    ...(onSkipped ? { onSpinSkipped: onSkipped } : {}),
  });
  const [result, setResult] = useState('none');
  return createElement(
    'div',
    null,
    createElement('div', { ...show.skipProps, tabIndex: 0, 'data-cy': 'zone' }, 'skip zone'),
    createElement('output', { 'data-cy': 'phase' }, show.phase),
    createElement('output', { 'data-cy': 'active' }, String(show.active)),
    createElement('output', { 'data-cy': 'progress' }, String(show.progress)),
    createElement('output', { 'data-cy': 'result' }, result),
    createElement(
      'button',
      {
        type: 'button',
        'data-cy': 'run',
        onClick: () => {
          show
            .run(makeRequest())
            .then((value) => setResult(`ok:${value}`))
            .catch((error: unknown) => setResult(`error:${error instanceof Error ? error.message : String(error)}`));
        },
      },
      'run',
    ),
    createElement('button', { type: 'button', 'data-cy': 'skip', onClick: show.skip }, 'skip'),
    createElement('button', { type: 'button', 'data-cy': 'reset', onClick: show.reset }, 'reset'),
  );
}

/**
 * Moves the fake clock and lets React paint what the timers changed. One large `cy.tick` runs all its timers in a single
 * synchronous burst; the state they set is rendered a moment later, so wait for two message-channel turns (no fixed wait).
 */
function advance(ms: number): Cypress.Chainable {
  cy.tick(ms);
  return cy.window().then(
    (win) =>
      new Promise<void>((resolve) => {
        // Two real macrotasks (MessageChannel is not faked by cy.clock): React's own render task runs in between.
        const channel = new win.MessageChannel();
        let turns = 0;
        channel.port1.onmessage = () => {
          turns += 1;
          if (turns < 2) channel.port2.postMessage(0);
          else resolve();
        };
        channel.port2.postMessage(0);
      }),
  );
}

describe('useSpinShow', () => {
  interface Deferred {
    resolve: (value: string) => void;
    reject: (error: Error) => void;
  }
  function deferred(): { make: () => Promise<string>; control: Deferred } {
    const control = { resolve: (_value: string) => undefined, reject: (_error: Error) => undefined } as Deferred;
    return {
      control,
      make: () =>
        new Promise<string>((resolve, reject) => {
          control.resolve = resolve;
          control.reject = reject;
        }),
    };
  }

  it('starts idle, rings on run and spins while the answer is awaited', () => {
    cy.clock();
    const { make } = deferred();
    mountApp('en', createElement(ShowHarness, { makeRequest: make }));

    dc('phase').should('have.text', 'idle');
    dc('run').click();
    dc('phase').should('have.text', 'ringing');
    dc('active').should('have.text', 'true');
    advance(1000);
    dc('phase').should('have.text', 'spinning');
  });

  it('a fast answer still waits for the minimum time before done', () => {
    cy.clock();
    const { make, control } = deferred();
    mountApp('en', createElement(ShowHarness, { makeRequest: make }));

    dc('run').click();
    cy.then(() => {
      control.resolve('fast');
    });
    dc('result').should('have.text', 'ok:fast');
    advance(SPIN_MIN_MS - 300);
    dc('phase').should('have.text', 'printing');
    dc('active').should('have.text', 'true');
    advance(400);
    dc('phase').should('have.text', 'done');
    dc('progress').should('have.text', '1');
    dc('active').should('have.text', 'false');
  });

  it('a slow answer ends the show when it arrives', () => {
    cy.clock();
    const { make, control } = deferred();
    mountApp('en', createElement(ShowHarness, { makeRequest: make }));

    dc('run').click();
    advance(SPIN_MIN_MS + 3000);
    dc('phase').should('have.text', 'spinning');
    cy.then(() => {
      control.resolve('slow');
    });

    dc('phase').should('have.text', 'done');
    dc('result').should('have.text', 'ok:slow');
  });

  it('skip before the answer keeps the show on, then jumps to done as the answer arrives', () => {
    cy.clock();
    const { make, control } = deferred();
    const onSkipped = cy.stub().as('skipped');
    mountApp('en', createElement(ShowHarness, { makeRequest: make, onSkipped }));

    dc('run').click();
    advance(500);
    dc('skip').click();
    cy.get('@skipped').should('have.been.calledOnce');
    advance(200);
    dc('phase').should('not.have.text', 'done');

    cy.then(() => {
      control.resolve('x');
    });

    dc('phase').should('have.text', 'done');
  });

  it('skip after the answer is in ends the show at once, before the minimum time', () => {
    cy.clock();
    const { make, control } = deferred();
    mountApp('en', createElement(ShowHarness, { makeRequest: make }));

    dc('run').click();
    cy.then(() => {
      control.resolve('x');
    });
    dc('result').should('have.text', 'ok:x');
    advance(300);
    dc('phase').should('have.text', 'ringing');
    dc('skip').click();

    dc('phase').should('have.text', 'done');
  });

  [
    ['Escape', 'Escape'],
    ['Enter', 'Enter'],
    ['Space', ' '],
  ].forEach(([name, eventKey]) => {
    it(`the ${name} key inside the show skips it`, () => {
      cy.clock();
      const { make, control } = deferred();
      const onSkipped = cy.stub().as('skipped');
      mountApp('en', createElement(ShowHarness, { makeRequest: make, onSkipped }));

      dc('run').click();
      cy.then(() => {
        control.resolve('x');
      });
      dc('result').should('have.text', 'ok:x');
      dc('zone').trigger('keydown', { key: eventKey, force: true });

      cy.get('@skipped').should('have.been.calledOnce');
      dc('phase').should('have.text', 'done');
    });
  });

  it('a click in the show area skips it too', () => {
    cy.clock();
    const { make, control } = deferred();
    const onSkipped = cy.stub().as('skipped');
    mountApp('en', createElement(ShowHarness, { makeRequest: make, onSkipped }));

    dc('run').click();
    cy.then(() => {
      control.resolve('x');
    });
    dc('result').should('have.text', 'ok:x');
    dc('zone').click();

    cy.get('@skipped').should('have.been.calledOnce');
    dc('phase').should('have.text', 'done');
  });

  it('another key does not skip, and skip does nothing when no show is on', () => {
    cy.clock();
    const { make } = deferred();
    const onSkipped = cy.stub().as('skipped');
    mountApp('en', createElement(ShowHarness, { makeRequest: make, onSkipped }));

    dc('skip').click();
    dc('zone').trigger('keydown', { key: 'Escape', force: true });
    dc('zone').click();
    cy.get('@skipped').should('not.have.been.called');

    dc('run').click();
    dc('zone').trigger('keydown', { key: 'a', force: true });
    cy.get('@skipped').should('not.have.been.called');
  });

  it('under reduced motion there is no show: done as soon as the answer is in', () => {
    setReducedMotion(true);
    const { make, control } = deferred();
    mountApp('en', createElement(ShowHarness, { makeRequest: make }));

    dc('run').click();
    dc('phase').should('have.text', 'spinning');
    cy.then(() => {
      control.resolve('now');
    });

    dc('phase').should('have.text', 'done');
    dc('result').should('have.text', 'ok:now');
  });

  it('a rejection returns to idle and rethrows to the caller', () => {
    cy.clock();
    const { make, control } = deferred();
    mountApp('en', createElement(ShowHarness, { makeRequest: make }));

    dc('run').click();
    cy.then(() => {
      control.reject(new Error('quota'));
    });

    dc('phase').should('have.text', 'idle');
    dc('result').should('have.text', 'error:quota');
    dc('progress').should('have.text', '0');
  });

  it('a rejection under reduced motion also returns to idle', () => {
    setReducedMotion(true);
    const { make, control } = deferred();
    mountApp('en', createElement(ShowHarness, { makeRequest: make }));

    dc('run').click();
    cy.then(() => {
      control.reject(new Error('boom'));
    });

    dc('phase').should('have.text', 'idle');
    dc('result').should('have.text', 'error:boom');
  });

  it('reset goes back to idle in the middle of a show', () => {
    cy.clock();
    const { make } = deferred();
    mountApp('en', createElement(ShowHarness, { makeRequest: make }));

    dc('run').click();
    advance(700);
    dc('reset').click();

    dc('phase').should('have.text', 'idle');
  });

  it('onSpinStarted fires with the kind (recipes by default)', () => {
    cy.clock();
    const { make } = deferred();
    const onStarted = cy.stub().as('started');
    mountApp('en', createElement(ShowHarness, { makeRequest: make, onStarted }));
    dc('run').click();
    cy.get('@started').should('have.been.calledOnceWithExactly', 'recipes');

    const menus = deferred();
    const onMenuStarted = cy.stub().as('menuStarted');
    mountApp('en', createElement(ShowHarness, { kind: 'menus', makeRequest: menus.make, onStarted: onMenuStarted }));
    dc('run').click();
    cy.get('@menuStarted').should('have.been.calledOnceWithExactly', 'menus');
  });
});

function HeroHarness({ active, progress = 0.4, bellReason, bellDisabled }: { active: boolean; progress?: number; bellReason?: ReactNode; bellDisabled?: boolean }) {
  return createElement(
    SpinHero,
    {
      active,
      progress,
      onSkip: () => undefined,
      onRing: () => undefined,
      ...(bellReason === undefined ? {} : { bellReason }),
      ...(bellDisabled === undefined ? {} : { bellDisabled }),
      children: createElement('button', { type: 'button', 'data-cy': 'hero-control' }, 'Spin 3 recipes'),
    },
  );
}

describe('SpinHero', () => {
  it('idle: heading, the controls and the bell, no loader', () => {
    mountApp('en', createElement(HeroHarness, { active: false }));

    dc('spin-hero').should('have.attr', 'aria-busy', 'false');
    dc('spin-hero').should('contain.text', t('en', 'spin.hero.eyebrow')).and('contain.text', t('en', 'spin.hero.heading'));
    dc('hero-control').should('be.visible');
    dc('spin-bell').should('be.visible').and('not.have.attr', 'aria-disabled');
    dc('spin-loader').should('not.exist');
  });

  it('active: the loader takes the place of the bell, with a Skip button', () => {
    mountApp('en', createElement(HeroHarness, { active: true }));

    dc('spin-hero').should('have.attr', 'aria-busy', 'true');
    dc('spin-loader').should('exist');
    dc('spin-skip').should('be.visible');
    dc('spin-bell').should('not.exist');
    dc('hero-control').should('exist');
  });

  it('quota spent: the reason is shown on the bell, which stays focusable but disabled', () => {
    mountApp('en', createElement(HeroHarness, { active: false, bellReason: createElement('span', { 'data-cy': 'quota-line' }, 'Next spin in 3 h') }));

    dc('spin-bell-reason').should('contain.text', 'Next spin in 3 h');
    dc('quota-line').should('be.visible');
    dc('spin-bell').should('have.attr', 'aria-disabled', 'true').and('not.be.disabled');
  });

  it('while the account loads the bell is disabled', () => {
    mountApp('en', createElement(HeroHarness, { active: false, bellDisabled: true }));

    dc('spin-bell').should('be.disabled');
  });

  it('reduced motion: the loader says "Finding recipes…"', () => {
    setReducedMotion(true);
    mountApp('en', createElement(HeroHarness, { active: true }));

    dc('spin-loader').should('contain.text', t('en', 'spin.finding'));
  });
});
