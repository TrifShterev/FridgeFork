// HubArticle and RecipeArticle rendered with props only (they fetch nothing; the edge function renders the same markup):
// the breadcrumb, the pager and siblings of a hub, and on a recipe the attribution per ContentSource, the related row,
// the updated date, the hero photo and the ingredient chips. Owner: qa-test.
import { createElement } from 'react';
import { ContentSource } from '../../src/api/generated/model/contentSource';
import { Course } from '../../src/api/generated/model/course';
import { Language } from '../../src/api/generated/model/language';
import { Origin } from '../../src/api/generated/model/origin';
import type { RecipeCardDto } from '../../src/api/generated/model/recipeCardDto';
import { Visibility } from '../../src/api/generated/model/visibility';
import { HubArticle } from '../../src/features/hubs/HubArticle';
import { HUB_PAGE_SIZE } from '../../src/features/hubs/hubSeo';
import { RecipeArticle } from '../../src/features/recipe/RecipeArticle';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountApp } from '../support/mountApp';
import { recipeWith } from '../support/recipeFixtures';

const GOOD_PHOTO =
  'data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==';

function card(n: number, patch: Partial<RecipeCardDto> = {}): RecipeCardDto {
  return {
    recipeId: `r-${n}`,
    slug: `dish-${n}`,
    title: `Dish ${n}`,
    language: Language.en,
    origin: Origin.catalogue,
    course: Course.main,
    cuisine: 'italian',
    minutes: 30,
    difficulty: null,
    coverage: 0,
    requiredCount: 0,
    matchedCount: 0,
    usedProductIds: [],
    missing: [],
    diets: [],
    commentCount: 0,
    ...patch,
  };
}

describe('HubArticle', () => {
  function mountHub(lang: Lang, patch: Partial<Parameters<typeof HubArticle>[0]> = {}) {
    const recipes = Array.from({ length: 24 }, (_, index) => card(index + 1));
    mountApp(
      lang,
      createElement(HubArticle, {
        kind: 'cuisine',
        code: 'italian',
        lang,
        title: 'Italian recipes',
        intro: 'Pasta and pizza.',
        name: 'Italian',
        recipes,
        page: 1,
        totalCount: 100,
        siblings: [
          { code: 'italian', name: 'Italian', count: 100 },
          { code: 'greek', name: 'Greek', count: 40 },
          { code: 'french', name: 'French', count: 55 },
        ],
        ...patch,
      }),
    );
  }

  LANGS.forEach((lang) => {
    it(`/${lang}: the heading, intro, count and a ticket per recipe`, () => {
      mountHub(lang);

      dc('hub-cuisine-title').should('have.text', 'Italian recipes').and('match', 'h1');
      dc('hub-cuisine-intro').should('have.text', 'Pasta and pizza.');
      dc('hub-cuisine-count').should('have.text', t(lang, 'hub.count', { count: 100 }));
      dc('hub-recipe').should('have.length', 24);
      dc('hub-recipe-link').first().should('have.attr', 'href', `/${lang}/recipes/dish-1`);
    });
  });

  it('the breadcrumb on page 1 ends at the hub name as the current page', () => {
    mountHub('en');

    dc('hub-breadcrumb-home').should('have.attr', 'href', '/en');
    dc('hub-cuisine-breadcrumb').find('[aria-current="page"]').should('have.text', 'Italian');
    dc('hub-breadcrumb-hub').should('not.exist');
  });

  it('on page 2 the hub name is a link back to page 1 and the tickets are numbered on', () => {
    mountHub('en', { page: 2 });

    dc('hub-breadcrumb-hub').should('have.attr', 'href', '/en/recipes/cuisine/italian');
    // The numbering continues across pages: page 2 starts right after the last ticket of page 1 (HUB_PAGE_SIZE per page).
    dc('hub-recipe-header').first().should('contain.text', `#${HUB_PAGE_SIZE + 1}`);
    dc('hub-recipe-header').last().should('contain.text', `#${HUB_PAGE_SIZE + 24}`);
  });

  it('the pager is made of real links with prev and next relations', () => {
    mountHub('en', { page: 2 });

    dc('hub-page-current').should('have.text', '2').and('have.attr', 'aria-current', 'page');
    dc('hub-prev').should('have.attr', 'href', '/en/recipes/cuisine/italian').and('have.attr', 'rel', 'prev');
    dc('hub-next').should('have.attr', 'href', '/en/recipes/cuisine/italian?page=3').and('have.attr', 'rel', 'next');
    dc('hub-page-3').should('have.attr', 'href', '/en/recipes/cuisine/italian?page=3').and('have.attr', 'aria-label', t('en', 'hub.goToPage', { page: 3 }));
  });

  it('the first page has no prev link, and a single page has no pager', () => {
    mountHub('en', { page: 1 });
    dc('hub-prev').should('not.exist');
    dc('hub-next').should('exist');

    mountHub('en', { totalCount: 10, recipes: [card(1)] });
    dc('hub-pager').should('not.exist');
  });

  it('the siblings leave out this hub and link to the others', () => {
    mountHub('en');

    dc('hub-sibling').should('have.length', 2);
    dc('hub-sibling').first().should('have.attr', 'href', '/en/recipes/cuisine/greek').and('contain.text', 'Greek').and('contain.text', '40');
    dc('hub-cuisine-siblings').should('not.contain.text', 'Italian');
  });

  it('a course hub uses the course routes, and the call to action opens the fridge', () => {
    mountHub('en', { kind: 'course', code: 'dessert', name: 'Dessert', title: 'Dessert recipes', siblings: [{ code: 'main', name: 'Main', count: 9 }] });

    dc('hub-course-page').should('exist');
    dc('hub-sibling').first().should('have.attr', 'href', '/en/recipes/course/main');
    dc('hub-fridge-cta').should('have.attr', 'href', '/en/fridge');
  });
});

