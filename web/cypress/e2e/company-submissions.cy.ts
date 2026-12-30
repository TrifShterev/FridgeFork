// Company-shared private recipes, end to end (real app, API and seeded database; the user runs the suite).
//   1. A member of "E2E Company" submits a private recipe and the company admin submits one of their own (through the API).
//   2. The company admin opens the queue (both rows are there), approves the member's recipe, then approves their OWN
//      recipe (the company admin may decide on their own private recipes).
//   3. A colleague (made by the company admin through the API) can open the approved recipe (isCompanyShared); the
//      outsider (a user of "E2E Other Co") and a guest get a 404; the page shows the "shared with your company" tag.
//   4. Colleagues find the recipes under "Company recipes" in My Kitchen, and the author does not see their own there.
// Each run uses unique titles. The seed is the contract (web/cypress/support/e2eData.ts).
import { apiLogin, signInThroughForm } from '../support/auth';
import { E2E_COMPANY_ADMIN, E2E_COMPANY_USER, E2E_OTHER_CO_USER } from '../support/e2eData';
import { t } from '../support/i18n';
import { bearer, productIdOf, recipeBody, submitRecipe } from '../support/userRecipesApi';

const RUN = Date.now();
const MEMBER_TITLE = `Company goulash ${RUN}`;
const BOSS_TITLE = `Boss stew ${RUN}`;
const COLLEAGUE = { email: `colleague-${RUN}@spec.fridgefork.test`, password: 'Spec-Colleague-Passw0rd!' };

interface Submitted {
  id: string;
  slug: string;
}

