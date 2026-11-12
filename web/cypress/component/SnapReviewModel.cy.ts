/// <reference types="cypress" />
// SnapMyFridge review state (features/snapFridge/reviewModel.ts): the pure rules, tested without mounting anything. The
// initial ticks, the unmatched gate, the count suggestion (never applied on its own), the confirm body, duplicates and
// bad amounts blocking Confirm, and the add-missed rows that carry no detection id. Owner: qa-test.
import { addMissedProduct, applyCount, buildConfirmItems, canConfirm, chooseProduct, countSuggestion, initialReview, MAX_CONFIRM_ITEMS, removeAddedRow, rowIssues, setExpiresOn, setQuantityText, setSkipped, setTicked, tickedRows, type ReviewState } from '../../src/features/snapFridge/reviewModel';
import { parseQuantity } from '../../src/lib/quantity';
import { PRODUCTS, REVIEW_DETECTIONS, detection, reviewScan, scan } from '../support/snapFixtures';

function rowOf(state: ReviewState, key: string) {
  const row = state.rows.find((r) => r.key === key);
  if (!row) throw new Error(`no row ${key}`);
  return row;
}

describe('reviewModel: the starting state', () => {
  it('ticks Ready rows, except the ones already in the fridge, and leaves Check and unmatched rows unticked', () => {
    const state = initialReview(reviewScan());

    expect(rowOf(state, REVIEW_DETECTIONS.milk).ticked, 'ready').to.equal(true);
    expect(rowOf(state, REVIEW_DETECTIONS.egg).ticked, 'ready with a count').to.equal(true);
    expect(rowOf(state, REVIEW_DETECTIONS.salt).ticked, 'ready but already in the fridge').to.equal(false);
    expect(rowOf(state, REVIEW_DETECTIONS.salt).alreadyInFridgeProposed).to.equal(true);
    expect(rowOf(state, REVIEW_DETECTIONS.tomato).ticked, 'check this').to.equal(false);
    expect(rowOf(state, REVIEW_DETECTIONS.dragonFruit).ticked, 'unmatched').to.equal(false);
  });

  it('sorts rows into the three groups the screen shows', () => {
    const state = initialReview(reviewScan());

    expect(state.rows.filter((r) => r.group === 'ready').map((r) => r.key)).to.deep.equal([
      REVIEW_DETECTIONS.milk,
      REVIEW_DETECTIONS.egg,
      REVIEW_DETECTIONS.salt,
    ]);
    expect(state.rows.filter((r) => r.group === 'check').map((r) => r.key)).to.deep.equal([REVIEW_DETECTIONS.tomato]);
    expect(state.rows.filter((r) => r.group === 'unmatched').map((r) => r.key)).to.deep.equal([REVIEW_DETECTIONS.dragonFruit]);
  });

  it('starts with no amount and no date on every row (nothing is guessed)', () => {
    const state = initialReview(reviewScan());

    for (const row of state.rows) {
      expect(row.quantityText, row.key).to.equal('');
      expect(row.expiresOn, row.key).to.equal('');
    }
  });
});

describe('reviewModel: the unmatched gate', () => {
  it('cannot tick an unmatched row until a product is picked, then ticks it', () => {
    const state = initialReview(reviewScan());
    const unmatched = rowOf(state, REVIEW_DETECTIONS.dragonFruit);

    const attempted = setTicked(state, unmatched.key, true);
    expect(rowOf(attempted, unmatched.key).ticked, 'no product yet').to.equal(false);

    const picked = chooseProduct(state, unmatched.key, PRODUCTS.basil);
    expect(rowOf(picked, unmatched.key).ticked, 'a product was chosen').to.equal(true);
    expect(rowOf(picked, unmatched.key).chosen?.id).to.equal(PRODUCTS.basil.id);
  });

  it('a skipped row is never ticked and never sent', () => {
    let state = initialReview(reviewScan());
    state = setSkipped(state, REVIEW_DETECTIONS.milk, true);

    expect(rowOf(state, REVIEW_DETECTIONS.milk).ticked).to.equal(false);
    expect(setTicked(state, REVIEW_DETECTIONS.milk, true).rows.find((r) => r.key === REVIEW_DETECTIONS.milk)?.ticked).to.equal(false);
    expect(tickedRows(state).map((r) => r.key)).to.not.include(REVIEW_DETECTIONS.milk);
  });
});

