// features/admin/organizations, the SuperAdmin Business section: the status tags from GET .../business, "Send Business
// checkout" (validation, request body, the sent link dialog), change kitchens, and cancel at the period end with its
// confirmation; a server refusal (409 organization-subscription) is shown. Stubbed network. Owner: qa-test.
import { createElement } from 'react';
import { OrganizationBusinessSection } from '../../src/features/admin/organizations/OrganizationBusinessSection';
import { problemResponse, SUPER_ADMIN_USER } from '../support/accountFixtures';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

const ORG = '11111111-1111-1111-1111-111111111111';
const ADMIN = '22222222-2222-2222-2222-222222222222';
const BASE = `/api/v1/admin/organizations/${ORG}`;

const ORGANIZATION = {
  id: ORG,
  name: 'E2E Business Kitchens',
  registryId: '1234567-8',
  normalizedRegistryId: '12345678',
  countryCode: 'FI',
  createdAt: '2026-12-01T00:00:00Z',
  updatedAt: '2026-12-01T00:00:00Z',
  deactivatedAt: null,
  isActive: true,
  memberCount: 3,
  deletedMemberCount: 0,
  companyAdmins: [{ userId: ADMIN, email: 'businessadmin@e2e.fridgefork.test', displayName: 'Business Admin', deletedAt: null, userLimit: 3, usersCreated: 3 }],
  plan: 'none',
  businessKitchens: null,
  businessExpiresAt: null,
};

const NONE = {
  organizationId: ORG,
  plan: 'none',
  kitchens: null,
  businessExpiresAt: null,
  active: false,
  subscriptionId: null,
  status: null,
  period: null,
  trialEndsAt: null,
  currentPeriodEnd: null,
  nextAmount: null,
  currency: 'EUR',
  cancelAtPeriodEnd: false,
};

const ACTIVE = { ...NONE, plan: 'business', kitchens: 3, active: true, subscriptionId: '33333333-3333-3333-3333-333333333333', status: 'trialing', period: 'monthly', trialEndsAt: '2026-12-20T00:00:00Z', nextAmount: 299.97 };

function mountSection(business: Record<string, unknown>) {
  cy.intercept({ method: 'GET', pathname: `${BASE}/business` }, { body: business }).as('business');
  mountConnected('en', createElement(OrganizationBusinessSection, { organization: ORGANIZATION as never }), { user: SUPER_ADMIN_USER });
  cy.wait('@business');
}

afterEach(() => {
  endSession();
});

describe('Organization Business section', () => {
  it('without a subscription: Send is available, Change kitchens and Cancel are disabled', () => {
    mountSection(NONE);

    dc('admin-org-business-send').should('be.enabled');
    dc('admin-org-business-kitchens-change').should('be.disabled');
    dc('admin-org-business-cancel').should('be.disabled');
  });

  it('with a trialing subscription: the status tags show the kitchens, the trial and the next amount, and every action is enabled', () => {
    mountSection(ACTIVE);

    dc('admin-org-business-kitchens').should('contain.text', '3');
    dc('admin-org-business-trial').should('exist');
    dc('admin-org-business-next').should('contain.text', '299.97');
    dc('admin-org-business-kitchens-change').should('be.enabled');
    dc('admin-org-business-cancel').should('be.enabled');
  });

  it('a subscription that already ends at the period end cannot be cancelled again', () => {
    mountSection({ ...ACTIVE, cancelAtPeriodEnd: true });

    dc('admin-org-business-canceling').should('exist');
    dc('admin-org-business-cancel').should('be.disabled');
  });
});

