import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import {
  getGetCurrentUserQueryKey,
  useConfirmMyTwoFactor,
  useDisableMyTwoFactor,
  useRegenerateMyRecoveryCodes,
  useStartMyTwoFactor,
} from '../../api/generated/endpoints/me/me';
import type { CurrentUserDto } from '../../api/generated/model/currentUserDto';
import type { EnrolmentResponse } from '../../api/generated/model/enrolmentResponse';
import { Button } from '../../ui/Button/Button';
import { Input } from '../../ui/Input/Input';
import { useToast } from '../../ui/Toast/toastContext';
import authStyles from '../auth/Auth.module.css';
import { QrCode } from '../auth/QrCode';
import { groupKey } from '../auth/sharedKey';
import { CodeForm } from '../auth/TwoFactorSteps';
import { describeTwoFactorFailure } from './accountErrors';
import styles from './Account.module.css';
import { RecoveryCodes } from './RecoveryCodes';

type Stage =
  | { name: 'idle' }
  | { name: 'password' }
  | { name: 'starting' }
  | { name: 'scan'; enrolment: EnrolmentResponse }
  | { name: 'disable' }
  | { name: 'regenerate' }
  | { name: 'codes'; codes: string[] };

export interface TwoFactorSectionProps {
  user: CurrentUserDto;
  /** `?setup=2fa`: the user chose two-factor at sign-up, so start the set-up right away. */
  autoStart: boolean;
}

