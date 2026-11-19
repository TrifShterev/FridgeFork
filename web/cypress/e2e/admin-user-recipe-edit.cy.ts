// An admin edits a user recipe before approving it, and the admin screens follow the recipe's SOURCE language (not "BG").
//
// One ordered story with `testIsolation: false`, like user-recipes.cy.ts: the admin needs a TOTP code (each code works once),
// so the admin signs in once and the in-memory session survives from test to test.
//
//   set-up   the second ordinary user writes two English recipes through the API (X, then Y); the browser cookies are cleared
//   phase 1  the admin opens X: the source column says "English source"; Edit opens the form with EN as the source
//            language (no approve box on EN, no visibility select); the admin edits the EN title, a FI step and approves BG
//   phase 2  nothing the author owns moved (queue order, submittedAt, daily usage, slug, author); the review page
//            (admin/review/:id) shows "English source" and BG + FI editors with "EN: ..." hints
//   phase 3  Re-translate: Cancel changes nothing, Confirm regenerates the machine rows only
//   phase 4  an author edit moves X behind Y and bumps submittedAt (API); the admin rejects X, then approves it straight from
//            "Rejected": public, note cleared
//   phase 5  a catalogue recipe still has a Bulgarian source (regression)
//   phase 6  guards through the API on Y; clean-up (the recipes are deleted so user-recipes.cy.ts finds the second user clean)
//
// The fake AI (Ai:Provider=Fake) detects the language from a `[lang:xx]` marker in the title and tags a translation
// `[fi] ...`, `[bg] ...`. The author is E2E_USER_TWO: the Testing API counts 3 of its 10 daily submissions here (two submits and
// one author edit); user-recipes.cy.ts burns whatever is left, so it does not mind. A re-run needs no new database as long as the
// quota lasts; the recipes carry a per-run word so a re-run never confuses them with earlier ones.
//
// Careful with cookies: `cy.request` to /auth/login stores the refresh cookie of that account in the browser. The author logs
// in once, BEFORE the admin signs in, and the cookies are cleared before the admin form; the author's token is kept for the
// rest of the story (an access token lives 15 minutes).
import { signInAsAdminThroughForm } from '../support/auth';
import { E2E_USER_TWO } from '../support/e2eData';
import { t } from '../support/i18n';
import {
  ADMIN_RECIPES,
  ADMIN_SUBMISSIONS,
  ME_RECIPES,
  adminQueue,
  adminRecipe,
  adminWriteBody,
  bearer,
  expectProblem,
  findMine,
  listMine,
  productIdOf,
  recipeBody,
  submitRecipe,
  tokenFor,
  validationKeys,
} from '../support/userRecipesApi';

const RUN = Date.now().toString(36);
const WORD_X = `Fjord${RUN}`;
const WORD_Y = `Skerry${RUN}`;

const TITLE = {
  x: `[lang:en] Baked salmon ${WORD_X}`,
  xEdited: `[lang:en] Baked salmon ${WORD_X} with dill`,
  xByAuthor: `[lang:en] Baked salmon ${WORD_X} by the author`,
  y: `[lang:en] Rice pudding ${WORD_Y}`,
  bgEdited: `Печена сьомга ${WORD_X} (проверена)`,
} as const;
const STEP_TWO_EN = 'Bake the salmon in the oven.';
const STEP_TWO_FI_EDITED = 'Paista kala uunissa kypsäksi.';
const REJECTION_NOTE = 'Please add how long the rice soaks.';

const rowOf = (word: string) => cy.contains('[data-cy="admin-submissions-row"]', word);

function openSubmissionsTab() {
  cy.dataCy('header-nav-admin').click();
  cy.dataCy('admin-queue').should('be.visible');
  cy.dataCy('admin-queue-tab-submissions').click();
  cy.location('search').should('contain', 'status=submissions');
}

function openSubmission(word: string) {
  rowOf(word).find('[data-cy="admin-submissions-row-open"]').click();
  cy.dataCy('admin-submission').should('be.visible');
}

/** Heading of one language column of the submission page, e.g. "English source" or "Bulgarian". */
const columnHeading = (code: string) => cy.dataCy(`admin-submission-${code}`).find('h2');

