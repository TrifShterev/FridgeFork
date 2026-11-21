// User-submitted recipes: write -> translate -> wait for approval -> reject/approve -> edit -> publish, plus the visibility
// choice (Private or Public), My Kitchen, printing, the byline, the visibility-change request and its decline, the failure
// paths (translation missing, unsupported language, daily limit) and the guards.
//
// One ordered story with `testIsolation: false`, like admin-review.cy.ts: the admin needs a TOTP code (the `totp` task waits
// for a fresh step, so each admin sign-in takes up to ~30 s), and the user's pages keep their session between tests.
//
//   phase 1  the user writes recipes in the UI: Alpha (Private, the default), a failing translation, Swedish and unknown
//            languages, Delta (a Bulgarian recipe typed in /en, asked to be Public); edits one while pending, deletes another
//   phase 2  the admin reads the queue, rejects Alpha with a note, cannot approve Charlie (translation missing), approves Delta
//   phase 3  the user sees Alpha Rejected with the note and Delta Public in My Kitchen, edits Alpha, fixes Charlie
//   phase 4  the admin approves Charlie and Alpha (Alpha becomes Private and is added to the author's My Kitchen); the user
//            sees Private only for themselves: the API 404s for everyone else, search does not list it, the card has Print,
//            the dashboard marks it "My recipe", removing it from My Kitchen keeps it in My Recipes and adding it back works
//   phase 5  the user asks to make Alpha Public: the admin declines with a note (the kitchen row stays), the user asks again,
//            the admin approves: Alpha is Public with the byline; the usage count never moved
//   phase 6  guards through the API (401/403/404/412/428/409), the daily limit with the second user, the 403 screen
//
// The fake AI (Ai:Provider=Fake) tags every translation `[en] ...`, `[fi] ...`, `[bg] ...`, detects the language from a
// `[lang:xx]` marker in the title, and fails a title with `[fail-translation]`. The Testing API allows 10 counted
// submissions in 24 hours per user (submit, edit and refused language count; retry, delete and visibility requests do not):
// the story spends 9 of them on the first user. It needs a freshly seeded database (web/cypress/scripts/e2e-local.ps1 does
// that), so a second run against the same database stops at the limit.
//
// The ingredients are salmon and rice, which no other spec puts in a fridge, so the approved recipes cannot change the
// results of the guest specs that run after this one. The seed has no user-written recipes: this story creates them all.
import { enterCredentials, signInAsAdminThroughForm, signInThroughForm } from '../support/auth';
import { E2E_USER, E2E_USER_TWO, PRODUCTS, type ProductKey } from '../support/e2eData';
import { t, type Lang } from '../support/i18n';
import {
  ADMIN_SUBMISSIONS,
  ME_RECIPES,
  bearer,
  expectProblem,
  findMine,
  listMine,
  productIdOf,
  recipeBody,
  submitRecipe,
  tokenFor,
} from '../support/userRecipesApi';

const MOBILE = [390, 844] as const;
const DESKTOP = [1280, 800] as const;
const REJECTION_NOTE = 'Please add the real cooking time and a pinch of salt.';
const DECLINE_NOTE = 'Keep it private for now: the photo of the dish is not clear enough.';
/** The author's display name in the seed (EnsureUserAsync "E2E User"): the byline on a public recipe. */
const AUTHOR_NAME = 'E2E User';

/** Makes every title unique per run, so a re-run on a database that kept the old rows still finds the right cards. */
const RUN = Date.now().toString(36);
const ALPHA = `Алфа${RUN}`;
const BETA = `Бета${RUN}`;
const CHARLIE = `Чарли${RUN}`;
const DELTA = `Делта${RUN}`;
const SWEDISH = `Svensk${RUN}`;
const UNKNOWN = `Okänd${RUN}`;

const TITLE = {
  alpha: `Супа ${ALPHA}`,
  alphaEdited: `Супа ${ALPHA} с подправки`,
  alphaFixed: `Супа ${ALPHA} с подправки и сол`,
  beta: `Салата ${BETA}`,
  charlieBroken: `[fail-translation] Яхния ${CHARLIE}`,
  charlieFixed: `Яхния ${CHARLIE} поправена`,
  delta: `[lang:bg] Гювеч ${DELTA}`,
  swedish: `[lang:sv] Soppa ${SWEDISH}`,
  unknown: `[lang:xx] Soppa ${UNKNOWN}`,
} as const;

type Visibility = 'private' | 'public';

interface IngredientInput {
  product: ProductKey;
  unit: string;
  amount: string;
  note?: string;
}

interface FormInput {
  title: string;
  description?: string;
  servings?: string;
  minutes?: string;
  course?: string;
  visibility?: Visibility;
  ingredients?: IngredientInput[];
  steps?: string[];
}

const DEFAULT_INGREDIENTS: IngredientInput[] = [
  { product: 'salmon', unit: 'gram', amount: '300' },
  { product: 'rice', unit: 'gram', amount: '150', note: 'long grain' },
];

/** The card of a recipe in "My recipes", found by the unique word of its title. */
const cardOf = (word: string) => cy.contains('[data-cy="my-recipes-card"]', word);
const rowOf = (word: string) => cy.contains('[data-cy="admin-submissions-row"]', word);
/** The recipe card on the dashboard ("My Kitchen"), found by the unique word of its title. */
const dashboardCardOf = (word: string) => cy.contains('[data-cy="dashboard-recipe"]', word);
/** The whole dashboard item: the card and its footer (the "My recipe" tag, Remove). The footer is a sibling of the card, not inside it. */
const dashboardItemOf = (word: string) => dashboardCardOf(word).closest('li');

function expectNoSideScroll(width: number) {
  cy.document().then((doc) => {
    expect(doc.documentElement.scrollWidth, 'page width').to.be.at.most(width);
  });
}

/** Picks Private or Public in the (empty) new-recipe form. The radio is the native input, visually hidden by its card. */
function chooseVisibility(visibility: Visibility) {
  cy.dataCy(`user-recipe-form-visibility-${visibility}`).check({ force: true });
  cy.dataCy(`user-recipe-form-visibility-${visibility}`).should('be.checked');
}

/** Types into the (empty) new-recipe form that is on screen, picking the products through the picker. */
function fillForm(lang: Lang, input: FormInput) {
  cy.dataCy('user-recipe-form-title').clear();
  cy.dataCy('user-recipe-form-title').type(input.title, { delay: 0 });
  if (input.description !== undefined) cy.dataCy('user-recipe-form-description').type(input.description, { delay: 0 });
  cy.dataCy('user-recipe-form-servings').clear();
  cy.dataCy('user-recipe-form-servings').type(input.servings ?? '4');
  cy.dataCy('user-recipe-form-minutes').type(input.minutes ?? '40');
  if (input.course !== undefined) cy.dataCy('user-recipe-form-course').select(input.course);
  if (input.visibility !== undefined) chooseVisibility(input.visibility);

  (input.ingredients ?? DEFAULT_INGREDIENTS).forEach((ingredient, index) => {
    const position = index + 1;
    const prefix = `user-recipe-form-ingredient-${position}`;
    const name = PRODUCTS[ingredient.product][lang];
    if (index > 0) cy.dataCy('user-recipe-form-ingredient-add').click();
    cy.dataCy(`${prefix}-picker-input`).type(name, { delay: 0 });
    cy.contains(`[data-cy="${prefix}-picker-option"]`, name).click();
    cy.dataCy(`${prefix}-product`).should('have.text', name);
    cy.dataCy(`${prefix}-unit`).select(ingredient.unit);
    cy.dataCy(`${prefix}-amount`).type(ingredient.amount);
    if (ingredient.note !== undefined) cy.dataCy(`${prefix}-note`).type(ingredient.note, { delay: 0 });
  });

  (input.steps ?? ['Clean and cut everything.', 'Cook gently for half an hour.']).forEach((text, index) => {
    const position = index + 1;
    if (index > 0) cy.dataCy('user-recipe-form-step-add').click();
    cy.dataCy(`user-recipe-form-step-${position}`).type(text, { delay: 0 });
  });
}

