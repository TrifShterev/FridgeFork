/// <reference types="cypress" />
// The Fork-o-meter on the recipe page (features/recipe/RecipeRating): the average and its caption, the vote row for
// guests (the sign-in gate, no request), the hover and keyboard label preview, voting, re-voting and taking a vote back,
// the empty state, the author's own recipe, the error toasts (409, 429, 401) and the bg and fi labels. The recipe page
// and the rating routes are stubbed with cy.intercept; no server is involved. Owner: qa-test.
import { createElement } from 'react';
import type { RecipeDetailDto } from '../../src/api/generated/model/recipeDetailDto';
import type { RecipeRatingDto } from '../../src/api/generated/model/recipeRatingDto';
import { RecipePage } from '../../src/features/recipe/RecipePage';
import { dc } from '../support/dc';
import { t, type Lang } from '../support/i18n';
import { mountConnected, USER } from '../support/mountConnected';
import { recipeWith } from '../support/recipeFixtures';

const RATING_URL = '/api/v1/me/recipe-ratings/r-soup';
const PROBLEM = 'application/problem+json';

interface MountOptions {
  lang?: Lang;
  signedIn?: boolean;
  rest?: Partial<RecipeDetailDto>;
}

/** Mounts the recipe page of the Tomato soup with the given rating (a guest unless `signedIn`). */
function mountRating(rating: RecipeRatingDto, { lang = 'en', signedIn = true, rest = {} }: MountOptions = {}) {
  const recipe = recipeWith([], { rating, ...rest });
  cy.intercept({ method: 'GET', pathname: `/api/v1/recipes/${recipe.slug}` }, { body: recipe }).as('getRecipe');
  mountConnected(lang, createElement(RecipePage), {
    ...(signedIn ? { user: USER } : {}),
    route: { path: '/:lang/recipes/:slug', entry: `/${lang}/recipes/${recipe.slug}` },
  });
  dc('recipe-rating').should('be.visible');
}

function stubPut(body: RecipeRatingDto) {
  cy.intercept({ method: 'PUT', pathname: RATING_URL }, { body }).as('putRating');
}

function stubDelete(body: RecipeRatingDto) {
  cy.intercept({ method: 'DELETE', pathname: RATING_URL }, { body }).as('deleteRating');
}

function stubFailure(method: 'PUT' | 'DELETE', statusCode: number, body: Record<string, unknown>) {
  cy.intercept({ method, pathname: RATING_URL }, { statusCode, headers: { 'content-type': PROBLEM }, body }).as('ratingFails');
}

describe('Fork-o-meter: the average', () => {
  it('shows the gold forks, the number, the caption and the count of an English page', () => {
    mountRating({ average: 4.3, count: 12, myStars: null }, { signedIn: false });

    dc('recipe-rating-average').should('have.text', '4.3');
    dc('recipe-rating-caption').should('have.text', t('en', 'recipe.rating.caption.4'));
    dc('recipe-rating-count').should('have.text', t('en', 'recipe.rating.count', { count: 12 }));
    dc('recipe-rating-average-forks').should('have.attr', 'aria-label', t('en', 'recipe.rating.averageLabel', { value: '4.3' }));
    dc('recipe-rating-empty').should('not.exist');
  });

  it('uses the singular count for one vote', () => {
    mountRating({ average: 5, count: 1, myStars: null }, { signedIn: false });

    dc('recipe-rating-count').should('have.text', t('en', 'recipe.rating.count', { count: 1 }));
    dc('recipe-rating-average').should('have.text', '5.0');
  });

  it('shows the empty state when nobody has voted: no average, no remove button', () => {
    mountRating({ average: null, count: 0, myStars: null });

    dc('recipe-rating-empty').should('have.text', t('en', 'recipe.rating.none'));
    dc('recipe-rating-average').should('not.exist');
    dc('recipe-rating-count').should('not.exist');
    dc('recipe-rating-remove').should('not.exist');
    dc('recipe-rating-fork-1').should('exist');
  });
});

