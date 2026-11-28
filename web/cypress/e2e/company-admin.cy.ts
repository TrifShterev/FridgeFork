// CompanyAdmin, end to end (real app, API and seeded database; the user runs the suite).
//   1. The SuperAdmin (password and TOTP) creates an organization (a registry ID that is taken after normalization is refused)
//      and a company admin in it.
//   2. The company admin signs in with the password only (no TOTP step), sees the Company link and no Admin link, and creates a
//      user with a plan, then changes that user's plan.
//   3. The SEEDED company admin (company "E2E Company") opens the seeded Pro member, edits an item of the member's extra fridge
//      "Restaurant 2" (not active) without changing the active fridge, previews and builds a shopping list from the member's menu
//      against that extra fridge.
//   4. The member signs in, sees the list, and their plan page says the plan is managed by the company.
// The spec uses unique names per run for what it creates. The seed is the contract (web/cypress/support/e2eData.ts).
import { apiLogin, signInAsAdminThroughForm, signInThroughForm } from '../support/auth';
import { E2E_COMPANY, E2E_COMPANY_ADMIN, E2E_COMPANY_USER, E2E_SUPER_ADMIN, POTATO_EGG_RECIPE, PRODUCTS } from '../support/e2eData';
import { t } from '../support/i18n';

const RUN = Date.now();
const NEW_ORG = { name: `Spec Co ${RUN}`, registryId: `SPEC-${RUN}` };
const NEW_ADMIN = { email: `ca-${RUN}@spec.fridgefork.test`, password: 'Spec-Company-Passw0rd!' };
const NEW_ADMIN_LIMIT = 5;
const NEW_MEMBER = { email: `staff-${RUN}@spec.fridgefork.test`, password: 'Spec-Member-Passw0rd!' };
const MENU_NAME = `E2E Dinner ${RUN}`;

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

/** The row of a company member in the Company → Users list, found by the e-mail. */
function memberRow(email: string) {
  return cy.contains('[data-cy="company-users-row"]', email);
}

