// Smart Shopping Basket: the promises of the public blog article "From shopping list to local markets and suppliers"
// (docs/blog-drafts/en/from-shopping-list-to-local-markets-and-suppliers.md), end to end, plus the 390 px layout of the three
// steps. Written by qa-test; real app, API and the seeded database (public FI shop "e2e-shop", restricted "e2e-wholesale").
// The shop hosts are blocked with cy.intercept: nothing leaves for a real site. Fine-grained rules (pack text, pantry note,
// edit word, wholesale reminder, copy/share) are component specs (ShoppingBasket*.cy.ts); this file proves they hold together.
import { signInThroughForm } from '../support/auth';
import { E2E_PRO, E2E_USER } from '../support/e2eData';
import { fillList, freshAccount } from '../support/shoppingListApi';

const BASKET = '/en/shopping-list/shop';
const LIST = '/en/shopping-list';

beforeEach(() => {
  cy.intercept({ hostname: /\.e2e\.test$/ }, { statusCode: 204, body: '' });
});

/** Choose the public shop (step 1) and go on to the product check (step 2). */
function toReview() {
  cy.dataCy('shopping-basket-choose').should('be.visible');
  cy.dataCy('shopping-basket-shop-e2e-shop-card').click();
  cy.dataCy('shopping-basket-continue').should('be.enabled').click();
  cy.dataCy('shopping-basket-review').should('be.visible');
}

describe('Blog promise: the entry on the shopping list and the three steps', () => {
  it('a Pro user finds "Shop missing products" on the list and walks the three named steps', () => {
    freshAccount(E2E_PRO).then((token) => {
      fillList(token);
      signInThroughForm('en', E2E_PRO);
      cy.visit(LIST);
      cy.dataCy('shopping-basket-entry').should('be.visible').and('contain.text', 'Shop missing products').click();
      cy.location('pathname').should('eq', BASKET);

      cy.dataCy('shopping-basket-steps').should('contain.text', 'Choose a shop').and('contain.text', 'Check products').and('contain.text', 'Go shopping');
      cy.dataCy('shopping-basket-title').should('contain.text', 'Shop missing products');
      toReview();
      cy.dataCy('shopping-basket-review-continue').click();
      cy.dataCy('shopping-basket-handoff').should('be.visible');
      cy.dataCy('shopping-basket-notice').should('contain.text', 'Nothing is ordered or paid yet. You finish at E2E Shop.');
    });
  });

  it('a free user has no entry on the list, although the list has products', () => {
    freshAccount(E2E_USER).then((token) => {
      fillList(token);
      signInThroughForm('en', E2E_USER);
      cy.visit(LIST);
      cy.dataCy('shopping-list-copy').should('be.visible'); // the page is loaded and shows its actions
      cy.dataCy('shopping-basket-entry').should('not.exist');
    });
  });
});

describe('Blog promise: only what is still to buy, unticking, and no prices or stock', () => {
  it('lists only unbought products with amounts; an unticked product is not in the hand-off; no price or stock anywhere', () => {
    freshAccount(E2E_PRO).then((token) => {
      fillList(token).then((ids) => {
        // Buy one product on the list: it must not come back in the basket.
        cy.request({ method: 'PATCH', url: `/api/v1/me/shopping-list/items/${ids.Salmon}`, headers: { Authorization: `Bearer ${token}` }, body: { isChecked: true } })
          .its('status')
          .should('eq', 204);

        signInThroughForm('en', E2E_PRO);
        cy.visit(BASKET);
        toReview();
        cy.dataCy('shopping-basket-skipped').should('be.visible');
        cy.get(`[data-cy="shopping-basket-row"][data-product-id="${ids.Salmon}"]`).should('not.exist');
        cy.dataCy('shopping-basket-row').should('have.length', 4);
        cy.get(`[data-cy="shopping-basket-row"][data-product-id="${ids.Milk}"]`).invoke('text').should('match', /\d/); // an amount is shown
        cy.dataCy('shopping-basket-row-term').each(($term) => expect($term.text().trim()).not.to.equal(''));

        // Untick Olives: the review count falls and the hand-off has no row for it.
        cy.get(`[data-cy="shopping-basket-row"][data-product-id="${ids.Olives}"]`).find('[data-cy="shopping-basket-row-include"]').uncheck({ force: true });
        cy.dataCy('shopping-basket-review-continue').should('contain.text', '3');
        cy.dataCy('shopping-basket-review-continue').click();
        cy.dataCy('shopping-basket-handoff').should('be.visible');
        cy.dataCy('shopping-basket-handoff-row').should('have.length', 3);
        cy.get(`[data-cy="shopping-basket-handoff-row"][data-product-id="${ids.Olives}"]`).should('not.exist');
        cy.get(`[data-cy="shopping-basket-handoff-row"][data-product-id="${ids.Salmon}"]`).should('not.exist');
        cy.dataCy('shopping-basket-open').should('have.length', 3);

        // No prices, no stock: not in any step's text, not in the API answers.
        cy.dataCy('shopping-basket-handoff').invoke('text').should('not.match', /[€$£]|\bEUR\b|\bprices?\b|in stock|out of stock/i);
        cy.request({ url: '/api/v1/me/shopping-basket', qs: { retailer: 'e2e-shop', lang: 'en' }, headers: { Authorization: `Bearer ${token}` } }).then(({ body }) => {
          expect(JSON.stringify(body)).not.to.match(/"[^"]*(price|stock|availab|cost)[^"]*"\s*:/i);
        });
        cy.request({ url: '/api/v1/me/shopping-basket/retailers', qs: { country: 'FI' }, headers: { Authorization: `Bearer ${token}` } }).then(({ body }) => {
          expect(JSON.stringify(body)).not.to.match(/"[^"]*(price|stock|availab|cost)[^"]*"\s*:/i);
        });
      });
    });
  });
});

