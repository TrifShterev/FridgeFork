// SuperAdmin -> AI Management against the real API and database with the FAKE AI (no provider call is possible).
// A SuperAdmin sees the nav link and the page, the vision feature shows its seeded route, a model added from the fake catalogue
// is tested, assigned (the "existing" badge goes) and shown in the registry. An Admin has no link and gets the forbidden view.
import { signInAsAdminThroughForm } from '../support/auth';
import { E2E_ADMIN, E2E_SUPER_ADMIN } from '../support/e2eData';
import { t } from '../support/i18n';

const VISION = 'detect-fridge-products';
const TEXT_FEATURE = 'classify-products';
const NEW_SLUG = 'mistralai/mistral-large-3';
const NEW_ROW = 'admin-ai-model-mistralai-mistral-large-3';

describe('Admin: AI Management', { retries: 0 }, () => {
  it('lets a SuperAdmin see the vision route, add a model, test it, assign it and clear the existing badge', () => {
    signInAsAdminThroughForm('en', E2E_SUPER_ADMIN);
    cy.visit('/en/admin');
    cy.dataCy('admin-nav-ai').scrollIntoView().should('be.visible').click();
    cy.location('pathname').should('eq', '/en/admin/ai');
    cy.dataCy('admin-ai-title').should('be.visible');
    cy.dataCy('admin-ai-fake-banner').should('be.visible');

    // The seeded vision route.
    cy.dataCy(`admin-ai-feature-${VISION}-primary`).should('contain.text', 'google/gemini-3.5-flash-lite');
    cy.dataCy(`admin-ai-feature-${VISION}-fallback`).should('contain.text', 'google/gemma-4-31b-it');
    cy.dataCy(`admin-ai-feature-${TEXT_FEATURE}-existing`).should('be.visible');

    // Add a model from the fake catalogue.
    cy.dataCy('admin-ai-tab-models').click();
    cy.dataCy('admin-ai-models-add').click();
    cy.dataCy('admin-ai-catalogue-search').type('mistral-large-3');
    cy.dataCy('admin-ai-catalogue-row-mistralai-mistral-large-3-add').click();
    cy.dataCy('admin-ai-catalogue-added-toast').should('be.visible');
    cy.dataCy('admin-ai-catalogue-row-mistralai-mistral-large-3-added').should('be.visible');
    cy.dataCy('admin-ai-catalogue-close-button').click();
    cy.dataCy(`${NEW_ROW}-slug`).should('contain.text', NEW_SLUG);

    // Edit a text feature: choose the new model, run its test, save.
    cy.dataCy('admin-ai-tab-features').click();
    cy.dataCy(`admin-ai-feature-${TEXT_FEATURE}-edit`).click();
    cy.dataCy('admin-ai-feature-primary-select')
      .find('option')
      .contains(`(${NEW_SLUG})`)
      .then(($option) => {
        cy.dataCy('admin-ai-feature-primary-select').select($option.val() as string);
      });
    cy.dataCy('admin-ai-feature-save').should('be.disabled');
    cy.dataCy('admin-ai-feature-test-primary-status').should('contain.text', t('en', 'admin.ai.editor.testRequired'));
    cy.dataCy('admin-ai-feature-run-test-primary').click();
    cy.dataCy('admin-ai-feature-test-primary-result-status').should('contain.text', t('en', 'admin.ai.test.passed'));
    cy.dataCy('admin-ai-feature-save').should('be.enabled').click();
    cy.dataCy('admin-ai-feature-saved-toast').should('be.visible');

    // The card shows the new primary and is no longer "existing".
    cy.dataCy(`admin-ai-feature-${TEXT_FEATURE}-primary`).should('contain.text', NEW_SLUG);
    cy.dataCy(`admin-ai-feature-${TEXT_FEATURE}-existing`).should('not.exist');
    cy.dataCy('admin-ai-tab-models').click();
    cy.dataCy(`${NEW_ROW}-assigned`).should('contain.text', t('en', 'admin.ai.features.primary'));
  });

  it('gives an Admin no AI link and the forbidden view on /admin/ai', () => {
    signInAsAdminThroughForm('en', E2E_ADMIN);
    cy.visit('/en/admin');
    cy.dataCy('admin-nav').should('be.visible');
    cy.dataCy('admin-nav-ai').should('not.exist');

    cy.visit('/en/admin/ai');

    cy.dataCy('admin-ai-forbidden').should('be.visible');
    cy.dataCy('admin-ai').should('not.exist');
  });
});
