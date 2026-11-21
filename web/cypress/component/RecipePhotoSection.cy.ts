/// <reference types="cypress" />
// features/admin, RecipePhotoSection (the photo block of the admin recipe edit page): the placeholder or the current photo
// with its source tag and credit, the picker (type and size are checked in the browser), the credit rules (a bad credit
// stops the request), the multipart upload with If-Match (creditUrl is never sent without a credit), what the page shows
// after a save, the remove dialog (Cancel sends nothing, Confirm sends DELETE) and the error messages. The network is stubbed
// with cy.intercept; the section never reaches a server.
import { createElement, useState } from 'react';
import type { AdminRecipeResponse } from '../../src/api/generated/model/adminRecipeResponse';
import { RecipePhotoSection } from '../../src/features/admin/RecipePhotoSection';
import {
  ETAG_AFTER,
  ETAG_BEFORE,
  PHOTO_ADMIN_PATH,
  chosenPng,
  multipartText,
  photoRecipe,
  stockPhotoRecipe,
  uploadedPhotoRecipe,
} from '../support/adminRecipePhoto';
import { problemResponse } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountApp } from '../support/mountApp';
import { stubPhotoLoads } from '../support/recipePhotos';

/** Holds the recipe like the edit page does: the section reports a saved recipe and the page passes it back down. */
function Harness({ initial, onSaved }: { initial: AdminRecipeResponse; onSaved: (saved: AdminRecipeResponse) => void }) {
  const [recipe, setRecipe] = useState(initial);
  return createElement(RecipePhotoSection, {
    recipe,
    onSaved: (saved: AdminRecipeResponse) => {
      onSaved(saved);
      setRecipe(saved);
    },
  });
}

function mountSection(recipe: AdminRecipeResponse = photoRecipe(), lang: Lang = 'en') {
  stubPhotoLoads('photo');
  const onSaved = cy.stub().as('onSaved');
  return mountApp(lang, createElement(Harness, { initial: recipe, onSaved }));
}

const chooseFile = (file = chosenPng()) => dc('admin-photo-picker').selectFile(file, { force: true });

describe('RecipePhotoSection: what it shows', () => {
  it('a recipe without a photo shows the placeholder, no source tag and no Remove; Upload says "Upload photo" and is disabled', () => {
    mountSection();

    dc('admin-photo').should('be.visible');
    dc('admin-photo-placeholder').should('be.visible');
    dc('admin-photo-current').should('not.exist');
    dc('admin-photo-source').should('not.exist');
    dc('admin-photo-credit-shown').should('not.exist');
    dc('admin-photo-remove').should('not.exist');
    cy.contains(t('en', 'admin.photo.none')).should('be.visible');
    dc('admin-photo-upload').should('contain.text', t('en', 'admin.photo.upload')).and('be.disabled');
  });

  it('a stock photo shows the picture, the "Stock photo" tag and its credit as a safe link; the button says "Replace photo"', () => {
    mountSection(stockPhotoRecipe());

    dc('admin-photo-current').should('be.visible').and('have.attr', 'src').and('contain', '/api/v1/media/recipes/');
    dc('admin-photo-placeholder').should('not.exist');
    dc('admin-photo-source').should('have.text', t('en', 'admin.photo.sourceStock'));
    dc('admin-photo-credit-shown')
      .find('a')
      .should('have.attr', 'href', 'https://www.foodiesfeed.com/free-food-photo/pizza')
      .and('have.attr', 'rel', 'noopener noreferrer nofollow ugc')
      .and('have.attr', 'target', '_blank');
    dc('admin-photo-credit-shown').should('contain.text', t('en', 'admin.photo.creditShown', { credit: 'FoodiesFeed' }));
    dc('admin-photo-upload').should('contain.text', t('en', 'admin.photo.replace'));
    dc('admin-photo-remove').should('be.visible');
  });

  it('an uploaded photo has the "Uploaded by admin" tag, and the credit fields start with the stored values', () => {
    mountSection(uploadedPhotoRecipe());

    dc('admin-photo-source').should('have.text', t('en', 'admin.photo.sourceUploaded'));
    dc('admin-photo-credit').should('have.value', 'Ana Petrova');
    dc('admin-photo-credit-url').should('have.value', 'https://example.test/ana');
  });

  it('a credit without a link, or with an unsafe link, shows as plain text', () => {
    mountSection(uploadedPhotoRecipe({ imageCreditUrl: 'javascript:alert(1)' }));

    dc('admin-photo-credit-shown').should('contain.text', 'Ana Petrova');
    dc('admin-photo-credit-shown').find('a').should('not.exist');
  });

  it('a soft-deleted recipe cannot get a new photo: the fields, Upload and Remove are disabled', () => {
    mountSection(uploadedPhotoRecipe({ deletedAt: '2026-11-10T10:00:00Z' }));

    dc('admin-photo-picker').should('be.disabled');
    dc('admin-photo-credit').should('be.disabled');
    dc('admin-photo-upload').should('be.disabled');
    dc('admin-photo-remove').should('be.disabled');
  });
});