describe('Company submissions: approve private recipes and share them in the company', { testIsolation: false, retries: 0 }, () => {
  let memberRecipe: Submitted = { id: '', slug: '' };
  let bossRecipe: Submitted = { id: '', slug: '' };
  let memberToken = '';
  let bossToken = '';
  let outsiderToken = '';
  let colleagueToken = '';

  before(() => {
    cy.clearCookies();
    apiLogin(E2E_COMPANY_USER).then((token) => {
      memberToken = token;
    });
    apiLogin(E2E_COMPANY_ADMIN).then((token) => {
      bossToken = token;
    });
    apiLogin(E2E_OTHER_CO_USER).then((token) => {
      outsiderToken = token;
    });
    productIdOf('potato').then((potato) => {
      cy.then(() => submitRecipe(memberToken, recipeBody(potato, MEMBER_TITLE, { visibility: 'private' }))).then((response) => {
        expect(response.status).to.equal(201);
        memberRecipe = { id: response.body.id, slug: response.body.slug };
      });
      cy.then(() => submitRecipe(bossToken, recipeBody(potato, BOSS_TITLE, { visibility: 'private' }))).then((response) => {
        expect(response.status).to.equal(201);
        bossRecipe = { id: response.body.id, slug: response.body.slug };
      });
    });
    // A colleague without a legal acceptance can still read: GETs are not gated.
    cy.then(() =>
      cy.request({
        method: 'POST',
        url: '/api/v1/company/users',
        headers: bearer(bossToken),
        body: { email: COLLEAGUE.email, displayName: 'Spec Colleague', plan: 'user', password: COLLEAGUE.password },
      }),
    ).its('status').should('eq', 201);
    apiLogin(COLLEAGUE).then((token) => {
      colleagueToken = token;
    });
  });

  it('before the approval nobody else can open the recipe', () => {
    for (const token of [colleagueToken, outsiderToken]) {
      cy.request({ url: `/api/v1/recipes/${memberRecipe.slug}`, headers: bearer(token), failOnStatusCode: false }).its('status').should('eq', 404);
    }
  });

  it('the company admin sees both private requests in the queue', () => {
    signInThroughForm('en', E2E_COMPANY_ADMIN);
    cy.visit('/en/company/submissions');

    cy.dataCy('company-submissions-list').should('be.visible');
    cy.contains('[data-cy="company-submissions-row"]', MEMBER_TITLE).should('exist');
    cy.contains('[data-cy="company-submissions-row"]', BOSS_TITLE).should('exist');
  });

  it("approves the member's recipe", () => {
    cy.contains('[data-cy="company-submissions-row"]', MEMBER_TITLE).find('[data-cy="company-submissions-row-open"]').click();
    cy.dataCy('company-submission-title').should('contain.text', MEMBER_TITLE);
    cy.dataCy('company-submission-requested-visibility').should('be.visible');
    cy.dataCy('company-submission-approve').click();

    cy.dataCy('company-submission-toast').should('contain.text', t('en', 'company.submissions.approved'));
    cy.location('pathname').should('eq', '/en/company/submissions');
    cy.contains('[data-cy="company-submissions-row"]', MEMBER_TITLE).should('not.exist');
  });

  it("approves the company admin's OWN private recipe", () => {
    cy.contains('[data-cy="company-submissions-row"]', BOSS_TITLE).find('[data-cy="company-submissions-row-open"]').click();
    cy.dataCy('company-submission-title').should('contain.text', BOSS_TITLE);
    cy.dataCy('company-submission-approve').click();

    cy.dataCy('company-submission-toast').should('contain.text', t('en', 'company.submissions.approved'));
    cy.contains('[data-cy="company-submissions-row"]', BOSS_TITLE).should('not.exist');
  });

  it('a colleague opens the approved recipe; the outsider and a guest get a 404', () => {
    cy.request<{ isCompanyShared: boolean; visibility: string }>({ url: `/api/v1/recipes/${memberRecipe.slug}`, headers: bearer(colleagueToken) }).then(({ status, body }) => {
      expect(status).to.equal(200);
      expect(body.isCompanyShared).to.equal(true);
      expect(body.visibility).to.equal('private');
    });
    cy.request({ url: `/api/v1/recipes/${memberRecipe.slug}`, headers: bearer(outsiderToken), failOnStatusCode: false }).its('status').should('eq', 404);
    cy.request({ url: `/api/v1/recipes/${memberRecipe.slug}`, failOnStatusCode: false }).its('status').should('eq', 404);
    cy.request({ url: `/api/v1/recipes/${bossRecipe.slug}`, headers: bearer(memberToken) }).its('body.isCompanyShared').should('eq', true);
  });

  it("the recipe page tells the company admin it is shared with the company, and the author sees it as theirs", () => {
    cy.visit(`/en/recipes/${memberRecipe.slug}`);
    cy.dataCy('recipe-tag-company-shared').should('be.visible');

    signInThroughForm('en', E2E_COMPANY_USER);
    cy.visit(`/en/recipes/${memberRecipe.slug}`);
    // The page has loaded with the session up (the first load refreshes the token): only then is the absent tag meaningful.
    cy.dataCy('header-avatar', { timeout: 20000 }).should('be.visible');
    cy.dataCy('recipe-page').should('be.visible');
    cy.dataCy('recipe-title').should('contain.text', MEMBER_TITLE);
    cy.dataCy('recipe-tag-company-shared').should('not.exist');
  });

  it('colleagues find the recipes under Company recipes in My Kitchen; the author does not find their own there', () => {
    // The member (signed in above) sees the company admin's recipe, not their own.
    cy.visit('/en/dashboard');
    cy.dataCy('kitchen-company').should('be.visible');
    cy.contains('[data-cy="kitchen-company-recipe"]', BOSS_TITLE).should('exist');
    cy.contains('[data-cy="kitchen-company-recipe"]', MEMBER_TITLE).should('not.exist');

    signInThroughForm('en', E2E_COMPANY_ADMIN);
    cy.visit('/en/dashboard');
    cy.contains('[data-cy="kitchen-company-recipe"]', MEMBER_TITLE).should('exist');
    cy.contains('[data-cy="kitchen-company-recipe"]', BOSS_TITLE).should('not.exist');
  });

  it('an outsider has no Company recipes section and no company area', () => {
    signInThroughForm('en', E2E_OTHER_CO_USER);
    cy.visit('/en/dashboard');
    cy.dataCy('header-avatar').should('be.visible');
    cy.dataCy('kitchen-company-recipe').should('not.exist');
    cy.dataCy('header-nav-company').should('not.exist');
    cy.request({ url: '/api/v1/company/submissions', headers: bearer(outsiderToken), failOnStatusCode: false }).its('status').should('eq', 403);
    cy.clearCookies();
  });
});