/** Turn two-factor authentication on or off, and manage the recovery codes. Admin and above cannot turn it off. */
export function TwoFactorSection({ user, autoStart }: TwoFactorSectionProps) {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  const enabled = user.twoFactorEnabled;
  // Staff keep it on (the server answers 403 two-factor-required-for-role): do not offer the button.
  const canDisable = !user.capabilities.canManageRecipes;
  const [stage, setStage] = useState<Stage>(() => {
    if (!autoStart || enabled) return { name: 'idle' };
    return user.hasPassword ? { name: 'password' } : { name: 'starting' };
  });
  const [error, setError] = useState<string | null>(null);
  const start = useStartMyTwoFactor();
  const confirm = useConfirmMyTwoFactor();
  const disable = useDisableMyTwoFactor();
  const regenerate = useRegenerateMyRecoveryCodes();
  const { mutate: startMutate } = start;
  const autoStarted = useRef(false);

  const refreshUser = () => {
    void queryClient.invalidateQueries({ queryKey: getGetCurrentUserQueryKey() });
  };

  const begin = (password: string | null) => {
    setError(null);
    startMutate(
      { data: { password } },
      {
        onSuccess: (enrolment) => {
          setStage({ name: 'scan', enrolment });
        },
        onError: (failure) => {
          setError(describeTwoFactorFailure(t, failure));
          setStage(user.hasPassword ? { name: 'password' } : { name: 'idle' });
        },
      },
    );
  };

  useEffect(() => {
    // Social-only accounts have no password to ask for: set-up starts by itself (once, even in StrictMode).
    if (stage.name !== 'starting' || autoStarted.current) return;
    autoStarted.current = true;
    startMutate(
      { data: { password: null } },
      {
        onSuccess: (enrolment) => {
          setStage({ name: 'scan', enrolment });
        },
        onError: (failure) => {
          setError(describeTwoFactorFailure(t, failure));
          setStage({ name: 'idle' });
        },
      },
    );
  }, [stage.name, startMutate, t]);

  if (stage.name === 'codes') {
    return (
      <RecoveryCodes
        codes={stage.codes}
        onDone={() => {
          setStage({ name: 'idle' });
        }}
      />
    );
  }

  return (
    <section className={styles.card} aria-labelledby="account-2fa-title" data-cy="account-2fa">
      <h2 id="account-2fa-title" className={styles.h2}>
        {t('account.security.twoFactor.title')}
      </h2>
      <p className={styles.muted}>{t('account.security.twoFactor.lead')}</p>
      <p className={enabled ? authStyles.formSuccess : styles.status} role="status" data-cy="account-2fa-status">
        {enabled ? t('account.security.twoFactor.on') : t('account.security.twoFactor.off')}
      </p>
      {autoStart && !enabled ? <p className={styles.muted}>{t('account.security.twoFactor.setupNote')}</p> : null}
      {/* The code forms (scan, turn off, new codes) show their own error; this one covers the other stages, so it never appears twice. */}
      {error && (stage.name === 'idle' || stage.name === 'password' || stage.name === 'starting') ? (
        <p className={authStyles.formError} role="alert" data-cy="account-2fa-error">
          {error}
        </p>
      ) : null}

      {!enabled && stage.name === 'idle' ? (
        <div className={styles.actions}>
          <Button
            variant="primary"
            size="md"
            onClick={() => {
              if (user.hasPassword) setStage({ name: 'password' });
              else setStage({ name: 'starting' });
            }}
            data-cy="account-2fa-enable"
          >
            {t('account.security.twoFactor.enable')}
          </Button>
        </div>
      ) : null}

      {stage.name === 'password' ? (
        <PasswordForm
          pending={start.isPending}
          onSubmit={(password) => {
            begin(password);
          }}
          onCancel={() => {
            setStage({ name: 'idle' });
            setError(null);
          }}
        />
      ) : null}

      {stage.name === 'starting' ? (
        <p className={authStyles.hint} role="status" data-cy="account-2fa-starting">
          {t('common.loading')}
        </p>
      ) : null}

      {stage.name === 'scan' ? (
        <div className={authStyles.stepBody} data-cy="account-2fa-scan">
          <p className={styles.muted}>{t('account.security.twoFactor.scanLead')}</p>
          <div className={authStyles.enrol}>
            <QrCode value={stage.enrolment.authenticatorUri} label={t('auth.enrol.qrLabel')} data-cy="account-2fa-qr" />
            <div className={authStyles.manualKey}>
              <span className={authStyles.manualKeyLabel}>{t('auth.enrol.manualKey')}</span>
              <code className={authStyles.sharedKey} data-cy="account-2fa-key">
                {groupKey(stage.enrolment.sharedKey)}
              </code>
              <span className={authStyles.hint}>
                {t('auth.enrol.settings', { digits: stage.enrolment.digits, seconds: stage.enrolment.periodSeconds })}
              </span>
            </div>
          </div>
          <CodeForm
            prefix="account-2fa"
            submitLabel={t('account.security.twoFactor.confirm')}
            pending={confirm.isPending}
            error={error}
            lockedSeconds={0}
            onSubmit={(code) => {
              setError(null);
              confirm.mutate(
                { data: { code } },
                {
                  onSuccess: (result) => {
                    refreshUser();
                    toast.show({ message: t('account.security.twoFactor.enabledToast'), tone: 'success', 'data-cy': 'account-2fa-toast' });
                    setStage({ name: 'codes', codes: result.recoveryCodes });
                  },
                  onError: (failure) => {
                    setError(describeTwoFactorFailure(t, failure));
                  },
                },
              );
            }}
          />
        </div>
      ) : null}

      {enabled && stage.name === 'idle' ? (
        <div className={styles.actions}>
          {canDisable ? (
            <Button
              variant="outline"
              size="md"
              onClick={() => {
                setError(null);
                setStage({ name: 'disable' });
              }}
              data-cy="account-2fa-disable"
            >
              {t('account.security.twoFactor.disable')}
            </Button>
          ) : (
            <p className={styles.muted} data-cy="account-2fa-required">
              {t('account.security.twoFactor.requiredForRole')}
            </p>
          )}
          <Button
            variant="outline"
            size="md"
            onClick={() => {
              setError(null);
              setStage({ name: 'regenerate' });
            }}
            data-cy="account-2fa-regenerate"
          >
            {t('account.security.twoFactor.regenerate')}
          </Button>
        </div>
      ) : null}

      {stage.name === 'disable' ? (
        <DisableForm
          hasPassword={user.hasPassword}
          pending={disable.isPending}
          error={error}
          onSubmit={(proof) => {
            setError(null);
            disable.mutate(
              { data: proof.kind === 'code' ? { code: proof.value, password: null } : { code: null, password: proof.value } },
              {
                onSuccess: (updated) => {
                  queryClient.setQueryData(getGetCurrentUserQueryKey(), updated);
                  toast.show({ message: t('account.security.twoFactor.disabledToast'), tone: 'success', 'data-cy': 'account-2fa-toast' });
                  setStage({ name: 'idle' });
                },
                onError: (failure) => {
                  setError(describeTwoFactorFailure(t, failure));
                },
              },
            );
          }}
          onCancel={() => {
            setStage({ name: 'idle' });
            setError(null);
          }}
        />
      ) : null}

      {stage.name === 'regenerate' ? (
        <div className={authStyles.stepBody} data-cy="account-2fa-regenerate-form">
          <p className={styles.muted}>{t('account.security.twoFactor.regenerateLead')}</p>
          <CodeForm
            prefix="account-2fa-regenerate"
            submitLabel={t('account.security.twoFactor.regenerateSubmit')}
            pending={regenerate.isPending}
            error={error}
            lockedSeconds={0}
            onSubmit={(code) => {
              setError(null);
              regenerate.mutate(
                { data: { code } },
                {
                  onSuccess: (result) => {
                    setStage({ name: 'codes', codes: result.recoveryCodes });
                  },
                  onError: (failure) => {
                    setError(describeTwoFactorFailure(t, failure));
                  },
                },
              );
            }}
          />
          <Button
            variant="ghost"
            size="md"
            onClick={() => {
              setStage({ name: 'idle' });
              setError(null);
            }}
            data-cy="account-2fa-regenerate-cancel"
          >
            {t('account.security.twoFactor.cancel')}
          </Button>
        </div>
      ) : null}
    </section>
  );
}

