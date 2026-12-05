// RouteAnnouncer: the admin shop-hints and retailers routes have their own title, never "Page not found". Owner: qa-test.
import { createElement } from 'react';
import { RouteAnnouncer } from '../../src/app/RouteAnnouncer';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountConnected } from '../support/mountConnected';

const ROUTES: [string, string][] = [
  ['/admin/shop-hints', 'routeTitle.adminShopHints'],
  ['/admin/retailers', 'routeTitle.adminRetailers'],
  ['/admin/retailers/new', 'routeTitle.adminRetailerNew'],
  ['/admin/retailers/3f2b8c1e-0000-4000-8000-000000000001', 'routeTitle.adminRetailer'],
];

function titleAt(lang: Lang, path: string) {
  mountConnected(lang, createElement(RouteAnnouncer), { route: { path: '/:lang/*', entry: `/${lang}${path}` } });
}

// The component harness page has its own <title>, so read the announcer's fallback element (what document.title is in the app).
function routeTitle() {
  return cy.get('title[data-ff-fallback]');
}

describe('Route titles of the admin shop-hint and retailer screens', () => {
  ROUTES.forEach(([path, key]) => {
    it(`/en${path} is titled "${t('en', key)}"`, () => {
      titleAt('en', path);

      routeTitle().should('contain.text', t('en', key));
      routeTitle().should('contain.text', 'Admin');
      routeTitle().should('not.contain.text', t('en', 'routeTitle.notFound'));
    });
  });

  LANGS.filter((lang) => lang !== 'en').forEach((lang) => {
    it(`/${lang}/admin/shop-hints uses the ${lang} title`, () => {
      titleAt(lang, '/admin/shop-hints');

      routeTitle().should('contain.text', t(lang, 'routeTitle.adminShopHints'));
      routeTitle().should('not.contain.text', t(lang, 'routeTitle.notFound'));
    });
  });
});
