import { useTranslation } from 'react-i18next';
import { isRouteErrorResponse, useRouteError } from 'react-router';
import { isApiError } from '../api/problem';
import { useLanguage } from '../i18n/useLanguage';
import { ButtonLink } from '../ui/Button/ButtonLink';
import { NotFoundPage } from './NotFoundPage';
import { paths } from './paths';
import styles from './StatusPage.module.css';
import { StatusBell } from './StatusBell';

/** Route error boundary inside the shell. 404s show the not-found page; anything else a generic message. */
export function RouteErrorPage() {
  const error = useRouteError();
  const { t } = useTranslation();
  const lang = useLanguage();

  if ((isRouteErrorResponse(error) && error.status === 404) || (isApiError(error) && error.status === 404)) {
    return <NotFoundPage />;
  }

  const message = isApiError(error) && error.status === 0 ? t('errors.network') : t('errors.generic');
  return (
    <section className={styles.page} role="alert" data-cy="route-error">
      <StatusBell note={t('errors.note')} />
      <h1 className={styles.title}>{message}</h1>
      <ButtonLink to={paths.home(lang)} variant="primary" size="lg" data-cy="route-error-home">
        {t('notFound.home')}
      </ButtonLink>
    </section>
  );
}
