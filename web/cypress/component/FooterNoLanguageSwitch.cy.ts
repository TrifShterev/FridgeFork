/// <reference types="cypress" />
// The footer has no language switcher any more (footer-lang and footer-lang-{bg,en,fi} are gone): language is switched only
// in the header (header-lang), which stays visible on a phone. Also an axe contrast check of the header with its new
// background (--ff-color-surface-header) and white active pill. Owner: qa-test.
import { createElement, Fragment } from 'react';
import { Header } from '../../src/ui/Header/Header';
import { SiteFooter } from '../../src/ui/SiteFooter/SiteFooter';
import { dc } from '../support/dc';
import { LANGS } from '../support/i18n';
import { mountApp } from '../support/mountApp';

describe('Footer without a language switcher', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: no footer-lang elements; header-lang is the only switcher`, () => {
      mountApp(
        lang,
        createElement(Fragment, null, createElement(Header, { user: null, onLogout: () => undefined }), createElement(SiteFooter)),
        { path: `/${lang}/about` },
      );

      dc('footer').should('be.visible');
      dc('footer-lang').should('not.exist');
      LANGS.forEach((l) => dc(`footer-lang-${l}`).should('not.exist'));
      dc('footer-lang-toggle').should('not.exist');
      dc('header-lang').should('be.visible');
    });
  });

  [390, 768].forEach((width) => {
    it(`header-lang stays visible at ${width} px`, () => {
      cy.viewport(width, 800);
      mountApp('en', createElement(Header, { user: null, onLogout: () => undefined }), { path: '/en/about' });
      dc('header-lang').should('be.visible');
    });
  });
});

describe('Header colours', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: the header passes the axe contrast check, with the active pill on`, () => {
      cy.viewport(1280, 800);
      mountApp(lang, createElement(Header, { user: null, onLogout: () => undefined }), { path: `/${lang}/recipes` });

      dc('header-nav').should('be.visible');
      cy.injectAxe();
      cy.checkA11y('[data-cy="header"]', { includedImpacts: ['serious', 'critical'] });
    });
  });
});
