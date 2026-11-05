/// <reference types="cypress" />
// features/comments/RecipeComments (the section of the recipe page), with the network stubbed by cy.intercept:
// a guest reads and gets the login link instead of the form; a signed-in user posts, replies, edits and deletes; the
// errors (429 with the wait time, 409 "no longer available", 400 on the field); "Show more"; the e-mail toggle.
import { createElement } from 'react';
import { RecipeComments } from '../../src/features/comments/RecipeComments';
import { AUTHOR, OWN, REMOVED, REPLY, ROOT, comment, commentPage, thread } from '../support/commentFixtures';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { USER, endSession, mountConnected } from '../support/mountConnected';

const RECIPE = 'd0000000-0000-4000-8000-000000000001';
const COMMENTS = `/api/v1/recipes/${RECIPE}/comments`;

function stubList(page = commentPage([thread(ROOT, REPLY)])) {
  return cy.intercept({ method: 'GET', pathname: COMMENTS }, { body: page }).as('getComments');
}

function mountSection(lang: Lang = 'en', signedIn = true) {
  return mountConnected(lang, createElement(RecipeComments, { recipeId: RECIPE }), signedIn ? { user: USER } : {});
}

function problem(status: number, kind: string, extra: Record<string, unknown> = {}) {
  return {
    statusCode: status,
    headers: { 'content-type': 'application/problem+json' },
    body: { type: `https://fridgefork.app/problems/${kind}`, title: kind, status, ...extra },
  };
}

afterEach(() => {
  endSession();
});

describe('RecipeComments: a guest', () => {
  it('reads the comments and sees "Log in to comment" instead of a form', () => {
    stubList();
    mountSection('en', false);

    dc('recipe-comments').should('be.visible');
    dc('recipe-comment').should('have.length', 2);
    dc('recipe-comment-login')
      .should('have.text', t('en', 'comments.loginToComment'))
      .and('have.attr', 'href')
      .and('match', /^\/en\/login\?next=/);
    dc('recipe-comment-form').should('not.exist');
    dc('recipe-comment-input').should('not.exist');
    dc('recipe-comments-email-toggle').should('not.exist');
    dc('recipe-comment-reply').should('not.exist');
  });

  it('shows an empty-state when there are no comments', () => {
    stubList(commentPage([]));
    mountSection('en', false);

    dc('recipe-comments-empty').should('have.text', t('en', 'comments.empty'));
    dc('recipe-comments-list').should('not.exist');
  });

  it('shows an error with Retry when the list cannot be loaded, and the retry loads it', () => {
    cy.intercept({ method: 'GET', pathname: COMMENTS }, problem(500, 'server-error')).as('failing');
    mountSection('en', false);
    dc('recipe-comments-error').should('contain.text', t('en', 'comments.loadError'));

    stubList();
    dc('recipe-comments-retry').click();

    dc('recipe-comment').should('have.length', 2);
    dc('recipe-comments-error').should('not.exist');
  });

  LANGS.forEach((lang) => {
    it(`${lang}: the title and the login link follow the UI language`, () => {
      stubList();
      mountSection(lang, false);

      cy.get('#recipe-comments-title').should('have.text', t(lang, 'comments.title'));
      dc('recipe-comment-login').should('have.text', t(lang, 'comments.loginToComment')).and('have.attr', 'href').and('contain', `/${lang}/login`);
    });
  });
});

describe('RecipeComments: the list', () => {
  it('shows a reply under its root with "replying to", and the Author badge', () => {
    stubList(commentPage([thread(ROOT, AUTHOR, REPLY)]));
    mountSection('en', false);

    dc('recipe-comment-thread').should('have.length', 1);
    dc('recipe-comment-replies').find('[data-cy="recipe-comment"]').should('have.length', 2);
    dc('recipe-comment-author-badge').should('have.length', 1);
    dc('recipe-comment-replying-to').should('contain.text', 'Ann');
  });

  it('a placeholder keeps the replies of a removed comment', () => {
    stubList(commentPage([thread(REMOVED, REPLY)]));
    mountSection('en', false);

    dc('recipe-comment-removed').should('have.text', t('en', 'comments.removed'));
    dc('recipe-comment').should('have.length', 2);
    dc('recipe-comment-body').should('have.length', 1);
  });

  it('"Show more" loads the next page when there is one and then goes away', () => {
    const second = comment({ id: 'c0000000-0000-4000-8000-0000000000aa', body: 'Second page comment' });
    cy.intercept({ method: 'GET', pathname: COMMENTS, query: { page: '1' } }, { body: commentPage([thread(ROOT)], { hasMore: true, totalThreads: 2 }) }).as('page1');
    cy.intercept({ method: 'GET', pathname: COMMENTS, query: { page: '2' } }, { body: commentPage([thread(second)], { page: 2, totalThreads: 2 }) }).as('page2');
    mountSection('en', false);
    dc('recipe-comments-more').should('have.text', t('en', 'comments.showMore'));

    dc('recipe-comments-more').click();

    cy.wait('@page2');
    dc('recipe-comment-body').should('contain.text', 'Second page comment');
    dc('recipe-comment').should('have.length', 2);
    dc('recipe-comments-more').should('not.exist');
  });

  it('no "Show more" on a single page', () => {
    stubList();
    mountSection('en', false);

    dc('recipe-comment').should('have.length', 2);
    dc('recipe-comments-more').should('not.exist');
  });
});