describe('Organization Business section: Send Business checkout', () => {
  it('an invalid kitchen count is refused in the form and nothing is sent', () => {
    cy.intercept({ method: 'POST', pathname: `${BASE}/business-checkout` }, cy.spy().as('send'));
    mountSection(NONE);

    dc('admin-org-business-send').click();
    dc('admin-org-business-send-kitchens').clear().type('0');
    dc('admin-org-business-send-submit').click();

    cy.get('[data-cy="admin-org-business-send-form"]').should('contain.text', t('en', 'admin.organizations.business.kitchensInvalid'));
    cy.get('@send').should('not.have.been.called');
  });

  it('sends kitchens, period and the company admin, then shows the link and whether the e-mail went out', () => {
    cy.intercept({ method: 'POST', pathname: `${BASE}/business-checkout` }, {
      statusCode: 201,
      body: {
        organizationId: ORG,
        companyAdminUserId: ADMIN,
        companyAdminEmail: 'businessadmin@e2e.fridgefork.test',
        kitchens: 3,
        period: 'monthly',
        region: 'europe',
        unitGross: 99.99,
        currency: 'EUR',
        trialDays: 7,
        checkoutUrl: 'https://fridgefork.test/api/v1/billing/business-checkout?token=abc',
        expiresAt: '2026-12-20T00:00:00Z',
        emailSent: true,
      },
    }).as('send');
    mountSection(NONE);

    dc('admin-org-business-send').click();
    dc('admin-org-business-send-kitchens').clear().type('3');
    dc('admin-org-business-send-submit').click();

    cy.wait('@send').its('request.body').should('deep.include', { kitchens: 3, period: 'monthly' });
    dc('admin-org-business-sent').should('be.visible');
    dc('admin-org-business-sent-text').should('contain.text', 'businessadmin@e2e.fridgefork.test');
    dc('admin-org-business-sent-offer').should('contain.text', '3');
    dc('admin-org-business-sent-link').should('not.exist');
    dc('admin-org-business-sent-close').click();
    dc('admin-org-business-send-dialog').should('not.be.visible');
  });

  it('a refusal from the server is shown in the dialog', () => {
    cy.intercept({ method: 'POST', pathname: `${BASE}/business-checkout` }, problemResponse(409, 'conflict', { code: 'organization-subscription' })).as('send');
    mountSection(NONE);

    dc('admin-org-business-send').click();
    dc('admin-org-business-send-kitchens').clear().type('2');
    dc('admin-org-business-send-submit').click();

    cy.wait('@send');
    dc('admin-org-business-send-error').should('be.visible');
  });
});

describe('Organization Business section: kitchens and cancel', () => {
  it('Change kitchens starts from the paid count, sends the new count and closes with a toast', () => {
    cy.intercept({ method: 'PUT', pathname: `${BASE}/business-kitchens` }, { body: ACTIVE }).as('change');
    mountSection(ACTIVE);

    dc('admin-org-business-kitchens-change').click();
    dc('admin-org-business-kitchens-input').should('have.value', '3').clear().type('5');
    dc('admin-org-business-kitchens-submit').click();

    cy.wait('@change').its('request.body').should('deep.equal', { kitchens: 5 });
    dc('admin-org-business-kitchens-toast').should('exist');
    dc('admin-org-business-kitchens-dialog').should('not.be.visible');
  });

  it('Cancel asks first; "keep" closes without a request, "confirm" cancels at the period end', () => {
    cy.intercept({ method: 'POST', pathname: `${BASE}/business-cancel` }, { body: { ...ACTIVE, cancelAtPeriodEnd: true } }).as('cancel');
    mountSection(ACTIVE);

    dc('admin-org-business-cancel').click();
    dc('admin-org-business-cancel-keep').click();
    dc('admin-org-business-cancel-dialog').should('not.be.visible');

    dc('admin-org-business-cancel').click();
    dc('admin-org-business-cancel-confirm').click();

    cy.wait('@cancel');
    dc('admin-org-business-cancel-toast').should('exist');
  });
});

describe('Organization Business section: the link when no e-mail went out', () => {
  it('shows the checkout link to copy when the e-mail could not be sent', () => {
    cy.intercept({ method: 'POST', pathname: `${BASE}/business-checkout` }, {
      statusCode: 201,
      body: {
        organizationId: ORG,
        companyAdminUserId: ADMIN,
        companyAdminEmail: 'businessadmin@e2e.fridgefork.test',
        kitchens: 2,
        period: 'yearly',
        region: 'bulgaria',
        unitGross: 599,
        currency: 'EUR',
        trialDays: 7,
        checkoutUrl: 'https://fridgefork.test/api/v1/billing/business-checkout?token=abc',
        expiresAt: '2026-12-20T00:00:00Z',
        emailSent: false,
      },
    }).as('send');
    mountSection(NONE);

    dc('admin-org-business-send').click();
    dc('admin-org-business-send-kitchens').clear().type('2');
    dc('admin-org-business-send-submit').click();

    cy.wait('@send');
    dc('admin-org-business-sent-link').should('have.value', 'https://fridgefork.test/api/v1/billing/business-checkout?token=abc');
  });
});
