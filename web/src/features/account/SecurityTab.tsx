import { useTranslation } from 'react-i18next';
import type { CurrentUserDto } from '../../api/generated/model/currentUserDto';
import { Button } from '../../ui/Button/Button';
import { useResendConfirmation } from '../auth/useResendConfirmation';
import styles from './Account.module.css';
import { ConnectedLoginsSection, LoginLinkResult } from './ConnectedLoginsSection';
import { TwoFactorSection } from './TwoFactorSection';

export interface SecurityTabProps {
  user: CurrentUserDto;
  /** `?setup=2fa` was in the address: start the two-factor set-up. */
  autoStartTwoFactor: boolean;
}

/** Security tab: e-mail confirmation, two-factor authentication with recovery codes, and the connected sign-in methods. */
export function SecurityTab({ user, autoStartTwoFactor }: SecurityTabProps) {
  const { t } = useTranslation();
  const { resend, pending } = useResendConfirmation();

  return (
    <div className={styles.tab} data-cy="account-security">
      <LoginLinkResult />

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

      <ConnectedLoginsSection user={user} />
    </div>
  );
}