describe('RecipePhotoSection: choosing a file', () => {
  it('Upload stays disabled until a file is chosen; the preview and a Clear button appear, and clearing disables it again', () => {
    mountSection();
    dc('admin-photo-upload').should('be.disabled');

    chooseFile();

    dc('admin-photo-picker-preview').should('be.visible');
    dc('admin-photo-upload').should('not.be.disabled');
    dc('admin-photo-picker-remove').click();
    dc('admin-photo-picker-preview').should('not.exist');
    dc('admin-photo-upload').should('be.disabled');
  });

  it('a GIF is refused in the browser with the type message, and Upload stays disabled', () => {
    mountSection();

    chooseFile({ contents: Cypress.Buffer.from('GIF89a'), fileName: 'x.gif', mimeType: 'image/gif' });

    dc('admin-photo-picker-error').should('have.text', t('en', 'avatar.errors.type')).and('have.attr', 'role', 'alert');
    dc('admin-photo-upload').should('be.disabled');
  });

  it('a file over 5 MB is refused in the browser with the size message', () => {
    mountSection();

    chooseFile({ contents: Cypress.Buffer.alloc(5 * 1024 * 1024 + 1), fileName: 'big.png', mimeType: 'image/png' });

    dc('admin-photo-picker-error').should('have.text', t('en', 'avatar.errors.size', { max: 5 }));
    dc('admin-photo-upload').should('be.disabled');
  });

  it('a file of exactly 5 MB is accepted', () => {
    mountSection();

    chooseFile({ contents: Cypress.Buffer.alloc(5 * 1024 * 1024), fileName: 'edge.png', mimeType: 'image/png' });

    dc('admin-photo-picker-error').should('not.exist');
    dc('admin-photo-upload').should('not.be.disabled');
  });
});

describe('RecipePhotoSection: the credit rules stop the request', () => {
  beforeEach(() => {
    cy.intercept({ method: 'PUT', pathname: PHOTO_ADMIN_PATH }, { body: uploadedPhotoRecipe() }).as('upload');
  });

  [
    { name: 'a name over 50 characters', credit: 'a'.repeat(51), url: '', field: 'admin-photo-credit', message: 'admin.photo.errors.creditLong' },
    { name: 'a link without https', credit: 'Ana', url: 'http://example.test/a', field: 'admin-photo-credit-url', message: 'admin.photo.errors.creditUrlInvalid' },
    { name: 'a link that is not a URL', credit: 'Ana', url: 'not a link', field: 'admin-photo-credit-url', message: 'admin.photo.errors.creditUrlInvalid' },
    { name: 'a link over 400 characters', credit: 'Ana', url: `https://example.test/${'a'.repeat(400)}`, field: 'admin-photo-credit-url', message: 'admin.photo.errors.creditUrlLong' },
    { name: 'a link without a credit name', credit: '', url: 'https://example.test/a', field: 'admin-photo-credit-url', message: 'admin.photo.errors.creditUrlNeedsCredit' },
  ].forEach(({ name, credit, url, field, message }) => {
    it(`${name} shows the error under its field and sends nothing`, () => {
      mountSection();
      chooseFile();
      if (credit) dc('admin-photo-credit').type(credit, { delay: 0 });
      if (url) dc('admin-photo-credit-url').type(url, { delay: 0 });

      dc('admin-photo-upload').click();

      dc(`${field}-error`).should('have.text', t('en', message));
      dc(field).should('have.attr', 'aria-invalid', 'true');
      cy.get('@upload.all').should('have.length', 0);
    });
  });

  it('a credit of exactly 50 characters (after trimming) is accepted', () => {
    mountSection();
    chooseFile();
    dc('admin-photo-credit').type(`  ${'a'.repeat(50)}  `, { delay: 0 });

    dc('admin-photo-upload').click();

    cy.wait('@upload');
    dc('admin-photo-credit-error').should('not.exist');
  });
});

