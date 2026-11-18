// The guest "Cooking time" filter: pick it on the landing page, keep it on the fridge and results pages, send the right
// bounds, and the empty state with its Widen / Clear actions. Real app, real API and seeded database; only the empty
// state stubs the suggestions answer (the seeded catalogue cannot be made to return nothing on demand).
import { SIX_PRODUCTS, THREE_PRODUCTS } from '../support/e2eData';
import { LANGS, t, type Lang } from '../support/i18n';

const STORAGE_KEY = 'ff.cookingTime';

interface SuggestionsBody {
  items: unknown[];
  minMinutes?: number;
  maxMinutes?: number;
}

interface SuggestionsAnswer {
  gate: string;
  recipes: { minutes: number }[];
  menus: Record<'starter' | 'main' | 'dessert', { minutes: number }>[];
}

type Bucket = 'any' | '15' | '30' | '60' | '120' | 'over120';

/** Picks a bucket in the filter group `group` (the radio input sits invisibly over its pill). */
function pick(group: string, bucket: Bucket) {
  cy.dataCy(group).find(`[data-cy="cooking-time-option-${bucket}"]`).check({ force: true });
}

function expectChecked(group: string, bucket: Bucket) {
  cy.dataCy(group).find(`[data-cy="cooking-time-option-${bucket}"]`).should('be.checked');
  cy.dataCy(group).find('input[type="radio"]:checked').should('have.length', 1);
}

/** The bounds of the next suggestions request: asserts the keys that must be absent really are not sent. */
function expectRequest(alias: `@${string}`, bounds: { minMinutes?: number; maxMinutes?: number }) {
  return cy.wait<SuggestionsBody, SuggestionsAnswer>(alias).then(({ request, response }) => {
    expect(request.body.minMinutes, 'minMinutes').to.equal(bounds.minMinutes);
    expect(request.body.maxMinutes, 'maxMinutes').to.equal(bounds.maxMinutes);
    if (bounds.minMinutes === undefined) expect(request.body, 'no minMinutes key').to.not.have.property('minMinutes');
    if (bounds.maxMinutes === undefined) expect(request.body, 'no maxMinutes key').to.not.have.property('maxMinutes');
    expect(response?.statusCode, 'status').to.equal(200);
    return response?.body as SuggestionsAnswer;
  });
}

function emptyAnswer(gate: 'recipes' | 'recipesAndMenus' = 'recipes') {
  return { statusCode: 200, body: { gate, productCount: 3, source: 'local', recipes: [], menus: [], ignoredProductIds: [] } };
}

function allMinutesWithin(answer: SuggestionsAnswer, within: { min?: number; max?: number }) {
  const minutes = [
    ...answer.recipes.map((recipe) => recipe.minutes),
    ...answer.menus.flatMap((menu) => [menu.starter.minutes, menu.main.minutes, menu.dessert.minutes]),
  ];
  minutes.forEach((value) => {
    expect(value, `a result of ${value} min`).to.be.greaterThan(0);
    if (within.min !== undefined) expect(value).to.be.at.least(within.min);
    if (within.max !== undefined) expect(value).to.be.at.most(within.max);
  });
  return minutes.length;
}

