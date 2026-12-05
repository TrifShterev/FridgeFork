// SourceLink kind="retailer": the safe attributes of a link that leaves FridgeFork for a shop. Owner: qa-test.
import { createElement } from 'react';
import { SourceLink } from '../../src/ui/SourceLink/SourceLink';
import { dc } from '../support/dc';
import { LANGS, t } from '../support/i18n';
import { mountApp } from '../support/mountApp';

describe('SourceLink retailer: attributes', () => {
  it('opens in a new tab with rel exactly "noopener noreferrer" (no nofollow, no ugc: the shop is admin-vetted)', () => {
    mountApp('en', createElement(SourceLink, { href: 'https://shop.e2e.test/search?q=milk', kind: 'retailer', label: 'Open in Shop', 'data-cy': 'l' }));

    dc('l').should('have.attr', 'href', 'https://shop.e2e.test/search?q=milk');
    dc('l').should('have.attr', 'target', '_blank');
    dc('l').should('have.attr', 'rel', 'noopener noreferrer');
    dc('l').invoke('attr', 'rel').should('not.contain', 'nofollow').and('not.contain', 'ugc');
    dc('l').should('contain.text', 'Open in Shop');
    dc('l').should('contain.text', t('en', 'tags.opensNewTab'));
  });

  it('the web variant keeps nofollow and ugc, the catalogue variant does not', () => {
    mountApp('en', createElement('div', null, createElement(SourceLink, { href: 'https://example.com/r', kind: 'web', 'data-cy': 'web' }), createElement(SourceLink, { href: 'https://example.com/r', kind: 'catalogue', 'data-cy': 'cat' })));

    dc('web').should('have.attr', 'rel', 'noopener noreferrer nofollow ugc');
    dc('cat').should('have.attr', 'rel', 'noopener noreferrer');
  });

  it('without a label the generic "Open the shop" text is used', () => {
    mountApp('en', createElement(SourceLink, { href: 'https://shop.e2e.test/', kind: 'retailer', 'data-cy': 'l' }));

    dc('l').should('contain.text', t('en', 'tags.openShop'));
  });

  LANGS.forEach((lang) => {
    it(`${lang}: the generic text and the "opens in a new tab" hint are translated`, () => {
      mountApp(lang, createElement(SourceLink, { href: 'https://shop.e2e.test/', kind: 'retailer', 'data-cy': 'l' }));

      dc('l').should('contain.text', t(lang, 'tags.openShop')).and('contain.text', t(lang, 'tags.opensNewTab'));
    });
  });
});

describe('SourceLink retailer: unsafe URLs render nothing', () => {
  [
    ['http', 'http://shop.e2e.test/'],
    ['javascript', 'javascript:alert(1)'],
    ['data', 'data:text/html,<b>x</b>'],
    ['relative', '/search?q=milk'],
    ['protocol-relative', '//shop.e2e.test/'],
    ['empty', ''],
    ['not a URL', 'nonsense'],
  ].forEach(([name, href]) => {
    it(`${name}: no anchor`, () => {
      mountApp('en', createElement('div', { 'data-cy': 'box' }, createElement(SourceLink, { href, kind: 'retailer', 'data-cy': 'l' })));

      dc('box').should('exist');
      dc('l').should('not.exist');
      dc('box').find('a').should('not.exist');
    });
  });

  it('null and undefined render nothing', () => {
    mountApp('en', createElement('div', { 'data-cy': 'box' }, createElement(SourceLink, { href: null, kind: 'retailer' }), createElement(SourceLink, { href: undefined, kind: 'retailer' })));

    dc('box').find('a').should('not.exist');
  });
});

describe('SourceLink retailer: onOpen', () => {
  it('is called when the link is followed, and only for the retailer variant', () => {
    const onOpen = cy.stub().as('onOpen');
    mountApp('en', createElement('div', null, createElement(SourceLink, { href: 'https://shop.e2e.test/s', kind: 'retailer', onOpen, 'data-cy': 'l' }), createElement(SourceLink, { href: 'https://example.com/r', kind: 'web', onOpen, 'data-cy': 'web' })));
    // A click on a target=_blank link would open a tab; keep the test on the page.
    dc('l').invoke('attr', 'target', '_self').invoke('attr', 'href', '#shop');
    dc('web').invoke('attr', 'target', '_self').invoke('attr', 'href', '#web');

    dc('l').click();
    cy.get('@onOpen').should('have.been.calledOnce');
    dc('web').click();
    cy.get('@onOpen').should('have.been.calledOnce');
  });
});
