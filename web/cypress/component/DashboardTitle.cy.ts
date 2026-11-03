/// <reference types="cypress" />
// The kitchen (dashboard) greeting: "Welcome to your kitchen, {name}" where the name is the display name, else the part of
// the e-mail before the @, else the plain "Welcome to your kitchen". Account, dashboard and shopping list are stubbed.
import { createElement } from 'react';
import type { CurrentUserDto } from '../../src/api/generated/model/currentUserDto';
import { DashboardPage } from '../../src/features/dashboard/DashboardPage';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { USER, endSession, mountConnected } from '../support/mountConnected';
import { listOf } from '../support/shoppingListFixtures';

const EMPTY_DASHBOARD = { recipes: [], unavailableRecipeIds: [], menus: [], savedRecipeCount: 0, savedRecipeLimit: 20 };

function mountKitchen(lang: Lang, user: CurrentUserDto) {
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/dashboard' }, { body: EMPTY_DASHBOARD }).as('getDashboard');
  mountConnected(lang, createElement(DashboardPage), { user, list: listOf([]) });
  dc('dashboard-page').should('be.visible');
}

describe('Kitchen greeting', () => {
  afterEach(endSession);

  LANGS.forEach((lang) => {
    it(`/${lang}: shows the display name`, () => {
      mountKitchen(lang, { ...USER, displayName: 'Maria Petrova' });

      dc('dashboard-title').should('have.text', t(lang, 'dashboard.title', { name: 'Maria Petrova' }));
      dc('dashboard-title').should('contain.text', 'Maria Petrova');
    });
  });

  it('English wording: "Welcome to your kitchen, {name}"', () => {
    mountKitchen('en', { ...USER, displayName: 'Cook' });

    dc('dashboard-title').should('have.text', 'Welcome to your kitchen, Cook');
  });

  it('no display name → the part of the e-mail before the @', () => {
    mountKitchen('en', { ...USER, displayName: null, email: 'jane.doe@example.com' });

    dc('dashboard-title').should('have.text', t('en', 'dashboard.title', { name: 'jane.doe' }));
  });

  it('a blank display name counts as no name', () => {
    mountKitchen('fi', { ...USER, displayName: '   ', email: 'kokki@example.com' });

    dc('dashboard-title').should('have.text', t('fi', 'dashboard.title', { name: 'kokki' }));
  });

  it('the display name wins over the e-mail', () => {
    mountKitchen('en', { ...USER, displayName: 'Cook', email: 'someone.else@example.com' });

    dc('dashboard-title').should('contain.text', 'Cook').and('not.contain.text', 'someone.else');
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: no name and no usable e-mail → the plain greeting, with no dangling comma`, () => {
      mountKitchen(lang, { ...USER, displayName: null, email: '@example.com' });

      dc('dashboard-title').should('have.text', t(lang, 'dashboard.titleNoName'));
      dc('dashboard-title').invoke('text').should('not.match', /[,،]\s*$/).and('not.contain', '{{');
    });
  });

  it('the name is plain text: markup in a display name is not interpreted', () => {
    mountKitchen('en', { ...USER, displayName: '<img src=x onerror=alert(1)>' });

    dc('dashboard-title').find('img').should('not.exist');
    dc('dashboard-title').should('contain.text', '<img src=x onerror=alert(1)>');
  });
});
