// features/admin/organizations, the two SuperAdmin forms: "Create or edit an organization" (name, official registry ID,
// optional country) and "Add a company admin" (e-mail, name, first password). Required fields are checked before any
// request; the registry id is sent as typed (the server normalizes it) and a taken one (409 registry-id-taken) shows on its
// field; a taken e-mail, a weak password and the other server refusals show where they belong; a success toasts and closes.
// Network stubbed; the session is a fake SuperAdmin. Owner: qa-test.
import { createElement } from 'react';
import { CompanyAdminForm } from '../../src/features/admin/organizations/CompanyAdminForm';
import { OrganizationForm } from '../../src/features/admin/organizations/OrganizationForm';
import type { OrganizationDetailDto } from '../../src/api/generated/model/organizationDetailDto';
import { problemResponse, SUPER_ADMIN_USER } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountDetail, shot } from '../support/organizationFixtures';
import { endSession, mountConnected } from '../support/mountConnected';

const ORG: OrganizationDetailDto = {
  id: 'org-1',
  name: 'Shterev TD',
  registryId: '2757634-1',
  normalizedRegistryId: '27576341',
  countryCode: 'FI',
  createdAt: '2026-11-01T10:00:00Z',
  updatedAt: '2026-11-01T10:00:00Z',
  deactivatedAt: null,
  isActive: true,
  memberCount: 3,
  deletedMemberCount: 0,
  companyAdmins: [],
};

function mountOrg(organization?: OrganizationDetailDto, lang: Lang = 'en') {
  return mountConnected(
    lang,
    createElement(OrganizationForm, { ...(organization ? { organization } : {}), onDone: cy.stub().as('done'), onCancel: cy.stub().as('cancel') }),
    { user: SUPER_ADMIN_USER },
  );
}

function mountAdmin(lang: Lang = 'en') {
  return mountConnected(lang, createElement(CompanyAdminForm, { organizationId: 'org-1', onDone: cy.stub().as('done') }), { user: SUPER_ADMIN_USER });
}

afterEach(() => {
  endSession();
});

describe('Admin: create an organization', () => {
  it('starts empty, with an optional country whose first option is "no country"', () => {
    mountOrg();

    dc('admin-org-name').should('have.value', '');
    dc('admin-org-registry-id').should('have.value', '');
    dc('admin-org-country').should('have.value', '');
    dc('admin-org-country').find('option').first().should('have.text', t('en', 'admin.organizations.noCountry')).and('not.be.disabled');
  });

  it('refuses an empty name and an empty registry ID before any request', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/admin/organizations' }, { statusCode: 201, body: ORG }).as('create');
    mountOrg();

    dc('admin-org-submit').click();

    cy.contains(t('en', 'admin.organizations.errors.nameRequired')).should('be.visible');
    cy.contains(t('en', 'admin.organizations.errors.registryRequired')).should('be.visible');
    cy.get('@create.all').should('have.length', 0);
  });

  it('sends the trimmed name, the registry ID as typed and no country, then toasts and closes', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/admin/organizations' }, { statusCode: 201, body: ORG }).as('create');
    mountOrg();

    dc('admin-org-name').type('  Shterev TD ');
    dc('admin-org-registry-id').type(' 2757634-1 ');
    dc('admin-org-submit').click();

    cy.wait('@create').its('request.body').should('deep.equal', { name: 'Shterev TD', registryId: '2757634-1', countryCode: null, vatNumber: null });
    dc('admin-org-saved-toast').should('contain.text', t('en', 'admin.organizations.created'));
    cy.get('@done').should('have.been.calledOnce');
  });

  it('sends the chosen country', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/admin/organizations' }, { statusCode: 201, body: ORG }).as('create');
    mountOrg();

    dc('admin-org-name').type('Bistro');
    dc('admin-org-registry-id').type('BG123456789');
    dc('admin-org-country').select('FI');
    dc('admin-org-submit').click();

    cy.wait('@create').its('request.body.countryCode').should('equal', 'FI');
  });

  it('shows a taken registry ID on the registry field (409 registry-id-taken)', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/admin/organizations' }, problemResponse(409, 'conflict', { code: 'registry-id-taken' })).as('create');
    mountOrg();

    dc('admin-org-name').type('Copycat');
    dc('admin-org-registry-id').type('27576341');
    dc('admin-org-submit').click();

    cy.wait('@create');
    cy.contains(t('en', 'admin.organizations.errors.registry-id-taken')).should('be.visible');
    cy.get('@done').should('not.have.been.called');
  });

  it('maps a 400 on the registry ID and on the name to their fields', () => {
    cy.intercept(
      { method: 'POST', pathname: '/api/v1/admin/organizations' },
      problemResponse(400, 'validation', { errors: { registryId: ['x'], name: ['y'] } }),
    ).as('create');
    mountOrg();

    dc('admin-org-name').type('Bistro');
    dc('admin-org-registry-id').type('- . -');
    dc('admin-org-submit').click();

    cy.wait('@create');
    cy.contains(t('en', 'admin.organizations.errors.registryInvalid')).should('be.visible');
    cy.contains(t('en', 'admin.organizations.errors.nameInvalid')).should('be.visible');
  });

  it('shows another server refusal in the form', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/admin/organizations' }, problemResponse(500, 'server-error')).as('create');
    mountOrg();

    dc('admin-org-name').type('Bistro');
    dc('admin-org-registry-id').type('B-1');
    dc('admin-org-submit').click();

    cy.wait('@create');
    dc('admin-org-error').should('be.visible');
  });

  it('Cancel calls onCancel and sends nothing', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/admin/organizations' }, { statusCode: 201, body: ORG }).as('create');
    mountOrg();

    dc('admin-org-cancel').click();

    cy.get('@cancel').should('have.been.calledOnce');
    cy.get('@create.all').should('have.length', 0);
  });
});

