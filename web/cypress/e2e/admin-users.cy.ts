// Admin → Users (plan rights rework). An Admin manages accounts below Admin (lists, creates User, Pro or Premium accounts,
// changes their plans, soft-deletes them). A SuperAdmin also gives Admin, restores a soft-deleted account and erases it
// for good (only after typing the e-mail). The status filter shows active accounts (the default), deleted ones or all.
// Not run in this change: the user runs E2E. The erase test creates its own account, so the seeded accounts stay put.
import { signInAsAdminThroughForm } from '../support/auth';
import { E2E_ADMIN, E2E_SUPER_ADMIN } from '../support/e2eData';

const NEW_PASSWORD = 'Managed-Correct-Password-9!';

function enterSuperAdminCredentials() {
  cy.dataCy('auth-login-email').type(E2E_SUPER_ADMIN.email);
  cy.dataCy('auth-login-password').type(E2E_SUPER_ADMIN.password);
  cy.dataCy('auth-login-submit').click();
  cy.dataCy('auth-code-step').should('be.visible');
  cy.task<string>('totp', E2E_SUPER_ADMIN.totpKey).then((code) => {
    cy.dataCy('auth-code-code').type(code);
  });
  cy.dataCy('auth-code-submit').click();
}

/** A new account of the given role, made through the create dialog; the e-mail is unique per run. */
function createAccount(email: string, role: 'User' | 'Pro' | 'Premium') {
  cy.dataCy('admin-users-create').click();
  cy.dataCy('admin-users-create-dialog').should('be.visible');
  cy.dataCy('admin-users-create-email').type(email);
  cy.dataCy('admin-users-create-password').type(NEW_PASSWORD);
  cy.dataCy('admin-users-create-role').select(role);
  cy.dataCy('admin-users-create-submit').click();
  // The dialog element stays in the DOM once closed (the Modal keeps its <dialog>), so the check is that it is not shown.
  cy.dataCy('admin-users-create-dialog').should('not.be.visible');
}

function findByEmail(email: string) {
  cy.dataCy('admin-users-filter-search').clear().type(email);
  cy.dataCy('admin-users-row-email').should('have.text', email);
}

