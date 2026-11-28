// Admin recipe photo: upload, replace and remove a recipe's photo on the admin edit page, and see it on the public page.
//
// One ordered story with `testIsolation: false` (the admin needs a TOTP code, and each code works once), on the seeded
// recipe "Potatoes with eggs and cheese". The story leaves the recipe as it found it: no photo, the original title.
//
//   1  the create page has no photo section yet: "Save the recipe first, then you can add a photo."
//   2  the admin opens the seeded recipe (no photo: the placeholder), types an unsaved title edit, uploads a generated
//      PNG with a credit and a link; the new photo shows, the title edit survives, and a later text save succeeds (no 412)
//   3  a guest opens the public recipe: the photo and the credit link are there
//   4  the admin opens it again: Remove (Cancel sends nothing, Confirm removes) goes back to the placeholder, and the
//      title is put back
import { E2E_ADMIN, POTATO_EGG_RECIPE } from '../support/e2eData';
import { t } from '../support/i18n';
import { pngPhoto } from '../support/testImages';
import { typeStable } from '../support/typeStable';

const CREDIT = 'Ana Petrova';
const CREDIT_URL = 'https://example.test/ana-petrova';
const TITLE_SUFFIX = ' (photo test)';

function enterAdminCredentials() {
  // The form re-renders when the sign-in providers arrive; typing before that can drop characters, so wait for them.
  cy.wait('@providers');
  cy.dataCy('auth-login-email').type(E2E_ADMIN.email);
  cy.dataCy('auth-login-email').should('have.value', E2E_ADMIN.email);
  cy.dataCy('auth-login-password').type(E2E_ADMIN.password);
  cy.dataCy('auth-login-submit').click();
  cy.dataCy('auth-code-step').should('be.visible');
  cy.task<string>('totp', E2E_ADMIN.totpKey).then((code) => {
    cy.dataCy('auth-code-code').type(code);
  });
  cy.dataCy('auth-code-submit').click();
}

/** Visits an admin page signed out, so the app sends the admin through the login form and back. */
function signInThenLand(path: string) {
  cy.intercept({ method: 'GET', pathname: '/api/v1/auth/providers' }).as('providers');
  cy.clearCookies();
  cy.visit(path);
  cy.location('pathname').should('eq', '/en/login');
  enterAdminCredentials();
  cy.location('pathname').should('eq', path);
}

function openSeededRecipe() {
  // Type only once the list has loaded: a re-render after the first keystroke drops the rest (seen in a loaded container run).
  cy.dataCy('admin-recipes-row').should('have.length.greaterThan', 0);
  typeStable('[data-cy="admin-recipes-filter-search"]', 'Potatoes with eggs');
  cy.location('search').should('contain', 'q=Potatoes');
  cy.contains('[data-cy="admin-recipes-row"]', POTATO_EGG_RECIPE.titles.en).find('[data-cy="admin-recipes-row-open"]').click();
  cy.dataCy('admin-form').should('be.visible');
  cy.dataCy('admin-photo').should('be.visible');
}

