// features/admin, user forms: "Create user" and "Change role" with the Premium role. The expiry field shows for Pro and
// Premium only, the date is sent as the end of that day (UTC), a past date is refused before any request, a server 400 on
// proExpiresAt maps to the field, and the requested-plan hint names the period. Network stubbed; the SuperAdmin session is
// fake. Owner: qa-test.
import { createElement } from 'react';
import { CreateUserForm, ChangeRoleForm } from '../../src/features/admin/UserForms';
import { ADMIN_USER, adminRow, problemResponse, SUPER_ADMIN_USER } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

/** Sets a native date input the way a user does (value, then input and change events). */
function setDate(testId: string, value: string) {
  dc(testId).then(($input) => {
    const input = $input[0] as HTMLInputElement;
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')?.set?.call(input, value);
    input.dispatchEvent(new Event('input', { bubbles: true }));
    input.dispatchEvent(new Event('change', { bubbles: true }));
  });
}

function futureDate(years: number): string {
  const date = new Date();
  date.setFullYear(date.getFullYear() + years);
  return date.toISOString().slice(0, 10);
}

const CREATED = { id: 'u-created', email: 'new@example.com', roleLevel: 'premium', proExpiresAt: null, requestedPlan: 'none' };

function mountCreate() {
  return mountConnected('en', createElement(CreateUserForm, { onDone: cy.stub().as('done') }), { user: SUPER_ADMIN_USER });
}

function mountChange(user = adminRow({ id: 'u-7', email: 'pro@example.com', roleLevel: 'pro', proExpiresAt: '2027-05-01T00:00:00Z' })) {
  return mountConnected('en', createElement(ChangeRoleForm, { user, onDone: cy.stub().as('done') }), { user: SUPER_ADMIN_USER });
}

afterEach(() => {
  endSession();
});

describe('Admin: the Admin role is for the SuperAdmin only', () => {
  it('an Admin (not SuperAdmin) is offered User, Pro and Premium, and never Admin', () => {
    mountConnected('en', createElement(CreateUserForm, { onDone: cy.stub().as('done') }), { user: ADMIN_USER });

    dc('admin-users-create-role').find('option').should('have.length', 3);
    dc('admin-users-create-role').find('option[value="admin"]').should('not.exist');
    dc('admin-users-create-role').find('option[value="premium"]').should('exist');
  });
});

describe('Admin: Create user with the Premium role', () => {
  it('the role list offers User, Pro, Premium and Admin, and Premium carries an expiry field like Pro', () => {
    mountCreate();

    dc('admin-users-create-role').find('option').should('have.length', 4);
    dc('admin-users-create-role').find('option[value="premium"]').should('have.text', t('en', 'admin.users.role.premium'));
    dc('admin-users-create-expires').should('not.exist');

    dc('admin-users-create-role').select('premium');
    dc('admin-users-create-expires').should('be.visible').and('have.attr', 'type', 'date');

    dc('admin-users-create-role').select('user');
    dc('admin-users-create-expires').should('not.exist');
  });

  it('an admin account has no expiry field', () => {
    mountCreate();

    dc('admin-users-create-role').select('admin');
    dc('admin-users-create-expires').should('not.exist');
  });

  it('a Premium account with a chosen end date is created with that day as its expiry (end of day, UTC)', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/admin/users' }, { statusCode: 201, body: CREATED }).as('create');
    mountCreate();

    dc('admin-users-create-email').type('new@example.com');
    dc('admin-users-create-password').type('Managed-Correct-Password-9!');
    dc('admin-users-create-role').select('premium');
    setDate('admin-users-create-expires', '2027-03-01');
    dc('admin-users-create-submit').click();

    cy.wait('@create').its('request.body').should('deep.include', {
      email: 'new@example.com',
      role: 'premium',
      proExpiresAt: '2027-03-01T23:59:59.000Z',
    });
    dc('admin-users-created-toast').should('exist');
    cy.get('@done').should('have.been.calledOnce');
  });

  it('a Premium account without a date is created with no expiry', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/admin/users' }, { statusCode: 201, body: CREATED }).as('create');
    mountCreate();

    dc('admin-users-create-email').type('new@example.com');
    dc('admin-users-create-password').type('Managed-Correct-Password-9!');
    dc('admin-users-create-role').select('premium');
    dc('admin-users-create-submit').click();

    cy.wait('@create').its('request.body.proExpiresAt').should('be.null');
  });

  it('a weak password shows its unmet rules, and the submit shows the weak text with no request sent', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/admin/users' }, { statusCode: 201, body: CREATED }).as('create');
    mountCreate();

    dc('admin-users-create-email').type('new@example.com');
    dc('admin-users-create-password').type('password1');
    for (const [rule, met] of [['length', false], ['upper', false], ['lower', true], ['digit', true], ['symbol', false]] as const) {
      dc(`admin-users-create-password-rule-${rule}`).should('have.attr', 'data-met', String(met));
    }
    dc('admin-users-create-submit').click();

    cy.contains(t('en', 'admin.users.errors.passwordWeak')).should('be.visible');
    cy.get('@create.all').should('have.length', 0);
    cy.get('@done').should('not.have.been.called');
  });

  it('Generate fills a 16-character password that meets every rule, shows it, and the submit creates the user', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/admin/users' }, { statusCode: 201, body: CREATED }).as('create');
    mountCreate();

    dc('admin-users-create-email').type('new@example.com');
    dc('admin-users-create-password-generate').click();
    dc('admin-users-create-password').should('have.attr', 'type', 'text').invoke('val').should('have.length', 16).and('match', /^[^0O1lI]+$/);
    for (const rule of ['length', 'upper', 'lower', 'digit', 'symbol']) {
      dc(`admin-users-create-password-rule-${rule}`).should('have.attr', 'data-met', 'true');
    }
    dc('admin-users-create-submit').click();

    cy.wait('@create').its('request.body.password').should('have.length', 16);
    cy.get('@done').should('have.been.calledOnce');
  });

  it('a past end date is refused in the form, with no request sent', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/admin/users' }, { statusCode: 201, body: CREATED }).as('create');
    mountCreate();

    dc('admin-users-create-email').type('new@example.com');
    dc('admin-users-create-password').type('Managed-Correct-Password-9!');
    dc('admin-users-create-role').select('premium');
    setDate('admin-users-create-expires', '2001-01-01');
    dc('admin-users-create-submit').click();

    dc('admin-users-create-expires-error').should('contain.text', t('en', 'admin.users.errors.expiryPast'));
    cy.get('@create.all').should('have.length', 0);
    cy.get('@done').should('not.have.been.called');
  });

  it('a server 400 on proExpiresAt is shown on the expiry field', () => {
    cy.intercept(
      { method: 'POST', pathname: '/api/v1/admin/users' },
      problemResponse(400, 'validation', { errors: { proExpiresAt: ['Must be in the future.'] } }),
    ).as('create');
    mountCreate();

    dc('admin-users-create-email').type('new@example.com');
    dc('admin-users-create-password').type('Managed-Correct-Password-9!');
    dc('admin-users-create-role').select('premium');
    setDate('admin-users-create-expires', futureDate(1));
    dc('admin-users-create-submit').click();

    cy.wait('@create');
    dc('admin-users-create-expires-error').should('contain.text', t('en', 'admin.users.errors.expiryPast'));
  });
});

