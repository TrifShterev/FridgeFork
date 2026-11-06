import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate, useSearchParams } from 'react-router';
import { refreshAccessToken } from '../../api/http';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { LockIcon } from '../../ui/Icon/icons';
import styles from './Auth.module.css';
import { safeNext } from './safeNext';

/**
 * Landing page after a Google or Facebook sign-in of an existing account. The API set the HttpOnly refresh
 * cookie, so no token is ever in the URL: this page exchanges the cookie for an access token, then goes on.
 */
export function AuthExternalDonePage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const navigate = useNavigate();
  const [searchParams] = useSearchParams();
  const [next] = useState(() => safeNext(searchParams.get('next'), lang));
  const [failed, setFailed] = useState(false);
  const started = useRef(false);

  useEffect(() => {
    // StrictMode runs effects twice in development; one refresh is enough (it also rotates the cookie).
    if (started.current) return;
    started.current = true;
    void refreshAccessToken().then((token) => {
      if (token === null) setFailed(true);
      else void navigate(next ?? paths.home(lang), { replace: true });
    });
  }, [lang, navigate, next]);

  return (
    <section className={styles.page} aria-labelledby="external-done-title" data-cy="auth-external-done-page">
      <div className={styles.card}>
        <span className={styles.icon} aria-hidden="true">
          <LockIcon size={24} />
        </span>
        {failed ? (
          <>
            <h1 id="external-done-title" className={styles.title} data-cy="auth-external-done-title">
              {t('auth.externalDone.failedTitle')}
            </h1>
            <p className={styles.lead} role="alert" data-cy="auth-external-done-error">
              {t('auth.externalDone.failed')}
            </p>
            <ButtonLink to={paths.login(lang)} variant="primary" size="lg" block data-cy="auth-external-done-login">
              {t('auth.externalDone.backToLogin')}
            </ButtonLink>
          </>
        ) : (
          <>
            <h1 id="external-done-title" className={styles.title} data-cy="auth-external-done-title">
              {t('auth.login.title')}
            </h1>
            <p className={styles.hint} role="status" data-cy="auth-external-done-working">
              {t('auth.externalDone.working')}
            </p>
          </>
        )}
      </div>
    </section>
  );
}
