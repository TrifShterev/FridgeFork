import type { QueryClient } from '@tanstack/react-query';
import type { TFunction } from 'i18next';
import { isApiError } from '../../../api/problem';
import { describeAdminError } from '../adminErrors';

/** Translated message for a failed organization call. Branches on the Problem Details `code`, never on `title`. */
export function describeOrganizationError(t: TFunction, error: unknown): string {
  if (isApiError(error)) {
    switch (error.problem.code) {
      case 'registry-id-taken':
        return t('admin.organizations.errors.registry-id-taken');
      case 'organization-not-empty':
        return t('admin.organizations.errors.organization-not-empty');
      case 'email-taken':
        return t('admin.users.errors.emailTaken');
    }
  }
  return describeAdminError(t, error);
}

/** Refreshes the organization lists and details, and the user list (member counts and badges change with them). */
export function invalidateOrganizations(queryClient: QueryClient): void {
  void queryClient.invalidateQueries({
    predicate: (query) =>
      typeof query.queryKey[0] === 'string' &&
      (query.queryKey[0].startsWith('/api/v1/admin/organizations') || query.queryKey[0].startsWith('/api/v1/admin/users')),
  });
}
