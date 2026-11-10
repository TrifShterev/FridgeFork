import { useTranslation } from 'react-i18next';
import { Button } from '../../ui/Button/Button';
import styles from './EmailConfirmBanner.module.css';
import { useResendConfirmation } from './useResendConfirmation';

export interface EmailConfirmBannerProps {
  email: string;
}

/** "Confirm your email" strip for a signed-in user whose e-mail is not confirmed yet, with a resend button. */
export function EmailConfirmBanner({ email }: EmailConfirmBannerProps) {
  const { t } = useTranslation();
  const { resend, pending } = useResendConfirmation();

  return (
    <div className={styles.banner} role="status" data-cy="email-banner">
      <p className={styles.text} data-cy="email-banner-text">
        {t('emailBanner.text', { email })}
      </p>
      <Button variant="outline" size="sm" loading={pending} onClick={resend} data-cy="email-banner-resend">
        {t('emailBanner.resend')}
      </Button>
    </div>
  );
}
