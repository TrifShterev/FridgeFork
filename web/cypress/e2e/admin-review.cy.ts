// Admin review flow: TOTP login -> approve one -> bulk approve -> undo -> the go-live bar moves; plus accessibility and
// a 390 px pass over the admin screens, and the 403 screen for a signed-in non-admin.
//
// The seeded admin (`FridgeFork.Importer seed --profile e2e`) has a known authenticator key; the `totp` task turns it
// into a code. The API accepts each code once, so the admin logs in ONCE per run and the flow is one ordered story:
// `testIsolation: false` keeps the page (and the in-memory access token) between the tests of the describe block.
// Assertions are relative (counts before vs after), so a re-run against a database that already holds approvals works.
import { E2E_ADMIN, E2E_USER } from '../support/e2eData';
import { t } from '../support/i18n';

const MOBILE = [390, 844] as const;

/** The EN draft count and the EN reviewed count from the queue's counts line ("N drafts and M reviewed ..."). */
function queueCounts(): Cypress.Chainable<{ draft: number; reviewed: number }> {
  return cy.dataCy('admin-queue-counts').then(($counts) => {
    const match = /(\d+) drafts and (\d+) reviewed/.exec($counts.text());
    expect(match, `counts line "${$counts.text()}"`).to.not.equal(null);
    return { draft: Number(match?.[1]), reviewed: Number(match?.[2]) };
  });
}

/** Retries until the counts line shows the expected numbers (the queue refetches after an approval or an undo). */
function expectCounts(expected: { draft?: number; reviewed?: number }) {
  cy.dataCy('admin-queue-counts').should(($counts) => {
    const match = /(\d+) drafts and (\d+) reviewed/.exec($counts.text());
    expect(match, `counts line "${$counts.text()}"`).to.not.equal(null);
    if (expected.draft !== undefined) expect(Number(match?.[1]), 'EN drafts').to.equal(expected.draft);
    if (expected.reviewed !== undefined) expect(Number(match?.[2]), 'EN reviewed').to.equal(expected.reviewed);
  });
}

/** Reviewed EN translations as the go-live bar shows them (the <progress> value). */
function goLiveEnReviewed(): Cypress.Chainable<number> {
  return cy.dataCy('admin-golive-en-progress-bar').then(($bar) => Number(($bar[0] as HTMLProgressElement).value));
}

function expectGoLiveEnReviewed(expected: number) {
  cy.dataCy('admin-golive-en-progress-bar').should(($bar) => {
    expect(Number(($bar[0] as HTMLProgressElement).value), 'EN reviewed on the go-live bar').to.equal(expected);
  });
}

function enterCredentials(email: string, password: string) {
  cy.dataCy('auth-login-email').type(email);
  cy.dataCy('auth-login-password').type(password);
  cy.dataCy('auth-login-submit').click();
}

function expectNoSideScroll(width: number) {
  cy.document().then((doc) => {
    expect(doc.documentElement.scrollWidth, 'page width').to.be.at.most(width);
  });
}