describe('RecipeComments: posting', () => {
  it('a signed-in user sees the form and the e-mail toggle', () => {
    stubList();
    mountSection();

    dc('recipe-comment-form').should('be.visible');
    dc('recipe-comment-login').should('not.exist');
    dc('recipe-comment-submit').should('be.disabled');
    dc('recipe-comments-email-toggle').should('be.checked');
  });

  it('posts the trimmed text, reloads the list and clears the form', () => {
    stubList();
    cy.intercept({ method: 'POST', pathname: COMMENTS }, { statusCode: 201, body: comment({ ...OWN, body: 'Hello' }) }).as('post');
    mountSection();

    dc('recipe-comment-input').type('  Hello there  ');
    dc('recipe-comment-submit').should('be.enabled').click();

    cy.wait('@post').its('request.body').should('deep.equal', { body: 'Hello there', replyToId: null });
    cy.wait('@getComments');
    dc('recipe-comments-posted-toast').should('be.visible');
    dc('recipe-comment-input').should('have.value', '');
  });

  it('a reply is sent with the replyToId of the comment answered', () => {
    stubList(commentPage([thread(ROOT, REPLY)]));
    cy.intercept({ method: 'POST', pathname: COMMENTS }, { statusCode: 201, body: comment({ ...OWN, body: 'ok' }) }).as('post');
    mountSection();

    cy.get('[data-cy="recipe-comment-reply"]').last().click();
    dc('recipe-comment-reply-target').should('contain.text', 'Bob');
    dc('recipe-comment-reply-input').type('Same as the recipe');
    dc('recipe-comment-reply-submit').click();

    cy.wait('@post').its('request.body').should('deep.equal', { body: 'Same as the recipe', replyToId: REPLY.id });
    dc('recipe-comment-reply-box').should('not.exist');
  });

  it('cancelling a reply closes the form without sending anything', () => {
    stubList();
    const post = cy.stub().as('post');
    cy.intercept({ method: 'POST', pathname: COMMENTS }, post);
    mountSection();

    cy.get('[data-cy="recipe-comment-reply"]').first().click();
    dc('recipe-comment-reply-input').should('be.focused');
    dc('recipe-comment-reply-cancel').click();

    dc('recipe-comment-reply-box').should('not.exist');
    cy.get('@post').should('not.have.been.called');
  });

  it('a 429 shows the wait time in minutes and keeps the text', () => {
    stubList();
    cy.intercept({ method: 'POST', pathname: COMMENTS }, problem(429, 'comment-limit', { limit: 10, windowMinutes: 10, retryAfterSeconds: 240 })).as('post');
    mountSection();

    dc('recipe-comment-input').type('Too many');
    dc('recipe-comment-submit').click();

    cy.wait('@post');
    dc('recipe-comments-limit-toast').should('contain.text', t('en', 'comments.errors.limit', { count: 4 }));
    dc('recipe-comment-input').should('have.value', 'Too many');
  });

  it('a 409 says the comment is no longer available and reloads the list', () => {
    stubList(commentPage([thread(ROOT)]));
    cy.intercept({ method: 'POST', pathname: COMMENTS }, problem(409, 'comment-unavailable', { code: 'comment-unavailable' })).as('post');
    mountSection();

    cy.get('[data-cy="recipe-comment-reply"]').first().click();
    dc('recipe-comment-reply-input').type('Answer');
    dc('recipe-comment-reply-submit').click();

    cy.wait('@post');
    dc('recipe-comments-unavailable-toast').should('contain.text', t('en', 'comments.errors.unavailable'));
    cy.get('@getComments.all').should('have.length.greaterThan', 1);
  });

  it('a 400 shows the server message under the field', () => {
    stubList();
    cy.intercept({ method: 'POST', pathname: COMMENTS }, problem(400, 'validation', { errors: { body: ['Body is not valid text.'] } })).as('post');
    mountSection();

    dc('recipe-comment-input').type('x');
    dc('recipe-comment-submit').click();

    cy.wait('@post');
    cy.contains('Body is not valid text.').should('be.visible');
  });

  it('the counter follows the text and the field stops at 2,000 characters', () => {
    stubList();
    mountSection();

    dc('recipe-comment-input').should('have.attr', 'maxlength', '2000');
    dc('recipe-comment-input').type('abc');
    dc('recipe-comment-form').should('contain.text', t('en', 'comments.counter', { count: 3, max: 2000 }));
  });
});

