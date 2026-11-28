import type { QueryClient } from '@tanstack/react-query';
import type { TFunction } from 'i18next';
import { isApiError } from '../../api/problem';
import { describeAdminError } from '../admin/adminErrors';

/** True for a 403 `company-inactive`: the whole company area is switched off. */
export function isCompanyInactive(error: unknown): boolean {
  return isApiError(error) && error.status === 403 && error.problem.code === 'company-inactive';
}

/**
 * Translated message for a failed company call. Branches on the Problem Details `code` (and the status), never on
 * `title`; anything else falls back to the admin wording (stale version, not found, network ...).
 */
export function describeCompanyError(t: TFunction, error: unknown): string {
  if (isApiError(error)) {
    switch (error.problem.code) {
      case 'company-inactive':
        return t('company.errors.company-inactive');
      case 'user-not-manageable':
        return t('company.errors.user-not-manageable');
      case 'cannot-manage-self':
        return t('company.errors.cannot-manage-self');
      case 'user-deleted':
        return t('company.errors.user-deleted');
      case 'company-user-limit-reached':
        return t('company.errors.company-user-limit-reached', { limit: error.problem.limit ?? 0, used: error.problem.used ?? 0 });
      case 'email-taken':
        return t('company.errors.email-taken');
      case 'shopping-list-full':
        return t('company.errors.shopping-list-full');
      case 'fridge-full':
        return t('company.errors.fridge-full');
      case 'feature-requires-pro':
        return t('company.errors.feature-requires-pro');
      case 'company-public-approval-forbidden':
        return t('company.errors.company-public-approval-forbidden');
      case 'plan-managed-by-company':
        return t('company.errors.plan-managed-by-company');
      case 'translation-missing':
        return t('userRecipes.errors.translationMissing');
      case 'recipe-not-pending':
        return t('userRecipes.errors.notPending');
      case 'no-visibility-request':
        return t('company.errors.no-visibility-request');
      default:
        break;
    }
  }
  return describeAdminError(t, error);
}

/** Refreshes every company list and detail query (after a user, fridge or submission change). */
export function invalidateCompany(queryClient: QueryClient): void {
  void queryClient.invalidateQueries({
    predicate: (query) => typeof query.queryKey[0] === 'string' && query.queryKey[0].startsWith('/api/v1/company'),
  });
}
