import { useIsFetching, useIsMutating } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { BellIcon } from '../ui/Icon/icons';
import styles from './AppShell.module.css';

/** How long an API call may run before we explain the wait (the API scales to zero when idle). */
const SLOW_AFTER_MS = 3000;

/** Shows "Warming up the kitchen…" while any API request has been pending for a few seconds. */
export function ColdStartNotice() {
  const { t } = useTranslation();
  const busy = useIsFetching() + useIsMutating() > 0;
  const [slow, setSlow] = useState(false);

  useEffect(() => {
    if (!busy) return;
    const timer = window.setTimeout(() => {
      setSlow(true);
    }, SLOW_AFTER_MS);
    return () => {
      window.clearTimeout(timer);
      setSlow(false);
    };
  }, [busy]);

  return (
    <div role="status" aria-live="polite" data-cy="cold-start">
      {busy && slow ? (
        <div className={styles.coldStart} data-cy="cold-start-notice">
          <span className={styles.coldStartBell} aria-hidden="true">
            <BellIcon size={22} />
          </span>
          <div className={styles.coldStartText}>
            <span className={styles.coldStartTitle}>{t('coldStart.title')}</span>
            <span className={styles.coldStartBody}>{t('coldStart.body')}</span>
          </div>
        </div>
      ) : null}
    </div>
  );
}
