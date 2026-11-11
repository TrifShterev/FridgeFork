/// <reference types="cypress" />
// features/userRecipes/MyRecipeCard (one card in "My recipes"): the status tag for pending / approved / rejected /
// hidden, the reviewer's note on a rejected recipe, the "Translation missing" notice with Retry, Edit and Delete only
// while the recipe can be edited, the title as a link only once it is approved, three languages, a narrow phone, axe.
// No network: the card only reports clicks, so the callbacks are stubs.
import { createElement } from 'react';
import type { MyRecipeSummaryDto } from '../../src/api/generated/model/myRecipeSummaryDto';
import { MyRecipeCard } from '../../src/features/userRecipes/MyRecipeCard';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountApp } from '../support/mountApp';
import { ALL_STATUSES, APPROVED, HIDDEN, PENDING, REJECTED, TRANSLATION_MISSING, myRecipe } from '../support/userRecipeFixtures';

function mountCard(recipe: MyRecipeSummaryDto, lang: Lang = 'en', retrying = false) {
  return mountApp(
    lang,
    createElement(MyRecipeCard, {
      recipe,
      retrying,
      onRetry: cy.stub().as('onRetry'),
      onDelete: cy.stub().as('onDelete'),
    }),
  );
}

describe('MyRecipeCard: the status of each recipe', () => {
  it('pending: "Waiting for approval", the reviewer hint, Edit and Delete, no note', () => {
    mountCard(PENDING);

    dc('my-recipes-title').should('have.text', PENDING.title).and('match', 'span');
    dc('my-recipes-status').should('have.text', t('en', 'userRecipes.status.pending'));
    dc('my-recipes-pending-hint').should('have.text', t('en', 'userRecipes.card.pendingHint'));
    dc('my-recipes-note-box').should('not.exist');
    dc('my-recipes-translation-missing').should('not.exist');
    dc('my-recipes-edit').should('have.text', t('en', 'userRecipes.card.edit')).and('have.attr', 'href', `/en/my-recipes/${PENDING.id}/edit`);
    dc('my-recipes-delete').should('be.visible');
  });

  it('pending: the tag has the notice tone, approved has success and rejected has missing', () => {
    mountCard(PENDING);
    dc('my-recipes-status').invoke('attr', 'class').should('match', /notice/);

    mountCard(APPROVED);
    dc('my-recipes-status').invoke('attr', 'class').should('match', /success/);

    mountCard(REJECTED);
    dc('my-recipes-status').invoke('attr', 'class').should('match', /missing/);

    mountCard(HIDDEN);
    dc('my-recipes-status').invoke('attr', 'class').should('match', /neutral/);
  });

  it('rejected: "Rejected" with the note from the reviewer, and no pending hint; Edit and Delete stay', () => {
    mountCard(REJECTED);

    dc('my-recipes-status').should('have.text', t('en', 'userRecipes.status.rejected'));
    dc('my-recipes-note-box').should('contain.text', t('en', 'userRecipes.card.noteLabel'));
    dc('my-recipes-note').should('have.text', REJECTED.moderationNote);
    dc('my-recipes-pending-hint').should('not.exist');
    dc('my-recipes-edit').should('be.visible');
    dc('my-recipes-delete').should('be.visible');
  });

  it('rejected without a usable note shows no note box (null, empty and blank)', () => {
    [null, '', '   '].forEach((note) => {
      mountCard(myRecipe({ status: 'rejected', moderationNote: note }));
      dc('my-recipes-status').should('have.text', t('en', 'userRecipes.status.rejected'));
      dc('my-recipes-note-box').should('not.exist');
    });
  });

  it('a note on a recipe that is not rejected is not shown', () => {
    mountCard(myRecipe({ status: 'pending', moderationNote: 'An old note' }));

    dc('my-recipes-note-box').should('not.exist');
    dc('my-recipes-note').should('not.exist');
  });

  it('plain text only: markup in the note and the title is shown as text, not rendered', () => {
    mountCard(myRecipe({ status: 'rejected', title: '<b>Bold</b> soup', moderationNote: '<img src=x onerror=alert(1)> fix it' }));

    dc('my-recipes-title').should('have.text', '<b>Bold</b> soup');
    dc('my-recipes-note').should('have.text', '<img src=x onerror=alert(1)> fix it');
    // The card's only picture is its decorative placeholder (alt=""); injected markup would add a second image or a bold tag.
    cy.get('[data-cy="my-recipes-card"] b').should('not.exist');
    cy.get('[data-cy="my-recipes-card"] img').should('have.length', 1).and('have.attr', 'alt', '');
    cy.get('[data-cy="my-recipes-card"] img[onerror], [data-cy="my-recipes-card"] img[src="x"]').should('not.exist');
  });

  it('approved: the title links to the public recipe page, Edit and Delete are gone', () => {
    mountCard(APPROVED);

    dc('my-recipes-status').should('have.text', t('en', 'userRecipes.status.approved'));
    dc('my-recipes-title').should('match', 'a').and('have.attr', 'href', `/en/recipes/${APPROVED.slug}`).and('have.text', APPROVED.title);
    dc('my-recipes-pending-hint').should('not.exist');
    dc('my-recipes-edit').should('not.exist');
    dc('my-recipes-delete').should('not.exist');
  });

  it('hidden: shown as "Hidden", the title is not a link, nothing can be done', () => {
    mountCard(HIDDEN);

    dc('my-recipes-status').should('have.text', t('en', 'userRecipes.status.hidden'));
    dc('my-recipes-title').should('match', 'span');
    dc('my-recipes-edit').should('not.exist');
    dc('my-recipes-delete').should('not.exist');
    dc('my-recipes-translation-missing').should('not.exist');
  });

  it('the meta line holds the course, the time, the languages and the last update', () => {
    mountCard(PENDING);

    dc('my-recipes-meta')
      .should('contain.text', t('en', 'course.starter'))
      .and('contain.text', '45 min')
      .and('contain.text', 'EN, BG, FI')
      .and('contain.text', t('en', 'userRecipes.card.updated', { date: new Intl.DateTimeFormat('en', { dateStyle: 'medium' }).format(new Date(PENDING.updatedAt)) }));
  });

  it('a recipe without a course leaves the course out of the meta line', () => {
    mountCard(myRecipe({ course: null }));

    dc('my-recipes-meta').should('not.contain.text', ' · ·').and('contain.text', '45 min');
  });
});