describe('Admin recipe photo (one story)', { testIsolation: false, retries: 0 }, () => {
  let originalTitle = '';

  it('the create page has no photo section: it says to save the recipe first', () => {
    signInThenLand('/en/admin/recipes/new');

    cy.dataCy('admin-form').should('be.visible');
    cy.dataCy('admin-photo-save-first').should('have.text', t('en', 'admin.photo.saveFirst'));
    cy.dataCy('admin-photo').should('not.exist');
    cy.dataCy('admin-form-cancel').click();
    cy.dataCy('admin-recipes').should('be.visible');
  });

  it('uploads a photo with a credit; an unsaved title edit survives and a later save succeeds', () => {
    openSeededRecipe();
    cy.dataCy('admin-photo-placeholder').should('be.visible');
    cy.dataCy('admin-photo-current').should('not.exist');
    cy.dataCy('admin-photo-upload').should('be.disabled');

    cy.dataCy('admin-form-bg-title')
      .invoke('val')
      .then((value) => {
        originalTitle = String(value);
      });
    cy.dataCy('admin-form-bg-title').type(TITLE_SUFFIX);

    cy.intercept({ method: 'PUT', pathname: '/api/v1/admin/recipes/*/photo' }).as('upload');
    cy.dataCy('admin-photo-picker').selectFile(
      { contents: Cypress.Buffer.from(pngPhoto(120, 90, 7)), fileName: 'potatoes.png', mimeType: 'image/png' },
      { force: true },
    );
    cy.dataCy('admin-photo-picker-preview').should('be.visible');
    cy.dataCy('admin-photo-credit').type(CREDIT);
    cy.dataCy('admin-photo-credit-url').type(CREDIT_URL);
    cy.dataCy('admin-photo-upload').click();

    cy.wait('@upload').its('response.statusCode').should('eq', 200);
    cy.dataCy('admin-photo-message').should('have.text', t('en', 'admin.photo.uploaded'));
    cy.dataCy('admin-photo-current').should('be.visible');
    cy.dataCy('admin-photo-placeholder').should('not.exist');
    cy.dataCy('admin-photo-source').should('have.text', t('en', 'admin.photo.sourceUploaded'));
    cy.dataCy('admin-photo-credit-shown').find('a').should('have.attr', 'href', CREDIT_URL).and('contain.text', CREDIT);
    cy.dataCy('admin-photo-upload').should('contain.text', t('en', 'admin.photo.replace'));

    // The unsaved text edit is still in the form, and saving it uses the version the upload returned (no 412).
    cy.then(() => cy.dataCy('admin-form-bg-title').should('have.value', originalTitle + TITLE_SUFFIX));
    cy.intercept({ method: 'PUT', pathname: '/api/v1/admin/recipes/*' }).as('saveRecipe');
    cy.dataCy('admin-form-save').click();
    cy.wait('@saveRecipe').its('response.statusCode').should('eq', 200);
    cy.dataCy('admin-form-message').should('have.text', t('en', 'admin.form.saved'));
    cy.dataCy('admin-photo-current').should('be.visible');
  });

  it('a guest sees the photo and the credit on the public recipe page', () => {
    cy.clearCookies();
    cy.visit(`/en/recipes/${POTATO_EGG_RECIPE.slug}`);

    cy.dataCy('recipe-photo').should('be.visible');
    cy.dataCy('recipe-photo-credit')
      .should('have.attr', 'href', CREDIT_URL)
      .and('have.attr', 'rel', 'noopener noreferrer nofollow ugc')
      .and('contain.text', CREDIT);
  });

  it('removes the photo (Cancel sends nothing) and puts the title back', () => {
    signInThenLand('/en/admin/recipes');
    openSeededRecipe();
    cy.dataCy('admin-photo-current').should('be.visible');
    cy.dataCy('admin-photo-source').should('have.text', t('en', 'admin.photo.sourceUploaded'));

    cy.intercept({ method: 'DELETE', pathname: '/api/v1/admin/recipes/*/photo' }).as('removePhoto');
    cy.dataCy('admin-photo-remove').click();
    cy.dataCy('admin-photo-remove-dialog').should('be.visible');
    cy.dataCy('admin-photo-remove-cancel').click();
    cy.dataCy('admin-photo-remove-dialog').should('not.have.attr', 'open');
    cy.get('@removePhoto.all').should('have.length', 0);
    cy.dataCy('admin-photo-current').should('be.visible');

    cy.dataCy('admin-photo-remove').click();
    cy.dataCy('admin-photo-remove-confirm').click();
    cy.wait('@removePhoto').its('response.statusCode').should('eq', 200);
    cy.dataCy('admin-photo-message').should('have.text', t('en', 'admin.photo.removed'));
    cy.dataCy('admin-photo-placeholder').should('be.visible');
    cy.dataCy('admin-photo-current').should('not.exist');
    cy.dataCy('admin-photo-remove').should('not.exist');

    // Put the seeded title back (also proves a text save works after a photo removal).
    cy.intercept({ method: 'PUT', pathname: '/api/v1/admin/recipes/*' }).as('saveRecipe');
    cy.dataCy('admin-form-bg-title').clear();
    cy.dataCy('admin-form-bg-title').type(originalTitle);
    cy.dataCy('admin-form-save').click();
    cy.wait('@saveRecipe').its('response.statusCode').should('eq', 200);
    cy.dataCy('admin-form-bg-title').should('have.value', originalTitle);
  });

  it('the public page has no photo again: the placeholder cover', () => {
    cy.clearCookies();
    cy.visit(`/en/recipes/${POTATO_EGG_RECIPE.slug}`);

    cy.dataCy('recipe-cover').should('be.visible');
    cy.dataCy('recipe-photo').should('not.exist');
  });
});

