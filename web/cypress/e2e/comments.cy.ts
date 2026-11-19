// Recipe comments, end to end against the real API: a guest reads and is sent to log in; users post, reply (with the
// "replying to" label), edit and delete; a deleted comment with replies stays as a placeholder, one without replies is
// gone; the e-mail preference survives a reload; the recipe's author gets the Author badge; an admin edits, hides,
// deletes and restores in Admin -> Comments; the section holds on a phone and in bg and fi.
//
// One ordered story with `testIsolation: false`, like user-recipes.cy.ts: the admin needs a TOTP code (each works once), so
// the admin signs in once, and the users' pages keep their session between tests.
//
//   set-up   the second user writes a recipe through the API (it becomes a public user recipe in phase 5)
//   phase 1  a guest reads and follows "Log in to comment" back to the recipe
//   phase 2  E2E_USER posts two threads, switches the e-mail preference, edits a comment
//   phase 3  E2E_USER_TWO replies
//   phase 4  E2E_USER answers the reply, deletes a thread with replies (placeholder) and one without (gone)
//   phase 5  the admin: filters and search, edit, hide / unhide, delete / restore through the dialogs, approves the
//            second user's recipe (through the API, with the token the page used). After each moderation step the admin
//            opens the recipe by the in-app link (no reload, recipe visited earlier in the session) and sees the new state
//            at once; a reply to a hidden comment says "replying to a comment", not the hidden author's name
//   phase 6  the recipe's author comments on their own recipe: Author badge, and only theirs
//   phase 7  a 390 px phone, axe, and the section in bg and fi
//   clean-up the users delete what is left, so the recipe page of the other specs is as it was
//
// Comments are posted on the seeded recipe "Potatoes with eggs and cheese". The Testing API allows 10 comments per user in
// 10 minutes; each user posts at most 5 here.
import { enterCredentials, signInAsAdminThroughForm, signInThroughForm } from '../support/auth';
import { listComments, deleteOwnComments, flatten, approveSubmission, postComment } from '../support/commentsApi';
import { E2E_USER, E2E_USER_TWO, POTATO_EGG_RECIPE } from '../support/e2eData';
import { t, LANGS, type Lang } from '../support/i18n';
import { productIdOf, recipeBody, submitRecipe, tokenFor } from '../support/userRecipesApi';

const RUN = Date.now().toString(36);
const RECIPE_PATH = (lang: Lang = 'en') => `/${lang}/recipes/${POTATO_EGG_RECIPE.slug}`;

const TEXT = {
  root: `Is this nice cold, too? ${RUN}`,
  rootEdited: `Is this nice cold, too? ${RUN} (edited)`,
  second: `A second question ${RUN}`,
  reply: `Yes, even the next day ${RUN}`,
  replyToReply: `Thanks, I will try it ${RUN}`,
  replyEditedByAdmin: `Yes, even the next day ${RUN} [moderated]`,
  authorNote: `I use less salt ${RUN}`,
  otherNote: `Looks great ${RUN}`,
} as const;

const NAME_ONE = 'E2E User';
const NAME_TWO = 'E2E User Two';
const AUTHOR_TITLE = `Comments pie ${RUN}`;

/** The comment article that holds `text`. */
const commentOf = (text: string) => cy.contains('[data-cy="recipe-comment"]', text);
const rowOf = (text: string) => cy.contains('[data-cy="admin-comments-row"]', text);

/** Opens the recipe page and waits until its comments have loaded. */
function openRecipe(path: string = RECIPE_PATH()) {
  cy.intercept({ method: 'GET', pathname: /\/api\/v1\/recipes\/[0-9a-f-]{36}\/comments$/ }).as('commentsLoaded');
  cy.visit(path);
  cy.dataCy('recipe-comments').should('be.visible');
  cy.wait('@commentsLoaded');
}

/** Types into the new-comment form and posts; waits for the POST to be answered with 201. */
function postNew(text: string) {
  cy.intercept({ method: 'POST', pathname: /\/api\/v1\/recipes\/[0-9a-f-]{36}\/comments$/ }).as('postComment');
  cy.dataCy('recipe-comment-input').type(text, { delay: 0 });
  cy.dataCy('recipe-comment-submit').should('be.enabled').click();
  cy.wait('@postComment').its('response.statusCode').should('eq', 201);
  cy.dataCy('recipe-comment-input').should('have.value', '');
  commentOf(text).should('be.visible');
}

