import type { TFunction } from 'i18next';
import { isApiError } from '../../api/problem';

/** Translated message for a failed admin call. Branches on the Problem Details `type` (and status), never on `title`. */
export function describeAdminError(t: TFunction, error: unknown): string {
  if (!isApiError(error)) return t('errors.generic');
  // User management refusals carry a `code` of their own (403 and 409).
  switch (error.problem.code) {
    case 'cannot-manage-self':
      return t('admin.users.errors.cannotManageSelf');
    case 'user-not-manageable':
      return t('admin.users.errors.userNotManageable');
    case 'role-not-assignable':
      return t('admin.users.errors.roleNotAssignable');
    case 'last-owner-with-subscription':
      return t('admin.users.errors.lastOwner');
    case 'user-deleted':
      return t('admin.users.errors.userDeleted');
    case 'user-not-deleted':
      return t('admin.users.errors.userNotDeleted');
    case 'company-member-not-promotable':
      return t('admin.users.errors.companyMemberNotPromotable');
    case 'image-too-large':
      return t('admin.photo.errors.tooLarge');
    case 'unsupported-image':
    case 'invalid-image':
      return t('admin.photo.errors.unsupported');
    case 'recipe-has-no-photo':
      return t('admin.photo.errors.noPhoto');
    case 'plan-managed-by-subscription':
      return t('admin.users.errors.planManagedBySubscription');
    case 'user-has-admin-history':
      return t('admin.users.errors.userHasAdminHistory');
    case 'billing-busy':
      return t('billing.errors.billing-busy');
    case 'payment-provider-error':
      return t('admin.errors.paymentProvider');
  }
  switch (error.kind) {
    case 'network':
      return t('errors.network');
    case 'precondition-failed':
      return t('admin.errors.stale');
    case 'precondition-required':
      return t('admin.errors.preconditionRequired');
    case 'count-mismatch':
      return t('admin.errors.countMismatch', {
        expected: error.problem.expectedCount ?? 0,
        actual: error.problem.actualCount ?? 0,
      });
    case 'not-found':
      return t('admin.errors.notFound');
    case 'forbidden':
      return t('admin.errors.forbidden');
    case 'validation':
      return t('admin.errors.validation');
    default:
      if (error.status === 409) {
        switch (error.problem.code) {
          case 'recipe-deleted':
            return t('admin.errors.recipeDeleted');
          case 'recipe-already-deleted':
            return t('admin.errors.recipeAlreadyDeleted');
          case 'recipe-not-deleted':
            return t('admin.errors.recipeNotDeleted');
          default:
            return t('admin.errors.conflict');
        }
      }
      if (error.status === 429) return t('admin.photo.errors.rateLimit');
      if (error.status === 403) return t('admin.errors.forbidden');
      if (error.status === 404) return t('admin.errors.notFound');
      return t('errors.generic');
  }
}
