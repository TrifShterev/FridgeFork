/** Route handle for private or empty pages: the shell renders `noindex,nofollow` while any matched route carries it. */
export interface NoIndexHandle {
  noindex: true;
}

export const NOINDEX: NoIndexHandle = { noindex: true };

export function isNoIndexHandle(value: unknown): value is NoIndexHandle {
  return typeof value === 'object' && value !== null && (value as { noindex?: unknown }).noindex === true;
}

/** Handle of the auth pages (log in, sign up, password reset, confirm): private, and the shell shows the short footer. */
export interface AuthPageHandle extends NoIndexHandle {
  minimalFooter: true;
}

export const AUTH_PAGE: AuthPageHandle = { noindex: true, minimalFooter: true };

export function hasMinimalFooter(value: unknown): boolean {
  return typeof value === 'object' && value !== null && (value as { minimalFooter?: unknown }).minimalFooter === true;
}
