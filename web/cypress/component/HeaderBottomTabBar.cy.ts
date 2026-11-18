/// <reference types="cypress" />
// Navigation of the plan rights rework: Search is in the header and the bottom tab bar for everyone (a guest included), and
// the plans link follows the `showPlans` flag the shell passes to the header (hidden for Premium and staff). The role
// derivation itself lives in AppShell, which needs the app's data router: it is covered by the E2E specs, not here.
// Stubbed network. Owner: qa-test.
import { createElement, Fragment } from 'react';
import { Header } from '../../src/ui/Header/Header';
import { BottomTabBar } from '../../src/ui/BottomTabBar/BottomTabBar';
import { dc } from '../support/dc';
import { LANGS, t } from '../support/i18n';
import { mountApp } from '../support/mountApp';

const SIGNED_IN = { displayName: 'Cook', isAdmin: false, canSubmitRecipes: true };

describe('Search is always in the navigation', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: a guest sees Search in the header and in the bottom tab bar`, () => {
      mountApp(
        lang,
        createElement(Fragment, null, createElement(Header, { user: null, onLogout: () => undefined }), createElement(BottomTabBar, { signedIn: false })),
      );

      dc('header-nav-search').should('be.visible').and('have.text', t(lang, 'nav.search')).and('have.attr', 'href', `/${lang}/search`);
      dc('tabbar-search').should('exist').and('have.attr', 'href', `/${lang}/search`);
    });
  });

  it('a signed-in user sees the same Search tab', () => {
    mountApp(
      'en',
      createElement(Fragment, null, createElement(Header, { user: { ...SIGNED_IN, showPlans: true }, onLogout: () => undefined }), createElement(BottomTabBar, { signedIn: true })),
    );
    dc('header-nav-search').should('be.visible');
    dc('tabbar-search').should('exist').and('have.attr', 'href', '/en/search');
  });
});

describe('The plans link follows showPlans', () => {
  it('shown for a guest and for a Free or Pro account', () => {
    mountApp('en', createElement(Header, { user: null, onLogout: () => undefined }));
    dc('header-nav-pro').should('be.visible');
  });

  it('shown when the shell says the plans are open to this account', () => {
    mountApp('en', createElement(Header, { user: { ...SIGNED_IN, showPlans: true }, onLogout: () => undefined }));
    dc('header-nav-pro').should('be.visible');
  });

  it('hidden when the shell says the account already has the top plan (Premium, Admin, SuperAdmin), and Search stays', () => {
    mountApp('en', createElement(Header, { user: { ...SIGNED_IN, showPlans: false }, onLogout: () => undefined }));
    dc('header-nav-pro').should('not.exist');
    dc('header-nav-search').should('be.visible');
  });
});
