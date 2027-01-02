/// <reference types="cypress" />
// Admin → Users, the row actions by who acts (Admin or SuperAdmin) and on whom (self, an Admin, a SuperAdmin, a
// soft-deleted account): Delete for an active account they may reach, Restore and Erase permanently for a SuperAdmin on a
// deleted account. Erase asks for the exact e-mail before its button is enabled. The status filter writes ?status= to the
// URL. Stubbed network: the list answer is the fixture. Owner: qa-test.
import { createElement, Fragment } from 'react';
import { useLocation } from 'react-router';
import { UsersPage } from '../../src/features/admin/UsersPage';
import { ADMIN_USER, adminRow, problemResponse, SUPER_ADMIN_USER } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t } from '../support/i18n';
import { assertDialogFits, shot } from '../support/organizationFixtures';
import { endSession, mountConnected } from '../support/mountConnected';

const DELETED_AT = '2026-11-10T09:00:00Z';

const TARGETS = {
  user: adminRow({ id: 'u-user', email: 'plain@example.com', roleLevel: 'user' }),
  pro: adminRow({ id: 'u-pro-row', email: 'pro@example.com', roleLevel: 'pro' }),
  admin: adminRow({ id: 'u-admin-row', email: 'other-admin@example.com', roleLevel: 'admin' }),
  superAdmin: adminRow({ id: 'u-super-row', email: 'owner@example.com', roleLevel: 'superAdmin' }),
  self: adminRow({ id: 'u-admin', email: 'admin@example.com', roleLevel: 'admin' }),
  selfSuper: adminRow({ id: 'u-superadmin', email: 'sam@example.com', roleLevel: 'superAdmin' }),
  deleted: adminRow({ id: 'u-gone', email: 'gone@example.com', roleLevel: 'user', deletedAt: DELETED_AT }),
};

/** Answers the users list with the given rows, before the page mounts. */
function stubList(rows: ReturnType<typeof adminRow>[]) {
  cy.intercept(
    { method: 'GET', pathname: '/api/v1/admin/users' },
    { body: { items: rows, page: 1, pageSize: 25, totalCount: rows.length } },
  ).as('list');
}

/** Shows the router's current location, so the status filter's URL can be asserted. */
function LocationProbe() {
  const location = useLocation();
  return createElement('p', { 'data-cy': 'location-probe' }, `${location.pathname}${location.search}`);
}

function mountAs(actor: typeof ADMIN_USER | typeof SUPER_ADMIN_USER, rows: ReturnType<typeof adminRow>[]) {
  stubList(rows);
  return mountConnected('en', createElement(Fragment, null, createElement(UsersPage), createElement(LocationProbe)), { user: actor, route: undefined });
}

/** The row of a target, found by its e-mail (the list shows one row per account). */
function row(email: string) {
  return cy.contains('[data-cy="admin-users-row"]', email);
}

afterEach(() => {
  endSession();
});

describe('Admin acting on accounts below Admin', () => {
  it('an Admin can delete an ordinary user and cannot restore or erase', () => {
    mountAs(ADMIN_USER, [TARGETS.user]);
    row('plain@example.com').within(() => {
      dc('admin-users-row-delete').should('be.visible');
      dc('admin-users-row-restore').should('not.exist');
      dc('admin-users-row-erase').should('not.exist');
    });
  });

  it('an Admin can delete a Pro account', () => {
    mountAs(ADMIN_USER, [TARGETS.pro]);
    row('pro@example.com').find('[data-cy="admin-users-row-delete"]').should('be.visible');
  });

  it('an Admin sees no actions on another Admin, with the reason', () => {
    mountAs(ADMIN_USER, [TARGETS.admin]);
    row('other-admin@example.com').within(() => {
      dc('admin-users-row-delete').should('not.exist');
      dc('admin-users-row-reason').should('have.text', t('en', 'admin.users.disabledAdmin'));
    });
  });

  it('an Admin sees no actions on a SuperAdmin, with the reason', () => {
    mountAs(ADMIN_USER, [TARGETS.superAdmin]);
    row('owner@example.com').within(() => {
      dc('admin-users-row-delete').should('not.exist');
      dc('admin-users-row-reason').should('have.text', t('en', 'admin.users.disabledSuper'));
    });
  });

  it('an Admin sees no actions on their own account, with the reason', () => {
    mountAs(ADMIN_USER, [TARGETS.self]);
    row('admin@example.com').within(() => {
      dc('admin-users-row-delete').should('not.exist');
      dc('admin-users-row-reason').should('have.text', t('en', 'admin.users.disabledSelf'));
    });
  });

  it('an Admin cannot restore or erase a deleted account (the list shows it as deleted)', () => {
    mountAs(ADMIN_USER, [TARGETS.deleted]);
    row('gone@example.com').within(() => {
      dc('admin-users-row-deleted').should('be.visible');
      dc('admin-users-row-restore').should('not.exist');
      dc('admin-users-row-erase').should('not.exist');
    });
  });
});

