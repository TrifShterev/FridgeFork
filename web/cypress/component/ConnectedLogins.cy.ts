// features/account/ConnectedLoginsSection on the Security tab: the rows of GET /me/logins, connect and disconnect (both
// dialog variants and every error), the notes, and how the return from a provider (?linked= / ?linkError=) is shown.
// The network is stubbed with cy.intercept. A connect leaves the page, so the stubbed startUrl is only a fragment: the
// browser goes there without loading a new page.
import { createElement, Fragment } from 'react';
import { useLocation } from 'react-router';
import { AccountPage } from '../../src/features/account/AccountPage';
import type { ConnectedLoginDto } from '../../src/api/generated/model/connectedLoginDto';
import type { CurrentUserDto } from '../../src/api/generated/model/currentUserDto';
import {
  ADMIN_USER,
  GOOGLE_USER,
  linkedMethod,
  loginMethod,
  problemResponse,
  stubLogins,
  stubPlans,
  stubProviders,
} from '../support/accountFixtures';
import { dc } from '../support/dc';
import { freezeAnimations } from '../support/freezeAnimations';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected, USER } from '../support/mountConnected';

const LOGINS = '/api/v1/me/logins';
const NAMES = { google: 'Google', facebook: 'Facebook', apple: 'Apple' } as const;
const ALL = [loginMethod('google'), loginMethod('facebook'), loginMethod('apple')];
const key = (name: string) => `account.security.logins.${name}`;

function Probe() {
  const location = useLocation();
  return createElement('p', { 'data-cy': 'probe' }, `${location.pathname}${location.search}`);
}

interface MountOptions {
  lang?: Lang;
  user?: CurrentUserDto;
  methods?: readonly ConnectedLoginDto[];
  hasPassword?: boolean;
  query?: string;
  /** The spec stubs GET /me/logins itself. */
  ownLogins?: boolean;
}

function mountLogins(options: MountOptions = {}) {
  const lang = options.lang ?? 'en';
  const user = options.user ?? USER;
  stubPlans();
  stubProviders([]);
  if (!options.ownLogins) stubLogins(options.methods ?? ALL, options.hasPassword ?? user.hasPassword);
  return mountConnected(lang, createElement(Fragment, null, createElement(AccountPage), createElement(Probe)), {
    user,
    route: { path: '/:lang/account', entry: `/${lang}/account?tab=security${options.query ?? ''}` },
  });
}

afterEach(() => {
  endSession();
});