describe('RecipeArticle', () => {
  function mountRecipe(patch: Parameters<typeof recipeWith>[1] = {}, props: Partial<Parameters<typeof RecipeArticle>[0]> = {}, lang: Lang = 'en') {
    mountApp(lang, createElement(RecipeArticle, { recipe: recipeWith([], patch), lang, shownServings: 4, ...props }));
  }

  describe('attribution per content source', () => {
    it('kaggle: the CC BY-SA licence text and link', () => {
      mountRecipe({ contentSource: ContentSource.kaggle });

      dc('recipe-attribution-kaggle').should('have.text', t('en', 'recipe.attributionKaggle'));
      dc('recipe-attribution-licence').should('have.attr', 'href').and('contain', 'creativecommons.org');
      dc('recipe-attribution-licence').should('have.attr', 'rel').and('contain', 'license');
    });

    it('gotvach with a source url: a followed link to the original (no nofollow)', () => {
      mountRecipe({ contentSource: ContentSource.gotvach, sourceUrl: 'https://gotvach.bg/r/1' });

      dc('recipe-attribution').should('contain.text', t('en', 'recipe.attributionSite'));
      dc('recipe-attribution-source').should('have.attr', 'href', 'https://gotvach.bg/r/1').and('have.attr', 'rel').and('not.contain', 'nofollow');
    });

    it('web: a nofollow ugc link, https only', () => {
      mountRecipe({ contentSource: ContentSource.web, origin: Origin.web, sourceUrl: 'https://example.com/soup' });

      dc('recipe-attribution').should('contain.text', t('en', 'recipe.attributionWeb'));
      dc('recipe-attribution-source').should('have.attr', 'rel').and('contain', 'nofollow').and('contain', 'ugc');
      dc('recipe-attribution-source').should('have.attr', 'href', 'https://example.com/soup');
    });

    it('user and admin recipes have no attribution block', () => {
      mountRecipe({ contentSource: ContentSource.user });
      dc('recipe-attribution').should('not.exist');

      mountRecipe({ contentSource: ContentSource.admin });
      dc('recipe-attribution').should('not.exist');
    });

    it('gotvach with no source url has no attribution block', () => {
      mountRecipe({ contentSource: ContentSource.gotvach, sourceUrl: null });

      dc('recipe-attribution').should('not.exist');
    });
  });

  describe('breadcrumb', () => {
    it('Home, course, then the title as the current page', () => {
      mountRecipe({ course: Course.starter });

      dc('recipe-breadcrumb-link').should('have.length', 2);
      dc('recipe-breadcrumb-link').first().should('have.attr', 'href', '/en').and('have.text', t('en', 'recipe.crumbHome'));
      dc('recipe-breadcrumb-link').last().should('have.text', t('en', 'course.starter')).and('have.attr', 'href', '/en/recipes/course/starter');
      dc('recipe-breadcrumb-current').should('have.text', 'Tomato soup').and('have.attr', 'aria-current', 'page');
    });

    it('a recipe without a course skips the course crumb', () => {
      mountRecipe({ course: null });

      dc('recipe-breadcrumb-link').should('have.length', 1);
      dc('recipe-breadcrumb-current').should('have.text', 'Tomato soup');
    });
  });

  describe('related row', () => {
    it('is absent when there are no related recipes', () => {
      mountRecipe({ related: [] });

      dc('recipe-related').should('not.exist');
    });

    it('shows browse tickets (no uses or missing lines) under the related heading', () => {
      mountRecipe({ related: [card(1, { usedProductIds: ['p'], missing: [] }), card(2), card(3)] });

      dc('recipe-related-title').should('have.text', t('en', 'recipe.related'));
      dc('recipe-related-ticket').should('have.length', 3);
      dc('recipe-related-ticket-uses').should('not.exist');
      dc('recipe-related-ticket-link').first().should('have.attr', 'href', '/en/recipes/dish-1');
    });

    it('six related recipes make a sideways scroller', () => {
      cy.viewport(1100, 800);
      mountRecipe({ related: [1, 2, 3, 4, 5, 6].map((n) => card(n)) });

      dc('recipe-related-ticket').should('have.length', 6);
      dc('recipe-related-list-track').should('have.attr', 'role', 'region');
    });
  });

  describe('header facts', () => {
    it('shows "Updated {date}" in UTC with a machine-readable time', () => {
      mountRecipe({ updatedAt: '2026-11-01T10:00:00Z' });

      dc('recipe-updated').should('contain.text', t('en', 'recipe.updated', { date: new Intl.DateTimeFormat('en', { dateStyle: 'medium', timeZone: 'UTC' }).format(new Date('2026-11-01T10:00:00Z')) }));
      dc('recipe-updated').find('time').should('have.attr', 'datetime', '2026-11-01T10:00:00Z');
    });

    it('an invalid date shows nothing instead of "Invalid Date"', () => {
      mountRecipe({ updatedAt: 'not-a-date' });

      dc('recipe-updated').should('not.exist');
    });

    it('the hero photo has the title as alt and an intrinsic size; a missing one is the placeholder', () => {
      mountRecipe({}, { photoUrl: GOOD_PHOTO });
      dc('recipe-photo').should('have.attr', 'alt', 'Tomato soup').and('have.attr', 'width').and('not.equal', '');
      dc('recipe-photo').should('have.attr', 'height').and('not.equal', '');

      mountRecipe({}, { photoUrl: undefined });
      dc('recipe-photo').should('not.exist');
      dc('recipe-cover').should('exist');
    });

    it('the photo credit is a nofollow link, https only', () => {
      mountRecipe({ imageCredit: { name: 'Ann', url: 'https://example.com/ann' } }, { photoUrl: GOOD_PHOTO });
      dc('recipe-photo-credit').should('have.attr', 'rel', 'noopener noreferrer nofollow ugc').and('contain.text', 'Ann');

      mountRecipe({ imageCredit: { name: 'Ann', url: 'http://example.com/ann' } }, { photoUrl: GOOD_PHOTO });
      dc('recipe-photo-credit').should('not.exist');
    });

    it('private and pending recipes carry their tag', () => {
      mountRecipe({ visibility: Visibility.private });
      dc('recipe-tag-private').should('have.text', t('en', 'recipe.privateTag'));

      mountRecipe({ visibility: Visibility.pending });
      dc('recipe-tag-pending').should('have.text', t('en', 'recipe.pendingTag'));
    });

    it('the byline appears only for a recipe with an author', () => {
      mountRecipe({ authorName: 'Ann' });
      dc('recipe-author').should('have.text', t('en', 'recipe.author', { name: 'Ann' }));

      mountRecipe({ authorName: null });
      dc('recipe-author').should('not.exist');
    });
  });

  describe('ingredients and slots', () => {
    it('marks what is in the fridge and what is missing when the fridge is known; nothing when it is not', () => {
      mountRecipe({}, { fridgeIds: new Set(['p-tomato']) });
      dc('recipe-uses').should('contain.text', t('en', 'recipeCard.uses', { count: 1 }));
      dc('recipe-ingredients').should('contain.text', t('en', 'recipe.inYourFridge'));

      mountRecipe({}, { fridgeIds: undefined });
      dc('recipe-uses').should('not.exist');
      dc('recipe-ingredients').should('not.contain.text', t('en', 'recipe.inYourFridge'));
    });

    it('the slots render where they belong, and are simply absent otherwise', () => {
      mountRecipe(
        {},
        {
          actions: createElement('button', { type: 'button', 'data-cy': 'slot-actions' }, 'Save'),
          comments: createElement('section', { 'data-cy': 'slot-comments' }, 'Comments'),
        },
      );
      dc('slot-actions').should('be.visible');
      dc('slot-comments').should('be.visible');

      mountRecipe();
      dc('slot-actions').should('not.exist');
    });

    it('lists the steps in order as plain text', () => {
      mountRecipe({ steps: [{ number: 1, text: '<b>Chop</b>' }, { number: 2, text: 'Stir' }] });

      dc('recipe-step').should('have.length', 2);
      dc('recipe-step').first().should('contain.text', '<b>Chop</b>').and('contain.text', '1');
      dc('recipe-step').first().find('b').should('not.exist');
    });
  });
});
