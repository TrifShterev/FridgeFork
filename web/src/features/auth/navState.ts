/**
 * Router state shared between the login, forgot-password and reset-password pages.
 * State (not the URL) carries the e-mail, so it never lands in logs or the address bar.
 */
export interface AuthNavState {
  /** E-mail typed on the login form, to pre-fill the forgot-password form. */
  email?: string;
  /** Set by the reset page after a successful reset, so the login page shows a success banner. */
  passwordReset?: boolean;
}

/** Narrows `location.state` (unknown) to the fields this feature understands. */
export function readAuthNavState(state: unknown): AuthNavState {
  if (typeof state !== 'object' || state === null) return {};
  const record = state as Record<string, unknown>;
  const result: AuthNavState = {};
  if (typeof record.email === 'string') result.email = record.email;
  if (record.passwordReset === true) result.passwordReset = true;
  return result;
}
