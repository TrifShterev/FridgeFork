/// <reference types="cypress" />
// Admin → Audit log: the filters become query params (the end date is inclusive, so `to` is the next local midnight), an
// invalid date range sends nothing and shows an error, details are plain text, and the empty and error states. Stubbed network.
// Owner: qa-test.
import { createElement } from 'react';
import { AuditLogPage } from '../../src/features/admin/AuditLogPage';
import { ADMIN_USER, problemResponse } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

const ENTRY = {
  id: 'a-1',
  at: '2026-11-10T09:30:00Z',
  actorEmail: 'admin@example.com',
  actorDisplayName: 'Ada Admin',
  action: 'users.soft-delete',
  targetType: 'User',
  targetId: 'u-9',
  ip: '203.0.113.7',
  details: '{"note":"<b>x</b>"}',
};

function page(items: unknown[]) {
  return { items, page: 1, pageSize: 25, totalCount: items.length };
}

/** Records every request URL of the audit list, so a spec can check what was (not) sent. */
function stubAudit(items: unknown[] = [ENTRY]): { urls: string[] } {
  const seen: { urls: string[] } = { urls: [] };
  cy.intercept({ method: 'GET', pathname: '/api/v1/admin/audit' }, (req) => {
    seen.urls.push(req.url);
    req.reply({ body: page(items) });
  }).as('audit');
  return seen;
}

function mountPage() {
  mountConnected('en', createElement(AuditLogPage), { user: ADMIN_USER, route: { path: '/:lang/admin/audit', entry: '/en/admin/audit' } });
}

afterEach(() => {
  endSession();
});

describe('Audit log: filters map to query params', () => {
  it('the first request has the page and size only', () => {
    stubAudit();
    mountPage();
    cy.wait('@audit').its('request.query').should('deep.equal', { page: '1', pageSize: '25' });
    dc('admin-audit-row').should('have.length', 1);
    dc('admin-audit-count').should('contain.text', t('en', 'admin.audit.count', { count: 1 }));
  });

  it('actor, action, target type and target id are sent as actorEmail, action, targetType and targetId', () => {
    stubAudit();
    mountPage();
    cy.wait('@audit');
    dc('admin-audit-filter-actor').type('ada@example.com');
    dc('admin-audit-filter-action').type('users');
    dc('admin-audit-filter-target-type').type('User');
    dc('admin-audit-filter-target-id').type('u-9');
    cy.wait('@audit').then(() => undefined);
    cy.get('@audit.all').should((calls) => {
      const last = calls[calls.length - 1] as unknown as { request: { query: Record<string, string> } };
      expect(last.request.query).to.include({ actorEmail: 'ada@example.com', action: 'users', targetType: 'User', targetId: 'u-9' });
    });
  });

  it('the dates are sent as local midnights; "to" is the start of the day after the chosen day', () => {
    stubAudit();
    mountPage();
    cy.wait('@audit');
    dc('admin-audit-filter-from').type('2026-11-10');
    dc('admin-audit-filter-to').type('2026-11-12');
    cy.get('@audit.all').should((calls) => {
      const last = calls[calls.length - 1] as unknown as { request: { query: Record<string, string> } };
      expect(last.request.query.from).to.eq(new Date(2026, 10, 10).toISOString());
      expect(last.request.query.to).to.eq(new Date(2026, 10, 13).toISOString());
    });
  });

  it('an end date on the last day of a month rolls over to the next month', () => {
    stubAudit();
    mountPage();
    cy.wait('@audit');
    dc('admin-audit-filter-to').type('2026-10-31');
    cy.get('@audit.all').should((calls) => {
      const last = calls[calls.length - 1] as unknown as { request: { query: Record<string, string> } };
      expect(last.request.query.to).to.eq(new Date(2026, 10, 1).toISOString());
    });
  });
});

describe('Audit log: an invalid range', () => {
  it('an end date before the start date shows the error and sends no request', () => {
    const seen = stubAudit();
    mountPage();
    cy.wait('@audit');
    dc('admin-audit-filter-to').type('2026-11-05');
    cy.get('@audit.all').should((calls) => {
      expect(calls.length).to.be.at.least(2);
    });
    cy.then(() => seen.urls.length).as('before');
    dc('admin-audit-filter-from').type('2026-11-10');

    dc('admin-audit-filter-to-error').should('be.visible').and('contain.text', t('en', 'admin.audit.rangeInvalid'));
    dc('admin-audit-filter-to').should('have.attr', 'aria-invalid', 'true');
    dc('admin-audit-count').should('have.text', '');
    dc('admin-audit-table').should('not.exist');
    cy.get<number>('@before').then((before) => {
      cy.wrap(seen.urls).should('have.length', before);
    });
  });
});

describe('Audit log: the rows', () => {
  it('details are literal text, never HTML', () => {
    stubAudit();
    mountPage();
    dc('admin-audit-row-details').should('exist');
    dc('admin-audit-row-details').find('b').should('not.exist');
    dc('admin-audit-row-details').find('pre').should('have.text', ENTRY.details);
    dc('admin-audit-row-details').invoke('text').should('contain', '<b>x</b>');
    dc('admin-audit-row-actor').should('have.text', 'admin@example.com');
    dc('admin-audit-row-action').should('contain.text', 'users.soft-delete');
    dc('admin-audit-row-target').should('have.text', 'User u-9');
  });

  it('an actor or target with markup is shown as text too', () => {
    stubAudit([{ ...ENTRY, actorEmail: '<i>evil</i>@example.com', targetType: '<u>T</u>' }]);
    mountPage();
    dc('admin-audit-row-actor').should('have.text', '<i>evil</i>@example.com');
    dc('admin-audit-row').find('i, u').should('not.exist');
  });

  it('an entry with no actor says "Not signed in", and no details means no details control', () => {
    stubAudit([{ ...ENTRY, actorEmail: null, actorDisplayName: null, details: null }]);
    mountPage();
    dc('admin-audit-row-actor').should('have.text', t('en', 'admin.audit.anonymous'));
    dc('admin-audit-row-details').should('not.exist');
  });
});

describe('Audit log: empty and error states', () => {
  it('no entries: the empty message', () => {
    stubAudit([]);
    mountPage();
    dc('admin-audit-empty').should('be.visible').and('have.text', t('en', 'admin.audit.empty'));
    dc('admin-audit-table').should('not.exist');
  });

  it('a failed request: the error view with a retry that loads the list', () => {
    let fail = true;
    cy.intercept({ method: 'GET', pathname: '/api/v1/admin/audit' }, (req) => {
      if (fail) req.reply(problemResponse(500, 'server-error'));
      else req.reply({ body: page([ENTRY]) });
    }).as('audit');
    mountPage();
    dc('query-error').should('be.visible');
    dc('admin-audit-table').should('not.exist');
    cy.then(() => {
      fail = false;
    });
    dc('query-error-retry').click();
    dc('admin-audit-row').should('have.length', 1);
  });
});