describe('Admin review flow (one admin login, ordered)', { testIsolation: false, retries: 0 }, () => {
  let draftsAtStart = 0;
  let reviewedAtStart = 0;
  let goLiveAtStart = 0;

  it('a guest opening /admin is sent to the login page and back after signing in', () => {
    cy.visit('/en/admin/review');

    cy.location('pathname').should('eq', '/en/login');
    cy.location('search').should('contain', encodeURIComponent('/en/admin/review'));
    cy.dataCy('auth-login-form').should('be.visible');
  });

  it('a wrong authenticator code is rejected and the right one signs the admin in', () => {
    enterCredentials(E2E_ADMIN.email, E2E_ADMIN.password);

    cy.dataCy('auth-code-step').should('be.visible');
    cy.checkPageA11y();
    cy.dataCy('auth-code-code').type('abc');
    cy.dataCy('auth-code-submit').click();
    cy.dataCy('auth-code-code').should('have.attr', 'aria-invalid', 'true');

    cy.task<string>('totp', E2E_ADMIN.totpKey).then((code) => {
      cy.dataCy('auth-code-code').clear();
      cy.dataCy('auth-code-code').type(code);
    });
    cy.dataCy('auth-code-submit').click();

    cy.location('pathname').should('eq', '/en/admin/review');
    cy.dataCy('admin-queue').should('be.visible');
    cy.dataCy('admin-user').should('contain.text', E2E_ADMIN.email);
  });

  it('go-live starts below the launch gate with a reviewed count to compare with', () => {
    cy.dataCy('admin-nav-go-live').click();

    cy.dataCy('admin-golive').should('be.visible');
    cy.dataCy('admin-golive-gate-status').should('be.visible');
    goLiveEnReviewed().then((reviewed) => {
      goLiveAtStart = reviewed;
    });
    cy.dataCy('admin-golive-fi-progress-bar').should('exist');
  });

  it('the review queue lists EN drafts', () => {
    cy.dataCy('admin-nav-review').click();

    cy.dataCy('admin-queue-row').should('have.length.greaterThan', 2);
    queueCounts().then((counts) => {
      draftsAtStart = counts.draft;
      reviewedAtStart = counts.reviewed;
      expect(draftsAtStart, 'EN drafts').to.be.greaterThan(2);
    });
  });

  it('approve one: open a recipe, approve its EN translation, the queue has one draft fewer', () => {
    cy.dataCy('admin-queue-filter-search').type('Лимонов');
    cy.dataCy('admin-queue-row').should('have.length', 1);
    cy.dataCy('admin-queue-row-open').click();

    cy.dataCy('admin-recipe').should('be.visible');
    cy.dataCy('admin-recipe-en-status').should('be.visible');
    cy.dataCy('admin-recipe-en-approve').click();
    cy.dataCy('admin-recipe-en-reviewed-by').should('contain.text', t('en', 'admin.recipe.reviewedBy', { name: '' }).trim());

    cy.dataCy('admin-recipe-back').click();
    cy.dataCy('admin-queue-row').should('have.length.greaterThan', 2);
    expectCounts({ draft: draftsAtStart - 1, reviewed: reviewedAtStart + 1 });
  });

  it('the go-live bar moved up by the approval', () => {
    cy.dataCy('admin-nav-go-live').click();

    expectGoLiveEnReviewed(goLiveAtStart + 1);
  });

  it('bulk approve: select two recipes, approve them, the result banner offers an undo', () => {
    cy.dataCy('admin-nav-review').click();
    cy.dataCy('admin-queue-row-select').eq(0).check();
    cy.dataCy('admin-queue-row-select').eq(1).check();
    cy.dataCy('admin-bulk-approve-selected').should('contain.text', '(2)').click();

    cy.dataCy('admin-bulk-result').should('be.visible');
    cy.dataCy('admin-bulk-result-text').should('contain.text', t('en', 'admin.bulk.result', { count: 2, recipes: 2 }));
    cy.dataCy('admin-bulk-undo').should('be.visible');
    expectCounts({ draft: draftsAtStart - 3, reviewed: reviewedAtStart + 3 });
  });

  it('undo the bulk approval: the two drafts come back', () => {
    cy.dataCy('admin-bulk-undo').click();

    cy.dataCy('admin-bulk-notice').should('contain.text', t('en', 'admin.bulk.undone', { count: 2 }));
    cy.dataCy('admin-bulk-result').should('not.exist');
    expectCounts({ draft: draftsAtStart - 1, reviewed: reviewedAtStart + 1 });
  });

  it('after the undo the go-live bar is back to where the single approval left it', () => {
    cy.dataCy('admin-nav-go-live').click();

    expectGoLiveEnReviewed(goLiveAtStart + 1);
  });

  it('approving everything matching the filters asks for confirmation with the count, and Cancel changes nothing', () => {
    cy.dataCy('admin-nav-review').click();
    cy.dataCy('admin-queue-row').should('have.length.greaterThan', 0);
    cy.dataCy('admin-bulk-approve-filter').click();

    cy.dataCy('admin-bulk-confirm').should('be.visible');
    cy.dataCy('admin-bulk-confirm-count').should('contain.text', String(draftsAtStart - 1));
    cy.dataCy('admin-bulk-confirm-cancel').click();
    cy.dataCy('admin-bulk-confirm').should('not.be.visible');
    expectCounts({ draft: draftsAtStart - 1 });
  });

  it('approving everything needs the confirmation word typed first', () => {
    cy.dataCy('admin-bulk-approve-all').click();

    cy.dataCy('admin-bulk-confirm').should('be.visible');
    cy.dataCy('admin-bulk-confirm-submit').should('be.disabled');
    cy.dataCy('admin-bulk-confirm-input').type('APPROVE');
    cy.dataCy('admin-bulk-confirm-submit').should('be.enabled');
    cy.dataCy('admin-bulk-confirm-cancel').click();
    cy.dataCy('admin-bulk-confirm').should('not.be.visible');
  });

  it('the admin screens pass axe on desktop', () => {
    cy.dataCy('admin-queue').should('be.visible');
    cy.checkPageA11y();

    cy.dataCy('admin-nav-go-live').click();
    cy.dataCy('admin-golive').should('be.visible');
    cy.checkPageA11y();

    cy.dataCy('admin-nav-review').click();
    cy.dataCy('admin-queue-row-open').first().click();
    cy.dataCy('admin-recipe-en').should('be.visible');
    cy.checkPageA11y();
  });

  it('the admin screens fit a 390 px phone and pass axe', () => {
    cy.viewport(...MOBILE);

    cy.dataCy('admin-recipe').should('be.visible');
    expectNoSideScroll(MOBILE[0]);
    cy.checkPageA11y();

    cy.dataCy('admin-recipe-back').click();
    cy.dataCy('admin-queue-row').should('have.length.greaterThan', 0);
    expectNoSideScroll(MOBILE[0]);
    cy.checkPageA11y();

    cy.dataCy('admin-nav-go-live').click();
    cy.dataCy('admin-golive').should('be.visible');
    expectNoSideScroll(MOBILE[0]);
    cy.checkPageA11y();
  });

  it('the review queue keeps the admin session when the language is switched to Finnish', () => {
    cy.viewport(1280, 800);
    cy.dataCy('admin-nav-review').click();
    cy.get('[data-cy="header-lang-fi"]').click();

    cy.location('pathname').should('eq', '/fi/admin/review');
    cy.dataCy('admin-queue').should('be.visible');
    cy.dataCy('admin-queue-row').should('have.length.greaterThan', 0);
  });

  it('log out ends the admin session', () => {
    cy.dataCy('admin-logout').click();

    cy.location('pathname').should('not.contain', '/admin');
    cy.dataCy('admin').should('not.exist');
  });
});

