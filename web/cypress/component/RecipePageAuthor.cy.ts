/// <reference types="cypress" />
// The recipe page of a user's own recipe (My Recipes): the private tag and the pending tag, the byline (never on a private
// recipe; shown on a public one with the author's name), Save for the author's own private recipe, no Save and no comments
// while the recipe is pending, and printing: the author may print every approved recipe of their own on a Free plan, and a
// pending recipe is not printable. `?print=1` calls window.print exactly once, after the recipe has loaded.
// The account is a Free User (USER in mountConnected: recipePrint "none"), so only the author rule can allow a print.
// The recipe is stubbed with cy.intercept; no server is involved.
import { createElement } from 'react';
import { Origin } from '../../src/api/generated/model/origin';
import type { RecipeDetailDto } from '../../src/api/generated/model/recipeDetailDto';
import { Visibility } from '../../src/api/generated/model/visibility';
import { RecipePage } from '../../src/features/recipe/RecipePage';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { mountConnected, USER } from '../support/mountConnected';
import { recipeWith } from '../support/recipeFixtures';

/** A user recipe written by the signed-in account (isMine) or by someone else; `rest` replaces any field. */
function userRecipe(visibility: Visibility, rest: Partial<RecipeDetailDto> = {}): RecipeDetailDto {
  return recipeWith([], {
    id: 'r-own',
    slug: `own-${visibility}`,
    origin: Origin.user,
    visibility,
    isMine: true,
    authorName: null,
    ...rest,
  });
}

/** Stubs window.print before the page loads, so a `?print=1` call is seen. */
function stubPrint() {
  cy.window().then((win) => {
    cy.stub(win, 'print').as('print');
  });
}

function mountRecipe(recipe: RecipeDetailDto, search = '') {
  cy.intercept({ method: 'GET', pathname: `/api/v1/recipes/${recipe.slug}` }, { body: recipe }).as('getRecipe');
  mountConnected('en', createElement(RecipePage), {
    user: USER,
    route: { path: '/:lang/recipes/:slug', entry: `/en/recipes/${recipe.slug}${search}` },
  });
  dc('recipe-title').should('have.text', recipe.title);
}

describe('Recipe page: the author\'s own private recipe', () => {
  it('shows the Private tag, no byline, Save for the author, and Print; no comments', () => {
    mountRecipe(userRecipe(Visibility.private));

    dc('recipe-tag-private').should('have.text', t('en', 'recipe.privateTag'));
    dc('recipe-tag-pending').should('not.exist');
    dc('recipe-author').should('not.exist');
    dc('recipe-save').should('be.visible');
    dc('recipe-print').should('be.visible');
    dc('recipe-comments').should('not.exist');
  });

  it('a Free author prints the own private recipe: the button calls window.print once', () => {
    stubPrint();
    mountRecipe(userRecipe(Visibility.private));

    dc('recipe-print').click();
    cy.get('@print').should('have.been.calledOnce');
  });
});

describe('Recipe page: the author\'s own pending recipe', () => {
  it('shows the Waiting for approval tag, no Save and no comments', () => {
    mountRecipe(userRecipe(Visibility.pending, { slug: 'own-pending' }));

    dc('recipe-tag-pending').should('have.text', t('en', 'recipe.pendingTag'));
    dc('recipe-tag-private').should('not.exist');
    dc('recipe-save').should('not.exist');
    dc('recipe-comments').should('not.exist');
    dc('recipe-author').should('not.exist');
  });

  it('a Free author cannot print a pending recipe: the button does not call window.print', () => {
    stubPrint();
    mountRecipe(userRecipe(Visibility.pending, { slug: 'own-pending-print' }));

    dc('recipe-print').click();
    cy.get('@print').should('not.have.been.called');
  });
});

describe('Recipe page: the byline and ?print=1', () => {
  it('a public user recipe shows the author\'s name as the byline, and Save and comments', () => {
    mountRecipe(userRecipe(Visibility.public, { slug: 'own-public', authorName: 'Cook Two', isMine: false }));

    dc('recipe-author').should('have.text', t('en', 'recipe.author', { name: 'Cook Two' }));
    dc('recipe-tag-private').should('not.exist');
    dc('recipe-save').should('be.visible');
    dc('recipe-comments').should('exist');
  });

  it('?print=1 on an approved own recipe calls window.print exactly once after the load', () => {
    stubPrint();
    mountRecipe(userRecipe(Visibility.public, { slug: 'own-public-print' }), '?print=1');

    cy.get('@print').should('have.been.calledOnce');
  });

  it('?print=1 on a pending recipe does not open the print dialog', () => {
    stubPrint();
    mountRecipe(userRecipe(Visibility.pending, { slug: 'own-pending-autoprint' }), '?print=1');

    cy.wait('@getRecipe');
    cy.get('@print').should('not.have.been.called');
  });
});
