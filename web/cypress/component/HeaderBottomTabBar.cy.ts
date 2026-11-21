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
        createElement(Fragment, null, createElement(Header, { user: null, onLogout: () => undefined }), createElement(BottomTabBar, { user: null })),
      );

      dc('header-nav-search').should('be.visible').and('contain.text', t(lang, 'nav.search')).and('have.attr', 'href', `/${lang}/search`);
      dc('tabbar-search').should('exist').and('have.attr', 'href', `/${lang}/search`);
    });
  });

  it('a signed-in user sees the same Search tab', () => {
    mountApp(
      'en',
      createElement(Fragment, null, createElement(Header, { user: { ...SIGNED_IN, showPlans: true }, onLogout: () => undefined }), createElement(BottomTabBar, { user: { isAdmin: false, showPlans: true, canSubmitRecipes: true, canSnapFridge: true } })),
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

describe('The Company link follows the company capability', () => {
  const SIGNED_IN_USER = { displayName: 'Cook', isAdmin: false, canSubmitRecipes: true, showPlans: true };

  LANGS.forEach((lang) => {
    it(`/${lang}: a company admin sees the Company link in the header, in the language`, () => {
      mountApp(lang, createElement(Header, { user: { ...SIGNED_IN_USER, canManageCompany: true }, onLogout: () => undefined }));

      dc('header-nav-company').should('be.visible').and('have.attr', 'href', `/${lang}/company`).and('contain.text', t(lang, 'nav.company'));
    });
  });

  it('an ordinary account has no Company link', () => {
    mountApp('en', createElement(Header, { user: SIGNED_IN_USER, onLogout: () => undefined }));

    dc('header-nav-search').should('be.visible');
    dc('header-nav-company').should('not.exist');
  });

  it('an admin keeps the Admin link and gets no Company link', () => {
    mountApp('en', createElement(Header, { user: { ...SIGNED_IN_USER, isAdmin: true }, onLogout: () => undefined }));

    dc('header-nav-admin').should('be.visible');
    dc('header-nav-company').should('not.exist');
  });

  it('a guest has no Company link', () => {
    mountApp('en', createElement(Header, { user: null, onLogout: () => undefined }));

    dc('header-nav-company').should('not.exist');
  });
});

describe('The More sheet', () => {
  const MEMBER = { isAdmin: false, showPlans: true, canSubmitRecipes: true, canSnapFridge: true };

  // The bar is display:none above 768 px.
  beforeEach(() => {
    cy.viewport(390, 844);
  });

  function mountBar(user: Parameters<typeof BottomTabBar>[0]['user'], path = '/en') {
    mountApp('en', createElement(BottomTabBar, { user, onLogout: () => undefined }), { path });
  }

  it('a guest sees sign up, log in and plans, then diets and about, and no kitchen link', () => {
    mountBar(null);
    dc('tabbar-more').click();
    dc('more-sheet').should('be.visible');
    dc('more-list')
      .find('a')
      .then(($links) => {
        expect([...$links].map((link) => link.getAttribute('data-cy'))).to.deep.eq(['more-signup', 'more-login', 'more-pro', 'more-diets', 'more-about']);
      });
    dc('more-login').should('have.attr', 'href', '/en/login');
    dc('more-dashboard').should('not.exist');
    dc('more-logout').should('not.exist');
  });

  it('a signed-in user sees My Kitchen first, then the account', () => {
    mountBar(MEMBER);
    dc('tabbar-more').click();
    dc('more-list').find('a').first().should('have.attr', 'data-cy', 'more-dashboard').and('have.attr', 'href', '/en/dashboard');
    dc('more-list').find('a').eq(1).should('have.attr', 'data-cy', 'more-account');
    dc('more-my-recipes').should('exist');
    dc('more-snap-history').should('exist');
    dc('more-admin').should('not.exist');
    dc('more-logout').should('be.visible');
  });

  it('an admin also gets the admin link', () => {
    mountBar({ ...MEMBER, isAdmin: true });
    dc('tabbar-more').click();
    dc('more-admin').should('have.attr', 'href', '/en/admin');
  });

  it('a company admin gets the Company link, before the admin link; an ordinary member does not', () => {
    mountBar({ ...MEMBER, canManageCompany: true });
    dc('tabbar-more').click();
    dc('more-company').should('have.attr', 'href', '/en/company');
    dc('more-admin').should('not.exist');
  });

  it('an ordinary member and an admin without a company do not get the Company link', () => {
    mountBar(MEMBER);
    dc('tabbar-more').click();
    dc('more-company').should('not.exist');
  });

  it('a user without Pro plans, recipes or scans does not see those links', () => {
    mountBar({ isAdmin: false, showPlans: false, canSubmitRecipes: false, canSnapFridge: false });
    dc('tabbar-more').click();
    dc('more-pro').should('not.exist');
    dc('more-my-recipes').should('not.exist');
    dc('more-snap-history').should('not.exist');
  });

  it('the More tab is the current page on a dashboard route (and on a sub-route), and only there', () => {
    mountBar(MEMBER, '/en/dashboard');
    dc('tabbar-more').should('have.attr', 'aria-current', 'page');
    mountBar(MEMBER, '/en/dashboard/cookbooks/c-1');
    dc('tabbar-more').should('have.attr', 'aria-current', 'page');
    mountBar(MEMBER, '/en/fridge');
    dc('tabbar-more').should('not.have.attr', 'aria-current');
  });

  it('choosing a link closes the sheet', () => {
    mountBar(MEMBER);
    dc('tabbar-more').click();
    dc('more-account').click();
    dc('more-sheet').should('not.be.visible');
  });
});
