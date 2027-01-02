// features/auth/SocialButtons on the login and sign-up pages: Google, Facebook, Apple in that order whatever order the API
// answers in, only the switched-on ones, plain links of equal size with the brand mark, accessible, no overflow at 390px.
// The network is stubbed with cy.intercept.
import { createElement } from 'react';
import { LoginPage } from '../../src/features/auth/LoginPage';
import { SignUpPage } from '../../src/features/auth/signup/SignUpPage';
import { stubPlans, stubProviders } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

const ORDER = ['google', 'facebook', 'apple'] as const;

const PAGES = [
  { name: 'login', prefix: 'auth-login', page: LoginPage, path: 'login' },
  { name: 'sign-up', prefix: 'signup', page: SignUpPage, path: 'signup' },
] as const;

function mount(page: (typeof PAGES)[number], lang: Lang) {
  stubPlans();
  return mountConnected(lang, createElement(page.page), { route: { path: `/:lang/${page.path}`, entry: `/${lang}/${page.path}` } });
}

/** The `data-cy` of every button in the row, in the order on screen. */
function buttonNames(prefix: string) {
  return dc(`${prefix}-social`)
    .children()
    .then(($buttons) => [...$buttons].map((button) => button.getAttribute('data-cy')));
}

afterEach(() => {
  endSession();
});

PAGES.forEach((page) => {
  describe(`${page.name}: the provider buttons`, () => {
    LANGS.forEach((lang) => {
      it(`/${lang}: Google, Facebook, Apple, whatever order the API answers in, each a link to the API`, () => {
        stubProviders(['apple', 'google', 'facebook']);
        mount(page, lang);

        buttonNames(page.prefix).should(
          'deep.equal',
          ORDER.map((provider) => `${page.prefix}-${provider}`),
        );
        ORDER.forEach((provider) => {
          dc(`${page.prefix}-${provider}`)
            .should('match', 'a')
            .and('have.text', t(lang, `auth.signup.${provider}`))
            .and('have.attr', 'href')
            .and('match', new RegExp(`/api/v1/auth/external/${provider}/start\\?lang=${lang}`));
          dc(`${page.prefix}-${provider}`).find('svg').should('have.attr', 'aria-hidden', 'true');
        });
      });

      it(`/${lang}: the three have the same height and width and nothing overflows at 390px`, () => {
        cy.viewport(390, 800);
        stubProviders([...ORDER]);
        mount(page, lang);

        dc(`${page.prefix}-social`)
          .children()
          .should('have.length', 3)
          .should(($buttons) => {
            const boxes = [...$buttons].map((button) => button.getBoundingClientRect());
            boxes.forEach((box) => {
              expect(box.height).to.equal(boxes[0]?.height);
              expect(box.width).to.equal(boxes[0]?.width);
              expect(box.height).to.be.at.least(44);
              expect(box.right).to.be.at.most(390);
            });
            [...$buttons].forEach((button) => {
              expect(button.scrollWidth, button.textContent ?? '').to.be.at.most(button.clientWidth);
            });
          });
        cy.document().should((doc) => {
          expect(doc.documentElement.scrollWidth).to.be.at.most(doc.documentElement.clientWidth);
        });
      });
    });

    it('shows only the switched-on ones, still in the fixed order', () => {
      stubProviders(['apple', 'google']);
      mount(page, 'en');

      buttonNames(page.prefix).should('deep.equal', [`${page.prefix}-google`, `${page.prefix}-apple`]);
      dc(`${page.prefix}-facebook`).should('not.exist');
    });

    it('Apple alone still has its divider', () => {
      stubProviders(['apple']);
      mount(page, 'en');

      buttonNames(page.prefix).should('deep.equal', [`${page.prefix}-apple`]);
      dc(`${page.prefix}-divider`).should('be.visible');
    });

    it('the buttons have no serious accessibility violation and are reachable with the keyboard', () => {
      stubProviders([...ORDER]);
      mount(page, 'en');

      dc(`${page.prefix}-social`).children().should('have.length', 3);
      cy.injectAxe();
      cy.checkA11y(`[data-cy="${page.prefix}-social"]`, { includedImpacts: ['serious', 'critical'] });
      ORDER.forEach((provider) => {
        dc(`${page.prefix}-${provider}`).focus().should('have.focus');
      });
    });
  });
});