describe('Admin: Change role to Premium', () => {
  it('a Pro account shows its end date in the expiry field, and Premium keeps the field', () => {
    mountChange();

    dc('admin-users-role-select').should('have.value', 'pro');
    dc('admin-users-role-expires').should('have.value', '2027-05-01');

    dc('admin-users-role-select').select('premium');
    dc('admin-users-role-expires').should('be.visible').and('have.value', '2027-05-01');
  });

  it('changing to Premium sends premium with the chosen end date', () => {
    cy.intercept({ method: 'PUT', url: '**/api/v1/admin/users/u-7/role' }, { body: adminRow({ id: 'u-7', roleLevel: 'premium', proExpiresAt: '2027-09-30T23:59:59Z' }) }).as('role');
    mountChange();

    dc('admin-users-role-select').select('premium');
    setDate('admin-users-role-expires', '2027-09-30');
    dc('admin-users-role-submit').click();

    cy.wait('@role').its('request.body').should('deep.equal', { role: 'premium', proExpiresAt: '2027-09-30T23:59:59.000Z' });
    cy.get('@done').should('have.been.calledOnce');
  });

  it('changing a Premium account to User sends no expiry and hides the field', () => {
    cy.intercept({ method: 'PUT', url: '**/api/v1/admin/users/u-7/role' }, { body: adminRow({ id: 'u-7', roleLevel: 'user' }) }).as('role');
    mountChange(adminRow({ id: 'u-7', email: 'premium@example.com', roleLevel: 'premium', proExpiresAt: '2027-05-01T00:00:00Z' }));

    dc('admin-users-role-select').select('user');
    dc('admin-users-role-expires').should('not.exist');
    dc('admin-users-role-submit').click();

    cy.wait('@role').its('request.body').should('deep.equal', { role: 'user', proExpiresAt: null });
  });

  it('a pending Premium yearly request explains the default period in the hint', () => {
    mountChange(adminRow({ id: 'u-7', email: 'want@example.com', roleLevel: 'user', requestedPlan: 'premiumYearly', planRequestedAt: '2026-11-01T10:00:00Z' }));

    dc('admin-users-role-select').select('premium');
    // The hint is rendered beside the input, so look for its text on the page.
    cy.contains(t('en', 'admin.users.expiresDefault.premiumYearly')).should('be.visible');
  });

  it('a 403 from the server (not a SuperAdmin) shows the forbidden message', () => {
    cy.intercept({ method: 'PUT', url: '**/api/v1/admin/users/u-7/role' }, problemResponse(403, 'forbidden')).as('role');
    mountChange();

    dc('admin-users-role-submit').click();

    cy.wait('@role');
    dc('admin-users-role-error').should('contain.text', t('en', 'admin.errors.forbidden'));
  });
});

describe('Admin: change the role of a company user who is no Owner', () => {
  const member = () => adminRow({ id: 'u-7', email: 'staff@example.com', roleLevel: 'pro', organizationId: 'org-1', organizationName: 'E2E Company', isCompanyAdmin: false, proExpiresAt: '2027-05-01T00:00:00Z' });

  it('offers User, Pro and Premium (never Admin, also to a SuperAdmin) and no end date', () => {
    mountChange(member());

    dc('admin-users-role-select').find('option').then(($options) => {
      expect([...$options].map((option) => (option as HTMLOptionElement).value)).to.deep.equal(['user', 'pro', 'premium']);
    });
    dc('admin-users-role-expires').should('not.exist');
    dc('admin-users-role-select').select('premium');
    dc('admin-users-role-expires').should('not.exist');
  });

  for (const role of ['user', 'pro', 'premium']) {
    it(`${role}: sends proExpiresAt null`, () => {
      cy.intercept({ method: 'PUT', url: '**/api/v1/admin/users/u-7/role' }, { body: member() }).as('role');
      mountChange(member());

      dc('admin-users-role-select').select(role);
      dc('admin-users-role-submit').click();

      cy.wait('@role').its('request.body').should('deep.equal', { role, proExpiresAt: null });
    });
  }
});