describe('Admin: edit an organization', () => {
  it('starts with the saved values', () => {
    mountOrg(ORG);

    dc('admin-org-name').should('have.value', 'Shterev TD');
    dc('admin-org-registry-id').should('have.value', '2757634-1');
    dc('admin-org-country').should('have.value', 'FI');
  });

  it('saves with a PUT to the organization, then toasts "saved"', () => {
    cy.intercept({ method: 'PUT', pathname: '/api/v1/admin/organizations/org-1' }, { body: { ...ORG, name: 'Shterev TD Oy' } }).as('update');
    mountOrg(ORG);

    dc('admin-org-name').clear().type('Shterev TD Oy');
    dc('admin-org-country').select('');
    dc('admin-org-submit').click();

    cy.wait('@update').its('request.body').should('deep.equal', { name: 'Shterev TD Oy', registryId: '2757634-1', countryCode: null, vatNumber: null });
    dc('admin-org-saved-toast').should('contain.text', t('en', 'admin.organizations.updated'));
    cy.get('@done').should('have.been.calledOnce');
  });

  it("shows another company's registry ID as taken", () => {
    cy.intercept({ method: 'PUT', pathname: '/api/v1/admin/organizations/org-1' }, problemResponse(409, 'conflict', { code: 'registry-id-taken' })).as('update');
    mountOrg(ORG);

    dc('admin-org-registry-id').clear().type('BBB-2');
    dc('admin-org-submit').click();

    cy.wait('@update');
    cy.contains(t('en', 'admin.organizations.errors.registry-id-taken')).should('be.visible');
  });
});

