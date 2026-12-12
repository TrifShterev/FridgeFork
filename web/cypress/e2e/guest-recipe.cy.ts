// The recipe page for a guest: ingredient tags, numbered steps, the servings stepper (which re-queries the API),
// and the plans gate (?gate=save) when the guest taps Save anywhere.
import { POTATO_EGG_RECIPE, PRODUCTS, SIX_PRODUCTS, THREE_PRODUCTS } from '../support/e2eData';
import { LANGS, t, type Lang } from '../support/i18n';

const RECIPE_PATH = (lang: Lang) => `/${lang}/recipes/${POTATO_EGG_RECIPE.slug}`;

/** The amount text of the ingredient row whose name contains `name`. */
function amountOf(name: string) {
  return cy.contains('[data-cy="recipe-ingredient"]', name).find('[data-cy="recipe-ingredient-amount"]');
}

describe('Guest recipe page', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: ingredients are tagged In fridge / Pantry / Missing and the method is numbered`, () => {
      cy.visitWithFridge(RECIPE_PATH(lang), lang, THREE_PRODUCTS);

      cy.dataCy('recipe-title').should('have.text', POTATO_EGG_RECIPE.titles[lang]);
      cy.dataCy('recipe-fact-servings').should('contain.text', String(POTATO_EGG_RECIPE.baseServings));
      // Potato, egg and sirene are in the fridge; salt, pepper and oil are pantry staples; the onion is missing.
      cy.contains('[data-cy="recipe-ingredient"]', PRODUCTS.potato[lang]).find('[data-cy="recipe-ingredient-in-fridge"]')
        .should('have.text', t(lang, 'recipe.inYourFridge'));
      cy.contains('[data-cy="recipe-ingredient"]', PRODUCTS.egg[lang]).find('[data-cy="recipe-ingredient-in-fridge"]').should('exist');
      cy.contains('[data-cy="recipe-ingredient"]', PRODUCTS.sirene[lang]).find('[data-cy="recipe-ingredient-in-fridge"]').should('exist');
      cy.contains('[data-cy="recipe-ingredient"]', PRODUCTS.onion[lang]).find('[data-cy="recipe-ingredient-missing"]')
        .should('have.text', t(lang, 'tags.missing'));
      cy.dataCy('recipe-ingredient-pantry').should('have.length.greaterThan', 0).first().should('have.text', t(lang, 'tags.pantry'));
      cy.dataCy('recipe-ingredient-in-fridge').should('have.length', 3);
      cy.dataCy('recipe-uses').should('have.text', t(lang, 'recipeCard.uses', { count: 3 }));
      // "To taste" ingredients show the word, not an amount.
      cy.contains('[data-cy="recipe-ingredient"]', PRODUCTS.egg[lang]).should('exist');
      cy.dataCy('recipe-ingredient-amount').filter(`:contains("${t(lang, 'unit.toTaste')}")`).should('have.length.greaterThan', 0);

      // Numbered method: the numbers run 1..n in order.
      cy.dataCy('recipe-step').should('have.length.greaterThan', 1);
      cy.dataCy('recipe-step').each(($step, index) => {
        expect($step.find('span').first().text().trim()).to.eq(String(index + 1));
        expect($step.find('p').text().trim()).to.not.be.empty;
      });
    });
  });

  it('the same recipe without the products → every non-staple ingredient is Missing, nothing is In fridge', () => {
    cy.visit(RECIPE_PATH('en'));

    cy.dataCy('recipe-ingredient-in-fridge').should('not.exist');
    cy.dataCy('recipe-uses').should('not.exist');
    cy.dataCy('recipe-ingredient-missing').should('have.length.greaterThan', 0);
    cy.dataCy('recipe-ingredient-pantry').should('have.length.greaterThan', 0);
  });

  it('plain text only → recipe text is shown as text, with no markup elements inside the steps', () => {
    cy.visit(RECIPE_PATH('en'));

    cy.dataCy('recipe-method').find('script, iframe, img, a').should('not.exist');
  });

  it('the page has no source link; the diet pills are exactly the diets of the API response', () => {
    cy.request<{ diets: string[] }>('/api/v1/recipes/' + POTATO_EGG_RECIPE.slug).then(({ body }) => {
      expect(body.diets, 'diets in the API response').to.be.an('array');
      cy.visit(RECIPE_PATH('en'));
      cy.dataCy('recipe-title').should('be.visible');

      // The source link was replaced by the diet pills: it must never come back. The seed classifies the recipe, so the pills show.
      cy.dataCy('recipe-source').should('not.exist');
      if (body.diets.length === 0) cy.dataCy('recipe-diets').should('not.exist');
      else cy.dataCy('recipe-diets').find('li').should('have.length', body.diets.length);
    });
  });

  it('an unknown recipe → an error page with a way back, not a blank screen', () => {
    cy.visit('/en/recipes/there-is-no-such-recipe');

    cy.dataCy('not-found').should('be.visible');
    cy.dataCy('not-found-title').should('have.text', t('en', 'notFound.title'));
    cy.dataCy('not-found-home').should('have.attr', 'href', '/en');
  });
});

describe('Recipe diet pills', () => {
  // The e2e seed does not classify products, so the real API sends `diets: []`. The response is passed through the real
  // API and only its `diets` is replaced, to see the pills on the real page in every language.
  const DIETS = ['vegetarian', 'glutenFree', 'mediterranean'] as const;

  function withDiets(diets: readonly string[]) {
    cy.intercept({ method: 'GET', pathname: `/api/v1/recipes/${POTATO_EGG_RECIPE.slug}` }, (req) => {
      // The API sends an ETag: without this a repeat visit is answered 304 with no body to edit, and the page hangs.
      delete req.headers['if-none-match'];
      delete req.headers['if-modified-since'];
      req.continue((res) => {
        (res.body as { diets: string[] }).diets = [...diets];
      });
    }).as('recipe');
  }

  LANGS.forEach((lang) => {
    it(`/${lang}: a pill per diet, in the API's order, labelled in the page language`, () => {
      withDiets(DIETS);
      cy.visit(RECIPE_PATH(lang));

      cy.dataCy('recipe-diets').should('be.visible');
      cy.dataCy('recipe-diets').find('li').should('have.length', DIETS.length);
      DIETS.forEach((diet, index) => {
        cy.dataCy('recipe-diets').find('li').eq(index).should('have.attr', 'data-cy', `recipe-diet-${diet}`);
        cy.dataCy(`recipe-diet-${diet}`).should('contain.text', t(lang, `diets.${diet}.title`));
      });
      cy.dataCy('recipe-diet-vegan').should('not.exist');
      cy.dataCy('recipe-source').should('not.exist');
    });
  });

  it('the pills are not interactive: no link, button or tab stop, and a click changes nothing', () => {
    withDiets(DIETS);
    cy.visit(RECIPE_PATH('en'));
    cy.dataCy('recipe-diets').should('be.visible');

    cy.dataCy('recipe-diets').find('a, button, input, [tabindex], [role="button"], [role="link"]').should('not.exist');
    cy.dataCy('recipe-diet-vegetarian').click();
    cy.location('pathname').should('eq', RECIPE_PATH('en'));
    cy.dataCy('recipe-diets').find('li').should('have.length', DIETS.length);
  });

  it('a recipe the API sends without diets shows no pills', () => {
    withDiets([]);
    cy.visit(RECIPE_PATH('en'));

    cy.dataCy('recipe-title').should('be.visible');
    cy.dataCy('recipe-diets').should('not.exist');
    cy.dataCy('diet-allergy-note').should('not.exist');
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: the allergy note follows the pills when the recipe has diets`, () => {
      withDiets(DIETS);
      cy.visit(RECIPE_PATH(lang));

      cy.dataCy('recipe-diets').should('be.visible');
      cy.dataCy('diet-allergy-note').should('be.visible').and('have.text', t(lang, 'diets.allergyNote'));
      cy.dataCy('recipe-diets').next().should('have.attr', 'data-cy', 'diet-allergy-note');
    });
  });

  it('the diets disclaimer of the diets page is unchanged by the recipe note', () => {
    cy.visit('/en/diets');

    cy.dataCy('diets-disclaimer').should('have.text', t('en', 'diets.disclaimer'));
    cy.dataCy('diet-allergy-note').should('have.length', 1);
  });
});

describe('Servings stepper', () => {
  it('+ and - re-query the API and rescale the amounts; "to taste" and whole eggs behave', () => {
    // One alias per servings value: clicks within the debounce window produce a single request for the final value.
    cy.intercept({ method: 'GET', pathname: /^\/api\/v1\/recipes\//, query: { servings: '6' } }).as('servings6');
    cy.intercept({ method: 'GET', pathname: /^\/api\/v1\/recipes\//, query: { servings: '1' } }).as('servings1');
    cy.visitWithFridge(RECIPE_PATH('en'), 'en', THREE_PRODUCTS);

    cy.dataCy('recipe-servings-value').should('have.text', t('en', 'recipeCard.servings', { count: 3 }));
    amountOf(PRODUCTS.egg.en).should('have.text', '3');
    amountOf(PRODUCTS.potato.en).invoke('text').then((potatoAtThree) => {
      // 3 -> 6 servings: the request carries ?servings=6 and eggs double.
      cy.dataCy('recipe-servings-increment').click().click().click();
      cy.dataCy('recipe-servings-value').should('have.text', t('en', 'recipeCard.servings', { count: 6 }));
      cy.dataCy('recipe-fact-servings').should('contain.text', '6');
      cy.wait('@servings6');
      amountOf(PRODUCTS.egg.en).should('have.text', '6');
      amountOf(PRODUCTS.potato.en).invoke('text').should('not.eq', potatoAtThree);

      // "To taste" never scales.
      cy.dataCy('recipe-ingredient-amount').filter(`:contains("${t('en', 'unit.toTaste')}")`).should('have.length.greaterThan', 0);

      // Back down to 1 serving.
      cy.dataCy('recipe-servings-decrement').click().click().click().click().click();
      cy.dataCy('recipe-servings-value').should('have.text', t('en', 'recipeCard.servings', { count: 1 }));
      cy.wait('@servings1');
      amountOf(PRODUCTS.egg.en).should('have.text', '1');
      // The stepper marks its limit with aria-disabled (the button stays focusable), not the disabled attribute.
      cy.dataCy('recipe-servings-decrement').should('have.attr', 'aria-disabled', 'true');
    });
  });

  it('the stepper stops at 50 servings', () => {
    cy.visit(RECIPE_PATH('en'));
    cy.dataCy('recipe-servings-value').should('have.text', t('en', 'recipeCard.servings', { count: 3 }));

    // Jump close to the limit by typing into the app's own state: 47 clicks would be slow, so click in bursts.
    for (let burst = 0; burst < 47; burst += 1) {
      cy.dataCy('recipe-servings-increment').click();
    }

    cy.dataCy('recipe-servings-value').should('have.text', t('en', 'recipeCard.servings', { count: 50 }));
    cy.dataCy('recipe-servings-increment').should('have.attr', 'aria-disabled', 'true');
  });
});

// Guests and saving (plan rights rework): a guest who saves is sent to the plans page with the save gate (?gate=save); the
// log-in dialog of the save gate is no longer shown to guests. The pending save is replayed after sign-in.
describe('Save gate for guests: the plans page', () => {
  it('Save on the recipe page → the plans page with the save gate; nothing is sent to the account endpoints', () => {
    cy.intercept('**/api/v1/me/**', cy.spy().as('meCalls'));
    cy.visit(RECIPE_PATH('en'));
    cy.dataCy('recipe-save').click();
    cy.location('pathname').should('eq', '/en/pro');
    cy.location('search').should('contain', 'gate=save');
    cy.dataCy('pro-gate').should('be.visible');
    cy.dataCy('pro-gate-body').should('have.text', t('en', 'proGate.reason.save'));
    cy.dataCy('save-gate').should('not.exist');
    cy.get('@meCalls').should('not.have.been.called');
  });

  it('Create free account on the plans gate → the sign-up page, in the same language', () => {
    cy.visit(RECIPE_PATH('fi'));
    cy.dataCy('recipe-save').click();
    cy.dataCy('pro-signup').click();
    cy.location('pathname').should('eq', '/fi/signup');
  });

  it('Save on a result card, a menu card and the fridge list all lead to the plans gate', () => {
    cy.visitWithFridge('/bg/recipes', 'bg', SIX_PRODUCTS);
    cy.dataCy('results-recipe-save').first().click();
    cy.location('pathname').should('eq', '/bg/pro');
    cy.location('search').should('contain', 'gate=save');
    cy.visitWithFridge('/bg/recipes', 'bg', SIX_PRODUCTS);
    cy.dataCy('menu-card-save').first().click();
    cy.location('pathname').should('eq', '/bg/pro');
    cy.visitWithFridge('/bg/fridge', 'bg', SIX_PRODUCTS);
    cy.dataCy('fridge-save-list').click();
    cy.location('pathname').should('eq', '/bg/pro');
  });

  it('browsing as a guest never calls the account endpoints', () => {
    cy.intercept('**/api/v1/auth/**', cy.spy().as('authCalls'));
    cy.intercept('**/api/v1/me**', cy.spy().as('meCalls'));
    cy.visitWithFridge('/en/recipes', 'en', SIX_PRODUCTS);
    cy.dataCy('results-recipe-link').first().click();
    cy.dataCy('recipe-page').should('be.visible');
    cy.get('@authCalls').should('not.have.been.called');
    cy.get('@meCalls').should('not.have.been.called');
  });
});
