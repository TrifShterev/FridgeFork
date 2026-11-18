// The visibility an author asks for on a user recipe, from both sides: the admin review and the author's My recipes.
//
// One ordered story with `testIsolation: false` (the admin signs in once, with a TOTP code that works once).
//
//   set-up   the second ordinary user submits three private recipes through the API: P, R and Q; the browser cookies are cleared
//   phase 1  admin: P (pending) and R (pending) show "Requested: Private" and the normal Approve
//            R is rejected with a note and stays private as the author asked; Q is rejected too
//            a rejected R opens with "Requested: Private", Approve (not Approve change) and no decline button
//            a direct approval of R makes it private (guest 404, author 200), in My Kitchen
//            P is approved private; the author asks for public (API); the admin sees Approve change and Decline change,
//            declines, and P stays private with no open request
//   phase 2  author: Q (rejected) says "Will be private when approved" with no request button; R opens directly and with
//            ?print=1 (the print dialog is stubbed); R sits on the dashboard with the "My recipe" tag
//
// The author's API reads use the access token from the set-up (valid for 15 minutes): the admin and author sessions share
// the browser cookie, so the author logs in again only in phase 2, after the admin is done.
import { signInAsAdminThroughForm, signInThroughForm } from '../support/auth';
import { E2E_USER_TWO } from '../support/e2eData';
import { t } from '../support/i18n';
import {
  ME_RECIPES,
  bearer,
  findMine,
  productIdOf,
  recipeBody,
  submitRecipe,
  tokenFor,
  type MyRecipe,
} from '../support/userRecipesApi';

const RUN = Date.now().toString(36);
const WORD_P = `Brook${RUN}`;
const WORD_R = `Heron${RUN}`;
const WORD_Q = `Plover${RUN}`;
const REJECTION_NOTE = 'Say how long the dough rests.';
const DECLINE_NOTE = 'Keep it private for now.';

const rowOf = (word: string) => cy.contains('[data-cy="admin-submissions-row"]', word);
/** The dashboard item (the card and its footer, which sits beside the card in the same list item). */
const dashboardItemOf = (word: string) => cy.contains('[data-cy="dashboard-recipe"]', word).closest('li');

function openSubmissionsTab() {
  cy.dataCy('header-nav-admin').click();
  cy.dataCy('admin-queue').should('be.visible');
  cy.dataCy('admin-queue-tab-submissions').click();
  cy.location('search').should('contain', 'status=submissions');
}

function openSubmissionFromQueue(word: string) {
  openSubmissionsTab();
  rowOf(word).find('[data-cy="admin-submissions-row-open"]').click();
  cy.dataCy('admin-submission').should('be.visible');
}

function openSubmissionById(id: string) {
  cy.visit(`/en/admin/review/submissions/${id}`);
  cy.dataCy('admin-submission').should('be.visible');
}

function requestedTagText(visibility: 'private' | 'public'): string {
  return t('en', 'admin.submissions.requestedVisibility', { visibility: t('en', `admin.recipes.visibilityValue.${visibility}`) });
}

