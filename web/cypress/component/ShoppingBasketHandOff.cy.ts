// HandOff (step 3): nothing is ordered, one safe search link per product (a link on a foreign host or without https shows "No
// link for this product"), opened marks live for the tab, the wholesale hint, copy and share (with the copy fallback), and the
// copied text uses the edited words, and an edited word is put into the server's search template (no template: no link).
// Pure props, no network. Owner: qa-test.
import { createElement } from 'react';
import { HandOff, type HandOffProps } from '../../src/features/shoppingBasket/HandOff';
import { dc } from '../support/dc';
import { LANGS, t } from '../support/i18n';
import { mountConnected } from '../support/mountConnected';
import { basketItem, basketResponse, basketWithoutTemplate, basketWithoutTemplateKey, FLOUR, SHOP_A, SHOP_A_TEMPLATE, TOMATO, WHOLESALE } from '../support/shoppingBasketFixtures';

function mountHandOff(overrides: Partial<HandOffProps> = {}, lang: 'bg' | 'en' | 'fi' = 'en') {
  const onBack = cy.stub().as('onBack');
  const items = [...(overrides.items ?? [FLOUR, TOMATO])];
  mountConnected(lang, createElement(HandOff, { basket: basketResponse(items), items, edits: new Map(), onBack, ...overrides }));
  dc('shopping-basket-handoff').should('be.visible');
}

/** Replaces the clipboard writer with a stub that succeeds (or fails). */
function stubClipboard(succeeds = true) {
  cy.window().then((win) => {
    const writeText = succeeds ? cy.stub().resolves() : cy.stub().rejects(new Error('denied'));
    Object.defineProperty(win.navigator, 'clipboard', { value: { writeText }, configurable: true });
    cy.wrap(writeText).as('writeText');
  });
}

/** Keeps a click on a shop link on the page (a real click would open a tab). */
function keepOnPage(selector: string) {
  cy.get(selector).each(($a) => {
    $a.attr('target', '_self');
    $a.attr('href', '#stay');
  });
}

beforeEach(() => {
  cy.window().then((win) => win.sessionStorage.clear());
});

describe('HandOff: the notice and the shop kind', () => {
  it('says that nothing is ordered or paid, and names the shop', () => {
    mountHandOff();

    dc('shopping-basket-notice').should('have.text', t('en', 'shoppingBasket.handoff.notice', { shop: 'Shop A' })).and('have.attr', 'role', 'note');
    dc('shopping-basket-handoff').should('contain.text', t('en', 'shoppingBasket.handoff.title', { shop: 'Shop A' }));
  });

  it('a consumer shop has no wholesale hint', () => {
    mountHandOff();

    dc('shopping-basket-wholesale-hint').should('not.exist');
  });

  it('a wholesale shop tells the user to sign in to the business account', () => {
    mountHandOff({ basket: basketResponse([FLOUR], { retailer: WHOLESALE }), items: [FLOUR] });

    dc('shopping-basket-wholesale-hint').should('have.text', t('en', 'shoppingBasket.handoff.wholesale', { shop: 'Wholesale Co' }));
  });
});

describe('HandOff: the blog link', () => {
  // G2 (from-shopping-list-to-local-markets-and-suppliers) per language.
  const SLUGS = { en: 'from-shopping-list-to-local-markets-and-suppliers', bg: 'ot-spisaka-za-pazaruvane-do-pazara-i-dostavchika', fi: 'ostoslistasta-toreille-ja-tukkuihin' } as const;
  LANGS.forEach((lang) => {
    it(`${lang}: links to the markets and suppliers article`, () => {
      mountHandOff({}, lang);

      dc('shop-handoff-blog-link').should('be.visible').and('have.attr', 'href', `/${lang}/blog/${SLUGS[lang]}`);
    });
  });
});

