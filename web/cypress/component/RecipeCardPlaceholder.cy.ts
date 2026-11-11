/// <reference types="cypress" />
// ui/RecipeCard without a photo: the placeholder shows (with its watermark and the course chip inside it) when the card has
// no imageUrl, and after a broken image URL fires its error event. The photo variant is covered by
// src/ui/RecipeCard/RecipeCardPhoto.cy.tsx. The failing photo is a stub (cypress/support/recipePhotos.ts), so no server is
// involved.
import { createElement } from 'react';
import { RecipeCard } from '../../src/ui/RecipeCard/RecipeCard';
import { dc } from '../support/dc';
import { LANGS, t } from '../support/i18n';
import { mountApp } from '../support/mountApp';
import { PHOTO_PATH, stubPhotoFails } from '../support/recipePhotos';

const HREF = '/en/recipes/placeholder-soup';

describe('RecipeCard: the placeholder when there is no photo', () => {
  it('no imageUrl: the placeholder shows with the course chip inside it, and no photo', () => {
    mountApp('en', createElement(RecipeCard, { title: 'Soup', href: HREF, course: 'starter' }));

    dc('recipe-card-no-photo').should('be.visible').and('contain.text', t('en', 'course.starter'));
    dc('recipe-card-no-photo-course').should('have.text', t('en', 'course.starter'));
    dc('recipe-card-no-photo-watermark').should('have.text', t('en', 'photo.noPictureYet'));
    dc('recipe-card-photo').should('not.exist');
    dc('recipe-card-course').should('not.exist');
  });

  it('a null imageUrl is the same as no photo', () => {
    mountApp('en', createElement(RecipeCard, { title: 'Soup', href: HREF, course: 'side', imageUrl: null }));

    dc('recipe-card-no-photo').should('be.visible');
    dc('recipe-card-photo').should('not.exist');
  });

  it('a broken imageUrl: after its error event the placeholder replaces the photo', () => {
    stubPhotoFails();
    mountApp('en', createElement(RecipeCard, { title: 'Soup', href: HREF, course: 'dessert', imageUrl: PHOTO_PATH }));

    cy.wait('@photo');
    dc('recipe-card-no-photo').should('be.visible').and('contain.text', t('en', 'course.dessert'));
    dc('recipe-card-photo').should('not.exist');
  });

  it('the compact card shows the placeholder too, with the chip inside it', () => {
    mountApp('en', createElement(RecipeCard, { title: 'Soup', href: HREF, course: 'main', variant: 'compact' }));

    dc('recipe-card-no-photo').should('be.visible');
    dc('recipe-card-no-photo-course').should('have.text', t('en', 'course.main'));
  });

  LANGS.forEach((lang) => {
    it(`${lang}: the watermark and the chip follow the UI language`, () => {
      mountApp(lang, createElement(RecipeCard, { title: 'Soup', href: HREF, course: 'main' }));

      dc('recipe-card-no-photo-watermark').should('have.text', t(lang, 'photo.noPictureYet'));
      dc('recipe-card-no-photo-course').should('have.text', t(lang, 'course.main'));
    });
  });
});
