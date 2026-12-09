// Admin -> Feature switches: the configuration-source text, the global toggle (PUT with the flipped value, saved toast),
// the company override rows (mode change PUT, empty state), the add-company flow and an error on a failing PUT. The network
// is stubbed. Owner: qa-test.
import { createElement } from 'react';
import { FeaturesPage } from '../../src/features/admin/features/FeaturesPage';
import { problemResponse, SUPER_ADMIN_USER } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

const FEATURE = '/api/v1/admin/features/smart-basket';
const ORG_A = '11111111-1111-4111-8111-111111111111';
const ORG_B = '22222222-2222-4222-8222-222222222222';

type Org = { organizationId: string; organizationName: string; enabled: boolean; updatedAt: string; isDeactivated: boolean };

function feature(over: Record<string, unknown> = {}, organizations: Org[] = []) {
  return {
    key: 'smart-basket',
    enabled: false,
    source: 'configuration',
    configurationEnabled: false,
    updatedAt: null,
    organizations,
    ...over,
  };
}

function org(id: string, name: string, enabled: boolean, over: Partial<Org> = {}): Org {
  return { organizationId: id, organizationName: name, enabled, updatedAt: '2026-12-01T10:00:00Z', isDeactivated: false, ...over };
}

function mountPage(body: unknown = feature()) {
  cy.intercept({ method: 'GET', pathname: FEATURE }, { body }).as('getFeature');
  cy.intercept(
    { method: 'GET', pathname: '/api/v1/admin/retailers/organization-options' },
    {
      body: {
        items: [
          { id: ORG_A, name: 'Alpha Oy', isActive: true },
          { id: ORG_B, name: 'Beta Ltd', isActive: false },
        ],
      },
    },
  ).as('orgOptions');
  mountConnected('en', createElement(FeaturesPage), { user: SUPER_ADMIN_USER });
  cy.wait('@getFeature');
  dc('admin-features-global-toggle').should('be.visible');
}

afterEach(endSession);

describe('Admin features: the global switch', () => {
  it('says the value comes from the server default while nothing is saved', () => {
    mountPage();

    dc('admin-features-global-source').should('contain.text', t('en', 'admin.features.sourceConfiguration', { state: t('en', 'admin.features.off') }));
    dc('admin-features-global-toggle').should('have.attr', 'aria-checked', 'false');
  });

  it('says when an Admin saved it', () => {
    mountPage(feature({ enabled: true, source: 'admin', updatedAt: '2026-12-02T08:00:00Z' }));

    dc('admin-features-global-toggle').should('have.attr', 'aria-checked', 'true');
    dc('admin-features-global-source').should('not.contain.text', 'server default');
  });

  it('sends the flipped value, shows the saved toast and the new state', () => {
    mountPage();
    const saved = feature({ enabled: true, source: 'admin', updatedAt: '2026-12-10T08:00:00Z' });
    cy.intercept({ method: 'PUT', pathname: FEATURE }, { body: saved }).as('put');
    // the page refetches after saving: the server now answers with the saved switch
    cy.intercept({ method: 'GET', pathname: FEATURE }, { body: saved });

    dc('admin-features-global-toggle').click();

    cy.wait('@put').its('request.body').should('deep.equal', { enabled: true });
    dc('admin-features-saved-toast').should('contain.text', t('en', 'admin.features.saved'));
    dc('admin-features-global-toggle').should('have.attr', 'aria-checked', 'true');
  });

  it('turns an enabled switch off with enabled=false', () => {
    mountPage(feature({ enabled: true, source: 'admin', updatedAt: '2026-12-02T08:00:00Z' }));
    cy.intercept({ method: 'PUT', pathname: FEATURE }, { body: feature({ enabled: false, source: 'admin', updatedAt: '2026-12-10T08:00:00Z' }) }).as('put');

    dc('admin-features-global-toggle').click();

    cy.wait('@put').its('request.body').should('deep.equal', { enabled: false });
  });

  it('shows the error and no toast when the save fails', () => {
    mountPage();
    cy.intercept({ method: 'PUT', pathname: FEATURE }, problemResponse(500, 'server-error')).as('put');

    dc('admin-features-global-toggle').click();

    cy.wait('@put');
    dc('admin-features-error').should('be.visible');
    dc('admin-features-saved-toast').should('not.exist');
    dc('admin-features-global-toggle').should('have.attr', 'aria-checked', 'false');
  });
});

