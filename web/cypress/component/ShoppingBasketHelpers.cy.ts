// The pure helpers of the Smart Shopping Basket, tested without mounting anything (Cypress is the only UI test tool): the
// grouping and include rule, the term and link re-check, the error kinds, the per-tab "opened" marks, the pack text, the
// copy-as-text builder and the admin form's client mirror of the server's URL rules. Owner: qa-test.
import { ApiError } from '../../src/api/problem';
import {
  basketErrorKind,
  groupBasket,
  groupOf,
  isIncluded,
  markOpened,
  packText,
  readOpened,
  retailerLink,
  termOf,
} from '../../src/features/shoppingBasket/basketModel';
import { formatShopListText } from '../../src/features/shoppingList/shoppingListText';
import {
  CODE_PATTERN,
  homeUrlError,
  MAX_CODE_LENGTH,
  sampleLink,
  templateError,
} from '../../src/features/admin/retailers/retailerRules';
import i18n, { activateLanguage } from '../../src/i18n/i18n';
import { basketItem, FLOUR, SALT, TOMATO } from '../support/shoppingBasketFixtures';
import { LANGS, t as text } from '../support/i18n';

const SHOP = 'https://shop.e2e.test/';

describe('Basket model: groups', () => {
  it('Ready needs a pack estimate, Check pack size an amount without one, No amount nothing to compare', () => {
    expect(groupOf(FLOUR)).to.equal('ready');
    expect(groupOf(TOMATO)).to.equal('checkPack');
    expect(groupOf(SALT)).to.equal('noAmount');
  });

  it('groups keep the list order inside a group, in the order Ready, Check, No amount, and drop empty groups', () => {
    const other = basketItem('p-other', 'Other', { searchTermReviewed: false });
    const groups = groupBasket([SALT, TOMATO, FLOUR, other]);

    expect(groups.map((g) => g.group)).to.deep.equal(['ready', 'checkPack', 'noAmount']);
    expect(groups[1]?.items.map((i) => i.productId)).to.deep.equal(['p-tomato', 'p-other']);
    expect(groupBasket([FLOUR]).map((g) => g.group)).to.deep.equal(['ready']);
    expect(groupBasket([])).to.deep.equal([]);
  });
});

describe('Basket model: include and term', () => {
  it('pantry staples start left out, everything else starts in', () => {
    expect(isIncluded(SALT, new Map())).to.equal(false);
    expect(isIncluded(TOMATO, new Map())).to.equal(true);
  });

  it('the user\'s own choice wins either way', () => {
    expect(isIncluded(SALT, new Map([[SALT.productId, true]]))).to.equal(true);
    expect(isIncluded(TOMATO, new Map([[TOMATO.productId, false]]))).to.equal(false);
  });

  it('the term is the session edit when it has text, else the server\'s term', () => {
    expect(termOf(TOMATO, new Map())).to.equal(TOMATO.searchTerm);
    expect(termOf(TOMATO, new Map([[TOMATO.productId, '  cherry tomato ']]))).to.equal('cherry tomato');
    expect(termOf(TOMATO, new Map([[TOMATO.productId, '   ']]))).to.equal(TOMATO.searchTerm);
    expect(termOf(TOMATO, new Map([['other-product', 'x']]))).to.equal(TOMATO.searchTerm);
  });
});

describe('Basket model: the link re-check', () => {
  it('keeps an https link on the retailer\'s own host', () => {
    expect(retailerLink('https://shop.e2e.test/search?q=milk', SHOP)).to.equal('https://shop.e2e.test/search?q=milk');
  });

  it('refuses anything else: null, empty, http, another host, a look-alike, javascript, a bad home', () => {
    expect(retailerLink(null, SHOP)).to.equal(null);
    expect(retailerLink('', SHOP)).to.equal(null);
    expect(retailerLink('http://shop.e2e.test/search?q=milk', SHOP)).to.equal(null);
    expect(retailerLink('https://evil.example/search?q=milk', SHOP)).to.equal(null);
    expect(retailerLink('https://shop.e2e.test.evil.example/s', SHOP)).to.equal(null);
    expect(retailerLink('https://eshop.e2e.test/s', SHOP)).to.equal(null);
    expect(retailerLink('javascript:alert(1)', SHOP)).to.equal(null);
    expect(retailerLink('https://shop.e2e.test/s', 'http://shop.e2e.test/')).to.equal(null);
    expect(retailerLink('https://shop.e2e.test/s', 'nonsense')).to.equal(null);
  });
});

describe('Basket model: error kinds', () => {
  const problem = (status: number, code?: string) => new ApiError(status, { type: 'https://fridgefork.app/problems/forbidden', title: 't', status, ...(code ? { code } : {}) }, 'x');

  it('maps the problem codes the basket endpoints answer with', () => {
    expect(basketErrorKind(problem(403, 'feature-requires-pro'))).to.equal('requiresPro');
    expect(basketErrorKind(problem(403, 'feature-disabled'))).to.equal('disabled');
    expect(basketErrorKind(problem(404))).to.equal('notFound');
    expect(basketErrorKind(problem(500))).to.equal('other');
    expect(basketErrorKind(new Error('boom'))).to.equal('other');
    expect(basketErrorKind(null)).to.equal('other');
  });
});

