/// <reference types="cypress" />
// The legal re-acceptance dialog (features/legal/LegalReacceptGate), mounted at the app root. It opens while GET /me reports
// `pendingLegal`, lists only the changed documents, cannot be dismissed, unlocks Accept only when every box is ticked, posts
// exactly `pendingLegal` and closes once /me is up to date. A stale answer (400 mismatch) shows a notice and reloads /me; any
// other failure shows the generic error. A 403 `legal-acceptance-required` on a write reloads /me and opens the dialog.
// The network is stubbed with cy.intercept: no API runs. Owner: qa-test.
import { QueryClientProvider } from '@tanstack/react-query';
import { createElement } from 'react';
import { setAccessToken } from '../../src/api/authToken';
import type { CurrentUserDto } from '../../src/api/generated/model/currentUserDto';
import type { PendingLegalDto } from '../../src/api/generated/model/pendingLegalDto';
import { useUpdateMyPreferences } from '../../src/api/generated/endpoints/me/me';
import { createQueryClient } from '../../src/api/queryClient';
import { ApiError, isLegalAcceptanceRequired } from '../../src/api/problem';
import { LEGAL_VERSION } from '../../src/features/legal/legalVersion';
import { LegalReacceptGate } from '../../src/features/legal/LegalReacceptGate';
import { activateLanguage } from '../../src/i18n/i18n';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, USER } from '../support/mountConnected';

const CURRENT = LEGAL_VERSION;
const PROBLEM_BASE = 'https://fridgefork.app/problems/';

const ALL_PENDING: PendingLegalDto = { version: CURRENT, documents: ['terms', 'conduct', 'contentLicence', 'privacy'] };
const PRIVACY_ONLY: PendingLegalDto = { version: CURRENT, documents: ['privacy'] };

afterEach(() => {
  endSession();
});

/** The signed-in account with `pendingLegal` set (or null: up to date). */
function userWith(pendingLegal: PendingLegalDto | null): CurrentUserDto {
  return { ...USER, pendingLegal };
}

/** An RFC 7807 body of the API: a stable `type` slug and, for the legal problems, a `code`. */
function problem(slug: string, status: number, code?: string): Record<string, unknown> {
  return { type: `${PROBLEM_BASE}${slug}`, title: slug, status, traceId: 'trace-test', ...(code ? { code } : {}) };
}

/** GET /me answers with `state.me`, read at each call, so a spec can change what /me says between two calls. */
function stubMe(initial: CurrentUserDto): { me: CurrentUserDto } {
  const state = { me: initial };
  cy.intercept({ method: 'GET', pathname: '/api/v1/me' }, (req) => {
    req.reply({ body: state.me });
  }).as('getMe');
  return state;
}

/** A gated write (PUT /me/preferences): the stand-in for any /me or /admin write that the legal gate can refuse. */
function GatedWriteHarness() {
  const save = useUpdateMyPreferences();
  return createElement(
    'button',
    {
      type: 'button',
      'data-cy': 'harness-save',
      onClick: () => {
        save.mutate({ data: { commentEmails: false } });
      },
    },
    'Save',
  );
}

/** Mounts the gate the way the app does: the real query client (its MutationCache reloads /me on a 403) and the language. */
function mountGate(lang: Lang, options: { harness?: boolean } = {}): Cypress.Chainable {
  const client = createQueryClient();
  return cy
    .then(() => {
      setAccessToken('component-test-token');
      return activateLanguage(lang);
    })
    .then(() =>
      cy.mount(
        createElement(QueryClientProvider, { client }, createElement(LegalReacceptGate), options.harness ? createElement(GatedWriteHarness) : null),
      ),
    );
}

/**
 * Ticks one document's box by clicking its label, as a user does: the native input sits under the decorative box, so
 * Cypress refuses to `check()` it directly, while a click on the label toggles it.
 */
function tick(slug: string): void {
  dc(`legal-reaccept-check-${slug}-label`).click();
  dc(`legal-reaccept-check-${slug}`).should('be.checked');
}

function tickAll(): void {
  tick('terms');
  tick('conduct');
  tick('content-licence');
  tick('privacy');
}

