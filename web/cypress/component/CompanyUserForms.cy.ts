// features/company, the user forms of the company admin: "Create a user" (User, Pro or Premium, no end date, the first
// password), "Change plan" and the delete confirmation. The plan list never offers an admin role, nothing is sent for an
// invalid form, a server refusal (taken e-mail, weak password, deactivated company, deleted or protected member) is shown
// on the right field or in the form, and a success closes the form with a toast. Network stubbed; the session is a fake
// company admin. Owner: qa-test.
import { createElement } from 'react';
import {
  ChangeCompanyPlanForm,
  CreateCompanyUserForm,
  DeleteCompanyUserDialog,
} from '../../src/features/company/CompanyUserForms';
import { COMPANY_ADMIN_USER, problemResponse } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

const MEMBER = {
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
} as const;

function mountCreate(lang: Lang = 'en') {
  return mountConnected(lang, createElement(CreateCompanyUserForm, { onDone: cy.stub().as('done') }), { user: COMPANY_ADMIN_USER });
}

function mountPlan(user = MEMBER, lang: Lang = 'en') {
  return mountConnected(lang, createElement(ChangeCompanyPlanForm, { user, onDone: cy.stub().as('done') }), { user: COMPANY_ADMIN_USER });
}

function mountDelete(user: typeof MEMBER | null = MEMBER) {
  return mountConnected(
    'en',
    createElement(DeleteCompanyUserDialog, { user, onClose: cy.stub().as('close'), onDeleted: cy.stub().as('deleted') }),
    { user: COMPANY_ADMIN_USER },
  );
}

function fillCreate(email = 'new@example.com', password = 'Member-Passw0rd-Long!') {
  dc('company-users-create-email').type(email);
  dc('company-users-create-password').type(password);
}

afterEach(() => {
  endSession();
});