describe('Basket model: the "opened" marks live in the tab session, per shop', () => {
  beforeEach(() => {
    window.sessionStorage.clear();
  });

  it('records products per shop and reads them back', () => {
    expect([...readOpened('shop-a')]).to.deep.equal([]);
    markOpened('shop-a', 'p-1');
    markOpened('shop-a', 'p-2');
    markOpened('shop-a', 'p-1');
    markOpened('shop-b', 'p-9');

    expect([...readOpened('shop-a')]).to.deep.equal(['p-1', 'p-2']);
    expect([...readOpened('shop-b')]).to.deep.equal(['p-9']);
  });

  it('a damaged value is ignored, never thrown', () => {
    window.sessionStorage.setItem('ff.shopBasket.opened.v1', '{not json');
    expect([...readOpened('shop-a')]).to.deep.equal([]);
    window.sessionStorage.setItem('ff.shopBasket.opened.v1', '"text"');
    expect([...readOpened('shop-a')]).to.deep.equal([]);
    window.sessionStorage.setItem('ff.shopBasket.opened.v1', JSON.stringify({ 'shop-a': ['p-1', 7, null] }));
    expect([...readOpened('shop-a')]).to.deep.equal(['p-1']);
  });
});

describe('Basket model: the pack text and the copy-as-text list', () => {
  LANGS.forEach((lang) => {
    it(`${lang}: "≈ packs × pack" for a ready row, empty for the others`, () => {
      cy.then(() => activateLanguage(lang)).then(() => {
        const t = i18n.getFixedT(lang);
        const out = packText(t, lang, FLOUR);

        expect(out).to.contain('2');
        expect(out).to.contain('500');
        expect(packText(t, lang, TOMATO)).to.equal('');
        expect(packText(t, lang, SALT)).to.equal('');
      });
    });
  });

  it('formats "Shopping list · Shop" then one dash line per product, with the amount when there is one', () => {
    cy.then(() => activateLanguage('en')).then(() => {
      const t = i18n.getFixedT('en');
      const out = formatShopListText(t, 'Shop A', [
        { term: 'jauho', amount: '550 g' },
        { term: 'suola', amount: '' },
      ]);
      const lines = out.split('\n');

      expect(lines[0]).to.contain(text('en', 'shoppingList.title'));
      expect(lines[0]).to.contain('Shop A');
      expect(lines[1]).to.contain('- jauho');
      expect(lines[1]).to.contain('550 g');
      expect(lines[2]).to.equal('- suola');
      expect(formatShopListText(t, 'Shop A', [])).to.equal('');
    });
  });
});

describe('Admin retailer rules: the code, the home URL and the templates mirror the server', () => {
  it('the code pattern: letters and digits joined by single hyphens, at most 40 characters', () => {
    expect(MAX_CODE_LENGTH).to.equal(40);
    ['a', 's-kaupat', 'A1-b2'].forEach((code) => {
      expect(CODE_PATTERN.test(code), code).to.equal(true);
    });
    ['', '-a', 'a-', 'a--b', 'a b', 'a_b', 'ä'].forEach((code) => {
      expect(CODE_PATTERN.test(code), code).to.equal(false);
    });
  });

  it('home: required, https only, no credentials, no fragment', () => {
    expect(homeUrlError('')).to.equal('required');
    expect(homeUrlError('   ')).to.equal('required');
    expect(homeUrlError('nonsense')).to.equal('invalid');
    expect(homeUrlError('http://shop.e2e.test/')).to.equal('notHttps');
    expect(homeUrlError('https://u:p@shop.e2e.test/')).to.equal('credentials');
    expect(homeUrlError('https://shop.e2e.test/#top')).to.equal('fragment');
    expect(homeUrlError('https://shop.e2e.test/')).to.equal(null);
    expect(homeUrlError('  https://shop.e2e.test  ')).to.equal(null);
  });

  it('template: exactly one {q}, in the query or the last path segment, https, the same host, no credentials, no fragment', () => {
    const ok = (template: string) => templateError(template, SHOP);

    expect(ok('https://shop.e2e.test/search?q={q}')).to.equal(null);
    expect(ok('https://shop.e2e.test/hae/{q}')).to.equal(null);
    expect(ok('')).to.equal('required');
    expect(ok('https://shop.e2e.test/search')).to.equal('placeholder');
    expect(ok('https://shop.e2e.test/s?q={q}&r={q}')).to.equal('placeholder');
    expect(ok('https://shop.e2e.test/{q}/more')).to.equal('placeholder');
    expect(ok('http://shop.e2e.test/s?q={q}')).to.equal('notHttps');
    expect(ok('https://u:p@shop.e2e.test/s?q={q}')).to.equal('credentials');
    expect(ok('https://shop.e2e.test/s?q={q}#x')).to.equal('fragment');
    expect(ok('https://other.e2e.test/s?q={q}')).to.equal('otherHost');
  });

  it('the sample link puts the encoded term where {q} is, and only for a valid template', () => {
    expect(sampleLink('https://shop.e2e.test/s?q={q}', SHOP, 'maito & kerma')).to.equal('https://shop.e2e.test/s?q=maito%20%26%20kerma');
    expect(sampleLink('https://shop.e2e.test/s', SHOP, 'maito')).to.equal(null);
    expect(sampleLink('https://other.e2e.test/s?q={q}', SHOP, 'maito')).to.equal(null);
  });
});
