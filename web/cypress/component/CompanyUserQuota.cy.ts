// The company admin's user limit in the UI.
//   1. features/admin/organizations CompanyAdminQuota (SuperAdmin): "x of y users created", a "Full" tag at or over the limit,
//      the inline limit editor (a whole number 0-10000; a value below the used count is allowed, with a note), the save toast,
//      no editor for a soft-deleted company admin, and the server refusals (409 user-deleted, other failures).
//   2. features/company CompanyUsersPage (company admin): the quota line, the disabled "Create user" button with its banner when
//      the server says canCreateUsers is false, and the refreshed quota after a refused creation.
// The server decides every number; the UI only shows them. Network stubbed; sessions are fake. Owner: qa-test.
import { createElement } from 'react';
import { CompanyAdminQuota } from '../../src/features/admin/organizations/CompanyAdminQuota';
import { CompanyUsersPage } from '../../src/features/company/CompanyUsersPage';
import type { CompanyAdminDto } from '../../src/api/generated/model/companyAdminDto';
import { COMPANY_ADMIN_USER, problemResponse, SUPER_ADMIN_USER } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

const LIMIT_URL = '/api/v1/admin/organizations/org-1/company-admins/u-ca/user-limit';

function admin(patch: Partial<CompanyAdminDto> = {}): CompanyAdminDto {
  return { userId: 'u-ca', email: 'boss@example.com', displayName: 'Cora', deletedAt: null, userLimit: 5, usersCreated: 2, ...patch };
}

function mountQuota(dto: CompanyAdminDto = admin(), lang: Lang = 'en') {
  return mountConnected(lang, createElement(CompanyAdminQuota, { organizationId: 'org-1', admin: dto }), { user: SUPER_ADMIN_USER });
}

afterEach(() => {
  endSession();
});

