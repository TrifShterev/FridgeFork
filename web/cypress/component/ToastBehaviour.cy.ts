// ui/Toast: the timer (hover or focus pauses it and it resumes with what was left), the minimum time of error and action toasts
// (10 s, WCAG 2.2.1), the Undo action (dismisses, then runs once), and focus restored after the toast that held it is removed.
// Time is a fake clock. Owner: qa-test.
import { createElement, type ReactElement } from 'react';
import { useToast, type ToastOptions } from '../../src/ui/Toast/toastContext';
import { dc } from '../support/dc';
import { endSession, mountConnected } from '../support/mountConnected';

function Launcher({ options }: { options: ToastOptions }): ReactElement {
  const toast = useToast();
  return createElement(
    'button',
    {
      type: 'button',
      'data-cy': 'launch',
      onClick: () => {
        toast.show(options);
      },
    },
    'Show',
  );
}

function launch(options: ToastOptions) {
  cy.clock();
  mountConnected('en', createElement(Launcher, { options }));
  dc('launch').click();
}

afterEach(() => {
  endSession();
});

describe('Toast: the dismiss timer', () => {
  it('a plain toast disappears after its duration', () => {
    launch({ message: 'Saved', durationMs: 3000 });

    dc('toast').should('be.visible');
    cy.tick(2900);
    dc('toast').should('exist');
    cy.tick(200);
    dc('toast').should('not.exist');
  });

  it('hovering pauses the timer and leaving resumes it with what was left', () => {
    launch({ message: 'Saved', durationMs: 3000 });

    cy.tick(2000);
    dc('toast').trigger('mouseover').trigger('mouseenter');
    cy.tick(10_000);
    dc('toast').should('exist');

    dc('toast').trigger('mouseout').trigger('mouseleave');
    cy.tick(900);
    dc('toast').should('exist');
    cy.tick(200);
    dc('toast').should('not.exist');
  });

  it('keyboard focus inside the toast pauses it, and blur resumes it', () => {
    launch({ message: 'Saved', durationMs: 3000, action: { label: 'Undo', onClick: cy.stub() } });

    dc('toast-undo').focus();
    cy.tick(20_000);
    dc('toast').should('exist');

    dc('toast-undo').blur();
    cy.tick(11_000);
    dc('toast').should('not.exist');
  });

  it('a duration of 0 keeps the toast until it is dismissed', () => {
    launch({ message: 'Stay', durationMs: 0 });

    cy.tick(60_000);
    dc('toast').should('exist');
    dc('toast-dismiss').click();
    dc('toast').should('not.exist');
  });
});

describe('Toast: the minimum time of error and action toasts', () => {
  it('an error toast with a short duration still stays 10 seconds', () => {
    launch({ message: 'Failed', tone: 'error', durationMs: 1000 });

    dc('toast').should('have.attr', 'role', 'alert');
    cy.tick(9500);
    dc('toast').should('exist');
    cy.tick(1000);
    dc('toast').should('not.exist');
  });

  it('a toast with an action stays 10 seconds', () => {
    launch({ message: 'Removed', durationMs: 1000, action: { label: 'Undo', onClick: cy.stub() } });

    cy.tick(9500);
    dc('toast').should('exist');
    cy.tick(1000);
    dc('toast').should('not.exist');
  });
});

describe('Toast: the Undo action', () => {
  it('clicking Undo runs the action once and closes the toast', () => {
    const undo = cy.stub().as('undo');
    cy.clock();
    mountConnected('en', createElement(Launcher, { options: { message: 'Removed', action: { label: 'Undo', onClick: undo } } }));
    dc('launch').click();

    dc('toast-undo').should('have.text', 'Undo').click();

    cy.get('@undo').should('have.been.calledOnce');
    dc('toast').should('not.exist');
  });

  it('a custom data-cy on the action replaces toast-undo', () => {
    launch({ message: 'Removed', action: { label: 'Undo', onClick: cy.stub(), 'data-cy': 'fridge-undo' } });

    dc('fridge-undo').should('be.visible');
    dc('toast-undo').should('not.exist');
  });
});

describe('Toast: focus', () => {
  it('when the toast that holds focus goes away, focus is not dropped on the page: it lands on <main> (or where it came from)', () => {
    mountConnected('en', createElement('main', null, createElement(Launcher, { options: { message: 'Saved', durationMs: 0, action: { label: 'Undo', onClick: cy.stub() } } })));
    dc('launch').click();

    dc('toast-undo').focus();
    dc('toast-dismiss').click();

    dc('toast').should('not.exist');
    cy.focused().should('exist').and(($element) => {
      expect(['MAIN', 'BUTTON']).to.include($element.prop('tagName'));
    });
  });
});