describe('RecipePhotoSection: uploading', () => {
  it('sends a multipart PUT with If-Match, the file, the credit and the link; then shows the new photo and the saved message', () => {
    cy.intercept({ method: 'PUT', pathname: PHOTO_ADMIN_PATH }, { body: uploadedPhotoRecipe() }).as('upload');
    mountSection();
    chooseFile(chosenPng('dish.png'));
    dc('admin-photo-credit').type('  Ana Petrova ', { delay: 0 });
    dc('admin-photo-credit-url').type('https://example.test/ana', { delay: 0 });

    dc('admin-photo-upload').click();

    cy.wait('@upload').then(({ request }) => {
      expect(request.headers['if-match'], 'If-Match').to.equal(ETAG_BEFORE);
      expect(request.headers['content-type']).to.match(/^multipart\/form-data; boundary=/);
      const text = multipartText(request.body);
      expect(text).to.contain('name="file"').and.to.contain('filename="dish.png"');
      expect(text).to.contain('name="credit"').and.to.contain('Ana Petrova');
      expect(text).to.contain('name="creditUrl"').and.to.contain('https://example.test/ana');
    });
    dc('admin-photo-message').should('have.text', t('en', 'admin.photo.uploaded')).and('have.attr', 'role', 'status');
    cy.get('@onSaved').should('have.been.calledOnce');
  });

  it('after the save: "Replace photo", the "Uploaded by admin" tag, the credit link with the safe rel, and the picker is empty', () => {
    cy.intercept({ method: 'PUT', pathname: PHOTO_ADMIN_PATH }, { body: uploadedPhotoRecipe() }).as('upload');
    mountSection();
    chooseFile();
    dc('admin-photo-credit').type('Ana Petrova', { delay: 0 });
    dc('admin-photo-credit-url').type('https://example.test/ana', { delay: 0 });

    dc('admin-photo-upload').click();

    cy.wait('@upload');
    dc('admin-photo-current').should('be.visible');
    dc('admin-photo-placeholder').should('not.exist');
    dc('admin-photo-upload').should('contain.text', t('en', 'admin.photo.replace')).and('be.disabled');
    dc('admin-photo-source').should('have.text', t('en', 'admin.photo.sourceUploaded'));
    dc('admin-photo-credit-shown')
      .find('a')
      .should('have.attr', 'href', 'https://example.test/ana')
      .and('have.attr', 'rel', 'noopener noreferrer nofollow ugc');
    dc('admin-photo-picker-preview').should('not.exist');
    dc('admin-photo-remove').should('be.visible');
  });

  it('without a credit name, creditUrl is not sent at all (and blank fields are left out)', () => {
    cy.intercept({ method: 'PUT', pathname: PHOTO_ADMIN_PATH }, { body: uploadedPhotoRecipe({ imageCredit: null, imageCreditUrl: null }) }).as('upload');
    mountSection();
    chooseFile();
    dc('admin-photo-credit').type('   ', { delay: 0 });

    dc('admin-photo-upload').click();

    cy.wait('@upload').then(({ request }) => {
      const text = multipartText(request.body);
      expect(text).to.contain('name="file"');
      expect(text).not.to.contain('name="credit"');
      expect(text).not.to.contain('name="creditUrl"');
    });
    dc('admin-photo-credit-shown').should('not.exist');
  });

  it('a credit without a link sends the credit only', () => {
    cy.intercept({ method: 'PUT', pathname: PHOTO_ADMIN_PATH }, { body: uploadedPhotoRecipe({ imageCreditUrl: null }) }).as('upload');
    mountSection();
    chooseFile();
    dc('admin-photo-credit').type('Ana', { delay: 0 });

    dc('admin-photo-upload').click();

    cy.wait('@upload').then(({ request }) => {
      const text = multipartText(request.body);
      expect(text).to.contain('name="credit"');
      expect(text).not.to.contain('name="creditUrl"');
    });
    dc('admin-photo-credit-shown').find('a').should('not.exist');
    dc('admin-photo-credit-shown').should('contain.text', 'Ana');
  });

  it('while the upload runs the whole section is locked', () => {
    cy.intercept({ method: 'PUT', pathname: PHOTO_ADMIN_PATH }, { delay: 500, body: uploadedPhotoRecipe() }).as('upload');
    mountSection();
    chooseFile();

    dc('admin-photo-upload').click();

    dc('admin-photo-picker').should('be.disabled');
    dc('admin-photo-credit').should('be.disabled');
    dc('admin-photo-credit-url').should('be.disabled');
    cy.wait('@upload');
    dc('admin-photo-credit').should('not.be.disabled');
  });

  it('a second upload sends the new If-Match the first save returned', () => {
    cy.intercept({ method: 'PUT', pathname: PHOTO_ADMIN_PATH }, { body: uploadedPhotoRecipe() }).as('upload');
    mountSection();
    chooseFile(chosenPng('one.png', 1));
    dc('admin-photo-upload').click();
    cy.wait('@upload');
    dc('admin-photo-message').should('have.text', t('en', 'admin.photo.uploaded'));

    chooseFile(chosenPng('two.png', 2));
    dc('admin-photo-upload').click();

    cy.wait('@upload').its('request.headers.if-match').should('equal', ETAG_AFTER);
  });
});

