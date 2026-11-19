import { useCallback, useEffect, useState, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, Navigate, useLocation, useNavigate, useSearchParams } from 'react-router';
import { useIsBootstrapping, useIsSignedIn } from '../../api/authToken';
import { useLogin } from '../../api/generated/endpoints/auth/auth';
import { LoginStatus } from '../../api/generated/model/loginStatus';
import type { SessionResponse } from '../../api/generated/model/sessionResponse';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { EMAIL_PATTERN } from '../../lib/email';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { Input } from '../../ui/Input/Input';
import { PasswordInput } from './PasswordInput';
import { LockIcon } from '../../ui/Icon/icons';
import styles from './Auth.module.css';
import { describeAuthError, describeExternalError } from './authErrors';
import { deadlineIn } from '../../lib/countdown';
import { useProviderHrefs } from './externalProviders';
import { LockoutNotice } from './LockoutNotice';
import { readAuthNavState } from './navState';
import { safeNext } from './safeNext';
import { useSaveGate } from './saveGateContext';
import { SocialButtons } from './SocialButtons';
import { isAdminUser, useCompleteSignIn } from './session';
import { NO_WIDGET_TOKEN, TurnstileWidget } from './TurnstileWidget';
import { CodeStep, EnrolStep } from './TwoFactorSteps';
import { useCountdown } from '../../lib/useCountdown';
import { useFocusFirstError } from '../../lib/useFocusFirstError';

type Step =
  | { name: 'credentials' }
  | { name: 'code'; challengeToken: string }
  | { name: 'enrol'; challengeToken: string };

