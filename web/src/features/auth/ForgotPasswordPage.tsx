import { useState, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import { useLocation } from 'react-router';
import { useForgotPassword } from '../../api/generated/endpoints/auth/auth';
import { isApiError } from '../../api/problem';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { EMAIL_PATTERN } from '../../lib/email';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { CheckCircleIcon, LockIcon } from '../../ui/Icon/icons';
import { Input } from '../../ui/Input/Input';
import styles from './Auth.module.css';
import { readAuthNavState } from './navState';

/** Asks for the account e-mail and sends a reset link. The answer is always neutral (no account enumeration). */
export function ForgotPasswordPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const forgot = useForgotPassword();
  const state: unknown = useLocation().state;
  const [email, setEmail] = useState(() => readAuthNavState(state).email ?? '');
  const [emailError, setEmailError] = useState<string | undefined>();
  const [error, setError] = useState<string | null>(null);
  const [sent, setSent] = useState(false);

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    const clean = email.trim();
    if (!EMAIL_PATTERN.test(clean)) {
      setEmailError(t('auth.login.emailInvalid'));
      return;
    }
    setEmailError(undefined);
    setError(null);
    forgot.mutate(
      { data: { email: clean } },
      {
        onSuccess: () => {
          setSent(true);
        },
        onError: (failure) => {
          if (!isApiError(failure)) {
            setError(t('auth.errors.generic'));
            return;
          }
          switch (failure.kind) {
            case 'validation':
              setEmailError(t('auth.login.emailInvalid'));
              break;
            case 'too-many-requests': {
              const minutes = Math.max(1, Math.ceil((failure.retryAfterSeconds ?? 60) / 60));
              setError(t('auth.forgot.tooManyRequests', { count: minutes }));
              break;
            }
            case 'network':
              setError(t('errors.network'));
              break;
            default:
              setError(t('auth.forgot.error'));
          }
        },
      },
    );
  };

  return (
    <section className={styles.page} aria-labelledby="forgot-password-title" data-cy="forgot-password-page">
      <div className={styles.card}>
        <span className={styles.icon} aria-hidden="true">
          {sent ? <CheckCircleIcon size={24} /> : <LockIcon size={24} />}
        </span>
        <h1 id="forgot-password-title" className={styles.title} data-cy="forgot-password-title">
          {sent ? t('auth.forgot.sentTitle') : t('auth.forgot.title')}
        </h1>

        {sent ? (
          <div className={styles.form}>
            <p className={styles.lead} role="status" data-cy="forgot-password-sent">
              {t('auth.forgot.sent')}
            </p>
            <ButtonLink to={paths.login(lang)} variant="primary" size="lg" block data-cy="forgot-password-back-to-login">
              {t('auth.forgot.backToLogin')}
            </ButtonLink>
          </div>
        ) : (
          <form className={styles.form} onSubmit={submit} noValidate data-cy="forgot-password-form">
            <p className={styles.lead}>{t('auth.forgot.lead')}</p>
            <Input
              label={t('auth.login.email')}
              type="email"
              value={email}
              onChange={(event) => {
                setEmail(event.target.value);
              }}
              autoComplete="email"
              required
              error={emailError}
              data-cy="forgot-password-email"
            />
            {error ? (
              <p className={styles.formError} role="alert" data-cy="forgot-password-error">
                {error}
              </p>
            ) : null}
            <Button type="submit" variant="primary" size="lg" block loading={forgot.isPending} data-cy="forgot-password-submit">
              {t('auth.forgot.submit')}
            </Button>
            <p className={styles.alt}>
              <ButtonLink to={paths.login(lang)} variant="ghost" size="sm" data-cy="forgot-password-login-link">
                {t('auth.forgot.backToLogin')}
              </ButtonLink>
            </p>
          </form>
        )}
      </div>
    </section>
  );
}