describe('MyRecipeCard: translation missing and the actions', () => {
  it('shows the notice with Retry, and only the source language in the meta line', () => {
    mountCard(TRANSLATION_MISSING);

    dc('my-recipes-translation-missing').should('contain.text', t('en', 'userRecipes.card.translationMissing'));
    dc('my-recipes-retry').should('have.text', t('en', 'userRecipes.card.retry')).and('be.enabled');
    dc('my-recipes-meta').should('contain.text', 'EN').and('not.contain.text', 'BG');
  });

  it('Retry reports the recipe once', () => {
    mountCard(TRANSLATION_MISSING);
    dc('my-recipes-retry').click();

    cy.get('@onRetry').should('have.been.calledOnceWith', TRANSLATION_MISSING);
    cy.get('@onDelete').should('not.have.been.called');
  });

  it('while the retry runs the button is busy and cannot be pressed again', () => {
    mountCard(TRANSLATION_MISSING, 'en', true);

    dc('my-recipes-retry').should('be.disabled').and('have.attr', 'aria-busy', 'true');
  });

  it('a recipe that cannot be edited never offers Retry, even with the translation missing', () => {
    mountCard(myRecipe({ translationMissing: true, canEdit: false, status: 'hidden' }));

    dc('my-recipes-translation-missing').should('not.exist');
    dc('my-recipes-retry').should('not.exist');
  });

  it('Delete reports the recipe and names it for screen readers; it does not navigate', () => {
    mountCard(PENDING);
    dc('my-recipes-delete').should('have.attr', 'aria-label', t('en', 'userRecipes.card.deleteLabel', { title: PENDING.title }));
    dc('my-recipes-delete').click();

    cy.get('@onDelete').should('have.been.calledOnceWith', PENDING);
    cy.get('@onRetry').should('not.have.been.called');
  });
});

describe('MyRecipeCard: languages, a phone and accessibility', () => {
  LANGS.forEach((lang) => {
    it(`${lang}: the labels follow the UI language`, () => {
      mountCard(REJECTED, lang);

      dc('my-recipes-status').should('have.text', t(lang, 'userRecipes.status.rejected'));
      dc('my-recipes-note-box').should('contain.text', t(lang, 'userRecipes.card.noteLabel'));
      dc('my-recipes-edit').should('have.text', t(lang, 'userRecipes.card.edit')).and('have.attr', 'href', `/${lang}/my-recipes/${REJECTED.id}/edit`);
      dc('my-recipes-delete').should('have.attr', 'aria-label', t(lang, 'userRecipes.card.deleteLabel', { title: REJECTED.title }));
    });

    it(`${lang}: an approved title links to /${lang}/recipes/<slug>`, () => {
      mountCard(APPROVED, lang);

      dc('my-recipes-title').should('have.attr', 'href', `/${lang}/recipes/${APPROVED.slug}`);
      dc('my-recipes-status').should('have.text', t(lang, 'userRecipes.status.approved'));
    });
  });

  it('a very long title and a long note wrap on a 320 px phone without side scrolling', () => {
    cy.viewport(320, 640);
    mountCard(
      myRecipe({
        status: 'rejected',
        title: 'Supercalifragilisticexpialidocious-kartoffelsalat-mit-sehr-langem-namen und noch mehr Wörter dazu',
        moderationNote: 'Pleaseaddtherealcookingtimeandapinchofsaltbecausethisrecipeistoolongtoreadonaphone '.repeat(3),
      }),
    );

    dc('my-recipes-card').should('be.visible');
    cy.document().then((doc) => {
      expect(doc.documentElement.scrollWidth, 'page width').to.be.at.most(320);
    });
    dc('my-recipes-card').then(($card) => {
      expect($card[0]?.scrollWidth, 'card content width').to.be.at.most(($card[0]?.clientWidth ?? 0) + 1);
    });
  });

  it('every status passes axe', () => {
    mountApp(
      'en',
      createElement(
        'ul',
        { 'data-cy': 'cards', style: { listStyle: 'none', padding: 16, margin: 0, display: 'grid', gap: 12 } },
        ...ALL_STATUSES.map((recipe) =>
          createElement('li', { key: recipe.id }, createElement(MyRecipeCard, { recipe, onRetry: () => undefined, onDelete: () => undefined })),
        ),
      ),
    );

    dc('my-recipes-card').should('have.length', ALL_STATUSES.length);
    cy.injectAxe();
    cy.checkA11y('[data-cy="cards"]', { includedImpacts: ['serious', 'critical'] });
  });
});
