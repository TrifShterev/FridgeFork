import { useEffect, useRef, useState, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import {
  useConfirmTwoFactorEnrolment,
  useLoginTwoFactor,
  useStartTwoFactorEnrolment,
} from '../../api/generated/endpoints/auth/auth';
import type { SessionResponse } from '../../api/generated/model/sessionResponse';
import { Button } from '../../ui/Button/Button';
import { Input } from '../../ui/Input/Input';
import styles from './Auth.module.css';
import { describeAuthError } from './authErrors';
import { QrCode } from './QrCode';

const CODE_PATTERN = /^\d{6,8}$/;

/** Splits the shared key into groups of four for manual entry: "ABCD EFGH ...". */
function groupKey(sharedKey: string): string {
  return (sharedKey.replace(/\s+/g, '').match(/.{1,4}/g) ?? []).join(' ');
}

interface StepProps {
  challengeToken: string;
  onSignedIn: (session: SessionResponse) => void;
  /** The challenge is no longer usable: go back to the password step with a message. */
  onRestart: (message: string) => void;
}

interface CodeFormProps {
  submitLabel: string;
  pending: boolean;
  error: string | null;
  onSubmit: (code: string) => void;
  prefix: string;
}

function CodeForm({ submitLabel, pending, error, onSubmit, prefix }: CodeFormProps) {
  const { t } = useTranslation();
  const [code, setCode] = useState('');
  const [invalid, setInvalid] = useState(false);
  const inputRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    if (error) inputRef.current?.focus();
  }, [error]);

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    const clean = code.replace(/\s+/g, '');
    if (!CODE_PATTERN.test(clean)) {
      setInvalid(true);
      inputRef.current?.focus();
      return;
    }
    setInvalid(false);
    onSubmit(clean);
  };

  return (
    <form className={styles.form} onSubmit={submit} noValidate data-cy={`${prefix}-form`}>
      <Input
        ref={inputRef}
        label={t('auth.code.label')}
        hint={t('auth.code.hint')}
        value={code}
        onChange={(event) => {
          setCode(event.target.value);
        }}
        inputMode="numeric"
        autoComplete="one-time-code"
        maxLength={10}
        required
        error={invalid ? t('auth.code.invalid') : undefined}
        data-cy={`${prefix}-code`}
      />
      {error ? (
        <p className={styles.formError} role="alert" data-cy={`${prefix}-error`}>
          {error}
        </p>
      ) : null}
      <Button type="submit" variant="primary" size="lg" block loading={pending} data-cy={`${prefix}-submit`}>
        {submitLabel}
      </Button>
    </form>
  );
}

/** Step 2 for an admin who already has an authenticator: the 6-digit TOTP code. */
export function CodeStep({ challengeToken, onSignedIn, onRestart }: StepProps) {
  const { t } = useTranslation();
  const [error, setError] = useState<string | null>(null);
  const mutation = useLoginTwoFactor();

  const submit = (code: string) => {
    setError(null);
    mutation.mutate(
      { data: { challengeToken, code } },
      {
        onSuccess: onSignedIn,
        onError: (failure) => {
          const view = describeAuthError(t, failure);
          if (view.restart) onRestart(view.message);
          else setError(view.message);
        },
      },
    );
  };

  return (
    <div className={styles.stepBody} data-cy="auth-code-step">
      <p className={styles.lead}>{t('auth.code.lead')}</p>
      <CodeForm
        prefix="auth-code"
        submitLabel={t('auth.code.submit')}
        pending={mutation.isPending}
        error={error}
        onSubmit={submit}
      />
    </div>
  );
}

/** Step 2 for an admin without an authenticator yet: scan the QR code (or type the key), then confirm a code. */
export function EnrolStep({ challengeToken, onSignedIn, onRestart }: StepProps) {
  const { t } = useTranslation();
  const [error, setError] = useState<string | null>(null);
  const start = useStartTwoFactorEnrolment();
  const confirm = useConfirmTwoFactorEnrolment();
  const { mutate: startEnrolment } = start;
  const requested = useRef(false);

  useEffect(() => {
    // StrictMode runs effects twice in development; the shared key must be requested once.
    if (requested.current) return;
    requested.current = true;
    startEnrolment(
      { data: { challengeToken } },
      {
        onError: (failure) => {
          const view = describeAuthError(t, failure);
          if (view.restart) onRestart(view.message);
          else setError(view.message);
        },
      },
    );
  }, [challengeToken, startEnrolment, onRestart, t]);

  const submit = (code: string) => {
    setError(null);
    confirm.mutate(
      { data: { challengeToken, code } },
      {
        onSuccess: onSignedIn,
        onError: (failure) => {
          const view = describeAuthError(t, failure);
          if (view.restart) onRestart(view.message);
          else setError(view.message);
        },
      },
    );
  };

  const enrolment = start.data;

  return (
    <div className={styles.stepBody} data-cy="auth-enrol-step">
      <p className={styles.lead}>{t('auth.enrol.lead')}</p>
      {enrolment ? (
        <div className={styles.enrol}>
          <QrCode value={enrolment.authenticatorUri} label={t('auth.enrol.qrLabel')} data-cy="auth-enrol-qr" />
          <div className={styles.manualKey}>
            <span className={styles.manualKeyLabel}>{t('auth.enrol.manualKey')}</span>
            <code className={styles.sharedKey} data-cy="auth-enrol-key">
              {groupKey(enrolment.sharedKey)}
            </code>
            <span className={styles.hint}>
              {t('auth.enrol.settings', { digits: enrolment.digits, seconds: enrolment.periodSeconds })}
            </span>
          </div>
        </div>
      ) : start.isError ? (
        <p className={styles.formError} role="alert" data-cy="auth-enrol-error">
          {error ?? t('auth.errors.generic')}
        </p>
      ) : (
        <p className={styles.hint} role="status" data-cy="auth-enrol-loading">
          {t('common.loading')}
        </p>
      )}
      {enrolment ? (
        <CodeForm
          prefix="auth-enrol"
          submitLabel={t('auth.enrol.submit')}
          pending={confirm.isPending}
          error={error}
          onSubmit={submit}
        />
      ) : null}
    </div>
  );
}