/** Opens the reply form under the comment with `text`, sends `answer` and waits for the 201. */
function replyTo(text: string, answer: string) {
  cy.intercept({ method: 'POST', pathname: /\/api\/v1\/recipes\/[0-9a-f-]{36}\/comments$/ }).as('postReply');
  commentOf(text).find('[data-cy="recipe-comment-reply"]').click();
  cy.dataCy('recipe-comment-reply-target').should('be.visible');
  cy.dataCy('recipe-comment-reply-input').should('be.focused');
  cy.dataCy('recipe-comment-reply-input').type(answer, { delay: 0 });
  cy.dataCy('recipe-comment-reply-submit').click();
  cy.wait('@postReply').its('response.statusCode').should('eq', 201);
  cy.dataCy('recipe-comment-reply-box').should('not.exist');
  commentOf(answer).should('be.visible');
}

/** Opens Admin -> Comments filtered to this run's comments (a full load: the admin session comes back from the refresh cookie). */
function openAdminComments() {
  cy.visit(`/en/admin/comments?q=${RUN}`);
  cy.dataCy('admin-comments-list').should('be.visible');
  cy.dataCy('admin-comments-row').should('have.length', 4);
}

/**
 * From Admin -> Comments to the recipe of the row with `text`, by the in-app link (no full reload, so the page's query cache
 * is kept), and waits until the comments request of that visit has been answered.
 */
function openRecipeFromAdmin(text: string) {
  cy.intercept({ method: 'GET', pathname: /\/api\/v1\/recipes\/[0-9a-f-]{36}\/comments$/ }).as('commentsLoaded');
  rowOf(text).find('[data-cy="admin-comments-row-recipe"]').click();
  cy.location('pathname').should('eq', RECIPE_PATH());
  cy.dataCy('recipe-comments').should('be.visible');
  cy.wait('@commentsLoaded');
}

/** Back (in-app history) to Admin -> Comments. */
function backToAdminComments() {
  cy.go('back');
  cy.location('pathname').should('eq', '/en/admin/comments');
  cy.dataCy('admin-comments-list').should('be.visible');
}

function expectNoSideScroll(width: number) {
  cy.document().then((doc) => {
    expect(doc.documentElement.scrollWidth, 'page width').to.be.at.most(width);
  });
}