describe('Admin edits a user recipe before approval (one story)', { testIsolation: false, retries: 0 }, () => {
  let userToken = '';
  let adminToken = '';
  let xId = '';
  let yId = '';
  let usageAfterSubmit = 0;
  let xSubmittedAt = '';
  let xSlug = '';
  let xAuthorId = '';
  let catalogueId = '';
  let salmonId = '';

  /** Keeps the bearer token the app sends for admin calls, so API checks need no second login. */
  const rememberAdminToken = (alias: string) =>
    cy.wait(`@${alias}`).then((interception) => {
      adminToken = String(interception.request.headers.authorization ?? '').replace(/^Bearer /i, '');
      expect(adminToken, 'admin access token').to.not.equal('');
    });

  // ---------------------------------------------------------------- set-up

  it('set-up: the second user writes X and then Y in English through the API', () => {
    tokenFor(E2E_USER_TWO).then((token) => {
      userToken = token;
      productIdOf('salmon').then((salmon) => {
        salmonId = salmon;
        productIdOf('rice').then((rice) => {
          const withRice = recipeBody(salmon, TITLE.x, {
            // The API defaults a new recipe to private; test 13 approves X as a public recipe, so ask for it.
            visibility: 'public',
            description: 'A simple dinner for two.',
            ingredients: [
              { productId: salmon, quantity: { unit: 'gram', amount: 300 }, isOptional: false, note: null },
              { productId: rice, quantity: { unit: 'gram', amount: 150 }, isOptional: false, note: 'long grain' },
            ],
            steps: ['Mix the rice with water.', STEP_TWO_EN],
          });
          submitRecipe(token, withRice).then((res) => {
            expect(res.status, 'create X').to.equal(201);
            expect(res.body.translationMissing, 'X fully translated').to.equal(false);
            xId = res.body.id;
            xSlug = res.body.slug;
          });
          submitRecipe(token, recipeBody(salmon, TITLE.y)).then((res) => {
            expect(res.status, 'create Y').to.equal(201);
            yId = res.body.id;
          });
        });
      });
      listMine(token).then((list) => {
        usageAfterSubmit = list.submissionsLast24Hours;
      });
    });
    // The login above left the second user's refresh cookie behind; the admin must start from a clean browser.
    cy.clearCookies();
  });

  // ---------------------------------------------------------------- phase 1: the admin opens and edits X

  it('1. the admin signs in; X (written first) is listed before Y and says it is written in English', () => {
    cy.intercept({ method: 'GET', pathname: ADMIN_SUBMISSIONS }).as('queueList');
    signInAsAdminThroughForm('en');
    cy.dataCy('header-nav-admin').click();
    cy.dataCy('admin-queue').should('be.visible');
    cy.dataCy('admin-queue-tab-submissions').click();
    rememberAdminToken('queueList');

    cy.dataCy('admin-submissions-list').should('be.visible');
    rowOf(WORD_X).find('[data-cy="admin-submissions-row-meta"]').should('contain.text', t('en', 'admin.submissions.writtenIn', { language: t('en', 'language.en') }));
    rowOf(WORD_Y).should('be.visible');
    cy.dataCy('admin-submissions-row').then(($rows) => {
      const texts = $rows.toArray().map((row) => row.textContent ?? '');
      expect(texts.findIndex((text) => text.includes(WORD_X)), 'X before Y in the list').to.be.lessThan(texts.findIndex((text) => text.includes(WORD_Y)));
    });

    // The token is read from the intercepted request above, so the API calls wait for it (`cy.then`).
    cy.then(() => adminQueue(adminToken)).then((items) => {
      const ids = items.map((item) => item.recipeId);
      expect(ids.indexOf(xId), 'X before Y in the API queue').to.be.lessThan(ids.indexOf(yId));
      xSubmittedAt = items.find((item) => item.recipeId === xId)?.submittedAt ?? '';
      expect(xSubmittedAt, 'X submittedAt').to.not.equal('');
    });
    cy.then(() => adminRecipe(adminToken, xId)).then((recipe) => {
      xAuthorId = recipe.authorId ?? '';
      expect(recipe.origin).to.equal('user');
      expect(recipe.sourceLang).to.equal('en');
      expect(recipe.slug).to.equal(xSlug);
    });
  });

  it('2. the submission page names the real source language: "English source", not "Bulgarian source"', () => {
    openSubmission(WORD_X);

    columnHeading('en').should('have.text', t('en', 'admin.recipe.sourceHeading', { language: t('en', 'language.en') }));
    columnHeading('bg').should('have.text', t('en', 'language.bg'));
    columnHeading('fi').should('have.text', t('en', 'language.fi'));
    cy.dataCy('admin-submission').should('not.contain.text', t('en', 'admin.recipe.sourceHeading', { language: t('en', 'language.bg') }));
    cy.dataCy('admin-submission-en-status').should('have.text', t('en', 'admin.status.source'));
    cy.dataCy('admin-submission-bg-status').should('have.text', t('en', 'admin.status.machine'));
    cy.dataCy('admin-submission-en-title').should('have.text', TITLE.x);
    cy.dataCy('admin-submission-bg-title').should('have.text', `[bg] ${TITLE.x}`);
    cy.dataCy('admin-submission-status').should('have.text', t('en', 'admin.recipes.visibilityValue.pending'));
    cy.dataCy('admin-submission-edit').should('be.visible');
    cy.dataCy('admin-submission-retranslate').should('be.visible');
    cy.dataCy('admin-submission-retry').should('not.exist');
  });

  it('3. Edit opens the form with English as the source: no approve box on EN, approve on BG and FI, visibility locked', () => {
    cy.dataCy('admin-submission-edit').click();

    cy.location('pathname').should('eq', `/en/admin/recipes/${xId}`);
    cy.location('search').should('eq', '?from=submission');
    cy.dataCy('admin-form').should('be.visible');
    cy.dataCy('admin-form-back-submission').should('be.visible');
    cy.dataCy('admin-form-to-submission').should('not.exist');
    cy.dataCy('admin-form-en-title').should('have.value', TITLE.x);
    cy.dataCy('admin-form-en-status').should('have.text', t('en', 'admin.status.source'));
    cy.dataCy('admin-form-bg-status').should('have.text', t('en', 'admin.status.machine'));
    cy.dataCy('admin-form-en-approve').should('not.exist');
    cy.dataCy('admin-form-bg-approve').should('exist');
    cy.dataCy('admin-form-fi-approve').should('exist');
    cy.dataCy('admin-form-visibility-select').should('not.exist');
    cy.dataCy('admin-form-visibility-locked').should('have.text', t('en', 'admin.form.visibilityLocked'));
    cy.dataCy('admin-form-visibility').should('have.text', t('en', 'admin.recipes.visibilityValue.pending'));
  });

  it('4. the admin edits the EN title and a FI step, approves BG, and saves: the request keeps visibility, the page says saved', () => {
    cy.dataCy('admin-form-en-title').clear();
    cy.dataCy('admin-form-en-title').type(TITLE.xEdited, { delay: 0 });
    cy.dataCy('admin-form-step-2-fi').clear();
    cy.dataCy('admin-form-step-2-fi').type(STEP_TWO_FI_EDITED, { delay: 0 });
    cy.dataCy('admin-form-bg-title').clear();
    cy.dataCy('admin-form-bg-title').type(TITLE.bgEdited, { delay: 0 });
    cy.dataCy('admin-form-bg-approve').check();

    cy.intercept({ method: 'PUT', url: '**/api/v1/admin/recipes/*' }).as('adminSave');
    cy.dataCy('admin-form-save').click();
    cy.wait('@adminSave').then((interception) => {
      expect(interception.response?.statusCode, 'save status').to.equal(200);
      expect((interception.request.body as { visibility?: string | null }).visibility ?? null, 'visibility sent').to.equal(null);
    });

    cy.dataCy('admin-form-message').should('have.text', t('en', 'admin.form.saved'));
    cy.dataCy('admin-form-en-title').should('have.value', TITLE.xEdited);
    cy.dataCy('admin-form-en-status').should('have.text', t('en', 'admin.status.source'));
    cy.dataCy('admin-form-bg-status').should('have.text', t('en', 'admin.status.reviewed'));
    cy.dataCy('admin-form-fi-status').should('have.text', t('en', 'admin.status.machine'));
    cy.dataCy('admin-form-visibility').should('have.text', t('en', 'admin.recipes.visibilityValue.pending'));
  });

  it('5. back at the submission the changes are visible and the recipe is still pending', () => {
    cy.dataCy('admin-form-saved-submission').click();

    cy.dataCy('admin-submission').should('be.visible');
    cy.dataCy('admin-submission-status').should('have.text', t('en', 'admin.recipes.visibilityValue.pending'));
    cy.dataCy('admin-submission-en-title').should('have.text', TITLE.xEdited);
    cy.dataCy('admin-submission-en-status').should('have.text', t('en', 'admin.status.source'));
    cy.dataCy('admin-submission-bg-title').should('have.text', TITLE.bgEdited);
    cy.dataCy('admin-submission-bg-status').should('have.text', t('en', 'admin.status.reviewed'));
    cy.dataCy('admin-submission-fi-status').should('have.text', t('en', 'admin.status.machine'));
    cy.dataCy('admin-submission-fi-step').eq(1).should('have.text', STEP_TWO_FI_EDITED);
    cy.dataCy('admin-submission-en-step').eq(1).should('have.text', STEP_TWO_EN);
    cy.dataCy('admin-submission-approve').should('be.enabled');
  });

  it('6. an admin edit moves nothing: queue order, submittedAt, slug, author and the author\'s daily usage are the same', () => {
    adminQueue(adminToken).then((items) => {
      const ids = items.map((item) => item.recipeId);
      expect(ids.indexOf(xId), 'X still before Y').to.be.lessThan(ids.indexOf(yId));
      expect(items.find((item) => item.recipeId === xId)?.submittedAt, 'X submittedAt').to.equal(xSubmittedAt);
    });
    adminRecipe(adminToken, xId).then((recipe) => {
      expect(recipe.visibility).to.equal('pending');
      expect(recipe.origin).to.equal('user');
      expect(recipe.slug).to.equal(xSlug);
      expect(recipe.authorId).to.equal(xAuthorId);
      expect(recipe.sourceLang).to.equal('en');
    });
    listMine(userToken).then((list) => {
      expect(list.submissionsLast24Hours, 'the author\'s counted actions').to.equal(usageAfterSubmit);
      expect(list.items.find((item) => item.id === xId)?.status).to.equal('pending');
    });
    cy.dataCy('admin-submission-back').click();
    cy.dataCy('admin-submissions-list').should('be.visible');
    cy.dataCy('admin-submissions-row').then(($rows) => {
      const texts = $rows.toArray().map((row) => row.textContent ?? '');
      expect(texts.findIndex((text) => text.includes(WORD_X)), 'X before Y in the list').to.be.lessThan(texts.findIndex((text) => text.includes(WORD_Y)));
    });
  });

  // ---------------------------------------------------------------- phase 2: the review page follows the source language

  it('7. the review page of the recipe says "English source", has BG and FI editors with "EN: ..." hints and no "approve both"', () => {
    openSubmission(WORD_X);
    cy.dataCy('admin-submission-edit').click();
    cy.dataCy('admin-form-translations').click();

    cy.location('pathname').should('eq', `/en/admin/review/${xId}`);
    cy.dataCy('admin-recipe').should('be.visible');
    cy.dataCy('admin-recipe-en').find('h2').should('have.text', t('en', 'admin.recipe.sourceHeading', { language: t('en', 'language.en') }));
    cy.dataCy('admin-recipe-en-title').should('have.text', TITLE.xEdited);
    cy.dataCy('admin-recipe-bg').should('be.visible');
    cy.dataCy('admin-recipe-fi').should('be.visible');
    cy.dataCy('admin-recipe-approve-both').should('not.exist');

    cy.dataCy('admin-recipe-bg-title').should('have.value', TITLE.bgEdited);
    cy.dataCy('admin-recipe-bg-status').should('have.text', t('en', 'admin.status.reviewed'));
    cy.dataCy('admin-recipe-fi-status').should('have.text', t('en', 'admin.status.machine'));
    cy.dataCy('admin-recipe-fi-title').should('have.value', `[fi] ${TITLE.x}`);
    cy.dataCy('admin-recipe-fi-step-2').should('have.value', STEP_TWO_FI_EDITED);

    cy.dataCy('admin-recipe-fi').should('contain.text', t('en', 'admin.recipe.source', { lang: 'EN', text: TITLE.xEdited }));
    cy.dataCy('admin-recipe-fi').should('contain.text', t('en', 'admin.recipe.source', { lang: 'EN', text: STEP_TWO_EN }));
    cy.dataCy('admin-recipe-bg').should('contain.text', t('en', 'admin.recipe.source', { lang: 'EN', text: TITLE.xEdited }));
    cy.dataCy('admin-recipe').should('not.contain.text', t('en', 'admin.recipe.sourceHeading', { language: t('en', 'language.bg') }));
    cy.dataCy('admin-recipe').should('not.contain.text', 'BG: ');
  });

  // ---------------------------------------------------------------- phase 3: Re-translate

  it('8. Re-translate asks first: Cancel changes nothing', () => {
    cy.dataCy('admin-recipe-back').click();
    openSubmissionsTab();
    openSubmission(WORD_X);

    cy.dataCy('admin-submission-retranslate').click();
    cy.dataCy('admin-submission-retranslate-dialog').should('be.visible');
    cy.dataCy('admin-submission-retranslate-cancel').click();
    cy.dataCy('admin-submission-retranslate-dialog').should('not.be.visible');
    cy.dataCy('admin-submission-message').should('not.exist');
    cy.dataCy('admin-submission-fi-step').eq(1).should('have.text', STEP_TWO_FI_EDITED);
    cy.dataCy('admin-submission-fi-title').should('have.text', `[fi] ${TITLE.x}`);
    cy.dataCy('admin-submission-bg-title').should('have.text', TITLE.bgEdited);
  });

  it('9. Confirm regenerates the machine rows from the source; the source and the reviewed BG are left alone', () => {
    cy.dataCy('admin-submission-retranslate').click();
    cy.dataCy('admin-submission-retranslate-confirm').click();

    cy.dataCy('admin-submission-message').should('have.text', t('en', 'admin.submissions.retranslated'));
    cy.dataCy('admin-submission-retranslate-dialog').should('not.be.visible');
    cy.dataCy('admin-submission-fi-title').should('have.text', `[fi] ${TITLE.xEdited}`);
    cy.dataCy('admin-submission-fi-status').should('have.text', t('en', 'admin.status.machine'));
    cy.dataCy('admin-submission-fi-step').eq(1).should('have.text', `[fi] ${STEP_TWO_EN}`);
    cy.dataCy('admin-submission-en-title').should('have.text', TITLE.xEdited);
    cy.dataCy('admin-submission-en-status').should('have.text', t('en', 'admin.status.source'));
    cy.dataCy('admin-submission-en-step').eq(1).should('have.text', STEP_TWO_EN);
    cy.dataCy('admin-submission-bg-title').should('have.text', TITLE.bgEdited);
    cy.dataCy('admin-submission-bg-status').should('have.text', t('en', 'admin.status.reviewed'));
    cy.dataCy('admin-submission-status').should('have.text', t('en', 'admin.recipes.visibilityValue.pending'));
  });

  // ---------------------------------------------------------------- phase 4: author edit, reject, approve from Rejected

  it('10. an author edit moves X to the back of the queue and bumps submittedAt (the author\'s edit does count)', () => {
    findMine(userToken, WORD_X).then((mine) => {
      // The author's edit states the choice again: without it the API takes the default (private), and the approval in
      // test 13 would (correctly) publish a private recipe.
      const body = recipeBody(salmonId, TITLE.xByAuthor, { steps: ['Bake it with dill.'], visibility: 'public' });
      cy.request({ method: 'PUT', url: `${ME_RECIPES}/${mine.id}`, headers: { ...bearer(userToken), 'If-Match': mine.etag }, body }).its('status').should('eq', 200);
    });
    adminQueue(adminToken).then((items) => {
      const ids = items.map((item) => item.recipeId);
      expect(ids.indexOf(yId), 'Y now before X').to.be.lessThan(ids.indexOf(xId));
      const submittedAt = items.find((item) => item.recipeId === xId)?.submittedAt ?? '';
      expect(Date.parse(submittedAt), 'submittedAt moved forward').to.be.greaterThan(Date.parse(xSubmittedAt));
    });
    listMine(userToken).then((list) => {
      expect(list.submissionsLast24Hours, 'counted actions after the author edit').to.equal(usageAfterSubmit + 1);
    });
  });

  it('11. the admin rejects X with a note: it leaves the queue, Y stays', () => {
    cy.dataCy('admin-submission-back').click();
    openSubmission(WORD_X);
    cy.dataCy('admin-submission-en-title').should('have.text', TITLE.xByAuthor);

    cy.dataCy('admin-submission-reject').click();
    cy.dataCy('admin-submission-note').type(REJECTION_NOTE, { delay: 0 });
    cy.dataCy('admin-submission-reject-confirm').click();
    cy.dataCy('admin-submission-toast').should('contain.text', t('en', 'admin.submissions.rejected'));
    cy.dataCy('admin-submissions-list').should('be.visible');
    cy.contains('[data-cy="admin-submissions-row"]', WORD_X).should('not.exist');
    rowOf(WORD_Y).should('be.visible');
  });

  it('12. a rejected X still opens: Approve is on, Reject is off, Edit and Re-translate are offered', () => {
    cy.intercept({ method: 'GET', url: '**/api/v1/admin/recipes/*' }).as('adminRecipe');
    cy.visit(`/en/admin/review/submissions/${xId}`);
    rememberAdminToken('adminRecipe');

    cy.dataCy('admin-submission').should('be.visible');
    cy.dataCy('admin-submission-status').should('have.text', t('en', 'admin.recipes.visibilityValue.rejected'));
    cy.dataCy('admin-submission-moderation-note').should('have.text', REJECTION_NOTE);
    cy.dataCy('admin-submission-approve').should('be.enabled');
    cy.dataCy('admin-submission-reject').should('be.disabled');
    cy.dataCy('admin-submission-edit').should('be.visible');
    cy.dataCy('admin-submission-retranslate').should('be.visible');
    cy.dataCy('admin-submission-not-pending').should('not.exist');
  });

  it('13. the admin approves the rejected X directly: it is public and the note is cleared', () => {
    cy.dataCy('admin-submission-approve').click();
    cy.dataCy('admin-submission-toast').should('contain.text', t('en', 'admin.submissions.approved'));
    cy.dataCy('admin-submissions-list').should('be.visible');
    cy.contains('[data-cy="admin-submissions-row"]', WORD_X).should('not.exist');

    adminRecipe(adminToken, xId).then((recipe) => {
      expect(recipe.visibility).to.equal('public');
      expect(recipe.moderationNote, 'moderation note').to.equal(null);
      expect(recipe.sourceLang).to.equal('en');
      expect(recipe.translations.find((entry) => entry.lang === 'en')?.status).to.equal('source');
    });
    listMine(userToken).then((list) => {
      const mine = list.items.find((item) => item.id === xId);
      expect(mine?.status, 'author status after approval').to.equal('public');
      expect(mine?.moderationNote).to.equal(null);
      // Approving a submission puts it in the author's My Kitchen (the row is added with the approval).
      expect(mine?.inKitchen, 'in the author\'s My Kitchen').to.equal(true);
    });
  });

  // ---------------------------------------------------------------- phase 5: the catalogue is unchanged (regression)

  it('14. a catalogue recipe with a Bulgarian source and draft EN and FI: the form and the review page offer approve-both', () => {
    // The e2e seed gives "mushroom-risotto" EN and FI drafts. "potatoes-eggs-cheese" has none (both Reviewed), so the
    // approve-both bar is correctly hidden there; the draft is the precondition this step needs.
    // Found through the admin list: a recipe with draft translations is not public, so the public endpoint answers 404.
    cy.then(() =>
      cy.request<{ items: { id: string; slug: string }[] }>({
        url: ADMIN_RECIPES,
        qs: { q: 'mushroom-risotto', pageSize: 5 },
        headers: bearer(adminToken),
      }),
    ).then((response) => {
      const seeded = response.body.items.find((item) => item.slug === 'mushroom-risotto');
      expect(seeded, 'the seeded draft recipe').to.not.equal(undefined);
      catalogueId = seeded?.id ?? '';
    });
    cy.then(() => adminRecipe(adminToken, catalogueId)).then((recipe) => {
      expect(recipe.sourceLang, 'source language').to.equal('bg');
      expect(recipe.translations.find((entry) => entry.lang === 'en')?.status, 'EN draft').to.equal('draft');
      expect(recipe.translations.find((entry) => entry.lang === 'fi')?.status, 'FI draft').to.equal('draft');
    });
    cy.intercept({ method: 'GET', url: '**/api/v1/admin/recipes/*' }).as('adminRecipe');
    cy.then(() => {
      cy.visit(`/en/admin/recipes/${catalogueId}`);
    });
    rememberAdminToken('adminRecipe');

    cy.dataCy('admin-form').should('be.visible');
    cy.dataCy('admin-form-bg-status').should('have.text', t('en', 'admin.status.source'));
    cy.dataCy('admin-form-bg-approve').should('not.exist');
    cy.dataCy('admin-form-en-approve').should('exist');
    cy.dataCy('admin-form-fi-approve').should('exist');
    cy.dataCy('admin-form-visibility-select').should('exist');
    cy.dataCy('admin-form-visibility-locked').should('not.exist');
    cy.dataCy('admin-form-back-submission').should('not.exist');
    cy.dataCy('admin-form-to-submission').should('not.exist');

    cy.dataCy('admin-form-translations').click();
    cy.then(() => {
      cy.location('pathname').should('eq', `/en/admin/review/${catalogueId}`);
    });
    cy.dataCy('admin-recipe').should('be.visible');
    cy.dataCy('admin-recipe-bg').find('h2').should('have.text', t('en', 'admin.recipe.sourceHeading', { language: t('en', 'language.bg') }));
    cy.dataCy('admin-recipe-bg-title').should('have.text', 'Ризото с гъби');
    cy.dataCy('admin-recipe-approve-both').should('exist');
    cy.dataCy('admin-recipe-en').should('be.visible');
    cy.dataCy('admin-recipe-fi').should('be.visible');
    cy.dataCy('admin-recipe-en').should('contain.text', t('en', 'admin.recipe.source', { lang: 'BG', text: 'Ризото с гъби' }));
  });

  // ---------------------------------------------------------------- phase 6: guards through the API, then clean-up

  it('15. guards on a pending recipe (Y): publishing or rejecting through the edit is 400, echoing pending is 200', () => {
    adminRecipe(adminToken, yId).then((y) => {
      const url = `${ADMIN_RECIPES}/${yId}`;
      cy.request({ method: 'PUT', url, headers: { ...bearer(adminToken), 'If-Match': y.etag }, body: adminWriteBody(y, { visibility: 'public' }), failOnStatusCode: false }).then((res) => {
        expectProblem(res, 400);
        expect(validationKeys(res), 'validation keys').to.include('visibility');
      });
      cy.request({ method: 'PUT', url, headers: { ...bearer(adminToken), 'If-Match': y.etag }, body: adminWriteBody(y, { visibility: 'rejected' }), failOnStatusCode: false }).then((res) => {
        expectProblem(res, 400);
        expect(validationKeys(res), 'validation keys').to.include('visibility');
      });
      cy.request({ method: 'PUT', url, headers: { ...bearer(adminToken), 'If-Match': y.etag }, body: adminWriteBody(y, { visibility: 'pending' }) }).then((res) => {
        expect(res.status).to.equal(200);
        expect((res.body as { visibility: string }).visibility).to.equal('pending');
      });
    });
    adminRecipe(adminToken, yId).its('visibility').should('eq', 'pending');
  });

  it('16. the translation endpoint refuses the source language (400) and takes the others (FI stays machine)', () => {
    adminRecipe(adminToken, yId).then((y) => {
      const rowOfLang = (code: string) => y.translations.find((entry) => entry.lang === code);
      cy.request({
        method: 'PUT',
        url: `${ADMIN_RECIPES}/${yId}/translations/en`,
        headers: { ...bearer(adminToken), 'If-Match': rowOfLang('en')?.etag ?? '' },
        body: { title: 'Not allowed', approve: false },
        failOnStatusCode: false,
      }).then((res) => {
        expectProblem(res, 400);
        expect(validationKeys(res), 'validation keys').to.include('lang');
      });
      cy.request({
        method: 'PUT',
        url: `${ADMIN_RECIPES}/${yId}/translations/fi`,
        headers: { ...bearer(adminToken), 'If-Match': rowOfLang('fi')?.etag ?? '' },
        body: { title: `Riisivanukas ${WORD_Y}`, approve: false },
      }).then((res) => {
        expect(res.status).to.equal(200);
        const fi = (res.body as { translations: { lang: string; status: string; title: string }[] }).translations.find((entry) => entry.lang === 'fi');
        expect(fi?.status).to.equal('machine');
        expect(fi?.title).to.equal(`Riisivanukas ${WORD_Y}`);
      });
    });
    // The catalogue's Bulgarian source is refused the same way.
    adminRecipe(adminToken, catalogueId).then((catalogue) => {
      cy.request({
        method: 'PUT',
        url: `${ADMIN_RECIPES}/${catalogueId}/translations/bg`,
        headers: { ...bearer(adminToken), 'If-Match': catalogue.translations.find((entry) => entry.lang === 'bg')?.etag ?? '' },
        body: { title: 'Not allowed', approve: false },
        failOnStatusCode: false,
      }).then((res) => {
        expectProblem(res, 400);
        expect(validationKeys(res), 'validation keys').to.include('lang');
      });
    });
  });

  it('17. Re-translate guards: not on a public recipe (409), not for a non-admin (403), not without force while complete (409)', () => {
    cy.request({ method: 'POST', url: `${ADMIN_SUBMISSIONS}/${xId}/retry-translation`, qs: { force: true }, headers: bearer(adminToken), failOnStatusCode: false }).then((res) => {
      expect(expectProblem(res, 409).code).to.equal('recipe-not-editable');
    });
    cy.request({ method: 'POST', url: `${ADMIN_SUBMISSIONS}/${yId}/retry-translation`, qs: { force: true }, headers: bearer(userToken), failOnStatusCode: false })
      .its('status')
      .should('eq', 403);
    cy.request({ method: 'POST', url: `${ADMIN_SUBMISSIONS}/${yId}/retry-translation`, headers: bearer(adminToken), failOnStatusCode: false }).then((res) => {
      expect(expectProblem(res, 409).code).to.equal('translation-not-missing');
    });
    cy.request({ method: 'POST', url: `${ADMIN_SUBMISSIONS}/${yId}/retry-translation`, qs: { force: true }, headers: bearer(adminToken) }).its('status').should('eq', 200);
  });

  it('18. rejecting a rejected recipe is a 409 recipe-not-pending; the author sees the note', () => {
    adminRecipe(adminToken, yId).then((y) => {
      cy.request({ method: 'POST', url: `${ADMIN_SUBMISSIONS}/${yId}/reject`, headers: { ...bearer(adminToken), 'If-Match': y.etag }, body: { note: REJECTION_NOTE } })
        .its('status')
        .should('eq', 200);
    });
    adminRecipe(adminToken, yId).then((y) => {
      expect(y.visibility).to.equal('rejected');
      cy.request({
        method: 'POST',
        url: `${ADMIN_SUBMISSIONS}/${yId}/reject`,
        headers: { ...bearer(adminToken), 'If-Match': y.etag },
        body: { note: 'Again' },
        failOnStatusCode: false,
      }).then((res) => {
        expect(expectProblem(res, 409).code).to.equal('recipe-not-pending');
      });
      // A rejected recipe cannot be published by the edit either.
      cy.request({
        method: 'PUT',
        url: `${ADMIN_RECIPES}/${yId}`,
        headers: { ...bearer(adminToken), 'If-Match': y.etag },
        body: adminWriteBody(y, { visibility: 'public' }),
        failOnStatusCode: false,
      }).then((res) => {
        expectProblem(res, 400);
        expect(validationKeys(res)).to.include('visibility');
      });
    });
    findMine(userToken, WORD_Y).then((mine) => {
      expect(mine.status).to.equal('rejected');
      expect(mine.moderationNote).to.equal(REJECTION_NOTE);
    });
  });

  it('19. clean-up: the author deletes Y, an admin deletes the published X, so the second user is left with no recipes', () => {
    findMine(userToken, WORD_Y).then((mine) => {
      cy.request({ method: 'DELETE', url: `${ME_RECIPES}/${mine.id}`, headers: { ...bearer(userToken), 'If-Match': mine.etag } }).its('status').should('eq', 204);
    });
    adminRecipe(adminToken, xId).then((x) => {
      cy.request({ method: 'DELETE', url: `${ADMIN_RECIPES}/${xId}`, headers: { ...bearer(adminToken), 'If-Match': x.etag } }).its('status').should('eq', 204);
    });
    listMine(userToken).then((list) => {
      expect(list.items.filter((item) => item.title.includes(WORD_X) || item.title.includes(WORD_Y)), 'leftover test recipes').to.have.length(0);
    });
    cy.dataCy('header-logout').click();
    cy.dataCy('admin').should('not.exist');
  });
});
