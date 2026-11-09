import { useId, useState, type SubmitEventHandler } from 'react';
import { Trans, useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { Checkbox } from '../../ui/Checkbox/Checkbox';
import { Input } from '../../ui/Input/Input';
import { Select, type SelectOption } from '../../ui/Select/Select';
import { Textarea } from '../../ui/Textarea/Textarea';
import { submitContactMessage } from './contactApi';
import {
  CONTACT_LIMITS,
  EMPTY_CONTACT,
  SUBJECT_IDS,
  firstInvalidField,
  validateContact,
  type ContactErrors,
  type ContactField,
  type ContactValues,
} from './contactModel';
import styles from './ContactForm.module.css';

type Status = 'idle' | 'sending' | 'success' | 'failure';

export interface ContactFormProps {
  /** Sends the validated values. Reject to show the failure message. Defaults to the API stub. */
  onSubmit?: (values: ContactValues) => Promise<void>;
  /** Selector of the form element. The fields are `contact-<field>`. */
  'data-cy'?: string;
}

/** The contact form: hand-rolled validation, localized errors, focus on the first invalid field. */
export function ContactForm({ onSubmit = submitContactMessage, 'data-cy': dataCy = 'contact-form' }: ContactFormProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const base = useId();
  const [values, setValues] = useState<ContactValues>(EMPTY_CONTACT);
  const [errors, setErrors] = useState<ContactErrors>({});
  const [status, setStatus] = useState<Status>('idle');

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
    setStatus('sending');
    onSubmit(values).then(
      () => {
        setStatus('success');
        setValues(EMPTY_CONTACT);
      },
      () => {
        setStatus('failure');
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
          {t('contact.form.failure')}
        </p>
      ) : null}
      <p className={styles.dataUse} data-cy="contact-data-use">
        <Trans i18nKey="contact.form.dataUse" components={{ policy: <Link to={paths.privacy(lang)} className={styles.link} /> }} />
      </p>
    </form>
  );
}
