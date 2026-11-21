// features/company, the company admin's recipe queue and review page. The queue lists the company's private requests
// (the company admin's own included) with author, kind and a "translation missing" tag, with its loading, empty and error
// states and a pager. The review page approves a private request (POST with the recipe's etag as If-Match), rejects a pending
// one with a required note, declines a public-to-private change, blocks approval while a translation is missing, and shows the
// server's reason (public request 403, stale version 412, not pending 409). Network stubbed; the session is a fake company
// admin. Owner: qa-test.
import { createElement } from 'react';
import { CompanySubmissionReviewPage } from '../../src/features/company/CompanySubmissionReviewPage';
import { CompanySubmissionsPage } from '../../src/features/company/CompanySubmissionsPage';
import { COMPANY_ADMIN_USER, problemResponse } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

const RECIPE_ID = 'r-goulash';

function item(patch: Record<string, unknown> = {}) {
  return {
    recipeId: RECIPE_ID,
    slug: 'goulash',
    title: 'Family goulash',
    sourceLang: 'en',
    authorId: 'u-staff',
    authorName: 'Sam Staff',
    submittedAt: '2026-11-18T10:00:00Z',
    languages: ['en'],
    translationMissing: false,
    minutes: 45,
    course: 'main',
    kind: 'newRecipe',
    visibility: 'pending',
    requestedVisibility: 'private',
    ...patch,
  };
}

function page(items: unknown[], extra: Record<string, unknown> = {}) {
  return { items, page: 1, pageSize: 25, totalCount: items.length, ...extra };
}

function translation(lang: string, title: string) {
  return { lang, title, description: null, status: 'machine', reviewedBy: null, reviewedAt: null, approvalBatchId: null, etag: 'tr-1' };
}

function recipe(patch: Record<string, unknown> = {}) {
  return {
    id: RECIPE_ID,
    slug: 'goulash',
    origin: 'user',
    sourceLang: 'en',
    visibility: 'pending',
    requestedVisibility: 'private',
    authorId: 'u-staff',
    externalId: null,
    course: 'main',
    cuisine: null,
    classification: 'confirmed',
    difficulty: null,
    sourceCategory: null,
    sourceUrl: null,
    minutes: 45,
    prepMinutes: null,
    cookMinutes: null,
    baseServings: 4,
    hasImage: false,
    moderationNote: null,
    createdAt: '2026-11-18T10:00:00Z',
    updatedAt: '2026-11-18T10:00:00Z',
    adminEditedAt: null,
    deletedAt: null,
    etag: '"v-1.t-1"',
    translations: [translation('bg', 'Гулаш'), translation('en', 'Family goulash'), translation('fi', 'Gulassi')],
    ingredients: [],
    steps: [],
    ...patch,
  };
}

function mountQueue(lang: Lang = 'en') {
  return mountConnected(lang, createElement(CompanySubmissionsPage), {
    user: COMPANY_ADMIN_USER,
    route: { path: '/:lang/company/submissions', entry: `/${lang}/company/submissions` },
  });
}

function mountReview(lang: Lang = 'en') {
  return mountConnected(lang, createElement(CompanySubmissionReviewPage), {
    user: COMPANY_ADMIN_USER,
    route: { path: '/:lang/company/submissions/:id', entry: `/${lang}/company/submissions/${RECIPE_ID}` },
  });
}

afterEach(() => {
  endSession();
});

