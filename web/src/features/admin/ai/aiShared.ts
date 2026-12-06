import type { QueryClient } from '@tanstack/react-query';
import type { TFunction } from 'i18next';
import { useMemo } from 'react';
import type { AiCompatibilityIssueDto } from '../../../api/generated/model/aiCompatibilityIssueDto';
import { isApiError, type ProblemIssue } from '../../../api/problem';
import { useLanguage } from '../../../i18n/useLanguage';

/** Translated feature name and description keys, by feature key. Unknown keys fall back to the raw key. */
const FEATURE_TEXT = {
  'translate-recipes': { name: 'admin.ai.features.translateRecipes.name', description: 'admin.ai.features.translateRecipes.description' },
  'translate-products': { name: 'admin.ai.features.translateProducts.name', description: 'admin.ai.features.translateProducts.description' },
  'translate-user-recipe': {
    name: 'admin.ai.features.translateUserRecipe.name',
    description: 'admin.ai.features.translateUserRecipe.description',
  },
  'classify-recipes': { name: 'admin.ai.features.classifyRecipes.name', description: 'admin.ai.features.classifyRecipes.description' },
  'classify-products': { name: 'admin.ai.features.classifyProducts.name', description: 'admin.ai.features.classifyProducts.description' },
  'classify-product-diets': {
    name: 'admin.ai.features.classifyProductDiets.name',
    description: 'admin.ai.features.classifyProductDiets.description',
  },
  'classify-recipe-diets': {
    name: 'admin.ai.features.classifyRecipeDiets.name',
    description: 'admin.ai.features.classifyRecipeDiets.description',
  },
  'pick-recipe-photo': { name: 'admin.ai.features.pickRecipePhoto.name', description: 'admin.ai.features.pickRecipePhoto.description' },
  'structure-recipes': { name: 'admin.ai.features.structureRecipes.name', description: 'admin.ai.features.structureRecipes.description' },
  'draft-shop-hints': { name: 'admin.ai.features.draftShopHints.name', description: 'admin.ai.features.draftShopHints.description' },
  'detect-fridge-products': {
    name: 'admin.ai.features.detectFridgeProducts.name',
    description: 'admin.ai.features.detectFridgeProducts.description',
  },
  'bulk-translate': { name: 'admin.ai.features.bulkTranslate.name', description: 'admin.ai.features.bulkTranslate.description' },
  'bulk-shop-hints': { name: 'admin.ai.features.bulkShopHints.name', description: 'admin.ai.features.bulkShopHints.description' },
  'web-recipe-search': { name: 'admin.ai.features.webRecipeSearch.name', description: 'admin.ai.features.webRecipeSearch.description' },
} as const;

type FeatureKey = keyof typeof FEATURE_TEXT;

function knownFeature(key: string): key is FeatureKey {
  return Object.hasOwn(FEATURE_TEXT, key);
}

export function featureName(t: TFunction, key: string): string {
  return knownFeature(key) ? t(FEATURE_TEXT[key].name) : key;
}

export function featureDescription(t: TFunction, key: string): string {
  return knownFeature(key) ? t(FEATURE_TEXT[key].description) : '';
}

const ISSUE_TEXT = {
  'feature-unknown': 'admin.ai.issues.featureUnknown',
  'feature-not-built': 'admin.ai.issues.featureNotBuilt',
  'sync-batch-slug': 'admin.ai.issues.syncBatchSlug',
  'batch-primary-not-batch-id': 'admin.ai.issues.batchPrimaryNotBatchId',
  'batch-primary-not-capable': 'admin.ai.issues.batchPrimaryNotCapable',
  'batch-fallback-batch-slug': 'admin.ai.issues.batchFallbackBatchSlug',
  'image-input-required': 'admin.ai.issues.imageInputRequired',
  'structured-outputs-unsupported': 'admin.ai.issues.structuredOutputsUnsupported',
  'context-too-short': 'admin.ai.issues.contextTooShort',
  'model-disabled': 'admin.ai.issues.modelDisabled',
  'same-primary-and-fallback': 'admin.ai.issues.samePrimaryAndFallback',
  'capabilities-unknown': 'admin.ai.issues.capabilitiesUnknown',
} as const;

/** A compatibility finding as a translated sentence (falls back to the server's English text for an unknown code). */
export function issueMessage(t: TFunction, issue: AiCompatibilityIssueDto | ProblemIssue): string {
  const code = issue.code;
  if (Object.hasOwn(ISSUE_TEXT, code)) return t(ISSUE_TEXT[code as keyof typeof ISSUE_TEXT], { slug: issue.slug ?? '' });
  return issue.message;
}

const TEST_ERROR_TEXT = {
  'feature-not-testable': 'admin.ai.testErrors.featureNotTestable',
  'validation-failed': 'admin.ai.testErrors.validationFailed',
  timeout: 'admin.ai.testErrors.timeout',
  'provider-error': 'admin.ai.testErrors.providerError',
  'budget-exceeded': 'admin.ai.testErrors.budgetExceeded',
  'ai-unavailable': 'admin.ai.testErrors.aiUnavailable',
  'unsupported-language': 'admin.ai.testErrors.unsupportedLanguage',
} as const;