describe('reviewModel: the count suggestion', () => {
  it('is offered only when the server sent a count and the amount is still empty', () => {
    const state = initialReview(reviewScan());
    const egg = rowOf(state, REVIEW_DETECTIONS.egg);

    expect(countSuggestion(egg)).to.equal(6);
    expect(countSuggestion(rowOf(state, REVIEW_DETECTIONS.milk))).to.equal(null);
  });

  it('is withdrawn once the user types an amount', () => {
    const typed = setQuantityText(initialReview(reviewScan()), REVIEW_DETECTIONS.egg, '2');

    expect(countSuggestion(rowOf(typed, REVIEW_DETECTIONS.egg))).to.equal(null);
  });

  it('is never applied automatically: the amount stays empty and the confirm body has no quantity', () => {
    const state = initialReview(reviewScan());

    expect(rowOf(state, REVIEW_DETECTIONS.egg).quantityText).to.equal('');
    const egg = buildConfirmItems(state, parseQuantity).find((item) => item.detectionId === REVIEW_DETECTIONS.egg);
    expect(egg).to.deep.equal({ detectionId: REVIEW_DETECTIONS.egg, productId: PRODUCTS.egg.id });
  });

  it('is applied only when the user taps it, and then sends the count as pieces', () => {
    const tapped = applyCount(initialReview(reviewScan()), REVIEW_DETECTIONS.egg);

    expect(rowOf(tapped, REVIEW_DETECTIONS.egg).quantityText).to.equal('6');
    const egg = buildConfirmItems(tapped, parseQuantity).find((item) => item.detectionId === REVIEW_DETECTIONS.egg);
    expect(egg?.quantity).to.deep.equal({ unit: 'piece', amount: 6 });
  });

  it('is not offered for a count below one or for a fractional count', () => {
    const zero = scan('s', [detection({ id: 'z', label: 'x', product: PRODUCTS.egg, visibleCount: 0 })]);
    const fractional = scan('s', [detection({ id: 'f', label: 'x', product: PRODUCTS.egg, visibleCount: 1.5 })]);

    expect(countSuggestion(initialReview(zero).rows[0]!)).to.equal(null);
    expect(countSuggestion(initialReview(fractional).rows[0]!)).to.equal(null);
  });
});

describe('reviewModel: the confirm body', () => {
  it('holds only the ticked rows, with no quantity or expiry the user did not type', () => {
    const items = buildConfirmItems(initialReview(reviewScan()), parseQuantity);

    expect(items).to.deep.equal([
      { detectionId: REVIEW_DETECTIONS.milk, productId: PRODUCTS.milk.id },
      { detectionId: REVIEW_DETECTIONS.egg, productId: PRODUCTS.egg.id },
    ]);
  });

  it('carries the typed amount and the chosen best-before date', () => {
    let state = initialReview(reviewScan());
    state = setQuantityText(state, REVIEW_DETECTIONS.milk, '1,5 l');
    state = setExpiresOn(state, REVIEW_DETECTIONS.milk, '2027-01-15');

    const milk = buildConfirmItems(state, parseQuantity).find((item) => item.detectionId === REVIEW_DETECTIONS.milk);
    expect(milk).to.deep.equal({
      detectionId: REVIEW_DETECTIONS.milk,
      productId: PRODUCTS.milk.id,
      quantity: { unit: 'litre', amount: 1.5 },
      expiresOn: '2027-01-15',
    });
  });

  it('uses the alternative the user chose, not the proposal', () => {
    const state = chooseProduct(initialReview(reviewScan()), REVIEW_DETECTIONS.tomato, PRODUCTS.basil);

    const tomato = buildConfirmItems(state, parseQuantity).find((item) => item.detectionId === REVIEW_DETECTIONS.tomato);
    expect(tomato?.productId).to.equal(PRODUCTS.basil.id);
  });

  it('never includes an already-in-fridge row unless the user ticks it', () => {
    const state = initialReview(reviewScan());

    expect(buildConfirmItems(state, parseQuantity).map((item) => item.detectionId)).to.not.include(REVIEW_DETECTIONS.salt);
  });
});