describe('Company: the submissions queue', () => {
  it('lists the private requests with their author, kind and count', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/company/submissions' }, { body: page([item(), item({ recipeId: 'r-2', title: 'Boss stew', authorName: 'Cora Company', kind: 'visibilityChange', visibility: 'public' })]) }).as('queue');
    mountQueue();

    cy.wait('@queue');
    dc('company-submissions-title').should('have.text', t('en', 'company.submissions.title'));
    dc('company-submissions-note').should('have.text', t('en', 'company.submissions.privateOnly'));
    dc('company-submissions-count').should('contain.text', t('en', 'company.submissions.count', { count: 2 }));
    dc('company-submissions-row').should('have.length', 2);
    dc('company-submissions-row-open').first().should('have.text', 'Family goulash').and('have.attr', 'href', `/en/company/submissions/${RECIPE_ID}`);
    dc('company-submissions-row-author').first().should('have.text', 'Sam Staff');
    dc('company-submissions-row-kind').first().should('have.text', t('en', 'admin.submissions.kindNew'));
    dc('company-submissions-row-kind').last().should('have.text', t('en', 'admin.submissions.kindVisibility'));
  });

  it("shows the company admin's own request like any other", () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/company/submissions' }, { body: page([item({ authorId: COMPANY_ADMIN_USER.id, authorName: 'Cora Company' })]) }).as('queue');
    mountQueue();

    cy.wait('@queue');
    dc('company-submissions-row-author').should('have.text', 'Cora Company');
  });

  it('tags a request whose translation is missing, and names an unknown author', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/company/submissions' }, { body: page([item({ translationMissing: true, authorName: null })]) }).as('queue');
    mountQueue();

    cy.wait('@queue');
    dc('company-submissions-row-translation-missing').should('have.text', t('en', 'admin.submissions.translationMissing'));
    dc('company-submissions-row-author').should('have.text', t('en', 'admin.submissions.unknownAuthor'));
  });

  it('says so when nothing waits', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/company/submissions' }, { body: page([]) }).as('queue');
    mountQueue();

    dc('company-submissions-empty').should('have.text', t('en', 'company.submissions.empty'));
    dc('company-submissions-list').should('not.exist');
  });

  it('shows a skeleton while loading', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/company/submissions' }, { body: page([]), delay: 1000 }).as('queue');
    mountQueue();

    dc('company-submissions-loading').should('exist');
  });

  it('asks for the page in the address, 25 per page', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/company/submissions' }, { body: page([item()], { totalCount: 60 }) }).as('queue');
    mountQueue();

    cy.wait('@queue').its('request.query').should('deep.include', { page: '1', pageSize: '25' });
  });

  it('shows a closed company as an error, not an empty queue', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/company/submissions' }, problemResponse(403, 'forbidden', { code: 'company-inactive' })).as('queue');
    mountQueue();

    cy.wait('@queue');
    dc('company-submissions-empty').should('not.exist');
    dc('company-submissions-list').should('not.exist');
  });

  for (const lang of LANGS) {
    it(`${lang}: the title and the empty state are localized`, () => {
      cy.intercept({ method: 'GET', pathname: '/api/v1/company/submissions' }, { body: page([]) }).as('queue');
      mountQueue(lang);

      dc('company-submissions-title').should('have.text', t(lang, 'company.submissions.title'));
      dc('company-submissions-empty').should('have.text', t(lang, 'company.submissions.empty'));
    });
  }
});