describe('User recipe visibility: admin review and the author\'s My recipes', { testIsolation: false, retries: 0 }, () => {
  let authorToken = '';
  let pId = '';
  let rId = '';
  let rSlug = '';

  before(() => {
    tokenFor(E2E_USER_TWO).then((token) => {
      authorToken = token;
      productIdOf('egg').then((egg) => {
        const privateBody = (title: string) => recipeBody(egg, title, { visibility: 'private' });
        submitRecipe(authorToken, privateBody(`[lang:en] Brook soup ${WORD_P}`)).then((res) => {
          expect(res.status, 'create P').to.equal(201);
          pId = res.body.id;
        });
        submitRecipe(authorToken, privateBody(`[lang:en] Heron stew ${WORD_R}`)).then((res) => {
          expect(res.status, 'create R').to.equal(201);
          rId = res.body.id;
          rSlug = res.body.slug;
        });
        submitRecipe(authorToken, privateBody(`[lang:en] Plover pie ${WORD_Q}`)).then((res) => {
          expect(res.status, 'create Q').to.equal(201);
        });
      });
    });
    // The login above left the author's refresh cookie in the browser; the admin must start from a clean browser.
    cy.clearCookies();
  });

  // ---------------------------------------------------------------- phase 1: the admin

  it('1. a pending private submission says "Requested: Private" and offers the normal Approve (no change to approve)', () => {
    signInAsAdminThroughForm('en');
    openSubmissionFromQueue(WORD_P);

    cy.dataCy('admin-submission-requested-visibility').should('have.text', requestedTagText('private'));
    cy.dataCy('admin-submission-approve').should('be.enabled').and('have.text', t('en', 'admin.submissions.approve'));
    cy.dataCy('admin-submission-visibility-request').should('not.exist');
    cy.dataCy('admin-submission-decline-visibility').should('not.exist');
  });

  it('2. the admin rejects R and Q with a note: both leave the queue, and the author keeps the Private choice on R', () => {
    openSubmissionFromQueue(WORD_R);
    cy.dataCy('admin-submission-reject').click();
    cy.dataCy('admin-submission-note').type(REJECTION_NOTE, { delay: 0 });
    cy.dataCy('admin-submission-reject-confirm').click();
    cy.dataCy('admin-submission-toast').should('contain.text', t('en', 'admin.submissions.rejected'));

    openSubmissionFromQueue(WORD_Q);
    cy.dataCy('admin-submission-reject').click();
    cy.dataCy('admin-submission-note').type(REJECTION_NOTE, { delay: 0 });
    cy.dataCy('admin-submission-reject-confirm').click();
    cy.dataCy('admin-submission-toast').should('contain.text', t('en', 'admin.submissions.rejected'));

    cy.contains('[data-cy="admin-submissions-row"]', WORD_R).should('not.exist');
    cy.contains('[data-cy="admin-submissions-row"]', WORD_Q).should('not.exist');

    cy.request({ url: `${ME_RECIPES}/${rId}`, headers: bearer(authorToken) }).then((res) => {
      const body = res.body as MyRecipe;
      expect(body.status, 'R status').to.equal('rejected');
      expect(body.moderationNote, 'R note').to.equal(REJECTION_NOTE);
      expect(body.requestedVisibility, 'R keeps the Private choice').to.equal('private');
      expect(body.canRequestVisibilityChange, 'no change request on a rejected recipe').to.equal(false);
    });
  });

  it('3. a rejected private recipe opens with "Requested: Private" and the normal Approve; a direct approval makes it private', () => {
    openSubmissionById(rId);
    cy.dataCy('admin-submission-status').should('have.text', t('en', 'admin.recipes.visibilityValue.rejected'));
    cy.dataCy('admin-submission-requested-visibility').should('have.text', requestedTagText('private'));
    cy.dataCy('admin-submission-approve').should('be.enabled').and('have.text', t('en', 'admin.submissions.approve'));
    cy.dataCy('admin-submission-decline-visibility').should('not.exist');

    cy.dataCy('admin-submission-approve').click();
    cy.dataCy('admin-submission-toast').should('contain.text', t('en', 'admin.submissions.approved'));

    cy.request({ url: `/api/v1/recipes/${rSlug}`, failOnStatusCode: false }).its('status').should('eq', 404);
    cy.request({ url: `/api/v1/recipes/${rSlug}`, headers: bearer(authorToken) }).then((res) => {
      expect(res.status).to.equal(200);
      expect((res.body as { visibility: string }).visibility, 'R is private after the approval').to.equal('private');
    });
    cy.request({ url: `${ME_RECIPES}/${rId}`, headers: bearer(authorToken) }).then((res) => {
      const body = res.body as MyRecipe;
      expect(body.status).to.equal('private');
      expect(body.requestedVisibility).to.equal(null);
      expect(body.moderationNote).to.equal(null);
    });
    // My Kitchen membership is on the list entry (the single-recipe read does not carry it).
    findMine(authorToken, WORD_R).then((mine: MyRecipe) => {
      expect(mine.inKitchen, 'R in My Kitchen').to.equal(true);
    });
  });

  it('4. an approved private recipe with an open request offers Approve change and Decline change; a decline keeps it private', () => {
    openSubmissionFromQueue(WORD_P);
    cy.dataCy('admin-submission-approve').should('be.enabled').and('have.text', t('en', 'admin.submissions.approve'));
    cy.dataCy('admin-submission-approve').click();
    cy.dataCy('admin-submission-toast').should('contain.text', t('en', 'admin.submissions.approved'));

    // The author now asks for public (API), and the admin sees the change.
    findMine(authorToken, WORD_P).then((mine: MyRecipe) => {
      cy.request({
        method: 'POST',
        url: `${ME_RECIPES}/${mine.id}/visibility-request`,
        headers: { ...bearer(authorToken), 'If-Match': mine.etag },
        body: { visibility: 'public' },
      })
        .its('status')
        .should('eq', 200);
    });

    openSubmissionFromQueue(WORD_P);
    cy.dataCy('admin-submission-visibility-request').should('be.visible');
    cy.dataCy('admin-submission-approve').should('be.enabled').and('have.text', t('en', 'admin.submissions.approveChange'));
    cy.dataCy('admin-submission-decline-visibility').should('be.visible').and('have.text', t('en', 'admin.submissions.declineVisibility'));

    cy.dataCy('admin-submission-decline-visibility').click();
    cy.dataCy('admin-submission-decline-note').type(DECLINE_NOTE, { delay: 0 });
    cy.dataCy('admin-submission-decline-confirm').click();
    cy.dataCy('admin-submission-toast').should('contain.text', t('en', 'admin.submissions.declined'));

    cy.request({ url: `${ME_RECIPES}/${pId}`, headers: bearer(authorToken) }).then((res) => {
      const body = res.body as MyRecipe;
      expect(body.status, 'P stays private').to.equal('private');
      expect(body.requestedVisibility, 'the request is cleared').to.equal(null);
      expect(body.moderationNote).to.equal(DECLINE_NOTE);
    });
  });

  // ---------------------------------------------------------------- phase 2: the author

  it('5. the author sees the rejected Q as "Will be private when approved", with no request button', () => {
    signInThroughForm('en', E2E_USER_TWO);
    cy.dataCy('header-nav-my-recipes').click();
    cy.dataCy('my-recipes-list').should('be.visible');

    cy.contains('[data-cy="my-recipes-card"]', WORD_Q).within(() => {
      cy.dataCy('my-recipes-status').should('have.text', t('en', 'userRecipes.status.rejected'));
      cy.dataCy('my-recipes-planned-visibility').should('have.text', t('en', 'userRecipes.card.willBePrivate'));
      cy.dataCy('my-recipes-visibility-request').should('not.exist');
    });
  });

  it('6. the author opens the private recipe R directly, and with ?print=1 the print dialog opens once', () => {
    cy.visit(`/en/recipes/${rSlug}`);
    cy.dataCy('recipe-page').should('be.visible');
    cy.dataCy('recipe-tag-private').should('have.text', t('en', 'recipe.privateTag'));

    cy.visit(`/en/recipes/${rSlug}?print=1`, {
      onBeforeLoad(win) {
        cy.stub(win, 'print').as('print');
      },
    });
    cy.dataCy('recipe-page').should('be.visible');
    cy.get('@print').should('have.been.calledOnce');
  });

  it('7. the dashboard lists the private recipe R with the "My recipe" tag', () => {
    cy.dataCy('header-nav-dashboard').click();
    cy.dataCy('dashboard-page').should('be.visible');
    dashboardItemOf(WORD_R).find('[data-cy="dashboard-recipe-mine"]').should('have.text', t('en', 'dashboard.mineTag'));
  });
});
