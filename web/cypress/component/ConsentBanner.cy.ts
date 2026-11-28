// The consent banner and `useConsent`: nothing is switched on until the visitor chooses; Accept and Reject weigh the same; the
// choice is stored as {"v":1,"data":"granted"|"denied"}; "Cookie settings" reopens the banner; no gtag in any state. Owner: qa-test.
import { createElement } from 'react';
import { ConsentBanner } from '../../src/features/consent/ConsentBanner';
import { CookieSettingsButton } from '../../src/features/consent/CookieSettingsButton';
import { resetConsent, setConsent } from '../../src/features/consent/consentStore';
import { useConsent } from '../../src/features/consent/useConsent';
import { dc } from '../support/dc';
import { LANGS, t } from '../support/i18n';
import { mountApp } from '../support/mountApp';

function Status() {
  const { status, isOpen } = useConsent();
  return createElement('output', { 'data-cy': 'consent-status' }, `${status}|${isOpen ? 'open' : 'closed'}`);
}

function Page({ aboveTabBar = false }: { aboveTabBar?: boolean }) {
  return createElement('div', null, createElement(Status), createElement(CookieSettingsButton), createElement(ConsentBanner, { aboveTabBar }));
}

function storedConsent() {
  return cy.window().then((win) => win.localStorage.getItem('ff.consent'));
}

describe('ConsentBanner', () => {
  beforeEach(() => {
    cy.then(() => {
      resetConsent();
    });
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: with no choice it asks, in the language, with equal Accept and Reject`, () => {
      mountApp(lang, createElement(Page));

      dc('consent-banner').should('be.visible');
      dc('consent-title').should('have.text', t(lang, 'consent.title'));
      dc('consent-accept').should('have.text', t(lang, 'consent.accept'));
      dc('consent-reject').should('have.text', t(lang, 'consent.reject'));
      dc('consent-more').should('have.attr', 'href', `/${lang}/privacy`);
    });
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: the whole copy (body, "more" link, footer label) is the translated text, naming Google Analytics`, () => {
      mountApp(lang, createElement(Page));

      dc('consent-banner').should('contain.text', t(lang, 'consent.body')).and('contain.text', 'Google Analytics');
      dc('consent-more').should('have.text', t(lang, 'consent.more'));
      dc('footer-cookie-settings').should('have.text', t(lang, 'consent.label'));
      dc('consent-banner').invoke('text').should('not.match', /\{\{|consent\./);
    });
  });

  it('it is a labelled region, not a dialog: focus is never moved or trapped', () => {
    mountApp('en', createElement(Page));

    dc('consent-banner').should('match', 'section').and('have.attr', 'aria-labelledby');
    dc('consent-banner').should('not.have.attr', 'role', 'dialog');
    cy.focused().should('not.exist');
  });

  it('Accept and Reject look and weigh the same', () => {
    mountApp('en', createElement(Page));

    dc('consent-accept').then(($accept) => {
      const accept = $accept[0]!;
      dc('consent-reject').should(($reject) => {
        const reject = $reject[0]!;
        expect(reject.getBoundingClientRect().height, 'height').to.equal(accept.getBoundingClientRect().height);
        expect(reject.className, 'same style').to.equal(accept.className);
        expect(getComputedStyle(reject).fontWeight).to.equal(getComputedStyle(accept).fontWeight);
        expect(getComputedStyle(reject).backgroundColor).to.equal(getComputedStyle(accept).backgroundColor);
      });
    });
  });

  it('Accept stores {"v":1,"data":"granted"} and hides the banner', () => {
    mountApp('en', createElement(Page));

    dc('consent-accept').click();

    dc('consent-banner').should('not.exist');
    dc('consent-status').should('have.text', 'granted|closed');
    storedConsent().should('equal', '{"v":1,"data":"granted"}');
  });

  it('Reject stores {"v":1,"data":"denied"} and hides the banner', () => {
    mountApp('en', createElement(Page));

    dc('consent-reject').click();

    dc('consent-banner').should('not.exist');
    dc('consent-status').should('have.text', 'denied|closed');
    storedConsent().should('equal', '{"v":1,"data":"denied"}');
  });

  it('a stored choice keeps the banner closed', () => {
    cy.then(() => {
      setConsent('denied');
    });
    mountApp('en', createElement(Page));

    dc('consent-banner').should('not.exist');
  });

  it('"Cookie settings" reopens the banner without touching the stored choice', () => {
    cy.then(() => {
      setConsent('granted');
    });
    mountApp('en', createElement(Page));
    dc('consent-banner').should('not.exist');

    dc('footer-cookie-settings').should('have.text', t('en', 'consent.label')).click();

    dc('consent-banner').should('be.visible');
    dc('consent-status').should('have.text', 'granted|open');
    storedConsent().should('equal', '{"v":1,"data":"granted"}');

    dc('consent-reject').click();
    dc('consent-status').should('have.text', 'denied|closed');
    storedConsent().should('equal', '{"v":1,"data":"denied"}');
  });

  it('resetting forgets the choice and asks again', () => {
    cy.then(() => {
      setConsent('granted');
    });
    mountApp('en', createElement(Page));

    cy.then(() => {
      resetConsent();
    });

    dc('consent-banner').should('be.visible');
    dc('consent-status').should('have.text', 'unset|open');
    storedConsent().should('equal', null);
  });

  it('loads no analytics in any state', () => {
    mountApp('en', createElement(Page));
    cy.window().its('gtag').should('be.undefined');

    dc('consent-accept').click();

    cy.window().its('gtag').should('be.undefined');
    cy.document().then((doc) => {
      const sources = Array.from(doc.querySelectorAll('script[src]')).map((script) => script.getAttribute('src') ?? '');
      expect(sources.filter((src) => /googletagmanager|google-analytics/.test(src))).to.have.length(0);
    });
  });

  it('above a tab bar the banner sits higher than it does without one (phone)', () => {
    cy.viewport(390, 844);
    mountApp('en', createElement(Page));
    dc('consent-banner').then(($banner) => {
      const plain = $banner[0]!.getBoundingClientRect().bottom;
      mountApp('en', createElement(Page, { aboveTabBar: true }));
      dc('consent-banner').should(($lifted) => {
        expect($lifted[0]!.getBoundingClientRect().bottom, 'lifted bottom').to.be.lessThan(plain);
      });
    });
  });
});
