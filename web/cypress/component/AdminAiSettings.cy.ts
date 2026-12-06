// AI Management, Settings tab and the overview strip: the form, seconds to milliseconds, range errors, the two cross-field
// rules, the kill-switch confirm modal, and the fake-provider and AI-off banners. The network is stubbed. Owner: qa-test.
import { createElement } from 'react';
import { AiPage } from '../../src/features/admin/ai/AiPage';
import { SettingsTab } from '../../src/features/admin/ai/SettingsTab';
import { ADMIN_USER, problemResponse } from '../support/accountFixtures';
import { AI_USER, overview, SETTINGS, stubAiReads } from '../support/aiFixtures';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

const AI = '/api/v1/admin/ai';

afterEach(endSession);

function mountSettings(ov = overview()) {
  cy.intercept({ method: 'GET', pathname: `${AI}/overview` }, { body: ov }).as('ov');
  mountConnected('en', createElement(SettingsTab), { user: AI_USER });
  cy.wait('@ov');
}

function mountPage(ov = overview()) {
  stubAiReads({ overview: ov });
  mountConnected('en', createElement(AiPage), { user: AI_USER });
  cy.wait('@ov');
}

describe('AI settings: the form', () => {
  it('shows the saved values with seconds for the durations, and Save is off until an edit', () => {
    mountSettings();

    dc('admin-ai-settings-requests-per-minute').should('have.value', '60');
    dc('admin-ai-settings-retry-base-delay').should('have.value', '1');
    dc('admin-ai-settings-total-timeout').should('have.value', '180');
    dc('admin-ai-settings-save').should('be.disabled');
  });

  it('sends seconds as milliseconds', () => {
    mountSettings();
    cy.intercept({ method: 'PUT', pathname: `${AI}/settings` }, { body: SETTINGS }).as('save');

    dc('admin-ai-settings-attempt-timeout').clear().type('45,5');
    dc('admin-ai-settings-save').click();

    cy.wait('@save').its('request.body').should('include', { attemptTimeoutMs: 45_500, totalTimeoutMs: 180_000, retryBaseDelayMs: 1000, maxRetryDelayMs: 30_000, requestsPerMinute: 60, aiEnabled: true });
    dc('admin-ai-settings-saved-toast').should('be.visible');
  });

  it('flags out-of-range and non-integer values and blocks Save', () => {
    mountSettings();

    dc('admin-ai-settings-requests-per-minute').clear().type('0');
    dc('admin-ai-settings-requests-per-minute-error').should('contain.text', t('en', 'admin.ai.settings.range', { min: 1, max: 1000 }));
    dc('admin-ai-settings-save').should('be.disabled');
    dc('admin-ai-settings-requests-per-minute').clear().type('10.5');
    dc('admin-ai-settings-save').should('be.disabled');
    dc('admin-ai-settings-requests-per-minute').clear().type('10');
    dc('admin-ai-settings-save').should('be.enabled');
    dc('admin-ai-settings-temperature').clear().type('2.5');
    dc('admin-ai-settings-save').should('be.disabled');
  });

  it('enforces max retry delay >= base delay and total timeout >= attempt timeout', () => {
    mountSettings();

    dc('admin-ai-settings-retry-max-delay').clear().type('0.5');
    dc('admin-ai-settings-retry-max-delay-error').should('exist');
    dc('admin-ai-settings-save').should('be.disabled');
    dc('admin-ai-settings-retry-max-delay').clear().type('30');
    dc('admin-ai-settings-total-timeout').clear().type('30');
    dc('admin-ai-settings-attempt-timeout').clear().type('60');
    dc('admin-ai-settings-total-timeout-error').should('contain.text', t('en', 'admin.ai.settings.totalBelowAttempt'));
    dc('admin-ai-settings-save').should('be.disabled');
  });

  it('shows the server error of a failed save', () => {
    mountSettings();
    cy.intercept({ method: 'PUT', pathname: `${AI}/settings` }, problemResponse(422, 'validation')).as('save');

    dc('admin-ai-settings-requests-per-minute').clear().type('10');
    dc('admin-ai-settings-save').click();

    cy.wait('@save');
    dc('admin-ai-settings-error').should('contain.text', t('en', 'admin.errors.validation'));
  });
});

describe('AI settings: the kill switch', () => {
  it('asks before turning AI off, and Keep on leaves it on', () => {
    mountSettings();

    dc('admin-ai-settings-kill-switch-label').click();
    dc('admin-ai-settings-kill-confirm').should('be.visible');
    dc('admin-ai-settings-kill-cancel').click();

    dc('admin-ai-settings-kill-confirm').should('not.be.visible');
    dc('admin-ai-settings-kill-switch').should('be.checked');
    dc('admin-ai-settings-save').should('be.disabled');
  });

  it('turns AI off after the confirmation and saves aiEnabled false', () => {
    mountSettings();
    cy.intercept({ method: 'PUT', pathname: `${AI}/settings` }, { body: { ...SETTINGS, aiEnabled: false } }).as('save');

    dc('admin-ai-settings-kill-switch-label').click();
    dc('admin-ai-settings-kill-confirm-button').click();
    dc('admin-ai-settings-kill-switch').should('not.be.checked');
    dc('admin-ai-settings-save').click();

    cy.wait('@save').its('request.body.aiEnabled').should('equal', false);
  });

  it('turns AI back on without a confirmation', () => {
    mountSettings(overview({ aiEnabled: false, settings: { ...SETTINGS, aiEnabled: false } }));

    dc('admin-ai-settings-kill-switch-label').click();

    dc('admin-ai-settings-kill-confirm').should('not.be.visible');
    dc('admin-ai-settings-kill-switch').should('be.checked');
  });
});

describe('AI page: the overview and the guard', () => {
  it('shows the provider strip without banners for a real, enabled provider', () => {
    mountPage();

    dc('admin-ai-overview-provider').should('contain.text', 'OpenRouter');
    dc('admin-ai-overview-calls').should('contain.text', '120');
    dc('admin-ai-fake-banner').should('not.exist');
    dc('admin-ai-killed-banner').should('not.exist');
  });

  it('shows the fake-provider and the AI-off banners', () => {
    mountPage(overview({ realCalls: false, aiEnabled: false, apiKeyConfigured: false }));

    dc('admin-ai-fake-banner').should('be.visible');
    dc('admin-ai-killed-banner').should('be.visible');
  });

  it('shows the forbidden view to an account without canManageAi', () => {
    cy.intercept({ method: 'GET', pathname: `${AI}/**` }, { statusCode: 403, body: {} }).as('any');
    mountConnected('en', createElement(AiPage), { user: ADMIN_USER });

    dc('admin-ai-forbidden').should('be.visible');
    dc('admin-ai').should('not.exist');
    dc('admin-ai-forbidden-back').should('be.visible');
  });
});
