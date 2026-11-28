// The company admin's user limit, end to end (real app, API and seeded database; the user runs the suite).
//   1. The SuperAdmin creates an organization and a company admin with a limit of 2 (the limit is required).
//   2. The company admin signs in, sees "0 of 2", creates two users, and then the Create button is disabled with the banner;
//      the API itself also refuses a third (409 company-user-limit-reached with limit and used).
//   3. The SuperAdmin sees the admin "Full" and raises the limit to 3.
//   4. The company admin can create one more, and is full again. Deleting a member frees a seat.
// The spec creates its own organization and accounts with unique names per run (the seeded company admin has 25 seats and is
// not used). The seed is the contract (web/cypress/support/e2eData.ts). Owner: qa-test.
import { apiLogin, signInAsAdminThroughForm, signInThroughForm } from '../support/auth';
import { E2E_SUPER_ADMIN } from '../support/e2eData';
import { t } from '../support/i18n';

const RUN = Date.now();
const ORG = { name: `Limit Co ${RUN}`, registryId: `LIMIT-${RUN}` };
const ADMIN = { email: `ca-limit-${RUN}@spec.fridgefork.test`, password: 'Spec-Company-Passw0rd!' };
const MEMBERS = [1, 2, 3].map((n) => ({ email: `staff-limit-${n}-${RUN}@spec.fridgefork.test`, password: 'Spec-Member-Passw0rd!' }));
const LIMIT = 2;

let orgPath = '';

/** Accepts the legal documents the blocking dialog asks for (an account an admin created has accepted none yet). */
function acceptLegalDocuments(): void {
  cy.intercept('POST', '/api/v1/me/legal-acceptance').as('acceptLegal');
  cy.dataCy('legal-reaccept-dialog').should('be.visible');
  for (const slug of ['terms', 'conduct', 'content-licence', 'privacy']) {
    cy.dataCy('legal-reaccept-check-' + slug + '-label').click();
    cy.dataCy('legal-reaccept-check-' + slug).should('be.checked');
  }
  cy.dataCy('legal-reaccept-accept').should('not.be.disabled').click();
  cy.wait('@acceptLegal').its('response.statusCode').should('eq', 204);
  cy.dataCy('legal-reaccept-dialog').should('not.exist');
}

function quotaText(used: number, limit: number): string {
  return t('en', 'company.users.quota', { used, limit });
}

/** Creates a member in the open Company → Users page. */
function createMember(member: { email: string; password: string }): void {
  cy.dataCy('company-users-create').should('not.be.disabled').click();
  cy.dataCy('company-users-create-dialog').should('be.visible');
  cy.dataCy('company-users-create-email').type(member.email);
  cy.dataCy('company-users-create-password').type(member.password);
  cy.dataCy('company-users-create-submit').click();
  cy.dataCy('company-users-created-toast').should('be.visible');
  // The dialog element stays in the DOM; closed, it is not visible.
  cy.dataCy('company-users-create-dialog').should('not.be.visible');
}

