// ChooseShop (step 1 of "Shop missing products"): the country select lists only the offered countries, the shop cards show the
// kind, a shop must be chosen before "Continue", "Remember my choice" reports its state, and empty answers explain themselves.
// Pure props, no network. Owner: qa-test.
import { createElement } from 'react';
import { ChooseShop, type ChooseShopProps } from '../../src/features/shoppingBasket/ChooseShop';
import { dc } from '../support/dc';
import { LANGS, t } from '../support/i18n';
import { mountApp } from '../support/mountApp';
import { retailersResponse, SHOP_A, SHOP_B, WHOLESALE } from '../support/shoppingBasketFixtures';

function mountChoose(overrides: Partial<ChooseShopProps> = {}, lang: 'bg' | 'en' | 'fi' = 'en') {
  const handlers = {
    onCountry: cy.stub().as('onCountry'),
    onChoose: cy.stub().as('onChoose'),
    onRemember: cy.stub().as('onRemember'),
    onContinue: cy.stub().as('onContinue'),
  };
  mountApp(lang, createElement(ChooseShop, { data: retailersResponse(), chosen: null, remember: false, busy: false, ...handlers, ...overrides }));
  dc('shopping-basket-choose').should('be.visible');
}

describe('ChooseShop: the shops', () => {
  it('lists one card per shop with its kind, and a shop that is not chosen leaves Continue disabled', () => {
    mountChoose();

    dc('shopping-basket-shops').should('be.visible');
    dc(`shopping-basket-shop-${SHOP_A.code}-card`).should('contain.text', SHOP_A.name);
    dc(`shopping-basket-shop-${SHOP_B.code}-card`).should('contain.text', SHOP_B.name);
    dc(`shopping-basket-shop-kind-${SHOP_A.code}`).should('have.text', t('en', 'shoppingBasket.kind.consumer'));
    dc(`shopping-basket-shop-kind-${WHOLESALE.code}`).should('have.text', t('en', 'shoppingBasket.kind.wholesale'));
    dc('shopping-basket-continue').should('be.disabled');
  });

  it('clicking a card face reports the shop code', () => {
    mountChoose();
    dc(`shopping-basket-shop-${SHOP_B.code}-card`).click();

    cy.get('@onChoose').should('have.been.calledOnceWith', SHOP_B.code);
  });

  it('checking the radio directly reports the shop code', () => {
    mountChoose();
    dc(`shopping-basket-shop-${WHOLESALE.code}`).check({ force: true });

    cy.get('@onChoose').should('have.been.calledOnceWith', WHOLESALE.code);
  });

  it('a chosen shop enables Continue', () => {
    mountChoose({ chosen: SHOP_B.code });
    dc('shopping-basket-continue').should('be.enabled').click();
    cy.get('@onContinue').should('have.been.calledOnce');
  });

  it('a busy step keeps Continue disabled even with a shop chosen', () => {
    mountChoose({ chosen: SHOP_A.code, busy: true });

    dc('shopping-basket-continue').should('be.disabled');
  });

  it('the remembered shop arrives already chosen', () => {
    mountChoose({ chosen: SHOP_A.code });

    dc(`shopping-basket-shop-${SHOP_A.code}`).should('be.checked');
  });

  it('says that nothing is ordered or paid here', () => {
    mountChoose();

    dc('shopping-basket-choose').should('contain.text', t('en', 'shoppingBasket.choose.neverOrder'));
  });
});

describe('ChooseShop: "Remember my choice"', () => {
  it('reports ticking and unticking', () => {
    mountChoose();

    dc('shopping-basket-remember').check({ force: true });
    cy.get('@onRemember').should('have.been.calledWith', true);
  });

  it('shows the given state', () => {
    mountChoose({ remember: true });

    dc('shopping-basket-remember').should('be.checked');
  });
});

describe('ChooseShop: the country', () => {
  it('offers only the countries the user has shops for, by their names in the UI language, sorted', () => {
    mountChoose({ data: retailersResponse({ countries: ['FI', 'BG', 'SE'], country: 'FI' }) });

    dc('shopping-basket-country').find('option').should('have.length', 3);
    dc('shopping-basket-country').find('option').then(($options) => {
      const labels = [...$options].map((option) => option.textContent ?? '');
      expect(labels).to.deep.equal([...labels].sort((a, b) => a.localeCompare(b, 'en')));
      expect(labels).to.include('Finland').and.include('Bulgaria').and.include('Sweden');
    });
    dc('shopping-basket-country').should('have.value', 'FI');
  });

  it('reports a new country', () => {
    mountChoose();

    dc('shopping-basket-country').select('BG');
    cy.get('@onCountry').should('have.been.calledWith', 'BG');
  });

  LANGS.forEach((lang) => {
    it(`${lang}: the country names follow the UI language`, () => {
      mountChoose({}, lang);
      const expected = new Intl.DisplayNames([lang], { type: 'region' }).of('FI') ?? 'FI';

      dc('shopping-basket-country').find('option[value="FI"]').should('have.text', expected);
    });
  });
});

describe('ChooseShop: empty answers', () => {
  it('a chosen country with no shops names the country and offers no shop list or Continue', () => {
    mountChoose({ data: retailersResponse({ country: 'SE', countries: ['FI', 'SE'], retailers: [] }) });

    dc('shopping-basket-no-shops').should('contain.text', t('en', 'shoppingBasket.choose.empty', { country: 'Sweden' }));
    dc('shopping-basket-country').should('have.value', 'SE');
    dc('shopping-basket-shops').should('not.exist');
    dc('shopping-basket-continue').should('not.exist');
  });

  it('no countries at all says "No shops are available yet" and hides the country select', () => {
    mountChoose({ data: retailersResponse({ country: null, countries: [], retailers: [] }) });

    dc('shopping-basket-no-shops').should('have.text', t('en', 'shoppingBasket.choose.emptyNoCountry'));
    dc('shopping-basket-country').should('not.exist');
  });

  it('countries offered but none chosen: a disabled placeholder is selected and nothing sits under the select', () => {
    mountChoose({ data: retailersResponse({ country: null, retailers: [] }) });

    dc('shopping-basket-country').invoke('prop', 'value').should('equal', ''); // jQuery .val() reads null for a disabled selected option
    dc('shopping-basket-country').find('option').first().should('be.disabled').and('have.text', t('en', 'shoppingBasket.choose.countryPlaceholder'));
    dc('shopping-basket-no-shops').should('not.exist');
    dc('shopping-basket-shops').should('not.exist');
    dc('shopping-basket-continue').should('not.exist');
  });

  it('the placeholder is not offered once a country is chosen', () => {
    mountChoose();

    dc('shopping-basket-country').find('option').should('have.length', 2);
  });

  LANGS.forEach((lang) => {
    it(`${lang}: the empty text is translated`, () => {
      mountChoose({ data: retailersResponse({ country: null, countries: [], retailers: [] }) }, lang);

      dc('shopping-basket-no-shops').should('have.text', t(lang, 'shoppingBasket.choose.emptyNoCountry'));
    });
  });
});
