/// <reference types="cypress" />
// features/contact/ConnectedContactForm: the form wired to the generated `POST /api/v1/contact` mutation, with the real
// TanStack Query client from createQueryClient(). The network is stubbed with cy.intercept, so nothing reaches an API.
// Covered: the request body (trimmed, a blank company sent as null, the subject and the placeholder Turnstile token), the
// 202 success and the form reset, every failure the form shows (429 with the minutes from Retry-After, 503, the
// Turnstile failure, a validation answer on one field, a validation answer on no field), the values kept after a failure
// and a resubmit that works, the client-side rules that send nothing, the three languages, and the failure on a 360 px
// phone in Finnish. Owner: qa-test.
import { QueryClientProvider } from '@tanstack/react-query';
import { createElement, type ReactElement } from 'react';
import { MemoryRouter } from 'react-router';
import { createQueryClient } from '../../src/api/queryClient';
import { ConnectedContactForm } from '../../src/features/contact/ConnectedContactForm';
import { activateLanguage } from '../../src/i18n/i18n';
import { LANGS, t, type Lang } from '../support/i18n';

const dc = (name: string) => cy.get(`[data-cy="${name}"]`);

const ROUTE = { method: 'POST', pathname: '/api/v1/contact' } as const;
/** The placeholder token the form sends when no Turnstile site key is configured (see TurnstileWidget). */
const NO_WIDGET_TOKEN = 'turnstile-not-configured';
const CONTACT_EMAIL = 'info@fridgefork.com';

/** A stubbed RFC 7807 answer of the given status and stable slug. */
function problem(statusCode: number, slug: string, extra: Record<string, unknown> = {}, headers: Record<string, string> = {}) {
  return {
    statusCode,
    headers: { 'content-type': 'application/problem+json', ...headers },
    body: {
      type: `https://fridgefork.app/problems/${slug}`,
      title: 'Stubbed problem',
      status: statusCode,
      traceId: 'component-test',
      ...extra,
    },
  };
}

/** Mounts the connected form with a real query client (as the app does) in the given language. */
function mountConnected(lang: Lang) {
  return cy
    .then(() => activateLanguage(lang))
    .then(() =>
      cy.mount(
        createElement(
          QueryClientProvider,
          { client: createQueryClient() },
          createElement(MemoryRouter, null, createElement(ConnectedContactForm) as ReactElement),
        ),
      ),
    );
}

/** Fills the required fields with valid values; the company field is left empty unless given. */
function fillValid({ company, consent = true }: { company?: string; consent?: boolean } = {}) {
  dc('contact-name').type('Maria Ivanova');
  dc('contact-email').type('maria@example.com');
  dc('contact-subject').select('question');
  dc('contact-message').type('Could you add more recipes with lentils?');
  if (company !== undefined) dc('contact-company').type(company);
  if (consent) dc('contact-consent').check({ force: true });
}

function sendAndWait() {
  dc('contact-submit').click();
  return cy.wait('@send');
}

describe('ConnectedContactForm: the request', () => {
  it('sends the trimmed values with company null, the subject and the placeholder token, and then shows success and resets', () => {
    cy.intercept(ROUTE, { statusCode: 202 }).as('send');
    mountConnected('en');

    dc('contact-name').type('  Maria Ivanova  ');
    dc('contact-email').type('  maria@example.com  ');
    dc('contact-subject').select('question');
    dc('contact-message').type('  Could you add more recipes with lentils?  ');
    dc('contact-consent').check({ force: true });
    dc('contact-submit').click();

    cy.wait('@send')
      .its('request.body')
      .should('deep.equal', {
        name: 'Maria Ivanova',
        email: 'maria@example.com',
        company: null,
        subject: 'question',
        message: 'Could you add more recipes with lentils?',
        consent: true,
        turnstileToken: NO_WIDGET_TOKEN,
      });

    dc('contact-success').should('have.text', t('en', 'contact.form.success'));
    dc('contact-failure').should('not.exist');
    dc('contact-name').should('have.value', '');
    dc('contact-email').should('have.value', '');
    dc('contact-message').should('have.value', '');
    dc('contact-consent').should('not.be.checked');
  });

  it('sends a typed company as a trimmed string', () => {
    cy.intercept(ROUTE, { statusCode: 202 }).as('send');
    mountConnected('en');

    fillValid({ company: '  Fresh Foods Ltd  ' });
    sendAndWait();

    cy.get('@send').its('request.body.company').should('equal', 'Fresh Foods Ltd');
  });

  it('sends a company made only of spaces as null', () => {
    cy.intercept(ROUTE, { statusCode: 202 }).as('send');
    mountConnected('en');

    fillValid({ company: '    ' });
    sendAndWait();

    cy.get('@send').its('request.body.company').should('be.null');
  });
});