/** Opens the add-recipe form straight from the page (a reload restores the session from the refresh cookie). */
function openNewForm(lang: Lang) {
  cy.visit(`/${lang}/my-recipes/new`);
  cy.dataCy('user-recipe-form').should('be.visible');
  cy.dataCy('user-recipe-form-heading').should('have.text', t(lang, 'userRecipes.form.newTitle'));
}

/** Clicks Submit and waits for the answer of the save: POST /me/recipes for a new recipe, PUT /me/recipes/{id} for an edit. */
function submitForm(method: 'POST' | 'PUT' = 'POST') {
  cy.intercept(method === 'POST' ? { method, pathname: ME_RECIPES } : { method, url: '**/api/v1/me/recipes/*' }).as('submitRecipe');
  cy.dataCy('user-recipe-form-submit').click();
  return cy.wait('@submitRecipe');
}

function expectCardStatus(word: string, lang: Lang, status: 'pending' | 'public' | 'private' | 'rejected') {
  cardOf(word).find('[data-cy="my-recipes-status"]').should('have.text', t(lang, `userRecipes.status.${status}`));
}

/**
 * Waits until the review queue counts are loaded: while they are unknown every tab carries data-loading and a plain label
 * without a number; once loaded the attribute is gone and the label ends in "(n)". Retries until then.
 */
function submissionsTabLoaded() {
  return cy
    .dataCy('admin-queue-tab-submissions')
    .should(($tab) => {
      // One retrying callback: `not.have.attr` would change the subject to the attribute value (undefined).
      expect($tab.attr('data-loading'), 'data-loading').to.equal(undefined);
      expect($tab.attr('aria-busy'), 'aria-busy').to.equal(undefined);
      expect($tab.text().trim(), 'loaded tab label').to.match(/\(\d+\)$/);
    });
}

/** The number in the "User recipes (n)" tab of the review queue, read only once the counts are loaded. */
function submissionsTabCount(): Cypress.Chainable<number> {
  return submissionsTabLoaded().then(($tab) => Number(/\((\d+)\)$/.exec($tab.text().trim())?.[1]));
}

/** Retries until the loaded tab shows exactly the expected count (never a one-shot read). */
function expectSubmissionsTabCount(expected: number) {
  submissionsTabLoaded();
  cy.dataCy('admin-queue-tab-submissions').should('have.text', t('en', 'admin.queue.tab.submissions', { count: expected }));
}

/** From any page of the signed-in admin to the "User recipes" tab (in-app navigation: the session lives in memory). */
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

/** The user's "My recipes" page, reached from the header (in-app navigation). */
function openMyRecipes() {
  cy.dataCy('header-nav-my-recipes').click();
  cy.dataCy('my-recipes-list').should('be.visible');
}

