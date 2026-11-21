import { useTranslation } from 'react-i18next';
import { isApiError } from '../api/problem';
import { useLanguage } from '../i18n/useLanguage';
import { Button } from '../ui/Button/Button';
import { ButtonLink } from '../ui/Button/ButtonLink';
import { ComingSoonPage } from './ComingSoonPage';
import { NotFoundPage } from './NotFoundPage';
import { paths } from './paths';
import styles from './StatusPage.module.css';
import { StatusBell } from './StatusBell';

export interface QueryErrorViewProps {
  error: unknown;
  /** Re-runs the failed query. */
  onRetry: () => void;
}

/**
 * Page-level view for a failed query, branching on the Problem Details `type`:
 * prelaunch → Coming soon, not-found → 404 page, catalogue-not-ready / network / anything else → message + retry.
 */
export function QueryErrorView({ error, onRetry }: QueryErrorViewProps) {
  const { t } = useTranslation();
  const lang = useLanguage();

  if (isApiError(error)) {
    if (error.kind === 'prelaunch') return <ComingSoonPage />;
    if (error.kind === 'not-found' || error.status === 404) return <NotFoundPage />;
  }

  let message = t('errors.generic');
  if (isApiError(error)) {
    if (error.kind === 'network') message = t('errors.network');
    else if (error.kind === 'catalogue-not-ready') message = t('errors.catalogueNotReady');
    else if (error.status === 429) message = t('errors.rateLimited');
  }

  return (
    <section className={styles.page} role="alert" data-cy="query-error">
      <StatusBell note={t('errors.note')} />
      <h1 className={styles.title} data-cy="query-error-message">
        {message}
      </h1>
      <div className={styles.actions}>
        <Button variant="primary" size="lg" onClick={onRetry} data-cy="query-error-retry">
          {t('errors.retry')}
        </Button>
        <ButtonLink to={paths.home(lang)} variant="outline" size="lg" data-cy="query-error-home">
          {t('notFound.home')}
        </ButtonLink>
      </div>
    </section>
  );
}
