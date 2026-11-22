// The guest fridge: add (autocomplete, quick add, amounts), remove, clear, and persistence across reloads.
import { PRODUCTS, SIX_PRODUCTS, THREE_PRODUCTS } from '../support/e2eData';
import { LANGS, t } from '../support/i18n';

describe('Guest fridge', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: the fridge survives a reload → same products, same count, same gates`, () => {
      cy.visit(`/${lang}/fridge`);
      cy.addProducts(lang, THREE_PRODUCTS);
      cy.dataCy('fridge-count').should('have.text', t(lang, 'common.productCount', { count: 3 }));

      cy.reload();

      cy.dataCy('fridge-item').should('have.length', 3);
      THREE_PRODUCTS.forEach((key) => {
        cy.dataCy('fridge-item-name').should('contain.text', PRODUCTS[key][lang]);
      });
      cy.dataCy('fridge-count').should('have.text', t(lang, 'common.productCount', { count: 3 }));
      cy.dataCy('fridge-gate-recipes-hint').should('have.text', t(lang, 'fridge.ready.ready'));
      cy.dataCy('fridge-find').should('not.have.attr', 'aria-disabled', 'true').and('have.attr', 'href');
    });
  });

  it('the fridge and the results page agree after a reload on the results page', () => {
    cy.visitWithFridge('/en/recipes', 'en', SIX_PRODUCTS);
    cy.dataCy('menu-card').should('have.length', 3);

    cy.reload();

    cy.dataCy('results-subtitle').should('contain.text', t('en', 'results.basedOn', { count: 6 }));
    cy.dataCy('menu-card').should('have.length', 3);
  });

  it('the fridge is kept in schema-versioned localStorage with a random client id, and survives navigation', () => {
    cy.visit('/en/fridge');
    cy.addProducts('en', ['egg']);

    cy.window().then((win) => {
      const stored = JSON.parse(win.localStorage.getItem('ff.fridge') ?? 'null') as {
        v: number;
        data: { clientId: string; items: { name: string }[] };
      };
      expect(stored.v).to.eq(1);
      expect(stored.data.clientId).to.match(/^[0-9a-f-]{16,}$/);
      expect(stored.data.items.map((item) => item.name)).to.deep.eq([PRODUCTS.egg.en]);
      cy.wrap(stored.data.clientId).as('clientId');
    });

    cy.dataCy('header-nav-recipes').click();
    cy.dataCy('header-nav-fridge').click();
    cy.dataCy('fridge-item').should('have.length', 1);
    cy.reload();
    cy.get<string>('@clientId').then((clientId) => {
      cy.window().then((win) => {
        const stored = JSON.parse(win.localStorage.getItem('ff.fridge') ?? 'null') as { data: { clientId: string } };
        expect(stored.data.clientId).to.eq(clientId);
      });
    });
  });

  it('a corrupt or outdated fridge in localStorage → an empty fridge, not a crash', () => {
    cy.visit('/en/fridge', {
      onBeforeLoad(win) {
        win.localStorage.setItem('ff.fridge', '{"v":99,"data":"nonsense"}');
      },
    });

    cy.dataCy('fridge-empty').should('be.visible');
    cy.dataCy('fridge-product-input').should('be.visible');
  });

  it('removing a product and Clear all → the panel updates and the choice is remembered', () => {
    cy.visitWithFridge('/en/fridge', 'en', SIX_PRODUCTS);
    cy.dataCy('fridge-item').should('have.length', 6);

    cy.dataCy('fridge-item-remove').first().click();
    cy.dataCy('fridge-item').should('have.length', 5);
    cy.reload();
    cy.dataCy('fridge-item').should('have.length', 5);

    cy.dataCy('fridge-clear').click();
    cy.dataCy('fridge-clear-dialog').should('be.visible');
    cy.dataCy('fridge-clear-confirm').click();
    cy.dataCy('fridge-empty').should('be.visible');
    cy.dataCy('fridge-find').should('have.attr', 'aria-disabled', 'true');
    cy.reload();
    cy.dataCy('fridge-empty').should('be.visible');
  });

  it('products are grouped by category with their amounts', () => {
    cy.visit('/en/fridge');
    cy.dataCy('fridge-product-input').type(PRODUCTS.egg.en);
    cy.dataCy('fridge-amount').type('6');
    cy.dataCy('fridge-add-product').click();
    cy.dataCy('fridge-product-input').type(PRODUCTS.potato.en);
    cy.dataCy('fridge-amount').type('1,5 kg');
    cy.dataCy('fridge-add-product').click();

    cy.dataCy('fridge-group').should('have.length', 2);
    cy.contains('[data-cy="fridge-item"]', PRODUCTS.egg.en).find('[data-cy="fridge-item-stepper-value"]').should('have.text', '6');
    cy.contains('[data-cy="fridge-item"]', PRODUCTS.potato.en).find('[data-cy="fridge-item-amount"]').should('contain.text', 'kg');
    // The form is ready for the next product.
    cy.dataCy('fridge-product-input').should('have.value', '');
    cy.dataCy('fridge-amount').should('have.value', '');
  });

  it('an amount that cannot be understood → an error under the field and nothing is added', () => {
    cy.visit('/en/fridge');
    cy.dataCy('fridge-product-input').type(PRODUCTS.egg.en);
    cy.dataCy('fridge-amount').type('lots');

    cy.dataCy('fridge-add-product').click();

    cy.dataCy('fridge-amount-error').should('have.text', t('en', 'fridge.amountInvalid'));
    cy.dataCy('fridge-item').should('not.exist');
  });

  it('a product that does not exist → a message naming it, nothing is added', () => {
    cy.visit('/en/fridge');

    cy.dataCy('fridge-product-input').type('zzzzqqq');
    cy.dataCy('fridge-add-product').click();

    cy.dataCy('fridge-product-error').should('have.text', t('en', 'fridge.notFound', { name: 'zzzzqqq' }));
    cy.dataCy('fridge-item').should('not.exist');
  });

  it('autocomplete → suggestions appear while typing; picking one fills the field and Add puts it in the fridge', () => {
    cy.visit('/en/fridge');

    cy.dataCy('fridge-product-input').type('pot');
    cy.dataCy('fridge-product-option').should('have.length.greaterThan', 0);
    cy.dataCy('fridge-product-option').first().should('contain.text', PRODUCTS.potato.en).click();
    // Picking only fills the field and moves to Amount; Add puts it in the fridge.
    cy.dataCy('fridge-product-input').should('have.value', PRODUCTS.potato.en);
    cy.dataCy('fridge-item').should('not.exist');
    cy.dataCy('fridge-add-product').click();

    cy.dataCy('fridge-item').should('have.length', 1);
    cy.dataCy('fridge-item-name').should('have.text', PRODUCTS.potato.en);
  });

  it('autocomplete → synonyms and accents are found, in Bulgarian too', () => {
    cy.visit('/bg/fridge');

    cy.dataCy('fridge-product-input').type('йогурт'); // a synonym of "Кисело мляко"
    cy.dataCy('fridge-product-option').should('contain.text', 'Кисело мляко');
  });

  it('quick add → a chip adds its product and leaves the list', () => {
    cy.visit('/en/fridge');

    cy.dataCy('fridge-quick-add-chip').should('have.length.greaterThan', 3);
    cy.dataCy('fridge-quick-add-chip').first().invoke('text').then((name) => {
      const label = name.trim();
      cy.dataCy('fridge-quick-add-chip').first().click();
      cy.dataCy('fridge-item-name').should('contain.text', label);
      cy.dataCy('fridge-quick-add-chip').should('not.contain.text', label);
    });
    cy.dataCy('fridge-item').should('have.length', 1);
  });

  it('the same product twice → one entry whose amount is updated', () => {
    cy.visit('/en/fridge');
    cy.addProducts('en', ['egg']);

    cy.dataCy('fridge-product-input').type(PRODUCTS.egg.en);
    cy.dataCy('fridge-amount').type('12');
    cy.dataCy('fridge-add-product').click();

    cy.dataCy('fridge-item').should('have.length', 1);
    cy.dataCy('fridge-item-stepper-value').should('have.text', '12');
  });

  it('Enter in the product field adds the product (keyboard only)', () => {
    cy.visit('/en/fridge');

    cy.dataCy('fridge-product-input').type(`${PRODUCTS.milk.en}{enter}`);

    cy.dataCy('fridge-item-name').should('have.text', PRODUCTS.milk.en);
    cy.dataCy('fridge-announcement').should('have.text', t('en', 'fridge.added', { name: PRODUCTS.milk.en }));
  });
});
