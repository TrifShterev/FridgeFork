import type { TFunction } from 'i18next';
import { isApiError, type ProblemDetails } from '../../api/problem';
import { currentLanguage } from '../../i18n/i18n';
import { formatDate } from '../../ui/format';

/**
 * Why no new Business checkout link can be sent while a cancelled subscription still runs, with the date after which
 * one can (the text without a date when it is not known).
 */
export function describeBusinessEnding(t: TFunction, endsAt: string | null | undefined): string {
  const date = endsAt ? formatDate(currentLanguage(), endsAt) : '';
  return date ? t('billing.errors.business-subscription-ending-until', { date }) : t('billing.errors.business-subscription-ending');
}

/** The code-specific message, or null for a code this screen has no text for. */
function messageForCode(t: TFunction, { code, endsAt }: ProblemDetails): string | null {
  switch (code) {
    case 'business-subscription-ending':
      return describeBusinessEnding(t, endsAt);
    case 'feature-disabled':
      return t('billing.errors.feature-disabled');
    case 'plan-managed-by-company':
      return t('billing.errors.plan-managed-by-company');
    case 'plan-not-purchasable':
      return t('billing.errors.plan-not-purchasable');
    case 'subscription-exists':
      return t('billing.errors.subscription-exists');
    case 'prepaid-yearly-only':
      return t('billing.errors.prepaid-yearly-only');
    case 'consent-wording-outdated':
      return t('billing.errors.consent-wording-outdated');
    case 'billing-busy':
      return t('billing.errors.billing-busy');
    case 'payment-provider-error':
      return t('billing.errors.payment-provider-error');
    case 'billing-country-unsupported':
      return t('billing.errors.billing-country-unsupported');
    case 'tax-not-configured':
      return t('billing.errors.tax-not-configured');
    case 'withdrawal-period-over':
      return t('billing.errors.withdrawal-period-over');
    case 'withdrawal-not-eligible':
      return t('billing.errors.withdrawal-not-eligible');
    case 'no-subscription':
      return t('billing.errors.no-subscription');
    case 'subscription-not-renewing':
      return t('billing.errors.subscription-not-renewing');
    case 'plan-managed-by-subscription':
      return t('billing.errors.plan-managed-by-subscription');
    case 'refund-exceeds-remaining':
      return t('billing.errors.refund-exceeds-remaining');
    case 'payment-not-refundable':
      return t('billing.errors.payment-not-refundable');
    case 'organization-subscription':
    case 'no-company-admin':
    case 'business-subscription-exists':
    case 'no-business-subscription':
    case 'organization-inactive':
      return t(`billing.errors.${code}`);
    default:
      return null;
  }
}

/**
 * Translated message for a failed billing call (checkout, subscription, withdrawal). Branches on the status and the
 * Problem Details `code`, never on `title`.
 */
export function describeBillingError(t: TFunction, failure: unknown): string {
  if (!isApiError(failure)) return t('errors.generic');
  if (failure.kind === 'network') return t('errors.network');
  const byCode = messageForCode(t, failure.problem);
  if (byCode !== null) return byCode;
  if (failure.status === 429) return t('billing.errors.rateLimited');
  if (failure.kind === 'validation') return t('billing.errors.validation');
  if (failure.status === 502) return t('billing.errors.payment-provider-error');
  return t('billing.errors.generic');
}
