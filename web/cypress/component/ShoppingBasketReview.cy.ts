// BasketRow and ReviewBasket (step 2): pantry staples start unticked with a note, a suggested (unreviewed) word is tagged, the
// search word can be edited for this visit and reset, the pack estimate shows as "≈ n × pack", and the rows group into Ready,
// Check pack size and No amount. Pure props, no network. Owner: qa-test.
import { createElement } from 'react';
import { BasketRow, type BasketRowProps } from '../../src/features/shoppingBasket/BasketRow';
import { ReviewBasket, type ReviewBasketProps } from '../../src/features/shoppingBasket/ReviewBasket';
import { dc } from '../support/dc';
import { LANGS, t } from '../support/i18n';
import { mountApp } from '../support/mountApp';
import { basketItem, basketResponse, FLOUR, SALT, TOMATO } from '../support/shoppingBasketFixtures';

function mountRow(overrides: Partial<BasketRowProps> = {}, lang: 'bg' | 'en' | 'fi' = 'en') {
  const handlers = { onInclude: cy.stub().as('onInclude'), onTerm: cy.stub().as('onTerm') };
  mountApp(lang, createElement('ul', null, createElement(BasketRow, { item: FLOUR, included: true, editedTerm: undefined, ...handlers, ...overrides })));
  dc('shopping-basket-row').should('be.visible');
}

describe('BasketRow: the facts of a row', () => {
  it('shows the name, the amount, the search word and the pack estimate of a ready product', () => {
    mountRow();

    dc('shopping-basket-row-include').should('be.checked');
    dc('shopping-basket-row').should('contain.text', 'Flour').and('contain.text', '550');
    dc('shopping-basket-row-term').should('have.text', FLOUR.searchTerm);
    dc('shopping-basket-row-pack').should('contain.text', '2').and('contain.text', '500').and('contain.text', '×');
    dc('shopping-basket-row-unreviewed').should('not.exist');
    dc('shopping-basket-row-pantry').should('not.exist');
    dc('shopping-basket-row-edited').should('not.exist');
  });

  it('a reviewed word carries no tag; a suggested word (a fallback to the name) says "Suggested word"', () => {
    mountRow({ item: TOMATO });

    dc('shopping-basket-row-unreviewed').should('have.text', t('en', 'shoppingBasket.review.unreviewed'));
    dc('shopping-basket-row-pack').should('not.exist');
  });

  it('a pantry staple shows the Pantry tag and, when left out, the "check your pantry" note', () => {
    mountRow({ item: SALT, included: false });

    dc('shopping-basket-row-include').should('not.be.checked');
    dc('shopping-basket-row-pantry').should('have.text', t('en', 'shoppingBasket.review.pantry'));
    dc('shopping-basket-row').should('contain.text', t('en', 'shoppingBasket.review.pantryNote'));
  });

  it('a pantry staple that the user ticked has the tag but no note', () => {
    mountRow({ item: SALT, included: true });

    dc('shopping-basket-row-pantry').should('exist');
    dc('shopping-basket-row').should('not.contain.text', t('en', 'shoppingBasket.review.pantryNote'));
  });

  it('a product with no amount shows only its name', () => {
    mountRow({ item: SALT, included: true });

    dc('shopping-basket-row').should('contain.text', 'Salt');
  });

  it('ticking and unticking reports the product id and the new state', () => {
    mountRow();

    dc('shopping-basket-row-include').uncheck({ force: true });
    cy.get('@onInclude').should('have.been.calledWith', FLOUR.productId, false);
  });

  it('a left-out row is marked off visually but keeps its facts', () => {
    mountRow({ included: false });

    dc('shopping-basket-row').should('contain.text', FLOUR.searchTerm);
  });
});

