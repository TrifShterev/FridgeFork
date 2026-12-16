// features/results/spinRounds: the rounds a signed-in user reached, kept per owner and scope in localStorage for 24 hours, so a
// remount or reload continues from the round the user was on. Pure helpers, no mount. Owner: qa-test.
import { emptySpinRounds, loadSpinRounds, saveSpinRounds } from '../../src/features/results/spinRounds';

const KEY = 'ff.spinRounds.v1';
const HOUR = 60 * 60 * 1000;

function rounds(scope: string, recipes = 0, menus = 0, maxRecipes = recipes, maxMenus = menus) {
  return { scope, recipes, menus, maxRecipes, maxMenus };
}

describe('spinRounds', () => {
  beforeEach(() => {
    window.localStorage.removeItem(KEY);
  });

  afterEach(() => {
    window.localStorage.removeItem(KEY);
  });

  it('a save is read back for the same owner and scope', () => {
    saveSpinRounds('u-1', rounds('fridge-a', 3, 4, 5, 6));

    expect(loadSpinRounds('u-1', 'fridge-a')).to.deep.equal(rounds('fridge-a', 3, 4, 5, 6));
  });

  it('nothing saved, or no owner (a guest), gives zeros', () => {
    expect(loadSpinRounds('u-1', 'fridge-a')).to.deep.equal(emptySpinRounds('fridge-a'));
    saveSpinRounds('u-1', rounds('fridge-a', 3, 3));
    expect(loadSpinRounds(null, 'fridge-a')).to.deep.equal(emptySpinRounds('fridge-a'));
  });

  it('rounds are kept per owner', () => {
    saveSpinRounds('u-1', rounds('fridge-a', 2, 1));
    saveSpinRounds('u-2', rounds('fridge-a', 7, 8));

    expect(loadSpinRounds('u-1', 'fridge-a')).to.deep.equal(rounds('fridge-a', 2, 1));
    expect(loadSpinRounds('u-2', 'fridge-a')).to.deep.equal(rounds('fridge-a', 7, 8));
    expect(loadSpinRounds('u-3', 'fridge-a')).to.deep.equal(emptySpinRounds('fridge-a'));
  });

  it('another scope (another fridge) gives zeros, and saving a new scope replaces the owner\'s old one', () => {
    saveSpinRounds('u-1', rounds('fridge-a', 4, 4));
    expect(loadSpinRounds('u-1', 'fridge-b')).to.deep.equal(emptySpinRounds('fridge-b'));

    saveSpinRounds('u-1', rounds('fridge-b', 1, 0));
    expect(loadSpinRounds('u-1', 'fridge-a')).to.deep.equal(emptySpinRounds('fridge-a'));
    expect(loadSpinRounds('u-1', 'fridge-b')).to.deep.equal(rounds('fridge-b', 1, 0));
  });

  it('an entry is good for 24 hours and then ignored', () => {
    cy.clock(Date.UTC(2026, 11, 14, 10, 0, 0), ['Date']);
    cy.then(() => saveSpinRounds('u-1', rounds('fridge-a', 4, 4)));

    cy.tick(23 * HOUR);
    cy.then(() => expect(loadSpinRounds('u-1', 'fridge-a')).to.deep.equal(rounds('fridge-a', 4, 4)));

    cy.tick(2 * HOUR);
    cy.then(() => expect(loadSpinRounds('u-1', 'fridge-a')).to.deep.equal(emptySpinRounds('fridge-a')));
  });

  [
    ['not JSON', '{nope'],
    ['an array', '[1,2]'],
    ['a number', '5'],
    ['null', 'null'],
  ].forEach(([name, raw]) => {
    it(`an invalid stored value (${name}) gives zeros`, () => {
      window.localStorage.setItem(KEY, raw as string);

      expect(loadSpinRounds('u-1', 'fridge-a')).to.deep.equal(emptySpinRounds('fridge-a'));
    });
  });

  it('an entry without a saved time, or with a non-object owner entry, gives zeros', () => {
    window.localStorage.setItem(KEY, JSON.stringify({ 'u-1': { scope: 'fridge-a', recipes: 3, menus: 3, maxRecipes: 3, maxMenus: 3 } }));
    expect(loadSpinRounds('u-1', 'fridge-a')).to.deep.equal(emptySpinRounds('fridge-a'));
  });

  it('counts outside 0..20, fractions and non-numbers read as 0', () => {
    window.localStorage.setItem(
      KEY,
      JSON.stringify({ 'u-1': { scope: 'fridge-a', recipes: 21, menus: -1, maxRecipes: 2.5, maxMenus: 'x', savedAt: Date.now() } }),
    );
    expect(loadSpinRounds('u-1', 'fridge-a')).to.deep.equal(emptySpinRounds('fridge-a'));

    window.localStorage.setItem(
      KEY,
      JSON.stringify({ 'u-1': { scope: 'fridge-a', recipes: 20, menus: 0, maxRecipes: 20, maxMenus: 1, savedAt: Date.now() } }),
    );
    expect(loadSpinRounds('u-1', 'fridge-a')).to.deep.equal(rounds('fridge-a', 20, 0, 20, 1));
  });

  it('broken storage reads as zeros and a save does not throw', () => {
    cy.stub(Storage.prototype, 'getItem').throws(new Error('blocked'));
    cy.stub(Storage.prototype, 'setItem').throws(new Error('full'));

    cy.then(() => {
      expect(loadSpinRounds('u-1', 'fridge-a')).to.deep.equal(emptySpinRounds('fridge-a'));
      expect(() => saveSpinRounds('u-1', rounds('fridge-a', 1, 1))).not.to.throw();
    });
  });
});
