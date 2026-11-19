import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { exportMyData } from '../../api/generated/endpoints/me/me';
import type { CurrentUserDto } from '../../api/generated/model/currentUserDto';
import { isApiError, isRateLimited } from '../../api/problem';
import { formatCountdown } from '../../lib/countdown';
import { Button } from '../../ui/Button/Button';
import styles from './Account.module.css';
import { DeleteAccountSection } from './DeleteAccountSection';

export interface PrivacyTabProps {
  user: CurrentUserDto;
}

type ExportState = { kind: 'idle' } | { kind: 'busy' } | { kind: 'done' } | { kind: 'error'; message: string };

/** Hands `text` to the browser as a file download (no navigation, nothing leaves the page). */
function saveTextFile(fileName: string, text: string): void {
  const url = URL.createObjectURL(new Blob([text], { type: 'application/json' }));
  const link = document.createElement('a');
  link.href = url;
  link.download = fileName;
  document.body.append(link);
  link.click();
  link.remove();
  // The download has started by the time the task ends; revoke afterwards so the browser keeps the blob long enough.
  window.setTimeout(() => {
    URL.revokeObjectURL(url);
  }, 0);
}

/**
 * "Privacy & data": a copy of the user's data (GET /me/export, called only when the button is pressed, never as an
 * automatic query) and closing the account.
 */
export function PrivacyTab({ user }: PrivacyTabProps) {
  const { t } = useTranslation();
  const [state, setState] = useState<ExportState>({ kind: 'idle' });

  const download = () => {
    if (state.kind === 'busy') return;
    setState({ kind: 'busy' });
    exportMyData().then(
      (data) => {
        saveTextFile(`fridgefork-data-${data.exportedAt.slice(0, 10)}.json`, JSON.stringify(data, null, 2));
        setState({ kind: 'done' });
      },
      (error: unknown) => {
        if (isRateLimited(error)) {
          const wait = isApiError(error) ? error.retryAfterSeconds : null;
          setState({
            kind: 'error',
            message: wait === null ? t('account.privacy.exportRateLimitedNoTime') : t('account.privacy.exportRateLimited', { time: formatCountdown(t, wait) }),
          });
        } else if (isApiError(error) && error.kind === 'network') {
          setState({ kind: 'error', message: t('errors.network') });
        } else {
          setState({ kind: 'error', message: t('account.privacy.exportError') });
        }
      },
    );
  };

  return (
    <div className={styles.tab} data-cy="account-privacy-tab">
      <section className={styles.card} aria-labelledby="account-export-title" data-cy="account-export-slot">
        <h2 id="account-export-title" className={styles.h2}>
          {t('account.privacy.exportTitle')}
        </h2>
        <p className={styles.muted}>{t('account.privacy.exportLead')}</p>
        <div className={styles.actions}>
          <Button variant="outline" size="md" loading={state.kind === 'busy'} onClick={download} data-cy="account-export-download">
            {state.kind === 'busy' ? t('account.privacy.exportBusy') : t('account.privacy.exportButton')}
          </Button>
        </div>
        {state.kind === 'done' ? (
          <p className={styles.note} role="status" data-cy="account-export-done">
            {t('account.privacy.exportDone')}
          </p>
        ) : null}
        {state.kind === 'error' ? (
          <p className={styles.formError} role="alert" data-cy="account-export-error">
            {state.message}
          </p>
        ) : null}
      </section>
      <DeleteAccountSection user={user} />
    </div>
  );
}
