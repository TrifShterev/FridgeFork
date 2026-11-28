/// <reference types="cypress" />
// Lets a visual spec use test retries for the Electron `cy.screenshot()` timeout flake only. A test that failed an attempt
// for any other reason (an image diff, a size mismatch, a failed assertion) is failed again on every retry, so a visual
// difference can never turn green by being retried. Call it inside the describe that has `retries`. Owner: qa-test.
//
// The retry fails inside the test, at `cy.matchImage`, never in a hook: a failing hook makes Mocha/Cypress skip the sibling
// tests of the suite, and that would hide them.
const failedForRealReason = new Set<string>();
let currentTestIsPoisoned = false;
let matchImageGuarded = false;

export const RETRY_GUARD_MESSAGE = 'visual diff on an earlier attempt: retries only cover screenshot timeouts';

/** Wraps `cy.matchImage` once: on a retry of a test that failed for a real reason, it throws instead of comparing. */
function guardMatchImage(): void {
  if (matchImageGuarded) return;
  matchImageGuarded = true;
  const overwrite = Cypress.Commands.overwrite as unknown as (name: string, fn: (original: (...args: unknown[]) => unknown, ...args: unknown[]) => unknown) => void;
  overwrite('matchImage', (original, ...args) => {
    if (currentTestIsPoisoned) throw new Error(RETRY_GUARD_MESSAGE);
    return original(...args);
  });
}

export function guardVisualRetries(): void {
  guardMatchImage();

  beforeEach(function (this: Mocha.Context) {
    const title = this.currentTest?.fullTitle() ?? '';
    currentTestIsPoisoned = failedForRealReason.has(title);
  });

  afterEach(function (this: Mocha.Context) {
    const test = this.currentTest;
    currentTestIsPoisoned = false;
    if (test?.state !== 'failed') return;
    const message = (test.err as { message?: string } | undefined)?.message ?? '';
    if (message.includes(RETRY_GUARD_MESSAGE)) return;
    const isScreenshotTimeout = message.includes('cy.screenshot()') && message.includes('timed out');
    if (!isScreenshotTimeout) failedForRealReason.add(test.fullTitle());
  });
}