describe('Recipe comments (one story)', { testIsolation: false, retries: 0 }, () => {
  let recipeId = '';
  let authorRecipeId = '';
  let authorSlug = '';
  let adminToken = '';

  // ---------------------------------------------------------------- set-up

  it('set-up: finds the recipe, and the second user writes a recipe of their own through the API', () => {
    cy.request<{ id: string }>(`/api/v1/recipes/${POTATO_EGG_RECIPE.slug}`).then((response) => {
      recipeId = response.body.id;
    });
    tokenFor(E2E_USER_TWO).then((token) => {
      productIdOf('salmon').then((salmon) => {
        // Public on approval: the API defaults a submission to private, and the story reads the recipe as a guest.
        submitRecipe(token, recipeBody(salmon, AUTHOR_TITLE, { description: 'Baked, simple, cheap.', visibility: 'public' })).then((res) => {
          expect(res.status, 'create the author recipe').to.equal(201);
          authorRecipeId = res.body.id;
          authorSlug = res.body.slug;
          expect(res.body.translationMissing, 'fully translated').to.equal(false);
        });
      });
    });
    // The login above left the second user's refresh cookie behind; the story starts as a guest.
    cy.clearCookies();
  });

  // ---------------------------------------------------------------- phase 1: a guest

  it('1a. a guest sees the comments section with "Log in to comment" and no form', () => {
    openRecipe();

    cy.dataCy('recipe-comments').find('h2').should('have.text', t('en', 'comments.title'));
    cy.dataCy('recipe-comment-login').should('be.visible').and('have.text', t('en', 'comments.loginToComment'));
    cy.dataCy('recipe-comment-form').should('not.exist');
    cy.dataCy('recipe-comment-input').should('not.exist');
    cy.dataCy('recipe-comments-email-toggle').should('not.exist');
    cy.dataCy('recipe-comment-reply').should('not.exist');
    cy.dataCy('recipe-comment-edit').should('not.exist');
    cy.dataCy('recipe-comment-delete').should('not.exist');
  });

  it('1b. the login link brings the user back to the recipe, with the form ready', () => {
    cy.dataCy('recipe-comment-login').click();

    cy.location('pathname').should('eq', '/en/login');
    cy.location('search').should('contain', 'next=');
    enterCredentials(E2E_USER.email, E2E_USER.password);

    cy.location('pathname').should('eq', RECIPE_PATH());
    cy.dataCy('recipe-comment-form').should('be.visible');
    cy.dataCy('recipe-comment-login').should('not.exist');
  });

  // ---------------------------------------------------------------- phase 2: the first user

  it('2a. the first user posts a question: it shows their name, the time and Reply, Edit and Delete', () => {
    cy.dataCy('recipe-comment-submit').should('be.disabled');
    postNew(TEXT.root);

    commentOf(TEXT.root).within(() => {
      cy.dataCy('recipe-comment-author').should('have.text', NAME_ONE);
      cy.dataCy('recipe-comment-time').should('be.visible');
      cy.dataCy('recipe-comment-author-badge').should('not.exist');
      cy.dataCy('recipe-comment-edited').should('not.exist');
      cy.dataCy('recipe-comment-reply').should('be.visible');
      cy.dataCy('recipe-comment-edit').should('be.visible');
      cy.dataCy('recipe-comment-delete').should('be.visible');
    });
  });

  it('2b. a second thread is posted too; the newest thread is first', () => {
    postNew(TEXT.second);

    cy.dataCy('recipe-comment-thread').first().should('contain.text', TEXT.second);
    cy.dataCy('recipe-comment-thread').should('contain.text', TEXT.root);
  });

  it('2c. markup in a comment is shown as text, and a blank one cannot be sent', () => {
    cy.dataCy('recipe-comment-input').type('   ', { delay: 0 });
    cy.dataCy('recipe-comment-submit').should('be.disabled');
    cy.dataCy('recipe-comment-input').clear();
    cy.dataCy('recipe-comment-input').type('<b>bold</b> <img src=x onerror=alert(1)>', { delay: 0 });
    cy.dataCy('recipe-comment-submit').click();

    commentOf('<b>bold</b>').should('be.visible');
    cy.get('[data-cy="recipe-comment-body"] b, [data-cy="recipe-comment-body"] img').should('not.exist');
  });

  it('2d. the e-mail preference is on by default, can be turned off, and survives a reload', () => {
    cy.intercept({ method: 'PUT', pathname: '/api/v1/me/preferences' }).as('preferences');
    cy.dataCy('recipe-comments-email-toggle').should('be.checked');

    cy.dataCy('recipe-comments-email-toggle').uncheck({ force: true });
    cy.wait('@preferences').its('response.statusCode').should('eq', 200);
    cy.dataCy('recipe-comments-email-toggle').should('not.be.checked');

    openRecipe();
    cy.dataCy('recipe-comments-email-toggle').should('not.be.checked');

    cy.dataCy('recipe-comments-email-toggle').check({ force: true });
    cy.wait('@preferences').its('response.statusCode').should('eq', 200);
    openRecipe();
    cy.dataCy('recipe-comments-email-toggle').should('be.checked');
  });

  it('2e. the author edits their question: the "edited" mark appears and stays after a reload', () => {
    cy.intercept({ method: 'PUT', pathname: /\/api\/v1\/me\/comments\/[0-9a-f-]{36}$/ }).as('editComment');
    commentOf(TEXT.root).find('[data-cy="recipe-comment-edit"]').click();
    cy.dataCy('recipe-comment-edit-input').should('have.value', TEXT.root).and('be.focused');
    cy.dataCy('recipe-comment-edit-input').type('{moveToEnd} (edited)', { delay: 0 });
    cy.dataCy('recipe-comment-edit-submit').click();

    cy.wait('@editComment').its('response.statusCode').should('eq', 200);
    cy.dataCy('recipe-comment-edit-form').should('not.exist');
    commentOf(TEXT.rootEdited).find('[data-cy="recipe-comment-edited"]').should('have.text', t('en', 'comments.edited'));

    openRecipe();
    commentOf(TEXT.rootEdited).find('[data-cy="recipe-comment-edited"]').should('be.visible');
  });

  it('2f. cancelling an edit changes nothing', () => {
    commentOf(TEXT.second).find('[data-cy="recipe-comment-edit"]').click();
    cy.dataCy('recipe-comment-edit-input').type('{moveToEnd} NOT SAVED', { delay: 0 });
    cy.dataCy('recipe-comment-edit-cancel').click();
    cy.dataCy('unsaved-confirm').click();

    cy.dataCy('recipe-comment-edit-form').should('not.exist');
    commentOf(TEXT.second).should('not.contain.text', 'NOT SAVED');
  });

  it('log out ends the first user\'s session', () => {
    cy.dataCy('header-logout').click();
    cy.dataCy('header-login').should('be.visible');
  });

  // ---------------------------------------------------------------- phase 3: the second user

  it('3a. the second user sees the first user\'s comments with Reply only, no Edit and no Delete', () => {
    signInThroughForm('en', E2E_USER_TWO);
    openRecipe();

    commentOf(TEXT.rootEdited).within(() => {
      cy.dataCy('recipe-comment-author').should('have.text', NAME_ONE);
      cy.dataCy('recipe-comment-reply').should('be.visible');
      cy.dataCy('recipe-comment-edit').should('not.exist');
      cy.dataCy('recipe-comment-delete').should('not.exist');
    });
  });

  it('3b. a reply names the person it answers and sits under the question', () => {
    replyTo(TEXT.rootEdited, TEXT.reply);

    commentOf(TEXT.reply).within(() => {
      cy.dataCy('recipe-comment-author').should('have.text', NAME_TWO);
      cy.dataCy('recipe-comment-replying-to').should('contain.text', t('en', 'comments.replyingTo', { name: NAME_ONE }));
    });
    cy.contains('[data-cy="recipe-comment-thread"]', TEXT.rootEdited).find('[data-cy="recipe-comment-replies"]').should('contain.text', TEXT.reply);
  });

  it('3c. cancelling a reply closes the form and sends nothing', () => {
    commentOf(TEXT.second).find('[data-cy="recipe-comment-reply"]').click();
    cy.dataCy('recipe-comment-reply-box').should('be.visible');
    cy.dataCy('recipe-comment-reply-cancel').click();

    cy.dataCy('recipe-comment-reply-box').should('not.exist');
  });

  it('3d. a reply stays after a reload', () => {
    openRecipe();

    commentOf(TEXT.reply).find('[data-cy="recipe-comment-replying-to"]').should('contain.text', NAME_ONE);
  });

  it('log out ends the second user\'s session', () => {
    cy.dataCy('header-logout').click();
    cy.dataCy('header-login').should('be.visible');
  });

  // ---------------------------------------------------------------- phase 4: the first user again

  it('4a. the first user answers the reply: "replying to" names the second user, in the same thread', () => {
    signInThroughForm('en', E2E_USER);
    openRecipe();

    replyTo(TEXT.reply, TEXT.replyToReply);

    commentOf(TEXT.replyToReply).find('[data-cy="recipe-comment-replying-to"]').should('contain.text', NAME_TWO);
    cy.contains('[data-cy="recipe-comment-thread"]', TEXT.rootEdited).should('contain.text', TEXT.replyToReply);
    cy.dataCy('recipe-comment-thread').should('have.length.at.least', 2);
  });

  it('4b. deleting a question that has replies asks first, then leaves a "Comment deleted" placeholder and keeps the replies', () => {
    cy.intercept({ method: 'DELETE', pathname: /\/api\/v1\/me\/comments\/[0-9a-f-]{36}$/ }).as('deleteComment');
    commentOf(TEXT.rootEdited).find('[data-cy="recipe-comment-delete"]').click();
    cy.dataCy('recipe-comment-delete-dialog').should('be.visible').and('contain.text', t('en', 'comments.deleteTitle'));
    cy.dataCy('recipe-comment-delete-cancel').click();
    cy.dataCy('recipe-comment-delete-dialog').should('not.be.visible');
    commentOf(TEXT.rootEdited).should('be.visible');

    commentOf(TEXT.rootEdited).find('[data-cy="recipe-comment-delete"]').click();
    cy.dataCy('recipe-comment-delete-confirm').click();

    cy.wait('@deleteComment').its('response.statusCode').should('eq', 204);
    cy.contains('[data-cy="recipe-comment"]', TEXT.rootEdited).should('not.exist');
    cy.dataCy('recipe-comment-removed').should('have.length', 1).and('have.text', t('en', 'comments.removed'));
    cy.dataCy('recipe-comment').filter('[data-removed="true"]').should('have.length', 1);
    cy.contains('[data-cy="recipe-comment-thread"]', t('en', 'comments.removed')).should('contain.text', TEXT.reply).and('contain.text', TEXT.replyToReply);
    cy.get('body').should('not.contain.text', TEXT.rootEdited);
  });

  it('4c. the placeholder has no actions, and the replies under it can still be answered', () => {
    cy.dataCy('recipe-comment').filter('[data-removed="true"]').within(() => {
      cy.dataCy('recipe-comment-reply').should('not.exist');
      cy.dataCy('recipe-comment-edit').should('not.exist');
      cy.dataCy('recipe-comment-delete').should('not.exist');
    });
    commentOf(TEXT.reply).find('[data-cy="recipe-comment-reply"]').should('be.visible');
  });

  it('4d. deleting a question without replies removes it from the page', () => {
    commentOf(TEXT.second).find('[data-cy="recipe-comment-delete"]').click();
    cy.dataCy('recipe-comment-delete-confirm').click();

    cy.contains('[data-cy="recipe-comment"]', TEXT.second).should('not.exist');
    cy.dataCy('recipe-comment-removed').should('have.length', 1);
    cy.get('body').should('not.contain.text', TEXT.second);
  });

  it('4e. the deletions stay after a reload', () => {
    openRecipe();

    cy.dataCy('recipe-comment-removed').should('have.length', 1);
    cy.get('body').should('not.contain.text', TEXT.second).and('not.contain.text', TEXT.rootEdited);
  });

  it('log out ends the first user\'s session again', () => {
    cy.dataCy('header-logout').click();
    cy.dataCy('header-login').should('be.visible');
  });

  // ---------------------------------------------------------------- phase 5: the admin

  it('5a. the admin finds Comments in the admin navigation and opens it', () => {
    signInAsAdminThroughForm('en');
    cy.dataCy('header-nav-admin').click();
    cy.dataCy('admin-nav').should('be.visible');
    cy.dataCy('admin-nav-comments').should('have.text', t('en', 'admin.nav.comments'));

    cy.intercept({ method: 'GET', pathname: '/api/v1/admin/comments' }).as('adminComments');
    cy.dataCy('admin-nav-comments').click();
    cy.wait('@adminComments').then((interception) => {
      adminToken = String(interception.request.headers.authorization ?? '').replace(/^Bearer /i, '');
      expect(adminToken, 'admin access token').to.not.equal('');
    });

    cy.dataCy('admin-comments-title').should('have.text', t('en', 'admin.comments.title'));
    cy.dataCy('admin-comments-list').should('be.visible');
  });

  it('5b. the search finds this run\'s comments; the status tabs split deleted from visible', () => {
    cy.dataCy('admin-comments-filter-search').type(RUN, { delay: 0 });

    cy.dataCy('admin-comments-row').should('have.length', 4);
    cy.dataCy('admin-comments-count').should('contain.text', '4');
    cy.dataCy('admin-comments-tab-deleted').click();
    cy.dataCy('admin-comments-row').should('have.length', 2);
    rowOf(TEXT.rootEdited).find('[data-cy="admin-comments-row-status-deleted"]').should('be.visible');
    rowOf(TEXT.second).find('[data-cy="admin-comments-row-status-deleted"]').should('be.visible');
    cy.dataCy('admin-comments-tab-visible').click();
    cy.dataCy('admin-comments-row').should('have.length', 2);
    rowOf(TEXT.reply).find('[data-cy="admin-comments-row-status-visible"]').should('be.visible');
    cy.dataCy('admin-comments-tab-hidden').click();
    cy.dataCy('admin-comments-empty').should('be.visible');
    cy.dataCy('admin-comments-tab-all').click();
    cy.dataCy('admin-comments-row').should('have.length', 4);
  });

  it('5c. a row shows the recipe, the author with the e-mail, and the text of a deleted comment', () => {
    rowOf(TEXT.rootEdited).within(() => {
      cy.dataCy('admin-comments-row-recipe').should('contain.text', POTATO_EGG_RECIPE.titles.en);
      cy.dataCy('admin-comments-row-author').should('contain.text', NAME_ONE).and('contain.text', E2E_USER.email);
      cy.dataCy('admin-comments-row-body').should('have.text', TEXT.rootEdited);
      cy.dataCy('admin-comments-restore').should('be.visible');
      cy.dataCy('admin-comments-hide').should('not.exist');
    });
    rowOf(TEXT.reply).find('[data-cy="admin-comments-row-reply"]').should('be.visible');
  });

  it('5d. editing a comment: the dialog holds the text, saving marks the row "edited by admin"', () => {
    // The recipe is visited first, in-app, so its comments sit in the page's query cache with the old text.
    openRecipeFromAdmin(TEXT.reply);
    commentOf(TEXT.reply).find('[data-cy="recipe-comment-body"]').should('have.text', TEXT.reply);
    commentOf(TEXT.reply).find('[data-cy="recipe-comment-edited"]').should('not.exist');
    backToAdminComments();

    rowOf(TEXT.reply).find('[data-cy="admin-comments-edit"]').click();
    cy.dataCy('admin-comments-edit-dialog').should('be.visible');
    cy.dataCy('admin-comments-edit-input').should('have.value', TEXT.reply);
    cy.dataCy('admin-comments-edit-input').type('{moveToEnd} [moderated]', { delay: 0 });
    cy.dataCy('admin-comments-edit-save').click();

    cy.dataCy('admin-comments-done-toast').should('contain.text', t('en', 'admin.comments.saved'));
    cy.dataCy('admin-comments-edit-dialog').should('not.be.visible');
    rowOf(TEXT.replyEditedByAdmin).find('[data-cy="admin-comments-row-edited"]').should('have.text', t('en', 'admin.comments.editedByAdmin'));
  });

  it('5d2. the admin edit shows on the recipe page at once, reached by the in-app link (no reload)', () => {
    openRecipeFromAdmin(TEXT.replyEditedByAdmin);

    commentOf(TEXT.replyEditedByAdmin).within(() => {
      cy.dataCy('recipe-comment-body').should('have.text', TEXT.replyEditedByAdmin);
      cy.dataCy('recipe-comment-edited').should('be.visible');
    });
    backToAdminComments();
  });

  it('5e. an empty edit is refused in the dialog', () => {
    rowOf(TEXT.replyEditedByAdmin).find('[data-cy="admin-comments-edit"]').click();
    cy.dataCy('admin-comments-edit-input').clear();
    cy.dataCy('admin-comments-edit-save').should('be.disabled');
    cy.dataCy('admin-comments-edit-cancel').click();

    cy.dataCy('admin-comments-edit-dialog').should('not.be.visible');
    rowOf(TEXT.replyEditedByAdmin).should('be.visible');
  });

  it('5f. hiding a comment: the public page shows a placeholder and never its text; unhiding brings it back', () => {
    rowOf(TEXT.replyEditedByAdmin).find('[data-cy="admin-comments-hide"]').click();
    cy.dataCy('admin-comments-done-toast').should('contain.text', t('en', 'admin.comments.hidden'));
    rowOf(TEXT.replyEditedByAdmin).within(() => {
      cy.dataCy('admin-comments-row-status-hidden').should('be.visible');
      cy.dataCy('admin-comments-unhide').should('be.visible');
      cy.dataCy('admin-comments-hide').should('not.exist');
    });

    // The recipe page, as every visitor sees it, reached by the in-app link (the recipe was visited earlier in this session,
    // in 5d / 5d2): the hidden reply is answered by another reply, so it stays as a placeholder.
    openRecipeFromAdmin(TEXT.replyEditedByAdmin);
    cy.dataCy('recipe-comment-removed').should('have.length.at.least', 2);
    cy.get('[data-cy="recipe-comments"]').should('not.contain.text', TEXT.replyEditedByAdmin).and('not.contain.text', TEXT.reply);
    commentOf(TEXT.replyToReply).should('be.visible');
    // The answer to the hidden comment must not name the hidden comment's author: the generic label is shown.
    commentOf(TEXT.replyToReply).find('[data-cy="recipe-comment-replying-to"]')
      .should('contain.text', t('en', 'comments.replyingTo', { name: t('en', 'comments.replyingToGeneric') }))
      .and('not.contain.text', NAME_TWO);

    backToAdminComments();
    rowOf(TEXT.replyEditedByAdmin).find('[data-cy="admin-comments-unhide"]').click();
    cy.dataCy('admin-comments-done-toast').should('contain.text', t('en', 'admin.comments.unhidden'));
    rowOf(TEXT.replyEditedByAdmin).find('[data-cy="admin-comments-row-status-hidden"]').should('not.exist');

    // In-app again, with no reload: the unhidden comment and the name in the reply label are back at once.
    openRecipeFromAdmin(TEXT.replyEditedByAdmin);
    commentOf(TEXT.replyEditedByAdmin).should('be.visible');
    cy.dataCy('recipe-comment-removed').should('have.length', 1);
    commentOf(TEXT.replyToReply).find('[data-cy="recipe-comment-replying-to"]').should('contain.text', t('en', 'comments.replyingTo', { name: NAME_TWO }));
    backToAdminComments();
  });

  it('5g. deleting a comment asks first; Cancel changes nothing; Delete moves it to "Deleted"', () => {
    rowOf(TEXT.replyToReply).find('[data-cy="admin-comments-delete"]').click();
    cy.dataCy('admin-comments-delete-dialog').should('be.visible');
    cy.dataCy('admin-comments-delete-cancel').click();
    cy.dataCy('admin-comments-delete-dialog').should('not.be.visible');
    rowOf(TEXT.replyToReply).find('[data-cy="admin-comments-row-status-visible"]').should('be.visible');

    rowOf(TEXT.replyToReply).find('[data-cy="admin-comments-delete"]').click();
    cy.dataCy('admin-comments-delete-confirm').click();

    cy.dataCy('admin-comments-done-toast').should('contain.text', t('en', 'admin.comments.deleted'));
    rowOf(TEXT.replyToReply).within(() => {
      cy.dataCy('admin-comments-row-status-deleted').should('be.visible');
      cy.dataCy('admin-comments-restore').should('be.visible');
      cy.dataCy('admin-comments-hide').should('not.exist');
    });

    // In-app to the recipe: the deleted answer has no answers of its own, so it is gone from the page at once.
    openRecipeFromAdmin(TEXT.replyToReply);
    cy.contains('[data-cy="recipe-comment"]', TEXT.replyToReply).should('not.exist');
    commentOf(TEXT.replyEditedByAdmin).should('be.visible');
    backToAdminComments();
  });

  it('5h. restoring: the answer returns, and so does a question its author had deleted', () => {
    rowOf(TEXT.replyToReply).find('[data-cy="admin-comments-restore"]').click();
    cy.dataCy('admin-comments-restore-dialog').should('be.visible');
    cy.dataCy('admin-comments-restore-confirm').click();
    cy.dataCy('admin-comments-done-toast').should('contain.text', t('en', 'admin.comments.restored'));
    rowOf(TEXT.replyToReply).find('[data-cy="admin-comments-row-status-deleted"]').should('not.exist');

    rowOf(TEXT.rootEdited).find('[data-cy="admin-comments-restore"]').click();
    cy.dataCy('admin-comments-restore-confirm').click();
    rowOf(TEXT.rootEdited).find('[data-cy="admin-comments-row-status-deleted"]').should('not.exist');

    // In-app again (the recipe was last seen with the answer deleted and the question a placeholder): both are back at once.
    openRecipeFromAdmin(TEXT.rootEdited);
    commentOf(TEXT.rootEdited).should('be.visible');
    commentOf(TEXT.replyToReply).should('be.visible');
    commentOf(TEXT.replyEditedByAdmin).find('[data-cy="recipe-comment-edited"]').should('be.visible');
    cy.dataCy('recipe-comment-removed').should('not.exist');
    backToAdminComments();
    // A full load to leave the admin list in its filtered state for the rest of the story.
    openAdminComments();
  });

  it('5i. the admin approves the second user\'s recipe (API, with the token of this session)', () => {
    approveSubmission(adminToken, authorRecipeId).its('status').should('eq', 200);
    cy.request(`/api/v1/recipes/${authorSlug}`).its('status').should('eq', 200);
  });

  it('5j. a 390 px phone: the admin list has no side scroll and passes axe', () => {
    cy.viewport(390, 844);
    cy.dataCy('admin-comments-list').should('be.visible');

    expectNoSideScroll(390);
    cy.checkPageA11y('[data-cy="admin-comments"]');
    cy.viewport(1280, 800);
  });

  it('log out ends the admin session', () => {
    cy.dataCy('header-logout').click();
    cy.dataCy('admin').should('not.exist');
  });

  // ---------------------------------------------------------------- phase 6: the recipe's author

  it('6a. set-up: the first user comments on the second user\'s recipe through the API (not the author)', () => {
    tokenFor(E2E_USER).then((token) => {
      postComment(token, authorRecipeId, TEXT.otherNote).its('status').should('eq', 201);
    });
    cy.clearCookies();
  });

  it('6b. the author comments on their own recipe: only that comment carries the Author badge', () => {
    signInThroughForm('en', E2E_USER_TWO);
    openRecipe(`/en/recipes/${authorSlug}`);

    commentOf(TEXT.otherNote).within(() => {
      cy.dataCy('recipe-comment-author').should('have.text', NAME_ONE);
      cy.dataCy('recipe-comment-author-badge').should('not.exist');
    });
    replyTo(TEXT.otherNote, TEXT.authorNote);

    commentOf(TEXT.authorNote).find('[data-cy="recipe-comment-author-badge"]').should('have.text', t('en', 'comments.authorBadge'));
    cy.dataCy('recipe-comment-author-badge').should('have.length', 1);
  });

  it('6c. the badge is only on the author\'s own recipe: on the potato recipe the second user has none', () => {
    openRecipe();

    cy.dataCy('recipe-comment-author-badge').should('not.exist');
  });

  it('log out ends the second user\'s session', () => {
    cy.dataCy('header-logout').click();
    cy.dataCy('header-login').should('be.visible');
  });

  // ---------------------------------------------------------------- phase 7: a phone, axe, three languages

  it('7a. a guest on a 390 px phone: no side scroll, axe is clean, the list is readable', () => {
    cy.viewport(390, 844);
    openRecipe();

    cy.dataCy('recipe-comment').should('have.length.at.least', 2);
    expectNoSideScroll(390);
    cy.checkPageA11y('[data-cy="recipe-comments"]');
    cy.dataCy('recipe-comment-login').scrollIntoView().should('be.visible');
    cy.viewport(1280, 800);
  });

  LANGS.forEach((lang) => {
    it(`7b. ${lang}: the section, the placeholder-free list and the login link are in ${lang}`, () => {
      openRecipe(RECIPE_PATH(lang));

      cy.dataCy('recipe-comments').find('h2').should('have.text', t(lang, 'comments.title'));
      cy.dataCy('recipe-comment-login').should('have.text', t(lang, 'comments.loginToComment')).and('have.attr', 'href').and('contain', `/${lang}/login`);
      commentOf(TEXT.replyToReply).find('[data-cy="recipe-comment-replying-to"]').should('contain.text', t(lang, 'comments.replyingTo', { name: NAME_TWO }));
      cy.dataCy('recipe-comment-time').first().should('not.be.empty');
    });
  });

  it('7c. the comments are not translated: the Bulgarian page shows the English text as written', () => {
    openRecipe(RECIPE_PATH('bg'));

    commentOf(TEXT.replyToReply).find('[data-cy="recipe-comment-body"]').should('have.text', TEXT.replyToReply);
  });

  it('7d. a link to #comment-{id} (from an e-mail or Admin) scrolls that comment into view', () => {
    listComments(recipeId).then((page) => {
      const target = flatten(page).find((item) => item.body === TEXT.replyToReply);
      expect(target, 'the answer to the reply').to.exist;
      const id = (target as { id: string }).id;

      cy.visit(`${RECIPE_PATH()}#comment-${id}`);
      cy.get(`#comment-${id}`).should('be.visible').and(($comment) => {
        const rect = $comment[0]?.getBoundingClientRect();
        expect(rect?.top, 'top of the comment').to.be.at.least(0);
        expect(rect?.bottom, 'bottom of the comment').to.be.at.most(Cypress.config('viewportHeight'));
      });
    });
  });

  // ---------------------------------------------------------------- clean-up

  it('clean-up: the users delete what is left, so the recipe page is as the other specs expect', () => {
    tokenFor(E2E_USER).then((token) => {
      deleteOwnComments(token, recipeId);
    });
    tokenFor(E2E_USER_TWO).then((token) => {
      deleteOwnComments(token, recipeId);
    });
    listComments(recipeId).then((page) => {
      expect(flatten(page).filter((item) => !item.isRemoved), 'visible comments left on the potato recipe').to.have.length(0);
    });
  });
});
