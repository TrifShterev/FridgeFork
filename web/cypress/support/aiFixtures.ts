// Fixtures of the SuperAdmin AI Management page (features, models, catalogue, usage, settings): typed API answers and
// stub helpers for the component specs. Owner: qa-test.
import type { AiCatalogueModelDto } from '../../src/api/generated/model/aiCatalogueModelDto';
import type { AiCompatibilityIssueDto } from '../../src/api/generated/model/aiCompatibilityIssueDto';
import type { AiErrorEntryDto } from '../../src/api/generated/model/aiErrorEntryDto';
import type { AiFeatureDto } from '../../src/api/generated/model/aiFeatureDto';
import type { AiModelDto } from '../../src/api/generated/model/aiModelDto';
import type { AiModelTestRunDto } from '../../src/api/generated/model/aiModelTestRunDto';
import type { AiModelTestStatusDto } from '../../src/api/generated/model/aiModelTestStatusDto';
import type { AiOverviewDto } from '../../src/api/generated/model/aiOverviewDto';
import type { AiSettingsDto } from '../../src/api/generated/model/aiSettingsDto';
import type { AiUsageReportDto } from '../../src/api/generated/model/aiUsageReportDto';
import type { AiUsageRowDto } from '../../src/api/generated/model/aiUsageRowDto';
import type { CheckAiFeatureResponse } from '../../src/api/generated/model/checkAiFeatureResponse';
import type { CurrentUserDto } from '../../src/api/generated/model/currentUserDto';
import { SUPER_ADMIN_USER } from './accountFixtures';

export const AI_USER: CurrentUserDto = SUPER_ADMIN_USER;

export const GEMMA_ID = '00000000-0000-4000-8000-000000000001';
export const LUNA_ID = '00000000-0000-4000-8000-000000000002';
export const GEMINI_ID = '00000000-0000-4000-8000-000000000003';

export const SETTINGS: AiSettingsDto = {
  aiEnabled: true,
  requestsPerMinute: 60,
  maxRequestsPerDay: 5000,
  maxRetryAttempts: 3,
  retryBaseDelayMs: 1000,
  maxRetryDelayMs: 30_000,
  attemptTimeoutMs: 60_000,
  totalTimeoutMs: 180_000,
  temperature: 0.2,
  maxOutputTokens: 4096,
  bulkMaxOutputTokens: 16_384,
  structuredOutputs: true,
};

export function usageRow(key: string, overrides: Partial<AiUsageRowDto> = {}): AiUsageRowDto {
  return {
    key,
    calls: 10,
    items: 10,
    promptTokens: 1000,
    completionTokens: 500,
    reasoningTokens: 0,
    cachedTokens: 0,
    costUsd: 0.5,
    errors: 1,
    errorRate: 0.1,
    errorsByOutcome: [{ outcome: 'httpError', count: 1 }],
    fallbacks: 2,
    fallbackRate: 0.2,
    p50LatencyMs: 800,
    p95LatencyMs: 1500,
    ...overrides,
  };
}

export function overview(overrides: Partial<AiOverviewDto> = {}): AiOverviewDto {
  return {
    provider: 'OpenRouter',
    apiKeyConfigured: true,
    realCalls: true,
    aiEnabled: true,
    settings: SETTINGS,
    monthToDate: usageRow('2026-12', { calls: 120, costUsd: 3.25, errorRate: 0.05 }),
    featureCount: 14,
    enabledFeatureCount: 12,
    modelCount: 3,
    configVersion: 7,
    seededAt: '2026-12-01T08:00:00Z',
    updatedAt: '2026-12-05T08:00:00Z',
    ...overrides,
  };
}

export function run(modelId: string, overrides: Partial<AiModelTestRunDto> = {}): AiModelTestRunDto {
  return {
    id: 'run-1',
    modelId,
    featureKey: 'detect-fridge-products',
    passed: true,
    errorCode: null,
    errorDetail: null,
    latencyMs: 1200,
    promptTokens: 100,
    completionTokens: 50,
    costUsd: 0.002,
    ingredientAccuracy: null,
    actorId: null,
    createdAt: '2026-12-05T09:00:00Z',
    validUntil: '2026-12-12T09:00:00Z',
    countsForAssignment: true,
    ...overrides,
  };
}

export function model(id: string, slug: string, overrides: Partial<AiModelDto> = {}): AiModelDto {
  return {
    id,
    slug,
    displayName: slug.split('/')[1] ?? slug,
    provider: 'openrouter',
    enabled: true,
    source: 'seeded',
    capabilities: {
      contextLength: 128_000,
      inputModalities: ['text', 'image'],
      supportedParameters: ['temperature', 'structured_outputs'],
      acceptsImages: true,
      supportsStructuredOutputs: true,
      known: true,
    },
    pricing: { promptPerMillionUsd: 0.5, completionPerMillionUsd: 1.5, imageUsd: null, requestUsd: null },
    batchCapable: false,
    isBatchSlug: false,
    sendsTemperature: true,
    disableReasoning: false,
    createdAt: '2026-12-01T08:00:00Z',
    refreshedAt: null,
    rowVersion: `rv-${id.slice(-1)}`,
    assignedTo: [],
    latestTests: [],
    ...overrides,
  };
}

