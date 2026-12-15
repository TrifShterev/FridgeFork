import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { readSessionString, writeSessionString } from '../../lib/storage';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import styles from './PaymentFailedBanner.module.css';

const DISMISS_KEY = 'ff.paymentFailedBanner.dismissed';

function readDismissed(): boolean {
  return readSessionString(DISMISS_KEY) === '1';
}

export interface PaymentFailedBannerProps {
  /** A company admin pays for the company's Business plan, so the link leads to the company page instead of the Plan tab. */
  companyAdmin: boolean;
}

/** "Your last payment failed" strip for a signed-in user whose subscription has an unpaid invoice. Hidden for the rest of the browser session once dismissed. */
export function PaymentFailedBanner({ companyAdmin }: PaymentFailedBannerProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const [dismissed, setDismissed] = useState(readDismissed);
  if (dismissed) return null;

  const dismiss = () => {
    writeSessionString(DISMISS_KEY, '1');
    setDismissed(true);
  };

  return (
    <div className={styles.banner} role="status" data-cy="app-payment-failed-banner">
      <p className={styles.text} data-cy="app-payment-failed-text">
        {t('paymentBanner.text')}
      </p>
      <div className={styles.actions}>
        <ButtonLink
          to={companyAdmin ? paths.company(lang) : `${paths.account(lang)}?tab=plan`}
          variant="outline"
          size="sm"
          data-cy="app-payment-failed-link"
        >
          {t('paymentBanner.link')}
        </ButtonLink>
        <Button variant="ghost" size="sm" onClick={dismiss} data-cy="app-payment-failed-dismiss">
          {t('paymentBanner.dismiss')}
        </Button>
      </div>
    </div>
  );
}
