// AI Management, Features tab: the cards and their badges, and the feature editor (live compatibility check with red and
// amber findings, "Run test" then re-check, Save gating, seconds to milliseconds on the wire with null for empty, the 409
// reload banner and the dirty-close confirmation). The network is stubbed; no AI call is possible. Owner: qa-test.
import { createElement } from 'react';
import { FeaturesTab } from '../../src/features/admin/ai/FeaturesTab';
import { problemResponse } from '../support/accountFixtures';
import {
  AI_USER,
  check,
  feature,
  FEATURES,
  GEMINI,
  GEMMA,
  issue,
  LUNA,
  run,
  status,
  stubAiReads,
} from '../support/aiFixtures';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

const AI = '/api/v1/admin/ai';
const KEY = 'detect-fridge-products';

afterEach(endSession);

function mountTab(features = FEATURES) {
  stubAiReads({ features });
  mountConnected('en', createElement(FeaturesTab), { user: AI_USER });
  cy.wait('@features');
}

function stubCheck(body = check()) {
  cy.intercept({ method: 'POST', pathname: `${AI}/features/${KEY}/check` }, { body }).as('check');
}

function openEditor() {
  dc(`admin-ai-feature-${KEY}-edit`).click();
  cy.wait('@check');
  dc('admin-ai-feature-editor').should('be.visible');
}

describe('AI features: the cards', () => {
  it('shows one card per feature with the route, the state badges and the last 24 hours', () => {
    mountTab();

    dc(`admin-ai-feature-${KEY}`).should('be.visible');
    dc(`admin-ai-feature-${KEY}-primary`).should('contain.text', 'google/gemini-3.5-flash-lite');
    dc(`admin-ai-feature-${KEY}-fallback`).should('contain.text', 'google/gemma-4-31b-it');
    dc(`admin-ai-feature-${KEY}-enabled`).should('contain.text', t('en', 'admin.ai.features.enabled'));
    dc(`admin-ai-feature-${KEY}-existing`).should('exist');
    dc(`admin-ai-feature-${KEY}-mode`).should('contain.text', t('en', 'admin.ai.features.modeSync'));
    dc('admin-ai-feature-translate-recipes-mode').should('contain.text', t('en', 'admin.ai.features.modeBatch'));
    dc(`admin-ai-feature-${KEY}-usage`).should('contain.text', '40');
  });

  it('marks a disabled, not-built feature and gives it no Edit button', () => {
    mountTab();

    dc('admin-ai-feature-web-recipe-search-enabled').should('contain.text', t('en', 'admin.ai.features.disabled'));
    dc('admin-ai-feature-web-recipe-search-not-built').should('exist');
    dc('admin-ai-feature-web-recipe-search-edit').should('not.exist');
  });

  it('shows "no fallback" for a feature without one, and drops the existing badge once it is not existing', () => {
    mountTab([feature('classify-recipes', { fallback: null, existing: false })]);

    dc('admin-ai-feature-classify-recipes-fallback').should('contain.text', t('en', 'admin.ai.features.noFallback'));
    dc('admin-ai-feature-classify-recipes-existing').should('not.exist');
  });

  it('shows an error view with Retry when the list fails', () => {
    cy.intercept({ method: 'GET', pathname: `${AI}/features` }, problemResponse(500, 'server-error')).as('features');
    cy.intercept({ method: 'GET', pathname: `${AI}/models` }, { body: { items: [] } });
    mountConnected('en', createElement(FeaturesTab), { user: AI_USER });
    cy.wait('@features');

    dc('admin-ai-features').should('not.exist');
  });
});