describe('Admin: add a company admin', () => {
  function fill(email = 'boss@example.com', password = 'Company-Passw0rd-Long!', userLimit = '5') {
    dc('admin-org-admin-email').type(email);
    dc('admin-org-admin-password').type(password);
    if (userLimit !== '') dc('org-company-admin-user-limit').type(userLimit);
  }

  it('refuses an invalid e-mail, an empty password and an empty user limit before any request', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/admin/organizations/org-1/company-admins' }, { statusCode: 201, body: { id: 'u-1', email: 'x@example.com' } }).as('create');
    mountAdmin();

    dc('admin-org-admin-email').type('nope');
    dc('admin-org-admin-submit').click();

    cy.contains(t('en', 'admin.users.errors.emailInvalid')).should('be.visible');
    cy.contains(t('en', 'admin.users.errors.passwordRequired')).should('be.visible');
    dc('org-company-admin-user-limit-error').should('have.text', t('en', 'admin.organizations.admins.userLimit.required'));
    cy.get('@create.all').should('have.length', 0);
  });

  it('starts with an empty user limit field (no silent default) and the hint under it', () => {
    mountAdmin();

    dc('org-company-admin-user-limit').should('have.value', '');
    dc('admin-org-admin-form').should('contain.text', t('en', 'admin.organizations.admins.userLimit.hint'));
  });

  for (const bad of ['-1', '10001', '99999', '1.5']) {
    it(`refuses the user limit "${bad}" with the range message and sends nothing`, () => {
      cy.intercept({ method: 'POST', pathname: '/api/v1/admin/organizations/org-1/company-admins' }, { statusCode: 201, body: { id: 'u-1', email: 'x@example.com' } }).as('create');
      mountAdmin();

      fill('boss@example.com', 'Company-Passw0rd-Long!', bad);
      dc('admin-org-admin-submit').click();

      dc('org-company-admin-user-limit-error').should('have.text', t('en', 'admin.organizations.admins.userLimit.invalid'));
      cy.get('@create.all').should('have.length', 0);
    });
  }

  for (const [typed, sent] of [
    ['0', 0],
    ['10000', 10000],
    ['  7 ', 7],
  ] as const) {
    it(`sends the user limit "${typed}" as the number ${sent}`, () => {
      cy.intercept({ method: 'POST', pathname: '/api/v1/admin/organizations/org-1/company-admins' }, { statusCode: 201, body: { id: 'u-1', email: 'boss@example.com' } }).as('create');
      mountAdmin();

      fill('boss@example.com', 'Company-Passw0rd-Long!', typed);
      dc('admin-org-admin-submit').click();

      cy.wait('@create').its('request.body.userLimit').should('equal', sent);
    });
  }

  it('maps a server 400 on userLimit to the range message on the field', () => {
    cy.intercept(
      { method: 'POST', pathname: '/api/v1/admin/organizations/org-1/company-admins' },
      problemResponse(400, 'validation', { errors: { userLimit: ['out of range'] } }),
    ).as('create');
    mountAdmin();

    fill();
    dc('admin-org-admin-submit').click();

    cy.wait('@create');
    dc('org-company-admin-user-limit-error').should('have.text', t('en', 'admin.organizations.admins.userLimit.invalid'));
    cy.get('@done').should('not.have.been.called');
  });

  it('creates the company admin in this organization (id from the page, never typed), toasts and closes', () => {
    cy.intercept(
      { method: 'POST', pathname: '/api/v1/admin/organizations/org-1/company-admins' },
      { statusCode: 201, body: { id: 'u-1', email: 'boss@example.com', roleLevel: 'premium', isCompanyAdmin: true } },
    ).as('create');
    mountAdmin();

    dc('admin-org-admin-name').type('The Boss');
    fill('  boss@example.com ');
    dc('admin-org-admin-submit').click();

    cy.wait('@create')
      .its('request.body')
      .should('deep.equal', { email: 'boss@example.com', displayName: 'The Boss', password: 'Company-Passw0rd-Long!', userLimit: 5 });
    dc('admin-org-admin-created-toast').should('contain.text', 'boss@example.com');
    cy.get('@done').should('have.been.calledOnce');
  });

  it('sends no display name when it is blank', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/admin/organizations/org-1/company-admins' }, { statusCode: 201, body: { id: 'u-1', email: 'boss@example.com' } }).as('create');
    mountAdmin();

    fill();
    dc('admin-org-admin-submit').click();

    cy.wait('@create').its('request.body.displayName').should('be.null');
  });

  it('shows a taken e-mail on the e-mail field and a weak password on the password field, clearing the password', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/admin/organizations/org-1/company-admins' }, problemResponse(409, 'conflict', { code: 'email-taken' })).as('taken');
    mountAdmin();

    fill();
    dc('admin-org-admin-submit').click();

    cy.wait('@taken');
    // This form has its own text: the account may be a user of this company, who is made an Owner instead.
    cy.contains(t('en', 'admin.organizations.admins.emailTaken')).should('be.visible');
    dc('admin-org-admin-password').should('have.value', '');
  });

  it('shows a weak password refused by the server on the password field', () => {
    cy.intercept(
      { method: 'POST', pathname: '/api/v1/admin/organizations/org-1/company-admins' },
      problemResponse(400, 'validation', { errors: { password: ['weak'] } }),
    ).as('weak');
    mountAdmin();

    fill();
    dc('admin-org-admin-submit').click();

    cy.wait('@weak');
    cy.contains(t('en', 'admin.users.errors.passwordWeak')).should('be.visible');
    cy.get('@done').should('not.have.been.called');
  });

  it('a weak password shows its unmet rules, and the submit shows the weak text with no request sent', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/admin/organizations/org-1/company-admins' }, { statusCode: 201, body: { id: 'u-1', email: 'boss@example.com' } }).as('create');
    mountAdmin();

    fill('boss@example.com', 'password1');
    for (const [rule, met] of [['length', false], ['upper', false], ['lower', true], ['digit', true], ['symbol', false]] as const) {
      dc(`admin-org-admin-password-rule-${rule}`).should('have.attr', 'data-met', String(met));
    }
    dc('admin-org-admin-submit').click();

    cy.contains(t('en', 'admin.users.errors.passwordWeak')).should('be.visible');
    cy.get('@create.all').should('have.length', 0);
    cy.get('@done').should('not.have.been.called');
  });

  it('Generate fills a 16-character password that meets every rule, shows it, and the submit creates the admin', () => {
    cy.intercept({ method: 'POST', pathname: '/api/v1/admin/organizations/org-1/company-admins' }, { statusCode: 201, body: { id: 'u-1', email: 'boss@example.com' } }).as('create');
    mountAdmin();

    dc('admin-org-admin-email').type('boss@example.com');
    dc('org-company-admin-user-limit').type('5');
    dc('admin-org-admin-password-generate').click();
    dc('admin-org-admin-password').should('have.attr', 'type', 'text').invoke('val').should('have.length', 16).and('match', /^[^0O1lI]+$/);
    for (const rule of ['length', 'upper', 'lower', 'digit', 'symbol']) {
      dc(`admin-org-admin-password-rule-${rule}`).should('have.attr', 'data-met', 'true');
    }
    dc('admin-org-admin-submit').click();

    cy.wait('@create').its('request.body.password').should('have.length', 16);
    cy.get('@done').should('have.been.calledOnce');
  });

  for (const lang of LANGS) {
    it(`labels the forms in ${lang}`, () => {
      mountAdmin(lang);
      dc('admin-org-admin-form').should('contain.text', t(lang, 'admin.organizations.admins.email'));
      dc('admin-org-admin-submit').should('have.text', t(lang, 'admin.organizations.admins.submit'));
    });
  }
});

