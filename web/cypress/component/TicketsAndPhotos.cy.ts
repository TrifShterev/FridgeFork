// RecipeTicket (variants and states), MenuTicket, and the photo fallback (`useImageFallback`) behind the ticket, the card and the
// menu ticket: a photo that 404s becomes the decorative placeholder, never a broken image. Owner: qa-test.
import { createElement } from 'react';
import { MenuTicket, type MenuTicketCourse } from '../../src/ui/MenuTicket/MenuTicket';
import { RecipeCard } from '../../src/ui/RecipeCard/RecipeCard';
import { RecipeTicket, RecipeTicketSkeleton } from '../../src/ui/RecipeTicket/RecipeTicket';
import { dc } from '../support/dc';
import { LANGS, t } from '../support/i18n';
import { mountApp } from '../support/mountApp';

const GOOD_PHOTO =
  'data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==';

function ticketList(...children: ReturnType<typeof createElement>[]) {
  return createElement('ul', { style: { listStyle: 'none', margin: 0, padding: 0, width: 320 } }, ...children);
}

describe('RecipeTicket', () => {
  it('spin variant: shows the uses line, the missing line with +N overflow, and the header', () => {
    mountApp(
      'en',
      ticketList(
        createElement(RecipeTicket, {
          variant: 'spin',
          title: 'Berry pancakes',
          href: '/en/recipes/berry-pancakes',
          course: 'dessert',
          difficulty: 'easy',
          totalMinutes: 25,
          index: 1,
          usedCount: 3,
          missing: ['Flour', 'Milk', 'Berries', 'Sugar'],
        }),
      ),
    );

    dc('recipe-ticket-header').should('contain.text', '#01').and('contain.text', t('en', 'course.dessert')).and('contain.text', t('en', 'difficulty.easy'));
    dc('recipe-ticket-uses').should('contain.text', t('en', 'recipeCard.uses', { count: 3 }));
    dc('recipe-ticket-missing').should('contain.text', 'Flour, Milk').and('contain.text', '+2').and('not.contain.text', 'Berries');
  });

  it('spin variant: an empty missing list says "Nothing missing" and hides the add-missing action', () => {
    mountApp(
      'en',
      ticketList(
        createElement(RecipeTicket, {
          variant: 'spin',
          title: 'Soup',
          href: '/en/recipes/soup',
          course: 'main',
          usedCount: 4,
          missing: [],
          footerAction: createElement('button', { type: 'button', 'data-cy': 'add-missing' }, 'Add missing'),
        }),
      ),
    );

    dc('recipe-ticket-missing').should('contain.text', t('en', 'recipeCard.nothingMissing'));
    dc('recipe-ticket-footer-action').should('not.exist');
    dc('add-missing').should('not.exist');
  });

  it('spin variant: a ticket with missing items shows the footer action', () => {
    mountApp(
      'en',
      ticketList(
        createElement(RecipeTicket, {
          variant: 'spin',
          title: 'Soup',
          href: '/en/recipes/soup',
          course: 'main',
          usedCount: 1,
          missing: ['Salt'],
          footerAction: createElement('button', { type: 'button', 'data-cy': 'add-missing' }, 'Add missing'),
        }),
      ),
    );

    dc('recipe-ticket-footer-action').find('[data-cy="add-missing"]').should('be.visible');
  });

  it('browse variant: no uses or missing lines', () => {
    mountApp(
      'en',
      ticketList(createElement(RecipeTicket, { variant: 'browse', title: 'Soup', href: '/en/recipes/soup', course: 'main', usedCount: 3, missing: ['Salt'] })),
    );

    dc('recipe-ticket-uses').should('not.exist');
    dc('recipe-ticket-missing').should('not.exist');
    dc('recipe-ticket-link').should('have.attr', 'href', '/en/recipes/soup');
  });

  it('preview variant: no footer and the title is plain text', () => {
    mountApp('en', ticketList(createElement(RecipeTicket, { variant: 'preview', title: 'My draft', course: 'main', onToggleSave: () => undefined })));

    dc('recipe-ticket-title').should('have.text', 'My draft');
    dc('recipe-ticket-link').should('not.exist');
    dc('recipe-ticket-score').should('not.exist');
    dc('recipe-ticket-save').should('not.exist');
    dc('recipe-ticket-cook').should('not.exist');
  });

  it('unavailable: greyed out with the note, and the title is no longer a link', () => {
    mountApp('en', ticketList(createElement(RecipeTicket, { title: 'Gone soup', href: '/en/recipes/gone', course: 'main', unavailable: true })));

    dc('recipe-ticket-unavailable').should('have.text', t('en', 'recipeTicket.unavailable'));
    dc('recipe-ticket-link').should('not.exist');
    dc('recipe-ticket-title').should('have.text', 'Gone soup');
  });

  it('the skeleton is a hidden list item', () => {
    mountApp('en', createElement('ul', null, createElement(RecipeTicketSkeleton)));

    cy.get('li[aria-hidden="true"]').should('exist');
  });

  it('the save heart reports its state with aria-pressed and calls onToggleSave', () => {
    const onToggleSave = cy.stub().as('save');
    mountApp('en', ticketList(createElement(RecipeTicket, { title: 'Soup', href: '/en/recipes/soup', course: 'main', onToggleSave, saved: false })));

    dc('recipe-ticket-save').should('have.attr', 'aria-pressed', 'false').and('have.attr', 'aria-label', t('en', 'recipeCard.saveRecipe', { title: 'Soup' })).click();
    cy.get('@save').should('have.been.calledOnce');

    mountApp('en', ticketList(createElement(RecipeTicket, { title: 'Soup', href: '/en/recipes/soup', course: 'main', onToggleSave, saved: true })));
    dc('recipe-ticket-save').should('have.attr', 'aria-pressed', 'true').and('have.attr', 'aria-label', t('en', 'recipeCard.savedRecipe', { title: 'Soup' }));
  });

  it('shows "New" with no votes, the average with votes (the count is in the aria-label)', () => {
    mountApp('en', ticketList(createElement(RecipeTicket, { title: 'Soup', href: '/x', course: 'main', rating: { average: 0, count: 0 } })));
    dc('recipe-ticket-score').should('contain.text', t('en', 'recipeTicket.new')).and('have.attr', 'aria-label', t('en', 'recipeTicket.new'));

    mountApp('en', ticketList(createElement(RecipeTicket, { title: 'Soup', href: '/x', course: 'main', rating: { average: 4.26, count: 12 } })));
    dc('recipe-ticket-score').should('contain.text', '4.3').and('not.contain.text', '12');
    dc('recipe-ticket-score').should('have.attr', 'aria-label', t('en', 'recipeCard.rating', { average: '4.3', count: 12 }));
  });

  it('diets: two chips and a +N chip for the rest', () => {
    mountApp('en', ticketList(createElement(RecipeTicket, { title: 'Soup', href: '/x', course: 'main', diets: ['vegan', 'vegetarian', 'glutenFree', 'lactoseFree'] })));

    dc('recipe-ticket-diet').should('have.length', 2);
    dc('recipe-ticket-diet-more').should('have.text', '+2');
  });

  it('shows the web and machine-translated tags only when asked', () => {
    mountApp('en', ticketList(createElement(RecipeTicket, { title: 'Soup', href: '/x', course: 'main', isWebRecipe: true, isMachineTranslated: true })));
    dc('recipe-ticket-tag-web').should('have.text', t('en', 'tags.web'));
    dc('recipe-ticket-tag-translated').should('have.text', t('en', 'tags.autoTranslated'));

    mountApp('en', ticketList(createElement(RecipeTicket, { title: 'Soup', href: '/x', course: 'main' })));
    dc('recipe-ticket-tag-web').should('not.exist');
    dc('recipe-ticket-tag-translated').should('not.exist');
  });

  it('comments and the cook pill show when given and linked', () => {
    mountApp('en', ticketList(createElement(RecipeTicket, { title: 'Soup', href: '/x', course: 'main', commentCount: 3 })));

    dc('recipe-ticket-comments').should('have.attr', 'aria-label', t('en', 'recipeTicket.comments', { count: 3 }));
    dc('recipe-ticket-cook').should('contain.text', t('en', 'recipeTicket.cook')).and('have.attr', 'aria-hidden', 'true');
  });

  it('a real photo has the title as its alt text with intrinsic size; a missing one is the placeholder', () => {
    mountApp('en', ticketList(createElement(RecipeTicket, { title: 'Soup', href: '/x', course: 'main', imageUrl: GOOD_PHOTO })));
    dc('recipe-ticket-photo').should('have.attr', 'alt', 'Soup').and('have.attr', 'width', '480').and('have.attr', 'height', '480');

    mountApp('en', ticketList(createElement(RecipeTicket, { title: 'Soup', href: '/x', course: 'main' })));
    dc('recipe-ticket-photo').should('not.exist');
    dc('recipe-ticket-photo-placeholder').should('exist');
  });

  it('outside a rail the ticket has no tilt', () => {
    cy.viewport(1100, 800);
    mountApp('en', ticketList(createElement(RecipeTicket, { title: 'Soup', href: '/x', course: 'main' })));

    dc('recipe-ticket').should(($ticket) => {
      expect(getComputedStyle($ticket[0]!).transform).to.match(/^(none|matrix\(1, 0, 0, 1, 0, 0\))$/);
    });
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: the header names the course and the cook pill is translated`, () => {
      mountApp(lang, ticketList(createElement(RecipeTicket, { title: 'Soup', href: '/x', course: 'starter', index: 2 })));

      dc('recipe-ticket-header').should('contain.text', t(lang, 'course.starter')).and('contain.text', '#02');
      dc('recipe-ticket-cook').should('have.text', t(lang, 'recipeTicket.cook'));
    });
  });
});

describe('MenuTicket', () => {
  const courses: MenuTicketCourse[] = [
    { course: 'starter', title: 'Tomato soup', href: '/en/recipes/tomato-soup', minutes: 20, seed: 'tomato-soup' },
    { course: 'main', title: 'Pasta', href: '/en/recipes/pasta', minutes: 35, seed: 'pasta', borrowed: true },
    { course: 'dessert', title: 'Tiramisu', href: '/en/recipes/tiramisu', minutes: 40, seed: 'tiramisu' },
  ];

  function mountMenu(props: Partial<Parameters<typeof MenuTicket>[0]> = {}) {
    mountApp(
      'en',
      ticketList(createElement(MenuTicket, { index: 2, title: 'Italian menu', courses, totalMinutes: 95, missing: [], ...props })),
    );
  }

  it('has three course rows with links, the header number and the totals line', () => {
    mountMenu();

    dc('menu-ticket-header').should('contain.text', t('en', 'menuTicket.header', { n: 2 }));
    dc('menu-ticket-title').should('have.text', 'Italian menu');
    (['starter', 'main', 'dessert'] as const).forEach((course) => {
      dc(`menu-ticket-course-${course}`).should('contain.text', t('en', `course.${course}`));
    });
    dc('menu-ticket-recipe').should('have.length', 3);
    dc('menu-ticket-recipe').first().should('have.attr', 'href', '/en/recipes/tomato-soup');
    dc('menu-ticket-total').should('contain.text', '1');
  });

  it('shows the borrowed note only on the borrowed course', () => {
    mountMenu();

    dc('menu-ticket-borrowed').should('have.length', 1).and('have.text', t('en', 'results.borrowed'));
    dc('menu-ticket-course-main').find('[data-cy="menu-ticket-borrowed"]').should('exist');
  });

  it('"Nothing missing" has no add-missing action; missing items show them and the action', () => {
    const footer = createElement('button', { type: 'button', 'data-cy': 'add-missing' }, 'Add missing');
    mountMenu({ missing: [], footerAction: footer });
    dc('menu-ticket-missing').should('contain.text', t('en', 'recipeCard.nothingMissing'));
    dc('add-missing').should('not.exist');

    mountMenu({ missing: ['Basil', 'Eggs'], footerAction: footer });
    dc('menu-ticket-missing').should('contain.text', 'Basil, Eggs');
    dc('add-missing').should('be.visible');
  });

  it('the slots for save and plan render, and the cook link is present with cookHref and absent without it', () => {
    mountMenu({
      saveAction: createElement('button', { type: 'button', 'data-cy': 'menu-ticket-save' }, 'Save'),
      planAction: createElement('button', { type: 'button', 'data-cy': 'menu-ticket-plan' }, 'Plan'),
      cookHref: '/en/recipes/pasta',
    });
    dc('menu-ticket-save-slot').find('[data-cy="menu-ticket-save"]').should('exist');
    dc('menu-ticket-plan-slot').find('[data-cy="menu-ticket-plan"]').should('exist');
    dc('menu-ticket-cook').should('have.attr', 'href', '/en/recipes/pasta').and('contain.text', t('en', 'menuTicket.cookMenu'));

    mountMenu({ saveAction: createElement('button', { type: 'button' }, 'Save') });
    dc('menu-ticket-cook').should('not.exist');
  });

  it('a course whose recipe is gone is plain text, not a link', () => {
    mountMenu({ courses: [courses[0]!, { ...courses[1]!, gone: true }, courses[2]!] });

    dc('menu-ticket-gone').should('have.text', 'Pasta');
    dc('menu-ticket-recipe').should('have.length', 2);
  });

  it('unavailable: course titles are not links and no actions are shown', () => {
    mountMenu({ unavailable: true, cookHref: '/x', saveAction: createElement('button', { type: 'button' }, 'Save') });

    dc('menu-ticket-recipe').should('not.exist');
    dc('menu-ticket-cook').should('not.exist');
    dc('menu-ticket-save-slot').should('not.exist');
  });

  it('the photo strip is decorative and has one photo per course', () => {
    mountMenu();

    dc('menu-ticket-photos').should('have.attr', 'aria-hidden', 'true');
    dc('menu-ticket-photos').find('li').should('have.length', 3);
  });
});

describe('photo fallback (useImageFallback)', () => {
  beforeEach(() => {
    cy.intercept({ pathname: '/missing-photo.webp' }, { statusCode: 404, body: 'not found' }).as('missing');
  });

  it('a ticket with a 404 photo shows the placeholder, with no broken image left in the DOM', () => {
    mountApp('en', ticketList(createElement(RecipeTicket, { title: 'Soup', href: '/x', course: 'main', imageUrl: '/missing-photo.webp' })));

    cy.wait('@missing');
    dc('recipe-ticket-photo-placeholder').should('exist');
    dc('recipe-ticket-photo').should('not.exist');
    cy.get('[data-cy="recipe-ticket"] img[src="/missing-photo.webp"]').should('not.exist');
  });

  it('a card with a 404 photo shows the placeholder and its course chip', () => {
    mountApp('en', createElement(RecipeCard, { title: 'Soup', href: '/en/recipes/soup', course: 'main', imageUrl: '/missing-photo.webp' }));

    cy.wait('@missing');
    dc('recipe-card-no-photo').should('exist');
    dc('recipe-card-photo').should('not.exist');
    dc('recipe-card-no-photo-course').should('have.text', t('en', 'course.main'));
  });

  it('a menu ticket with a 404 photo shows the placeholder for that course', () => {
    mountApp(
      'en',
      ticketList(
        createElement(MenuTicket, {
          index: 1,
          title: 'Menu',
          totalMinutes: 60,
          missing: [],
          courses: [{ course: 'main', title: 'Pasta', href: '/x', minutes: 30, seed: 'pasta', imageUrl: '/missing-photo.webp' }],
        }),
      ),
    );

    cy.wait('@missing');
    dc('menu-ticket-photo-main-placeholder').should('exist');
    dc('menu-ticket-photo-main').should('not.exist');
  });

  it('when another image is given after a failure, the new photo is tried again', () => {
    mountApp('en', ticketList(createElement(RecipeTicket, { title: 'Soup', href: '/x', course: 'main', imageUrl: '/missing-photo.webp' })));
    cy.wait('@missing');
    dc('recipe-ticket-photo-placeholder').should('exist');

    mountApp('en', ticketList(createElement(RecipeTicket, { title: 'Soup', href: '/x', course: 'main', imageUrl: GOOD_PHOTO })));

    dc('recipe-ticket-photo').should('have.attr', 'src', GOOD_PHOTO);
  });
});

describe('RecipeCard photo and diets', () => {
  it('the photo alt is the title, with the intrinsic size', () => {
    mountApp('en', createElement(RecipeCard, { title: 'Soup', href: '/x', course: 'main', imageUrl: GOOD_PHOTO }));

    dc('recipe-card-photo').should('have.attr', 'alt', 'Soup').and('have.attr', 'width', '480').and('have.attr', 'height', '480');
  });

  it('diet chips show two and then +N', () => {
    mountApp('en', createElement(RecipeCard, { title: 'Soup', href: '/x', course: 'main', diets: ['vegan', 'vegetarian', 'glutenFree'] }));

    dc('recipe-card-diet').should('have.length', 2);
    dc('recipe-card-diet-more').should('have.text', '+1');
  });

  it('the compact variant is a horizontal layout: the photo sits left of the title', () => {
    mountApp('en', createElement('div', { style: { width: 420 } }, createElement(RecipeCard, { variant: 'compact', title: 'Soup', href: '/x', course: 'main', imageUrl: GOOD_PHOTO })));

    dc('recipe-card-photo').then(($photo) => {
      const photo = $photo[0]!.getBoundingClientRect();
      dc('recipe-card-title').should(($title) => {
        const title = $title[0]!.getBoundingClientRect();
        expect(photo.right, 'photo ends before the title').to.be.at.most(title.left + 1);
      });
    });
  });
});