describe('reviewModel: what blocks Confirm', () => {
  it('a duplicate product (two ticked rows) is flagged on the second row and blocks Confirm', () => {
    let state = initialReview(reviewScan());
    state = chooseProduct(state, REVIEW_DETECTIONS.tomato, PRODUCTS.milk);

    const issues = rowIssues(state, parseQuantity);
    expect(issues.get(REVIEW_DETECTIONS.tomato), 'the second milk').to.equal('duplicate');
    expect(issues.has(REVIEW_DETECTIONS.milk), 'the first milk is fine').to.equal(false);
    expect(canConfirm(state, parseQuantity)).to.equal(false);
  });

  it('an amount that cannot be understood is flagged and blocks Confirm', () => {
    const state = setQuantityText(initialReview(reviewScan()), REVIEW_DETECTIONS.milk, 'a few');

    expect(rowIssues(state, parseQuantity).get(REVIEW_DETECTIONS.milk)).to.equal('quantity');
    expect(canConfirm(state, parseQuantity)).to.equal(false);
  });

  it('an amount of zero or a unit that does not exist is also bad', () => {
    const zero = setQuantityText(initialReview(reviewScan()), REVIEW_DETECTIONS.milk, '0');
    const unknownUnit = setQuantityText(initialReview(reviewScan()), REVIEW_DETECTIONS.milk, '2 bowls');

    expect(rowIssues(zero, parseQuantity).get(REVIEW_DETECTIONS.milk)).to.equal('quantity');
    expect(rowIssues(unknownUnit, parseQuantity).get(REVIEW_DETECTIONS.milk)).to.equal('quantity');
  });

  it('an unticked bad amount does not block Confirm (only what will be sent counts)', () => {
    const state = setQuantityText(initialReview(reviewScan()), REVIEW_DETECTIONS.tomato, 'a few');

    expect(canConfirm(state, parseQuantity)).to.equal(true);
  });

  it('Confirm needs at least one ticked row', () => {
    let state = initialReview(reviewScan());
    state = setTicked(state, REVIEW_DETECTIONS.milk, false);
    state = setTicked(state, REVIEW_DETECTIONS.egg, false);

    expect(canConfirm(state, parseQuantity)).to.equal(false);
  });
});

describe('reviewModel: products the AI missed', () => {
  it('adds a row with no detection id, ticked, in the added group', () => {
    const state = addMissedProduct(initialReview(reviewScan()), PRODUCTS.flour);

    const added = state.rows.find((row) => row.group === 'added');
    expect(added).to.exist;
    expect(added?.detectionId).to.equal(null);
    expect(added?.ticked).to.equal(true);
    expect(added?.chosen?.id).to.equal(PRODUCTS.flour.id);
    expect(added?.key).to.match(/^added-\d+$/);
  });

  it('its confirm item carries the product and no detection id', () => {
    const state = addMissedProduct(initialReview(reviewScan()), PRODUCTS.flour);

    const item = buildConfirmItems(state, parseQuantity).find((i) => i.productId === PRODUCTS.flour.id);
    expect(item).to.deep.equal({ detectionId: null, productId: PRODUCTS.flour.id });
  });

  it('a product already on the list is ticked instead of added twice', () => {
    const state = addMissedProduct(initialReview(reviewScan()), PRODUCTS.salt);

    expect(state.rows.filter((row) => row.chosen?.id === PRODUCTS.salt.id)).to.have.length(1);
    expect(state.rows.find((row) => row.key === REVIEW_DETECTIONS.salt)?.ticked).to.equal(true);
    expect(state.rows.some((row) => row.group === 'added')).to.equal(false);
  });

  it(`stops at ${MAX_CONFIRM_ITEMS} rows`, () => {
    const many = Array.from({ length: MAX_CONFIRM_ITEMS }, (_v, index) =>
      detection({ id: `d-${index}`, label: `item ${index}`, product: { ...PRODUCTS.flour, id: `p-${index}` } }),
    );
    const full = initialReview(scan('full', many));

    expect(addMissedProduct(full, PRODUCTS.basil)).to.equal(full);
  });

  it('a row the user added can be removed again, and a detection row cannot be removed this way', () => {
    const state = addMissedProduct(initialReview(reviewScan()), PRODUCTS.flour);
    const addedKey = state.rows.find((row) => row.group === 'added')!.key;

    expect(removeAddedRow(state, addedKey).rows.some((row) => row.group === 'added')).to.equal(false);
    expect(removeAddedRow(state, REVIEW_DETECTIONS.milk).rows).to.have.length(state.rows.length);
  });
});

