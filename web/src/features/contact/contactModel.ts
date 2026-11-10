import { EMAIL_PATTERN } from '../../lib/email';

export const SUBJECT_IDS = ['question', 'suggestion', 'store', 'restaurant', 'producer', 'tech', 'other'] as const;
export type SubjectId = (typeof SUBJECT_IDS)[number];

/** Form fields in tab order. The first invalid one gets the focus. */
export const FIELD_ORDER = ['name', 'email', 'subject', 'message', 'consent'] as const;
export type ContactField = (typeof FIELD_ORDER)[number];

export interface ContactValues {
  name: string;
  email: string;
  company: string;
  /** A SubjectId, or '' while nothing is chosen. */
  subject: string;
  message: string;
  consent: boolean;
}

/** Keys under contact.form.errors. */
export type ContactErrorKey = 'required' | 'email' | 'subject' | 'consent';
export type ContactErrors = Partial<Record<ContactField, ContactErrorKey>>;

export const EMPTY_CONTACT: ContactValues = { name: '', email: '', company: '', subject: '', message: '', consent: false };

export const CONTACT_LIMITS = { name: 100, email: 254, company: 100, message: 4000 } as const;

export function isSubjectId(value: string): value is SubjectId {
  return (SUBJECT_IDS as readonly string[]).includes(value);
}

/** The error key shown for a field the server rejected (the server's message is not shown: it is English). */
const SERVER_ERROR_KEYS: Record<ContactField, ContactErrorKey> = {
  name: 'required',
  email: 'email',
  subject: 'subject',
  message: 'required',
  consent: 'consent',
};

/** Maps a validation problem's `errors` (camelCase field names) onto the form's fields. Other fields are ignored. */
export function serverFieldErrors(errors: Record<string, string[]> | undefined): ContactErrors {
  const mapped: ContactErrors = {};
  if (!errors) return mapped;
  for (const field of FIELD_ORDER) {
    if (errors[field] !== undefined) mapped[field] = SERVER_ERROR_KEYS[field];
  }
  return mapped;
}

/** Validates the form values. Returns the error key per invalid field (an empty object when valid). */
export function validateContact(values: ContactValues): ContactErrors {
  const errors: ContactErrors = {};
  if (values.name.trim() === '') errors.name = 'required';
  if (values.email.trim() === '') errors.email = 'required';
  else if (!EMAIL_PATTERN.test(values.email.trim())) errors.email = 'email';
  if (!isSubjectId(values.subject)) errors.subject = 'subject';
  if (values.message.trim() === '') errors.message = 'required';
  if (!values.consent) errors.consent = 'consent';
  return errors;
}

/** The first field (in form order) that has an error, or null. */
export function firstInvalidField(errors: ContactErrors): ContactField | null {
  return FIELD_ORDER.find((field) => errors[field] !== undefined) ?? null;
}
