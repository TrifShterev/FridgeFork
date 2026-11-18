import { useTranslation } from 'react-i18next';
import type { CurrentUserDto } from '../../api/generated/model/currentUserDto';
import { Button } from '../../ui/Button/Button';
import { useResendConfirmation } from '../auth/useResendConfirmation';
import styles from './Account.module.css';
import { DeleteAccountSection } from './DeleteAccountSection';
import { TwoFactorSection } from './TwoFactorSection';

export interface SecurityTabProps {
  user: CurrentUserDto;
  /** `?setup=2fa` was in the address: start the two-factor set-up. */
  autoStartTwoFactor: boolean;
}

/** Security tab: e-mail confirmation, two-factor authentication with recovery codes, and the linked sign-in providers. */
export function SecurityTab({ user, autoStartTwoFactor }: SecurityTabProps) {
  const { t } = useTranslation();
  const { resend, pending } = useResendConfirmation();

  return (
    <div className={styles.tab} data-cy="account-security">
      <section className={styles.card} aria-labelledby="account-email-title" data-cy="account-email-status">
        <h2 id="account-email-title" className={styles.h2}>
          {t('account.security.emailTitle')}
        </h2>
        <p className={styles.muted}>{user.email}</p>
        {user.emailConfirmed ? (
          <p className={styles.status} data-cy="account-email-confirmed">
            {t('account.security.emailConfirmed')}
          </p>
        ) : (
          <>
            <p className={styles.status} data-cy="account-email-unconfirmed">
              {t('account.security.emailUnconfirmed')}
            </p>
            <div className={styles.actions}>
              <Button variant="outline" size="md" loading={pending} onClick={resend} data-cy="account-email-resend">
                {t('account.security.resend')}
              </Button>
            </div>
          </>
        )}
      </section>

      <TwoFactorSection user={user} autoStart={autoStartTwoFactor} />

      <section className={styles.card} aria-labelledby="account-linked-title" data-cy="account-linked">
        <h2 id="account-linked-title" className={styles.h2}>
          {t('account.security.linked.title')}
        </h2>
        {user.externalLogins.length === 0 ? (
          <p className={styles.muted} data-cy="account-linked-none">
            {t('account.security.linked.none')}
          </p>
        ) : (
          <ul className={styles.linked}>
            {user.externalLogins.map((provider) => (
              <li key={provider} data-cy={`account-linked-${provider}`}>
                {t(`account.security.linked.${provider}`)}
              </li>
            ))}
          </ul>
        )}
      </section>

      <DeleteAccountSection user={user} />
    </div>
  );
}
