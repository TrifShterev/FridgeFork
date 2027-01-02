import type { ExternalProvider } from '../../../api/generated/model/externalProvider';
import type { AvatarPresetId } from '../../../ui/Avatar/presets';
import { passwordMeetsRules } from '../passwordRules';

/** Pure, API-free model of the sign-up wizard: its steps, the draft and the client-side checks. */

export const SIGNUP_STEPS = ['account', 'profile', 'plan', 'agreements'] as const;
export type SignUpStepId = (typeof SIGNUP_STEPS)[number];

export type PlanChoice = 'free' | 'proMonthly' | 'proYearly' | 'premiumMonthly' | 'premiumYearly';
export const PLAN_CHOICES: readonly PlanChoice[] = ['free', 'proMonthly', 'proYearly', 'premiumMonthly', 'premiumYearly'];

export type ConsentId = 'terms' | 'conduct' | 'contentLicence' | 'privacy';
export const CONSENT_IDS: readonly ConsentId[] = ['terms', 'conduct', 'contentLicence', 'privacy'];

/** Everything typed into the wizard. It lives in memory only: the password and the photo are never persisted. */
export interface SignUpDraft {
  email: string;
  password: string;
  displayName: string;
  phone: string;
  addressLine: string;
  city: string;
  postCode: string;
  /** ISO 3166-1 alpha-2, or "" until chosen (the field is required). */
  countryCode: string;
  avatarPresetId: AvatarPresetId | null;
  avatarFile: File | null;
  plan: PlanChoice;
  consents: Record<ConsentId, boolean>;
  enableTwoFactor: boolean;
}

export function emptyDraft(): SignUpDraft {
  return {
    email: '',
    password: '',
    displayName: '',
    phone: '',
    addressLine: '',
    city: '',
    postCode: '',
    countryCode: '',
    avatarPresetId: null,
    avatarFile: null,
    plan: 'free',
    consents: { terms: false, conduct: false, contentLicence: false, privacy: false },
    enableTwoFactor: false,
  };
}

/** The form fields that can carry an error, each owned by exactly one step. */
export type SignUpField =
  | 'email'
  | 'password'
  | 'displayName'
  | 'phone'
  | 'addressLine'
  | 'city'
  | 'postCode'
  | 'countryCode'
  | 'avatar'
  | 'plan'
  | 'consents';

export const FIELD_STEP: Record<SignUpField, SignUpStepId> = {
  email: 'account',
  password: 'account',
  displayName: 'profile',
  phone: 'profile',
  addressLine: 'profile',
  city: 'profile',
  postCode: 'profile',
  countryCode: 'profile',
  avatar: 'profile',
  plan: 'plan',
  consents: 'agreements',
};

/** Translated messages per field. The parent fills this from the server's validation problem. */
export type SignUpFieldErrors = Partial<Record<SignUpField, string>>;

/** The first step (by order) that owns one of the errors, or null when there are none. */
export function firstStepWithError(errors: SignUpFieldErrors): number | null {
  const owners = (Object.keys(errors) as SignUpField[]).filter((field) => errors[field]).map((field) => SIGNUP_STEPS.indexOf(FIELD_STEP[field]));
  return owners.length > 0 ? Math.min(...owners) : null;
}

/** Keys under `auth.signup.errors`. */
export type SignUpErrorCode = 'emailInvalid' | 'passwordRules' | 'nameRequired' | 'phoneRequired' | 'phoneInvalid' | 'countryRequired' | 'planRequired' | 'consentsRequired';

// Mirrors the server (PhoneNumbers.Pattern): an optional "+", then 7-20 digits, spaces, brackets or dashes ...
const PHONE_PATTERN = /^\+?[0-9 ()-]{7,20}$/;
/** ... and at least 7 digits in total (ProfileLimits.MinPhoneDigits). */
const PHONE_MIN_DIGITS = 7;

export function isValidPhone(value: string): boolean {
  const phone = value.trim();
  return PHONE_PATTERN.test(phone) && (phone.match(/[0-9]/g)?.length ?? 0) >= PHONE_MIN_DIGITS;
}

const EMAIL_PATTERN = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

export function allConsentsGiven(consents: Record<ConsentId, boolean>): boolean {
  return CONSENT_IDS.every((id) => consents[id]);
}

/**
 * Client-side checks for one step. With `external` set (Google, Facebook or Apple sign-up) the e-mail and the
 * password belong to the provider, so step 1 has nothing to check.
 */
export function validateStep(step: SignUpStepId, draft: SignUpDraft, external: boolean): Partial<Record<SignUpField, SignUpErrorCode>> {
  const errors: Partial<Record<SignUpField, SignUpErrorCode>> = {};
  switch (step) {
    case 'account':
      if (!external) {
        if (!EMAIL_PATTERN.test(draft.email.trim())) errors.email = 'emailInvalid';
        if (!passwordMeetsRules(draft.password)) errors.password = 'passwordRules';
      }
      break;
    case 'profile':
      if (draft.displayName.trim() === '') errors.displayName = 'nameRequired';
      if (draft.phone.trim() === '') errors.phone = 'phoneRequired';
      else if (!isValidPhone(draft.phone)) errors.phone = 'phoneInvalid';
      if (draft.countryCode.trim() === '') errors.countryCode = 'countryRequired';
      break;
    case 'plan':
      break;
    case 'agreements':
      if (!allConsentsGiven(draft.consents)) errors.consents = 'consentsRequired';
      break;
  }
  return errors;
}

/** Plan prices, already formatted for the UI language (phase B formats the /plans response with Intl.NumberFormat). */
export interface PlanPrices {
  /** "€4.99" */
  monthly: string;
  /** "€53.89" */
  yearly: string;
  /** "€4.49" */
  yearlyPerMonth: string;
  /** 10 */
  savePercent: number;
  /** False when the price excludes VAT (Business): the card says so instead of "incl. VAT". Absent = included. */
  taxInclusive?: boolean;
}

/** The provider an external (social) sign-up started with. */
export interface ExternalSignUp {
  provider: ExternalProvider;
  email: string;
}

/** Empty optional text goes to the API as null. */
export function blankToNull(value: string): string | null {
  const trimmed = value.trim();
  return trimmed === '' ? null : trimmed;
}