describe('RecipeComments: edit and delete one\'s own comment', () => {
  it('Edit opens an editor with the text; Save sends PUT /me/comments/{id} and closes it', () => {
    stubList(commentPage([thread(OWN)]));
    cy.intercept({ method: 'PUT', pathname: `/api/v1/me/comments/${OWN.id}` }, { body: { ...OWN, body: 'Fixed', editedAt: '2026-11-02T10:00:00Z' } }).as('put');
    mountSection();

    dc('recipe-comment-edit').click();
    dc('recipe-comment-edit-input').should('have.value', OWN.body).and('be.focused');
    dc('recipe-comment-edit-input').clear();
    dc('recipe-comment-edit-input').type('Fixed');
    dc('recipe-comment-edit-submit').click();

    cy.wait('@put').its('request.body').should('deep.equal', { body: 'Fixed' });
    dc('recipe-comment-edit-form').should('not.exist');
  });

  it('Delete asks first; Cancel sends nothing', () => {
    stubList(commentPage([thread(OWN)]));
    const del = cy.stub().as('delete');
    cy.intercept({ method: 'DELETE', pathname: `/api/v1/me/comments/${OWN.id}` }, del);
    mountSection();

    dc('recipe-comment-delete').click();
    dc('recipe-comment-delete-dialog').should('be.visible').and('contain.text', t('en', 'comments.deleteTitle'));
    dc('recipe-comment-delete-cancel').click();

    dc('recipe-comment-delete-dialog').should('not.be.visible');
    cy.get('@delete').should('not.have.been.called');
  });

  it('confirming Delete sends DELETE /me/comments/{id}', () => {
    stubList(commentPage([thread(OWN)]));
    cy.intercept({ method: 'DELETE', pathname: `/api/v1/me/comments/${OWN.id}` }, { statusCode: 204 }).as('delete');
    mountSection();

    dc('recipe-comment-delete').click();
    dc('recipe-comment-delete-confirm').click();

    cy.wait('@delete');
    dc('recipe-comment-delete-dialog').should('not.be.visible');
  });

  it('only the comments with canEdit / canDelete show the buttons', () => {
    stubList(commentPage([thread(ROOT, OWN)]));
    mountSection();

    cy.contains('[data-cy="recipe-comment"]', 'Cook').within(() => {
      dc('recipe-comment-edit').should('be.visible');
      dc('recipe-comment-delete').should('be.visible');
    });
    cy.contains('[data-cy="recipe-comment"]', 'Ann').within(() => {
      dc('recipe-comment-edit').should('not.exist');
      dc('recipe-comment-delete').should('not.exist');
    });
  });
});

describe('RecipeComments: the e-mail toggle', () => {
  it('turning it off sends PUT /me/preferences with commentEmails: false and keeps it off', () => {
    stubList();
    cy.intercept({ method: 'PUT', pathname: '/api/v1/me/preferences' }, { body: { ...USER, commentEmails: false } }).as('prefs');
    mountSection();

    dc('recipe-comments-email-toggle').uncheck({ force: true });

    cy.wait('@prefs').its('request.body').should('deep.equal', { commentEmails: false });
    dc('recipe-comments-email-toggle').should('not.be.checked');
  });

  it('a failed save shows an error toast', () => {
    stubList();
    cy.intercept({ method: 'PUT', pathname: '/api/v1/me/preferences' }, problem(500, 'server-error')).as('prefs');
    mountSection();

    dc('recipe-comments-email-toggle').uncheck({ force: true });

    cy.wait('@prefs');
    dc('recipe-comments-error-toast').should('be.visible');
  });
});

describe('RecipeComments: accessibility', () => {
  it('a signed-in user with a thread, a reply and a placeholder passes axe', () => {
    stubList(commentPage([thread(ROOT, REPLY), thread(REMOVED, AUTHOR), thread(OWN)]));
    mountSection();

    dc('recipe-comment').should('have.length', 5);
    cy.injectAxe();
    cy.checkA11y('[data-cy="recipe-comments"]', { includedImpacts: ['serious', 'critical'] });
  });

  it('a guest passes axe too', () => {
    stubList();
    mountSection('en', false);

    dc('recipe-comment').should('have.length', 2);
    cy.injectAxe();
    cy.checkA11y('[data-cy="recipe-comments"]', { includedImpacts: ['serious', 'critical'] });
  });
});
