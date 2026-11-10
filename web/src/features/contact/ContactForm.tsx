import { useId, useState, type SubmitEventHandler } from 'react';
import { Trans, useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { isApiError } from '../../api/problem';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { Checkbox } from '../../ui/Checkbox/Checkbox';
import { Input } from '../../ui/Input/Input';
import { Select, type SelectOption } from '../../ui/Select/Select';
import { Textarea } from '../../ui/Textarea/Textarea';
import { TurnstileWidget } from '../auth/TurnstileWidget';
import { CONTACT_EMAIL } from './contactDetails';
import {
  CONTACT_LIMITS,
  EMPTY_CONTACT,
  SUBJECT_IDS,
  firstInvalidField,
  serverFieldErrors,
  validateContact,
  type ContactErrors,
  type ContactField,
  type ContactValues,
} from './contactModel';
import styles from './ContactForm.module.css';

type Status = 'idle' | 'sending' | 'success' | 'failure';

export interface ContactFormProps {
  /**
   * Sends the validated values and the Turnstile token. Reject to show the failure message (an ApiError gets its
   * specific message). `ConnectedContactForm` supplies the generated mutation.
   */
  onSubmit: (values: ContactValues, turnstileToken: string) => Promise<void>;
  /** Selector of the form element. The fields are `contact-<field>`. */
  'data-cy'?: string;
}

/** The contact form: hand-rolled validation, localized errors, focus on the first invalid field. */
export function ContactForm({ onSubmit, 'data-cy': dataCy = 'contact-form' }: ContactFormProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const base = useId();
  const [values, setValues] = useState<ContactValues>(EMPTY_CONTACT);
  const [errors, setErrors] = useState<ContactErrors>({});
  const [status, setStatus] = useState<Status>('idle');
  const [failure, setFailure] = useState('');
  const [turnstileToken, setTurnstileToken] = useState<string | null>(null);
  const [turnstileReset, setTurnstileReset] = useState(0);

  const fieldId = (field: ContactField | 'company') => `${base}-${field}`;
  const errorText = (field: ContactField): string | undefined => {
    const key = errors[field];
    return key ? t(`contact.form.errors.${key}`) : undefined;
  };

  /** Updates a value and clears that field's error (the user is fixing it). */
  function change<K extends keyof ContactValues>(field: K, value: ContactValues[K]) {
    setValues((previous) => ({ ...previous, [field]: value }));
    setErrors((previous) => {
      if (!(field in previous)) return previous;
      return Object.fromEntries(Object.entries(previous).filter(([name]) => name !== field));
    });
  }

  const subjectOptions: SelectOption[] = [
    { value: '', label: '' },
    ...SUBJECT_IDS.map((id) => ({ value: id, label: t(`contact.form.subjects.${id}`) })),
  ];

  /** Maps a failed send to field errors or to the message in the failure region. */
  function showFailure(error: unknown) {
    if (!isApiError(error)) {
      setFailure(t('contact.form.failure'));
      setStatus('failure');
      return;
    }
    switch (error.kind) {
      case 'too-many-requests': {
        const minutes = Math.max(1, Math.ceil((error.retryAfterSeconds ?? 60) / 60));
        setFailure(t('contact.form.tooManyRequests', { count: minutes }));
        break;
      }
      case 'turnstile-failed':
        setFailure(t('contact.form.turnstileFailed'));
        break;
      case 'validation': {
        const fieldErrors = serverFieldErrors(error.problem.errors);
        const first = firstInvalidField(fieldErrors);
        if (first !== null) {
          setErrors(fieldErrors);
          setStatus('idle');
          document.getElementById(fieldId(first))?.focus();
          return;
        }
        setFailure(t('contact.form.failure'));
        break;
      }
      case 'network':
        setFailure(t('errors.network'));
        break;
      case 'email-unavailable':
        setFailure(t('contact.form.unavailable', { email: CONTACT_EMAIL }));
        break;
      default:
        setFailure(error.status === 503 ? t('contact.form.unavailable', { email: CONTACT_EMAIL }) : t('contact.form.failure'));
    }
    setStatus('failure');
  }

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    if (status === 'sending') return;
    const found = validateContact(values);
    setErrors(found);
    const first = firstInvalidField(found);
    if (first !== null) {
      setStatus('idle');
      document.getElementById(fieldId(first))?.focus();
      return;
    }
    if (turnstileToken === null) {
      setFailure(t('auth.errors.turnstilePending'));
      setStatus('failure');
      return;
    }
    setStatus('sending');
    onSubmit(values, turnstileToken).then(
      () => {
        setStatus('success');
        setValues(EMPTY_CONTACT);
        setTurnstileReset((value) => value + 1);
      },
      (error: unknown) => {
        // A Turnstile token is single-use: get a fresh one whatever the outcome.
        setTurnstileReset((value) => value + 1);
        showFailure(error);
      },
    );
  };

  return (
    <form className={styles.form} onSubmit={submit} noValidate data-cy={dataCy}>
      <div className={styles.row}>
        <Input
          id={fieldId('name')}
          label={t('contact.form.labels.name')}
          value={values.name}
          onChange={(event) => {
            change('name', event.target.value);
          }}
          autoComplete="name"
          maxLength={CONTACT_LIMITS.name}
          required
          error={errorText('name')}
          data-cy="contact-name"
        />
        <Input
          id={fieldId('email')}
          label={t('contact.form.labels.email')}
          type="email"
          value={values.email}
          onChange={(event) => {
            change('email', event.target.value);
          }}
          autoComplete="email"
          maxLength={CONTACT_LIMITS.email}
          required
          error={errorText('email')}
          data-cy="contact-email"
        />
      </div>
      <div className={styles.row}>
        <Input
          id={fieldId('company')}
          label={`${t('contact.form.labels.company')} ${t('contact.form.optional')}`}
          value={values.company}
          onChange={(event) => {
            change('company', event.target.value);
          }}
          autoComplete="organization"
          maxLength={CONTACT_LIMITS.company}
          data-cy="contact-company"
        />
        <Select
          id={fieldId('subject')}
          label={t('contact.form.labels.subject')}
          options={subjectOptions}
          value={values.subject}
          onChange={(event) => {
            change('subject', event.target.value);
          }}
          required
          error={errorText('subject')}
          data-cy="contact-subject"
        />
      </div>
      <Textarea
        id={fieldId('message')}
        label={t('contact.form.labels.message')}
        rows={6}
        value={values.message}
        onChange={(event) => {
          change('message', event.target.value);
        }}
        maxLength={CONTACT_LIMITS.message}
        required
        error={errorText('message')}
        data-cy="contact-message"
      />
      <Checkbox
        id={fieldId('consent')}
        checked={values.consent}
        onChange={(checked) => {
          change('consent', checked);
        }}
        label={
          <Trans
            i18nKey="contact.form.consent"
            components={{ policy: <a href={paths.privacy(lang)} target="_blank" rel="noopener noreferrer" className={styles.link} /> }}
          />
        }
        error={errorText('consent')}
        data-cy="contact-consent"
      />
      {/* Empty (and hidden by CSS) when no Turnstile site key is configured. */}
      <div className={styles.turnstile} data-cy="contact-turnstile">
        <TurnstileWidget onToken={setTurnstileToken} resetKey={turnstileReset} />
      </div>
      <div className={styles.actions}>
        <Button type="submit" variant="primary" size="lg" loading={status === 'sending'} data-cy="contact-submit">
          {status === 'sending' ? t('contact.form.sending') : t('contact.form.submit')}
        </Button>
      </div>
      {/* The live region exists before the message arrives, so screen readers announce it. */}
      <div role="status">
        {status === 'success' ? (
          <p className={styles.success} data-cy="contact-success">
            {t('contact.form.success')}
          </p>
        ) : null}
      </div>
      {status === 'failure' ? (
        <p className={styles.failure} role="alert" data-cy="contact-failure">
          {failure}
        </p>
      ) : null}
      <p className={styles.dataUse} data-cy="contact-data-use">
        <Trans i18nKey="contact.form.dataUse" components={{ policy: <Link to={paths.privacy(lang)} className={styles.link} /> }} />
      </p>
    </form>
  );
}
