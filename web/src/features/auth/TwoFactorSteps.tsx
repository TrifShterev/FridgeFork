import { useCallback, useEffect, useRef, useState, type SubmitEventHandler } from 'react';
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
import { deadlineIn } from '../../lib/countdown';
import { LockoutNotice } from './LockoutNotice';
import { QrCode } from './QrCode';
import { groupKey } from './sharedKey';
import { useCountdown } from '../../lib/useCountdown';

const CODE_PATTERN = /^\d{6,8}$/;
/** A recovery code is two groups of five letters or digits: XXXXX-XXXXX (the dash is optional when typing). */
const RECOVERY_PATTERN = /^[A-Z0-9]{10}$/;

interface StepProps {
  challengeToken: string;
  onSignedIn: (session: SessionResponse) => void;
  /**
   * The challenge is no longer usable: go back to the password step with a message.
   * `lockedSeconds` is set when the cause is a throttle wait that outlives the challenge.
   */
  onRestart: (message: string, lockedSeconds?: number) => void;
}

/**
 * Shared failure handling for the code-entry steps: shows the error, restarts when the challenge is dead,
 * and turns a throttle (`locked-out`) into a live countdown that disables submit.
 */
function useStepFailures(onRestart: StepProps['onRestart']) {
  const { t } = useTranslation();
  const [error, setError] = useState<string | null>(null);
  const [lockedUntil, setLockedUntil] = useState<number | null>(null);
  const lockedSeconds = useCountdown(lockedUntil);

  const handleFailure = useCallback(
    (failure: unknown) => {
      const view = describeAuthError(t, failure, { step: 'code' });
      if (view.restart) {
        onRestart(view.message, view.retryAfterSeconds);
      } else if (view.retryAfterSeconds !== undefined) {
        setError(null);
        setLockedUntil(deadlineIn(view.retryAfterSeconds));
      } else {
        setError(view.message);
      }
    },
    [onRestart, t],
  );

  return { error, setError, lockedSeconds, handleFailure };
}

export interface CodeFormProps {
  /** Offers a "Use a recovery code" toggle (login and turning off 2FA accept recovery codes). */
  allowRecovery?: boolean;
  submitLabel: string;
  pending: boolean;
  error: string | null;
  /** Seconds left in a sign-in throttle wait; while above 0 the countdown shows and submit is disabled. */
  lockedSeconds: number;
  onSubmit: (code: string) => void;
  prefix: string;
}

export function CodeForm({ submitLabel, pending, error, lockedSeconds, onSubmit, prefix, allowRecovery = false }: CodeFormProps) {
  const { t } = useTranslation();
  const [code, setCode] = useState('');
  const [invalid, setInvalid] = useState(false);
  const [recovery, setRecovery] = useState(false);
  const inputRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    if (error) inputRef.current?.focus();
  }, [error]);

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    if (lockedSeconds > 0) return;
    if (recovery) {
      const clean = code.replace(/[\s-]+/g, '').toUpperCase();
      if (!RECOVERY_PATTERN.test(clean)) {
        setInvalid(true);
        inputRef.current?.focus();
        return;
      }
      setInvalid(false);
      onSubmit(`${clean.slice(0, 5)}-${clean.slice(5)}`);
      return;
    }
    const clean = code.replace(/\s+/g, '');
    if (!CODE_PATTERN.test(clean)) {
      setInvalid(true);
      inputRef.current?.focus();
      return;
    }
    setInvalid(false);
    onSubmit(clean);
  };

  const toggleRecovery = () => {
    setRecovery((value) => !value);
    setCode('');
    setInvalid(false);
  };

  return (
    <form className={styles.form} onSubmit={submit} noValidate data-cy={`${prefix}-form`}>
      <Input
        ref={inputRef}
        label={recovery ? t('auth.code.recoveryLabel') : t('auth.code.label')}
        hint={recovery ? t('auth.code.recoveryHint') : t('auth.code.hint')}
        value={code}
        onChange={(event) => {
          setCode(event.target.value);
        }}
        inputMode={recovery ? 'text' : 'numeric'}
        autoComplete="one-time-code"
        autoCapitalize={recovery ? 'characters' : undefined}
        spellCheck={false}
        maxLength={recovery ? 12 : 10}
        required
        error={invalid ? (recovery ? t('auth.code.recoveryInvalid') : t('auth.code.invalid')) : undefined}
        data-cy={`${prefix}-code`}
      />
      {error ? (
        <p className={styles.formError} role="alert" data-cy={`${prefix}-error`}>
          {error}
        </p>
      ) : null}
      <LockoutNotice seconds={lockedSeconds} data-cy={`${prefix}-countdown`} />
      <Button
        type="submit"
        variant="primary"
        size="lg"
        block
        loading={pending}
        disabled={lockedSeconds > 0}
        data-cy={`${prefix}-submit`}
      >
        {submitLabel}
      </Button>
      {allowRecovery ? (
        <Button variant="link" size="sm" onClick={toggleRecovery} aria-pressed={recovery} data-cy={`${prefix}-toggle-recovery`}>
          {recovery ? t('auth.code.useAuthenticator') : t('auth.code.useRecovery')}
        </Button>
      ) : null}
    </form>
  );
}

/** Step 2 for an admin who already has an authenticator: the 6-digit TOTP code. */
export function CodeStep({ challengeToken, onSignedIn, onRestart }: StepProps) {
  const { t } = useTranslation();
  const { error, setError, lockedSeconds, handleFailure } = useStepFailures(onRestart);
  const mutation = useLoginTwoFactor();

  const submit = (code: string) => {
    setError(null);
    mutation.mutate(
      { data: { challengeToken, code } },
      {
        onSuccess: onSignedIn,
        onError: handleFailure,
      },
    );
  };

  return (
    <div className={styles.stepBody} data-cy="auth-code-step">
      <p className={styles.lead}>{t('auth.code.lead')}</p>
      <CodeForm
        prefix="auth-code"
        allowRecovery
        submitLabel={t('auth.code.submit')}
        pending={mutation.isPending}
        error={error}
        lockedSeconds={lockedSeconds}
        onSubmit={submit}
      />
    </div>
  );
}

/** Step 2 for an admin without an authenticator yet: scan the QR code (or type the key), then confirm a code. */
export function EnrolStep({ challengeToken, onSignedIn, onRestart }: StepProps) {
  const { t } = useTranslation();
  const { error, setError, lockedSeconds, handleFailure } = useStepFailures(onRestart);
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
      { onError: handleFailure },
    );
  }, [challengeToken, startEnrolment, handleFailure]);

  const submit = (code: string) => {
    setError(null);
    confirm.mutate(
      { data: { challengeToken, code } },
      {
        onSuccess: onSignedIn,
        onError: handleFailure,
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
          lockedSeconds={lockedSeconds}
          onSubmit={submit}
        />
      ) : null}
    </div>
  );
}