const HTTP_ERROR_CODE = /^http-(\d{3})$/;

/** A failed test's `errorCode` as a translated sentence. */
export function testErrorMessage(t: TFunction, code: string | null): string {
  if (code === null) return t('admin.ai.testErrors.unknown');
  const http = HTTP_ERROR_CODE.exec(code);
  if (http) return t('admin.ai.testErrors.http', { status: http[1] ?? '' });
  if (Object.hasOwn(TEST_ERROR_TEXT, code)) return t(TEST_ERROR_TEXT[code as keyof typeof TEST_ERROR_TEXT]);
  return t('admin.ai.testErrors.unknown');
}

/** A failed AI-management call as a translated message, branching on the Problem Details `code` and the status. */
export function describeAiError(t: TFunction, error: unknown): string {
  if (!isApiError(error)) return t('errors.generic');
  switch (error.problem.code) {
    case 'ai-config-changed':
      return t('admin.ai.errors.configChanged');
    case 'ai-model-incompatible':
      return t('admin.ai.errors.modelIncompatible');
    case 'ai-model-not-tested':
      return t('admin.ai.errors.modelNotTested');
    case 'ai-model-unknown':
      return t('admin.ai.errors.modelUnknown');
    case 'ai-model-exists':
      return t('admin.ai.errors.modelExists');
    case 'ai-model-not-in-catalogue':
      return t('admin.ai.errors.modelNotInCatalogue');
    case 'ai-catalogue-unavailable':
      return t('admin.ai.errors.catalogueUnavailable');
    case 'ai-model-in-use':
      return t('admin.ai.errors.modelInUse');
    case 'ai-config-unavailable':
      return t('admin.ai.errors.configUnavailable');
  }
  if (error.status === 429) return t('admin.ai.errors.rateLimit');
  if (error.status === 0) return t('errors.network');
  if (error.status === 403) return t('admin.errors.forbidden');
  if (error.status === 404) return t('admin.errors.notFound');
  if (error.status === 422 || error.status === 400) return t('admin.errors.validation');
  return t('errors.generic');
}

/** True when the failure means the item changed under the editor and must be reloaded. */
export function isConfigChanged(error: unknown): boolean {
  return isApiError(error) && error.problem.code === 'ai-config-changed';
}

/** Marks every cached AI-management query stale, so the lists, details and overview reload. */
export function invalidateAi(queryClient: QueryClient): Promise<void> {
  return queryClient.invalidateQueries({
    predicate: (query) => typeof query.queryKey[0] === 'string' && query.queryKey[0].startsWith('/api/v1/admin/ai'),
  });
}

/** A slug turned into a selector-safe fragment (`openai/gpt-6:batch` → `openai-gpt-6-batch`). */
export function slugSafe(slug: string): string {
  return slug.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '');
}

/** Number, currency, percent and date formatters for the current language (built once per language). */
export function useAiFormat() {
  const lang = useLanguage();
  return useMemo(() => {
    const whole = new Intl.NumberFormat(lang);
    const compact = new Intl.NumberFormat(lang, { notation: 'compact', maximumFractionDigits: 1 });
    const percent = new Intl.NumberFormat(lang, { style: 'percent', maximumFractionDigits: 1 });
    const money = new Intl.NumberFormat(lang, { style: 'currency', currency: 'USD', minimumFractionDigits: 2, maximumFractionDigits: 4 });
    const price = new Intl.NumberFormat(lang, { style: 'currency', currency: 'USD', minimumFractionDigits: 2, maximumFractionDigits: 6 });
    const seconds = new Intl.NumberFormat(lang, { maximumFractionDigits: 1 });
    const day = new Intl.DateTimeFormat(lang, { dateStyle: 'medium', timeZone: 'UTC' });
    const dateTime = new Intl.DateTimeFormat(lang, { dateStyle: 'medium', timeStyle: 'short' });
    const dayShort = new Intl.DateTimeFormat(lang, { day: 'numeric', month: 'short', timeZone: 'UTC' });
    return {
      lang,
      int: (value: number) => whole.format(value),
      compact: (value: number) => compact.format(value),
      percent: (value: number) => percent.format(value),
      money: (value: number) => money.format(value),
      price: (value: number | null) => (value === null ? '–' : price.format(value)),
      /** Milliseconds as "1.5 s" / "850 ms". */
      duration: (ms: number | null) => (ms === null ? '–' : ms >= 1000 ? `${seconds.format(ms / 1000)} s` : `${whole.format(ms)} ms`),
      /** A `yyyy-MM-dd` key (a UTC day) as a medium date. */
      day: (key: string) => {
        const date = new Date(`${key}T00:00:00Z`);
        return Number.isNaN(date.getTime()) ? key : day.format(date);
      },
      dayShort: (key: string) => {
        const date = new Date(`${key}T00:00:00Z`);
        return Number.isNaN(date.getTime()) ? key : dayShort.format(date);
      },
      dateTime: (iso: string) => {
        const date = new Date(iso);
        return Number.isNaN(date.getTime()) ? '' : dateTime.format(date);
      },
    };
  }, [lang]);
}

export type AiFormat = ReturnType<typeof useAiFormat>;