describe('Mobile layout (390 x 844) of the three steps', () => {
  const noHorizontalOverflow = () =>
    cy.window().then((win) => {
      expect(win.document.documentElement.scrollWidth, 'document scrollWidth').to.be.at.most(win.innerWidth);
    });

  /** The element is on screen inside the viewport width, big enough to tap, and not covered at its centre. */
  const tappable = ($el: JQuery<HTMLElement>) => {
    const el = $el[0] as HTMLElement;
    el.scrollIntoView({ block: 'center' });
    const rect = el.getBoundingClientRect();
    const view = el.ownerDocument.defaultView as Window;
    expect(rect.left, 'left edge').to.be.at.least(0);
    expect(rect.right, 'right edge').to.be.at.most(view.innerWidth);
    expect(rect.width, 'width').to.be.at.least(24);
    expect(rect.height, 'height').to.be.at.least(24);
    const top = el.ownerDocument.elementFromPoint(rect.left + rect.width / 2, rect.top + rect.height / 2);
    const describeEl = (n: Element | null) => (n === null ? 'null' : `<${n.tagName.toLowerCase()} data-cy=${n.getAttribute('data-cy') ?? '-'} class=${String(n.getAttribute('class'))}>`);
    expect(top !== null && el.contains(top), `${describeEl(el)} not covered; top element is ${describeEl(top)}`).to.equal(true);
  };

  it('stacks without sideways scrolling; every product link and the Copy list and Share buttons are visible and tappable', () => {
    cy.viewport(390, 844);
    freshAccount(E2E_PRO).then((token) => {
      fillList(token);
      signInThroughForm('en', E2E_PRO);
      cy.visit(BASKET);

      // Step 1: Choose a shop.
      cy.dataCy('shopping-basket-steps').should('be.visible');
      cy.dataCy('shopping-basket-choose').should('be.visible');
      cy.dataCy('shopping-basket-shops').should('be.visible');
      noHorizontalOverflow();
      cy.dataCy('shopping-basket-shop-e2e-shop-card').then(tappable);
      cy.dataCy('shopping-basket-shop-e2e-shop-card').click();
      cy.dataCy('shopping-basket-continue').should('be.enabled').then(tappable);
      cy.dataCy('shopping-basket-continue').click();

      // Step 2: Check products.
      cy.dataCy('shopping-basket-review').should('be.visible');
      cy.dataCy('shopping-basket-steps').should('be.visible');
      noHorizontalOverflow();
      cy.dataCy('shopping-basket-row').should('have.length.greaterThan', 0);
      cy.dataCy('shopping-basket-row-include').first().closest('label').then(tappable); // the label is the tap target; the input is visually replaced
      cy.dataCy('shopping-basket-review-continue').should('be.enabled').then(tappable);
      cy.dataCy('shopping-basket-review-continue').click();

      // Step 3: Go shopping.
      cy.dataCy('shopping-basket-handoff').should('be.visible');
      cy.dataCy('shopping-basket-steps').should('be.visible');
      noHorizontalOverflow();
      cy.dataCy('shopping-basket-notice').should('be.visible');
      cy.dataCy('shopping-basket-open').should('have.length.greaterThan', 0).each(($link) => {
        expect($link.attr('href')).to.match(/^https:\/\/shop\.e2e\.test\/search\?q=/);
        tappable($link);
      });
      cy.dataCy('shopping-basket-copy').should('be.visible').and('not.be.disabled').then(tappable);
      cy.dataCy('shopping-basket-share').should('be.visible').and('not.be.disabled').then(tappable);
      cy.dataCy('shopping-basket-go-to-shop').then(tappable);
      noHorizontalOverflow();
    });
  });
});

describe('Blog promise: an edited search word is the one the shop link searches for', () => {
  it('an edited word replaces {q} in the shop link (encoded, same host); unedited items keep the server link', () => {
    freshAccount(E2E_PRO).then((token) => {
      fillList(token).then((ids) => {
        signInThroughForm('en', E2E_PRO);
        cy.visit(BASKET);
        toReview();
        cy.get(`[data-cy="shopping-basket-row"][data-product-id="${ids.Milk}"]`).within(() => {
          cy.dataCy('shopping-basket-row-term-edit').click();
          cy.dataCy('shopping-basket-row-term-input').clear().type('rasvaton maito');
          cy.dataCy('shopping-basket-row-term-done').click();
        });
        cy.dataCy('shopping-basket-review-continue').click();
        cy.dataCy('shopping-basket-handoff').should('be.visible');

        cy.get(`[data-cy="shopping-basket-handoff-row"][data-product-id="${ids.Milk}"]`)
          .find('[data-cy="shopping-basket-open"]')
          .should('have.attr', 'href', 'https://shop.e2e.test/search?q=rasvaton%20maito')
          .and('have.attr', 'target', '_blank')
          .and('have.attr', 'rel', 'noopener noreferrer');
        cy.dataCy('shopping-basket-handoff-edited-note').should('not.exist'); // no "the link still searches for ..." any more

        // An item that was not edited keeps the link the server built.
        cy.get(`[data-cy="shopping-basket-handoff-row"][data-product-id="${ids.Butter}"]`)
          .find('[data-cy="shopping-basket-open"]')
          .should('have.attr', 'href')
          .and('match', /^https:\/\/shop\.e2e\.test\/search\?q=(?!rasvaton)/);
      });
    });
  });
});