describe('CompanyAdmin: from the organization to the member shopping list', { testIsolation: false, retries: 0 }, () => {
  before(() => {
    cy.clearCookies();
  });

  // ---------------------------------------------------------------- 1. the SuperAdmin

  it('the SuperAdmin creates an organization and its company admin', () => {
    signInAsAdminThroughForm('en', E2E_SUPER_ADMIN);
    cy.visit('/en/admin/organizations');
    cy.dataCy('admin-org').should('be.visible');

    cy.dataCy('admin-org-create').click();
    cy.dataCy('admin-org-create-dialog').should('be.visible');
    cy.dataCy('admin-org-name').type(NEW_ORG.name);
    cy.dataCy('admin-org-registry-id').type(NEW_ORG.registryId);
    cy.dataCy('admin-org-submit').click();

    // The new organization opens on its own page.
    cy.dataCy('admin-org-detail').should('be.visible');
    cy.dataCy('admin-org-detail-title').should('contain.text', NEW_ORG.name);
    cy.dataCy('admin-org-admins-empty').should('be.visible');

    cy.dataCy('admin-org-admin-add').click();
    cy.dataCy('admin-org-admin-dialog').should('be.visible');
    cy.dataCy('admin-org-admin-email').type(NEW_ADMIN.email);
    cy.dataCy('admin-org-admin-password').type(NEW_ADMIN.password);
    // The user limit is required: the form refuses to send without it.
    cy.dataCy('admin-org-admin-submit').click();
    cy.dataCy('org-company-admin-user-limit-error').should('have.text', t('en', 'admin.organizations.admins.userLimit.required'));
    cy.dataCy('org-company-admin-user-limit').type(String(NEW_ADMIN_LIMIT));
    cy.dataCy('admin-org-admin-submit').click();

    cy.dataCy('admin-org-admins-row-email').should('have.text', NEW_ADMIN.email);
    cy.dataCy('org-ca-quota').should('have.text', t('en', 'admin.organizations.admins.userLimit.used', { used: 0, limit: NEW_ADMIN_LIMIT }));
  });

  it('a registry ID that normalizes to an existing one is refused on the registry field', () => {
    cy.visit('/en/admin/organizations');
    cy.dataCy('admin-org-create').click();
    cy.dataCy('admin-org-name').type('Copycat');
    // Same ID, other spelling: lower case, with spaces and dots.
    cy.dataCy('admin-org-registry-id').type(E2E_COMPANY.registryId.toLowerCase().replace('-', ' . '));
    cy.dataCy('admin-org-submit').click();

    cy.contains(t('en', 'admin.organizations.errors.registry-id-taken')).should('be.visible');
    cy.dataCy('admin-org-create-dialog').should('be.visible');
  });

  // ---------------------------------------------------------------- 2. the new company admin

  it('the company admin signs in with the password only and sees the Company area, not the Admin area', () => {
    signInThroughForm('en', NEW_ADMIN);

    cy.dataCy('auth-code-step').should('not.exist');
    // An account the SuperAdmin made has accepted no legal document yet: the blocking dialog comes first.
    acceptLegalDocuments();
    cy.dataCy('header-nav-company').should('be.visible');
    cy.dataCy('header-nav-admin').should('not.exist');
    cy.dataCy('header-nav-company').click();
    // /en/company is the entry: it leads to the users list.
    cy.location('pathname').should('eq', '/en/company/users');
    cy.dataCy('company-name').should('contain.text', NEW_ORG.name);
    cy.dataCy('company-registry-id').should('contain.text', NEW_ORG.registryId);
  });

  it('desktop header: the company name is not squeezed and the sub-nav sits on its own row below it', () => {
    cy.viewport(1440, 900);
    cy.dataCy('company-name').should('be.visible');
    cy.dataCy('company-nav').should('be.visible');
    cy.dataCy('company-name').then(($name) => {
      const nameEl = $name[0];
      if (!nameEl) throw new Error('company-name element not found');
      const rect = nameEl.getBoundingClientRect();
      // The name is as wide as its text in the redesigned top bar (it was a fixed column before): squeezed now means wrapped onto a second line.
      const lineHeight = parseFloat(getComputedStyle(nameEl).lineHeight);
      expect(rect.height, 'company-name stays on one line').to.be.lessThan(lineHeight * 1.5);
      cy.dataCy('company-nav').then(($nav) => {
        const navEl = $nav[0];
        if (!navEl) throw new Error('company-nav element not found');
        expect(navEl.getBoundingClientRect().top, 'nav top below name bottom').to.be.at.least(rect.bottom - 1);
      });
    });
  });

  it('creates a Pro user in the company and then changes the plan to Premium', () => {
    cy.dataCy('company-nav-users').click();
    cy.location('pathname').should('eq', '/en/company/users');
    cy.dataCy('company-user-quota').should('have.text', t('en', 'company.users.quota', { used: 0, limit: NEW_ADMIN_LIMIT }));
    cy.dataCy('company-users-create').should('not.be.disabled').click();
    cy.dataCy('company-users-create-dialog').should('be.visible');
    cy.dataCy('company-users-create-email').type(NEW_MEMBER.email);
    cy.dataCy('company-users-create-password').type(NEW_MEMBER.password);
    cy.dataCy('company-users-create-plan').select('pro');
    cy.dataCy('company-users-create-submit').click();

    cy.dataCy('company-users-created-toast').should('be.visible');
    cy.dataCy('company-user-quota').should('have.text', t('en', 'company.users.quota', { used: 1, limit: NEW_ADMIN_LIMIT }));
    memberRow(NEW_MEMBER.email).find('[data-cy="company-users-row-plan"]').should('contain.text', t('en', 'company.plan.pro'));

    memberRow(NEW_MEMBER.email).find('[data-cy="company-users-row-change-plan"]').click();
    cy.dataCy('company-users-plan-dialog').should('be.visible');
    cy.dataCy('company-users-plan-select').select('premium');
    cy.dataCy('company-users-plan-submit').click();

    cy.dataCy('company-users-plan-toast').should('be.visible');
    memberRow(NEW_MEMBER.email).find('[data-cy="company-users-row-plan"]').should('contain.text', t('en', 'company.plan.premium'));
  });

  it('the company admin can neither delete nor change their own row', () => {
    cy.dataCy('company-users-row-self').should('exist');
    cy.contains('[data-cy="company-users-row"]', NEW_ADMIN.email).within(() => {
      cy.dataCy('company-users-row-delete').should('not.exist');
      cy.dataCy('company-users-row-change-plan').should('not.exist');
    });
  });

  it('the new user can sign in with the password the company admin chose', () => {
    apiLogin(NEW_MEMBER).should('be.a', 'string');
  });
});