describe('Admin features: company overrides', () => {
  it('shows the empty state when no company has an override', () => {
    mountPage();

    dc('admin-features-org-empty').should('contain.text', t('en', 'admin.features.noOverrides'));
    dc('admin-features-org-list').should('not.exist');
  });

  it('lists the overrides with their mode and the deactivated tag', () => {
    mountPage(feature({}, [org(ORG_A, 'Alpha Oy', true), org(ORG_B, 'Beta Ltd', false, { isDeactivated: true })]));

    dc('admin-features-org-row').should('have.length', 2);
    dc('admin-features-org-row').first().should('contain.text', 'Alpha Oy').and('contain.text', t('en', 'admin.features.mode.on'));
    dc('admin-features-org-row').last().should('contain.text', t('en', 'admin.features.deactivated'));
    dc('admin-features-org-empty').should('not.exist');
  });

  it('changing a row mode calls the company PUT with that mode', () => {
    mountPage(feature({}, [org(ORG_A, 'Alpha Oy', true)]));
    cy.intercept({ method: 'PUT', pathname: `${FEATURE}/organizations/${ORG_A}` }, { body: feature({}, [org(ORG_A, 'Alpha Oy', false)]) }).as('putOrg');

    dc('admin-features-org-mode').select('off');

    cy.wait('@putOrg').its('request.body').should('deep.equal', { mode: 'off' });
    dc('admin-features-saved-toast').should('be.visible');
  });

  it('Follow global sends mode inherit and the row disappears', () => {
    mountPage(feature({}, [org(ORG_A, 'Alpha Oy', true)]));
    cy.intercept({ method: 'PUT', pathname: `${FEATURE}/organizations/${ORG_A}` }, { body: feature() }).as('putOrg');
    cy.intercept({ method: 'GET', pathname: FEATURE }, { body: feature() });

    dc('admin-features-org-mode').select('inherit');

    cy.wait('@putOrg').its('request.body').should('deep.equal', { mode: 'inherit' });
    dc('admin-features-org-empty').should('be.visible');
  });

  it('adds a company: search, pick, mode, save', () => {
    mountPage();
    cy.intercept({ method: 'PUT', pathname: `${FEATURE}/organizations/${ORG_A}` }, { body: feature({}, [org(ORG_A, 'Alpha Oy', false)]) }).as('putOrg');
    cy.intercept({ method: 'GET', pathname: FEATURE }, { body: feature({}, [org(ORG_A, 'Alpha Oy', false)]) });
    dc('admin-features-org-add-save').should('be.disabled');

    cy.intercept({ method: 'GET', pathname: '/api/v1/admin/retailers/organization-options', query: { q: 'Alp' } }, { body: { items: [{ id: ORG_A, name: 'Alpha Oy', isActive: true }] } }).as('orgSearch');
    dc('admin-features-org-add-search').type('Alp');
    cy.wait('@orgSearch');
    dc('admin-features-org-add-picker').select(ORG_A);
    dc('admin-features-org-add-mode').select('off');
    dc('admin-features-org-add-save').should('be.enabled').click();

    cy.wait('@putOrg').its('request.body').should('deep.equal', { mode: 'off' });
    dc('admin-features-org-row').should('contain.text', 'Alpha Oy');
    dc('admin-features-org-add-save').should('be.disabled');
  });

  it('shows the error when the company PUT fails (unknown company)', () => {
    mountPage();
    cy.intercept({ method: 'PUT', pathname: `${FEATURE}/organizations/${ORG_A}` }, problemResponse(404, 'not-found')).as('putOrg');

    dc('admin-features-org-add-picker').select(ORG_A);
    dc('admin-features-org-add-save').click();

    cy.wait('@putOrg');
    dc('admin-features-error').should('be.visible');
    dc('admin-features-org-empty').should('be.visible');
  });
});