export const GEMMA = model(GEMMA_ID, 'google/gemma-4-31b-it', {
  assignedTo: [{ featureKey: 'detect-fridge-products', role: 'fallback', featureEnabled: true }],
});
export const LUNA = model(LUNA_ID, 'openai/gpt-6-luna-pro');
export const GEMINI = model(GEMINI_ID, 'google/gemini-3.5-flash-lite', {
  assignedTo: [{ featureKey: 'detect-fridge-products', role: 'primary', featureEnabled: true }],
});

export function feature(key: string, overrides: Partial<AiFeatureDto> = {}): AiFeatureDto {
  return {
    key,
    mode: 'sync',
    userFacing: false,
    needsImage: false,
    minContextLength: 8000,
    canBeEnabled: true,
    notBuilt: false,
    testable: true,
    enabled: true,
    available: true,
    primary: { id: GEMINI_ID, slug: GEMINI.slug, displayName: GEMINI.displayName, enabled: true },
    fallback: { id: GEMMA_ID, slug: GEMMA.slug, displayName: GEMMA.displayName, enabled: true },
    parameters: {
      attemptTimeoutMs: null,
      effectiveAttemptTimeoutMs: 60_000,
      totalTimeoutMs: null,
      effectiveTotalTimeoutMs: 180_000,
      effectiveCallTimeoutMs: 180_000,
      maxRetries: null,
      effectiveMaxRetries: 3,
      transientRetries: null,
      effectiveTransientRetries: 2,
      temperature: null,
      effectiveTemperature: 0.2,
      maxOutputTokens: null,
      effectiveMaxOutputTokens: 4096,
      structuredOutputs: true,
      effectiveStructuredOutputs: true,
      imageFirst: false,
      dataCollectionDeny: false,
    },
    existing: false,
    updatedAt: '2026-12-05T08:00:00Z',
    updatedBy: null,
    rowVersion: `fv-${key}`,
    last24h: { calls: 40, errors: 4, errorRate: 0.1, fallbacks: 2, fallbackRate: 0.05, successRate: 0.9, costUsd: 0.2, p95LatencyMs: 900 },
    ...overrides,
  };
}

export const FEATURES: AiFeatureDto[] = [
  feature('detect-fridge-products', { needsImage: true, userFacing: true, existing: true }),
  feature('translate-recipes', { mode: 'batch', existing: true }),
  feature('web-recipe-search', { enabled: false, notBuilt: true, testable: false }),
];

export function status(m: typeof GEMMA, overrides: Partial<AiModelTestStatusDto> = {}): AiModelTestStatusDto {
  return { modelId: m.id, slug: m.slug, role: 'primary', newToRoute: false, testRequired: false, latestPassing: null, satisfied: true, ...overrides };
}

export function check(overrides: Partial<CheckAiFeatureResponse> = {}): CheckAiFeatureResponse {
  return {
    compatible: true,
    testRequirementMet: true,
    canSave: true,
    issues: [],
    primary: status(GEMINI),
    fallback: status(GEMMA, { role: 'fallback' }),
    ...overrides,
  };
}

export function issue(code: string, severity: 'error' | 'warning', slug: string | null = null): AiCompatibilityIssueDto {
  return { code, severity, message: `server text ${code}`, role: 'primary', slug };
}

export function catalogueModel(slug: string, overrides: Partial<AiCatalogueModelDto> = {}): AiCatalogueModelDto {
  return {
    slug,
    name: slug.split('/')[1] ?? slug,
    capabilities: { contextLength: 200_000, inputModalities: ['text'], supportedParameters: ['temperature'], acceptsImages: false, supportsStructuredOutputs: true, known: true },
    pricing: { promptPerMillionUsd: 1, completionPerMillionUsd: 2, imageUsd: null, requestUsd: null },
    batchCapable: false,
    isBatchSlug: false,
    supportsTemperature: true,
    registeredModelId: null,
    ...overrides,
  };
}

export function usageReport(groupBy: AiUsageReportDto['groupBy'], rows: AiUsageRowDto[], totals?: AiUsageRowDto): AiUsageReportDto {
  return { from: '2026-11-07', to: '2026-12-06', feature: null, model: null, groupBy, rows, totals: totals ?? usageRow('total', { calls: rows.reduce((n, r) => n + r.calls, 0) }) };
}

export function errorEntry(overrides: Partial<AiErrorEntryDto> = {}): AiErrorEntryDto {
  return { createdAt: '2026-12-05T10:00:00Z', featureKey: 'detect-fridge-products', tier: 'primary', requestedModel: GEMINI.slug, outcome: 'httpError', httpStatus: 503, latencyMs: 1200, source: 'api', ...overrides };
}

const AI = '/api/v1/admin/ai';

/** Stubs the read routes every tab of the page uses (overview, features, models). Returns nothing; alias names are `ov`, `features`, `models`. */
export function stubAiReads(options: { overview?: AiOverviewDto; features?: AiFeatureDto[]; models?: AiModelDto[] } = {}): void {
  cy.intercept({ method: 'GET', pathname: `${AI}/overview` }, { body: options.overview ?? overview() }).as('ov');
  cy.intercept({ method: 'GET', pathname: `${AI}/features` }, { body: { aiEnabled: true, items: options.features ?? FEATURES } }).as('features');
  cy.intercept({ method: 'GET', pathname: `${AI}/models` }, { body: { items: options.models ?? [GEMINI, GEMMA, LUNA] } }).as('models');
}
