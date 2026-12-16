import { buttonClasses } from '../../ui/Button/buttonClasses';
import styles from './PaymentFailedNotice.module.css';

export interface PaymentFailedNoticeProps {
  message: string;
  /** The hosted invoice page of the payment processor; only an https address is linked. */
  payInvoiceUrl: string | null | undefined;
  payLabel: string;
  noticeCy: string;
  linkCy: string;
}

/** A failed-payment message with an optional "Pay the open invoice" link (external, opens in a new tab). */
export function PaymentFailedNotice({ message, payInvoiceUrl, payLabel, noticeCy, linkCy }: PaymentFailedNoticeProps) {
  const safeUrl = payInvoiceUrl?.startsWith('https://') ? payInvoiceUrl : null;
  return (
    <div className={styles.notice} role="alert" data-cy={noticeCy}>
      <p className={styles.text}>{message}</p>
      {safeUrl ? (
        <a
          href={safeUrl}
          target="_blank"
          rel="noopener noreferrer"
          className={buttonClasses({ variant: 'primary', size: 'sm' })}
          data-cy={linkCy}
        >
          {payLabel}
        </a>
      ) : null}
    </div>
  );
}
