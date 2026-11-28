// Google Analytics 4 behind consent (Consent Mode v2). Owner: qa-test.
//
// This spec needs the web app built WITH a dummy measurement id (VITE_GA_MEASUREMENT_ID=G-TEST000000). The default E2E build has
// none and never loads analytics, so run it through the dedicated switch, which builds into web/dist for the run and restores
// the normal build afterwards:
//   powershell -File web/cypress/scripts/e2e-local.ps1 -Analytics -Configuration QA -ApiPort 5190 -Spec cypress/e2e/analytics-consent.cy.ts
// On the default build the first test fails with that instruction instead of the rest silently passing. The "no id: Accept loads
// nothing" case (d) is in consent-banner.cy.ts, which runs on the default build.
//
// Every Google host is stubbed with cy.intercept (204, empty body): nothing leaves the machine, and the aliases count requests.
import { LANGS } from '../support/i18n';

const GA_ID = 'G-TEST000000';
const GOOGLE_HOSTS = /(googletagmanager|google-analytics|analytics\.google)\.com$/;

type Entry = unknown[];

function layer(win: Cypress.AUTWindow): Entry[] {
  const data = (win as unknown as { dataLayer?: unknown[] }).dataLayer ?? [];
  // gtag pushes `arguments` objects, not arrays.
  return data.map((entry) => Array.from(entry as ArrayLike<unknown>));
}

const commands = (entries: Entry[], name: string): Entry[] => entries.filter((args) => args[0] === name);
const events = (entries: Entry[], name: string): Entry[] => commands(entries, 'event').filter((args) => args[1] === name);

/** Waits until the browser is idle after load: the point at which the app's own loader would have requested gtag.js. */
function untilIdle() {
  return cy.window().then(
    (win) =>
      new Cypress.Promise<void>((resolve) => {
        win.requestIdleCallback(() => {
          resolve();
        }, { timeout: 6000 });
      }),
  );
}

function visitWithBanner(path: string) {
  cy.visit(path);
  cy.dataCy('consent-banner').should('be.visible');
}