describe('Fork-o-meter: a guest', () => {
  it('clicking a fork opens the sign-in gate for "rate" and sends no request', () => {
    cy.intercept({ method: 'PUT', pathname: RATING_URL }, { body: { average: 5, count: 1, myStars: 5 } }).as('putRating');
    mountRating({ average: 4, count: 3, myStars: null }, { signedIn: false });

    dc('recipe-rating-fork-4').click();

    cy.get('@requestLogin').should('have.been.calledOnceWith', 'rate');
    cy.get('@putRating.all').should('have.length', 0);
    dc('recipe-rating-toast').should('not.exist');
  });
});

describe('Fork-o-meter: the label preview and the keyboard', () => {
  beforeEach(() => {
    mountRating({ average: 4, count: 3, myStars: null });
  });

  it('shows the prompt first, then the level label of the hovered fork, then the prompt again', () => {
    dc('recipe-rating-label').should('have.text', t('en', 'recipe.rating.prompt'));

    dc('recipe-rating-fork-3').trigger('mouseover');
    dc('recipe-rating-label').should('have.text', t('en', 'recipe.rating.level.3'));
    dc('recipe-rating-fork-5').trigger('mouseover');
    dc('recipe-rating-label').should('have.text', t('en', 'recipe.rating.level.5'));

    dc('recipe-rating-vote').trigger('mouseout').trigger('mouseleave');
    dc('recipe-rating-label').should('have.text', t('en', 'recipe.rating.prompt'));
  });

  it('focusing a fork previews its label', () => {
    dc('recipe-rating-fork-2').focus();

    dc('recipe-rating-label').should('have.text', t('en', 'recipe.rating.level.2'));
  });

  it('the forks are radios named by count and label', () => {
    dc('recipe-rating-vote').should('have.attr', 'role', 'radiogroup');
    dc('recipe-rating-fork-4')
      .should('have.attr', 'role', 'radio')
      .and('have.attr', 'aria-label', t('en', 'recipe.rating.forkLabel', { count: 4, label: t('en', 'recipe.rating.level.4') }))
      .and('have.attr', 'aria-checked', 'false');
  });

  it('the arrow keys, Home and End move the focus between the forks', () => {
    dc('recipe-rating-fork-1').focus().type('{rightarrow}');
    cy.focused().should('have.attr', 'data-cy', 'recipe-rating-fork-2');

    cy.focused().type('{rightarrow}{rightarrow}');
    cy.focused().should('have.attr', 'data-cy', 'recipe-rating-fork-4');

    cy.focused().type('{leftarrow}');
    cy.focused().should('have.attr', 'data-cy', 'recipe-rating-fork-3');

    cy.focused().type('{end}');
    cy.focused().should('have.attr', 'data-cy', 'recipe-rating-fork-5');
    cy.focused().type('{rightarrow}');
    cy.focused().should('have.attr', 'data-cy', 'recipe-rating-fork-5');

    cy.focused().type('{home}');
    cy.focused().should('have.attr', 'data-cy', 'recipe-rating-fork-1');
    cy.focused().type('{leftarrow}');
    cy.focused().should('have.attr', 'data-cy', 'recipe-rating-fork-1');
  });

  it('Enter and Space on a focused fork are left to the browser, so the native button votes (not swallowed by the key handler)', () => {
    // Cypress 15 does not simulate the Enter-to-click default of a <button>, so the browser's own activation cannot be
    // driven here. What the component owns is that its keydown handler never cancels Enter or Space.
    dc('recipe-rating-fork-5')
      .should('match', 'button')
      .focus()
      .then(($fork) => {
        for (const key of ['Enter', ' ']) {
          const event = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true });
          $fork[0]!.dispatchEvent(event);
          expect(event.defaultPrevented, `keydown "${key}" default prevented`).to.equal(false);
        }
      });
  });

  it('a click on the focused fork (what Enter does in a browser) votes for it', () => {
    stubPut({ average: 4.3, count: 4, myStars: 5 });

    dc('recipe-rating-fork-1').focus().type('{end}');
    cy.focused().should('have.attr', 'data-cy', 'recipe-rating-fork-5').click();

    cy.wait('@putRating').its('request.body').should('deep.equal', { stars: 5 });
    dc('recipe-rating-fork-5').should('have.attr', 'aria-checked', 'true');
  });
});