describe('HandOff: one safe link per product', () => {
  it('each row opens the shop search in a new tab with rel "noopener noreferrer" and the server\'s link', () => {
    mountHandOff();

    dc('shopping-basket-handoff-row').should('have.length', 2);
    dc('shopping-basket-open').first().should('have.attr', 'href', FLOUR.links.search).and('have.attr', 'target', '_blank').and('have.attr', 'rel', 'noopener noreferrer');
    dc('shopping-basket-open').first().should('contain.text', t('en', 'shoppingBasket.handoff.openIn', { shop: 'Shop A' }));
    dc('shopping-basket-open').each(($a) => {
      expect($a.attr('href')).to.match(/^https:\/\//);
    });
  });

  it('a link on another host renders no link, only "No link for this product"', () => {
    const foreign = basketItem('p-foreign', 'Foreign', { links: { search: 'https://evil.example/search?q=x', product: null } });
    mountHandOff({ items: [foreign] });

    dc('shopping-basket-open').should('not.exist');
    dc('shopping-basket-no-link').should('have.text', t('en', 'shoppingBasket.handoff.noLink'));
  });

  [
    ['http', 'http://shop-a.e2e.test/search?q=x'],
    ['javascript', 'javascript:alert(1)'],
    ['a look-alike host', 'https://shop-a.e2e.test.evil.example/s'],
    ['null', null],
  ].forEach(([name, href]) => {
    it(`${name}: no link`, () => {
      mountHandOff({ items: [basketItem('p-x', 'X', { links: { search: href as string | null, product: null } })] });

      dc('shopping-basket-open').should('not.exist');
      dc('shopping-basket-no-link').should('exist');
    });
  });

  it('shows the amount and the pack estimate of a ready row and the word to search for', () => {
    mountHandOff({ items: [FLOUR] });

    dc('shopping-basket-handoff-row').should('contain.text', 'Flour').and('contain.text', '550').and('contain.text', FLOUR.searchTerm);
    dc('shopping-basket-handoff-row').should('contain.text', '×');
  });

  it('an edited word replaces the shown word, with no "still searches for" note', () => {
    mountHandOff({ items: [TOMATO], edits: new Map([[TOMATO.productId, 'cherry tomato']]) });

    dc('shopping-basket-handoff-row').should('contain.text', 'cherry tomato');
    dc('shopping-basket-handoff-edited-note').should('not.exist');
  });

  it('an unedited row has no edited note', () => {
    mountHandOff({ items: [TOMATO] });

    dc('shopping-basket-handoff-edited-note').should('not.exist');
  });

  describe('an edited word is the one the link searches for', () => {
    const href = () => dc('shopping-basket-open').first();

    [
      ['a space', 'cherry tomato', 'cherry%20tomato'],
      ['non-ASCII letters', 'täysmaito кисело', 't%C3%A4ysmaito%20%D0%BA%D0%B8%D1%81%D0%B5%D0%BB%D0%BE'],
      ['!\'()*', "wow!'()*", 'wow%21%27%28%29%2A'],
      ['&, / and #', 'a&b/c#d', 'a%26b%2Fc%23d'],
      ['surrounding spaces (trimmed)', '  oat milk  ', 'oat%20milk'],
    ].forEach(([name, edit, encoded]) => {
      it(`${name}: the link is the template with the encoded word`, () => {
        mountHandOff({ items: [TOMATO], edits: new Map([[TOMATO.productId, edit]]) });

        href().should('have.attr', 'href', SHOP_A_TEMPLATE.replace('{q}', encoded)).and('have.attr', 'target', '_blank');
      });
    });

    it('an unedited row keeps the server link, even when another row is edited', () => {
      mountHandOff({ items: [FLOUR, TOMATO], edits: new Map([[TOMATO.productId, 'cherry tomato']]) });

      href().should('have.attr', 'href', FLOUR.links.search);
      dc('shopping-basket-open').last().should('have.attr', 'href', SHOP_A_TEMPLATE.replace('{q}', 'cherry%20tomato'));
    });

    [
      ['a whitespace-only edit', '   '],
      ['an empty edit', ''],
      ['an edit equal to the suggestion', TOMATO.searchTerm],
      ['an edit equal to the suggestion plus spaces', `  ${TOMATO.searchTerm} `],
    ].forEach(([name, edit]) => {
      it(`${name} keeps the server link`, () => {
        mountHandOff({ items: [TOMATO], edits: new Map([[TOMATO.productId, edit]]) });

        href().should('have.attr', 'href', TOMATO.links.search);
      });
    });

    it('without a template, an edited row has no link, only "No link for this product"', () => {
      mountHandOff({ basket: basketWithoutTemplate([TOMATO]), items: [TOMATO], edits: new Map([[TOMATO.productId, 'cherry tomato']]) });

      dc('shopping-basket-open').should('not.exist');
      dc('shopping-basket-no-link').should('have.text', t('en', 'shoppingBasket.handoff.noLink'));
    });

    it('a response without the searchUrlTemplate key (older API) renders, and an edited row keeps the server search link', () => {
      const basket = basketWithoutTemplateKey([TOMATO]);
      expect('searchUrlTemplate' in basket).to.equal(false);
      mountHandOff({ basket, items: [TOMATO], edits: new Map([[TOMATO.productId, 'cherry tomato']]) });

      dc('shopping-basket-open').should('have.length', 1).and('have.attr', 'href', TOMATO.links.search);
      dc('shopping-basket-no-link').should('not.exist');
    });

    it('without a template, an unedited row has no link either (the server sent none)', () => {
      const basket = basketWithoutTemplate([TOMATO]);
      mountHandOff({ basket, items: basket.items });

      dc('shopping-basket-open').should('not.exist');
      dc('shopping-basket-no-link').should('exist');
    });

    it('a template on another host renders no link for an edited row', () => {
      mountHandOff({ basket: basketResponse([TOMATO], { searchUrlTemplate: 'https://evil.example/s?q={q}' }), items: [TOMATO], edits: new Map([[TOMATO.productId, 'cherry']]) });

      dc('shopping-basket-open').should('not.exist');
      dc('shopping-basket-no-link').should('exist');
    });

    it('following the edited link marks the product "Opened" under the shop and product id', () => {
      mountHandOff({ items: [TOMATO], edits: new Map([[TOMATO.productId, 'cherry tomato']]) });
      keepOnPage('[data-cy="shopping-basket-open"]');

      href().click();

      dc('shopping-basket-opened').should('have.length', 1).and('have.text', t('en', 'shoppingBasket.handoff.opened'));
      cy.window().then((win) => {
        expect(JSON.parse(win.sessionStorage.getItem('ff.shopBasket.opened.v1') ?? '{}')).to.deep.equal({ 'shop-a': [TOMATO.productId] });
      });
    });
  });

  it('the shop\'s home link is offered too, with the same attributes', () => {
    mountHandOff();

    dc('shopping-basket-go-to-shop').should('have.attr', 'href', SHOP_A.homeUrl).and('have.attr', 'target', '_blank').and('have.attr', 'rel', 'noopener noreferrer');
    dc('shopping-basket-go-to-shop').should('contain.text', t('en', 'shoppingBasket.handoff.goTo', { shop: 'Shop A' }));
  });
});

describe('HandOff: opened marks', () => {
  it('following a link marks that product "Opened" and remembers it for the tab session, per shop', () => {
    mountHandOff();
    dc('shopping-basket-opened').should('not.exist');
    keepOnPage('[data-cy="shopping-basket-open"]');

    dc('shopping-basket-open').first().click();

    dc('shopping-basket-opened').should('have.length', 1).and('have.text', t('en', 'shoppingBasket.handoff.opened'));
    cy.window().then((win) => {
      expect(JSON.parse(win.sessionStorage.getItem('ff.shopBasket.opened.v1') ?? '{}')).to.deep.equal({ 'shop-a': [FLOUR.productId] });
    });
  });

  it('a remount in the same tab still shows the mark; another shop does not', () => {
    cy.window().then((win) => win.sessionStorage.setItem('ff.shopBasket.opened.v1', JSON.stringify({ 'shop-a': [FLOUR.productId] })));
    mountHandOff();

    dc('shopping-basket-handoff-row').filter(`[data-product-id="${FLOUR.productId}"]`).find('[data-cy="shopping-basket-opened"]').should('exist');
    dc('shopping-basket-handoff-row').filter(`[data-product-id="${TOMATO.productId}"]`).find('[data-cy="shopping-basket-opened"]').should('not.exist');
    mountHandOff({ basket: basketResponse([FLOUR, TOMATO], { retailer: WHOLESALE }) });
    dc('shopping-basket-opened').should('not.exist');
  });

  it('the marks change nothing on the shopping list: opening sends no request', () => {
    cy.intercept('**/api/v1/**', cy.spy().as('anyApiCall'));
    mountHandOff();
    keepOnPage('[data-cy="shopping-basket-open"]');

    dc('shopping-basket-open').first().click();

    cy.get('@anyApiCall').should('not.have.been.called');
  });
});

describe('HandOff: copy and share', () => {
  it('copies "Shopping list · Shop" and one dash line per product with the edited word, then confirms with a toast', () => {
    mountHandOff({ items: [FLOUR, TOMATO], edits: new Map([[TOMATO.productId, 'cherry tomato']]) });
    stubClipboard();

    dc('shopping-basket-copy').click();

    cy.get('@writeText').should('have.been.calledOnce');
    cy.get('@writeText').then((stub) => {
      const text = (stub as unknown as sinon.SinonStub).firstCall.args[0] as string;
      const lines = text.split('\n');
      expect(lines[0]).to.contain(t('en', 'shoppingList.title')).and.contain('Shop A');
      expect(lines[1]).to.contain(`- ${FLOUR.searchTerm}`).and.contain('550');
      expect(lines[2]).to.contain('- cherry tomato');
    });
    dc('shopping-basket-copied-toast').should('contain.text', t('en', 'shoppingBasket.handoff.copied'));
  });

  it('a clipboard that refuses shows the error toast, never a crash', () => {
    mountHandOff();
    stubClipboard(false);

    dc('shopping-basket-copy').click();

    dc('shopping-basket-error-toast').should('contain.text', t('en', 'shoppingList.copyFailed'));
    dc('shopping-basket-copied-toast').should('not.exist');
  });

  it('Share without the Web Share API falls back to copying', () => {
    mountHandOff();
    stubClipboard();
    cy.window().then((win) => {
      Object.defineProperty(win.navigator, 'share', { value: undefined, configurable: true });
    });

    dc('shopping-basket-share').click();

    cy.get('@writeText').should('have.been.calledOnce');
    dc('shopping-basket-copied-toast').should('exist');
  });

  it('Share with the Web Share API hands the same text to the share sheet and does not copy', () => {
    mountHandOff();
    stubClipboard();
    cy.window().then((win) => {
      Object.defineProperty(win.navigator, 'share', { value: shareStub(cy.stub().resolves()), configurable: true });
    });

    dc('shopping-basket-share').click();

    cy.get('@share').should('have.been.calledOnce');
    cy.get('@share').then((stub) => {
      const args = (stub as unknown as sinon.SinonStub).firstCall.args[0] as { text: string };
      expect(args.text).to.contain('Shop A').and.contain(`- ${FLOUR.searchTerm}`);
    });
    cy.get('@writeText').should('not.have.been.called');
  });

  it('closing the share sheet (AbortError) is not a failure: no copy, no error toast', () => {
    mountHandOff();
    stubClipboard();
    cy.window().then((win) => {
      Object.defineProperty(win.navigator, 'share', { value: shareStub(cy.stub().rejects(new DOMException('closed', 'AbortError'))), configurable: true });
    });

    dc('shopping-basket-share').click();

    cy.get('@share').should('have.been.calledOnce');
    cy.get('@writeText').should('not.have.been.called');
    dc('shopping-basket-error-toast').should('not.exist');
  });

  it('any other share failure falls back to copying', () => {
    mountHandOff();
    stubClipboard();
    cy.window().then((win) => {
      Object.defineProperty(win.navigator, 'share', { value: shareStub(cy.stub().rejects(new Error('boom'))), configurable: true });
    });

    dc('shopping-basket-share').click();

    cy.get('@writeText').should('have.been.calledOnce');
  });
});

describe('HandOff: back', () => {
  it('"Back to the products" calls onBack', () => {
    mountHandOff();

    dc('shopping-basket-handoff-back').click();
    cy.get('@onBack').should('have.been.calledOnce');
  });

  LANGS.forEach((lang) => {
    it(`${lang}: the notice and the buttons are translated`, () => {
      mountHandOff({}, lang);

      dc('shopping-basket-notice').should('have.text', t(lang, 'shoppingBasket.handoff.notice', { shop: 'Shop A' }));
      dc('shopping-basket-copy').should('contain.text', t(lang, 'shoppingBasket.handoff.copy'));
      dc('shopping-basket-handoff-back').should('have.text', t(lang, 'shoppingBasket.handoff.backToReview'));
    });
  });
});

/** Registers a navigator.share stub under the alias "share". */
function shareStub<T>(stub: T): T {
  cy.wrap(stub).as('share');
  return stub;
}
