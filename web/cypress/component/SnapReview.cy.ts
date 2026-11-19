/// <reference types="cypress" />
// SnapMyFridge review screen (features/snapFridge/SnapReview.tsx and SnapReviewRow.tsx): the three groups, the
// already-in-fridge row, the alternatives, picking a product for an unmatched row, the count suggestion, duplicates,
// adding a product the AI missed, and what Confirm sends. The API is stubbed with cy.intercept; the body of the confirm
// request is asserted exactly. Owner: qa-test.
import { createElement } from 'react';
import type { ConfirmScanResponse } from '../../src/api/generated/model/confirmScanResponse';
import { SnapReview } from '../../src/features/snapFridge/SnapReview';
import { t } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';
import { PRODUCTS, REVIEW_DETECTIONS, SNAP_USER, reviewScan, scanProblem, stubConfirm, stubProducts } from '../support/snapFixtures';

const ROW = '[data-cy="snap-row"]';
const CONFIRM_RESULT: ConfirmScanResponse = { added: 2, updated: 0, unchanged: 0, fridgeCount: 2 };

/** The row that shows `name` (the chosen product's name, or the AI label for an unmatched row). */
function row(name: string) {
  return cy.contains(ROW, name);
}

/** Mounts the review for the fixture scan, signed in, with the callbacks as aliases `@finished` and `@cancelled`. */
function mountReview(): void {
  stubProducts();
  mountConnected(
    'en',
    createElement(SnapReview, {
      scan: reviewScan(),
      onFinished: cy.stub().as('finished'),
      onCancel: cy.stub().as('cancelled'),
    }),
    { user: SNAP_USER },
  );
}

afterEach(() => {
  endSession();
});

describe('SnapReview: the groups', () => {
  it('renders Ready, Check these and Not in the catalogue, in that order, each with its count', () => {
    mountReview();

    cy.get('section[data-cy^="snap-group-"]').should('have.length', 3);
    cy.get('section[data-cy^="snap-group-"]').eq(0).should('have.attr', 'data-cy', 'snap-group-ready');
    cy.get('section[data-cy^="snap-group-"]').eq(1).should('have.attr', 'data-cy', 'snap-group-check');
    cy.get('section[data-cy^="snap-group-"]').eq(2).should('have.attr', 'data-cy', 'snap-group-unmatched');
    cy.get('[data-cy="snap-group-ready-count"]').should('have.text', '3');
    cy.get('[data-cy="snap-group-check-count"]').should('have.text', '1');
    cy.get('[data-cy="snap-group-unmatched-count"]').should('have.text', '1');
    cy.get('[data-cy="snap-group-ready-title"]').should('contain.text', t('en', 'snap.review.groups.ready.title'));
    cy.get('[data-cy="snap-group-check-title"]').should('contain.text', t('en', 'snap.review.groups.check.title'));
    cy.get('[data-cy="snap-group-unmatched-title"]').should('contain.text', t('en', 'snap.review.groups.unmatched.title'));
  });

  it('a row shows what the AI saw when that differs from the product name', () => {
    mountReview();

    row('Tomato').find('[data-cy="snap-row-seen-as"]').should('contain.text', t('en', 'snap.review.seenAs', { label: 'cherry tomato' }));
    row('Milk').find('[data-cy="snap-row-seen-as"]').should('not.exist');
  });

  it('shows the Check this tag on the uncertain row only', () => {
    mountReview();

    row('Tomato').find('[data-cy="snap-row-check-tag"]').should('have.text', t('en', 'snap.review.checkThis'));
    row('Milk').find('[data-cy="snap-row-check-tag"]').should('not.exist');
  });
});

describe('SnapReview: already in the fridge', () => {
  it('the row is flagged and unticked', () => {
    mountReview();

    row('Salt').within(() => {
      cy.get('[data-cy="snap-row-in-fridge"]').should('contain.text', t('en', 'snap.review.inFridge'));
      cy.get('[data-cy="snap-row-tick"]').should('not.be.checked');
    });
  });

  it('it is not counted as selected until the user ticks it', () => {
    mountReview();

    cy.get('[data-cy="snap-selected-count"]').should('have.text', t('en', 'snap.review.selected', { count: 2 }));
  });
});