describe('ConnectedContactForm: failures', () => {
  it('429 with Retry-After 120 says "2 minutes"', () => {
    cy.intercept(ROUTE, problem(429, 'too-many-requests', {}, { 'retry-after': '120' })).as('send');
    mountConnected('en');
    fillValid();
    sendAndWait();

    dc('contact-failure')
      .should('have.attr', 'role', 'alert')
      .and('have.text', t('en', 'contact.form.tooManyRequests', { count: 2 }));
  });

  it('429 with Retry-After 60 says "1 minute"', () => {
    cy.intercept(ROUTE, problem(429, 'too-many-requests', {}, { 'retry-after': '60' })).as('send');
    mountConnected('en');
    fillValid();
    sendAndWait();

    dc('contact-failure').should('have.text', t('en', 'contact.form.tooManyRequests', { count: 1 }));
  });

  it('429 without Retry-After says "1 minute"', () => {
    cy.intercept(ROUTE, problem(429, 'too-many-requests')).as('send');
    mountConnected('en');
    fillValid();
    sendAndWait();

    dc('contact-failure').should('have.text', t('en', 'contact.form.tooManyRequests', { count: 1 }));
  });

  it('503 email-unavailable shows the unavailable text, naming info@fridgefork.com', () => {
    cy.intercept(ROUTE, problem(503, 'email-unavailable')).as('send');
    mountConnected('en');
    fillValid();
    sendAndWait();

    dc('contact-failure')
      .should('have.text', t('en', 'contact.form.unavailable', { email: CONTACT_EMAIL }))
      .and('contain.text', CONTACT_EMAIL);
    dc('contact-success').should('not.exist');
  });

  it('400 turnstile-failed shows the Turnstile text', () => {
    cy.intercept(ROUTE, problem(400, 'turnstile-failed')).as('send');
    mountConnected('en');
    fillValid();
    sendAndWait();

    dc('contact-failure').should('have.text', t('en', 'contact.form.turnstileFailed'));
  });

  it('400 validation on the email field shows that field error and focuses the e-mail box', () => {
    cy.intercept(ROUTE, problem(400, 'validation', { errors: { email: ['The e-mail is not valid.'] } })).as('send');
    mountConnected('en');
    fillValid();
    sendAndWait();

    dc('contact-email-error').should('have.text', t('en', 'contact.form.errors.email'));
    dc('contact-email').should('have.focus');
    dc('contact-failure').should('not.exist');
  });

  it('400 validation naming only company or turnstileToken shows the generic failure text', () => {
    cy.intercept(ROUTE, problem(400, 'validation', { errors: { company: ['Too long.'], turnstileToken: ['Required.'] } })).as('send');
    mountConnected('en');
    fillValid();
    sendAndWait();

    dc('contact-failure').should('have.text', t('en', 'contact.form.failure'));
    dc('contact-name-error').should('not.exist');
    dc('contact-email-error').should('not.exist');
  });

  it('after a failure the values stay, and a resubmit that succeeds shows the success message', () => {
    cy.intercept(ROUTE, problem(503, 'email-unavailable')).as('send');
    mountConnected('en');
    fillValid();
    sendAndWait();
    dc('contact-failure').should('exist');

    dc('contact-name').should('have.value', 'Maria Ivanova');
    dc('contact-email').should('have.value', 'maria@example.com');
    dc('contact-message').should('have.value', 'Could you add more recipes with lentils?');
    dc('contact-consent').should('be.checked');

    cy.intercept(ROUTE, { statusCode: 202 }).as('second');
    dc('contact-submit').click();

    cy.wait('@second');
    dc('contact-success').should('have.text', t('en', 'contact.form.success'));
    dc('contact-failure').should('not.exist');
  });

  it('a rule the form already checks sends nothing: an empty submit, and a missing consent', () => {
    cy.intercept(ROUTE, { statusCode: 202 }).as('send');
    mountConnected('en');

    dc('contact-submit').click();
    dc('contact-name').should('have.focus');
    cy.get('@send.all').should('have.length', 0);

    fillValid({ consent: false });
    dc('contact-submit').click();
    dc('contact-consent').should('have.focus');
    cy.get('@send.all').should('have.length', 0);
  });
});

describe('ConnectedContactForm: the three languages', () => {
  LANGS.forEach((lang) => {
    it(`${lang}: success shows the localized success message`, () => {
      cy.intercept(ROUTE, { statusCode: 202 }).as('send');
      mountConnected(lang);
      fillValid();
      sendAndWait();

      dc('contact-success').should('have.text', t(lang, 'contact.form.success'));
    });

    it(`${lang}: 429 with Retry-After 120 shows the minutes in that language`, () => {
      cy.intercept(ROUTE, problem(429, 'too-many-requests', {}, { 'retry-after': '120' })).as('send');
      mountConnected(lang);
      fillValid();
      sendAndWait();

      dc('contact-failure').should('have.text', t(lang, 'contact.form.tooManyRequests', { count: 2 }));
    });

    it(`${lang}: 503 shows the unavailable message with the address`, () => {
      cy.intercept(ROUTE, problem(503, 'email-unavailable')).as('send');
      mountConnected(lang);
      fillValid();
      sendAndWait();

      dc('contact-failure').should('have.text', t(lang, 'contact.form.unavailable', { email: CONTACT_EMAIL }));
    });
  });
});

describe('ConnectedContactForm: a 360 px phone, Finnish, failure visible', () => {
  it('the 503 message is visible and inside the screen', () => {
    cy.viewport(360, 800);
    cy.intercept(ROUTE, problem(503, 'email-unavailable')).as('send');
    mountConnected('fi');
    fillValid();
    sendAndWait();

    dc('contact-failure')
      .should('be.visible')
      .should('have.text', t('fi', 'contact.form.unavailable', { email: CONTACT_EMAIL }))
      .should(($el) => {
        const element = $el[0] as HTMLElement;
        const rect = element.getBoundingClientRect();
        expect(rect.left, 'left edge').to.be.gte(0);
        expect(rect.right, 'right edge').to.be.lte(element.ownerDocument.documentElement.clientWidth);
      });
  });
});
