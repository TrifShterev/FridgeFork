import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '../../ui/Button/Button';
import styles from './Account.module.css';

export interface RecoveryCodesProps {
  codes: readonly string[];
  /** Called when the user confirms they saved the codes. They are never shown again. */
  onDone: () => void;
}

/** The 10 recovery codes, shown once, with copy and print. Plain text only. */
export function RecoveryCodes({ codes, onDone }: RecoveryCodesProps) {
  const { t } = useTranslation();
  const [copied, setCopied] = useState(false);

  const copy = () => {
    // Clipboard access can be refused (no permission, insecure context): the codes stay on screen either way.
    navigator.clipboard
      .writeText(codes.join('\n'))
      .then(() => {
        setCopied(true);
      })
      .catch(() => {
        setCopied(false);
      });
  };

  return (
    <section className={styles.card} aria-labelledby="account-recovery-title" data-cy="account-recovery">
      <h2 id="account-recovery-title" className={styles.h2} data-cy="account-recovery-title">
        {t('account.security.twoFactor.recoveryTitle')}
      </h2>
      <p className={styles.muted}>{t('account.security.twoFactor.recoveryLead')}</p>
      <ul className={styles.codes} aria-label={t('account.security.twoFactor.recoveryList')} data-cy="account-recovery-list">
        {codes.map((code) => (
          <li key={code} className={styles.code} data-cy="account-recovery-code">
            {code}
          </li>
        ))}
      </ul>
      <div className={styles.actions}>
        <Button variant="outline" size="md" onClick={copy} data-cy="account-recovery-copy">
          {copied ? t('account.security.twoFactor.copied') : t('account.security.twoFactor.copy')}
        </Button>
        <Button
          variant="outline"
          size="md"
          onClick={() => {
            window.print();
          }}
          data-cy="account-recovery-print"
        >
          {t('account.security.twoFactor.print')}
        </Button>
        <Button variant="primary" size="md" onClick={onDone} data-cy="account-recovery-done">
          {t('account.security.twoFactor.saved')}
        </Button>
      </div>
    </section>
  );
}