interface PasswordFormProps {
  pending: boolean;
  onSubmit: (password: string) => void;
  onCancel: () => void;
}

/** Asks for the password before the authenticator set-up starts. */
function PasswordForm({ pending, onSubmit, onCancel }: PasswordFormProps) {
  const { t } = useTranslation();
  const [password, setPassword] = useState('');
  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    if (password !== '') onSubmit(password);
  };
  return (
    <form className={authStyles.form} onSubmit={submit} noValidate data-cy="account-2fa-password-form">
      <Input
        label={t('account.security.twoFactor.passwordLabel')}
        hint={t('account.security.twoFactor.passwordHint')}
        type="password"
        value={password}
        onChange={(event) => {
          setPassword(event.target.value);
        }}
        autoComplete="current-password"
        required
        data-cy="account-2fa-password"
      />
      <div className={styles.actions}>
        <Button type="submit" variant="primary" size="md" loading={pending} disabled={password === ''} data-cy="account-2fa-password-submit">
          {t('account.security.twoFactor.start')}
        </Button>
        <Button variant="ghost" size="md" onClick={onCancel} data-cy="account-2fa-password-cancel">
          {t('account.security.twoFactor.cancel')}
        </Button>
      </div>
    </form>
  );
}

interface DisableFormProps {
  hasPassword: boolean;
  pending: boolean;
  error: string | null;
  onSubmit: (proof: { kind: 'code' | 'password'; value: string }) => void;
  onCancel: () => void;
}

/** Turn off: an authenticator or recovery code, or (for accounts with a password) the password. Exactly one is sent. */
function DisableForm({ hasPassword, pending, error, onSubmit, onCancel }: DisableFormProps) {
  const { t } = useTranslation();
  const [mode, setMode] = useState<'code' | 'password'>('code');
  const [password, setPassword] = useState('');
  const submitPassword: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    if (password !== '') onSubmit({ kind: 'password', value: password });
  };

  return (
    <div className={authStyles.stepBody} data-cy="account-2fa-disable-form">
      <p className={styles.muted}>{mode === 'code' ? t('account.security.twoFactor.disableLead') : t('account.security.twoFactor.disableLeadPassword')}</p>
      {mode === 'code' ? (
        <CodeForm
          prefix="account-2fa-disable"
          allowRecovery
          submitLabel={t('account.security.twoFactor.disableSubmit')}
          pending={pending}
          error={error}
          lockedSeconds={0}
          onSubmit={(value) => {
            onSubmit({ kind: 'code', value });
          }}
        />
      ) : (
        <form className={authStyles.form} onSubmit={submitPassword} noValidate data-cy="account-2fa-disable-password-form">
          <Input
            label={t('account.security.twoFactor.passwordLabel')}
            type="password"
            value={password}
            onChange={(event) => {
              setPassword(event.target.value);
            }}
            autoComplete="current-password"
            required
            data-cy="account-2fa-disable-password"
          />
          {error ? (
            <p className={authStyles.formError} role="alert" data-cy="account-2fa-disable-password-error">
              {error}
            </p>
          ) : null}
          <Button type="submit" variant="primary" size="lg" block loading={pending} disabled={password === ''} data-cy="account-2fa-disable-password-submit">
            {t('account.security.twoFactor.disableSubmit')}
          </Button>
        </form>
      )}
      {hasPassword ? (
        <Button
          variant="link"
          size="sm"
          onClick={() => {
            setMode((current) => (current === 'code' ? 'password' : 'code'));
          }}
          data-cy="account-2fa-disable-toggle"
        >
          {mode === 'code' ? t('account.security.twoFactor.disableWithPassword') : t('account.security.twoFactor.disableWithCode')}
        </Button>
      ) : null}
      <Button variant="ghost" size="md" onClick={onCancel} data-cy="account-2fa-disable-cancel">
        {t('account.security.twoFactor.cancel')}
      </Button>
    </div>
  );
}
