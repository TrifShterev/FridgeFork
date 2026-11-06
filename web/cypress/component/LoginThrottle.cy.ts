/// <reference types="cypress" />
// features/auth/LoginPage under the progressive sign-in throttle (429 `locked-out` + Retry-After), with the network
// stubbed by cy.intercept so no API runs. The ticking countdown, the disabled submit, the hidden live region that
// announces the wait once, and the "restart to the password form" rule of the code step (a wait longer than the 5-minute
// 2FA challenge). cy.clock fakes only Date and setInterval (what the countdown uses) so TanStack Query's own timers run.
import { createElement } from 'react';
import { LoginPage } from '../../src/features/auth/LoginPage';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

const LOGIN = '/api/v1/auth/login';
const TWO_FACTOR = '/api/v1/auth/login/2fa';
const ENROL_START = '/api/v1/auth/2fa/enrol/start';
const ENROL_CONFIRM = '/api/v1/auth/2fa/enrol/confirm';

function lockedOut(retryAfter: number | null) {
  return {
    statusCode: 429,
    headers: {
      'content-type': 'application/problem+json',
      ...(retryAfter === null ? {} : { 'retry-after': String(retryAfter) }),
    },
    body: {
      type: 'https://fridgefork.app/problems/locked-out',
      title: 'Too many failed attempts',
      status: 429,
      traceId: '00-test',
    },
  };
}

function challenge(status: 'twoFactorRequired' | 'enrolmentRequired') {
  return {
    body: {
      status,
      session: null,
      challenge: { token: 'challenge-token', expiresAt: '2030-01-01T00:00:00Z' },
    },
  };
}

function wrongCode() {
  return {
    statusCode: 401,
    headers: { 'content-type': 'application/problem+json' },
    body: { type: 'https://fridgefork.app/problems/invalid-code', title: 'Invalid code', status: 401, traceId: '00-test' },
  };
}

function mountLogin(lang: Lang = 'en') {
  cy.clock(Date.now(), ['Date', 'setInterval', 'clearInterval']);
  return mountConnected(lang, createElement(LoginPage));
}

function submitPassword() {
  dc('auth-login-email').type('cook@example.com');
  dc('auth-login-password').type('Wrong-Password-1!');
  dc('auth-login-submit').click();
}

/** The hidden polite live region of the notice (the only role=status inside the visible form step). */
function liveRegion(formName: string) {
  return dc(formName).find('[role="status"]');
}

function reachCodeStep() {
  cy.intercept({ method: 'POST', pathname: LOGIN }, challenge('twoFactorRequired')).as('login');
  submitPassword();
  cy.wait('@login');
  dc('auth-code-step').should('be.visible');
}

function submitCode() {
  dc('auth-code-code').type('123456');
  dc('auth-code-submit').click();
}

afterEach(() => {
  endSession();
});

