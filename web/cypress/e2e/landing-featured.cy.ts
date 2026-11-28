// The landing page's dishes section (GET /api/v1/recipes/featured). The API answer and the photos are stubbed with fixtures
// (support/featuredFixtures.ts, support/recipePhotos.ts), so the cards are deterministic. Waits are on aliases and
// assertions only; the loading state is held open with a promise, not a timer. Owner: qa-test.
import { POTATO_EGG_RECIPE } from '../support/e2eData';
import {
  FEATURED_CARDS,
  FEATURED_FAILURES,
  FIRST_CARD,
  cardImagePath,
  stubFeatured,
  stubFeaturedFailure,
  stubFeaturedGated,
} from '../support/featuredFixtures';
import { LANGS, t } from '../support/i18n';
import { stubPhotoLoads } from '../support/recipePhotos';

/** The tile's own `data-cy` is `landing-example`; its link is `landing-example-link` (RecipeTicket's selectors). */
const CARD_LINK = '[data-cy="landing-example-link"]';

describe('Landing: featured dishes', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: three cards, each with its decoded photo and a link to /${lang}/recipes/<slug>`, () => {
      stubPhotoLoads('photo');
      stubFeatured('featured');
      cy.visit(`/${lang}`);
      cy.wait('@featured');

      cy.dataCy('landing-examples').should('be.visible');
      cy.dataCy('landing-example').should('have.length', FEATURED_CARDS.length);

      FEATURED_CARDS.forEach((card, index) => {
        cy.dataCy('landing-example').eq(index).find('img').first().should(($img) => {
          const src = $img.attr('src') ?? '';
          expect(src.endsWith(cardImagePath(index)), `src "${src}" ends with the stubbed media path`).to.equal(true);
          expect(($img[0] as HTMLImageElement).naturalWidth, 'the stub picture decoded').to.be.greaterThan(0);
        });
        cy.dataCy('landing-example').eq(index).find(CARD_LINK).first().should('have.attr', 'href', `/${lang}/recipes/${card.slug}`);
      });
    });
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: a click on a card opens its recipe page`, () => {
      stubPhotoLoads();
      stubFeatured();
      cy.visit(`/${lang}`);
      cy.dataCy('landing-example').should('have.length', FEATURED_CARDS.length);

      cy.dataCy('landing-example').eq(0).find(CARD_LINK).first().click();

      // The first card is the seeded recipe, so the recipe page loads from the real API.
      cy.location('pathname').should('eq', `/${lang}/recipes/${POTATO_EGG_RECIPE.slug}`);
      cy.dataCy('recipe-page').should('be.visible');
      cy.dataCy('recipe-title').should('have.text', POTATO_EGG_RECIPE.titles[lang]);
    });
  });

  it('while the list loads, the skeleton shows; the cards replace it when the answer arrives', () => {
    let release: () => void = () => undefined;
    const gate = new Promise<void>((resolve) => {
      release = resolve;
    });
    stubPhotoLoads();
    stubFeaturedGated(gate, 'featured');

    cy.visit('/en');
    cy.dataCy('landing-examples-loading').should('be.visible');
    cy.dataCy('landing-examples').should('not.exist');

    cy.then(() => release());

    cy.wait('@featured');
    cy.dataCy('landing-examples-loading').should('not.exist');
    cy.dataCy('landing-examples').should('be.visible');
    cy.dataCy('landing-example').should('have.length', FEATURED_CARDS.length);
  });

  FEATURED_FAILURES.forEach((failure) => {
    it(`/en: the featured answer is "${failure}" → the dishes section is not rendered, the rest of the landing page is`, () => {
      stubFeaturedFailure(failure, 'featured');
      cy.visit('/en');
      cy.wait('@featured');

      cy.dataCy('landing-hero').should('be.visible');
      cy.dataCy('landing-title').should('be.visible');
      cy.contains('h2', t('en', 'landing.howTitle')).should('be.visible');
      cy.dataCy('landing-guest').should('be.visible');
      cy.dataCy('landing-member').should('be.visible');

      cy.dataCy('landing-dishes').should('not.exist');
      cy.dataCy('landing-examples').should('not.exist');
      cy.dataCy('landing-examples-loading').should('not.exist');
    });
  });

  it('a language switch asks for the cards again in the new language and re-renders them', () => {
    stubPhotoLoads();
    stubFeatured('featured');
    cy.visit('/bg');
    cy.wait('@featured').its('request.headers.accept-language').should('match', /^bg/);
    cy.dataCy('landing-example').eq(0).should('contain.text', FIRST_CARD.titles.bg);

    cy.switchLanguage('en');

    cy.location('pathname').should('eq', '/en');
    cy.wait('@featured').its('request.headers.accept-language').should('match', /^en/);
    cy.dataCy('landing-example').eq(0).should('contain.text', FIRST_CARD.titles.en);
    cy.get('@featured.all').should('have.length', 2);
  });

  it('a window focus and a re-render in the same language do not ask for the cards again', () => {
    stubPhotoLoads();
    stubFeatured('featured');
    cy.visit('/en');
    cy.wait('@featured');
    cy.dataCy('landing-example').should('have.length', FEATURED_CARDS.length);

    cy.window().then((win) => {
      win.dispatchEvent(new win.Event('focus'));
      win.document.dispatchEvent(new win.Event('visibilitychange'));
    });
    // A state change on the same page (typing in the hero's product field) re-renders the landing page without a new language.
    cy.dataCy('landing-product-input').type('Eg');
    cy.dataCy('landing-product-input').should('have.value', 'Eg');

    cy.get('@featured.all').should('have.length', 1);
    cy.dataCy('landing-example').should('have.length', FEATURED_CARDS.length);
  });

  it('on a 360 px phone the cards stack in one column and nothing overflows the screen', () => {
    cy.viewport(360, 800);
    stubPhotoLoads();
    stubFeatured('featured');
    cy.visit('/en');
    cy.wait('@featured');
    cy.dataCy('landing-example').should('have.length', FEATURED_CARDS.length);

    cy.dataCy('landing-example').then(($cards) => {
      const boxes = [...$cards].map((element) => element.getBoundingClientRect());
      boxes.forEach((box, index) => {
        expect(box.left, `card ${index + 1} starts on the screen`).to.be.at.least(0);
        expect(box.right, `card ${index + 1} ends on the screen`).to.be.at.most(360);
      });
      let previous: DOMRect | undefined;
      boxes.forEach((box, index) => {
        if (previous) {
          // The tickets are tilted a few degrees, so their boxes differ by a few pixels.
          expect(Math.abs(box.left - previous.left), `card ${index + 1} in the same column`).to.be.lessThan(12);
          expect(box.top, `card ${index + 1} below card ${index}`).to.be.at.least(previous.bottom - 1);
        }
        previous = box;
      });
    });

    cy.document().then((doc) => {
      expect(doc.documentElement.scrollWidth, 'no horizontal overflow').to.be.at.most(doc.documentElement.clientWidth);
    });
  });
});