describe('A deletion the payment provider stops', () => {
  it('shows the payment provider message in the delete dialog, which stays open', () => {
    cy.intercept(
      { method: 'DELETE', pathname: '/api/v1/admin/users/u-user' },
      problemResponse(502, 'payment-provider-error', { code: 'payment-provider-error' }),
    ).as('delete');
    mountAs(ADMIN_USER, [TARGETS.user]);
    row('plain@example.com').find('[data-cy="admin-users-row-delete"]').click();
    dc('admin-users-delete-confirm').click();

    cy.wait('@delete');
    dc('admin-users-action-error').should('have.text', t('en', 'admin.errors.paymentProvider'));
    dc('admin-users-delete-dialog').should('be.visible');
  });
});

describe('SuperAdmin acting on accounts', () => {
  it('a SuperAdmin can delete an Admin account', () => {
    mountAs(SUPER_ADMIN_USER, [TARGETS.admin]);
    row('other-admin@example.com').find('[data-cy="admin-users-row-delete"]').should('be.visible');
  });

  it('a SuperAdmin sees no actions on another SuperAdmin, and none on their own account', () => {
    mountAs(SUPER_ADMIN_USER, [TARGETS.superAdmin, TARGETS.selfSuper]);
    row('owner@example.com').find('[data-cy="admin-users-row-delete"]').should('not.exist');
    row('owner@example.com').find('[data-cy="admin-users-row-reason"]').should('have.text', t('en', 'admin.users.disabledSuper'));
    row('sam@example.com').find('[data-cy="admin-users-row-delete"]').should('not.exist');
  });

  it('a SuperAdmin restores and erases a deleted account, and cannot delete it again', () => {
    mountAs(SUPER_ADMIN_USER, [TARGETS.deleted]);
    row('gone@example.com').within(() => {
      dc('admin-users-row-restore').should('be.visible');
      dc('admin-users-row-erase').should('be.visible');
      dc('admin-users-row-delete').should('not.exist');
    });
  });
});

describe('Erase asks for the exact e-mail', () => {
  it('the erase confirmation stays disabled until the e-mail is typed exactly', () => {
    mountAs(SUPER_ADMIN_USER, [TARGETS.deleted]);
    row('gone@example.com').find('[data-cy="admin-users-row-erase"]').click();

    dc('admin-users-erase-dialog').should('be.visible');
    dc('admin-users-erase-confirm').should('be.disabled');
    dc('admin-users-erase-confirm-input').type('gone@example');
    dc('admin-users-erase-confirm').should('be.disabled');
    // The comparison is case-insensitive (UserActionDialog: trimmed, lower-cased), so a different-case address is the same e-mail.
    dc('admin-users-erase-confirm-input').clear().type('Gone@example.com');
    dc('admin-users-erase-confirm').should('be.enabled');
    dc('admin-users-erase-confirm-input').clear().type('gone@example.com');
    dc('admin-users-erase-confirm').should('be.enabled');
  });

  it('the restore confirmation opens and cancels without a request', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/admin/users/u-gone/restore' }).as('restore');
    mountAs(SUPER_ADMIN_USER, [TARGETS.deleted]);
    row('gone@example.com').find('[data-cy="admin-users-row-restore"]').click();

    dc('admin-users-restore-dialog').should('be.visible');
    dc('admin-users-restore-cancel').click();
    cy.get('@restore.all').should('have.length', 0);
  });
});

