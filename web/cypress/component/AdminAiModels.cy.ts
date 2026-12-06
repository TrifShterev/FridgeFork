// AI Management, Models tab: the registry table, the row actions (enable/disable and edit send the rowVersion), the
// per-model test dialog, the remove dialog (a 409 lists the features using the model) and the OpenRouter catalogue dialog
// (search, filters, "already added", add and its 409). The network is stubbed. Owner: qa-test.
import { createElement } from 'react';
import { ModelsTab } from '../../src/features/admin/ai/ModelsTab';
import { problemResponse } from '../support/accountFixtures';
import { AI_USER, catalogueModel, FEATURES, GEMINI, GEMMA, LUNA, model, run, stubAiReads } from '../support/aiFixtures';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

const AI = '/api/v1/admin/ai';
const luna = 'admin-ai-model-openai-gpt-6-luna-pro';
const gemma = 'admin-ai-model-google-gemma-4-31b-it';
const gemini = 'admin-ai-model-google-gemini-3-5-flash-lite';

afterEach(endSession);

function mountTab(models = [GEMINI, GEMMA, LUNA]) {
  stubAiReads({ models });
  mountConnected('en', createElement(ModelsTab), { user: AI_USER });
  cy.wait('@models');
}

describe('AI models: the registry', () => {
  it('lists every model with its source, state, assignments and tests', () => {
    mountTab([
      GEMINI,
      model(LUNA.id, LUNA.slug, { source: 'added', enabled: false, batchCapable: true, latestTests: [run(LUNA.id, { passed: false, errorCode: 'timeout' })] }),
    ]);

    dc(`${gemini}-source`).should('contain.text', t('en', 'admin.ai.models.sourceSeeded'));
    dc(`${gemini}-assigned`).should('contain.text', t('en', 'admin.ai.features.primary'));
    dc(`${gemini}-tests`).should('contain.text', t('en', 'admin.ai.models.neverTested'));
    dc(`${luna}-source`).should('contain.text', t('en', 'admin.ai.models.sourceAdded'));
    dc(`${luna}-enabled`).should('contain.text', t('en', 'admin.ai.models.disabled'));
    dc(`${luna}-batch`).should('exist');
    dc(`${luna}-tests`).should('contain.text', t('en', 'admin.ai.test.failed'));
  });

  it('shows the empty state', () => {
    mountTab([]);

    dc('admin-ai-models-empty').should('be.visible');
    dc('admin-ai-models-table').should('not.exist');
  });

  it('disables a model with its rowVersion and nothing else', () => {
    mountTab();
    cy.intercept({ method: 'PATCH', pathname: `${AI}/models/${LUNA.id}` }, { body: model(LUNA.id, LUNA.slug, { enabled: false }) }).as('patch');

    dc(`${luna}-toggle`).click();

    cy.wait('@patch').its('request.body').should('deep.equal', {
      enabled: false,
      displayName: null,
      sendsTemperature: null,
      disableReasoning: null,
      rowVersion: LUNA.rowVersion,
    });
  });

  it('toasts a 409 in use when disabling a model a feature uses', () => {
    mountTab();
    cy.intercept({ method: 'PATCH', pathname: `${AI}/models/${GEMINI.id}` }, problemResponse(409, 'conflict', { code: 'ai-model-in-use' })).as('patch');

    dc(`${gemini}-toggle`).click();

    cy.wait('@patch');
    dc('admin-ai-model-error-toast').should('contain.text', t('en', 'admin.ai.errors.modelInUse'));
  });

  it('refreshes a model from the provider', () => {
    mountTab();
    cy.intercept({ method: 'POST', pathname: `${AI}/models/${LUNA.id}/refresh` }, { body: LUNA }).as('refresh');

    dc(`${luna}-refresh`).click();

    cy.wait('@refresh');
    dc('admin-ai-model-refreshed-toast').should('be.visible');
  });
});

describe('AI models: edit', () => {
  it('keeps Save off until something changes and sends the rowVersion', () => {
    mountTab();
    cy.intercept({ method: 'PATCH', pathname: `${AI}/models/${LUNA.id}` }, { body: LUNA }).as('patch');
    dc(`${luna}-edit`).click();
    dc(`${luna}-edit-save`).should('be.disabled');

    dc(`${luna}-edit-name`).clear();
    dc(`${luna}-edit-name-error`).should('contain.text', t('en', 'admin.ai.models.nameRequired'));
    dc(`${luna}-edit-save`).should('be.disabled');
    dc(`${luna}-edit-name`).type('Luna Pro');
    dc(`${luna}-edit-disable-reasoning-label`).click();
    dc(`${luna}-edit-save`).click();

    cy.wait('@patch').its('request.body').should('deep.equal', {
      enabled: null,
      displayName: 'Luna Pro',
      sendsTemperature: true,
      disableReasoning: true,
      rowVersion: LUNA.rowVersion,
    });
    dc('admin-ai-model-saved-toast').should('be.visible');
  });

  it('shows the reload banner on a 409', () => {
    mountTab();
    cy.intercept({ method: 'PATCH', pathname: `${AI}/models/${LUNA.id}` }, problemResponse(409, 'conflict', { code: 'ai-config-changed' })).as('patch');
    dc(`${luna}-edit`).click();
    dc(`${luna}-edit-name`).type(' 2');

    dc(`${luna}-edit-save`).click();

    cy.wait('@patch');
    dc(`${luna}-edit-error`).should('contain.text', t('en', 'admin.ai.errors.configChanged'));
    dc(`${luna}-edit-reload`).click();
    dc(`${luna}-edit-dialog`).should('not.exist');
  });
});