describe('Admin user management (SuperAdmin)', { testIsolation: false, retries: 0 }, () => {
  before(() => {
    cy.visit('/en/admin/users');
    cy.location('pathname').should('eq', '/en/login');
    enterSuperAdminCredentials();
    cy.location('pathname').should('eq', '/en/admin/users');
    cy.dataCy('admin-users').should('be.visible');
  });

  it('shows the Users item in the admin sub-nav', () => {
    cy.dataCy('admin-nav-users').should('be.visible');
  });

  it('lists users and filters by e-mail', () => {
    cy.dataCy('admin-users-list').should('be.visible');
    cy.dataCy('admin-users-row').should('have.length.greaterThan', 0);
    // "admin@e2e…" is a substring of "superadmin@e2e…", so the Admin filter finds both accounts.
    cy.dataCy('admin-users-filter-search').clear().type(E2E_ADMIN.email);
    cy.dataCy('admin-users-row').should('have.length', 2);
    cy.dataCy('admin-users-row-email').then(($emails) => {
      expect($emails.toArray().map((el) => el.textContent)).to.have.members([E2E_ADMIN.email, E2E_SUPER_ADMIN.email]);
    });
    cy.dataCy('admin-users-filter-search').clear().type(E2E_SUPER_ADMIN.email);
    cy.dataCy('admin-users-row').should('have.length', 1);
    cy.dataCy('admin-users-row-email').should('have.text', E2E_SUPER_ADMIN.email);
  });

  it('the status filter defaults to active and writes ?status= for deleted and all', () => {
    cy.dataCy('admin-users-filter-search').clear();
    cy.dataCy('admin-users-filter-status').select('deleted');
    cy.location('search').should('contain', 'status=deleted');
    cy.dataCy('admin-users-row-deleted').should('not.exist');
    cy.dataCy('admin-users-filter-status').select('all');
    cy.location('search').should('contain', 'status=all');
    cy.dataCy('admin-users-filter-status').select('active');
    cy.location('search').should('not.contain', 'status=');
  });

  it('opens the create-user form and reveals Pro expiry only for the Pro role', () => {
    cy.dataCy('admin-users-create').click();
    cy.dataCy('admin-users-create-dialog').should('be.visible');
    cy.dataCy('admin-users-create-expires').should('not.exist');
    cy.dataCy('admin-users-create-role').select('Pro');
    cy.dataCy('admin-users-create-expires').should('be.visible');
    cy.dataCy('admin-users-create-role').select('User');
    cy.dataCy('admin-users-create-expires').should('not.exist');
  });

  it('submitting an empty create-user form → shows client validation and makes no request', () => {
    cy.intercept('POST', '/api/v1/admin/users').as('createUser');
    cy.dataCy('admin-users-create-submit').click();
    cy.dataCy('admin-users-create-email').should('have.attr', 'aria-invalid', 'true');
    cy.dataCy('admin-users-create-password').should('have.attr', 'aria-invalid', 'true');
    cy.get('@createUser.all').should('have.length', 0);
    // This describe shares one session (testIsolation: false): close the form so the next test can open it again.
    cy.dataCy('admin-users-create-dialog').find('[data-cy="admin-users-create-cancel"]').click();
  });

  it('the role choices include Admin for the SuperAdmin', () => {
    cy.dataCy('admin-users-create').click();
    cy.dataCy('admin-users-create-role').find('option[value="admin"]').should('exist');
    cy.dataCy('admin-users-create-dialog').find('[data-cy="admin-users-create-cancel"]').click();
  });

  it('delete, restore and erase an account: the e-mail must be typed to erase', () => {
    const email = `e2e-erase-${Date.now()}@e2e.test`;
    createAccount(email, 'User');
    findByEmail(email);

    // The default filter is Active: a deleted account leaves that list, so the deleted view is where it is checked.
    cy.dataCy('admin-users-row-delete').click();
    cy.dataCy('admin-users-delete-dialog').should('be.visible');
    cy.dataCy('admin-users-delete-confirm').click();
    cy.dataCy('admin-users-delete-dialog').should('not.be.visible');

    cy.dataCy('admin-users-filter-status').select('deleted');
    findByEmail(email);
    cy.dataCy('admin-users-row-deleted').should('exist');
    cy.dataCy('admin-users-row-restore').click();
    cy.dataCy('admin-users-restore-confirm').click();
    cy.dataCy('admin-users-row-deleted').should('not.exist');

    cy.dataCy('admin-users-filter-status').select('active');
    findByEmail(email);
    cy.dataCy('admin-users-row-delete').click();
    cy.dataCy('admin-users-delete-confirm').click();
    cy.dataCy('admin-users-delete-dialog').should('not.be.visible');

    cy.dataCy('admin-users-filter-status').select('deleted');
    findByEmail(email);
    cy.dataCy('admin-users-row-deleted').should('exist');

    cy.dataCy('admin-users-row-erase').click();
    cy.dataCy('admin-users-erase-dialog').should('be.visible');
    cy.dataCy('admin-users-erase-confirm').should('be.disabled');
    cy.dataCy('admin-users-erase-confirm-input').type('not-the-address');
    cy.dataCy('admin-users-erase-confirm').should('be.disabled');
    cy.dataCy('admin-users-erase-confirm-input').clear().type(email);
    cy.dataCy('admin-users-erase-confirm').should('be.enabled').click();

    cy.dataCy('admin-users-filter-status').select('all');
    cy.dataCy('admin-users-filter-search').clear().type(email);
    cy.dataCy('admin-users-row').should('not.exist');
  });
});

describe('Admin user management (plain Admin)', { retries: 0 }, () => {
  it('sees the Users item and the list, but not restore or erase', () => {
    signInAsAdminThroughForm('en');
    cy.visit('/en/admin/users');
    cy.dataCy('admin-nav-users').should('be.visible');
    cy.dataCy('admin-users-list').should('be.visible');
    cy.dataCy('admin-users-row-restore').should('not.exist');
    cy.dataCy('admin-users-row-erase').should('not.exist');
    cy.dataCy('admin-users-forbidden').should('not.exist');
  });

  it('the role choices leave out Admin (only the SuperAdmin gives it)', () => {
    signInAsAdminThroughForm('en');
    cy.visit('/en/admin/users');
    cy.dataCy('admin-users-create').click();
    cy.dataCy('admin-users-create-role').find('option[value="admin"]').should('not.exist');
    cy.dataCy('admin-users-create-role').find('option[value="premium"]').should('exist');
  });
});