describe('Login: the password step under a throttle', () => {
  it('shows a ticking countdown, disables submit, stays on the form, and enables submit when the wait is over', () => {
    cy.intercept({ method: 'POST', pathname: LOGIN }, lockedOut(27)).as('login');
    mountLogin();

    submitPassword();
    cy.wait('@login');

    dc('auth-login-countdown').should('have.text', t('en', 'auth.errors.lockedOutCountdown', { time: '0:27' }));
    dc('auth-login-submit').should('be.disabled');
    dc('auth-login-form').should('be.visible');
    dc('auth-login-error').should('not.exist');
    dc('auth-code-step').should('not.exist');
    dc('auth-login-email').should('have.value', 'cook@example.com');

    cy.tick(10_000);
    dc('auth-login-countdown').should('have.text', t('en', 'auth.errors.lockedOutCountdown', { time: '0:17' }));
    dc('auth-login-submit').should('be.disabled');

    cy.tick(17_000);
    dc('auth-login-countdown').should('not.exist');
    dc('auth-login-submit').should('be.enabled');
    dc('auth-login-form').should('be.visible');
  });

  it('keeps the countdown honest after a pause: the time left comes from the clock, not from counted ticks', () => {
    cy.intercept({ method: 'POST', pathname: LOGIN }, lockedOut(90)).as('login');
    mountLogin();

    submitPassword();
    cy.wait('@login');
    dc('auth-login-countdown').should('have.text', t('en', 'auth.errors.lockedOutCountdown', { time: '1:30' }));

    cy.tick(61_000);

    dc('auth-login-countdown').should('have.text', t('en', 'auth.errors.lockedOutCountdown', { time: '0:29' }));
  });

  it('does not send a request while locked: pressing Enter in the form does nothing', () => {
    cy.intercept({ method: 'POST', pathname: LOGIN }, lockedOut(27)).as('login');
    mountLogin();
    submitPassword();
    cy.wait('@login');
    cy.get('@login.all').should('have.length', 1);

    dc('auth-login-password').type('{enter}');

    cy.get('@login.all').should('have.length', 1);
    dc('auth-login-countdown').should('be.visible');
  });

  it('announces the wait once in a hidden live region, then "You can try again now."', () => {
    cy.intercept({ method: 'POST', pathname: LOGIN }, lockedOut(27)).as('login');
    mountLogin();
    liveRegion('auth-login-form').should('have.text', '');

    submitPassword();
    cy.wait('@login');

    const announcement = t('en', 'auth.errors.lockedOutCountdown', { time: '0:27' });
    liveRegion('auth-login-form').should('have.text', announcement).and('have.attr', 'aria-live', 'polite');
    dc('auth-login-countdown').should('have.attr', 'aria-hidden', 'true');

    cy.tick(5_000);
    dc('auth-login-countdown').should('have.text', t('en', 'auth.errors.lockedOutCountdown', { time: '0:22' }));
    liveRegion('auth-login-form').should('have.text', announcement); // not re-announced every second

    cy.tick(25_000);
    liveRegion('auth-login-form').should('have.text', t('en', 'auth.errors.lockedOutOver'));
    dc('auth-login-countdown').should('not.exist');
  });

  it('uses the shortest throttle step (0:30) when the answer carries no Retry-After', () => {
    cy.intercept({ method: 'POST', pathname: LOGIN }, lockedOut(null)).as('login');
    mountLogin();

    submitPassword();
    cy.wait('@login');

    dc('auth-login-countdown').should('have.text', t('en', 'auth.errors.lockedOutCountdown', { time: '0:30' }));
  });

  [
    [7200, '2 h'],
    [5400, '1 h 30 min'],
    [3600, '1 h'],
    [3599, '59:59'],
    [600, '10:00'],
    [86_400, '24 h'],
  ].forEach(([seconds, shown]) => {
    it(`a ${String(seconds)} s wait reads "${String(shown)}"`, () => {
      cy.intercept({ method: 'POST', pathname: LOGIN }, lockedOut(Number(seconds))).as('login');
      mountLogin();

      submitPassword();
      cy.wait('@login');

      dc('auth-login-countdown').should('have.text', t('en', 'auth.errors.lockedOutCountdown', { time: String(shown) }));
      dc('auth-login-submit').should('be.disabled');
    });
  });

  it('a wrong password (401) is not a throttle: an error text, no countdown, submit stays enabled', () => {
    cy.intercept(
      { method: 'POST', pathname: LOGIN },
      {
        statusCode: 401,
        headers: { 'content-type': 'application/problem+json' },
        body: { type: 'https://fridgefork.app/problems/invalid-credentials', title: 'x', status: 401, traceId: '00-test' },
      },
    ).as('login');
    mountLogin();

    submitPassword();
    cy.wait('@login');

    dc('auth-login-error').should('have.text', t('en', 'auth.errors.invalidCredentials'));
    dc('auth-login-countdown').should('not.exist');
    dc('auth-login-submit').should('be.enabled');
  });

  LANGS.forEach((lang) => {
    it(`${lang}: the countdown sentence follows the UI language`, () => {
      cy.intercept({ method: 'POST', pathname: LOGIN }, lockedOut(27)).as('login');
      mountLogin(lang);

      dc('auth-login-email').type('cook@example.com');
      dc('auth-login-password').type('Wrong-Password-1!');
      dc('auth-login-submit').click();
      cy.wait('@login');

      dc('auth-login-countdown').should('have.text', t(lang, 'auth.errors.lockedOutCountdown', { time: '0:27' }));
      liveRegion('auth-login-form').should('have.text', t(lang, 'auth.errors.lockedOutCountdown', { time: '0:27' }));
      cy.tick(27_000);
      liveRegion('auth-login-form').should('have.text', t(lang, 'auth.errors.lockedOutOver'));
    });
  });

});