describe('BasketRow: editing the word for this visit', () => {
  it('"Edit word" opens a field with the current word; typing reports each change', () => {
    mountRow();

    dc('shopping-basket-row-term-input').should('not.exist');
    dc('shopping-basket-row-term-edit').click();
    // The parent is a stub, so the field stays controlled by the unchanged prop: one keystroke is one report.
    dc('shopping-basket-row-term-input').should('have.value', FLOUR.searchTerm).type('x');
    cy.get('@onTerm').should('have.been.calledWith', FLOUR.productId, FLOUR.searchTerm + 'x');
  });

  it('the label names the product, and the field is limited to 80 characters', () => {
    mountRow();
    dc('shopping-basket-row-term-edit').click();

    dc('shopping-basket-row-term-input').should('have.attr', 'maxlength', '80');
    cy.contains('label', t('en', 'shoppingBasket.review.editLabel', { name: 'Flour' })).should('be.visible');
  });

  it('an edited row is tagged "Edited" and shows the edited word, and "Use the suggestion" resets it', () => {
    mountRow({ editedTerm: 'my word' });

    dc('shopping-basket-row-term').should('have.text', 'my word');
    dc('shopping-basket-row-edited').should('have.text', t('en', 'shoppingBasket.review.edited'));
    dc('shopping-basket-row-term-edit').click();
    dc('shopping-basket-row-term-reset').click();
    cy.get('@onTerm').should('have.been.calledWith', FLOUR.productId, null);
    dc('shopping-basket-row-term-input').should('not.exist');
  });

  it('"Done" with an empty word drops the edit instead of keeping a blank search', () => {
    mountRow({ editedTerm: '   ' });
    dc('shopping-basket-row-term-edit').click();

    dc('shopping-basket-row-term-done').click();

    cy.get('@onTerm').should('have.been.calledWith', FLOUR.productId, null);
    dc('shopping-basket-row-term-input').should('not.exist');
  });

  it('"Done" with the unchanged suggestion drops the edit too (it is not an edit)', () => {
    mountRow({ editedTerm: FLOUR.searchTerm });
    dc('shopping-basket-row-term-edit').click();

    dc('shopping-basket-row-term-done').click();

    cy.get('@onTerm').should('have.been.calledWith', FLOUR.productId, null);
  });

  it('"Done" with a real edit keeps it and closes the field', () => {
    mountRow({ editedTerm: 'my word' });
    dc('shopping-basket-row-term-edit').click();

    dc('shopping-basket-row-term-done').click();

    cy.get('@onTerm').should('not.have.been.called');
    dc('shopping-basket-row-term-input').should('not.exist');
  });

  it('an unedited row has no reset button', () => {
    mountRow();
    dc('shopping-basket-row-term-edit').click();

    dc('shopping-basket-row-term-reset').should('not.exist');
  });

  LANGS.forEach((lang) => {
    it(`${lang}: the labels are translated`, () => {
      mountRow({ item: SALT, included: false }, lang);

      dc('shopping-basket-row-pantry').should('have.text', t(lang, 'shoppingBasket.review.pantry'));
      dc('shopping-basket-row-term-edit').should('have.text', t(lang, 'shoppingBasket.review.editTerm'));
    });
  });
});

function mountReview(overrides: Partial<ReviewBasketProps> = {}, lang: 'bg' | 'en' | 'fi' = 'en') {
  const handlers = {
    onInclude: cy.stub().as('onInclude'),
    onTerm: cy.stub().as('onTerm'),
    onBack: cy.stub().as('onBack'),
    onContinue: cy.stub().as('onContinue'),
  };
  mountApp(lang, createElement(ReviewBasket, { basket: basketResponse([SALT, TOMATO, FLOUR]), overrides: new Map(), edits: new Map(), ...handlers, ...overrides }));
  dc('shopping-basket-review').should('be.visible');
}

describe('ReviewBasket: grouping', () => {
  it('groups the rows Ready, Check pack size, No amount, each with its explanation, in that order', () => {
    mountReview();

    cy.get('[data-cy^="shopping-basket-group-"]').then(($groups) => {
      expect([...$groups].map((g) => g.getAttribute('data-cy'))).to.deep.equal([
        'shopping-basket-group-ready',
        'shopping-basket-group-check-pack',
        'shopping-basket-group-no-amount',
      ]);
    });
    dc('shopping-basket-group-ready').should('contain.text', t('en', 'shoppingBasket.group.ready')).and('contain.text', 'Flour');
    dc('shopping-basket-group-check-pack').should('contain.text', t('en', 'shoppingBasket.group.checkPack')).and('contain.text', 'Tomato');
    dc('shopping-basket-group-no-amount').should('contain.text', t('en', 'shoppingBasket.group.noAmount')).and('contain.text', 'Salt');
    dc('shopping-basket-group-ready').should('contain.text', t('en', 'shoppingBasket.group.readyHint'));
  });

  it('an empty group is not shown', () => {
    mountReview({ basket: basketResponse([FLOUR]) });

    dc('shopping-basket-group-ready').should('exist');
    dc('shopping-basket-group-check-pack').should('not.exist');
    dc('shopping-basket-group-no-amount').should('not.exist');
  });

  it('the title names the shop', () => {
    mountReview();

    dc('shopping-basket-review').should('contain.text', t('en', 'shoppingBasket.review.title', { shop: 'Shop A' }));
  });
});