describe('AI models: test and remove', () => {
  it('runs a canary test for the chosen feature and shows the result', () => {
    mountTab();
    cy.intercept({ method: 'GET', pathname: `${AI}/features` }, { body: { aiEnabled: true, items: FEATURES } });
    cy.intercept({ method: 'POST', pathname: `${AI}/models/${LUNA.id}/tests` }, { body: run(LUNA.id, { latencyMs: 850 }) }).as('runTest');
    dc(`${luna}-test`).click();

    dc(`${luna}-test-feature`).should('not.have.value', '');
    dc(`${luna}-test-run`).click();

    cy.wait('@runTest').its('request.body.featureKey').should('be.a', 'string');
    dc(`${luna}-test-summary-status`).should('contain.text', t('en', 'admin.ai.test.passed'));
  });

  it('shows the error of a failed test call (429)', () => {
    mountTab();
    cy.intercept({ method: 'GET', pathname: `${AI}/features` }, { body: { aiEnabled: true, items: FEATURES } });
    cy.intercept({ method: 'POST', pathname: `${AI}/models/${LUNA.id}/tests` }, problemResponse(429, 'too-many-requests')).as('runTest');
    dc(`${luna}-test`).click();
    dc(`${luna}-test-feature`).should('not.have.value', '');

    dc(`${luna}-test-run`).click();

    cy.wait('@runTest');
    dc(`${luna}-test-error`).should('contain.text', t('en', 'admin.ai.errors.rateLimit'));
  });

  it('removes a free model and toasts', () => {
    mountTab();
    cy.intercept({ method: 'DELETE', pathname: `${AI}/models/${LUNA.id}` }, { statusCode: 204 }).as('remove');
    dc(`${luna}-remove`).click();

    dc(`${luna}-remove-confirm`).click();

    cy.wait('@remove');
    dc('admin-ai-model-removed-toast').should('be.visible');
  });

  it('lists the features using the model when the remove is refused with a 409', () => {
    mountTab();
    cy.intercept({ method: 'DELETE', pathname: `${AI}/models/${GEMMA.id}` }, problemResponse(409, 'conflict', { code: 'ai-model-in-use' })).as('remove');
    dc(`${gemma}-remove`).click();

    dc(`${gemma}-remove-confirm`).click();

    cy.wait('@remove');
    dc(`${gemma}-remove-error`).should('contain.text', t('en', 'admin.ai.errors.modelInUse'));
    dc(`${gemma}-remove-features`).find('li').should('have.length', 1);
  });
});

describe('AI models: the catalogue dialog', () => {
  const catalogue = (items = [catalogueModel('vendor/alpha'), catalogueModel('vendor/beta', { registeredModelId: LUNA_ID })]) => ({ total: 120, items });
  const LUNA_ID = LUNA.id;

  function openCatalogue(body = catalogue()) {
    cy.intercept({ method: 'GET', pathname: `${AI}/catalogue` }, { body }).as('catalogue');
    dc('admin-ai-models-add').click();
    cy.wait('@catalogue');
  }

  it('lists the catalogue with the count and marks an already added model', () => {
    mountTab();

    openCatalogue();

    dc('admin-ai-catalogue-count').should('contain.text', '120');
    dc('admin-ai-catalogue-row-vendor-alpha-add').should('be.visible');
    dc('admin-ai-catalogue-row-vendor-beta-added').should('be.visible');
    dc('admin-ai-catalogue-row-vendor-beta-add').should('not.exist');
  });

  it('searches with a debounce and sends the image and batch filters', () => {
    mountTab();
    openCatalogue();

    dc('admin-ai-catalogue-search').type('alpha');
    cy.wait('@catalogue').its('request.url').should('include', 'search=alpha');
    dc('admin-ai-catalogue-image-label').click();
    cy.wait('@catalogue').its('request.url').should('include', 'input=image');
    dc('admin-ai-catalogue-mode').select('batch');
    cy.wait('@catalogue').its('request.url').should('include', 'batch=true');
    dc('admin-ai-catalogue-mode').select('sync');
    cy.wait('@catalogue').its('request.url').should('include', 'batch=false');
  });

  it('adds a model by slug with the default name and enabled state', () => {
    mountTab();
    cy.intercept({ method: 'POST', pathname: `${AI}/models` }, { statusCode: 201, body: model('00000000-0000-4000-8000-000000000009', 'vendor/alpha') }).as('add');
    openCatalogue();

    dc('admin-ai-catalogue-row-vendor-alpha-add').click();

    cy.wait('@add').its('request.body').should('deep.equal', { slug: 'vendor/alpha', displayName: null, enabled: null });
    dc('admin-ai-catalogue-added-toast').should('be.visible');
  });

  it('shows the message of a 409 "model exists" on add', () => {
    mountTab();
    cy.intercept({ method: 'POST', pathname: `${AI}/models` }, problemResponse(409, 'conflict', { code: 'ai-model-exists' })).as('add');
    openCatalogue();

    dc('admin-ai-catalogue-row-vendor-alpha-add').click();

    cy.wait('@add');
    dc('admin-ai-catalogue-error').should('contain.text', t('en', 'admin.ai.errors.modelExists'));
  });

  it('shows the empty state', () => {
    mountTab();

    openCatalogue({ total: 0, items: [] });

    dc('admin-ai-catalogue-empty').should('be.visible');
  });

  it('shows the load error with Retry', () => {
    mountTab();
    cy.intercept({ method: 'GET', pathname: `${AI}/catalogue` }, problemResponse(503, 'unavailable', { code: 'ai-catalogue-unavailable' })).as('catalogue');
    dc('admin-ai-models-add').click();

    cy.wait('@catalogue');
    dc('admin-ai-catalogue-load-error').should('contain.text', t('en', 'admin.ai.errors.catalogueUnavailable'));
    dc('admin-ai-catalogue-retry').should('be.visible');
  });
});