describe('SnapReview: alternatives and Check this', () => {
  it('a Check this row starts unticked, with the proposal and the alternatives as choices', () => {
    mountReview();

    row('Tomato').within(() => {
      cy.get('[data-cy="snap-row-tick"]').should('not.be.checked');
      cy.get('[data-cy="snap-row-alternative"]').should('have.length', 3).then(($buttons) => {
        expect([...$buttons].map((button) => button.textContent)).to.deep.equal(['Tomato', 'Basil', 'Flour']);
      });
    });
  });

  it('tapping an alternative picks it and ticks the row', () => {
    mountReview();

    row('Tomato').within(() => {
      cy.contains('[data-cy="snap-row-alternative"]', 'Basil').click();
      cy.contains('[data-cy="snap-row-alternative"]', 'Basil').find('[data-cy="snap-row-alternative-input"]').should('be.checked');
      cy.get('[data-cy="snap-row-tick"]').should('be.checked');
    });
    cy.get('[data-cy="snap-selected-count"]').should('have.text', t('en', 'snap.review.selected', { count: 3 }));
  });

  it('the search toggle reveals the catalogue search for a Check this row', () => {
    mountReview();

    row('Tomato').within(() => {
      cy.get('[data-cy="snap-row-product-picker-input"]').should('not.exist');
      cy.get('[data-cy="snap-row-search-toggle"]').click();
      cy.get('[data-cy="snap-row-product-picker-input"]').should('be.visible');
    });
  });
});

describe('SnapReview: an unmatched row', () => {
  it('cannot be ticked until a product is picked; picking one ticks it', () => {
    mountReview();

    row('dragon fruit').within(() => {
      cy.get('[data-cy="snap-row-tick"]').should('be.disabled');
      cy.get('[data-cy="snap-row-product-picker-input"]').type('Bas');
      cy.get('[data-cy="snap-row-product-picker-option"]').contains('Basil').click();
      cy.get('[data-cy="snap-row-tick"]').should('be.checked').and('not.be.disabled');
    });
    cy.get('[data-cy="snap-selected-count"]').should('have.text', t('en', 'snap.review.selected', { count: 3 }));
  });

  it('Skip dismisses it, and it is not counted', () => {
    mountReview();

    row('dragon fruit').within(() => {
      cy.get('[data-cy="snap-row-skip"]').click();
      cy.get('[data-cy="snap-row-skipped"]').should('have.text', t('en', 'snap.review.skipped'));
    });
    cy.get('[data-cy="snap-selected-count"]').should('have.text', t('en', 'snap.review.selected', { count: 2 }));
  });

  it('Undo brings a skipped row back, unticked', () => {
    mountReview();

    row('dragon fruit').within(() => {
      cy.get('[data-cy="snap-row-skip"]').click();
      cy.get('[data-cy="snap-row-unskip"]').click();
      cy.get('[data-cy="snap-row-tick"]').should('not.be.checked');
      cy.get('[data-cy="snap-row-skip"]').should('exist');
    });
  });
});

describe('SnapReview: the count suggestion', () => {
  it('is offered on the countable row only, and tapping it fills the amount as pieces', () => {
    mountReview();

    row('Eggs').within(() => {
      cy.get('[data-cy="snap-row-count"]').should('have.text', t('en', 'snap.review.countSuggestion', { count: 6 })).click();
      cy.get('[data-cy="snap-row-quantity"]').should('have.value', '6');
      cy.get('[data-cy="snap-row-count"]').should('not.exist');
    });
  });

  it('is not offered for a row without a count', () => {
    mountReview();

    row('Milk').find('[data-cy="snap-row-count"]').should('not.exist');
  });
});