describe('LegalReacceptGate', () => {
  // ---------------------------------------------------------------- when it shows

  it('stays closed while nothing is pending', () => {
    stubMe(userWith(null));
    mountGate('en');

    cy.wait('@getMe');
    dc('legal-reaccept-dialog').should('not.exist');
  });

  it('opens when /me reports pendingLegal, and lists only the changed documents', () => {
    stubMe(userWith(PRIVACY_ONLY));
    mountGate('en');

    cy.wait('@getMe');
    dc('legal-reaccept-dialog').should('be.visible');
    dc('legal-reaccept-dialog-title').should('have.text', t('en', 'legal.reaccept.title'));
    dc('legal-reaccept-doc-privacy').should('exist');
    dc('legal-reaccept-doc-terms').should('not.exist');
    dc('legal-reaccept-doc-content-licence').should('not.exist');
    dc('legal-reaccept-doc-conduct').should('not.exist');
  });

  it('lists all four documents when all of them changed', () => {
    stubMe(userWith(ALL_PENDING));
    mountGate('en');

    cy.wait('@getMe');
    dc('legal-reaccept-doc-terms').should('exist');
    dc('legal-reaccept-doc-conduct').should('exist');
    dc('legal-reaccept-doc-content-licence').should('exist');
    dc('legal-reaccept-doc-privacy').should('exist');
  });

  // ---------------------------------------------------------------- it cannot be dismissed

  it('cannot be dismissed: Escape, a backdrop click and the (absent) close control do nothing', () => {
    stubMe(userWith(ALL_PENDING));
    mountGate('en');

    cy.wait('@getMe');
    dc('legal-reaccept-dialog').should('be.visible');
    dc('legal-reaccept-dialog-close').should('not.exist');
    // The native dialog's Escape fires `cancel`; the gate prevents it and ignores it.
    dc('legal-reaccept-dialog').trigger('cancel');
    dc('legal-reaccept-dialog').should('have.attr', 'open');
    // Escape from the keyboard (synthetic key events do not close a native dialog either way).
    cy.get('body').type('{esc}');
    dc('legal-reaccept-dialog').should('have.attr', 'open');
    // A click outside the box (the backdrop) is ignored too.
    dc('legal-reaccept-dialog').click('topLeft', { force: true });
    dc('legal-reaccept-dialog').should('have.attr', 'open');
  });

  // ---------------------------------------------------------------- the boxes and Accept

  it('the boxes start unticked, and Accept stays disabled until every document is ticked', () => {
    stubMe(userWith(ALL_PENDING));
    mountGate('en');

    cy.wait('@getMe');
    dc('legal-reaccept-check-terms').should('not.be.checked');
    dc('legal-reaccept-check-conduct').should('not.be.checked');
    dc('legal-reaccept-check-content-licence').should('not.be.checked');
    dc('legal-reaccept-check-privacy').should('not.be.checked');
    dc('legal-reaccept-accept').should('be.disabled');

    tick('terms');
    tick('conduct');
    tick('content-licence');
    dc('legal-reaccept-accept').should('be.disabled');

    tick('privacy');
    dc('legal-reaccept-accept').should('not.be.disabled');
  });

  it('each document links to its page, in a new tab, with rel="noopener noreferrer"', () => {
    stubMe(userWith(ALL_PENDING));
    mountGate('en');

    cy.wait('@getMe');
    const links: Array<[string, string]> = [
      ['terms', '/en/terms'],
      ['conduct', '/en/terms#conduct'],
      ['content-licence', '/en/terms#content'],
      ['privacy', '/en/privacy'],
    ];
    links.forEach(([slug, href]) => {
      dc(`legal-reaccept-link-${slug}`)
        .should('have.attr', 'href', href)
        .and('have.attr', 'target', '_blank')
        .and('have.attr', 'rel', 'noopener noreferrer');
    });
  });

  // ---------------------------------------------------------------- accepting

  it('Accept sends pendingLegal back, reloads /me, and closes once /me is up to date', () => {
    const me = stubMe(userWith(PRIVACY_ONLY));
    cy.intercept({ method: 'POST', pathname: '/api/v1/me/legal-acceptance' }, (req) => {
      me.me = USER;
      req.reply({ statusCode: 204, body: '' });
    }).as('accept');
    mountGate('en');

    cy.wait('@getMe');
    tick('privacy');
    dc('legal-reaccept-accept').click();

    cy.wait('@accept').its('request.body').should('deep.equal', { version: CURRENT, documents: ['privacy'] });
    cy.get('@getMe.all').should('have.length.at.least', 2);
    dc('legal-reaccept-dialog').should('not.exist');
  });

  it('Accept with all four ticked sends all four, in the order pendingLegal lists them', () => {
    const me = stubMe(userWith(ALL_PENDING));
    cy.intercept({ method: 'POST', pathname: '/api/v1/me/legal-acceptance' }, (req) => {
      me.me = USER;
      req.reply({ statusCode: 204, body: '' });
    }).as('accept');
    mountGate('en');

    cy.wait('@getMe');
    tickAll();
    dc('legal-reaccept-accept').click();

    cy.wait('@accept')
      .its('request.body')
      .should('deep.equal', { version: CURRENT, documents: ['terms', 'conduct', 'contentLicence', 'privacy'] });
    dc('legal-reaccept-dialog').should('not.exist');
  });

  ['legal-documents-mismatch', 'legal-version-mismatch'].forEach((code) => {
    it(`a stale answer (400 ${code}) shows the stale notice, reloads /me and keeps the dialog open`, () => {
      stubMe(userWith(PRIVACY_ONLY));
      cy.intercept({ method: 'POST', pathname: '/api/v1/me/legal-acceptance' }, {
        statusCode: 400,
        body: problem('validation', 400, code),
      }).as('accept');
      mountGate('en');

      cy.wait('@getMe');
      tick('privacy');
      dc('legal-reaccept-accept').click();

      cy.wait('@accept');
      dc('legal-reaccept-error').should('have.text', t('en', 'legal.reaccept.stale'));
      cy.get('@getMe.all').should('have.length.at.least', 2);
      dc('legal-reaccept-dialog').should('be.visible');
    });
  });

  it('any other failure shows the generic error and keeps the dialog open', () => {
    stubMe(userWith(PRIVACY_ONLY));
    cy.intercept({ method: 'POST', pathname: '/api/v1/me/legal-acceptance' }, {
      statusCode: 500,
      body: problem('unknown', 500),
    }).as('accept');
    mountGate('en');

    cy.wait('@getMe');
    tick('privacy');
    dc('legal-reaccept-accept').click();

    cy.wait('@accept');
    dc('legal-reaccept-error').should('have.text', t('en', 'legal.reaccept.error'));
    dc('legal-reaccept-dialog').should('be.visible');
  });

  // ---------------------------------------------------------------- log out

  it('Log out ends the session and closes the dialog', () => {
    stubMe(userWith(ALL_PENDING));
    cy.intercept({ method: 'POST', pathname: '/api/v1/auth/logout' }, { statusCode: 204, body: '' }).as('logout');
    mountGate('en');

    cy.wait('@getMe');
    dc('legal-reaccept-logout').click();

    cy.wait('@logout');
    dc('legal-reaccept-dialog').should('not.exist');
  });

  // ---------------------------------------------------------------- a 403 on a write

  it('a 403 legal-acceptance-required on a write reloads /me and opens the dialog', () => {
    const me = stubMe(USER);
    cy.intercept({ method: 'PUT', pathname: '/api/v1/me/preferences' }, (req) => {
      // The server now holds a changed document: the next /me says so.
      me.me = userWith(ALL_PENDING);
      req.reply({ statusCode: 403, body: problem('forbidden', 403, 'legal-acceptance-required') });
    }).as('save');
    mountGate('en', { harness: true });

    cy.wait('@getMe');
    dc('legal-reaccept-dialog').should('not.exist');
    dc('harness-save').click();

    cy.wait('@save');
    dc('legal-reaccept-dialog').should('be.visible');
    dc('legal-reaccept-doc-terms').should('exist');
    cy.get('@getMe.all').should('have.length.at.least', 2);
  });

  // ---------------------------------------------------------------- every language

  LANGS.forEach((lang) => {
    it(`/${lang}: the dialog, its documents and its buttons are in ${lang}`, () => {
      stubMe(userWith(ALL_PENDING));
      mountGate(lang);

      cy.wait('@getMe');
      dc('legal-reaccept-dialog-title').should('have.text', t(lang, 'legal.reaccept.title'));
      dc('legal-reaccept-check-terms-label').should('contain.text', t(lang, 'auth.signup.consents.terms'));
      dc('legal-reaccept-check-conduct-label').should('contain.text', t(lang, 'auth.signup.consents.conduct'));
      dc('legal-reaccept-check-content-licence-label').should('contain.text', t(lang, 'auth.signup.consents.contentLicence'));
      dc('legal-reaccept-check-privacy-label').should('contain.text', t(lang, 'auth.signup.consents.privacy'));
      dc('legal-reaccept-check-privacy-description').should('contain.text', t(lang, 'legal.reaccept.changes.privacy'));
      dc('legal-reaccept-accept').should('contain.text', t(lang, 'legal.reaccept.acceptButton'));
      dc('legal-reaccept-logout').should('contain.text', t(lang, 'legal.reaccept.logout'));
    });
  });

  // ---------------------------------------------------------------- a phone

  it('fits a 390 px phone: no wider than the screen, and Accept can be reached', () => {
    cy.viewport(390, 844);
    stubMe(userWith(ALL_PENDING));
    mountGate('en');

    cy.wait('@getMe');
    dc('legal-reaccept-dialog').then(($dialog) => {
      expect($dialog.get(0)?.getBoundingClientRect().width).to.be.at.most(390);
    });
    cy.document().its('documentElement.scrollWidth').should('be.at.most', 390);
    dc('legal-reaccept-accept').scrollIntoView().should('be.visible');
  });
});

describe('isLegalAcceptanceRequired (pure helper, no mount)', () => {
  it('is true only for a 403 whose code is legal-acceptance-required', () => {
    expect(isLegalAcceptanceRequired(new ApiError(403, { code: 'legal-acceptance-required' }, 'refused'))).to.equal(true);
    expect(isLegalAcceptanceRequired(new ApiError(403, { code: 'plan-not-applicable' }, 'refused'))).to.equal(false);
    expect(isLegalAcceptanceRequired(new ApiError(400, { code: 'legal-acceptance-required' }, 'refused'))).to.equal(false);
    expect(isLegalAcceptanceRequired(new Error('network'))).to.equal(false);
    expect(isLegalAcceptanceRequired(null)).to.equal(false);
  });
});