describe('User recipes (one story: user, admin, user, admin, then guards)', { testIsolation: false, retries: 0 }, () => {
  let queueAtStart = 0;
  let adminToken = '';
  let charlieId = '';
  let alphaId = '';
  let alphaSlug = '';
  let deltaSlug = '';

  // ---------------------------------------------------------------- phase 1: the user writes recipes

  it('a guest opening My recipes or the add form is sent to the login page, and the API says 401', () => {
    cy.visit('/en/my-recipes');
    cy.location('pathname').should('eq', '/en/login');
    cy.location('search').should('contain', encodeURIComponent('/en/my-recipes'));
    cy.dataCy('auth-login-form').should('be.visible');

    cy.visit('/bg/my-recipes/new');
    cy.location('pathname').should('eq', '/bg/login');
    cy.location('search').should('contain', encodeURIComponent('/bg/my-recipes/new'));

    cy.request({ url: ME_RECIPES, failOnStatusCode: false }).its('status').should('eq', 401);
  });

  it('set-up: a second recipe (Beta) is created through the API for the delete test', () => {
    tokenFor(E2E_USER).then((token) => {
      productIdOf('salmon').then((salmonId) => {
        submitRecipe(token, recipeBody(salmonId, TITLE.beta)).its('status').should('eq', 201);
      });
    });
  });

  it('the user signs in, opens My kitchen and starts a recipe with "Add recipe"', () => {
    signInThroughForm('bg');
    cy.dataCy('header-nav-dashboard').click();

    cy.dataCy('dashboard-my-recipes').should('be.visible');
    cy.dataCy('dashboard-my-recipes-link').should('have.attr', 'href', '/bg/my-recipes');
    cy.dataCy('dashboard-add-recipe').click();

    cy.location('pathname').should('eq', '/bg/my-recipes/new');
    cy.dataCy('user-recipe-form-heading').should('have.text', t('bg', 'userRecipes.form.newTitle'));
    cy.dataCy('user-recipe-form-writing-in').should('contain.text', t('bg', 'language.bg'));
    cy.dataCy('user-recipe-form-usage').should('be.visible');
  });

  it('an empty form is not sent: the problems are listed and no request leaves the page', () => {
    cy.intercept({ method: 'POST', pathname: ME_RECIPES }).as('emptySubmit');
    cy.dataCy('user-recipe-form-submit').click();

    cy.dataCy('user-recipe-form-problems').should('be.visible');
    cy.dataCy('user-recipe-form-problems-item').should('have.length.greaterThan', 2);
    cy.dataCy('user-recipe-form-problems').should('contain.text', t('bg', 'userRecipes.form.problem.title'));
    cy.dataCy('user-recipe-form-problems').should('contain.text', t('bg', 'userRecipes.form.problem.ingredientProduct', { line: 1 }));
    cy.get('@emptySubmit.all').should('have.length', 0);
  });

  it('1. the visibility defaults to Private; the user fills the form in Bulgarian and submits: toast, and the card says "Waiting for approval"', () => {
    cy.dataCy('user-recipe-form-visibility-private').should('be.checked');
    cy.dataCy('user-recipe-form-visibility-public').should('not.be.checked');

    fillForm('bg', {
      title: TITLE.alpha,
      description: 'Лека рецепта за вечеря.',
      course: 'main',
      ingredients: DEFAULT_INGREDIENTS,
    });

    submitForm().its('response.statusCode').should('eq', 201);
    cy.location('pathname').should('eq', '/bg/my-recipes');
    cy.dataCy('user-recipe-form-toast').should('contain.text', t('bg', 'userRecipes.toast.submitted'));
    cy.dataCy('my-recipes-list').should('be.visible');
    expectCardStatus(ALPHA, 'bg', 'pending');
    cardOf(ALPHA).find('[data-cy="my-recipes-pending-hint"]').should('have.text', t('bg', 'userRecipes.card.pendingHint'));
    cardOf(ALPHA).find('[data-cy="my-recipes-translation-missing"]').should('not.exist');
    cardOf(ALPHA).find('[data-cy="my-recipes-edit"]').should('be.visible');
    cardOf(ALPHA).find('[data-cy="my-recipes-delete"]').should('be.visible');
    cardOf(ALPHA).find('[data-cy="my-recipes-meta"]').should('contain.text', 'BG').and('contain.text', 'EN').and('contain.text', 'FI');
    cardOf(ALPHA).find('[data-cy="my-recipes-print"]').should('not.exist');
  });

  it('2. the user edits the recipe while it is pending: it stays pending and no second card appears', () => {
    cy.dataCy('my-recipes-card').its('length').then((cardsBefore) => {
      cardOf(ALPHA).find('[data-cy="my-recipes-edit"]').click();

      cy.dataCy('user-recipe-form-heading').should('have.text', t('bg', 'userRecipes.form.editTitle'));
      cy.dataCy('user-recipe-form-title').should('have.value', TITLE.alpha);
      cy.dataCy('user-recipe-form-visibility-private').should('be.checked');
      cy.dataCy('user-recipe-form-ingredient-1-product').should('have.text', PRODUCTS.salmon.bg);
      cy.dataCy('user-recipe-form-ingredient-2-product').should('have.text', PRODUCTS.rice.bg);
      cy.dataCy('user-recipe-form-title').clear();
      cy.dataCy('user-recipe-form-title').type(TITLE.alphaEdited, { delay: 0 });
      submitForm('PUT').its('response.statusCode').should('eq', 200);

      cy.location('pathname').should('eq', '/bg/my-recipes');
      cy.dataCy('user-recipe-form-toast').should('contain.text', t('bg', 'userRecipes.toast.updated'));
      cy.contains('[data-cy="my-recipes-title"]', TITLE.alphaEdited).should('be.visible');
      expectCardStatus(ALPHA, 'bg', 'pending');
      cy.dataCy('my-recipes-card').should('have.length', cardsBefore);
    });
  });

  it('2b. deleting a recipe asks first (Cancel keeps it), then the card goes away', () => {
    cy.reload();
    cardOf(BETA).should('be.visible');

    cardOf(BETA).find('[data-cy="my-recipes-delete"]').click();
    cy.dataCy('my-recipes-delete-dialog').should('be.visible');
    cy.dataCy('my-recipes-delete-dialog').should('contain.text', TITLE.beta);
    cy.dataCy('my-recipes-delete-cancel').click();
    cy.dataCy('my-recipes-delete-dialog').should('not.be.visible');
    cardOf(BETA).should('be.visible');

    cardOf(BETA).find('[data-cy="my-recipes-delete"]').click();
    cy.intercept({ method: 'DELETE', url: '**/api/v1/me/recipes/*' }).as('deleteRecipe');
    cy.dataCy('my-recipes-delete-confirm').click();
    cy.wait('@deleteRecipe').its('response.statusCode').should('eq', 204);

    cy.dataCy('my-recipes-toast').should('contain.text', t('bg', 'userRecipes.toast.deleted'));
    cy.contains('[data-cy="my-recipes-card"]', BETA).should('not.exist');
    expectCardStatus(ALPHA, 'bg', 'pending');
  });

  it('7a. a translation that fails is still saved: the card says "Translation missing" and offers Retry', () => {
    cy.dataCy('my-recipes-add').click();
    cy.dataCy('user-recipe-form').should('be.visible');
    fillForm('bg', { title: TITLE.charlieBroken });

    submitForm().its('response.statusCode').should('eq', 201);
    cy.location('pathname').should('eq', '/bg/my-recipes');
    cy.dataCy('user-recipe-form-toast').should('contain.text', t('bg', 'userRecipes.toast.savedTranslationMissing'));
    expectCardStatus(CHARLIE, 'bg', 'pending');
    cardOf(CHARLIE).find('[data-cy="my-recipes-translation-missing"]').should('contain.text', t('bg', 'userRecipes.card.translationMissing'));
    cardOf(CHARLIE).find('[data-cy="my-recipes-retry"]').should('have.text', t('bg', 'userRecipes.card.retry'));
    cardOf(CHARLIE).find('[data-cy="my-recipes-meta"]').should('contain.text', 'BG').and('not.contain.text', 'EN');
  });

  it('8a. a recipe in Swedish is refused in the user\'s language, the form keeps what was typed, nothing is saved', () => {
    openNewForm('en');
    fillForm('en', { title: TITLE.swedish, description: 'Det här är svenska.' });

    submitForm().its('response.statusCode').should('eq', 422);
    cy.dataCy('user-recipe-form-unsupported-language').should('be.visible').and('have.text', t('en', 'userRecipes.errors.unsupportedLanguage', { language: 'Swedish' }));
    cy.location('pathname').should('eq', '/en/my-recipes/new');
    cy.dataCy('user-recipe-form-title').should('have.value', TITLE.swedish);
    cy.dataCy('user-recipe-form-description').should('have.value', 'Det här är svenska.');
    cy.dataCy('user-recipe-form-ingredient-1-product').should('have.text', PRODUCTS.salmon.en);
    cy.dataCy('user-recipe-form-ingredient-2-product').should('have.text', PRODUCTS.rice.en);
    cy.dataCy('user-recipe-form-step-2').should('have.value', 'Cook gently for half an hour.');
    cy.dataCy('user-recipe-form-toast').should('not.exist');

    cy.dataCy('user-recipe-form-cancel').click();
    // The typed form is unsaved changes: leaving asks first.
    cy.dataCy('unsaved-confirm').click();
    cy.location('pathname').should('eq', '/en/my-recipes');
    cy.dataCy('my-recipes-list').should('be.visible');
    cy.contains('[data-cy="my-recipes-card"]', SWEDISH).should('not.exist');
  });

  it('8b. a language the AI cannot name ("xx") gets the generic unsupported-language message', () => {
    cy.dataCy('my-recipes-add').click();
    fillForm('en', { title: TITLE.unknown });

    submitForm().its('response.statusCode').should('eq', 422);
    cy.dataCy('user-recipe-form-unsupported-language').should('have.text', t('en', 'userRecipes.errors.unsupportedLanguageUnknown'));
    cy.dataCy('user-recipe-form-title').should('have.value', TITLE.unknown);

    cy.dataCy('user-recipe-form-cancel').click();
    cy.dataCy('unsaved-confirm').click();
    cy.dataCy('my-recipes-list').should('be.visible');
    cy.contains('[data-cy="my-recipes-card"]', UNKNOWN).should('not.exist');
  });

  it('8c. a Bulgarian recipe typed in the English UI is kept in Bulgarian, asked to be Public, with EN and FI translations', () => {
    cy.dataCy('my-recipes-add').click();
    cy.dataCy('user-recipe-form-writing-in').should('contain.text', t('en', 'language.en'));
    fillForm('en', { title: TITLE.delta, visibility: 'public' });

    submitForm().its('response.statusCode').should('eq', 201);
    cy.dataCy('user-recipe-form-toast').should('contain.text', t('en', 'userRecipes.toast.submitted'));
    expectCardStatus(DELTA, 'en', 'pending');
    cardOf(DELTA).find('[data-cy="my-recipes-meta"]').should('contain.text', 'BG').and('contain.text', 'EN').and('contain.text', 'FI');
    cardOf(DELTA).find('[data-cy="my-recipes-translation-missing"]').should('not.exist');
  });

  it('8d. the edit form of that recipe says it is written in Bulgarian, not in the UI language, and keeps Public', () => {
    cardOf(DELTA).find('[data-cy="my-recipes-edit"]').click();

    cy.dataCy('user-recipe-form-writing-in').should('have.text', t('en', 'userRecipes.form.writingIn', { language: t('en', 'language.bg') }));
    cy.dataCy('user-recipe-form-title').should('have.value', TITLE.delta);
    cy.dataCy('user-recipe-form-visibility-public').should('be.checked');
    cy.dataCy('user-recipe-form-cancel').click();
    cy.dataCy('my-recipes-list').should('be.visible');
  });

  it('3. a pending recipe is not public: guests get 404, and the daily usage counts the attempts', () => {
    tokenFor(E2E_USER).then((token) => {
      listMine(token).then((list) => {
        // Submit Alpha, edit Alpha, Beta, Charlie, Swedish, unknown, Delta: 7 counted actions.
        expect(list.submissionsLast24Hours, 'counted actions').to.equal(7);
        expect(list.dailyLimit, 'daily limit').to.equal(10);
        [ALPHA, CHARLIE, DELTA].forEach((word) => {
          const recipe = list.items.find((item) => item.title.includes(word));
          expect(recipe, `recipe ${word}`).to.exist;
          expect(recipe?.status).to.equal('pending');
          expect(recipe?.inKitchen, `${word} is not in My Kitchen while pending`).to.equal(false);
          cy.request({ url: `/api/v1/recipes/${recipe?.slug ?? ''}`, failOnStatusCode: false }).its('status').should('eq', 404);
        });
      });
    });
    cy.dataCy('my-recipes-usage').should('have.text', t('en', 'userRecipes.usage', { used: 7, limit: 10 }));
  });

  it('log out ends the user session', () => {
    cy.dataCy('header-logout').click();
    cy.dataCy('header-login').should('be.visible');
  });

  // ---------------------------------------------------------------- phase 2: the admin reads the queue

  it('4. the admin signs in with the authenticator code and opens the "User recipes" tab with its count', () => {
    signInAsAdminThroughForm('en');
    cy.dataCy('header-nav-admin').click();
    cy.dataCy('admin-queue').should('be.visible');
    cy.dataCy('admin-queue-tab-draft').should('be.visible');
    cy.dataCy('admin-queue-tab-reviewed').should('be.visible');

    cy.dataCy('admin-queue-tab-submissions').click();
    cy.dataCy('admin-submissions-list').should('be.visible');
    submissionsTabCount().then((count) => {
      queueAtStart = count;
      expect(count, 'pending user recipes').to.be.at.least(3);
      cy.dataCy('admin-submissions-row').should('have.length', count);
    });
  });

  it('4b. the list shows the author, the kind, the languages and the missing translation; refused and deleted recipes are not in it', () => {
    rowOf(ALPHA).find('[data-cy="admin-submissions-row-author"]').should('not.be.empty');
    rowOf(ALPHA).find('[data-cy="admin-submissions-row-date"]').should('not.be.empty');
    rowOf(ALPHA).find('[data-cy="admin-submissions-row-kind"]').should('have.text', t('en', 'admin.submissions.kindNew'));
    ['bg', 'en', 'fi'].forEach((code) => {
      rowOf(ALPHA).find(`[data-cy="admin-submissions-row-lang-${code}"]`).should('exist');
    });
    rowOf(ALPHA).find('[data-cy="admin-submissions-row-translation-missing"]').should('not.exist');
    rowOf(DELTA).find('[data-cy="admin-submissions-row-meta"]').should('contain.text', t('en', 'admin.submissions.writtenIn', { language: t('en', 'language.bg') }));
    rowOf(DELTA).find('[data-cy="admin-submissions-row-kind"]').should('have.text', t('en', 'admin.submissions.kindNew'));

    rowOf(CHARLIE).find('[data-cy="admin-submissions-row-translation-missing"]').should('have.text', t('en', 'admin.submissions.translationMissing'));
    rowOf(CHARLIE).find('[data-cy="admin-submissions-row-lang-bg"]').should('exist');
    rowOf(CHARLIE).find('[data-cy="admin-submissions-row-lang-en"]').should('not.exist');

    cy.contains('[data-cy="admin-submissions-row"]', BETA).should('not.exist');
    cy.contains('[data-cy="admin-submissions-row"]', SWEDISH).should('not.exist');
    cy.contains('[data-cy="admin-submissions-row"]', UNKNOWN).should('not.exist');
  });

  it('4c. the detail page shows the recipe in all three languages with the fake translations and the asked visibility', () => {
    openSubmission(ALPHA);

    cy.dataCy('admin-submission-title').should('contain.text', ALPHA);
    cy.dataCy('admin-submission-status').should('have.text', t('en', 'admin.recipes.visibilityValue.pending'));
    cy.dataCy('admin-submission-requested-visibility').should('contain.text', t('en', 'admin.recipes.visibilityValue.private'));
    cy.dataCy('admin-submission-translation-missing').should('not.exist');
    cy.dataCy('admin-submission-approve').should('be.enabled');

    cy.dataCy('admin-submission-bg-title').should('have.text', TITLE.alphaEdited);
    cy.dataCy('admin-submission-bg-status').should('have.text', t('en', 'admin.status.source'));
    cy.dataCy('admin-submission-en-title').should('have.text', `[en] ${TITLE.alphaEdited}`);
    cy.dataCy('admin-submission-fi-title').should('have.text', `[fi] ${TITLE.alphaEdited}`);
    cy.dataCy('admin-submission-en-status').should('have.text', t('en', 'admin.status.machine'));
    cy.dataCy('admin-submission-en-description').should('contain.text', '[en] ');
    cy.dataCy('admin-submission-fi-description').should('contain.text', '[fi] ');
    cy.dataCy('admin-submission-en-step').should('have.length', 2).first().should('contain.text', '[en] Clean and cut everything.');
    cy.dataCy('admin-submission-fi-step').first().should('contain.text', '[fi] ');
    cy.dataCy('admin-submission-bg-step').first().should('have.text', 'Clean and cut everything.');
    cy.dataCy('admin-submission-bg-ingredient').first().should('contain.text', PRODUCTS.salmon.bg);
    cy.dataCy('admin-submission-en-ingredient').first().should('contain.text', PRODUCTS.salmon.en);
    cy.dataCy('admin-submission-fi-ingredient').first().should('contain.text', PRODUCTS.salmon.fi);
    cy.dataCy('admin-submission-en-ingredient').last().should('contain.text', '[en] long grain');
    cy.dataCy('admin-submission-decline-visibility').should('not.exist');
  });

  it('5a. rejecting needs a note: the dialog refuses an empty one, Cancel changes nothing', () => {
    cy.dataCy('admin-submission-reject').click();
    cy.dataCy('admin-submission-reject-dialog').should('be.visible');
    cy.dataCy('admin-submission-reject-confirm').click();
    cy.dataCy('admin-submission-note-error').should('have.text', t('en', 'admin.submissions.noteRequired'));
    cy.dataCy('admin-submission-reject-cancel').click();
    cy.dataCy('admin-submission-reject-dialog').should('not.be.visible');
    cy.dataCy('admin-submission-status').should('have.text', t('en', 'admin.recipes.visibilityValue.pending'));
  });

  it('5b. the admin rejects Alpha with a note: it leaves the queue', () => {
    cy.dataCy('admin-submission-reject').click();
    cy.dataCy('admin-submission-note').type(REJECTION_NOTE, { delay: 0 });
    cy.dataCy('admin-submission-reject-confirm').click();

    cy.dataCy('admin-submission-toast').should('contain.text', t('en', 'admin.submissions.rejected'));
    cy.location('search').should('contain', 'status=submissions');
    cy.dataCy('admin-submissions-list').should('be.visible');
    cy.contains('[data-cy="admin-submissions-row"]', ALPHA).should('not.exist');
    expectSubmissionsTabCount(queueAtStart - 1);
  });

  it('7b. a recipe whose translation is missing cannot be approved, and a retry that fails again says so', () => {
    cy.intercept({ method: 'GET', url: '**/api/v1/admin/recipes/*' }).as('adminRecipe');
    openSubmission(CHARLIE);

    cy.dataCy('admin-submission-translation-missing').should('have.text', t('en', 'admin.submissions.translationMissing'));
    cy.dataCy('admin-submission-approve').should('be.disabled');
    cy.dataCy('admin-submission-approve-blocked').should('have.text', t('en', 'admin.submissions.approveBlocked'));
    cy.dataCy('admin-submission-reject').should('be.enabled');
    cy.dataCy('admin-submission-en-empty').should('be.visible');
    cy.dataCy('admin-submission-fi-empty').should('be.visible');
    cy.dataCy('admin-submission-bg-title').should('have.text', TITLE.charlieBroken);

    // Keep the admin's token and the recipe version for the API checks of phase 6 (no second login needed).
    cy.wait('@adminRecipe').then((interception) => {
      adminToken = String(interception.request.headers.authorization ?? '').replace(/^Bearer /i, '');
      expect(adminToken, 'admin access token').to.not.equal('');
    });
    cy.location('pathname').then((path) => {
      charlieId = path.split('/').pop() ?? '';
    });

    cy.dataCy('admin-submission-retry').click();
    cy.dataCy('admin-submission-message').should('contain.text', t('en', 'userRecipes.errors.translationFailed'));
    cy.dataCy('admin-submission-approve').should('be.disabled');
    cy.dataCy('admin-submission-en-empty').should('be.visible');
  });

  it('7c. the admin API agrees: approving Charlie is a 409, no version is a 428, a stale version a 412', () => {
    cy.request({ url: `/api/v1/admin/recipes/${charlieId}`, headers: bearer(adminToken) }).then((response) => {
      const etag = (response.body as { etag: string }).etag;
      cy.request({ method: 'POST', url: `${ADMIN_SUBMISSIONS}/${charlieId}/approve`, headers: bearer(adminToken), failOnStatusCode: false }).then((res) => {
        expectProblem(res, 428, 'precondition-required');
      });
      cy.request({ method: 'POST', url: `${ADMIN_SUBMISSIONS}/${charlieId}/approve`, headers: { ...bearer(adminToken), 'If-Match': etag }, failOnStatusCode: false }).then((res) => {
        const problem = expectProblem(res, 409);
        expect(problem.code, 'conflict code').to.equal('translation-missing');
      });
      cy.request({ method: 'POST', url: `${ADMIN_SUBMISSIONS}/${charlieId}/approve`, headers: { ...bearer(adminToken), 'If-Match': '"stale-version"' }, failOnStatusCode: false }).then((res) => {
        expectProblem(res, 412, 'precondition-failed');
      });
    });
  });

  it('6a. the admin approves Delta (written in Bulgarian, asked to be Public): it leaves the queue and is Public', () => {
    cy.dataCy('admin-submission-back').click();
    cy.dataCy('admin-submissions-list').should('be.visible');
    openSubmission(DELTA);

    cy.dataCy('admin-submission-bg-title').should('have.text', TITLE.delta);
    cy.dataCy('admin-submission-en-title').should('have.text', `[en] ${TITLE.delta}`);
    cy.dataCy('admin-submission-requested-visibility').should('contain.text', t('en', 'admin.recipes.visibilityValue.public'));
    cy.dataCy('admin-submission-approve').should('be.enabled').click();

    cy.dataCy('admin-submission-toast').should('contain.text', t('en', 'admin.submissions.approved'));
    cy.dataCy('admin-submissions-list').should('be.visible');
    cy.contains('[data-cy="admin-submissions-row"]', DELTA).should('not.exist');
    expectSubmissionsTabCount(queueAtStart - 2);
  });

  it('log out ends the admin session', () => {
    cy.dataCy('header-logout').click();
    cy.dataCy('admin').should('not.exist');
  });

  // ---------------------------------------------------------------- phase 3: the user sees the decisions

  it('5c. the user sees Alpha Rejected with the reviewer\'s note, and Delta Public in My Kitchen with Edit and Delete gone', () => {
    signInThroughForm('en');
    openMyRecipes();

    expectCardStatus(ALPHA, 'en', 'rejected');
    cardOf(ALPHA).find('[data-cy="my-recipes-note"]').should('have.text', REJECTION_NOTE);
    cardOf(ALPHA).find('[data-cy="my-recipes-pending-hint"]').should('not.exist');
    cardOf(ALPHA).find('[data-cy="my-recipes-edit"]').should('be.visible');
    cardOf(ALPHA).find('[data-cy="my-recipes-delete"]').should('be.visible');
    cardOf(ALPHA).find('[data-cy="my-recipes-print"]').should('not.exist');

    expectCardStatus(DELTA, 'en', 'public');
    cardOf(DELTA).find('[data-cy="my-recipes-edit"]').should('not.exist');
    cardOf(DELTA).find('[data-cy="my-recipes-delete"]').should('not.exist');
    cardOf(DELTA).find('[data-cy="my-recipes-note-box"]').should('not.exist');
    cardOf(DELTA).find('[data-cy="my-recipes-in-kitchen"]').should('be.visible');
    cardOf(DELTA).find('[data-cy="my-recipes-add-kitchen"]').should('not.exist');

    expectCardStatus(CHARLIE, 'en', 'pending');
  });

  it('6b. a public recipe opens at /en/recipes/<slug> with its byline and its Machine translation; Print is offered', () => {
    cardOf(DELTA).find('a[data-cy="my-recipes-title"]').should('have.attr', 'href').and('match', /^\/en\/recipes\/.+/);
    cardOf(DELTA).find('a[data-cy="my-recipes-title"]').click();

    cy.location('pathname').should('match', /^\/en\/recipes\/.+/);
    cy.location('pathname').then((path) => {
      deltaSlug = path.split('/').pop() ?? '';
    });
    cy.dataCy('recipe-page').should('be.visible');
    cy.dataCy('recipe-title').should('have.text', `[en] ${TITLE.delta}`);
    cy.dataCy('recipe-author').should('have.text', t('en', 'recipe.author', { name: AUTHOR_NAME }));
    cy.dataCy('recipe-ingredient-name').first().should('have.text', PRODUCTS.salmon.en);
    cy.dataCy('recipe-print').should('be.visible');
    cy.go('back');
    cy.dataCy('my-recipes-list').should('be.visible');
  });

  it('6c. Print on an approved recipe (?print=1 from My recipes) calls window.print once', () => {
    cy.visit(`/en/recipes/${deltaSlug}?print=1`, {
      onBeforeLoad(win) {
        cy.stub(win, 'print').as('windowPrint');
      },
    });
    cy.dataCy('recipe-page').should('be.visible');
    cy.get('@windowPrint').should('have.been.calledOnce');
  });

  it('6c2. My recipes offers Print on the approved recipe only, not on the pending one', () => {
    openMyRecipes();
    cardOf(CHARLIE).find('[data-cy="my-recipes-print"]').should('not.exist');
    cardOf(DELTA).find('[data-cy="my-recipes-print"]').should('be.visible');
  });

  it('7d. Retry on Charlie fails again while the title still has the marker, and says to try later', () => {
    cardOf(CHARLIE).find('[data-cy="my-recipes-retry"]').click();

    cy.dataCy('my-recipes-message').should('have.text', t('en', 'userRecipes.errors.translationFailed'));
    cardOf(CHARLIE).find('[data-cy="my-recipes-translation-missing"]').should('be.visible');
  });

  it('7e. editing Charlie without the marker saves it fully translated (the retry does not count, the edit does)', () => {
    cardOf(CHARLIE).find('[data-cy="my-recipes-edit"]').click();
    cy.dataCy('user-recipe-form-writing-in').should('have.text', t('en', 'userRecipes.form.writingIn', { language: t('en', 'language.bg') }));
    cy.dataCy('user-recipe-form-title').should('have.value', TITLE.charlieBroken);
    cy.dataCy('user-recipe-form-title').clear();
    cy.dataCy('user-recipe-form-title').type(TITLE.charlieFixed, { delay: 0 });
    submitForm('PUT').its('response.statusCode').should('eq', 200);

    cy.dataCy('user-recipe-form-toast').should('contain.text', t('en', 'userRecipes.toast.updated'));
    expectCardStatus(CHARLIE, 'en', 'pending');
    cardOf(CHARLIE).find('[data-cy="my-recipes-translation-missing"]').should('not.exist');
    cardOf(CHARLIE).find('[data-cy="my-recipes-meta"]').should('contain.text', 'EN').and('contain.text', 'FI');
  });

  it('5d. the user edits the rejected Alpha and sends it again: pending, the note is gone', () => {
    cardOf(ALPHA).find('[data-cy="my-recipes-edit"]').click();
    cy.dataCy('user-recipe-form-title').should('have.value', TITLE.alphaEdited);
    cy.dataCy('user-recipe-form-title').clear();
    cy.dataCy('user-recipe-form-title').type(TITLE.alphaFixed, { delay: 0 });
    submitForm('PUT').its('response.statusCode').should('eq', 200);

    cy.dataCy('user-recipe-form-toast').should('contain.text', t('en', 'userRecipes.toast.updated'));
    expectCardStatus(ALPHA, 'en', 'pending');
    cardOf(ALPHA).find('[data-cy="my-recipes-note-box"]').should('not.exist');
    cy.dataCy('my-recipes-usage').should('have.text', t('en', 'userRecipes.usage', { used: 9, limit: 10 }));
  });

  it('the My recipes page and the add form fit a 390 px phone and pass axe', () => {
    cy.dataCy('my-recipes-list').should('be.visible');
    cy.checkPageA11y();
    cy.viewport(...MOBILE);
    cy.dataCy('my-recipes-list').should('be.visible');
    expectNoSideScroll(MOBILE[0]);
    cy.checkPageA11y();

    cy.dataCy('my-recipes-add').click();
    cy.dataCy('user-recipe-form').should('be.visible');
    expectNoSideScroll(MOBILE[0]);
    cy.checkPageA11y();
    cy.dataCy('user-recipe-form-cancel').click();

    cy.viewport(...DESKTOP);
    cy.dataCy('header-logout').click();
    cy.dataCy('header-login').should('be.visible');
  });

  // ---------------------------------------------------------------- phase 4: the admin approves the rest

  it('the admin returns: Alpha is back in the queue and Charlie can be approved now', () => {
    signInAsAdminThroughForm('en');
    openSubmissionsTab();

    rowOf(ALPHA).should('be.visible');
    rowOf(CHARLIE).find('[data-cy="admin-submissions-row-translation-missing"]').should('not.exist');
    rowOf(CHARLIE).find('[data-cy="admin-submissions-row-lang-en"]').should('exist');
    cy.contains('[data-cy="admin-submissions-row"]', DELTA).should('not.exist');
    expectSubmissionsTabCount(queueAtStart - 1);
  });

  it('the admin screens for user recipes fit a 390 px phone and pass axe', () => {
    cy.dataCy('admin-submissions-list').should('be.visible');
    cy.checkPageA11y();
    cy.viewport(...MOBILE);
    expectNoSideScroll(MOBILE[0]);
    cy.checkPageA11y();

    openSubmission(ALPHA);
    cy.dataCy('admin-submission-en').should('be.visible');
    expectNoSideScroll(MOBILE[0]);
    cy.checkPageA11y();

    cy.dataCy('admin-submission-reject').click();
    cy.dataCy('admin-submission-reject-dialog').should('be.visible');
    cy.checkPageA11y();
    cy.dataCy('admin-submission-reject-cancel').click();

    cy.viewport(...DESKTOP);
    cy.checkPageA11y();
  });

  it('the admin approves Charlie, then Alpha (Private as the author asked): the queue loses both and the count follows', () => {
    // The admin session of this phase is new: keep the token of this session for the API checks of phase 6.
    cy.intercept({ method: 'GET', url: '**/api/v1/admin/recipes/*' }).as('adminRecipe');
    cy.dataCy('admin-submission-back').click();
    openSubmission(CHARLIE);
    cy.wait('@adminRecipe').then((interception) => {
      adminToken = String(interception.request.headers.authorization ?? '').replace(/^Bearer /i, '');
      expect(adminToken, 'admin access token').to.not.equal('');
    });
    cy.dataCy('admin-submission-translation-missing').should('not.exist');
    cy.dataCy('admin-submission-en-title').should('have.text', `[en] ${TITLE.charlieFixed}`);
    cy.dataCy('admin-submission-approve').should('be.enabled').click();
    cy.contains('[data-cy="admin-submissions-row"]', CHARLIE).should('not.exist');

    // The approval toast is checked last: a wrong toast must not stop the story before Alpha is approved.
    openSubmission(ALPHA);
    cy.dataCy('admin-submission-en-title').should('have.text', `[en] ${TITLE.alphaFixed}`);
    cy.dataCy('admin-submission-requested-visibility').should('contain.text', t('en', 'admin.recipes.visibilityValue.private'));
    cy.dataCy('admin-submission-approve').click();
    cy.contains('[data-cy="admin-submissions-row"]', ALPHA).should('not.exist');
    expectSubmissionsTabCount(queueAtStart - 3);
    cy.dataCy('admin-submission-toast').should('contain.text', t('en', 'admin.submissions.approved'));
  });

  it('an approved submission opened again cannot be decided twice (409 recipe-not-pending through the API)', () => {
    cy.request({ url: `/api/v1/admin/recipes/${charlieId}`, headers: bearer(adminToken) }).then((response) => {
      const etag = (response.body as { etag: string }).etag;
      cy.request({ method: 'POST', url: `${ADMIN_SUBMISSIONS}/${charlieId}/approve`, headers: { ...bearer(adminToken), 'If-Match': etag }, failOnStatusCode: false }).then((res) => {
        const problem = expectProblem(res, 409);
        expect(problem.code, 'conflict code').to.equal('recipe-not-pending');
      });
      cy.request({
        method: 'POST',
        url: `${ADMIN_SUBMISSIONS}/${charlieId}/reject`,
        headers: { ...bearer(adminToken), 'If-Match': etag },
        body: { note: 'too late' },
        failOnStatusCode: false,
      }).then((res) => {
        const problem = expectProblem(res, 409);
        expect(problem.code, 'conflict code').to.equal('recipe-not-pending');
      });
    });
    cy.dataCy('header-logout').click();
    cy.dataCy('admin').should('not.exist');
  });

  // ---------------------------------------------------------------- phase 4b: the user's private recipe

  it('the user sees Alpha Private, in My Kitchen (added on approval), with Print and Make public', () => {
    signInThroughForm('en');
    openMyRecipes();

    expectCardStatus(ALPHA, 'en', 'private');
    cardOf(ALPHA).find('[data-cy="my-recipes-in-kitchen"]').should('be.visible');
    cardOf(ALPHA).find('[data-cy="my-recipes-add-kitchen"]').should('not.exist');
    cardOf(ALPHA).find('[data-cy="my-recipes-print"]').should('be.visible');
    cardOf(ALPHA).find('[data-cy="my-recipes-request-visibility"]').should('have.text', t('en', 'userRecipes.card.makePublic'));
    cardOf(ALPHA).find('a[data-cy="my-recipes-title"]').should('have.attr', 'href').and('match', /^\/en\/recipes\/.+/);
    cardOf(ALPHA).find('a[data-cy="my-recipes-title"]').invoke('attr', 'href').then((href) => {
      alphaSlug = String(href).split('/').pop() ?? '';
    });
    cy.dataCy('my-recipes-usage').should('have.text', t('en', 'userRecipes.usage', { used: 9, limit: 10 }));
  });

  it('the author opens the private recipe with the Private tag and can save and print it', () => {
    cy.visit(`/en/recipes/${alphaSlug}`);
    cy.dataCy('recipe-page').should('be.visible');
    cy.dataCy('recipe-tag-private').should('have.text', t('en', 'recipe.privateTag'));
    cy.dataCy('recipe-save').should('be.visible');
    cy.dataCy('recipe-print').should('be.visible');
  });

  it('a private recipe is not in search and the API answers 404 to a guest and to another user, 200 to its author', () => {
    tokenFor(E2E_USER).then((owner) => {
      findMine(owner, ALPHA).then((alpha) => {
        alphaId = alpha.id;
        expect(alpha.slug, 'slug of Alpha').to.equal(alphaSlug);
        cy.request({ url: `/api/v1/recipes/${alpha.slug}`, headers: bearer(owner) }).its('status').should('eq', 200);
        cy.request({ url: `/api/v1/recipes/${alpha.slug}`, failOnStatusCode: false }).its('status').should('eq', 404);
        tokenFor(E2E_USER_TWO).then((other) => {
          cy.request({ url: `/api/v1/recipes/${alpha.slug}`, headers: bearer(other), failOnStatusCode: false }).its('status').should('eq', 404);
        });
        // The catalogue search is for signed-in users (401 for guests): ask as the owner, who must still not find it.
        cy.request({ url: '/api/v1/recipes/search', qs: { q: ALPHA, lang: 'en' }, headers: bearer(owner) }).then((response) => {
          expect(response.status).to.equal(200);
          const titles = (response.body as { items: { slug: string }[] }).items.map((item) => item.slug);
          expect(titles, 'search results').to.not.include(alpha.slug);
        });
      });
    });
  });

  it('the dashboard lists Alpha with "My recipe"; removing it keeps it in My Recipes, and Add to My Kitchen brings it back', () => {
    cy.dataCy('header-nav-dashboard').click();
    dashboardItemOf(ALPHA).find('[data-cy="dashboard-recipe-mine"]').should('have.text', t('en', 'dashboard.mineTag'));
    dashboardItemOf(ALPHA).find('[data-cy="dashboard-recipe-remove"]').click();
    cy.dataCy('dashboard-removed-toast').should('contain.text', t('en', 'dashboard.removedOwn'));
    cy.contains('[data-cy="dashboard-recipe"]', ALPHA).should('not.exist');

    openMyRecipes();
    expectCardStatus(ALPHA, 'en', 'private');
    cardOf(ALPHA).find('[data-cy="my-recipes-in-kitchen"]').should('not.exist');
    cardOf(ALPHA).find('[data-cy="my-recipes-add-kitchen"]').click();
    cy.dataCy('my-recipes-toast').should('contain.text', t('en', 'userRecipes.toast.addedToKitchen'));
    cardOf(ALPHA).find('[data-cy="my-recipes-in-kitchen"]').should('be.visible');

    cy.dataCy('header-nav-dashboard').click();
    dashboardCardOf(ALPHA).should('be.visible');
  });

  it('a second user cannot open or edit the private recipe: read, edit and delete answer 404', () => {
    // The owner's If-Match is sent on the writes: without it the API answers 428 before the ownership check, and the
    // test would not prove that another user is refused.
    tokenFor(E2E_USER).then((owner) => {
      findMine(owner, ALPHA).then((alpha) => {
        alphaId = alpha.id;
        const url = `${ME_RECIPES}/${alpha.id}`;
        tokenFor(E2E_USER_TWO).then((other) => {
          cy.request({ url, headers: bearer(other), failOnStatusCode: false }).its('status').should('eq', 404);
          productIdOf('salmon').then((salmonId) => {
            cy.request({ method: 'PUT', url, headers: { ...bearer(other), 'If-Match': alpha.etag }, body: recipeBody(salmonId, 'Stolen title'), failOnStatusCode: false })
              .its('status')
              .should('eq', 404);
          });
          cy.request({ method: 'DELETE', url, headers: { ...bearer(other), 'If-Match': alpha.etag }, failOnStatusCode: false }).its('status').should('eq', 404);
          listMine(other).then((list) => {
            expect(list.items.some((item) => item.id === alpha.id), 'Alpha in the other user\'s list').to.equal(false);
          });
        });
      });
    });
  });

  it('the private recipe is not suggested: it is absent from the featured list of a guest', () => {
    cy.request({ url: '/api/v1/recipes/featured', qs: { lang: 'en' }, failOnStatusCode: false }).then((response) => {
      expect(response.status).to.equal(200);
      expect(JSON.stringify(response.body), 'featured list').to.not.include(alphaSlug);
    });
  });

  // ---------------------------------------------------------------- phase 5: asking for Public

  it('5e. the author asks to make Alpha Public: the tag shows, no new submission is counted, the button goes away', () => {
    openMyRecipes();
    cardOf(ALPHA).find('[data-cy="my-recipes-request-visibility"]').click();
    cy.dataCy('my-recipes-visibility-dialog').should('be.visible');
    cy.dataCy('my-recipes-visibility-dialog-confirm').click();

    cy.dataCy('my-recipes-toast').should('contain.text', t('en', 'userRecipes.toast.visibilityRequested'));
    cardOf(ALPHA).find('[data-cy="my-recipes-visibility-request"]').should('have.text', t('en', 'userRecipes.card.requestedPublic'));
    cardOf(ALPHA).find('[data-cy="my-recipes-request-visibility"]').should('not.exist');
    cardOf(ALPHA).find('[data-cy="my-recipes-status"]').should('have.text', t('en', 'userRecipes.status.private'));
    cy.dataCy('my-recipes-usage').should('have.text', t('en', 'userRecipes.usage', { used: 9, limit: 10 }));
  });

  it('the admin declines the change with a note: an empty note is refused, the note is sent, My Kitchen keeps the recipe', () => {
    signInAsAdminThroughForm('en');
    openSubmissionsTab();
    // The row names the kind and the change ("Visibility change: Private → Public"): the kind is the prefix.
    rowOf(ALPHA).find('[data-cy="admin-submissions-row-kind"]').should('contain.text', t('en', 'admin.submissions.kindVisibility'));
    openSubmission(ALPHA);

    cy.dataCy('admin-submission-visibility-request').should('be.visible');
    cy.dataCy('admin-submission-decline-visibility').click();
    cy.dataCy('admin-submission-decline-dialog').should('be.visible');
    cy.dataCy('admin-submission-decline-confirm').click();
    cy.dataCy('admin-submission-decline-note-error').should('have.text', t('en', 'admin.submissions.noteRequired'));
    cy.dataCy('admin-submission-decline-note').type(DECLINE_NOTE, { delay: 0 });
    cy.dataCy('admin-submission-decline-confirm').click();

    cy.dataCy('admin-submission-toast').should('contain.text', t('en', 'admin.submissions.declined'));
    cy.contains('[data-cy="admin-submissions-row"]', ALPHA).should('not.exist');
  });

  it('the user sees the note on the private recipe, the request is closed, and the recipe is still in My Kitchen', () => {
    cy.dataCy('header-logout').click();
    cy.dataCy('header-login').should('be.visible');
    signInThroughForm('en');
    openMyRecipes();

    cardOf(ALPHA).find('[data-cy="my-recipes-visibility-request"]').should('not.exist');
    cardOf(ALPHA).find('[data-cy="my-recipes-note"]').should('have.text', DECLINE_NOTE);
    cardOf(ALPHA).find('[data-cy="my-recipes-status"]').should('have.text', t('en', 'userRecipes.status.private'));
    cardOf(ALPHA).find('[data-cy="my-recipes-in-kitchen"]').should('be.visible');
    cardOf(ALPHA).find('[data-cy="my-recipes-request-visibility"]').should('have.text', t('en', 'userRecipes.card.makePublic'));
  });

  it('5f. the author asks again; the admin approves the change: Alpha is Public with the byline, still in My Kitchen', () => {
    cardOf(ALPHA).find('[data-cy="my-recipes-request-visibility"]').click();
    cy.dataCy('my-recipes-visibility-dialog-confirm').click();
    cy.dataCy('my-recipes-toast').should('contain.text', t('en', 'userRecipes.toast.visibilityRequested'));
    cardOf(ALPHA).find('[data-cy="my-recipes-visibility-request"]').should('be.visible');
    cy.dataCy('my-recipes-usage').should('have.text', t('en', 'userRecipes.usage', { used: 9, limit: 10 }));

    cy.dataCy('header-logout').click();
    cy.dataCy('header-login').should('be.visible');
    signInAsAdminThroughForm('en');
    openSubmissionsTab();
    rowOf(ALPHA).find('[data-cy="admin-submissions-row-kind"]').should('contain.text', t('en', 'admin.submissions.kindVisibility'));
    openSubmission(ALPHA);
    cy.dataCy('admin-submission-approve').should('be.enabled').click();
    cy.dataCy('admin-submission-toast').should('contain.text', t('en', 'admin.submissions.changeApproved'));
    cy.contains('[data-cy="admin-submissions-row"]', ALPHA).should('not.exist');
    expectSubmissionsTabCount(queueAtStart - 3);
    cy.dataCy('header-logout').click();
    cy.dataCy('admin').should('not.exist');
  });

  it('6d. Alpha is Public for everyone: the byline shows, the card has no request, the API answers 200 to a guest', () => {
    signInThroughForm('en');
    openMyRecipes();
    expectCardStatus(ALPHA, 'en', 'public');
    cardOf(ALPHA).find('[data-cy="my-recipes-visibility-request"]').should('not.exist');
    cardOf(ALPHA).find('[data-cy="my-recipes-in-kitchen"]').should('be.visible');
    cardOf(ALPHA).find('[data-cy="my-recipes-request-visibility"]').should('have.text', t('en', 'userRecipes.card.makePrivate'));

    cy.visit(`/en/recipes/${alphaSlug}`);
    cy.dataCy('recipe-page').should('be.visible');
    cy.dataCy('recipe-author').should('have.text', t('en', 'recipe.author', { name: AUTHOR_NAME }));
    cy.dataCy('recipe-tag-private').should('not.exist');
    cy.request({ url: `/api/v1/recipes/${alphaSlug}` }).its('status').should('eq', 200);
  });

  it('log out after the visibility story', () => {
    cy.dataCy('header-logout').click();
    cy.dataCy('header-login').should('be.visible');
  });

  // ---------------------------------------------------------------- phase 6: guards, the limit, the 403 screen

  it('6e. a guest and an ordinary user are refused by the admin API (401, 403) and the queue count stays hidden from them', () => {
    cy.request({ url: ADMIN_SUBMISSIONS, failOnStatusCode: false }).its('status').should('eq', 401);
    cy.request({ method: 'POST', url: `${ME_RECIPES}/${charlieId}/retry-translation`, failOnStatusCode: false }).its('status').should('eq', 401);
    tokenFor(E2E_USER).then((token) => {
      cy.request({ url: ADMIN_SUBMISSIONS, headers: bearer(token), failOnStatusCode: false }).its('status').should('eq', 403);
      cy.request({ method: 'POST', url: `${ADMIN_SUBMISSIONS}/${charlieId}/approve`, headers: { ...bearer(token), 'If-Match': '"x"' }, failOnStatusCode: false })
        .its('status')
        .should('eq', 403);
      cy.request({ method: 'POST', url: `${ADMIN_SUBMISSIONS}/${charlieId}/retry-translation`, headers: bearer(token), failOnStatusCode: false })
        .its('status')
        .should('eq', 403);
    });
  });

  it('6f. another user\'s public recipe can be read but not changed: edit and delete answer 404', () => {
    tokenFor(E2E_USER).then((owner) => {
      findMine(owner, ALPHA).then((alpha) => {
        tokenFor(E2E_USER_TWO).then((other) => {
          const url = `${ME_RECIPES}/${alpha.id}`;
          productIdOf('salmon').then((salmonId) => {
            cy.request({ method: 'PUT', url, headers: { ...bearer(other), 'If-Match': alpha.etag }, body: recipeBody(salmonId, 'Stolen title'), failOnStatusCode: false })
              .its('status')
              .should('eq', 404);
            cy.request({ method: 'DELETE', url, headers: { ...bearer(other), 'If-Match': alpha.etag }, failOnStatusCode: false }).its('status').should('eq', 404);
            cy.request({ method: 'POST', url: `${url}/retry-translation`, headers: bearer(other), failOnStatusCode: false }).its('status').should('eq', 404);
          });
        });
        // The owner's recipe is untouched.
        findMine(owner, ALPHA).then((again) => {
          expect(again.title).to.contain(ALPHA);
        });
      });
    });
  });

  it('6g. an approved recipe stays: edit and delete answer 409 recipe-not-editable, and a retry too', () => {
    tokenFor(E2E_USER).then((owner) => {
      findMine(owner, ALPHA).then((alpha) => {
        const url = `${ME_RECIPES}/${alpha.id}`;
        productIdOf('salmon').then((salmonId) => {
          cy.request({ method: 'PUT', url, headers: { ...bearer(owner), 'If-Match': alpha.etag }, body: recipeBody(salmonId, 'Edited after approval'), failOnStatusCode: false }).then((res) => {
            expect(expectProblem(res, 409).code).to.equal('recipe-not-editable');
          });
        });
        cy.request({ method: 'DELETE', url, headers: { ...bearer(owner), 'If-Match': alpha.etag }, failOnStatusCode: false }).then((res) => {
          expect(expectProblem(res, 409).code).to.equal('recipe-not-editable');
        });
        cy.request({ method: 'POST', url: `${url}/retry-translation`, headers: bearer(owner), failOnStatusCode: false }).then((res) => {
          expect(expectProblem(res, 409).code).to.equal('recipe-not-editable');
        });
        // The public page shows the approved recipe, in English with the machine translation.
        cy.request({ url: `/api/v1/recipes/${alpha.slug}`, qs: { lang: 'en' } }).then((res) => {
          expect((res.body as { title: string }).title).to.equal(`[en] ${TITLE.alphaFixed}`);
        });
      });
    });
  });

  it('6h. editing needs the recipe version: no If-Match is 428 and an old one is 412 (second user, own recipe)', () => {
    tokenFor(E2E_USER_TWO).then((token) => {
      productIdOf('salmon').then((salmonId) => {
        submitRecipe(token, recipeBody(salmonId, `Own recipe ${RUN}`)).then((created) => {
          expect(created.status).to.equal(201);
          const recipe = created.body;
          const url = `${ME_RECIPES}/${recipe.id}`;
          const edited = recipeBody(salmonId, `Own recipe ${RUN} edited`);
          cy.request({ method: 'PUT', url, headers: bearer(token), body: edited, failOnStatusCode: false }).then((res) => {
            expectProblem(res, 428, 'precondition-required');
          });
          cy.request({ method: 'PUT', url, headers: { ...bearer(token), 'If-Match': recipe.etag }, body: edited }).its('status').should('eq', 200);
          // The first version is stale now.
          cy.request({ method: 'PUT', url, headers: { ...bearer(token), 'If-Match': recipe.etag }, body: edited, failOnStatusCode: false }).then((res) => {
            expectProblem(res, 412, 'precondition-failed');
          });
          cy.request({ method: 'DELETE', url, headers: { ...bearer(token), 'If-Match': recipe.etag }, failOnStatusCode: false }).then((res) => {
            expectProblem(res, 412, 'precondition-failed');
          });
        });
      });
    });
  });

  it('6i. the daily limit: the first request over it is a 429 with the limit, and My recipes shows the usage', () => {
    tokenFor(E2E_USER_TWO).then((token) => {
      productIdOf('salmon').then((salmonId) => {
        listMine(token).then((before) => {
          const limit = before.dailyLimit;
          expect(limit, 'the default daily limit').to.equal(10);
          const left = limit - before.submissionsLast24Hours;
          expect(left, 'submissions left for the second user').to.be.greaterThan(0);

          const sendUntilRefused = (sent: number): Cypress.Chainable<number> =>
            submitRecipe(token, recipeBody(salmonId, `Burn ${RUN} ${sent}`)).then((res) => {
              if (res.status === 201) {
                expect(sent, 'submissions accepted over the limit').to.be.lessThan(left);
                return sendUntilRefused(sent + 1);
              }
              const problem = expectProblem(res, 429, 'user-recipe-limit');
              expect(problem.limit, 'limit in the problem').to.equal(limit);
              return cy.wrap(sent);
            });
          sendUntilRefused(0).should('eq', left);
          listMine(token).then((after) => {
            expect(after.submissionsLast24Hours).to.equal(limit);
          });
        });
      });
    });
  });

  it('6j. in the form the author gets the limit message and keeps the typed values', () => {
    // The API logins above left a refresh cookie behind; start from a clean browser so the login form shows.
    cy.clearCookies();
    signInThroughForm('en', E2E_USER_TWO);
    openMyRecipes();
    cy.dataCy('my-recipes-usage').should('have.text', t('en', 'userRecipes.usage', { used: 10, limit: 10 }));
    cy.dataCy('my-recipes-add').click();
    fillForm('en', { title: `One too many ${RUN}` });

    submitForm().its('response.statusCode').should('eq', 429);
    cy.dataCy('user-recipe-form-limit').should('have.text', t('en', 'userRecipes.errors.limit', { limit: 10 }));
    cy.dataCy('user-recipe-form-title').should('have.value', `One too many ${RUN}`);
    cy.location('pathname').should('eq', '/en/my-recipes/new');
  });

  it('6k. clean-up: the second user\'s pending test recipes are deleted (a delete does not count), so the queue is not left full', () => {
    cy.dataCy('header-logout').click();
    cy.dataCy('header-login').should('be.visible');
    tokenFor(E2E_USER_TWO).then((token) => {
      listMine(token).then((list) => {
        list.items
          .filter((item) => item.canEdit)
          .forEach((item) => {
            cy.request({ method: 'DELETE', url: `${ME_RECIPES}/${item.id}`, headers: bearer(token) }).its('status').should('eq', 204);
          });
      });
      listMine(token).then((list) => {
        // Only the pending and rejected ones can be deleted; an approved recipe another spec left behind stays.
        expect(list.items.filter((item) => item.canEdit), 'editable recipes left for the second user').to.have.length(0);
        expect(list.submissionsLast24Hours, 'the usage stays after deletes').to.equal(list.dailyLimit);
      });
    });
  });

  it('6l. a signed-in non-admin opening a submission in the admin area gets the forbidden screen', () => {
    expect(alphaId, 'a recipe id from the guard tests').to.not.equal('');
    cy.clearCookies();
    cy.visit(`/en/admin/review/submissions/${alphaId}`);
    cy.location('pathname').should('eq', '/en/login');
    enterCredentials(E2E_USER.email, E2E_USER.password);

    cy.dataCy('admin-forbidden').should('be.visible');
    cy.dataCy('admin-submission').should('not.exist');
    cy.dataCy('admin-submission-approve').should('not.exist');
    cy.checkPageA11y();
  });
});