describe('The status filter', () => {
  it('defaults to active and writes ?status= for deleted and all', () => {
    mountAs(SUPER_ADMIN_USER, [TARGETS.user]);

    dc('admin-users-filter-status').select('deleted');
    dc('location-probe').should('contain.text', 'status=deleted');
    dc('admin-users-filter-status').select('all');
    dc('location-probe').should('contain.text', 'status=all');
    dc('admin-users-filter-status').select('active');
    dc('location-probe').should('not.contain.text', 'status=');
  });
});

describe('Company accounts in the user list', () => {
  const MEMBER_ROW = adminRow({ id: 'u-member-row', email: 'staff@example.com', roleLevel: 'pro', organizationId: 'org-1', organizationName: 'E2E Company' });
  const COMPANY_ADMIN_ROW = adminRow({
    id: 'u-ca-row',
    email: 'boss@example.com',
    roleLevel: 'premium',
    organizationId: 'org-1',
    organizationName: 'E2E Company',
    isCompanyAdmin: true,
  });

  it('a member shows the company name, an Owner also the "Owner" tag, an ordinary account neither', () => {
    mountAs(SUPER_ADMIN_USER, [MEMBER_ROW, COMPANY_ADMIN_ROW, TARGETS.user]);

    row('staff@example.com').within(() => {
      dc('admin-users-row-company').should('have.text', 'E2E Company');
      dc('admin-users-row-company-admin').should('not.exist');
    });
    row('boss@example.com').within(() => {
      dc('admin-users-row-company').should('have.text', 'E2E Company');
      dc('admin-users-row-company-admin').should('have.text', t('en', 'admin.users.companyAdminTag'));
    });
    row('plain@example.com').within(() => {
      dc('admin-users-row-company').should('not.exist');
      dc('admin-users-row-company-admin').should('not.exist');
    });
  });

  it('an Admin sees no actions on a company admin, with the reason', () => {
    mountAs(ADMIN_USER, [COMPANY_ADMIN_ROW]);

    row('boss@example.com').within(() => {
      dc('admin-users-row-delete').should('not.exist');
      dc('admin-users-row-reason').should('have.text', t('en', 'admin.users.disabledCompanyAdmin'));
    });
  });

  it('an Admin can still delete an ordinary company member', () => {
    mountAs(ADMIN_USER, [MEMBER_ROW]);

    row('staff@example.com').find('[data-cy="admin-users-row-delete"]').should('be.visible');
  });

  it('a SuperAdmin can delete a company admin', () => {
    mountAs(SUPER_ADMIN_USER, [COMPANY_ADMIN_ROW]);

    row('boss@example.com').find('[data-cy="admin-users-row-delete"]').should('be.visible');
  });

  it('?organizationId= asks the API for that company only, names it and offers to show everyone', () => {
    stubList([MEMBER_ROW]);
    mountConnected('en', createElement(Fragment, null, createElement(UsersPage), createElement(LocationProbe)), {
      user: SUPER_ADMIN_USER,
      route: { path: '/:lang/admin/users', entry: '/en/admin/users?organizationId=org-1' },
    });

    cy.wait('@list').its('request.query').should('deep.include', { organizationId: 'org-1' });
    dc('admin-users-org-filter-name').should('have.text', t('en', 'admin.users.orgFilter', { company: 'E2E Company' }));

    dc('admin-users-org-filter-clear').click();

    dc('admin-users-org-filter').should('not.exist');
    dc('location-probe').should('not.contain.text', 'organizationId');
  });

  it('without the filter there is no organization banner', () => {
    mountAs(SUPER_ADMIN_USER, [TARGETS.user]);

    dc('admin-users-org-filter').should('not.exist');
  });
});