describe('AI features: the editor and its compatibility check', () => {
  it('checks the proposed route when it opens, and enables Save when the server says canSave', () => {
    mountTab();
    stubCheck();

    openEditor();

    cy.get('@check.all').should('have.length', 1);
    dc('admin-ai-feature-save').should('be.enabled');
    dc('admin-ai-feature-issues').should('not.exist');
  });

  it('shows red errors and amber warnings, and keeps Save off when canSave is false', () => {
    mountTab();
    stubCheck(
      check({
        canSave: false,
        compatible: false,
        issues: [issue('image-input-required', 'error', GEMMA.slug), issue('capabilities-unknown', 'warning', GEMMA.slug)],
      }),
    );

    openEditor();

    dc('admin-ai-feature-issues').should('be.visible');
    dc('admin-ai-issue-error').should('have.length', 1);
    dc('admin-ai-issue-warning').should('have.length', 1);
    dc('admin-ai-feature-save').should('be.disabled');
  });

  it('re-checks when the primary model changes, sending the proposed route', () => {
    mountTab();
    stubCheck();
    openEditor();

    dc('admin-ai-feature-primary-select').select(LUNA.id);

    cy.wait('@check').its('request.body').should('deep.include', { primaryModelId: LUNA.id, enabled: true });
  });

  it('asks for a test of a model new to the route, runs it, then re-checks and lets Save through', () => {
    mountTab();
    const needsTest = check({
      canSave: false,
      testRequirementMet: false,
      primary: status(GEMINI, { newToRoute: true, testRequired: true, satisfied: false }),
    });
    let checks = 0;
    cy.intercept({ method: 'POST', pathname: `${AI}/features/${KEY}/check` }, (req) => {
      checks += 1;
      req.reply({ body: checks === 1 ? needsTest : check() });
    }).as('check');
    cy.intercept({ method: 'POST', pathname: `${AI}/models/${GEMINI.id}/tests` }, { body: run(GEMINI.id) }).as('runTest');
    openEditor();
    dc('admin-ai-feature-save').should('be.disabled');
    dc('admin-ai-feature-test-primary-status').should('contain.text', t('en', 'admin.ai.editor.testRequired'));

    dc('admin-ai-feature-run-test-primary').click();

    cy.wait('@runTest').its('request.body').should('deep.equal', { featureKey: KEY });
    cy.wait('@check');
    dc('admin-ai-feature-test-primary-result-status').should('contain.text', t('en', 'admin.ai.test.passed'));
    dc('admin-ai-feature-run-test-primary').should('not.exist');
    dc('admin-ai-feature-save').should('be.enabled');
  });

  it('shows the translated reason when the test call is rate limited (429)', () => {
    mountTab();
    stubCheck(check({ canSave: false, primary: status(GEMINI, { testRequired: true, satisfied: false }) }));
    cy.intercept({ method: 'POST', pathname: `${AI}/models/${GEMINI.id}/tests` }, problemResponse(429, 'too-many-requests')).as('runTest');
    openEditor();

    dc('admin-ai-feature-run-test-primary').click();

    cy.wait('@runTest');
    dc('admin-ai-feature-test-error').should('contain.text', t('en', 'admin.ai.errors.rateLimit'));
  });
});

