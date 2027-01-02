// The W12b UI review fixes, as regression guards: route titles (no "Page not found" on real routes), exact aria-current,
// planner day buttons whose accessible name starts with their visible text (WCAG 2.5.3), the compact Suggestions page on a
// phone, and the landing page's mobile order (product field before the image). Owner: qa-test.
import { apiLogin, signInThroughForm } from '../support/auth';
import { E2E_PRO, SIX_PRODUCTS } from '../support/e2eData';
import { LANGS, t } from '../support/i18n';
import { freshAccount, recipeAt } from '../support/shoppingListApi';

const PHONE = [390, 844] as const;

function expectNoSideScroll(width: number) {
  cy.document().then((doc) => {
    expect(doc.documentElement.scrollWidth, 'page width').to.be.at.most(width);
  });
}

describe('Route titles', () => {
  LANGS.forEach((lang) => {
    [
      ['/shopping-list', 'routeTitle.shoppingList'],
      ['/fridge/snap', 'routeTitle.snap'],
    ].forEach(([path, key]) => {
      it(`/${lang}${path}: the title is the route's own, never "Page not found"`, () => {
        cy.visit(`/${lang}${path}`);

        cy.title().should('contain', t(lang, key as string));
        cy.title().should('not.contain', t(lang, 'routeTitle.notFound'));
      });
    });
  });
});

describe('Navigation: aria-current', () => {
  it('the recipes link is current on /recipes only, not on a recipe page', () => {
    cy.visit('/en/recipes');
    cy.dataCy('header-nav-recipes').should('have.attr', 'aria-current', 'page');

    cy.visit('/en/recipes/greek-salad');
    cy.dataCy('recipe-page').should('be.visible');
    cy.dataCy('header-nav-recipes').should('not.have.attr', 'aria-current');
  });

  it('the hubs link is current on a hub page', () => {
    cy.visit('/en/recipes/course/main');

    cy.dataCy('hub-course-page').should('be.visible');
    cy.dataCy('header-nav-hubs').should('have.attr', 'aria-current', 'page');
    cy.dataCy('header-nav-recipes').should('not.have.attr', 'aria-current');
  });
});

describe('Planner day buttons: the accessible name starts with the visible text', () => {
  let token = '';

  beforeEach(() => {
    freshAccount(E2E_PRO).then((accessToken) => {
      token = accessToken;
    });
  });

  afterEach(() => {
    apiLogin(E2E_PRO).then((fresh) => {
      recipeAt('greek-salad').then((recipe) => {
        cy.request({ method: 'DELETE', url: `/api/v1/me/saved-recipes/${recipe.id}`, headers: { Authorization: `Bearer ${fresh}` } });
      });
    });
  });

  const startsWithVisibleText = ($buttons: JQuery<HTMLElement>) => {
    expect($buttons.length, 'day buttons').to.be.greaterThan(0);
    $buttons.each((_index, button) => {
      const visible = (button.textContent ?? '').replace(/\s+/g, '');
      const name = (button.getAttribute('aria-label') ?? '').replace(/\s+/g, '');
      expect(visible, 'visible text').not.to.equal('');
      expect(name.startsWith(visible), `"${button.getAttribute('aria-label') ?? ''}" starts with "${button.textContent ?? ''}"`).to.equal(true);
    });
  };

  it('the week matrix (desktop)', () => {
    expect(token, 'signed in').to.not.equal('');
    signInThroughForm('en', E2E_PRO);
    cy.visit('/en/dashboard?tab=planner&view=week');

    cy.dataCy('kitchen-planner-day-open').should('have.length', 7).then(startsWithVisibleText);
  });

  it('the day strip (390 px)', () => {
    cy.viewport(...PHONE);
    signInThroughForm('en', E2E_PRO);
    cy.visit('/en/dashboard?tab=planner&view=week');

    cy.dataCy('kitchen-planner-strip-day').should('have.length', 7).then(startsWithVisibleText);
  });
});

describe('Suggestions at 390 px (compact)', () => {
  beforeEach(() => {
    cy.viewport(...PHONE);
  });

  it('no sideways scroll, the filters are there and usable, and the ticket photo is left of its text', () => {
    cy.visitWithFridge('/en/recipes', 'en', SIX_PRODUCTS);
    cy.dataCy('results-recipe').should('have.length.greaterThan', 0);

    expectNoSideScroll(PHONE[0]);

    cy.dataCy('results-filters').should('exist').scrollIntoView().should('be.visible');
    // The chips are labels around visually hidden inputs; a row wider than the phone scrolls inside its box, never the page.
    cy.dataCy('results-cooking-time').find('input[type="radio"]').should('have.length.greaterThan', 1);
    cy.dataCy('results-diets').find('input[type="checkbox"]').should('have.length.greaterThan', 1);
    cy.dataCy('results-filters').find('label').first().should('be.visible');
    cy.dataCy('results-diets').find('label').last().scrollIntoView();
    expectNoSideScroll(PHONE[0]);
    cy.dataCy('results-diets').find('label').last().then(($chip) => {
      const box = $chip[0]?.getBoundingClientRect();
      expect(box?.height, 'chip tap target').to.be.at.least(44);
    });

    // The seed recipes have no photo, so the ticket shows its placeholder (`...-photo-placeholder`); a real photo is `...-photo`.
    cy.get('[data-cy="results-recipe-photo"], [data-cy="results-recipe-photo-placeholder"]').first().then(($photo) => {
      cy.dataCy('results-recipe-title').first().then(($title) => {
        const photo = $photo[0]?.getBoundingClientRect();
        const title = $title[0]?.getBoundingClientRect();
        expect(photo, 'photo box').to.exist;
        expect(title, 'title box').to.exist;
        expect(photo?.right, 'the photo ends before the title starts (row layout)').to.be.at.most((title?.left ?? 0) + 1);
        expect(photo?.width, 'photo is a thumbnail, not full width').to.be.lessThan(PHONE[0] * 0.6);
      });
    });
    expectNoSideScroll(PHONE[0]);
  });
});

describe('Landing page on a phone', () => {
  it('390 px: the product field comes before the picture of the cook, in the DOM and on screen', () => {
    cy.viewport(...PHONE);
    cy.visit('/en');
    cy.dataCy('landing-hero').should('be.visible');

    cy.dataCy('landing-product').then(($field) => {
      cy.dataCy('landing-fridge-image-link').then(($image) => {
        const field = $field[0] as HTMLElement;
        const image = $image[0] as HTMLElement;
        expect(field.compareDocumentPosition(image) & Node.DOCUMENT_POSITION_FOLLOWING, 'the field precedes the image in the DOM').to.not.equal(0);
        expect(field.getBoundingClientRect().top, 'the field is above the image').to.be.lessThan(image.getBoundingClientRect().top);
      });
    });
    cy.dataCy('landing-title').then(($title) => {
      cy.dataCy('landing-product').then(($field) => {
        expect(($title[0] as HTMLElement).getBoundingClientRect().top, 'the headline is first').to.be.lessThan(($field[0] as HTMLElement).getBoundingClientRect().top);
      });
    });
    expectNoSideScroll(PHONE[0]);
  });
});
