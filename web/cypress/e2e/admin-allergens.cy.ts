// Admin → Allergens: the review queue of AI-drafted allergen sets, one approval per product, "none of the 14", the filters,
// the guard against non-admins, the language of the names and the phone layout.
//
// Real app, API and seeded database (the e2e seed: `e2e:oats` is a Suggested draft with LOW confidence, gluten + oats; the
// other seeded products are Confirmed or Unclassified). One admin login (each authenticator code is accepted once), so the
// admin part is one ordered story: `testIsolation: false` keeps the page and the in-memory access token between tests.
//
// NOTE: approving `e2e:oats` is a one-way change of the seeded database (the seed never moves a Confirmed product back to
// Suggested). The e2e environment is re-seeded for every run (e2e-local.ps1, tests/env/run.ps1); do not run this spec twice
// against the same database, and do not rely on `e2e:oats` being a draft in a spec that runs after this one.
import { E2E_ADMIN, E2E_USER } from '../support/e2eData';
import { signInAsAdminThroughForm, signInThroughForm } from '../support/auth';
import { t } from '../support/i18n';

interface QueueBody {
  items: { productId: string; externalId: string | null; status: string; allergens: string[]; reviewedAt: string | null }[];
  totalCount: number;
}

const OATS = 'e2e:oats';
const row = (key: string) => cy.dataCy(`admin-allergens-row-${key}`);
const chip = (code: string) => cy.dataCy(`admin-allergens-chip-${code}`);