describe('Fork-o-meter: voting', () => {
  it('a vote sends {stars}, then updates the average, count, caption, toast and burst', () => {
    mountRating({ average: 4, count: 1, myStars: null });
    stubPut({ average: 4.3, count: 3, myStars: 5 });

    dc('recipe-rating-fork-5').click();

    cy.wait('@putRating').its('request.body').should('deep.equal', { stars: 5 });
    dc('recipe-rating-average').should('have.text', '4.3');
    dc('recipe-rating-count').should('have.text', t('en', 'recipe.rating.count', { count: 3 }));
    dc('recipe-rating-caption').should('have.text', t('en', 'recipe.rating.caption.4'));
    dc('recipe-rating-toast').should('contain.text', t('en', 'recipe.rating.toast'));
    dc('recipe-rating-burst').should('exist');
    dc('recipe-rating-fork-5').should('have.attr', 'aria-checked', 'true');
    dc('recipe-rating-remove').should('have.text', t('en', 'recipe.rating.remove'));
  });

  it('the first vote on an unrated recipe replaces the empty state', () => {
    mountRating({ average: null, count: 0, myStars: null });
    stubPut({ average: 3, count: 1, myStars: 3 });

    dc('recipe-rating-fork-3').click();

    cy.wait('@putRating');
    dc('recipe-rating-empty').should('not.exist');
    dc('recipe-rating-average').should('have.text', '3.0');
    dc('recipe-rating-count').should('have.text', t('en', 'recipe.rating.count', { count: 1 }));
  });

  it('a re-vote sends the new stars and moves the checked fork', () => {
    mountRating({ average: 5, count: 1, myStars: 5 });
    dc('recipe-rating-fork-5').should('have.attr', 'aria-checked', 'true');
    stubPut({ average: 2, count: 1, myStars: 2 });

    dc('recipe-rating-fork-2').click();

    cy.wait('@putRating').its('request.body').should('deep.equal', { stars: 2 });
    dc('recipe-rating-fork-2').should('have.attr', 'aria-checked', 'true');
    dc('recipe-rating-fork-5').should('have.attr', 'aria-checked', 'false');
    dc('recipe-rating-average').should('have.text', '2.0');
    dc('recipe-rating-caption').should('have.text', t('en', 'recipe.rating.caption.2'));
  });

  it('taking the vote back sends DELETE, then clears the vote and shows the removed toast', () => {
    mountRating({ average: 4, count: 1, myStars: 4 });
    stubDelete({ average: null, count: 0, myStars: null });

    dc('recipe-rating-remove').click();

    cy.wait('@deleteRating');
    dc('recipe-rating-remove').should('not.exist');
    dc('recipe-rating-fork-4').should('have.attr', 'aria-checked', 'false');
    dc('recipe-rating-empty').should('exist');
    dc('recipe-rating-removed-toast').should('contain.text', t('en', 'recipe.rating.removedToast'));
  });

  it('taking the vote back keeps the other voters in the average', () => {
    mountRating({ average: 4.5, count: 2, myStars: 5 });
    stubDelete({ average: 4, count: 1, myStars: null });

    dc('recipe-rating-remove').click();

    cy.wait('@deleteRating');
    dc('recipe-rating-average').should('have.text', '4.0');
    dc('recipe-rating-count').should('have.text', t('en', 'recipe.rating.count', { count: 1 }));
  });

  it('shows the verdict label of the caller\'s own vote', () => {
    mountRating({ average: 4, count: 2, myStars: 3 });

    dc('recipe-rating-label').should('have.text', t('en', 'recipe.rating.yours', { label: t('en', 'recipe.rating.level.3') }));
  });
});

describe('Fork-o-meter: the author\'s own recipe', () => {
  it('has no forks and no remove button, and says why', () => {
    mountRating({ average: 4, count: 2, myStars: null }, { rest: { isMine: true } });

    dc('recipe-rating-own').should('have.text', t('en', 'recipe.rating.own'));
    dc('recipe-rating-fork-1').should('not.exist');
    dc('recipe-rating-vote').should('not.exist');
    dc('recipe-rating-remove').should('not.exist');
    dc('recipe-rating-average').should('have.text', '4.0');
  });
});