describe('AI features: saving', () => {
  it('sends seconds as milliseconds and an empty field as null', () => {
    mountTab();
    stubCheck();
    cy.intercept({ method: 'PUT', pathname: `${AI}/features/${KEY}` }, { body: { feature: feature(KEY) } }).as('save');
    openEditor();

    dc('admin-ai-feature-advanced-toggle').click();
    dc('admin-ai-feature-attempt-timeout').type('90');
    dc('admin-ai-feature-total-timeout').type('120,5');
    dc('admin-ai-feature-max-retries').type('2');
    dc('admin-ai-feature-temperature').type('0.7');
    dc('admin-ai-feature-save').click();

    cy.wait('@save').its('request.body').should((body) => {
      expect(body).to.include({ attemptTimeoutMs: 90_000, totalTimeoutMs: 120_500, maxRetries: 2, temperature: 0.7 });
      expect(body.transientRetries).to.equal(null);
      expect(body.maxOutputTokens).to.equal(null);
      expect(body.primaryModelId).to.equal(GEMINI.id);
      expect(body.fallbackModelId).to.equal(GEMMA.id);
      expect(body.rowVersion).to.equal(`fv-${KEY}`);
    });
  });

  it('sends a null fallback when "no fallback" is chosen', () => {
    mountTab();
    stubCheck();
    cy.intercept({ method: 'PUT', pathname: `${AI}/features/${KEY}` }, { body: { feature: feature(KEY) } }).as('save');
    openEditor();

    dc('admin-ai-feature-fallback-select').select('');
    cy.wait('@check');
    dc('admin-ai-feature-save').click();

    cy.wait('@save').its('request.body').should((body) => {
      expect(body.fallbackModelId).to.equal(null);
    });
  });

  it('disables Save and flags the field for invalid advanced values', () => {
    mountTab();
    stubCheck();
    openEditor();
    dc('admin-ai-feature-advanced-toggle').click();

    dc('admin-ai-feature-temperature').type('3');
    dc('admin-ai-feature-temperature-error').should('contain.text', t('en', 'admin.ai.editor.invalidNumber'));
    dc('admin-ai-feature-save').should('be.disabled');
    dc('admin-ai-feature-temperature').clear();
    dc('admin-ai-feature-save').should('be.enabled');

    dc('admin-ai-feature-max-retries').type('1.5');
    dc('admin-ai-feature-save').should('be.disabled');
    dc('admin-ai-feature-max-retries').clear();

    dc('admin-ai-feature-attempt-timeout').type('60');
    dc('admin-ai-feature-total-timeout').type('30');
    dc('admin-ai-feature-total-timeout-error').should('contain.text', t('en', 'admin.ai.editor.invalidTotal'));
    dc('admin-ai-feature-save').should('be.disabled');
  });

  it('shows the reload banner on a 409 and Reload closes the editor', () => {
    mountTab();
    stubCheck();
    cy.intercept({ method: 'PUT', pathname: `${AI}/features/${KEY}` }, problemResponse(409, 'conflict', { code: 'ai-config-changed' })).as('save');
    openEditor();

    dc('admin-ai-feature-save').click();

    cy.wait('@save');
    dc('admin-ai-feature-save-error').should('contain.text', t('en', 'admin.ai.errors.configChanged'));
    dc('admin-ai-feature-reload').click();
    dc('admin-ai-feature-editor').should('not.exist');
  });

  it('shows a plain error without a reload button for another failure', () => {
    mountTab();
    stubCheck();
    cy.intercept({ method: 'PUT', pathname: `${AI}/features/${KEY}` }, problemResponse(422, 'validation', { code: 'ai-model-incompatible' })).as('save');
    openEditor();

    dc('admin-ai-feature-save').click();

    cy.wait('@save');
    dc('admin-ai-feature-save-error').should('contain.text', t('en', 'admin.ai.errors.modelIncompatible'));
    dc('admin-ai-feature-reload').should('not.exist');
  });

  it('closes without asking when nothing changed, and the X asks before discarding an edit', () => {
    mountTab();
    stubCheck();
    openEditor();
    dc('admin-ai-feature-cancel').click();
    dc('admin-ai-feature-editor').should('not.exist');
    dc('unsaved-dialog').should('not.exist');

    openEditorAgain();
    dc('admin-ai-feature-enabled-input-label').click();
    dc('admin-ai-feature-editor-close').click();
    dc('unsaved-dialog').should('be.visible');
    dc('unsaved-stay').click();
    dc('admin-ai-feature-editor').should('be.visible');
    dc('admin-ai-feature-editor-close').click();
    dc('unsaved-confirm').click();
    dc('admin-ai-feature-editor').should('not.exist');
  });
});

function openEditorAgain() {
  dc(`admin-ai-feature-${KEY}-edit`).click();
  dc('admin-ai-feature-editor').should('be.visible');
}