describe('ReviewBasket: the count and Continue', () => {
  it('counts the ticked products: a pantry staple is out until the user ticks it', () => {
    mountReview();

    dc('shopping-basket-review-continue').should('have.text', t('en', 'shoppingBasket.review.continue', { count: 2 })).and('be.enabled');
  });

  it('an override ticks the staple in and a left-out product out', () => {
    mountReview({ overrides: new Map([[SALT.productId, true], [TOMATO.productId, false]]) });

    dc('shopping-basket-review-continue').should('have.text', t('en', 'shoppingBasket.review.continue', { count: 2 }));
  });

  it('uses the singular for one product', () => {
    mountReview({ basket: basketResponse([FLOUR]) });

    dc('shopping-basket-review-continue').should('have.text', t('en', 'shoppingBasket.review.continue', { count: 1 }));
  });

  it('Continue is disabled when nothing is ticked', () => {
    mountReview({ basket: basketResponse([SALT]) });

    dc('shopping-basket-review-continue').should('be.disabled');
  });

  it('Back and Continue call their handlers', () => {
    mountReview();

    dc('shopping-basket-back').click();
    cy.get('@onBack').should('have.been.calledOnce');
    dc('shopping-basket-review-continue').click();
    cy.get('@onContinue').should('have.been.calledOnce');
  });

  it('ticking a row reports it', () => {
    mountReview();

    dc('shopping-basket-row').filter(`[data-product-id="${TOMATO.productId}"]`).find('[data-cy="shopping-basket-row-include"]').uncheck({ force: true });
    cy.get('@onInclude').should('have.been.calledWith', TOMATO.productId, false);
  });

  it('an edit from the parent shows on the row', () => {
    mountReview({ edits: new Map([[TOMATO.productId, 'cherry tomato']]) });

    dc('shopping-basket-row').filter(`[data-product-id="${TOMATO.productId}"]`).find('[data-cy="shopping-basket-row-term"]').should('have.text', 'cherry tomato');
  });
});

describe('ReviewBasket: skipped and empty lists', () => {
  it('says how many bought products were left out (singular and plural)', () => {
    mountReview({ basket: basketResponse([FLOUR], { skippedChecked: 1 }) });
    dc('shopping-basket-skipped').should('have.text', t('en', 'shoppingBasket.review.skipped', { count: 1 }));

    mountReview({ basket: basketResponse([FLOUR], { skippedChecked: 3 }) });
    dc('shopping-basket-skipped').should('have.text', t('en', 'shoppingBasket.review.skipped', { count: 3 }));
  });

  it('says nothing about skipped products when none were skipped', () => {
    mountReview();

    dc('shopping-basket-skipped').should('not.exist');
  });

  it('an empty basket says there is nothing left to buy, shows no group, and Continue is disabled', () => {
    mountReview({ basket: basketResponse([], { skippedChecked: 2 }) });

    dc('shopping-basket-nothing').should('have.text', t('en', 'shoppingBasket.review.nothing'));
    cy.get('[data-cy^="shopping-basket-group-"]').should('not.exist');
    dc('shopping-basket-review-continue').should('be.disabled');
    dc('shopping-basket-back').should('be.enabled');
  });

  LANGS.forEach((lang) => {
    it(`${lang}: the group titles and the empty text are translated`, () => {
      mountReview({}, lang);
      dc('shopping-basket-group-ready').should('contain.text', t(lang, 'shoppingBasket.group.ready'));
      mountReview({ basket: basketResponse([]) }, lang);
      dc('shopping-basket-nothing').should('have.text', t(lang, 'shoppingBasket.review.nothing'));
    });
  });

  it('a second basket item of the same group stays in the list order', () => {
    const second = basketItem('p-two', 'Sugar', { searchTermReviewed: false });
    mountReview({ basket: basketResponse([TOMATO, second]) });

    dc('shopping-basket-group-check-pack').find('[data-cy="shopping-basket-row"]').then(($rows) => {
      expect([...$rows].map((row) => row.getAttribute('data-product-id'))).to.deep.equal(['p-tomato', 'p-two']);
    });
  });
});