describe('CompanyAdmin: a member fridge and shopping list (seeded company)', { testIsolation: false, retries: 0 }, () => {
  let memberToken = '';
  let activeFridgeId = '';

  before(() => {
    cy.clearCookies();
    // The member's custom menu (the company admin only reads menus), made through the member's own API.
    apiLogin(E2E_COMPANY_USER).then((token) => {
      memberToken = token;
      const headers = { Authorization: `Bearer ${token}` };
      cy.request({ method: 'DELETE', url: '/api/v1/me/shopping-list', headers });
      cy.request<{ id: string }>({ url: `/api/v1/recipes/${POTATO_EGG_RECIPE.slug}`, qs: { lang: 'en' } }).then(({ body }) => {
        cy.request({ method: 'PUT', url: `/api/v1/me/saved-recipes/${body.id}`, headers }).its('status').should('eq', 204);
        cy.request({ method: 'POST', url: '/api/v1/me/menus', headers, body: { name: MENU_NAME, items: [{ recipeId: body.id, course: 'main' }] } })
          .its('status')
          .should('eq', 201);
      });
      cy.request<{ activeFridgeId: string }>({ url: '/api/v1/me/fridges', headers }).then(({ body }) => {
        activeFridgeId = body.activeFridgeId;
      });
    });
  });

  it('opens the member and shows the extra fridge with its products', () => {
    signInThroughForm('en', E2E_COMPANY_ADMIN);
    cy.dataCy('auth-code-step').should('not.exist');
    cy.visit('/en/company/users');
    cy.dataCy('company-users-filter-search').type(E2E_COMPANY_USER.email);
    // Wait for the filtered list before clicking: the typed text re-renders the rows once the search is applied.
    cy.dataCy('company-users-row').should('have.length', 1);
    memberRow(E2E_COMPANY_USER.email).find('[data-cy="company-users-row-open"]').click();

    cy.dataCy('company-user-title').should('be.visible');
    cy.dataCy('company-fridge-picker').should('be.visible');
    // The option text carries the product count ("Restaurant 2 (3 products)"): pick it by its value.
    cy.dataCy('company-fridge-picker')
      .contains('option', E2E_COMPANY_USER.extraFridgeName)
      .then($option => {
        cy.dataCy('company-fridge-picker').select($option.val() as string);
      });
    cy.dataCy('fridge-item-name').should('have.length', E2E_COMPANY_USER.extraFridge.length);
    for (const key of E2E_COMPANY_USER.extraFridge) {
      cy.dataCy('fridge-item-name').should('contain.text', PRODUCTS[key].en);
    }
  });

  it('edits an item of the extra fridge and adds a product, and the active fridge does not change', () => {
    cy.contains('[data-cy="fridge-item"]', PRODUCTS.potato.en).find('[data-cy="fridge-quantity-toggle"]').click();
    cy.dataCy('fridge-quantity-input').clear().type('500 g{enter}');
    cy.contains('[data-cy="fridge-item"]', PRODUCTS.potato.en).find('[data-cy="fridge-item-amount"]').should('contain.text', '500');

    cy.dataCy('company-fridge-product').type(PRODUCTS.milk.en);
    cy.dataCy('company-fridge-add-product').click();
    cy.dataCy('company-fridge-saved').should('be.visible');
    cy.dataCy('fridge-item-name').should('contain.text', PRODUCTS.milk.en);

    // The member's own view: still the main fridge, and the milk is in the extra fridge only.
    cy.request<{ activeFridgeId: string; fridges: { id: string; isMain: boolean }[] }>({
      url: '/api/v1/me/fridges',
      headers: { Authorization: `Bearer ${memberToken}` },
    }).then(({ body }) => {
      expect(body.activeFridgeId).to.equal(activeFridgeId);
      expect(body.fridges.find((fridge) => fridge.id === activeFridgeId)?.isMain).to.equal(true);
    });
  });

  it('previews the member menu against the extra fridge and builds the shopping list', () => {
    cy.dataCy('company-user-tabs-tab-shoppingList').click();
    cy.dataCy('company-shopping-builder').should('be.visible');
    cy.dataCy('company-shopping-custom').contains('[data-cy="company-shopping-custom-menu-label"]', MENU_NAME).click();
    cy.dataCy('company-shopping-fridge').contains('label', E2E_COMPANY_USER.extraFridgeName).find('input[type="radio"]').check();
    cy.dataCy('company-shopping-preview').click();

    cy.dataCy('company-shopping-result').should('be.visible');
    cy.contains('[data-cy="company-shopping-row"]', PRODUCTS.egg.en).should('have.attr', 'data-coverage', 'missing');
    cy.dataCy('company-shopping-projected').should('be.visible');

    cy.dataCy('company-shopping-build').click();
    cy.dataCy('company-shopping-built-toast').should('be.visible');
    // The company admin's read-only view of the member's list now shows the egg.
    cy.dataCy('shopping-list-item-name').should('contain.text', PRODUCTS.egg.en);
    cy.dataCy('shopping-list-delete').should('not.exist');
  });

  it('the member sees the list the company admin built, and their plan is marked as managed by the company', () => {
    signInThroughForm('en', E2E_COMPANY_USER);
    cy.visit('/en/dashboard#shopping-list');
    cy.dataCy('shopping-list').should('be.visible');
    cy.dataCy('shopping-list-item-name').should('contain.text', PRODUCTS.egg.en);

    cy.visit('/en/account?tab=plan');
    cy.dataCy('account-plan-managed').should('contain.text', E2E_COMPANY.name);
    cy.dataCy('account-plan-choose').should('not.exist');
  });

  it('a company member is not a company admin: no Company link, and the company area is closed', () => {
    cy.visit('/en/dashboard');
    cy.dataCy('header-avatar').should('be.visible');
    cy.dataCy('header-nav-company').should('not.exist');
    cy.request({
      url: '/api/v1/company/users',
      headers: { Authorization: `Bearer ${memberToken}` },
      failOnStatusCode: false,
    })
      .its('status')
      .should('eq', 403);
    // Leave no session behind, so the next spec starts clean.
    cy.clearCookies();
  });
});
