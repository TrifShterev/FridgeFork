import type { TFunction } from 'i18next';
import { isApiError } from '../../../api/problem';
import { describePasswordErrors } from '../passwordRules';
import type { SignUpFieldErrors } from './signupModel';

export interface SignUpFailure {
  /** Field errors; the wizard jumps to the step that owns the first one. */
  fields?: SignUpFieldErrors;
  /** A general message shown under the form. */
  form?: string;
  /** The Turnstile token is single-use: reset the widget. */
  resetTurnstile: boolean;
}

/**
 * Maps a failed `POST /auth/register` or `/auth/register/external` to translated messages.
 * Branches on the Problem Details `type`, the 409 `code` and the validation field names, never on `title`.
 */
export function describeSignUpFailure(t: TFunction, failure: unknown): SignUpFailure {
  if (!isApiError(failure)) return { form: t('auth.signup.errors.generic'), resetTurnstile: true };

  if (failure.status === 409) {
    if (failure.problem.code === 'email-taken') return { fields: { email: t('auth.signup.errors.emailTaken') }, resetTurnstile: true };
    if (failure.problem.code === 'external-login-taken') return { form: t('auth.signup.errors.externalTaken'), resetTurnstile: true };
    return { form: t('auth.signup.errors.generic'), resetTurnstile: true };
  }

  switch (failure.kind) {
    case 'turnstile-failed':
      return { form: t('auth.errors.turnstileFailed'), resetTurnstile: true };
    case 'prelaunch':
      return { form: t('auth.signup.errors.prelaunch'), resetTurnstile: true };
    case 'invalid-token':
      return { form: t('auth.signup.errors.invalidTicket'), resetTurnstile: true };
    case 'too-many-requests':
      return { form: t('auth.errors.tooManyRequests'), resetTurnstile: true };
    case 'invalid-origin':
      return { form: t('auth.errors.invalidOrigin'), resetTurnstile: true };
    case 'network':
      return { form: t('errors.network'), resetTurnstile: false };
    case 'validation':
      return describeValidation(t, failure.problem.errors ?? {});
    default:
      return { form: t('auth.signup.errors.generic'), resetTurnstile: true };
  }
}

function describeValidation(t: TFunction, errors: Record<string, string[]>): SignUpFailure {
  const fields: SignUpFieldErrors = {};
  let form: string | undefined;
  for (const [key, messages] of Object.entries(errors)) {
    const name = key.toLowerCase();
    const first = messages[0];
    if (name === 'email') fields.email = t('auth.signup.errors.emailInvalid');
    else if (name === 'password') fields.password = describePasswordErrors(t, messages)[0] ?? t('auth.signup.errors.passwordRules');
    else if (name === 'displayname') fields.displayName = t('auth.signup.errors.nameRequired');
    else if (name === 'phone') fields.phone = t('auth.signup.errors.phoneInvalid');
    else if (name === 'avatarpresetid') fields.avatar = t('auth.signup.errors.avatarInvalid');
    else if (name === 'plan') fields.plan = t('auth.signup.errors.planRequired');
    else if (name === 'consents.version') fields.consents = t('auth.signup.errors.legalVersion');
    else if (name.startsWith('consents')) fields.consents ??= t('auth.signup.errors.consentsRequired');
    else if (name === 'addressline' && first) fields.addressLine = first;
    else if (name === 'city' && first) fields.city = first;
    else if (name === 'postcode' && first) fields.postCode = first;
    else if (name === 'countrycode') fields.countryCode = t('auth.signup.errors.countryRequired');
    else if (name === 'ticket') form = t('auth.signup.errors.invalidTicket');
    else if (name === 'turnstiletoken') form = t('auth.errors.turnstileFailed');
  }
  if (Object.keys(fields).length === 0 && form === undefined) form = t('auth.signup.errors.generic');
  return { fields, ...(form ? { form } : {}), resetTurnstile: true };
}