describe('Deleting the only Owner of a company with a running subscription', () => {
  const OWNER_ROW = adminRow({ id: 'u-ca-row', email: 'boss@example.com', roleLevel: 'premium', organizationId: 'org-1', organizationName: 'E2E Company', isCompanyAdmin: true });
  const DELETED_OWNER = { ...OWNER_ROW, deletedAt: DELETED_AT };
  const refusal = problemResponse(409, 'conflict', { code: 'last-owner-with-subscription' });

  it('delete: the message and a link to the company, which a new attempt clears', () => {
    let calls = 0;
    cy.intercept({ method: 'DELETE', pathname: '/api/v1/admin/users/u-ca-row' }, (req) => {
      calls += 1;
      req.reply(calls === 1 ? refusal : problemResponse(500, 'server-error'));
    }).as('delete');
    mountAs(SUPER_ADMIN_USER, [OWNER_ROW]);
    row('boss@example.com').find('[data-cy="admin-users-row-delete"]').click();
    dc('admin-users-delete-confirm').click();
    cy.wait('@delete');

    dc('admin-users-action-error').should('have.text', t('en', 'admin.users.errors.lastOwner'));
    dc('admin-users-action-open-company').should('have.attr', 'href', '/en/admin/organizations/org-1').and('have.text', t('en', 'admin.users.openCompany'));

    dc('admin-users-delete-confirm').click();
    cy.wait('@delete');
    dc('admin-users-action-error').should('not.have.text', t('en', 'admin.users.errors.lastOwner'));
    dc('admin-users-action-open-company').should('not.exist');
  });

  it('permanent delete: the same message and link', () => {
    cy.intercept({ method: 'DELETE', pathname: '/api/v1/admin/users/u-ca-row/permanent' }, refusal);
    mountAs(SUPER_ADMIN_USER, [DELETED_OWNER]);
    row('boss@example.com').find('[data-cy="admin-users-row-erase"]').click();
    dc('admin-users-erase-confirm-input').type('boss@example.com');
    dc('admin-users-erase-confirm').click();

    dc('admin-users-action-error').should('have.text', t('en', 'admin.users.errors.lastOwner'));
    dc('admin-users-action-open-company').should('have.attr', 'href', '/en/admin/organizations/org-1');
  });

  it('an Admin (who cannot open companies) gets the message without the link', () => {
    const member = adminRow({ id: 'u-member-row', email: 'staff@example.com', organizationId: 'org-1', organizationName: 'E2E Company' });
    cy.intercept({ method: 'DELETE', pathname: '/api/v1/admin/users/u-member-row' }, refusal).as('delete');
    mountAs(ADMIN_USER, [member]);
    row('staff@example.com').find('[data-cy="admin-users-row-delete"]').click();
    dc('admin-users-delete-confirm').click();
    cy.wait('@delete');

    dc('admin-users-action-error').should('have.text', t('en', 'admin.users.errors.lastOwner'));
    dc('admin-users-action-open-company').should('not.exist');
  });

  for (const lang of LANGS) {
    it(`/${lang}: the dialog with the error and the link, at desktop and 390 px`, () => {
      cy.viewport(1280, 900);
      cy.intercept({ method: 'DELETE', pathname: '/api/v1/admin/users/u-ca-row' }, refusal).as('delete');
      stubList([OWNER_ROW]);
      mountConnected(lang, createElement(UsersPage), { user: SUPER_ADMIN_USER });
      dc('admin-users-row-delete').click();
      dc('admin-users-delete-confirm').click();
      cy.wait('@delete');

      dc('admin-users-action-error').should('have.text', t(lang, 'admin.users.errors.lastOwner'));
      dc('admin-users-action-open-company').should('have.text', t(lang, 'admin.users.openCompany'));
      assertDialogFits('admin-users-delete-dialog');
      shot(`users-delete-last-owner-${lang}-desktop`);
      cy.viewport(390, 844);
      assertDialogFits('admin-users-delete-dialog');
      dc('admin-users-delete-confirm').should('be.visible');
      shot(`users-delete-last-owner-${lang}-mobile`);
    });
  }
});
