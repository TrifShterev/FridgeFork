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
      case 'user-deleted':
        return t('admin.organizations.admins.userLimit.deleted');
    }
  }
  return describeAdminError(t, error);
}

export const MAX_USER_LIMIT = 10000;

/** Parses the "user limit" text: a whole number 0–10000, or null when it is empty or invalid. */
export function parseUserLimit(text: string): number | null {
  const trimmed = text.trim();
  if (!/^\d{1,5}$/.test(trimmed)) return null;
  const value = Number(trimmed);
  return value <= MAX_USER_LIMIT ? value : null;
}

/** Refreshes the organization lists and details, and the user list (member counts and badges change with them). */
export function invalidateOrganizations(queryClient: QueryClient): void {
  void queryClient.invalidateQueries({
    predicate: (query) =>
      typeof query.queryKey[0] === 'string' &&
      (query.queryKey[0].startsWith('/api/v1/admin/organizations') || query.queryKey[0].startsWith('/api/v1/admin/users')),
  });
}
