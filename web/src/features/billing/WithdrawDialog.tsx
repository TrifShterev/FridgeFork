import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useGetWithdrawalPreview, useWithdrawMySubscription } from '../../api/generated/endpoints/billing/billing';
import type { WithdrawalReceiptDto } from '../../api/generated/model/withdrawalReceiptDto';
import { useLanguage } from '../../i18n/useLanguage';
import { formatMoney } from '../../lib/usePlanPrices';
import { Button } from '../../ui/Button/Button';
import { formatDate, formatDateTime } from '../../ui/format';
import { Modal } from '../../ui/Modal/Modal';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { describeBillingError } from './billingErrors';
import styles from './Billing.module.css';
import { useRefreshAccount } from './useRefreshAccount';

export interface WithdrawDialogProps {
  open: boolean;
  onClose: () => void;
}

/**
 * "Withdraw from contract here": step 1 shows the refund estimate, "Confirm withdrawal" sends it, step 2 is the receipt
 * with the date and time we received it. The server decides the final amount; the preview is an estimate.
 */
export function WithdrawDialog({ open, onClose }: WithdrawDialogProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const [receipt, setReceipt] = useState<WithdrawalReceiptDto | null>(null);
  const [error, setError] = useState<string | null>(null);
  const withdraw = useWithdrawMySubscription();
  const refreshAccount = useRefreshAccount();
  const preview = useGetWithdrawalPreview({ query: { enabled: open && receipt === null, staleTime: 0, gcTime: 0, refetchOnMount: 'always' } });
  const data = preview.data;

  const close = () => {
    setError(null);
    setReceipt(null);
    onClose();
  };

  const confirm = () => {
    setError(null);
    withdraw.mutate(
      { data: { confirm: true } },
      {
        onSuccess: (result) => {
          setReceipt(result);
          // The plan was taken away by the server: a new token and fresh /me and subscription.
          void refreshAccount();
        },
        onError: (failure) => {
          setError(describeBillingError(t, failure));
        },
      },
    );
  };

  const money = (amount: number, currency: string) => formatMoney(lang, amount, currency);

  return (
    <Modal
      open={open}
      onClose={close}
      title={t(receipt ? 'billing.withdraw.receiptTitle' : 'billing.withdraw.title')}
      {...(receipt ? {} : { description: t('billing.withdraw.lead') })}
      data-cy="billing-withdraw-dialog"
    >
      {receipt ? (
        <div className={styles.form}>
          <p className={styles.success} role="status" data-cy="billing-withdraw-receipt-text">
            {t(receipt.alreadyReceived ? 'billing.withdraw.alreadyReceived' : 'billing.withdraw.received')}
          </p>
          <dl className={styles.receipt} data-cy="billing-withdraw-receipt">
            <dt>{t('billing.withdraw.receivedAt')}</dt>
            <dd data-cy="billing-withdraw-receipt-received-at">{formatDateTime(lang, receipt.receivedAt)}</dd>
            <dt>{t('billing.withdraw.status')}</dt>
            <dd data-cy="billing-withdraw-receipt-status">{t(`billing.withdraw.statuses.${receipt.status}`)}</dd>
            {receipt.refundAmount !== null ? (
              <>
                <dt>{t('billing.withdraw.refundAmount')}</dt>
                <dd data-cy="billing-withdraw-receipt-refund">{money(receipt.refundAmount, receipt.currency)}</dd>
              </>
            ) : null}
            {receipt.refundDueBy ? (
              <>
                <dt>{t('billing.withdraw.refundDueBy')}</dt>
                <dd data-cy="billing-withdraw-receipt-due">{formatDate(lang, receipt.refundDueBy)}</dd>
              </>
            ) : null}
            {receipt.contractRef ? (
              <>
                <dt>{t('billing.withdraw.contractRef')}</dt>
                <dd data-cy="billing-withdraw-receipt-ref">{receipt.contractRef}</dd>
              </>
            ) : null}
          </dl>
          <p className={styles.small}>{t('billing.withdraw.emailAck')}</p>
          <div className={styles.actions}>
            <Button variant="dark" size="md" onClick={close} data-cy="billing-withdraw-done">
              {t('common.close')}
            </Button>
          </div>
        </div>
      ) : (
        <div className={styles.form}>
          {preview.isPending ? (
            <SkeletonGroup label={t('common.loading')} data-cy="billing-withdraw-loading">
              <Skeleton shape="text" width="lg" />
              <Skeleton shape="text" width="md" />
            </SkeletonGroup>
          ) : preview.isError || !data ? (
            <p className={styles.error} role="alert" data-cy="billing-withdraw-preview-error">
              {describeBillingError(t, preview.error)}
            </p>
          ) : data.canWithdraw ? (
                <>
                  <dl className={styles.summary} data-cy="billing-withdraw-preview">
                    <dt>{t('billing.withdraw.paid')}</dt>
                    <dd data-cy="billing-withdraw-preview-paid">{money(data.paidGross, data.currency)}</dd>
                    {data.compensationApplied ? (
                      <>
                        <dt>{t('billing.withdraw.compensation')}</dt>
                        <dd data-cy="billing-withdraw-preview-compensation">{money(data.compensation, data.currency)}</dd>
                      </>
                    ) : null}
                    <dt className={styles.total}>{t('billing.withdraw.refund')}</dt>
                    <dd className={styles.total} data-cy="billing-withdraw-preview-refund">
                      {money(data.refundAmount, data.currency)}
                    </dd>
                  </dl>
                  {data.compensationApplied ? (
                    <p className={styles.small} data-cy="billing-withdraw-compensation-note">
                      {t('billing.withdraw.compensationNote')}
                    </p>
                  ) : (
                    <p className={styles.small} data-cy="billing-withdraw-full-refund">
                      {t('billing.withdraw.fullRefund')}
                    </p>
                  )}
                  <p className={styles.small} data-cy="billing-withdraw-deadline">
                    {t('billing.withdraw.deadline', { date: formatDate(lang, data.withdrawalDeadline) })}
                  </p>
                </>
          ) : (
                <p className={styles.error} role="alert" data-cy="billing-withdraw-ineligible">
                  {t(data.alreadyWithdrawn ? 'billing.withdraw.alreadyWithdrawn' : 'billing.errors.withdrawal-not-eligible')}
                </p>
          )}
          {error ? (
            <p className={styles.error} role="alert" data-cy="billing-withdraw-error">
              {error}
            </p>
          ) : null}
          <div className={styles.actions}>
            <Button
              variant="danger"
              size="md"
              loading={withdraw.isPending}
              disabled={!data?.canWithdraw}
              onClick={confirm}
              data-cy="billing-withdraw-confirm"
            >
              {t('billing.withdraw.confirm')}
            </Button>
            <Button variant="ghost" size="md" onClick={close} data-cy="billing-withdraw-cancel">
              {t('billing.withdraw.keep')}
            </Button>
          </div>
        </div>
      )}
    </Modal>
  );
}