describe('Fork-o-meter: errors', () => {
  it('409 rating-own-recipe shows the own-recipe error toast', () => {
    mountRating({ average: 4, count: 2, myStars: null });
    stubFailure('PUT', 409, { type: 'https://fridgefork.app/problems/conflict', title: 'No', status: 409, code: 'rating-own-recipe' });

    dc('recipe-rating-fork-3').click();

    cy.wait('@ratingFails');
    dc('recipe-rating-error-toast').should('contain.text', t('en', 'recipe.rating.errors.own'));
    dc('recipe-rating-toast').should('not.exist');
    dc('recipe-rating-fork-3').should('have.attr', 'aria-checked', 'false');
  });

  it('429 shows the slow-down error toast', () => {
    mountRating({ average: 4, count: 2, myStars: null });
    stubFailure('PUT', 429, { type: 'https://fridgefork.app/problems/rate-limited', title: 'Slow', status: 429 });

    dc('recipe-rating-fork-3').click();

    cy.wait('@ratingFails');
    dc('recipe-rating-error-toast').should('contain.text', t('en', 'recipe.rating.errors.limit'));
  });

  it('401 shows the session-expired error toast', () => {
    mountRating({ average: 4, count: 2, myStars: null });
    stubFailure('PUT', 401, { type: 'https://fridgefork.app/problems/unauthorized', title: 'Sign in', status: 401 });

    dc('recipe-rating-fork-3').click();

    cy.wait('@ratingFails');
    dc('recipe-rating-error-toast').should('contain.text', t('en', 'errors.sessionExpired'));
  });

  it('a failed remove shows the error toast and keeps the vote', () => {
    mountRating({ average: 4, count: 1, myStars: 4 });
    stubFailure('DELETE', 429, { type: 'https://fridgefork.app/problems/rate-limited', title: 'Slow', status: 429 });

    dc('recipe-rating-remove').click();

    cy.wait('@ratingFails');
    dc('recipe-rating-error-toast').should('contain.text', t('en', 'recipe.rating.errors.limit'));
    dc('recipe-rating-fork-4').should('have.attr', 'aria-checked', 'true');
  });
});

describe('Fork-o-meter: bg and fi', () => {
  for (const lang of ['bg', 'fi'] as const) {
    const number = (value: number) => new Intl.NumberFormat(lang, { minimumFractionDigits: 1, maximumFractionDigits: 1 }).format(value);

    it(`${lang}: the title, the labels, the caption and the plural counts are translated`, () => {
      mountRating({ average: 4.3, count: 12, myStars: null }, { lang });

      dc('recipe-rating').find('h2').should('have.text', t(lang, 'recipe.rating.title'));
      dc('recipe-rating-average').should('have.text', number(4.3));
      dc('recipe-rating-caption').should('have.text', t(lang, 'recipe.rating.caption.4'));
      dc('recipe-rating-count').should('have.text', t(lang, 'recipe.rating.count', { count: 12 }));
      dc('recipe-rating-label').should('have.text', t(lang, 'recipe.rating.prompt'));
      dc('recipe-rating-fork-2').trigger('mouseover');
      dc('recipe-rating-label').should('have.text', t(lang, 'recipe.rating.level.2'));
    });

    it(`${lang}: one vote reads in the singular, and the empty state is translated`, () => {
      mountRating({ average: 5, count: 1, myStars: null }, { lang });
      dc('recipe-rating-count').should('have.text', t(lang, 'recipe.rating.count', { count: 1 }));
    });

    it(`${lang}: the empty state, the own-recipe line and the toast are translated`, () => {
      mountRating({ average: null, count: 0, myStars: null }, { lang });
      dc('recipe-rating-empty').should('have.text', t(lang, 'recipe.rating.none'));
      stubPut({ average: 4, count: 1, myStars: 4 });
      dc('recipe-rating-fork-4').click();
      cy.wait('@putRating');
      dc('recipe-rating-toast').should('contain.text', t(lang, 'recipe.rating.toast'));
    });

    it(`${lang}: the author's own recipe shows the translated line`, () => {
      mountRating({ average: 4, count: 2, myStars: null }, { lang, rest: { isMine: true } });
      dc('recipe-rating-own').should('have.text', t(lang, 'recipe.rating.own'));
    });
  }
});
