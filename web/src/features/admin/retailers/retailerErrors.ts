import type { TFunction } from 'i18next';
import { isApiError } from '../../../api/problem';
import { describeAdminError } from '../adminErrors';

/** Message for a failed retailer, grant or shop-hint call. Branches on the Problem Details `code`, then falls back to the admin errors. */
export function describeRetailerError(t: TFunction, error: unknown): string {
  if (isApiError(error)) {
    switch (error.problem.code) {
      case 'retailer-code-taken':
        return t('admin.retailers.errors.codeTaken');
      case 'retailer-grant-exists':
        return t('admin.retailers.errors.grantExists');
      case 'product-translation-missing':
        return t('admin.shopHints.errors.translationMissing');
    }
    if (error.status === 404) return t('admin.retailers.errors.notFound');
  }
  return describeAdminError(t, error);
}