describe('Cooking time: landing → fridge → results', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: pick "up to 30 min" on the landing page → the fridge shows it, a reload keeps it, and Find recipes sends maxMinutes 30 only`, () => {
      cy.intercept('POST', '/api/v1/suggestions').as('suggest');
      cy.visit(`/${lang}`);
      cy.dataCy('landing').should('be.visible');
      expectChecked('landing-cooking-time', 'any');
      cy.dataCy('landing-cooking-time').should('have.attr', 'aria-label', t(lang, 'cookingTime.label'));

      pick('landing-cooking-time', '30');
      cy.dataCy('landing-cta').click();

      cy.location('pathname').should('eq', `/${lang}/fridge`);
      expectChecked('fridge-cooking-time', '30');
      cy.reload();
      expectChecked('fridge-cooking-time', '30');
      cy.window().then((win) => {
        expect(JSON.parse(win.localStorage.getItem(STORAGE_KEY) ?? 'null')).to.deep.equal({ v: 1, data: '30' });
      });

      cy.addProducts(lang, SIX_PRODUCTS);
      cy.dataCy('fridge-find').click();

      cy.location('pathname').should('eq', `/${lang}/recipes`);
      expectChecked('results-cooking-time', '30');
      expectRequest('@suggest', { maxMinutes: 30 }).then((answer) => {
        expect(allMinutesWithin(answer, { max: 30 }), 'results in range').to.be.greaterThan(0);
      });
      cy.dataCy('results-recipe').should('have.length.greaterThan', 0);
      cy.dataCy('results-time-empty').should('not.exist');
    });
  });

  it('the choice made on the fridge page is the one the results page starts with, and a bucket can be changed back to any', () => {
    cy.intercept('POST', '/api/v1/suggestions').as('suggest');
    cy.visitWithFridge('/en/fridge', 'en', SIX_PRODUCTS);

    pick('fridge-cooking-time', '60');
    cy.dataCy('fridge-find').click();

    expectChecked('results-cooking-time', '60');
    expectRequest('@suggest', { maxMinutes: 60 });
    pick('results-cooking-time', 'any');
    expectRequest('@suggest', {});
    cy.window().then((win) => {
      expect(win.localStorage.getItem(STORAGE_KEY), '"any" is not stored').to.equal(null);
    });
    cy.dataCy('header-nav-fridge').click();
    expectChecked('fridge-cooking-time', 'any');
  });

  it('results: changing the time refetches with the new bounds (15, 120 → maxMinutes only, over120 → minMinutes 121 only)', () => {
    cy.intercept('POST', '/api/v1/suggestions').as('suggest');
    cy.visitWithFridge('/en/recipes', 'en', SIX_PRODUCTS);
    expectChecked('results-cooking-time', 'any');
    expectRequest('@suggest', {});

    pick('results-cooking-time', '15');
    expectRequest('@suggest', { maxMinutes: 15 }).then((answer) => {
      allMinutesWithin(answer, { max: 15 });
    });

    pick('results-cooking-time', '120');
    expectRequest('@suggest', { maxMinutes: 120 });

    pick('results-cooking-time', 'over120');
    expectRequest('@suggest', { minMinutes: 121 }).then((answer) => {
      allMinutesWithin(answer, { min: 121 });
    });

    // Back to a bucket already fetched: the cached answer is shown, no new request is needed.
    pick('results-cooking-time', 'any');
    expectChecked('results-cooking-time', 'any');
    cy.dataCy('results-recipe').should('have.length', 3);
    cy.dataCy('results-time-empty').should('not.exist');
  });

  it('results: choosing "any" on a fresh page load sends no bounds at all', () => {
    cy.intercept('POST', '/api/v1/suggestions').as('suggest');
    cy.visitWithFridge('/en/recipes', 'en', SIX_PRODUCTS);
    // Settle the page-load request first: picking before it is sent makes the very first request already carry 30.
    expectRequest('@suggest', {});
    cy.dataCy('results-recipe').should('have.length.greaterThan', 0);
    pick('results-cooking-time', '30');
    expectRequest('@suggest', { maxMinutes: 30 });

    cy.reload();
    expectRequest('@suggest', { maxMinutes: 30 });
    cy.dataCy('results-recipe').should('have.length.greaterThan', 0);
    pick('results-cooking-time', 'any');

    expectRequest('@suggest', {});
    cy.dataCy('results-recipe').should('have.length', 3);
  });

  it('results: a bound that the catalogue cannot meet is answered by the real API with the empty state', () => {
    cy.intercept('POST', '/api/v1/suggestions').as('suggest');
    cy.visitWithFridge('/en/recipes', 'en', SIX_PRODUCTS);
    cy.wait('@suggest');

    pick('results-cooking-time', 'over120');

    expectRequest('@suggest', { minMinutes: 121 });
    cy.dataCy('results-time-empty').should('be.visible');
    cy.dataCy('results-recipe').should('not.exist');
  });

  it('results: the time filter stays after a reload of the results page', () => {
    cy.visitWithFridge('/en/recipes', 'en', SIX_PRODUCTS);
    pick('results-cooking-time', '30');

    cy.reload();

    expectChecked('results-cooking-time', '30');
  });

  it('fewer than 3 products is still the hint, with or without a time', () => {
    cy.intercept('POST', '/api/v1/suggestions').as('suggest');
    cy.visitWithFridge('/en/recipes', 'en', ['egg', 'potato']);
    cy.wait('@suggest');

    pick('results-cooking-time', '15');

    expectRequest('@suggest', { maxMinutes: 15 }).then((answer) => {
      expect(answer.gate).to.equal('hint');
    });
    cy.dataCy('results-hint').should('be.visible');
    cy.dataCy('results-time-empty').should('not.exist');
  });

  it('a stored cooking time that is not a bucket is ignored → any', () => {
    cy.visit('/en', {
      onBeforeLoad(win) {
        win.localStorage.setItem(STORAGE_KEY, JSON.stringify({ v: 1, data: '45' }));
      },
    });

    expectChecked('landing-cooking-time', 'any');
  });
});

describe('Cooking time: the empty state', () => {
  beforeEach(() => {
    cy.intercept('POST', '/api/v1/suggestions', emptyAnswer()).as('suggest');
  });

  LANGS.forEach((lang: Lang) => {
    it(`/${lang}: no recipes and a time set → "no recipes fit" naming the time, with Widen and Show any time`, () => {
      cy.visitWithFridge(`/${lang}/recipes`, lang, THREE_PRODUCTS);
      cy.wait('@suggest');
      cy.dataCy('results-time-empty').should('not.exist');

      pick('results-cooking-time', '30');

      cy.dataCy('results-time-empty').should('be.visible');
      cy.dataCy('results-time-empty').should('contain.text', t(lang, 'cookingTime.emptyTitle', { time: t(lang, 'cookingTime.option.30') }));
      cy.dataCy('results-time-empty').should('contain.text', t(lang, 'cookingTime.emptyBody'));
      cy.dataCy('results-time-widen').should('have.text', t(lang, 'cookingTime.widen', { time: t(lang, 'cookingTime.option.60') }));
      cy.dataCy('results-time-clear').should('have.text', t(lang, 'cookingTime.clear'));
      cy.dataCy('results-recipe').should('not.exist');
    });
  });

  it('not shown when no time is set, even with no recipes', () => {
    cy.visitWithFridge('/en/recipes', 'en', THREE_PRODUCTS);
    cy.wait('@suggest');

    cy.dataCy('results-recipes').should('be.visible');
    cy.dataCy('results-time-empty').should('not.exist');
  });

  it('Widen moves to the next bucket and refetches: 15 → 30 → 60 → 120, and 120 has no Widen button', () => {
    cy.visitWithFridge('/en/recipes', 'en', THREE_PRODUCTS);
    cy.wait('@suggest');
    pick('results-cooking-time', '15');
    expectRequest('@suggest', { maxMinutes: 15 });

    cy.dataCy('results-time-widen').should('have.text', t('en', 'cookingTime.widen', { time: t('en', 'cookingTime.option.30') })).click();
    expectChecked('results-cooking-time', '30');
    expectRequest('@suggest', { maxMinutes: 30 });

    cy.dataCy('results-time-widen').should('have.text', t('en', 'cookingTime.widen', { time: t('en', 'cookingTime.option.60') })).click();
    expectChecked('results-cooking-time', '60');
    expectRequest('@suggest', { maxMinutes: 60 });

    cy.dataCy('results-time-widen').should('have.text', t('en', 'cookingTime.widen', { time: t('en', 'cookingTime.option.120') })).click();
    expectChecked('results-cooking-time', '120');
    expectRequest('@suggest', { maxMinutes: 120 });

    cy.dataCy('results-time-empty').should('be.visible');
    cy.dataCy('results-time-widen').should('not.exist');
    cy.dataCy('results-time-clear').should('be.visible');
  });

  /**
   * Opens the results page with the time already saved, so the first request carries it and "any" is not cached yet
   * (the query cache keeps answers for a minute: going back to a bucket seen on the same page load sends no request).
   */
  function visitResultsAt(bucket: Bucket, bounds: { minMinutes?: number; maxMinutes?: number }) {
    cy.visitWithFridge('/en/recipes', 'en', THREE_PRODUCTS);
    cy.wait('@suggest');
    pick('results-cooking-time', bucket);
    expectRequest('@suggest', bounds);
    cy.reload();
    expectRequest('@suggest', bounds);
  }

  it('over120: no Widen button, and Show any time clears both bounds', () => {
    visitResultsAt('over120', { minMinutes: 121 });

    cy.dataCy('results-time-empty').should('be.visible');
    cy.dataCy('results-time-widen').should('not.exist');
    cy.dataCy('results-time-clear').click();

    expectChecked('results-cooking-time', 'any');
    expectRequest('@suggest', {});
    cy.dataCy('results-time-empty').should('not.exist');
    cy.window().then((win) => {
      expect(win.localStorage.getItem(STORAGE_KEY)).to.equal(null);
    });
  });

  it('Show any time from a bounded bucket goes to any (not to the next bucket)', () => {
    visitResultsAt('30', { maxMinutes: 30 });

    cy.dataCy('results-time-clear').click();

    expectChecked('results-cooking-time', 'any');
    expectRequest('@suggest', {});
    cy.dataCy('results-time-empty').should('not.exist');
  });

  it('the empty state also shows when the gate allows menus', () => {
    cy.intercept('POST', '/api/v1/suggestions', emptyAnswer('recipesAndMenus')).as('suggest');
    cy.visitWithFridge('/en/recipes', 'en', SIX_PRODUCTS);
    cy.wait('@suggest');

    pick('results-cooking-time', '15');

    cy.dataCy('results-time-empty').should('be.visible');
    cy.dataCy('results-menus').should('not.exist');
  });

  it('the empty state passes axe and fits a 390 px phone', () => {
    cy.viewport(390, 844);
    cy.visitWithFridge('/en/recipes', 'en', THREE_PRODUCTS);
    cy.wait('@suggest');
    pick('results-cooking-time', '30');

    cy.dataCy('results-time-empty').should('be.visible');
    cy.document().then((doc) => {
      expect(doc.documentElement.scrollWidth, 'page width').to.be.at.most(390);
    });
    cy.checkPageA11y();
  });
});