describe('Admin area for a signed-in non-admin', () => {
  it('a normal user gets the forbidden screen on /admin', () => {
    cy.visit('/en/admin/review');
    cy.location('pathname').should('eq', '/en/login');
    enterCredentials(E2E_USER.email, E2E_USER.password);

    cy.dataCy('admin-forbidden').should('be.visible');
    cy.dataCy('admin-forbidden-title').should('be.visible');
    cy.dataCy('admin-queue').should('not.exist');
    cy.dataCy('admin-bulk').should('not.exist');
    cy.checkPageA11y();

    cy.dataCy('admin-forbidden-home').click();
    cy.location('pathname').should('eq', '/en');
  });

  it('the admin API refuses the normal user as well (403, not just a hidden screen)', () => {
    cy.request({ method: 'POST', url: '/api/v1/auth/login', body: { email: E2E_USER.email, password: E2E_USER.password, turnstileToken: 'turnstile-not-configured' } })
      .its('body.session.accessToken')
      .then((token: string) => {
        cy.request({ url: '/api/v1/admin/go-live-status', headers: { Authorization: `Bearer ${token}` }, failOnStatusCode: false })
          .its('status')
          .should('eq', 403);
      });
    cy.request({ url: '/api/v1/admin/go-live-status', failOnStatusCode: false }).its('status').should('eq', 401);
  });
});