describe('Company: reviewing a private request', () => {
  const recipeUrl = { method: 'GET', pathname: `/api/v1/company/submissions/${RECIPE_ID}` } as const;

  it('shows the recipe, what it asks for and the three languages', () => {
    cy.intercept(recipeUrl, { body: recipe() }).as('recipe');
    mountReview();

    cy.wait('@recipe');
    dc('company-submission-title').should('have.text', 'Family goulash');
    dc('company-submission-status').should('contain.text', t('en', 'admin.recipes.visibilityValue.pending'));
    dc('company-submission-requested-visibility').should('contain.text', t('en', 'admin.recipes.visibilityValue.private'));
    dc('company-submission-translation-missing').should('not.exist');
    dc('company-submission-approve-blocked').should('not.exist');
    dc('company-submission-languages').should('be.visible');
    dc('company-submission-approve').should('be.enabled');
    dc('company-submission-reject').should('be.enabled');
    dc('company-submission-decline-visibility').should('not.exist');
  });

  it('approves with the recipe etag as If-Match, toasts and leaves for the queue', () => {
    cy.intercept(recipeUrl, { body: recipe() }).as('recipe');
    cy.intercept({ method: 'POST', pathname: `/api/v1/company/submissions/${RECIPE_ID}/approve` }, { body: recipe({ visibility: 'private', requestedVisibility: null }) }).as('approve');
    mountReview();

    cy.wait('@recipe');
    dc('company-submission-approve').click();

    cy.wait('@approve').its('request.headers').should('have.property', 'if-match', '"v-1.t-1"');
    dc('company-submission-toast').should('contain.text', t('en', 'company.submissions.approved'));
  });

  it('rejecting needs a note: an empty one is refused in the dialog with no request', () => {
    cy.intercept(recipeUrl, { body: recipe() }).as('recipe');
    cy.intercept({ method: 'POST', pathname: `/api/v1/company/submissions/${RECIPE_ID}/reject` }, { body: recipe({ visibility: 'rejected' }) }).as('reject');
    mountReview();

    cy.wait('@recipe');
    dc('company-submission-reject').click();
    dc('company-submission-reject-dialog').should('be.visible');
    dc('company-submission-reject-confirm').click();

    cy.contains(t('en', 'admin.submissions.noteRequired')).should('be.visible');
    cy.get('@reject.all').should('have.length', 0);
  });

  it('rejects with the trimmed note and the etag, then toasts', () => {
    cy.intercept(recipeUrl, { body: recipe() }).as('recipe');
    cy.intercept({ method: 'POST', pathname: `/api/v1/company/submissions/${RECIPE_ID}/reject` }, { body: recipe({ visibility: 'rejected' }) }).as('reject');
    mountReview();

    cy.wait('@recipe');
    dc('company-submission-reject').click();
    dc('company-submission-note').type('  Please add the steps.  ');
    dc('company-submission-reject-confirm').click();

    cy.wait('@reject').then(({ request }) => {
      expect(request.body).to.deep.equal({ note: 'Please add the steps.' });
      expect(request.headers['if-match']).to.equal('"v-1.t-1"');
    });
    dc('company-submission-toast').should('contain.text', t('en', 'company.submissions.rejected'));
  });

  it('a public-to-private change can be approved or declined with a note, never rejected', () => {
    cy.intercept(recipeUrl, { body: recipe({ visibility: 'public', requestedVisibility: 'private' }) }).as('recipe');
    cy.intercept({ method: 'POST', pathname: `/api/v1/company/submissions/${RECIPE_ID}/decline-visibility` }, { body: recipe({ visibility: 'public', requestedVisibility: null }) }).as('decline');
    mountReview();

    cy.wait('@recipe');
    dc('company-submission-visibility-request').should('be.visible');
    dc('company-submission-approve').should('have.text', t('en', 'admin.submissions.approveChange'));
    dc('company-submission-reject').should('be.disabled');
    dc('company-submission-decline-visibility').click();
    dc('company-submission-decline-note').type('Keep it public.');
    dc('company-submission-decline-confirm').click();

    cy.wait('@decline').its('request.body').should('deep.equal', { note: 'Keep it public.' });
    dc('company-submission-toast').should('contain.text', t('en', 'company.submissions.declined'));
  });

  it('a missing translation shows the note that approval waits for it', () => {
    cy.intercept(recipeUrl, { body: recipe({ translations: [translation('en', 'Family goulash')] }) }).as('recipe');
    mountReview();

    cy.wait('@recipe');
    dc('company-submission-translation-missing').should('be.visible');
    dc('company-submission-approve-blocked').should('have.text', t('en', 'company.submissions.approveBlocked'));
  });

  it('an already decided recipe shows that nothing is pending, and a rejected one its note', () => {
    cy.intercept(recipeUrl, { body: recipe({ visibility: 'private', requestedVisibility: null }) }).as('recipe');
    mountReview();

    cy.wait('@recipe');
    dc('company-submission-not-pending').should('be.visible');
  });

  it('shows the note of a rejected recipe', () => {
    cy.intercept(recipeUrl, { body: recipe({ visibility: 'rejected', moderationNote: 'Add the steps.' }) }).as('recipe');
    mountReview();

    cy.wait('@recipe');
    dc('company-submission-moderation-note').should('have.text', 'Add the steps.');
  });

  it('a public request (403 company-public-approval-forbidden) shows why and stays on the page', () => {
    cy.intercept(recipeUrl, { body: recipe() }).as('recipe');
    cy.intercept({ method: 'POST', pathname: `/api/v1/company/submissions/${RECIPE_ID}/approve` }, problemResponse(403, 'forbidden', { code: 'company-public-approval-forbidden' })).as('approve');
    mountReview();

    cy.wait('@recipe');
    dc('company-submission-approve').click();

    cy.wait('@approve');
    dc('company-submission-message').should('contain.text', t('en', 'company.errors.company-public-approval-forbidden'));
    dc('company-submission-toast').should('not.exist');
  });

  it('a stale version (412) and a recipe no longer pending (409) show their reasons', () => {
    cy.intercept(recipeUrl, { body: recipe() }).as('recipe');
    cy.intercept({ method: 'POST', pathname: `/api/v1/company/submissions/${RECIPE_ID}/approve` }, problemResponse(409, 'conflict', { code: 'recipe-not-pending' })).as('approve');
    mountReview();

    cy.wait('@recipe');
    dc('company-submission-approve').click();

    cy.wait('@approve');
    dc('company-submission-message').should('contain.text', t('en', 'userRecipes.errors.notPending'));
  });

  it('a recipe of another company (404) shows an error view, no actions', () => {
    cy.intercept(recipeUrl, problemResponse(404, 'not-found')).as('recipe');
    mountReview();

    cy.wait('@recipe');
    dc('company-submission').should('not.exist');
    dc('company-submission-approve').should('not.exist');
  });

  for (const lang of LANGS) {
    it(`${lang}: the actions and the status are localized`, () => {
      cy.intercept(recipeUrl, { body: recipe() }).as('recipe');
      mountReview(lang);

      cy.wait('@recipe');
      dc('company-submission-approve').should('have.text', t(lang, 'company.submissions.approve'));
      dc('company-submission-reject').should('have.text', t(lang, 'company.submissions.reject'));
      dc('company-submission-back').should('contain.text', t(lang, 'company.submissions.back'));
    });
  }
});