describe('Admin: a company admin user quota', () => {
  it('shows "used of limit" and the saved limit in the editor, with no Full tag while seats remain', () => {
    mountQuota(admin({ userLimit: 5, usersCreated: 2 }));

    dc('org-ca-quota').should('have.text', t('en', 'admin.organizations.admins.userLimit.used', { used: 2, limit: 5 }));
    dc('org-ca-quota-full').should('not.exist');
    dc('org-ca-user-limit-input').should('have.value', '5');
    dc('org-ca-user-limit-below-used').should('not.exist');
  });

  it('tags the admin "Full" at the limit', () => {
    mountQuota(admin({ userLimit: 3, usersCreated: 3 }));

    dc('org-ca-quota-full').should('have.text', t('en', 'admin.organizations.admins.userLimit.full'));
  });

  it('tags the admin "Full" when the count is over the limit (a lowered limit or a restored member)', () => {
    mountQuota(admin({ userLimit: 1, usersCreated: 4 }));

    dc('org-ca-quota').should('have.text', t('en', 'admin.organizations.admins.userLimit.used', { used: 4, limit: 1 }));
    dc('org-ca-quota-full').should('be.visible');
  });

  it('tags a limit of 0 as Full (nothing can be created)', () => {
    mountQuota(admin({ userLimit: 0, usersCreated: 0 }));

    dc('org-ca-quota-full').should('be.visible');
  });

  it('saves a new limit with a PUT to the company admin, then toasts and shows what the server stored', () => {
    cy.intercept({ method: 'PUT', pathname: LIMIT_URL }, { body: admin({ userLimit: 8 }) }).as('save');
    mountQuota();

    dc('org-ca-user-limit-input').clear().type('8');
    dc('org-ca-user-limit-save').click();

    cy.wait('@save').its('request.body').should('deep.equal', { userLimit: 8 });
    dc('org-ca-user-limit-saved-toast').should('contain.text', t('en', 'admin.organizations.admins.userLimit.saved', { email: 'boss@example.com' }));
    dc('org-ca-user-limit-input').should('have.value', '8');
    dc('org-ca-user-limit-error').should('not.exist');
  });

  it('warns when the typed limit is below the used count, and still lets the SuperAdmin save it', () => {
    cy.intercept({ method: 'PUT', pathname: LIMIT_URL }, { body: admin({ userLimit: 1, usersCreated: 2 }) }).as('save');
    mountQuota(admin({ userLimit: 5, usersCreated: 2 }));

    dc('org-ca-user-limit-input').clear().type('1');
    dc('org-ca-user-limit-below-used').should('have.text', t('en', 'admin.organizations.admins.userLimit.belowUsed', { used: 2 }));
    dc('org-ca-user-limit-save').click();

    cy.wait('@save').its('request.body.userLimit').should('equal', 1);
  });

  it('drops the warning once the typed limit reaches the used count', () => {
    mountQuota(admin({ userLimit: 5, usersCreated: 2 }));

    dc('org-ca-user-limit-input').clear().type('1');
    dc('org-ca-user-limit-below-used').should('be.visible');
    dc('org-ca-user-limit-input').clear().type('2');

    dc('org-ca-user-limit-below-used').should('not.exist');
  });

  it('accepts 0 and 10000 as the bounds', () => {
    cy.intercept({ method: 'PUT', pathname: LIMIT_URL }, { body: admin({ userLimit: 0 }) }).as('save');
    mountQuota(admin({ userLimit: 5, usersCreated: 0 }));

    dc('org-ca-user-limit-input').clear().type('0');
    dc('org-ca-user-limit-save').click();
    cy.wait('@save').its('request.body.userLimit').should('equal', 0);

    dc('org-ca-user-limit-input').clear().type('10000');
    dc('org-ca-user-limit-save').click();
    cy.wait('@save').its('request.body.userLimit').should('equal', 10000);
  });

  it('refuses an empty limit with the "required" message and sends nothing', () => {
    cy.intercept({ method: 'PUT', pathname: LIMIT_URL }, { body: admin() }).as('save');
    mountQuota();

    dc('org-ca-user-limit-input').clear();
    dc('org-ca-user-limit-save').click();

    dc('org-ca-user-limit-error').should('have.text', t('en', 'admin.organizations.admins.userLimit.required'));
    cy.get('@save.all').should('have.length', 0);
  });

  for (const bad of ['-1', '10001', '1.5']) {
    it(`refuses "${bad}" with the range message and sends nothing`, () => {
      cy.intercept({ method: 'PUT', pathname: LIMIT_URL }, { body: admin() }).as('save');
      mountQuota();

      dc('org-ca-user-limit-input').clear().type(bad);
      dc('org-ca-user-limit-save').click();

      dc('org-ca-user-limit-error').should('have.text', t('en', 'admin.organizations.admins.userLimit.invalid'));
      cy.get('@save.all').should('have.length', 0);
    });
  }

  it('clears a shown error as soon as the field is edited again', () => {
    mountQuota();

    dc('org-ca-user-limit-input').clear();
    dc('org-ca-user-limit-save').click();
    dc('org-ca-user-limit-error').should('be.visible');
    dc('org-ca-user-limit-input').type('3');

    dc('org-ca-user-limit-error').should('not.exist');
  });

  it('has no editor for a soft-deleted company admin, but still shows its numbers', () => {
    mountQuota(admin({ deletedAt: '2026-11-20T10:00:00Z', userLimit: 5, usersCreated: 7 }));

    dc('org-ca-quota').should('have.text', t('en', 'admin.organizations.admins.userLimit.used', { used: 7, limit: 5 }));
    dc('org-ca-user-limit-form').should('not.exist');
    dc('org-ca-user-limit-input').should('not.exist');
    dc('org-ca-user-limit-save').should('not.exist');
    dc('org-ca-user-limit-below-used').should('not.exist');
  });

  it('shows "restore the account first" when the server says the company admin was deleted meanwhile (409 user-deleted)', () => {
    cy.intercept({ method: 'PUT', pathname: LIMIT_URL }, problemResponse(409, 'conflict', { code: 'user-deleted' })).as('save');
    mountQuota();

    dc('org-ca-user-limit-input').clear().type('9');
    dc('org-ca-user-limit-save').click();

    cy.wait('@save');
    dc('org-ca-user-limit-error').should('have.text', t('en', 'admin.organizations.admins.userLimit.deleted'));
    dc('org-ca-user-limit-saved-toast').should('not.exist');
  });

  it('shows another server refusal as an alert and does not toast', () => {
    cy.intercept({ method: 'PUT', pathname: LIMIT_URL }, problemResponse(403, 'forbidden')).as('save');
    mountQuota();

    dc('org-ca-user-limit-input').clear().type('9');
    dc('org-ca-user-limit-save').click();

    cy.wait('@save');
    dc('org-ca-user-limit-error').should('be.visible').and('have.attr', 'role', 'alert');
    dc('org-ca-user-limit-saved-toast').should('not.exist');
  });

  for (const lang of LANGS) {
    it(`labels the quota in ${lang}`, () => {
      mountQuota(admin({ userLimit: 2, usersCreated: 2 }), lang);

      dc('org-ca-quota').should('have.text', t(lang, 'admin.organizations.admins.userLimit.used', { used: 2, limit: 2 }));
      dc('org-ca-quota-full').should('have.text', t(lang, 'admin.organizations.admins.userLimit.full'));
      dc('org-ca-user-limit-save').should('have.text', t(lang, 'admin.organizations.admins.userLimit.save'));
    });
  }
});