describe('CompanyAdmin: the user limit', { testIsolation: false, retries: 0 }, () => {
  before(() => {
    cy.clearCookies();
  });

  it('the SuperAdmin creates a company admin with a limit of 2', () => {
    signInAsAdminThroughForm('en', E2E_SUPER_ADMIN);
    cy.visit('/en/admin/organizations');
    cy.dataCy('admin-org-create').click();
    cy.dataCy('admin-org-name').type(ORG.name);
    cy.dataCy('admin-org-registry-id').type(ORG.registryId);
    cy.dataCy('admin-org-submit').click();
    cy.dataCy('admin-org-detail').should('be.visible');
    cy.location('pathname').then((path) => {
      orgPath = path;
    });

    cy.dataCy('admin-org-admin-add').click();
    cy.dataCy('admin-org-admin-email').type(ADMIN.email);
    cy.dataCy('admin-org-admin-password').type(ADMIN.password);
    cy.dataCy('org-company-admin-user-limit').type(String(LIMIT));
    cy.dataCy('admin-org-admin-submit').click();

    cy.dataCy('admin-org-admins-row-email').should('have.text', ADMIN.email);
    cy.dataCy('org-ca-quota').should('have.text', t('en', 'admin.organizations.admins.userLimit.used', { used: 0, limit: LIMIT }));
    cy.dataCy('org-ca-quota-full').should('not.exist');
  });

  it('the company admin sees "0 of 2" and creates two users', () => {
    signInThroughForm('en', ADMIN);
    acceptLegalDocuments();
    cy.visit('/en/company/users');
    cy.dataCy('company-user-quota').should('have.text', quotaText(0, LIMIT));
    cy.dataCy('company-user-limit-reached').should('not.exist');

    createMember(MEMBERS[0]!);
    cy.dataCy('company-user-quota').should('have.text', quotaText(1, LIMIT));
    createMember(MEMBERS[1]!);
    cy.dataCy('company-user-quota').should('have.text', quotaText(2, LIMIT));
  });

  it('then Create is disabled with the banner, and the API refuses a third user with the numbers', () => {
    cy.dataCy('company-users-create').should('be.disabled');
    cy.dataCy('company-user-limit-reached').should('have.text', t('en', 'company.users.limitReached'));

    apiLogin(ADMIN).then((token) => {
      cy.request({
        method: 'POST',
        url: '/api/v1/company/users',
        headers: { Authorization: `Bearer ${token}` },
        body: { email: MEMBERS[2]!.email, displayName: null, plan: 'user', password: MEMBERS[2]!.password },
        failOnStatusCode: false,
      }).then((response) => {
        expect(response.status).to.equal(409);
        expect(response.body).to.include({ code: 'company-user-limit-reached', limit: LIMIT, used: LIMIT });
      });
    });
  });

  it('the SuperAdmin sees the company admin full, and raises the limit to 3', () => {
    signInAsAdminThroughForm('en', E2E_SUPER_ADMIN);
    cy.visit(orgPath);
    cy.dataCy('org-ca-quota').should('have.text', t('en', 'admin.organizations.admins.userLimit.used', { used: LIMIT, limit: LIMIT }));
    cy.dataCy('org-ca-quota-full').should('be.visible');

    cy.dataCy('org-ca-user-limit-input').clear().type('3');
    cy.dataCy('org-ca-user-limit-save').click();

    cy.dataCy('org-ca-user-limit-saved-toast').should('be.visible');
    cy.dataCy('org-ca-quota').should('have.text', t('en', 'admin.organizations.admins.userLimit.used', { used: LIMIT, limit: 3 }));
    cy.dataCy('org-ca-quota-full').should('not.exist');
  });

  it('the company admin can create one more, and is full again', () => {
    signInThroughForm('en', ADMIN);
    cy.visit('/en/company/users');
    cy.dataCy('company-user-quota').should('have.text', quotaText(2, 3));
    cy.dataCy('company-users-create').should('not.be.disabled');

    createMember(MEMBERS[2]!);

    cy.dataCy('company-user-quota').should('have.text', quotaText(3, 3));
    cy.dataCy('company-users-create').should('be.disabled');
    cy.dataCy('company-user-limit-reached').should('be.visible');
  });

  it('deleting a member frees a seat', () => {
    cy.contains('[data-cy="company-users-row"]', MEMBERS[0]!.email).find('[data-cy="company-users-row-delete"]').click();
    cy.dataCy('company-users-delete-confirm').click();
    cy.dataCy('company-users-delete-toast').should('be.visible');

    cy.dataCy('company-user-quota').should('have.text', quotaText(2, 3));
    cy.dataCy('company-users-create').should('not.be.disabled');
    cy.dataCy('company-user-limit-reached').should('not.exist');
    // Leave no session behind, so the next spec starts clean.
    cy.clearCookies();
  });
});
