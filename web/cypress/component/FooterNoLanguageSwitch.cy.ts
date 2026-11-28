/// <reference types="cypress" />
// The footer has no language switcher (footer-lang is gone): language is switched only in the top bar (header-lang), which
// stays visible on a phone. Also an axe contrast check of the top bar. Owner: qa-test.
import { createElement, Fragment } from 'react';
import { GUEST_NAV_SESSION } from '../../src/ui/nav/navSession';
import { PublicFooter } from '../../src/ui/PublicFooter/PublicFooter';
import { TopBar } from '../../src/ui/TopBar/TopBar';
import { dc } from '../support/dc';
import { LANGS } from '../support/i18n';
import { mountApp } from '../support/mountApp';

describe('Footer without a language switcher', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: no footer-lang elements; header-lang is the only switcher`, () => {
      mountApp(
        lang,
        createElement(Fragment, null, createElement(TopBar, { session: GUEST_NAV_SESSION, onLogout: () => undefined }), createElement(PublicFooter)),
        { path: `/${lang}/about` },
      );

      dc('footer').should('exist');
      dc('footer-lang').should('not.exist');
      LANGS.forEach((l) => dc(`footer-lang-${l}`).should('not.exist'));
      dc('header-lang').should('be.visible');
    });
  });

  [390, 768].forEach((width) => {
    it(`header-lang stays visible at ${width} px`, () => {
      cy.viewport(width, 800);
      mountApp('en', createElement(TopBar, { session: GUEST_NAV_SESSION, onLogout: () => undefined }), { path: '/en/about' });
      dc('header-lang').should('be.visible');
    });
  });
});

describe('Top bar colours', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: the top bar passes the axe contrast check`, () => {
      cy.viewport(1280, 800);
      mountApp(lang, createElement(TopBar, { session: GUEST_NAV_SESSION, onLogout: () => undefined }), { path: `/${lang}/recipes` });

      dc('header').should('be.visible');
      cy.injectAxe();
      cy.checkA11y('[data-cy="header"]', { includedImpacts: ['serious', 'critical'] });
    });
  });
});
