/// <reference types="cypress" />
// cardRating (features/results/cardRating): the badge props of a recipe card from its DTO. A pure helper, so no mount.
// The badge shows only when the recipe has at least one vote. Owner: qa-test.
import { cardRating } from '../../src/features/results/cardRating';

describe('cardRating', () => {
  it('gives the average and the count once the recipe has a vote', () => {
    expect(cardRating({ ratingAverage: 4.3, ratingCount: 12 })).to.deep.equal({ rating: { average: 4.3, count: 12 } });
    expect(cardRating({ ratingAverage: 1, ratingCount: 1 })).to.deep.equal({ rating: { average: 1, count: 1 } });
  });

  it('gives no badge for a count of 0', () => {
    expect(cardRating({ ratingAverage: null, ratingCount: 0 })).to.deep.equal({});
    expect(cardRating({ ratingAverage: 4, ratingCount: 0 })).to.deep.equal({});
  });

  it('gives no badge when the average or the count is missing', () => {
    expect(cardRating({})).to.deep.equal({});
    expect(cardRating({ ratingAverage: null, ratingCount: 3 })).to.deep.equal({});
    expect(cardRating({ ratingAverage: 4.5 })).to.deep.equal({});
  });
});
