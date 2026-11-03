/// <reference types="cypress" />
// Stops every CSS animation and transition (and finishes them at their end state) so a visual snapshot never catches
// a frame in the middle of the "ink tick" or the popover slide-in. Owner: qa-test.

/** Adds a style that turns animations and transitions off, then waits until none is running. */
export function freezeAnimations(): void {
  cy.document().then((doc) => {
    if (doc.getElementById('qa-freeze-animations')) return;
    const style = doc.createElement('style');
    style.id = 'qa-freeze-animations';
    style.textContent =
      '*, *::before, *::after { animation: none !important; transition: none !important; caret-color: transparent !important; scroll-behavior: auto !important; }';
    doc.head.appendChild(style);
  });
  cy.document().should((doc) => {
    expect(doc.getAnimations().filter((animation) => animation.playState === 'running'), 'running animations').to.have.length(0);
  });
}