describe('Company: create a user', () => {
  it('offers User, Pro and Premium only, with no admin role and no end date', () => {
    mountCreate();

    dc('company-users-create-plan').find('option').should('have.length', 3);
    for (const plan of ['user', 'pro', 'premium']) {
      dc('company-users-create-plan').find(`option[value="${plan}"]`).should('have.text', t('en', `company.plan.${plan}`));
    }
    dc('company-users-create-plan').find('option[value="admin"]').should('not.exist');
    dc('company-users-create-plan').find('option[value="companyAdmin"]').should('not.exist');
    dc('company-users-create-expires').should('not.exist');
    dc('company-users-create-plan').should('have.value', 'user');
  });

  it('sends the e-mail (trimmed), the name, the chosen plan and the password, then closes with a toast', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/company/users' }, { statusCode: 201, body: { ...MEMBER, id: 'u-new' } }).as('create');
    mountCreate();

    dc('company-users-create-email').type('  new@example.com  ');
    dc('company-users-create-name').type('New Cook');
    dc('company-users-create-plan').select('premium');
    dc('company-users-create-password').type('Member-Passw0rd-Long!');
    dc('company-users-create-submit').click();

    cy.wait('@create').its('request.body').should('deep.equal', {
      email: 'new@example.com',
      displayName: 'New Cook',
      plan: 'premium',
      password: 'Member-Passw0rd-Long!',
    });
    dc('company-users-created-toast').should('contain.text', t('en', 'company.create.created'));
    cy.get('@done').should('have.been.calledOnce');
  });

  it('sends no display name when the field is left blank', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/company/users' }, { statusCode: 201, body: MEMBER }).as('create');
    mountCreate();

    fillCreate();
    dc('company-users-create-submit').click();

    cy.wait('@create').its('request.body').should('deep.include', { displayName: null, plan: 'user' });
  });

  it('refuses an invalid e-mail and an empty password in the form, with no request sent', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/company/users' }, { statusCode: 201, body: MEMBER }).as('create');
    mountCreate();

    dc('company-users-create-email').type('not-an-email');
    dc('company-users-create-submit').click();

    cy.contains(t('en', 'company.create.errors.emailInvalid')).should('be.visible');
    cy.contains(t('en', 'company.create.errors.passwordRequired')).should('be.visible');
    cy.get('@create.all').should('have.length', 0);
    cy.get('@done').should('not.have.been.called');
  });

  it('shows a taken e-mail on the e-mail field', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/company/users' }, problemResponse(409, 'conflict', { code: 'email-taken' })).as('create');
    mountCreate();

    fillCreate('taken@example.com');
    dc('company-users-create-submit').click();

    cy.wait('@create');
    cy.contains(t('en', 'company.errors.email-taken')).should('be.visible');
    cy.get('@done').should('not.have.been.called');
  });

  it('shows a weak password refused by the server on the password field and clears the field', () => {
    cy.intercept(
      { method: 'POST', pathname: '/api/v1/company/users' },
      problemResponse(400, 'validation', { errors: { password: ['too weak'] } }),
    ).as('create');
    mountCreate();

    fillCreate('new@example.com');
    dc('company-users-create-submit').click();

    cy.wait('@create');
    cy.contains(t('en', 'company.create.errors.passwordWeak')).should('be.visible');
    dc('company-users-create-password').should('have.value', '');
  });

  it('a weak password shows its unmet rules, and the submit shows the weak text with no request sent', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/company/users' }, { statusCode: 201, body: MEMBER }).as('create');
    mountCreate();

    fillCreate('new@example.com', 'password1');
    for (const [rule, met] of [['length', false], ['upper', false], ['lower', true], ['digit', true], ['symbol', false]] as const) {
      dc(`company-users-create-password-rule-${rule}`).should('have.attr', 'data-met', String(met));
    }
    dc('company-users-create-submit').click();

    cy.contains(t('en', 'company.create.errors.passwordWeak')).should('be.visible');
    cy.get('@create.all').should('have.length', 0);
    cy.get('@done').should('not.have.been.called');
  });

  it('Generate fills a 16-character password that meets every rule, shows it, and the submit creates the user', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/company/users' }, { statusCode: 201, body: MEMBER }).as('create');
    mountCreate();

    dc('company-users-create-email').type('new@example.com');
    dc('company-users-create-password-generate').click();
    dc('company-users-create-password').should('have.attr', 'type', 'text').invoke('val').should('have.length', 16).and('match', /^[^0O1lI]+$/);
    for (const rule of ['length', 'upper', 'lower', 'digit', 'symbol']) {
      dc(`company-users-create-password-rule-${rule}`).should('have.attr', 'data-met', 'true');
    }
    dc('company-users-create-submit').click();

    cy.wait('@create').its('request.body.password').should('have.length', 16);
    cy.get('@done').should('have.been.calledOnce');
  });

  it('shows a deactivated company in the form', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/company/users' }, problemResponse(403, 'forbidden', { code: 'company-inactive' })).as('create');
    mountCreate();

    fillCreate();
    dc('company-users-create-submit').click();

    cy.wait('@create');
    dc('company-users-create-error').should('contain.text', t('en', 'company.errors.company-inactive'));
  });

  it('shows the user limit refusal in the form with the numbers from the server, keeps the e-mail, clears the password', () => {
    cy.intercept(
      { method: 'POST', pathname: '/api/v1/company/users' },
      problemResponse(409, 'conflict', { code: 'company-user-limit-reached', limit: 5, used: 5 }),
    ).as('create');
    mountCreate();

    fillCreate('late@example.com');
    dc('company-users-create-submit').click();

    cy.wait('@create');
    dc('company-users-create-error').should('contain.text', t('en', 'company.errors.company-user-limit-reached', { limit: 5, used: 5 }));
    dc('company-users-create-email').should('have.value', 'late@example.com');
    dc('company-users-create-password').should('have.value', '');
    cy.get('@done').should('not.have.been.called');
  });

  for (const lang of LANGS) {
    it(`shows the user limit refusal in ${lang}`, () => {
      cy.intercept(
        { method: 'POST', pathname: '/api/v1/company/users' },
        problemResponse(409, 'conflict', { code: 'company-user-limit-reached', limit: 3, used: 4 }),
      ).as('create');
      mountCreate(lang);

      fillCreate();
      dc('company-users-create-submit').click();

      cy.wait('@create');
      dc('company-users-create-error').should('contain.text', t(lang, 'company.errors.company-user-limit-reached', { limit: 3, used: 4 }));
    });
  }

  for (const lang of LANGS) {
    it(`labels the form in ${lang}`, () => {
      mountCreate(lang);

      dc('company-users-create-form').should('contain.text', t(lang, 'company.create.email'));
      dc('company-users-create-submit').should('have.text', t(lang, 'company.create.submit'));
    });
  }
});