describe('RecipePhotoSection: removing', () => {
  it('Remove opens a dialog; Cancel closes it and sends nothing', () => {
    cy.intercept({ method: 'DELETE', pathname: PHOTO_ADMIN_PATH }, { body: photoRecipe() }).as('remove');
    mountSection(uploadedPhotoRecipe());

    dc('admin-photo-remove').click();
    dc('admin-photo-remove-dialog').should('be.visible');
    dc('admin-photo-remove-dialog').should('contain.text', t('en', 'admin.photo.removeBody'));
    dc('admin-photo-remove-cancel').click();

    dc('admin-photo-remove-dialog').should('not.have.attr', 'open');
    dc('admin-photo-current').should('be.visible');
    cy.get('@remove.all').should('have.length', 0);
  });

  it('Confirm sends DELETE with If-Match, then shows the placeholder, the "removed" message and no Remove button', () => {
    cy.intercept({ method: 'DELETE', pathname: PHOTO_ADMIN_PATH }, { body: photoRecipe({ etag: '"etag-removed"' }) }).as('remove');
    mountSection(uploadedPhotoRecipe());

    dc('admin-photo-remove').click();
    dc('admin-photo-remove-confirm').click();

    cy.wait('@remove').its('request.headers.if-match').should('equal', ETAG_AFTER);
    dc('admin-photo-remove-dialog').should('not.have.attr', 'open');
    dc('admin-photo-placeholder').should('be.visible');
    dc('admin-photo-current').should('not.exist');
    dc('admin-photo-source').should('not.exist');
    dc('admin-photo-remove').should('not.exist');
    dc('admin-photo-message').should('have.text', t('en', 'admin.photo.removed'));
    dc('admin-photo-upload').should('contain.text', t('en', 'admin.photo.upload'));
  });

  it('a failed removal closes the dialog and shows the error', () => {
    cy.intercept({ method: 'DELETE', pathname: PHOTO_ADMIN_PATH }, problemResponse(409, 'conflict', { code: 'recipe-has-no-photo' })).as('remove');
    mountSection(uploadedPhotoRecipe());

    dc('admin-photo-remove').click();
    dc('admin-photo-remove-confirm').click();

    cy.wait('@remove');
    dc('admin-photo-remove-dialog').should('not.have.attr', 'open');
    dc('admin-photo-message').should('have.text', t('en', 'admin.photo.errors.noPhoto')).and('have.attr', 'role', 'alert');
  });
});