describe('Admin: the VAT number of an organization', () => {
  const PUT = { method: 'PUT', pathname: '/api/v1/admin/organizations/org-1' };
  const POST = { method: 'POST', pathname: '/api/v1/admin/organizations' };
  const STORED: OrganizationDetailDto = { ...ORG, countryCode: 'DE', vatNumber: 'DE136695976' };

  it('is empty on a new company, with the help text, and is sent trimmed', () => {
    cy.intercept(POST, { statusCode: 201, body: STORED }).as('create');
    mountOrg();

    dc('admin-org-vat-number').should('have.value', '').and('not.have.attr', 'required');
    dc('admin-org-vat-help').should('have.text', t('en', 'admin.organizations.vatHelp'));
    dc('admin-org-name').type('Bistro');
    dc('admin-org-registry-id').type('B-1');
    dc('admin-org-country').select('DE');
    dc('admin-org-vat-number').type('  de 136 695 976 ');
    dc('admin-org-submit').click();

    cy.wait('@create').its('request.body.vatNumber').should('equal', 'de 136 695 976');
    // The server's normalized number is what the field shows afterwards.
    dc('admin-org-vat-number').should('have.value', 'DE136695976');
  });

  it('a name-only edit sends the stored number back', () => {
    cy.intercept(PUT, { body: STORED }).as('update');
    mountOrg(STORED);

    dc('admin-org-vat-number').should('have.value', 'DE136695976');
    dc('admin-org-name').clear().type('Bistro Neu');
    dc('admin-org-submit').click();

    cy.wait('@update').its('request.body.vatNumber').should('equal', 'DE136695976');
  });

  it('a cleared or blank number is sent as null', () => {
    cy.intercept(PUT, { body: { ...STORED, vatNumber: null } }).as('update');
    mountOrg(STORED);

    dc('admin-org-vat-number').clear().type('   ');
    dc('admin-org-submit').click();

    cy.wait('@update').its('request.body.vatNumber').should('be.null');
  });

  it("a 400 on vatNumber shows the server's message on the field", () => {
    const message = 'The VAT number does not match the format for DE, for example DE123456789.';
    cy.intercept(PUT, problemResponse(400, 'validation', { errors: { vatNumber: [message] } })).as('update');
    mountOrg(STORED);

    dc('admin-org-submit').click();

    cy.wait('@update');
    dc('admin-org-vat-number-error').should('have.text', message);
    dc('admin-org-vat-number').should('have.attr', 'aria-invalid', 'true');
    dc('admin-org-error').should('not.exist');
    cy.get('@done').should('not.have.been.called');
  });

  for (const lang of LANGS) {
    it(`/${lang}: a 502 from the payment provider says that nothing was saved`, () => {
      cy.intercept(PUT, problemResponse(502, 'server-error', { code: 'payment-provider-error' })).as('update');
      mountOrg(STORED, lang);

      dc('admin-org-submit').click();

      cy.wait('@update');
      dc('admin-org-error').should('have.text', t(lang, 'admin.organizations.errors.paymentProvider'));
      dc('admin-org-vat-help').should('have.text', t(lang, 'admin.organizations.vatHelp'));
      cy.get('@done').should('not.have.been.called');
    });
  }

  it('the organization page shows the number as a tag, or that none was entered', () => {
    mountDetail();
    dc('admin-org-detail-vat').should('have.text', t('en', 'admin.organizations.vatNotEntered'));
    cy.viewport(390, 844);
    dc('admin-org-vat-number').scrollIntoView();
    shot('org-form-vat-mobile');
  });
});