describe('Analytics consent (analytics build)', () => {
  beforeEach(() => {
    cy.withConsentBanner();
    cy.intercept({ hostname: GOOGLE_HOSTS }, { statusCode: 204, body: '' }).as('google');
    cy.intercept({ hostname: /googletagmanager\.com$/, pathname: '/gtag/js' }).as('gtagJs');
  });

  it('runs on the analytics build (dummy GA id): the consent defaults are in the data layer', () => {
    cy.visit('/en');

    cy.window().should((win) => {
      expect(
        (win as unknown as { dataLayer?: unknown[] }).dataLayer,
        'window.dataLayer exists only in a build with VITE_GA_MEASUREMENT_ID; run e2e-local.ps1 with -Analytics',
      ).to.be.an('array');
    });
    cy.window().then((win) => {
      const defaults = commands(layer(win), 'consent').filter((args) => args[1] === 'default');
      expect(defaults, 'one consent default').to.have.length(1);
      expect(defaults[0]![2]).to.deep.equal({
        ad_storage: 'denied',
        ad_user_data: 'denied',
        ad_personalization: 'denied',
        analytics_storage: 'denied',
      });
    });
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: no request to Google and no tag before Accept, with the banner open`, () => {
      visitWithBanner(`/${lang}`);
      untilIdle();

      cy.get('@google.all').should('have.length', 0);
      cy.document().then((doc) => {
        expect(doc.querySelectorAll('script[src*="googletagmanager"], script[src*="google-analytics"]').length, 'analytics scripts').to.eq(0);
      });
      cy.window().then((win) => {
        const entries = layer(win);
        expect(commands(entries, 'config'), 'config').to.have.length(0);
        expect(commands(entries, 'event'), 'events').to.have.length(0);
        expect(commands(entries, 'consent').filter((args) => args[1] === 'update'), 'consent updates').to.have.length(0);
      });
    });

    it(`/${lang}: Reject sends nothing to Google and sets no _ga cookie`, () => {
      visitWithBanner(`/${lang}`);
      cy.dataCy('consent-reject').click();
      untilIdle();

      cy.get('@google.all').should('have.length', 0);
      cy.getCookies().then((cookies) => {
        expect(cookies.filter((cookie) => cookie.name.startsWith('_ga'))).to.have.length(0);
      });
    });
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: Accept loads gtag.js and the data layer holds the consent update, config and a page_view with the language`, () => {
      visitWithBanner(`/${lang}?q=secret`);

      cy.dataCy('consent-accept').click();

      cy.wait('@gtagJs').its('request.url').should('contain', `/gtag/js?id=${GA_ID}`);
      cy.window().should((win) => {
        const entries = layer(win);
        const updates = commands(entries, 'consent').filter((args) => args[1] === 'update');
        expect(updates.at(-1)?.[2], 'consent update').to.deep.equal({ analytics_storage: 'granted' });

        const configs = commands(entries, 'config');
        expect(configs, 'config').to.have.length(1);
        expect(configs[0]![1]).to.equal(GA_ID);
        expect(configs[0]![2], 'config options').to.deep.include({ send_page_view: false, anonymize_ip: true, allow_google_signals: false });

        const views = events(entries, 'page_view');
        expect(views, 'page views').to.have.length(1);
        const params = views[0]![2] as Record<string, string>;
        expect(params.language).to.equal(lang);
        expect(params.page_location).to.equal(`${Cypress.config('baseUrl')}/${lang}`);
      });
    });
  });

  it('a search query never reaches Google: not the q, not in page_location, page_path or any event parameter', () => {
    visitWithBanner('/en?q=secret&token=abc');
    cy.dataCy('consent-accept').click();

    cy.window().should((win) => {
      const views = events(layer(win), 'page_view');
      expect(views, 'page views').to.have.length(1);
    });
    cy.window().then((win) => {
      const serialised = JSON.stringify(layer(win));
      expect(serialised, 'whole data layer').not.to.contain('secret');
      expect(serialised).not.to.contain('token=');
      expect(serialised).not.to.contain('q=');
    });
  });

  it('a client-side navigation after Accept adds a page_view of the new page', () => {
    visitWithBanner('/en');
    cy.dataCy('consent-accept').click();
    cy.window().should((win) => {
      expect(events(layer(win), 'page_view')).to.have.length(1);
    });

    cy.dataCy('footer-nav-about').click();

    cy.location('pathname').should('eq', '/en/about');
    cy.window().should((win) => {
      const views = events(layer(win), 'page_view');
      expect(views, 'page views').to.have.length(2);
      expect((views[1]![2] as Record<string, string>).page_location).to.equal(`${Cypress.config('baseUrl')}/en/about`);
    });
  });

  it('Reject after Accept: consent is denied, the _ga cookies are removed, and no further event is sent', () => {
    visitWithBanner('/en');
    cy.dataCy('consent-accept').click();
    cy.wait('@gtagJs');
    cy.window().should((win) => {
      expect(events(layer(win), 'page_view')).to.have.length(1);
    });
    // The cookies GA would have written.
    cy.window().then((win) => {
      win.document.cookie = '_ga=GA1.1.111.222; path=/';
      win.document.cookie = `_ga_${GA_ID.slice(2)}=GS2.1.s1; path=/`;
    });
    cy.getCookies().should((cookies) => {
      expect(cookies.filter((cookie) => cookie.name.startsWith('_ga')), 'cookies set for the test').to.have.length(2);
    });

    cy.dataCy('footer-cookie-settings').click();
    cy.dataCy('consent-banner').should('be.visible');
    cy.dataCy('consent-reject').click();

    cy.dataCy('consent-banner').should('not.exist');
    cy.getCookies().should((cookies) => {
      expect(cookies.filter((cookie) => cookie.name.startsWith('_ga')), 'remaining _ga cookies').to.have.length(0);
    });
    cy.window().then((win) => {
      const updates = commands(layer(win), 'consent').filter((args) => args[1] === 'update');
      expect(updates.at(-1)?.[2], 'last consent update').to.deep.equal({ analytics_storage: 'denied' });
      expect((win as unknown as Record<string, unknown>)[`ga-disable-${GA_ID}`], 'ga-disable flag').to.equal(true);
    });

    // Nothing new after the revoke: not for another page, not for a reload.
    cy.window().then((win) => layer(win).length).as('afterRevoke');
    cy.dataCy('footer-nav-about').click();
    cy.location('pathname').should('eq', '/en/about');
    untilIdle();
    cy.get<number>('@afterRevoke').then((count) => {
      cy.window().then((win) => {
        expect(layer(win).length, 'data layer entries after the revoke').to.equal(count);
      });
    });
    cy.get('@gtagJs.all').should('have.length', 1);

    cy.reload();
    cy.dataCy('consent-banner').should('not.exist');
    untilIdle();
    cy.get('@gtagJs.all').should('have.length', 1);
    cy.window().then((win) => {
      expect(commands(layer(win), 'config'), 'config after reload').to.have.length(0);
      expect(commands(layer(win), 'event'), 'events after reload').to.have.length(0);
    });
    cy.getCookies().then((cookies) => {
      expect(cookies.filter((cookie) => cookie.name.startsWith('_ga'))).to.have.length(0);
    });
  });

  it('a returning visitor who accepted is counted without seeing the banner again', () => {
    cy.visit('/en', {
      onBeforeLoad(win) {
        win.localStorage.setItem('ff.consent', JSON.stringify({ v: 1, data: 'granted' }));
      },
    });

    cy.dataCy('consent-banner').should('not.exist');
    cy.wait('@gtagJs');
    cy.window().should((win) => {
      expect(events(layer(win), 'page_view')).to.have.length(1);
    });
  });

  it('the private pages are never reported: no page_view carries /admin', () => {
    visitWithBanner('/en');
    cy.dataCy('consent-accept').click();
    cy.window().should((win) => {
      expect(events(layer(win), 'page_view')).to.have.length(1);
    });

    cy.visit('/en/admin');
    cy.dataCy('consent-banner').should('not.exist');
    untilIdle();
    cy.window().then((win) => {
      const locations = events(layer(win), 'page_view').map((args) => (args[2] as Record<string, string>).page_location ?? '');
      expect(locations.filter((location) => location.includes('/admin')), 'page views of an admin page').to.have.length(0);
    });
  });
});
