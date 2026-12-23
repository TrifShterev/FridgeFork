import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useLocation, useNavigate, useSearchParams } from 'react-router';
import { useIsSignedIn } from '../../api/authToken';
import { useConfirmEmail } from '../../api/generated/endpoints/auth/auth';
import { getGetCurrentUserQueryKey } from '../../api/generated/endpoints/me/me';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { CheckCircleIcon, LockIcon } from '../../ui/Icon/icons';
import { AuthShell } from './AuthShell';
import styles from './Auth.module.css';

const GUID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

interface ConfirmLink {
  userId: string;
  token: string;
}

function readLink(params: URLSearchParams): ConfirmLink | null {
  const userId = params.get('uid');
  const token = params.get('token');
  if (userId === null || token === null || token === '' || !GUID_PATTERN.test(userId)) return null;
  return { userId, token };
}

type Outcome = 'working' | 'confirmed' | 'invalid';

/**
 * Confirms the e-mail from the e-mailed link (`?uid=...&token=...`). The token is read once into state and
 * removed from the address bar, so it stays out of history, analytics and logs (like the reset-password page).
 */
export function ConfirmEmailPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const navigate = useNavigate();
  const { pathname } = useLocation();
  const queryClient = useQueryClient();
  const signedIn = useIsSignedIn();
  const [searchParams] = useSearchParams();
  const [link] = useState(() => readLink(searchParams));
  const [outcome, setOutcome] = useState<Outcome>(link === null ? 'invalid' : 'working');
  const confirm = useConfirmEmail();
  const { mutate } = confirm;
  const started = useRef(false);

  useEffect(() => {
    if (window.location.search !== '') void navigate(pathname, { replace: true });
  }, [navigate, pathname]);

  useEffect(() => {
    // StrictMode runs effects twice in development; the single-use token is sent once.
    if (link === null || started.current) return;
    started.current = true;
    mutate(
      { data: link },
      {
        onSuccess: () => {
          setOutcome('confirmed');
          // The header, banner and capabilities read the user from the cache. Cancel first: on a page load the first
          // GET /me may still be in flight, and with no data yet invalidating would reuse its pre-confirmation answer.
          const queryKey = getGetCurrentUserQueryKey();
          void queryClient.cancelQueries({ queryKey }).then(() => queryClient.invalidateQueries({ queryKey }));
        },
        onError: () => {
          setOutcome('invalid');
        },
      },
    );
  }, [link, mutate, queryClient]);

  return (
    <AuthShell labelledBy="confirm-email-title" data-cy="confirm-email-page">
        <span className={styles.icon} aria-hidden="true">
          {outcome === 'confirmed' ? <CheckCircleIcon size={24} /> : <LockIcon size={24} />}
        </span>
        {outcome === 'working' ? (
          <>
            <h1 id="confirm-email-title" className={styles.title} data-cy="confirm-email-title">
              {t('confirmEmail.title')}
            </h1>
            <p className={styles.hint} role="status" data-cy="confirm-email-working">
              {t('confirmEmail.working')}
            </p>
          </>
        ) : null}
        {outcome === 'confirmed' ? (
          <>
            <h1 id="confirm-email-title" className={styles.title} data-cy="confirm-email-title">
              {t('confirmEmail.successTitle')}
            </h1>
            <p className={styles.lead} role="status" data-cy="confirm-email-success">
              {t('confirmEmail.success')}
            </p>
            <ButtonLink to={signedIn ? paths.dashboard(lang) : paths.login(lang)} variant="primary" size="lg" block data-cy="confirm-email-continue">
              {signedIn ? t('confirmEmail.toKitchen') : t('confirmEmail.toLogin')}
            </ButtonLink>
          </>
        ) : null}
        {outcome === 'invalid' ? (
          <>
            <h1 id="confirm-email-title" className={styles.title} data-cy="confirm-email-title">
              {t('confirmEmail.invalidTitle')}
            </h1>
            <p className={styles.lead} role="alert" data-cy="confirm-email-invalid">
              {t('confirmEmail.invalid')}
            </p>
            <ButtonLink to={paths.login(lang)} variant="primary" size="lg" block data-cy="confirm-email-login">
              {t('confirmEmail.toLogin')}
            </ButtonLink>
          </>
        ) : null}
    </AuthShell>
  );
}