describe('RecipePhotoSection: server errors', () => {
  [
    {
      name: '412 stale',
      response: problemResponse(412, 'precondition-failed'),
      message: 'admin.form.staleRedo',
    },
    {
      name: '413 image-too-large',
      response: problemResponse(413, 'payload-too-large', { code: 'image-too-large' }),
      message: 'admin.photo.errors.tooLarge',
    },
    {
      name: '415 unsupported-image',
      response: problemResponse(415, 'unsupported-media-type', { code: 'unsupported-image' }),
      message: 'admin.photo.errors.unsupported',
    },
    {
      name: '415 invalid-image',
      response: problemResponse(415, 'unsupported-media-type', { code: 'invalid-image' }),
      message: 'admin.photo.errors.unsupported',
    },
    {
      name: '429 rate limit',
      response: problemResponse(429, 'too-many-requests'),
      message: 'admin.photo.errors.rateLimit',
    },
    {
      name: '409 recipe-deleted',
      response: problemResponse(409, 'conflict', { code: 'recipe-deleted' }),
      message: 'admin.errors.recipeDeleted',
    },
    {
      name: '404 not found',
      response: problemResponse(404, 'not-found'),
      message: 'admin.errors.notFound',
    },
  ].forEach(({ name, response, message }) => {
    it(`${name} shows its own message and keeps the chosen file to try again`, () => {
      cy.intercept({ method: 'PUT', pathname: PHOTO_ADMIN_PATH }, response).as('upload');
      mountSection();
      chooseFile();

      dc('admin-photo-upload').click();

      cy.wait('@upload');
      dc('admin-photo-message').should('have.text', t('en', message)).and('have.attr', 'role', 'alert');
      dc('admin-photo-picker-preview').should('be.visible');
      dc('admin-photo-upload').should('not.be.disabled');
      cy.get('@onSaved').should('not.have.been.called');
    });
  });

  it('a failure that is not a problem answer (the network dropped) shows the network message', () => {
    cy.intercept({ method: 'PUT', pathname: PHOTO_ADMIN_PATH }, { forceNetworkError: true }).as('upload');
    mountSection();
    chooseFile();

    dc('admin-photo-upload').click();

    cy.wait('@upload');
    dc('admin-photo-message').should('have.text', t('en', 'errors.network'));
  });

  it('a new choice clears the old error message', () => {
    cy.intercept({ method: 'PUT', pathname: PHOTO_ADMIN_PATH }, problemResponse(413, 'payload-too-large', { code: 'image-too-large' })).as('upload');
    mountSection();
    chooseFile();
    dc('admin-photo-upload').click();
    cy.wait('@upload');
    dc('admin-photo-message').should('be.visible');

    chooseFile(chosenPng('other.png', 3));

    dc('admin-photo-message').should('not.exist');
  });
});

describe('RecipePhotoSection: the three languages', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: labels and the remove dialog come from the language file`, () => {
      mountSection(uploadedPhotoRecipe(), lang);

      cy.contains('h2', t(lang, 'admin.photo.title')).should('be.visible');
      dc('admin-photo-source').should('have.text', t(lang, 'admin.photo.sourceUploaded'));
      dc('admin-photo-upload').should('contain.text', t(lang, 'admin.photo.replace'));
      dc('admin-photo-credit-shown').should('contain.text', t(lang, 'admin.photo.creditShown', { credit: 'Ana Petrova' }));
      dc('admin-photo-remove').click();
      dc('admin-photo-remove-dialog').should('contain.text', t(lang, 'admin.photo.removeTitle')).and('contain.text', t(lang, 'admin.photo.removeBody'));
      dc('admin-photo-remove-confirm').should('have.text', t(lang, 'admin.photo.removeConfirm'));
    });
  });
});