/** Log in: e-mail + password + Turnstile, then (for admins) the TOTP code or the authenticator enrolment. */
export function LoginPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const navigate = useNavigate();
  const { replayPendingSave } = useSaveGate();
  const [searchParams] = useSearchParams();
  const location = useLocation();
  const passwordReset = readAuthNavState(location.state).passwordReset === true;
  const signedIn = useIsSignedIn();
  const bootstrapping = useIsBootstrapping();
  const completeSignIn = useCompleteSignIn();
  const login = useLogin();
  // The social sign-in callback sends an account with 2FA straight to the code step (?challenge=...).
  const [step, setStep] = useState<Step>(() => {
    const challenge = searchParams.get('challenge');
    return challenge ? { name: 'code', challengeToken: challenge } : { name: 'credentials' };
  });
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [turnstileToken, setTurnstileToken] = useState<string | null>(null);
  const [turnstileReset, setTurnstileReset] = useState(0);
  const [error, setError] = useState<string | null>(
    searchParams.get('reason') === 'expired' ? t('errors.sessionExpired') : describeExternalError(t, searchParams.get('error')),
  );
  const [fieldErrors, setFieldErrors] = useState<{ email?: string; password?: string }>({});
  const [finished, setFinished] = useState(false);
  const [lockedUntil, setLockedUntil] = useState<number | null>(null);
  const lockedSeconds = useCountdown(lockedUntil);
  const { ref: errorRef, request: requestErrorFocus } = useFocusFirstError();

  const destination = safeNext(searchParams.get('next'), lang);
  const providerHrefs = useProviderHrefs(destination ?? undefined);

  // The challenge token and the error code are read once above; take them out of the address bar and history.
  useEffect(() => {
    if (!searchParams.has('challenge') && !searchParams.has('error')) return;
    const next = new URLSearchParams(searchParams);
    next.delete('challenge');
    next.delete('error');
    const query = next.toString();
    void navigate(`${location.pathname}${query ? `?${query}` : ''}`, { replace: true });
  }, [location.pathname, navigate, searchParams]);

  const onSignedIn = useCallback(
    (session: SessionResponse) => {
      setFinished(true);
      completeSignIn(session);
      // Perform the save the guest asked for before logging in (a toast says how it went).
      replayPendingSave(session.user);
      void navigate(destination ?? (isAdminUser(session.user) ? paths.adminReview(lang) : paths.home(lang)), {
        replace: true,
      });
    },
    [completeSignIn, destination, lang, navigate, replayPendingSave],
  );

  const restart = useCallback((message: string, lockedSeconds?: number) => {
    setStep({ name: 'credentials' });
    setPassword('');
    // A throttle wait is shown as the live countdown, not as a static error.
    if (lockedSeconds === undefined) {
      setError(message);
    } else {
      setError(null);
      setLockedUntil(deadlineIn(lockedSeconds));
    }
    setTurnstileReset((value) => value + 1);
  }, []);

  const onToken = useCallback((token: string | null) => {
    setTurnstileToken(token);
  }, []);

  if (signedIn && !finished) {
    return <Navigate to={destination ?? paths.home(lang)} replace />;
  }

  const goBack = () => {
    restart('');
    setError(null);
  };

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    if (lockedSeconds > 0) return;
    const errors: { email?: string; password?: string } = {};
    if (!EMAIL_PATTERN.test(email.trim())) errors.email = t('auth.login.emailInvalid');
    if (password === '') errors.password = t('auth.login.passwordRequired');
    setFieldErrors(errors);
    if (errors.email || errors.password) {
      requestErrorFocus();
      return;
    }
    if (turnstileToken === null) {
      setError(t('auth.errors.turnstilePending'));
      requestErrorFocus();
      return;
    }
    setError(null);
    login.mutate(
      { data: { email: email.trim(), password, turnstileToken } },
      {
        onSuccess: (response) => {
          if (response.status === LoginStatus.signedIn && response.session) {
            onSignedIn(response.session);
          } else if (response.status === LoginStatus.twoFactorRequired && response.challenge) {
            setStep({ name: 'code', challengeToken: response.challenge.token });
          } else if (response.status === LoginStatus.enrolmentRequired && response.challenge) {
            setStep({ name: 'enrol', challengeToken: response.challenge.token });
          } else {
            setError(t('auth.errors.generic'));
          }
        },
        onError: (failure) => {
          const view = describeAuthError(t, failure);
          if (view.retryAfterSeconds !== undefined) {
            // Throttled: the live countdown replaces the error text and gates the submit button.
            setError(null);
            setLockedUntil(deadlineIn(view.retryAfterSeconds));
          } else {
            setError(view.message);
            requestErrorFocus();
          }
          if (view.resetTurnstile) setTurnstileReset((value) => value + 1);
        },
      },
    );
  };

  const titles = {
    credentials: t('auth.login.title'),
    code: t('auth.code.title'),
    enrol: t('auth.enrol.title'),
  } as const;

  return (
    <section className={styles.page} aria-labelledby="auth-title" data-cy="auth-login-page">
      <div className={styles.card}>
        <span className={styles.icon} aria-hidden="true">
          <LockIcon size={24} />
        </span>
        <h1 id="auth-title" className={styles.title} data-cy="auth-login-title">
          {titles[step.name]}
        </h1>
        {bootstrapping ? (
          <p className={styles.hint} role="status" data-cy="auth-login-checking">
            {t('auth.login.checking')}
          </p>
        ) : null}

        {passwordReset && step.name === 'credentials' ? (
          <p className={styles.formSuccess} role="status" data-cy="auth-login-password-changed">
            {t('auth.login.passwordChanged')}
          </p>
        ) : null}

        {step.name === 'credentials' ? (
          <form ref={errorRef} className={styles.form} onSubmit={submit} noValidate data-cy="auth-login-form">
            <p className={styles.lead}>{t('auth.login.lead')}</p>
            <SocialButtons hrefs={providerHrefs} prefix="auth-login" />
            <Input
              label={t('auth.login.email')}
              type="email"
              value={email}
              onChange={(event) => {
                setEmail(event.target.value);
              }}
              autoComplete="username"
              required
              error={fieldErrors.email}
              data-cy="auth-login-email"
            />
            <PasswordInput
              label={t('auth.login.password')}
              value={password}
              onChange={(event) => {
                setPassword(event.target.value);
              }}
              autoComplete="current-password"
              required
              aside={
                <Link
                  to={paths.forgotPassword(lang)}
                  state={{ email: email.trim() }}
                  className={styles.inlineLink}
                  data-cy="login-forgot-password"
                >
                  {t('auth.login.forgotPassword')}
                </Link>
              }
              error={fieldErrors.password}
              data-cy="auth-login-password"
            />
            <TurnstileWidget onToken={onToken} resetKey={turnstileReset} />
            {turnstileToken === NO_WIDGET_TOKEN ? (
              <p className={styles.hint} data-cy="auth-login-no-turnstile">
                {t('auth.login.noTurnstile')}
              </p>
            ) : null}
            {error ? (
              <p className={styles.formError} role="alert" data-cy="auth-login-error">
                {error}
              </p>
            ) : null}
            <LockoutNotice seconds={lockedSeconds} data-cy="auth-login-countdown" />
            <Button
              type="submit"
              variant="primary"
              size="lg"
              block
              loading={login.isPending}
              disabled={lockedSeconds > 0}
              data-cy="auth-login-submit"
            >
              {t('auth.login.submit')}
            </Button>
            <p className={styles.alt}>
              {t('auth.login.noAccount')}{' '}
              <ButtonLink to={paths.signup(lang)} variant="ghost" size="sm" data-cy="auth-login-signup">
                {t('nav.signup')}
              </ButtonLink>
            </p>
          </form>
        ) : null}

        {step.name === 'code' ? (
          <CodeStep challengeToken={step.challengeToken} onSignedIn={onSignedIn} onRestart={restart} />
        ) : null}
        {step.name === 'enrol' ? (
          <EnrolStep challengeToken={step.challengeToken} onSignedIn={onSignedIn} onRestart={restart} />
        ) : null}

        {step.name !== 'credentials' ? (
          <Button variant="ghost" size="md" block onClick={goBack} data-cy="auth-login-back">
            {t('auth.back')}
          </Button>
        ) : null}
      </div>
    </section>
  );
}
