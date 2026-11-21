/// <reference types="cypress" />
// ui/LockedFeature, the reusable "this plan does not include it" block, and the upsell on the catalogue search page.
// Search is open to every signed-in user now: a guest is sent to the plans page with the search gate, and the upsell
// shows only to a signed-in user without the capability, or after a 403 (the role lost Pro while the page was open).
// Stubbed network, no server. Owner: qa-test.
import { createElement, Fragment } from 'react';
import { useLocation } from 'react-router';
import { LockedFeature } from '../../src/ui/LockedFeature/LockedFeature';
import { SearchPage } from '../../src/features/search/SearchPage';
import { problemResponse } from '../support/accountFixtures';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountApp } from '../support/mountApp';
import { endSession, mountConnected, USER } from '../support/mountConnected';

const SEARCH = '/api/v1/recipes/search';

/** Shows the router's current location, so a redirect can be asserted inside the mounted tree. */
function LocationProbe() {
  const location = useLocation();
  return createElement('p', { 'data-cy': 'location-probe' }, `${location.pathname}${location.search}`);
}

afterEach(() => {
  endSession();
});

describe('ui/LockedFeature', () => {
  it('shows the icon, the title, the pitch and the actions, with the title hook', () => {
    mountApp(
      'en',
      createElement(LockedFeature, {
        icon: createElement('span', { 'data-cy': 'lock-icon' }, 'L'),
        title: 'A locked thing',
        body: 'Unlock it with a plan.',
        actions: createElement('a', { href: '#go', 'data-cy': 'locked-action' }, 'Go'),
        'data-cy': 'locked',
      }),
    );
    cy.get('[data-cy="locked"]').should('be.visible');
    cy.get('[data-cy="locked-title"]').should('have.text', 'A locked thing').and('have.prop', 'tagName', 'H2');
    cy.get('[data-cy="locked"]').should('contain.text', 'Unlock it with a plan.');
    cy.get('[data-cy="lock-icon"]').should('exist');
    cy.get('[data-cy="locked-action"]').should('have.attr', 'href', '#go');
  });

  it('is an h1 on a whole page and a section labelled by its title', () => {
    mountApp(
      'en',
      createElement(LockedFeature, { title: 'Whole page', body: 'Body', headingLevel: 'h1', size: 'page', 'data-cy': 'page-locked' }),
    );
    cy.get('[data-cy="page-locked-title"]').then(($title) => {
      expect($title.prop('tagName')).to.equal('H1');
    });
    cy.get('[data-cy="page-locked"]').invoke('attr', 'aria-labelledby').then((id) => {
      cy.get(`#${CSS.escape(String(id))}`).should('have.text', 'Whole page');
    });
  });

  it('shows the children between the pitch and the actions', () => {
    mountApp(
      'en',
      createElement(LockedFeature, { title: 'T', body: 'B', 'data-cy': 'with-children' }, createElement('ul', { 'data-cy': 'plan-list' }, createElement('li', null, 'one'))),
    );
    cy.get('[data-cy="plan-list"]').should('contain.text', 'one');
  });

  it('has no hook for its title when no selector is given', () => {
    mountApp('en', createElement(LockedFeature, { title: 'Untagged', body: 'B' }));
    cy.contains('h2', 'Untagged').should('not.have.attr', 'data-cy');
  });
});

describe('the search page: guests go to the plans gate, signed-in users keep the upsell hooks', () => {
  it('a guest stays on the page and sees the guest block with plans, log-in and sign-up links, and no upsell', () => {
    mountConnected('en', createElement(Fragment, null, createElement(SearchPage), createElement(LocationProbe)));
    cy.get('[data-cy="search-guest"]').should('be.visible');
    cy.get('[data-cy="search-guest-pro"]').should('have.attr', 'href').and('contain', 'gate=search');
    cy.get('[data-cy="search-guest-login"]').should('be.visible');
    cy.get('[data-cy="search-guest-signup"]').should('be.visible');
    cy.get('[data-cy="location-probe"]').should('not.contain.text', '/pro');
    cy.get('[data-cy="search-upsell"]').should('not.exist');
  });

  it('a signed-in user without the catalogue search capability sees the Pro button and no Log in button', () => {
    mountConnected('en', createElement(SearchPage), { user: { ...USER, capabilities: { ...USER.capabilities, canSearchCatalogue: false } } });
    cy.get('[data-cy="search-upsell"]').should('be.visible');
    cy.get('[data-cy="search-upsell-title"]').should('have.prop', 'tagName', 'H1');
    cy.get('[data-cy="search-upsell-pro"]').should('exist');
    cy.get('[data-cy="search-upsell-login"]').should('not.exist');
  });

  it('a 403 from the catalogue (the role lost Pro while the page was open) shows the same upsell hooks', () => {
    cy.intercept({ method: 'GET', pathname: SEARCH }, problemResponse(403, 'forbidden')).as('search');
    mountConnected('en', createElement(SearchPage), {
      user: { ...USER, capabilities: { ...USER.capabilities, canSearchCatalogue: true } },
    });
    cy.wait('@search');
    cy.get('[data-cy="search-upsell"]').should('be.visible');
    cy.get('[data-cy="search-upsell-title"]').should('have.text', t('en', 'search.upsellTitle'));
    cy.get('[data-cy="search-upsell-pro"]').should('have.attr', 'href', '/en/pro?plan=pro');
  });

  LANGS.forEach((lang: Lang) => {
    it(`/${lang}: the upsell copy comes from the language bundle`, () => {
      mountConnected(lang, createElement(SearchPage), { user: { ...USER, capabilities: { ...USER.capabilities, canSearchCatalogue: false } } });
      cy.get('[data-cy="search-upsell-title"]').should('have.text', t(lang, 'search.upsellTitle'));
      cy.get('[data-cy="search-upsell-pro"]').should('contain.text', t(lang, 'upsell.getPro'));
    });
  });
});