describe('SnapReview: duplicates and the add-missed product', () => {
  it('a product picked twice blocks Confirm and says which row to fix', () => {
    mountReview();

    row('Tomato').within(() => {
      cy.get('[data-cy="snap-row-search-toggle"]').click();
      cy.get('[data-cy="snap-row-product-picker-input"]').type('Milk');
      cy.get('[data-cy="snap-row-product-picker-option"]').contains('Milk').click();
      cy.get('[data-cy="snap-row-issue"]').should('have.text', t('en', 'snap.review.duplicate', { name: 'Milk' }));
    });
    cy.get('[data-cy="snap-confirm"]').should('have.attr', 'aria-disabled', 'true');
    cy.get('[data-cy="snap-confirm-blocked"]').should('have.text', t('en', 'snap.review.fixIssues'));
  });

  it('a product the AI missed is added to its own group, ticked, and counted', () => {
    mountReview();

    cy.get('[data-cy="snap-add-missed-picker-input"]').type('Flour');
    cy.get('[data-cy="snap-add-missed-picker-option"]').contains('Flour').click();

    cy.get('section[data-cy="snap-group-added"]').find('[data-cy="snap-row-added-tag"]').should('have.text', t('en', 'snap.review.addedByYou'));
    cy.get('[data-cy="snap-selected-count"]').should('have.text', t('en', 'snap.review.selected', { count: 3 }));
  });

  it('a product the list already holds is ticked, not added again', () => {
    mountReview();

    cy.get('[data-cy="snap-add-missed-picker-input"]').type('Salt');
    cy.get('[data-cy="snap-add-missed-picker-option"]').contains('Salt').click();

    cy.get('section[data-cy="snap-group-added"]').should('not.exist');
    row('Salt').find('[data-cy="snap-row-tick"]').should('be.checked');
  });

  it('a row the user added can be removed again', () => {
    mountReview();

    cy.get('[data-cy="snap-add-missed-picker-input"]').type('Flour');
    cy.get('[data-cy="snap-add-missed-picker-option"]').contains('Flour').click();
    cy.get('[data-cy="snap-row-remove"]').click();

    cy.get('section[data-cy="snap-group-added"]').should('not.exist');
  });
});