describe('Admin allergen review (one admin login, ordered)', { testIsolation: false, retries: 0 }, () => {
  let pendingTotal = 0;
  let noneProductId = '';

  before(() => {
    signInAsAdminThroughForm('en', E2E_ADMIN);
    cy.intercept({ method: 'GET', pathname: '/api/v1/admin/allergens' }).as('queue');
    cy.visit('/en/admin/allergens?status=pending&sort=lowFirst');
    cy.wait<unknown, QueueBody>('@queue').then(({ response }) => {
      pendingTotal = response?.body.totalCount ?? 0;
    });
    cy.dataCy('admin-allergens-page').should('be.visible');
  });

  beforeEach(() => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/admin/allergens' }).as('queue');
  });

  it('the Allergens link is in the admin navigation and the page title is localized', () => {
    cy.dataCy('admin-nav-allergens').scrollIntoView().should('be.visible').and('contain.text', t('en', 'admin.nav.allergens'));
    cy.dataCy('admin-allergens-title').should('have.text', t('en', 'admin.allergens.title'));
    cy.dataCy('admin-allergens-filter-status').should('have.value', 'pending');
    cy.dataCy('admin-allergens-sort').should('have.value', 'lowFirst');
  });

  it('pending + low first lists e2e:oats first, as a low-confidence suggested draft with gluten and oats ticked', () => {
    cy.dataCy('admin-allergens-list').should('be.visible');
    cy.dataCy('admin-allergens-list').children().first().should('have.attr', 'data-cy', `admin-allergens-row-${OATS}`);
    row(OATS).within(() => {
      cy.dataCy('admin-allergens-status').should('contain.text', t('en', 'admin.allergens.rowStatus.suggested'));
      cy.dataCy('admin-allergens-confidence').should('be.visible');
      cy.dataCy('admin-allergens-reason').should('not.be.empty');
      cy.dataCy('admin-allergens-chip-gluten').should('have.attr', 'aria-pressed', 'true');
      cy.dataCy('admin-allergens-chip-oats').should('have.attr', 'aria-pressed', 'true');
      cy.dataCy('admin-allergens-chip-milk').should('have.attr', 'aria-pressed', 'false');
      cy.dataCy('admin-allergens-reviewed-at').should('not.exist');
    });
  });

  it('approving the draft confirms it: the row says confirmed with a reviewed date, and a reload no longer lists it as pending', () => {
    cy.intercept({ method: 'PUT', pathname: /^\/api\/v1\/admin\/products\/[^/]+\/allergens$/ }).as('approve');

    row(OATS).within(() => {
      cy.dataCy('admin-allergens-approve').click();
    });

    cy.wait('@approve').its('response.statusCode').should('eq', 200);
    row(OATS).within(() => {
      cy.dataCy('admin-allergens-status').should('contain.text', t('en', 'admin.allergens.rowStatus.confirmed'));
      cy.dataCy('admin-allergens-reviewed-at').should('be.visible');
      cy.dataCy('admin-allergens-chip-oats').should('have.attr', 'aria-pressed', 'true');
    });

    cy.reload();
    cy.wait<unknown, QueueBody>('@queue').then(({ response }) => {
      expect(response?.body.items.map((item) => item.externalId)).to.not.include(OATS);
      expect(response?.body.totalCount, 'one fewer pending product').to.eq(pendingTotal - 1);
    });
    cy.dataCy(`admin-allergens-row-${OATS}`).should('not.exist');
  });

  it('the confirmed product is under "Confirmed", with its set and reviewed date', () => {
    cy.dataCy('admin-allergens-filter-status').select('confirmed');

    cy.wait<unknown, QueueBody>('@queue').then(({ response }) => {
      const oats = response?.body.items.find((item) => item.externalId === OATS);
      expect(oats?.status).to.eq('confirmed');
      expect(oats?.allergens).to.deep.equal(['gluten', 'oats']);
      expect(oats?.reviewedAt).to.be.a('string');
    });
    cy.location('search').should('contain', 'status=confirmed');
  });

  it('approving with nothing ticked confirms "none of the 14"', () => {
    cy.visit('/en/admin/allergens?status=unclassified');
    cy.wait<unknown, QueueBody>('@queue').then(({ response }) => {
      const first = response?.body.items[0];
      expect(first, 'an unclassified product to review').to.exist;
      noneProductId = first?.productId ?? '';
    });
    cy.intercept({ method: 'PUT', pathname: /^\/api\/v1\/admin\/products\/[^/]+\/allergens$/ }).as('approveNone');

    cy.then(() => cy.get(`[data-product-id="${noneProductId}"]`)).within(() => {
      cy.dataCy('admin-allergens-none').should('be.visible');
      cy.dataCy('admin-allergens-approve').should('contain.text', t('en', 'admin.allergens.approveNone')).click();
    });

    cy.wait('@approveNone').then(({ request, response }) => {
      expect(request.body).to.deep.equal({ allergens: [] });
      expect(response?.statusCode).to.eq(200);
    });
    cy.then(() => cy.get(`[data-product-id="${noneProductId}"]`)).within(() => {
      cy.dataCy('admin-allergens-status').should('contain.text', t('en', 'admin.allergens.rowStatus.confirmed'));
      cy.dataCy('admin-allergens-reviewed-at').should('be.visible');
    });
  });

  it('gluten without a cereal blocks Approve until a cereal is ticked (nothing is sent)', () => {
    cy.visit('/en/admin/allergens?status=unclassified');
    cy.wait('@queue');
    cy.intercept({ method: 'PUT', pathname: /^\/api\/v1\/admin\/products\/[^/]+\/allergens$/ }).as('neverSent');

    cy.dataCy('admin-allergens-list').children().first().within(() => {
      chip('gluten').click();
      cy.dataCy('admin-allergens-approve').should('be.disabled');
      cy.dataCy('admin-allergens-detail-hint').should('be.visible');
      chip('rye').click();
      cy.dataCy('admin-allergens-detail-hint').should('not.exist');
      cy.dataCy('admin-allergens-approve').should('be.enabled');
      chip('gluten').click();
      cy.dataCy('admin-allergens-cereals').should('not.exist');
    });
    cy.get('@neverSent.all').should('have.length', 0);
  });

  it('"Approve this page" ignores products with no AI draft: on the unclassified filter it is disabled and sends nothing', () => {
    cy.visit('/en/admin/allergens?status=unclassified');
    cy.wait('@queue');
    cy.intercept({ method: 'POST', pathname: '/api/v1/admin/allergens/confirm' }).as('bulkNeverSent');

    cy.dataCy('admin-allergens-list').should('be.visible');
    cy.dataCy('admin-allergens-approve-page').should('be.disabled').and('have.text', t('en', 'admin.allergens.bulk.button', { count: 0 }));
    cy.dataCy('admin-allergens-approve-page-bottom').should('be.disabled');
    cy.get('@bulkNeverSent.all').should('have.length', 0);
  });

  it('search and filters change the result count and are written to the URL', () => {
    cy.visit('/en/admin/allergens?status=all');
    cy.wait<unknown, QueueBody>('@queue').then(({ response }) => {
      const all = response?.body.totalCount ?? 0;
      expect(all).to.be.greaterThan(pendingTotal - 1);

      cy.dataCy('admin-allergens-search').type('oats');
      cy.wait<unknown, QueueBody>('@queue').then(({ request, response: searched }) => {
        expect(new URL(request.url).searchParams.get('q')).to.eq('oats');
        expect(searched?.body.totalCount, 'search narrows the list').to.be.lessThan(all);
        expect(searched?.body.items.map((item) => item.externalId)).to.include(OATS);
      });
      cy.location('search').should('contain', 'q=oats');

      cy.dataCy('admin-allergens-filter-status').select('unclassified');
      cy.wait<unknown, QueueBody>('@queue').then(({ response: filtered }) => {
        expect(filtered?.body.items.map((item) => item.externalId), 'oats is no longer unclassified').to.not.include(OATS);
      });

      cy.dataCy('admin-allergens-search').clear();
      cy.dataCy('admin-allergens-filter-status').select('all');
      cy.dataCy('admin-allergens-filter-confidence').select('low');
      cy.wait<unknown, QueueBody>('@queue').then(({ response: low }) => {
        expect(low?.body.totalCount, 'low-confidence drafts are a subset').to.be.lessThan(all);
      });
    });
  });

  it('shows the names in the language of the page, first', () => {
    cy.visit('/fi/admin/allergens?status=all&q=oats');
    cy.wait('@queue');

    cy.dataCy('admin-allergens-names').first().find('span').first().invoke('attr', 'lang').should('eq', 'fi');
    cy.dataCy('admin-allergens-title').should('have.text', t('fi', 'admin.allergens.title'));
    cy.visit('/bg/admin/allergens?status=all&q=oats');
    cy.wait('@queue');
    cy.dataCy('admin-allergens-names').first().find('span').first().invoke('attr', 'lang').should('eq', 'bg');
    cy.dataCy('admin-allergens-title').should('have.text', t('bg', 'admin.allergens.title'));
  });

  it('is usable on a 390 px phone: no sideways scroll, chips and Approve reachable', () => {
    cy.viewport(390, 844);
    cy.visit('/en/admin/allergens?status=all');
    cy.wait('@queue');

    cy.dataCy('admin-allergens-list').should('be.visible');
    cy.dataCy('admin-allergens-list').children().first().within(() => {
      cy.dataCy('admin-allergens-approve').scrollIntoView().should('be.visible');
      cy.get('[data-cy^="admin-allergens-chip-"]').first().should('be.visible');
    });
    cy.document().then((doc) => {
      expect(doc.documentElement.scrollWidth, 'no sideways scroll').to.be.lte(doc.documentElement.clientWidth + 1);
    });
  });
});

describe('Admin allergen review: who may open it', () => {
  it('a signed-out visitor is sent to the login page', () => {
    cy.visit('/en/admin/allergens');

    cy.location('pathname').should('eq', '/en/login');
    cy.dataCy('admin-allergens-page').should('not.exist');
  });

  it('an ordinary signed-in user gets the forbidden view, not the queue', () => {
    signInThroughForm('en', E2E_USER);
    cy.visit('/en/admin/allergens');

    cy.dataCy('admin-forbidden').should('be.visible');
    cy.dataCy('admin-allergens-page').should('not.exist');
    cy.dataCy('admin-nav-allergens').should('not.exist');
  });
});