describe('Company: the users page and the user limit', () => {
  const COMPANY = {
    organizationId: 'org-1',
    name: 'E2E Company',
    registryId: 'E2E-1',
    countryCode: null,
    memberCount: 3,
    companyAdminCount: 1,
    userLimit: 5,
    usersCreated: 2,
    canCreateUsers: true,
  };

  const LIST = {
    items: [
      {
        id: 'u-member',
        email: 'staff@example.com',
        displayName: 'Sam Staff',
        roleLevel: 'pro',
        isCompanyAdmin: false,
        isSelf: false,
        twoFactorEnabled: false,
        lockedOut: false,
        createdAt: '2026-11-01T10:00:00Z',
        deletedAt: null,
      },
    ],
    page: 1,
    pageSize: 25,
    totalCount: 1,
  };

  function mountUsers(company: Record<string, unknown> | null = COMPANY, lang: Lang = 'en') {
    cy.intercept({ method: 'GET', pathname: '/api/v1/company/users' }, { body: LIST }).as('list');
    if (company) cy.intercept({ method: 'GET', pathname: '/api/v1/company' }, { body: company }).as('company');
    return mountConnected(lang, createElement(CompanyUsersPage), {
      user: COMPANY_ADMIN_USER,
      route: { path: '/:lang/company/users', entry: `/${lang}/company/users` },
    });
  }

  it('shows "used of limit" and an enabled Create button while seats remain', () => {
    mountUsers({ ...COMPANY, userLimit: 5, usersCreated: 2, canCreateUsers: true });

    dc('company-user-quota').should('have.text', t('en', 'company.users.quota', { used: 2, limit: 5 }));
    dc('company-user-limit-reached').should('not.exist');
    dc('company-users-create').should('not.be.disabled');
  });

  it('disables Create and shows the banner when the server says no seat is left', () => {
    mountUsers({ ...COMPANY, userLimit: 2, usersCreated: 2, canCreateUsers: false });

    dc('company-user-quota').should('have.text', t('en', 'company.users.quota', { used: 2, limit: 2 }));
    dc('company-user-limit-reached').should('have.text', t('en', 'company.users.limitReached'));
    dc('company-users-create').should('be.disabled').and('have.attr', 'aria-describedby', 'company-user-limit-reached');
  });

  it('does not open the create dialog from a disabled button', () => {
    mountUsers({ ...COMPANY, userLimit: 2, usersCreated: 2, canCreateUsers: false });

    dc('company-users-create').should('be.disabled').click({ force: true });

    // The dialog element is always in the DOM; it is open only when the modal was shown.
    dc('company-users-create-dialog').should('not.have.attr', 'open');
  });

  it('treats a count over the limit like a full one (the server sends canCreateUsers false)', () => {
    mountUsers({ ...COMPANY, userLimit: 2, usersCreated: 3, canCreateUsers: false });

    dc('company-user-quota').should('have.text', t('en', 'company.users.quota', { used: 3, limit: 2 }));
    dc('company-users-create').should('be.disabled');
  });

  it('with a limit of 0 shows 0 of 0 and a disabled Create button', () => {
    mountUsers({ ...COMPANY, userLimit: 0, usersCreated: 0, canCreateUsers: false });

    dc('company-user-quota').should('have.text', t('en', 'company.users.quota', { used: 0, limit: 0 }));
    dc('company-user-limit-reached').should('be.visible');
    dc('company-users-create').should('be.disabled');
  });

  it('keeps the list visible when Create is disabled (members can still be managed)', () => {
    mountUsers({ ...COMPANY, canCreateUsers: false });

    dc('company-users-row').should('have.length', 1);
    dc('company-users-row-delete').should('exist');
  });

  it('refreshes the quota after a limit refusal, so the button disables and the banner appears', () => {
    // Later intercepts win: the first answer (once) says a seat is left, every later answer says the seats are gone.
    cy.intercept({ method: 'GET', pathname: '/api/v1/company' }, { body: { ...COMPANY, userLimit: 3, usersCreated: 3, canCreateUsers: false } }).as('full');
    cy.intercept({ method: 'GET', pathname: '/api/v1/company', times: 1 }, { body: { ...COMPANY, userLimit: 3, usersCreated: 2, canCreateUsers: true } }).as('open');
    cy.intercept(
      { method: 'POST', pathname: '/api/v1/company/users' },
      problemResponse(409, 'conflict', { code: 'company-user-limit-reached', limit: 3, used: 3 }),
    ).as('create');
    mountUsers(null);
    dc('company-user-quota').should('have.text', t('en', 'company.users.quota', { used: 2, limit: 3 }));
    dc('company-users-create').should('not.be.disabled').click();

    dc('company-users-create-email').type('late@example.com');
    dc('company-users-create-password').type('Member-Passw0rd-Long!');
    dc('company-users-create-submit').click();

    cy.wait('@create');
    dc('company-users-create-error').should('contain.text', t('en', 'company.errors.company-user-limit-reached', { limit: 3, used: 3 }));
    dc('company-user-quota').should('have.text', t('en', 'company.users.quota', { used: 3, limit: 3 }));
    dc('company-users-create').should('be.disabled');
    dc('company-user-limit-reached').should('exist');
  });

  for (const lang of LANGS) {
    it(`shows the quota and the banner in ${lang}`, () => {
      mountUsers({ ...COMPANY, userLimit: 2, usersCreated: 2, canCreateUsers: false }, lang);

      dc('company-user-quota').should('have.text', t(lang, 'company.users.quota', { used: 2, limit: 2 }));
      dc('company-user-limit-reached').should('have.text', t(lang, 'company.users.limitReached'));
    });
  }
});
