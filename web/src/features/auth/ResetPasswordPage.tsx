import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useState, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import { useLocation, useNavigate, useSearchParams } from 'react-router';
import { clearSession } from '../../api/authToken';
import { useResetPassword } from '../../api/generated/endpoints/auth/auth';
import { isApiError } from '../../api/problem';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { LockIcon } from '../../ui/Icon/icons';
import { Input } from '../../ui/Input/Input';
import styles from './Auth.module.css';
import { checkPasswordRules, describePasswordErrors, PASSWORD_RULE_IDS, passwordMeetsRules } from './passwordRules';

const GUID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

interface ResetLink {
  userId: string;
  token: string;
}

/** The link parameters, or null when either is missing or the uid is not a GUID. */
function readLink(params: URLSearchParams): ResetLink | null {
  const userId = params.get('uid');
  const token = params.get('token');
  if (userId === null || token === null || token === '' || !GUID_PATTERN.test(userId)) return null;
  return { userId, token };
}

/**
 * Sets a new password from the e-mailed link (`?uid=...&token=...`). The token is read once into
 * component state and removed from the address bar, so it does not stay in history, analytics or logs.
 */
export function ResetPasswordPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { pathname } = useLocation();
  const [searchParams] = useSearchParams();
  const reset = useResetPassword();
  // Read once on mount: the effect below clears the query string, state keeps the values.
  const [link] = useState(() => readLink(searchParams));
  const [linkRejected, setLinkRejected] = useState(false);
  const [password, setPassword] = useState('');
  const [confirm, setConfirm] = useState('');
  const [visible, setVisible] = useState(false);
  const [passwordErrors, setPasswordErrors] = useState<string[]>([]);
  const [confirmError, setConfirmError] = useState<string | undefined>();
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    // Router-aware equivalent of history.replaceState: the token leaves the address bar and the history entry.
    if (window.location.search !== '') void navigate(pathname, { replace: true });
  }, [navigate, pathname]);

  const rules = checkPasswordRules(password);

  if (link === null || linkRejected) {
    return (
      <section className={styles.page} aria-labelledby="reset-password-title" data-cy="reset-password-page">
        <div className={styles.card}>
          <span className={styles.icon} aria-hidden="true">
            <LockIcon size={24} />
          </span>
          <h1 id="reset-password-title" className={styles.title} data-cy="reset-password-title">
            {t('auth.reset.invalidTitle')}
          </h1>
          <p className={styles.lead} role="alert" data-cy="reset-password-invalid">
            {t('auth.reset.invalid')}
          </p>
          <ButtonLink to={paths.forgotPassword(lang)} variant="primary" size="lg" block data-cy="reset-password-request-new">
            {t('auth.reset.requestNew')}
          </ButtonLink>
        </div>
      </section>
    );
  }

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    setError(null);
    const mismatch = password !== confirm;
    setConfirmError(mismatch ? t('auth.reset.mismatch') : undefined);
    const weak = !passwordMeetsRules(password);
    setPasswordErrors(weak ? [t('auth.reset.rulesNotMet')] : []);
    if (mismatch || weak) return;
    reset.mutate(
      { data: { userId: link.userId, token: link.token, newPassword: password } },
      {
        onSuccess: () => {
          // Every session of the account was ended on the server: forget ours too.
          clearSession();
          queryClient.removeQueries();
          void navigate(paths.login(lang), { replace: true, state: { passwordReset: true } });
        },
        onError: (failure) => {
          if (!isApiError(failure)) {
            setError(t('auth.errors.generic'));
            return;
          }
          switch (failure.kind) {
            case 'invalid-token':
              setLinkRejected(true);
              break;
            case 'validation': {
              const errors = failure.problem.errors ?? {};
              const passwordMessages = errors.newPassword ?? errors.NewPassword;
              if (passwordMessages) setPasswordErrors(describePasswordErrors(t, passwordMessages));
              else if (errors.userId ?? errors.token ?? errors.UserId ?? errors.Token) setLinkRejected(true);
              else setError(t('auth.errors.validation'));
              break;
            }
            case 'too-many-requests':
              setError(t('auth.errors.tooManyRequests'));
              break;
            case 'network':
              setError(t('errors.network'));
              break;
            default:
              setError(t('auth.reset.error'));
          }
        },
      },
    );
  };

  const toggle = (
    <Button
      variant="link"
      size="sm"
      onClick={() => {
        setVisible((value) => !value);
      }}
      aria-pressed={visible}
      data-cy="reset-password-toggle-visibility"
    >
      {visible ? t('auth.reset.hide') : t('auth.reset.show')}
    </Button>
  );

  return (
    <section className={styles.page} aria-labelledby="reset-password-title" data-cy="reset-password-page">
      <div className={styles.card}>
        <span className={styles.icon} aria-hidden="true">
          <LockIcon size={24} />
        </span>
        <h1 id="reset-password-title" className={styles.title} data-cy="reset-password-title">
          {t('auth.reset.title')}
        </h1>
        <form className={styles.form} onSubmit={submit} noValidate data-cy="reset-password-form">
          <p className={styles.lead}>{t('auth.reset.lead')}</p>
          <Input
            label={t('auth.reset.newPassword')}
            type={visible ? 'text' : 'password'}
            value={password}
            onChange={(event) => {
              setPassword(event.target.value);
            }}
            autoComplete="new-password"
            required
            labelAside={toggle}
            data-cy="reset-password-new"
          />
          <ul className={styles.rules} aria-label={t('auth.reset.rulesTitle')} data-cy="reset-password-rules">
            {PASSWORD_RULE_IDS.map((id) => (
              <li
                key={id}
                className={rules[id] ? `${styles.rule} ${styles.ruleMet}` : styles.rule}
                data-met={rules[id]}
                data-cy={`reset-password-rule-${id}`}
              >
                {t(`auth.reset.rules.${id}`)}
              </li>
            ))}
          </ul>
          <Input
            label={t('auth.reset.confirmPassword')}
            type={visible ? 'text' : 'password'}
            value={confirm}
            onChange={(event) => {
              setConfirm(event.target.value);
            }}
            autoComplete="new-password"
            required
            error={confirmError}
            data-cy="reset-password-confirm"
          />
          {passwordErrors.length > 0 ? (
            <ul className={`${styles.formError} ${styles.errorList}`} role="alert" data-cy="reset-password-password-errors">
              {passwordErrors.map((message) => (
                <li key={message}>{message}</li>
              ))}
            </ul>
          ) : null}
          {error ? (
            <p className={styles.formError} role="alert" data-cy="reset-password-error">
              {error}
            </p>
          ) : null}
          <Button type="submit" variant="primary" size="lg" block loading={reset.isPending} data-cy="reset-password-submit">
            {t('auth.reset.submit')}
          </Button>
        </form>
      </div>
    </section>
  );
}