describe('Company: change a member plan', () => {
  it('starts on the current plan and offers User, Pro and Premium', () => {
    mountPlan();

    dc('company-users-plan-select').should('have.value', 'pro');
    dc('company-users-plan-select').find('option').should('have.length', 3);
  });

  it('sends the new plan with no end date, then closes with a toast', () => {
    cy.intercept({ method: 'PUT', pathname: '/api/v1/company/users/u-member/plan' }, { body: { ...MEMBER, roleLevel: 'premium' } }).as('change');
    mountPlan();

    dc('company-users-plan-select').select('premium');
    dc('company-users-plan-submit').click();

    cy.wait('@change').its('request.body').should('deep.equal', { plan: 'premium' });
    dc('company-users-plan-toast').should('contain.text', t('en', 'company.changePlan.done'));
    cy.get('@done').should('have.been.calledOnce');
  });

  it('shows a member that was deleted meanwhile, and one that may not be managed', () => {
    cy.intercept({ method: 'PUT', pathname: '/api/v1/company/users/u-member/plan' }, problemResponse(409, 'conflict', { code: 'user-deleted' })).as('deleted');
    mountPlan();
    dc('company-users-plan-select').select('user');
    dc('company-users-plan-submit').click();
    cy.wait('@deleted');
    dc('company-users-plan-error').should('contain.text', t('en', 'company.errors.user-deleted'));
    cy.get('@done').should('not.have.been.called');
  });

  it('shows a protected account (another company admin)', () => {
    cy.intercept({ method: 'PUT', pathname: '/api/v1/company/users/u-member/plan' }, problemResponse(403, 'forbidden', { code: 'user-not-manageable' })).as('refused');
    mountPlan();
    dc('company-users-plan-select').select('premium');
    dc('company-users-plan-submit').click();
    cy.wait('@refused');
    dc('company-users-plan-error').should('contain.text', t('en', 'company.errors.user-not-manageable'));
  });
});

describe('Company: delete a member', () => {
  it('stays closed without a member', () => {
    mountDelete(null);

    dc('company-users-delete-dialog').should('not.exist');
  });

  it('names the member, and Cancel sends nothing', () => {
    cy.intercept({ method: 'DELETE', pathname: '/api/v1/company/users/u-member' }, { statusCode: 204 }).as('delete');
    mountDelete();

    dc('company-users-delete-dialog').should('contain.text', 'Sam Staff');
    dc('company-users-delete-cancel').click();

    cy.get('@close').should('have.been.calledOnce');
    cy.get('@delete.all').should('have.length', 0);
  });

  it('deletes, closes, toasts and tells the page', () => {
    cy.intercept({ method: 'DELETE', pathname: '/api/v1/company/users/u-member' }, { statusCode: 204 }).as('delete');
    mountDelete();

    dc('company-users-delete-confirm').click();

    cy.wait('@delete');
    dc('company-users-delete-toast').should('contain.text', t('en', 'company.delete.done'));
    cy.get('@close').should('have.been.calledOnce');
    cy.get('@deleted').should('have.been.calledOnce');
  });

  it('shows why a member cannot be deleted and keeps the dialog open', () => {
    cy.intercept({ method: 'DELETE', pathname: '/api/v1/company/users/u-member' }, problemResponse(403, 'forbidden', { code: 'cannot-manage-self' })).as('delete');
    mountDelete();

    dc('company-users-delete-confirm').click();

    cy.wait('@delete');
    dc('company-users-delete-error').should('contain.text', t('en', 'company.errors.cannot-manage-self'));
    cy.get('@deleted').should('not.have.been.called');
  });
});