describe('Login: the code step under a throttle', () => {
  it('a short wait stays on the code step with its own countdown and a disabled submit', () => {
    mountLogin();
    reachCodeStep();
    cy.intercept({ method: 'POST', pathname: TWO_FACTOR }, lockedOut(27)).as('twoFactor');

    submitCode();
    cy.wait('@twoFactor');

    dc('auth-code-countdown').should('have.text', t('en', 'auth.errors.lockedOutCountdown', { time: '0:27' }));
    dc('auth-code-submit').should('be.disabled');
    dc('auth-code-step').should('be.visible');
    dc('auth-login-form').should('not.exist');
    dc('auth-login-countdown').should('not.exist');
    dc('auth-code-error').should('not.exist');
    liveRegion('auth-code-form').should('have.text', t('en', 'auth.errors.lockedOutCountdown', { time: '0:27' }));

    cy.tick(27_000);
    dc('auth-code-countdown').should('not.exist');
    dc('auth-code-submit').should('be.enabled');
    dc('auth-code-step').should('be.visible');
    liveRegion('auth-code-form').should('have.text', t('en', 'auth.errors.lockedOutOver'));
  });

  it('a wait of exactly the challenge life (280 s) still stays on the code step', () => {
    mountLogin();
    reachCodeStep();
    cy.intercept({ method: 'POST', pathname: TWO_FACTOR }, lockedOut(280)).as('twoFactor');

    submitCode();
    cy.wait('@twoFactor');

    dc('auth-code-countdown').should('have.text', t('en', 'auth.errors.lockedOutCountdown', { time: '4:40' }));
    dc('auth-login-form').should('not.exist');
  });

  it('a 281 s wait outlives the 5-minute challenge: back to the password form, counting down', () => {
    mountLogin();
    reachCodeStep();
    cy.intercept({ method: 'POST', pathname: TWO_FACTOR }, lockedOut(281)).as('twoFactor');

    submitCode();
    cy.wait('@twoFactor');

    dc('auth-login-form').should('be.visible');
    dc('auth-code-step').should('not.exist');
    dc('auth-login-countdown').should('have.text', t('en', 'auth.errors.lockedOutCountdown', { time: '4:41' }));
    dc('auth-login-submit').should('be.disabled');
  });

  it('a 600 s wait restarts to the password form showing 10:00, with the password cleared', () => {
    mountLogin();
    reachCodeStep();
    cy.intercept({ method: 'POST', pathname: TWO_FACTOR }, lockedOut(600)).as('twoFactor');

    submitCode();
    cy.wait('@twoFactor');

    dc('auth-login-form').should('be.visible');
    dc('auth-code-step').should('not.exist');
    dc('auth-login-countdown').should('have.text', t('en', 'auth.errors.lockedOutCountdown', { time: '10:00' }));
    dc('auth-login-submit').should('be.disabled');
    dc('auth-login-error').should('not.exist');
    dc('auth-login-password').should('have.value', '');

    cy.tick(600_000);
    dc('auth-login-countdown').should('not.exist');
    dc('auth-login-submit').should('be.enabled');
  });

  it('the long format on a restart: 7200 s reads "2 h"', () => {
    mountLogin();
    reachCodeStep();
    cy.intercept({ method: 'POST', pathname: TWO_FACTOR }, lockedOut(7200)).as('twoFactor');

    submitCode();
    cy.wait('@twoFactor');

    dc('auth-login-countdown').should('have.text', t('en', 'auth.errors.lockedOutCountdown', { time: '2 h' }));
  });

  it('a wrong code (401) is not a throttle: an error text, no countdown', () => {
    mountLogin();
    reachCodeStep();
    cy.intercept({ method: 'POST', pathname: TWO_FACTOR }, wrongCode()).as('twoFactor');

    submitCode();
    cy.wait('@twoFactor');

    dc('auth-code-error').should('have.text', t('en', 'auth.errors.invalidCode'));
    dc('auth-code-countdown').should('not.exist');
    dc('auth-code-submit').should('be.enabled');
  });
});

describe('Login: the enrolment step under a throttle', () => {
  const ENROLMENT = {
    sharedKey: 'ABCDEFGHIJKLMNOP',
    authenticatorUri: 'otpauth://totp/FridgeFork:admin@example.com?secret=ABCDEFGHIJKLMNOP&issuer=FridgeFork&digits=6&period=30',
    digits: 6,
    periodSeconds: 30,
  };

  function reachEnrolStep() {
    cy.intercept({ method: 'POST', pathname: LOGIN }, challenge('enrolmentRequired')).as('login');
    cy.intercept({ method: 'POST', pathname: ENROL_START }, { body: ENROLMENT }).as('enrolStart');
    submitPassword();
    cy.wait('@login');
    cy.wait('@enrolStart');
    dc('auth-enrol-form').should('be.visible');
  }

  function submitEnrolCode() {
    dc('auth-enrol-code').type('123456');
    dc('auth-enrol-submit').click();
  }

  it('a short wait stays on the enrolment step with its own countdown and a disabled submit', () => {
    mountLogin();
    reachEnrolStep();
    cy.intercept({ method: 'POST', pathname: ENROL_CONFIRM }, lockedOut(45)).as('confirm');

    submitEnrolCode();
    cy.wait('@confirm');

    dc('auth-enrol-countdown').should('have.text', t('en', 'auth.errors.lockedOutCountdown', { time: '0:45' }));
    dc('auth-enrol-submit').should('be.disabled');
    dc('auth-enrol-key').should('be.visible');
    dc('auth-login-form').should('not.exist');

    cy.tick(45_000);
    dc('auth-enrol-countdown').should('not.exist');
    dc('auth-enrol-submit').should('be.enabled');
  });

  it('a long wait restarts to the password form with the countdown', () => {
    mountLogin();
    reachEnrolStep();
    cy.intercept({ method: 'POST', pathname: ENROL_CONFIRM }, lockedOut(900)).as('confirm');

    submitEnrolCode();
    cy.wait('@confirm');

    dc('auth-login-form').should('be.visible');
    dc('auth-enrol-form').should('not.exist');
    dc('auth-login-countdown').should('have.text', t('en', 'auth.errors.lockedOutCountdown', { time: '15:00' }));
    dc('auth-login-submit').should('be.disabled');
  });
});