describe('Sign-in methods: the list', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: the password first, then Google, Facebook, Apple with their state and button`, () => {
      mountLogins({ lang, methods: [loginMethod('apple'), linkedMethod('facebook'), loginMethod('google')] });

      dc('account-logins').find('li').should('have.length', 4);
      dc('account-logins').find('li').eq(0).should('have.attr', 'data-cy', 'account-logins-password');
      ['google', 'facebook', 'apple'].forEach((provider, index) => {
        dc('account-logins').find('li').eq(index + 1).should('have.attr', 'data-cy', `account-logins-${provider}`);
      });
      dc('account-logins-password').should('contain.text', t(lang, key('passwordSet')));
      dc('account-logins-google-state').should('have.text', t(lang, key('notConnected')));
      dc('account-logins-facebook-state').should('have.text', t(lang, key('connected')));
      dc('account-logins-google-connect')
        .should('have.text', t(lang, key('connect')))
        .and('have.attr', 'aria-label', t(lang, key('connectLabel'), { provider: 'Google' }));
      dc('account-logins-facebook-disconnect').should('be.enabled').and('have.text', t(lang, key('disconnect')));
      dc('account-logins-note').should('not.exist');
      dc('account-logins-result').should('not.exist');
    });
  });

  it('the last way to sign in cannot be disconnected and says why', () => {
    mountLogins({ user: GOOGLE_USER, methods: [linkedMethod('google', false), loginMethod('facebook')] });

    dc('account-logins-google-disconnect')
      .should('be.disabled')
      .and('have.attr', 'aria-describedby', 'account-logins-google-reason');
    cy.get('#account-logins-google-reason').should('be.visible').and('have.text', t('en', key('onlyMethod')));
  });

  it('an account without a password is offered "Forgot password"', () => {
    mountLogins({ user: GOOGLE_USER, methods: [linkedMethod('google', false)] });

    dc('account-logins-password').should('contain.text', t('en', key('passwordNotSet')));
    dc('account-logins-set-password').should('have.attr', 'href', '/en/forgot-password');
  });

  it('an Admin sees the admin note and no Connect button', () => {
    mountLogins({ user: ADMIN_USER, methods: ALL.map((m) => ({ ...m, canLink: false })) });

    dc('account-logins-note').should('have.text', t('en', key('adminNote')));
    cy.get('[data-cy$="-connect"]').should('not.exist');
  });

  it('an unconfirmed e-mail shows its note and no Connect button, but Disconnect stays', () => {
    mountLogins({
      user: { ...USER, emailConfirmed: false },
      methods: [linkedMethod('google'), loginMethod('apple', { canLink: false })],
    });

    dc('account-logins-note').should('have.text', t('en', key('confirmEmailNote')));
    cy.get('[data-cy$="-connect"]').should('not.exist');
    dc('account-logins-google-disconnect').should('be.enabled');
  });

  it('with no provider switched on only the password row is left', () => {
    mountLogins({ methods: [] });

    dc('account-logins').find('li').should('have.length', 1);
    dc('account-logins-password').should('be.visible');
    dc('account-logins-note').should('not.exist');
  });

  it('a failed load offers to try again', () => {
    let fail = true;
    cy.intercept({ method: 'GET', pathname: LOGINS }, (request) => {
      request.reply(fail ? problemResponse(500, 'server-error') : { body: { hasPassword: true, methods: ALL } });
    }).as('getLogins');
    mountLogins({ ownLogins: true });

    dc('account-logins-error').should('have.text', t('en', key('loadError')));
    cy.then(() => {
      fail = false;
    });
    dc('account-logins-retry').click();

    dc('account-logins-google').should('be.visible');
    dc('account-logins-error').should('not.exist');
  });

  it('shows a loading state until the answer is there', () => {
    cy.intercept({ method: 'GET', pathname: LOGINS }, { delay: 800, body: { hasPassword: true, methods: ALL } }).as('getLogins');
    mountLogins({ ownLogins: true });

    dc('account-logins-loading').should('exist');
    dc('account-logins-google').should('be.visible');
    dc('account-logins-loading').should('not.exist');
  });
});

describe('Sign-in methods: connecting', () => {
  it('with a password: the field takes focus, Connect waits for it, the body carries it and the browser goes to startUrl', () => {
    cy.intercept(
      { method: 'POST', pathname: `${LOGINS}/google/link` },
      { body: { startUrl: '#start-google' } },
    ).as('link');
    mountLogins();

    dc('account-logins-google-connect').click();
    dc('account-logins-dialog-title').should('have.text', t('en', key('connectTitle'), { provider: 'Google' }));
    dc('account-logins-dialog').should('contain.text', t('en', key('connectBody'), { provider: 'Google' }));
    dc('account-logins-dialog-password').should('have.focus');
    dc('account-logins-dialog-confirm').should('be.disabled');
    dc('account-logins-dialog-password').type('Correct-Horse-9!');
    dc('account-logins-dialog-confirm').click();

    cy.wait('@link').its('request.body').should('deep.equal', { password: 'Correct-Horse-9!', lang: 'en' });
    cy.location('hash').should('eq', '#start-google');
    dc('account-logins-dialog-confirm').should('have.attr', 'aria-busy', 'true');

    // Back button: the page is restored as it was left and must be usable again.
    cy.window().then((win) => {
      win.dispatchEvent(new PageTransitionEvent('pageshow', { persisted: true }));
    });
    dc('account-logins-dialog-confirm').should('not.have.attr', 'aria-busy', 'true');
  });

  it('without a password: no field, password null and the page language', () => {
    cy.intercept(
      { method: 'POST', pathname: `${LOGINS}/apple/link` },
      { body: { startUrl: '#start-apple' } },
    ).as('link');
    mountLogins({ lang: 'fi', user: GOOGLE_USER, methods: [linkedMethod('google', false), loginMethod('apple')] });

    dc('account-logins-apple-connect').click();
    dc('account-logins-dialog-password').should('not.exist');
    dc('account-logins-dialog-confirm').should('be.enabled').click();

    cy.wait('@link').its('request.body').should('deep.equal', { password: null, lang: 'fi' });
    cy.location('hash').should('eq', '#start-apple');
  });

  it('a double submit sends one request', () => {
    cy.intercept({ method: 'POST', pathname: `${LOGINS}/google/link` }, { delay: 600, ...problemResponse(500, 'server-error') }).as('link');
    mountLogins();
    dc('account-logins-google-connect').click();
    dc('account-logins-dialog-password').type('Correct-Horse-9!{enter}{enter}');
    dc('account-logins-dialog-confirm').click({ force: true });

    cy.wait('@link');
    dc('account-logins-dialog-error').should('have.text', t('en', key('errors.generic')));
    cy.get('@link.all').should('have.length', 1);
  });

  it('a wrong password shows under the field, which takes focus', () => {
    cy.intercept({ method: 'POST', pathname: `${LOGINS}/google/link` }, problemResponse(400, 'wrong-password')).as('link');
    mountLogins();
    dc('account-logins-google-connect').click();

    dc('account-logins-dialog-password').type('Wrong-Password-1!{enter}');

    cy.wait('@link');
    dc('account-logins-dialog').should('contain.text', t('en', key('errors.wrongPassword')));
    dc('account-logins-dialog-password').should('have.focus').and('have.attr', 'aria-invalid', 'true');
    dc('account-logins-dialog-error').should('not.exist');
  });

  const ERRORS: [title: string, response: ReturnType<typeof problemResponse>, message: string, refetches: boolean][] = [
    ['reauthentication-required', problemResponse(403, 'forbidden', { code: 'reauthentication-required' }), key('errors.reauth'), false],
    ['locked out (429)', problemResponse(429, 'locked-out'), key('errors.lockedOut'), false],
    ['rate limited (429)', problemResponse(429, 'too-many-requests'), key('errors.lockedOut'), false],
    ['not available (404)', problemResponse(404, 'not-found'), key('errors.unavailable'), true],
    [
      'provider already connected (409)',
      problemResponse(409, 'conflict', { code: 'external-provider-linked' }),
      key('linkErrors.providerLinked'),
      true,
    ],
    ['email-not-confirmed', problemResponse(403, 'forbidden', { code: 'email-not-confirmed' }), key('confirmEmailNote'), false],
    ['an Admin', problemResponse(403, 'forbidden', { code: 'external-login-not-allowed-for-role' }), key('adminNote'), false],
    ['a server error', problemResponse(500, 'server-error'), key('errors.generic'), false],
  ];

  ERRORS.forEach(([title, response, message, refetches]) => {
    it(`${title}: the dialog says so and stays usable`, () => {
      cy.intercept({ method: 'POST', pathname: `${LOGINS}/google/link` }, response).as('link');
      mountLogins();
      dc('account-logins-google-connect').click();

      dc('account-logins-dialog-password').type('Correct-Horse-9!{enter}');

      cy.wait('@link');
      dc('account-logins-dialog-error').should('have.text', t('en', message, { provider: 'Google' }));
      dc('account-logins-dialog-confirm').should('not.have.attr', 'aria-busy', 'true');
      if (refetches) cy.get('@getLogins.all').should('have.length.at.least', 2);
    });
  });

  it('a network failure says so', () => {
    cy.intercept({ method: 'POST', pathname: `${LOGINS}/google/link` }, { forceNetworkError: true }).as('link');
    mountLogins();
    dc('account-logins-google-connect').click();

    dc('account-logins-dialog-password').type('Correct-Horse-9!{enter}');

    dc('account-logins-dialog-error').should('have.text', t('en', 'errors.network'));
  });

  it('Cancel closes without a request, gives focus back, and the next opening is clean', () => {
    cy.intercept({ method: 'POST', pathname: `${LOGINS}/google/link` }, problemResponse(500, 'server-error')).as('link');
    mountLogins();
    dc('account-logins-google-connect').focus().click();
    dc('account-logins-dialog-password').type('something');

    dc('account-logins-dialog-cancel').click();

    dc('account-logins-dialog-confirm').should('not.exist');
    dc('account-logins-google-connect').should('have.focus');
    cy.get('@link.all').should('have.length', 0);
    dc('account-logins-google-connect').click();
    dc('account-logins-dialog-password').should('have.value', '');
  });
});

describe('Sign-in methods: disconnecting', () => {
  function stubAfterDisconnect(before: readonly ConnectedLoginDto[], after: readonly ConnectedLoginDto[], hasPassword: boolean) {
    const flag = { done: false };
    cy.intercept({ method: 'GET', pathname: LOGINS }, (request) => {
      request.reply({ body: { hasPassword, methods: flag.done ? after : before } });
    }).as('getLogins');
    cy.intercept({ method: 'DELETE', pathname: `${LOGINS}/google` }, (request) => {
      flag.done = true;
      request.reply({ statusCode: 204 });
    }).as('unlink');
  }

  it('with a password: focus starts on Cancel, the password is sent, the row changes and focus stays on the page', () => {
    stubAfterDisconnect([linkedMethod('google')], [loginMethod('google')], true);
    mountLogins({ ownLogins: true });

    dc('account-logins-google-disconnect').focus().click();
    dc('account-logins-dialog-title').should('have.text', t('en', key('disconnectTitle'), { provider: 'Google' }));
    dc('account-logins-dialog-cancel').should('have.focus');
    dc('account-logins-dialog-confirm').should('be.disabled');
    dc('account-logins-dialog-password').type('Correct-Horse-9!');
    dc('account-logins-dialog-confirm').click();

    cy.wait('@unlink').its('request.body').should('deep.equal', { password: 'Correct-Horse-9!' });
    dc('account-logins-toast').should('contain.text', t('en', key('disconnected'), { provider: 'Google' }));
    dc('account-logins-google-state').should('have.text', t('en', key('notConnected')));
    dc('account-logins-dialog-confirm').should('not.exist');
    cy.document().should((doc) => {
      expect(doc.activeElement).not.to.equal(doc.body);
    });
  });

  it('without a password the body is {}', () => {
    stubAfterDisconnect([linkedMethod('google'), linkedMethod('apple')], [loginMethod('google'), linkedMethod('apple', false)], false);
    mountLogins({ user: GOOGLE_USER, ownLogins: true });

    dc('account-logins-google-disconnect').click();
    dc('account-logins-dialog-password').should('not.exist');
    dc('account-logins-dialog-confirm').click();

    cy.wait('@unlink').its('request.body').should('deep.equal', {});
    dc('account-logins-apple-disconnect').should('be.disabled');
  });

  const ERRORS: [title: string, response: ReturnType<typeof problemResponse>, message: string][] = [
    ['last-sign-in-method (409)', problemResponse(409, 'conflict', { code: 'last-sign-in-method' }), key('onlyMethod')],
    ['not connected (404)', problemResponse(404, 'not-found'), key('errors.notConnected')],
    ['reauthentication-required', problemResponse(403, 'forbidden', { code: 'reauthentication-required' }), key('errors.reauth')],
    ['locked out (429)', problemResponse(429, 'locked-out'), key('errors.lockedOut')],
  ];

  ERRORS.forEach(([title, response, message]) => {
    it(`${title}: the dialog says so`, () => {
      cy.intercept({ method: 'DELETE', pathname: `${LOGINS}/google` }, response).as('unlink');
      mountLogins({ methods: [linkedMethod('google')] });
      dc('account-logins-google-disconnect').click();

      dc('account-logins-dialog-password').type('Correct-Horse-9!{enter}');

      cy.wait('@unlink');
      dc('account-logins-dialog-error').should('have.text', t('en', message, { provider: 'Google' }));
    });
  });

  it('a double submit sends one request', () => {
    cy.intercept({ method: 'DELETE', pathname: `${LOGINS}/google` }, { delay: 600, statusCode: 204 }).as('unlink');
    mountLogins({ methods: [linkedMethod('google')] });
    dc('account-logins-google-disconnect').click();

    dc('account-logins-dialog-password').type('Correct-Horse-9!{enter}{enter}');
    dc('account-logins-dialog-confirm').click({ force: true });

    cy.wait('@unlink');
    dc('account-logins-toast').should('be.visible');
    cy.get('@unlink.all').should('have.length', 1);
  });
});

describe('Sign-in methods: back from the provider', () => {
  const methods = [linkedMethod('google'), loginMethod('facebook'), loginMethod('apple')];

  LANGS.forEach((lang) => {
    (['google', 'facebook', 'apple'] as const).forEach((provider) => {
      it(`/${lang}: ?linked=${provider} says it is connected, takes focus and leaves the address`, () => {
        mountLogins({ lang, methods, query: `&linked=${provider}` });

        dc('account-logins-result')
          .should('have.text', t(lang, key('linked'), { provider: NAMES[provider] }))
          .and('have.attr', 'role', 'status')
          .and('have.focus');
        dc('probe').should('have.text', `/${lang}/account?tab=security`);
      });
    });

    (
      [
        ['external-login-taken', 'taken'],
        ['external-provider-linked', 'providerLinked'],
        ['external-refused', 'refused'],
        ['external-failed', 'failed'],
      ] as const
    ).forEach(([code, name]) => {
      it(`/${lang}: ?linkError=${code} shows its message and leaves the address`, () => {
        mountLogins({ lang, methods, query: `&linkError=${code}` });

        dc('account-logins-result')
          .should('have.text', t(lang, key(`linkErrors.${name}`)))
          .and('have.attr', 'role', 'alert')
          .and('have.focus');
        dc('probe').should('have.text', `/${lang}/account?tab=security`);
      });
    });
  });

  ['&linked=twitter', '&linkError=%3Cb%3Eboom%3C%2Fb%3E', '&linkError=toString', '&linked=__proto__', '&linked='].forEach((query) => {
    it(`an unknown value (${query}) shows nothing and is removed`, () => {
      mountLogins({ methods, query });

      dc('account-logins-google').should('be.visible');
      dc('account-logins-result').should('not.exist');
      dc('probe').should('have.text', '/en/account?tab=security');
    });
  });
});

describe('Sign-in methods: small screens and accessibility', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: no horizontal overflow at 390px, in the list and in the dialog`, () => {
      cy.viewport(390, 800);
      mountLogins({ lang, user: GOOGLE_USER, methods: [linkedMethod('google', false), loginMethod('facebook'), loginMethod('apple')] });
      const fits = () =>
        cy.get('[data-cy="account-logins"]').should(($section) => {
          const doc = $section[0]?.ownerDocument.documentElement;
          expect(doc?.scrollWidth).to.be.at.most(doc?.clientWidth ?? 0);
          [$section[0], ...$section.find('li, button')].forEach((node) => {
            expect((node as HTMLElement).getBoundingClientRect().right).to.be.at.most(390);
          });
        });

      fits();
      dc('account-logins-facebook-connect').click();
      dc('account-logins-dialog-confirm').should('be.visible');
      dc('account-logins-dialog').should(($dialog) => {
        expect($dialog[0]?.getBoundingClientRect().right).to.be.at.most(390);
      });
    });
  });

  it('the list and the dialog have no serious accessibility violation', () => {
    mountLogins({ methods: [linkedMethod('google'), loginMethod('facebook'), loginMethod('apple')] });
    dc('account-logins-google').should('be.visible');
    cy.injectAxe();
    cy.checkA11y('[data-cy="account-logins"]', { includedImpacts: ['serious', 'critical'] });

    dc('account-logins-google-disconnect').click();
    dc('account-logins-dialog-confirm').should('exist');
    // The dialog fades in: a contrast check of a half-transparent frame is meaningless.
    freezeAnimations();
    cy.checkA11y('[data-cy="account-logins-dialog"]', { includedImpacts: ['serious', 'critical'] });
  });
});