describe('SnapReview: what Confirm sends', () => {
  it('sends only the ticked rows, each with its product, the typed amount and the typed date, then reports the result', () => {
    stubConfirm(reviewScan().id, { body: CONFIRM_RESULT });
    mountReview();

    row('Eggs').within(() => {
      cy.get('[data-cy="snap-row-count"]').click();
    });
    row('Milk').within(() => {
      cy.get('[data-cy="snap-row-expiry"]').type('2027-01-15');
    });
    cy.get('[data-cy="snap-confirm"]').should('have.text', t('en', 'snap.review.confirm', { count: 2 })).click();

    cy.wait('@confirm').its('request.body').should('deep.equal', {
      items: [
        { detectionId: REVIEW_DETECTIONS.milk, productId: PRODUCTS.milk.id, expiresOn: '2027-01-15' },
        { detectionId: REVIEW_DETECTIONS.egg, productId: PRODUCTS.egg.id, quantity: { unit: 'piece', amount: 6 } },
      ],
    });
    cy.get('@finished').should('have.been.calledOnceWithExactly', CONFIRM_RESULT);
  });

  it('an unmatched row that the user gave a product keeps its detection id, with the product the user chose', () => {
    stubConfirm(reviewScan().id, { body: { ...CONFIRM_RESULT, added: 3, fridgeCount: 3 } });
    mountReview();

    row('dragon fruit').within(() => {
      cy.get('[data-cy="snap-row-product-picker-input"]').type('Bas');
      cy.get('[data-cy="snap-row-product-picker-option"]').contains('Basil').click();
    });
    cy.get('[data-cy="snap-confirm"]').click();

    cy.wait('@confirm').its('request.body.items').should('deep.equal', [
      { detectionId: REVIEW_DETECTIONS.milk, productId: PRODUCTS.milk.id },
      { detectionId: REVIEW_DETECTIONS.egg, productId: PRODUCTS.egg.id },
      { detectionId: REVIEW_DETECTIONS.dragonFruit, productId: PRODUCTS.basil.id },
    ]);
  });

  it('a skipped row and a row already in the fridge are not sent', () => {
    stubConfirm(reviewScan().id, { body: CONFIRM_RESULT });
    mountReview();

    row('dragon fruit').find('[data-cy="snap-row-skip"]').click();
    cy.get('[data-cy="snap-confirm"]').click();

    cy.wait('@confirm').its('request.body.items').should('deep.equal', [
      { detectionId: REVIEW_DETECTIONS.milk, productId: PRODUCTS.milk.id },
      { detectionId: REVIEW_DETECTIONS.egg, productId: PRODUCTS.egg.id },
    ]);
  });

  it('a product the user added has no detection id', () => {
    stubConfirm(reviewScan().id, { body: { ...CONFIRM_RESULT, added: 3, fridgeCount: 3 } });
    mountReview();

    cy.get('[data-cy="snap-add-missed-picker-input"]').type('Flour');
    cy.get('[data-cy="snap-add-missed-picker-option"]').contains('Flour').click();
    cy.get('[data-cy="snap-confirm"]').click();

    cy.wait('@confirm').its('request.body.items').should('deep.include', { detectionId: null, productId: PRODUCTS.flour.id });
  });

  it('Confirm is disabled when nothing is ticked', () => {
    mountReview();

    // The visual tick covers the native checkbox, so the untick is forced on the input itself.
    row('Milk').find('[data-cy="snap-row-tick"]').uncheck({ force: true });
    row('Eggs').find('[data-cy="snap-row-tick"]').uncheck({ force: true });

    cy.get('[data-cy="snap-selected-count"]').should('have.text', t('en', 'snap.review.selected', { count: 0 }));
    cy.get('[data-cy="snap-confirm"]').should('have.attr', 'aria-disabled', 'true');
  });
});

describe('SnapReview: the answers Confirm can get', () => {
  it('a scan confirmed elsewhere (409) finishes the review without an error', () => {
    stubConfirm(reviewScan().id, scanProblem(409, 'scan-already-confirmed'));
    mountReview();

    cy.get('[data-cy="snap-confirm"]').click();

    cy.wait('@confirm');
    cy.get('@finished').should('have.been.calledOnceWithExactly', null);
    cy.get('[data-cy="snap-confirm-error"]').should('not.exist');
  });

  it('a full fridge (409) keeps the review open and says why', () => {
    stubConfirm(reviewScan().id, scanProblem(409, 'fridge-full'));
    mountReview();

    cy.get('[data-cy="snap-confirm"]').click();

    cy.get('[data-cy="snap-confirm-error"]').should('have.attr', 'role', 'alert').and('have.text', t('en', 'snap.errors.fridgeFull'));
    cy.get('@finished').should('not.have.been.called');
    cy.get('[data-cy="snap-review"]').should('be.visible');
  });

  it('a server error keeps the review open with the generic message', () => {
    stubConfirm(reviewScan().id, scanProblem(500, 'boom'));
    mountReview();

    cy.get('[data-cy="snap-confirm"]').click();

    cy.get('[data-cy="snap-confirm-error"]').should('have.text', t('en', 'snap.errors.generic'));
  });

  it('Cancel leaves without saving anything', () => {
    stubConfirm(reviewScan().id, { body: CONFIRM_RESULT });
    mountReview();

    cy.get('[data-cy="snap-cancel"]').click();

    cy.get('@cancelled').should('have.been.calledOnce');
    cy.get('@confirm.all').should('have.length', 0);
  });
});

describe('SnapReview: accessibility', () => {
  it('the whole review screen has no serious or critical axe violations', () => {
    mountReview();
    cy.get('[data-cy="snap-review"]').should('be.visible');

    cy.injectAxe();
    cy.checkA11y('[data-cy="snap-review"]', { includedImpacts: ['serious', 'critical'] });
  });
});
