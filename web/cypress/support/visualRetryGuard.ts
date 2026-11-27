/// <reference types="cypress" />
// Lets a visual spec use test retries for the Electron `cy.screenshot()` timeout flake only. A test that failed an attempt
// for any other reason (an image diff, a size mismatch, a failed assertion) is failed again on every retry, so a visual
// difference can never turn green by being retried. Call it inside the describe that has `retries`. Owner: qa-test.
const failedForRealReason = new Set<string>();

export const RETRY_GUARD_MESSAGE = 'visual diff on an earlier attempt: retries only cover screenshot timeouts';

export function guardVisualRetries(): void {
  beforeEach(function (this: Mocha.Context) {
    const title = this.currentTest?.fullTitle() ?? '';
    if (failedForRealReason.has(title)) throw new Error(RETRY_GUARD_MESSAGE);
  });

  afterEach(function (this: Mocha.Context) {
    const test = this.currentTest;
    if (test?.state !== 'failed') return;
    const message = (test.err as { message?: string } | undefined)?.message ?? '';
    if (message.includes(RETRY_GUARD_MESSAGE)) return;
    const isScreenshotTimeout = message.includes('cy.screenshot()') && message.includes('timed out');
    if (!isScreenshotTimeout) failedForRealReason.add(test.fullTitle());
  });
}
