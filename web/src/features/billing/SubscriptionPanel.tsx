import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useCancelMySubscription, useResumeMySubscription } from '../../api/generated/endpoints/billing/billing';
import type { MySubscriptionResponse } from '../../api/generated/model/mySubscriptionResponse';
import { RenewalMode } from '../../api/generated/model/renewalMode';
import { SubscriptionStatus } from '../../api/generated/model/subscriptionStatus';
import { useLanguage } from '../../i18n/useLanguage';
import { formatMoney } from '../../lib/usePlanPrices';
import { Button } from '../../ui/Button/Button';
import { formatDate } from '../../ui/format';
import { Modal } from '../../ui/Modal/Modal';
import { Tag } from '../../ui/Tag/Tag';
import { useToast } from '../../ui/Toast/toastContext';
import { PaymentFailedNotice } from './PaymentFailedNotice';
import { describeBillingError } from './billingErrors';
import { isPaidTrial } from './billingPlans';
import styles from './Billing.module.css';
import { useRefreshAccount } from './useRefreshAccount';
import { WithdrawDialog } from './WithdrawDialog';

const STATUS_TONE = {
  pendingStart: 'notice',
  trialing: 'success',
  active: 'success',
  cancelAtPeriodEnd: 'notice',
  ended: 'neutral',
  withdrawn: 'neutral',
} as const;

const RENEW_NOTICE_KEY = {
  invalid: 'billing.subscription.renewNotice.invalid',
  unavailable: 'billing.subscription.renewNotice.unavailable',
  'already-renewed': 'billing.subscription.renewNotice.already-renewed',
  'not-eligible': 'billing.subscription.renewNotice.not-eligible',
  canceled: 'billing.subscription.renewNotice.canceled',
} as const;

function isRenewNotice(value: string): value is keyof typeof RENEW_NOTICE_KEY {
  return Object.hasOwn(RENEW_NOTICE_KEY, value);
}

export interface SubscriptionPanelProps {
  /** Undefined while it is not known (loading or failed): the panel then claims nothing about a subscription. */
  data: MySubscriptionResponse | undefined;
  /** `?renew=` of the address: why the prepaid renewal link did not lead to a payment. */
  renewNotice?: string | null;
}

/** The subscription in the Plan tab: status, dates, Cancel / Resume, the withdrawal button and the payment history. */
export function SubscriptionPanel({ data, renewNotice = null }: SubscriptionPanelProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const refreshAccount = useRefreshAccount();
  const cancel = useCancelMySubscription();
  const resume = useResumeMySubscription();
  const [confirmingCancel, setConfirmingCancel] = useState(false);
  const [withdrawing, setWithdrawing] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [now] = useState(() => Date.now());
  const { subscription, payments, refunds } = data ?? { subscription: null, payments: [], refunds: [] };
  const money = (amount: number, currency: string) => formatMoney(lang, amount, currency);

  const change = (kind: 'cancel' | 'resume') => {
    setError(null);
    const mutation = kind === 'cancel' ? cancel : resume;
    mutation.mutate(undefined, {
      onSuccess: () => {
        setConfirmingCancel(false);
        void refreshAccount();
        toast.show({ message: t(`billing.subscription.${kind}Done`), tone: 'success', 'data-cy': 'billing-subscription-toast' });
      },
      onError: (failure) => {
        setConfirmingCancel(false);
        setError(describeBillingError(t, failure));
      },
    });
  };

  const trialing = subscription?.status === SubscriptionStatus.trialing;
  // An organization's Business subscription (shown to its company admin) is managed by FridgeFork: no cancel, resume or withdraw here.
  const managed = subscription?.organizationId != null;
  const closed = subscription?.status === SubscriptionStatus.ended || subscription?.status === SubscriptionStatus.withdrawn;
  // A closed subscription shows when it ended, never the old period end as a future "access until".
  const endDate = subscription ? closed ? (subscription.endsAt ?? subscription.canceledAt ?? null) : (subscription.endsAt ?? (trialing ? subscription.trialEndsAt : null) ?? subscription.currentPeriodEnd ?? null) : null;
  const paidTrial = subscription ? isPaidTrial(subscription, now) : false;
  // The date the cancel dialog promises access until; never one that has passed (e.g. after a failed first charge).
  const accessUntil = endDate && Date.parse(endDate) > now ? endDate : null;

  return (
    <section className={styles.card} aria-labelledby="billing-subscription-title" data-cy="billing-subscription">
      <h2 id="billing-subscription-title" className={styles.h2}>
        {t('billing.subscription.title')}
      </h2>

      {renewNotice !== null && isRenewNotice(renewNotice) ? (
        <p className={styles.notice} role="status" data-cy="billing-subscription-renew-notice">
          {t(RENEW_NOTICE_KEY[renewNotice])}
        </p>
      ) : null}

      {subscription ? (
        <>
          <p className={styles.actions}>
            <Tag tone={STATUS_TONE[subscription.status]} data-cy="billing-subscription-status">
              {t(`billing.subscription.statuses.${subscription.status}`)}
            </Tag>
            <strong data-cy="billing-subscription-plan">{t(`plans.${subscription.plan}.title`)}</strong>
          </p>
          {subscription.paymentFailedAt ? (
            <PaymentFailedNotice
              message={t('billing.subscription.paymentFailed', { plan: t(`plans.${subscription.plan}.title`), date: formatDate(lang, subscription.paymentFailedAt) })}
              payInvoiceUrl={subscription.payInvoiceUrl}
              payLabel={t('billing.subscription.payInvoice')}
              noticeCy="billing-subscription-payment-failed"
              linkCy="billing-subscription-pay-invoice"
            />
          ) : null}
          <dl className={styles.receipt} data-cy="billing-subscription-details">
            <dt>{t('billing.subscription.method')}</dt>
            <dd data-cy="billing-subscription-method">
              {t(`billing.method.${subscription.paymentMethod}`)}
              {' · '}
              {t(`billing.renewalMode.${subscription.renewalMode}`)}
            </dd>
            <dt>{t('billing.subscription.contractRef')}</dt>
            <dd data-cy="billing-subscription-ref">{subscription.contractRef}</dd>
            {subscription.status === SubscriptionStatus.pendingStart && subscription.serviceStartsAt ? (
              <>
                <dt>{t('billing.subscription.startsOn')}</dt>
                <dd data-cy="billing-subscription-starts">{formatDate(lang, subscription.serviceStartsAt)}</dd>
              </>
            ) : null}
            {(trialing || paidTrial) && subscription.trialEndsAt ? (
              <>
                <dt>{t('billing.subscription.trialEnds')}</dt>
                <dd data-cy="billing-subscription-trial-ends">{formatDate(lang, subscription.trialEndsAt)}</dd>
              </>
            ) : null}
            {managed && subscription.quantity != null && subscription.quantity > 0 ? (
              <>
                <dt>{t('billing.subscription.kitchens')}</dt>
                <dd data-cy="billing-subscription-kitchens">{subscription.quantity}</dd>
              </>
            ) : null}
            {subscription.renewsAt && (subscription.status === SubscriptionStatus.active || trialing) ? (
              <>
                <dt>{t('billing.subscription.renewsOn')}</dt>
                <dd data-cy="billing-subscription-renews">{formatDate(lang, subscription.renewsAt)}</dd>
              </>
            ) : null}
            {endDate && (paidTrial || subscription.status !== SubscriptionStatus.active) && subscription.status !== SubscriptionStatus.pendingStart && !trialing ? (
              <>
                <dt>{t(closed ? 'billing.subscription.endedOn' : paidTrial ? 'billing.subscription.paidYearEnds' : 'billing.subscription.endsOn')}</dt>
                <dd data-cy="billing-subscription-ends">{formatDate(lang, endDate)}</dd>
              </>
            ) : null}
          </dl>
          {trialing && !managed ? (
            <p className={styles.small} data-cy="billing-subscription-trial-note">
              {subscription.renewalMode === RenewalMode.prepaid ? t('billing.subscription.trialNotePrepaid') : t('billing.subscription.trialNote')}
            </p>
          ) : null}
          {paidTrial && subscription.trialEndsAt && endDate ? (
            <p className={styles.success} data-cy="billing-subscription-paid-trial-note">
              {t('billing.subscription.paidTrialNote', { trialEndsAt: formatDate(lang, subscription.trialEndsAt), endsAt: formatDate(lang, endDate) })}
            </p>
          ) : null}
          {managed ? (
            <p className={styles.small} data-cy="billing-subscription-managed-note">
              {t('billing.subscription.managedNote')}
            </p>
          ) : null}
          {subscription.status === SubscriptionStatus.cancelAtPeriodEnd ? (
            <p className={styles.small} data-cy="billing-subscription-canceled-note">
              {t('billing.subscription.canceledNote')}
            </p>
          ) : null}

          {error ? (
            <p className={styles.error} role="alert" data-cy="billing-subscription-error">
              {error}
            </p>
          ) : null}
          <div className={styles.actions}>
            {subscription.canCancel && !managed ? (
              <Button
                variant="outline"
                size="md"
                onClick={() => {
                  setConfirmingCancel(true);
                }}
                data-cy="billing-subscription-cancel"
              >
                {t('billing.subscription.cancel')}
              </Button>
            ) : null}
            {subscription.canResume && !managed ? (
              <Button
                variant="primary"
                size="md"
                loading={resume.isPending}
                onClick={() => {
                  change('resume');
                }}
                data-cy="billing-subscription-resume"
              >
                {t('billing.subscription.resume')}
              </Button>
            ) : null}
            {subscription.canWithdraw && !managed ? (
              <Button
                variant="outline"
                size="md"
                onClick={() => {
                  setWithdrawing(true);
                }}
                data-cy="billing-subscription-withdraw"
              >
                {t('billing.subscription.withdraw')}
              </Button>
            ) : null}
          </div>
          {subscription.canWithdraw && !managed && subscription.withdrawalDeadline ? (
            <p className={styles.small} data-cy="billing-subscription-withdraw-until">
              {t('billing.subscription.withdrawUntil', { date: formatDate(lang, subscription.withdrawalDeadline) })}
            </p>
          ) : null}

          <Modal
            open={confirmingCancel}
            onClose={() => {
              setConfirmingCancel(false);
            }}
            title={t('billing.subscription.cancelTitle')}
            description={
              accessUntil
                ? t(trialing ? 'billing.subscription.cancelBodyTrial' : 'billing.subscription.cancelBody', { date: formatDate(lang, accessUntil) })
                : t('billing.subscription.cancelBodyNoDate')
            }
            data-cy="billing-subscription-cancel-dialog"
          >
            <div className={styles.actions}>
              <Button variant="dark" size="md" loading={cancel.isPending} onClick={() => { change('cancel'); }} data-cy="billing-subscription-cancel-confirm">
                {t('billing.subscription.cancelConfirm')}
              </Button>
              <Button variant="ghost" size="md" onClick={() => { setConfirmingCancel(false); }} data-cy="billing-subscription-cancel-keep">
                {t('billing.subscription.keep')}
              </Button>
            </div>
          </Modal>
          <WithdrawDialog
            open={withdrawing}
            onClose={() => {
              setWithdrawing(false);
            }}
          />
        </>
      ) : data ? (
        <p className={styles.muted} data-cy="billing-subscription-none">
          {t('billing.subscription.none')}
        </p>
      ) : null}

      {payments.length > 0 ? (
        <div data-cy="billing-payments">
          <h3 className={styles.h3}>{t('billing.history.payments')}</h3>
          <ul className={styles.list}>
            {payments.map((payment) => (
              <li key={payment.id} className={styles.listItem} data-cy="billing-payment">
                <span>
                  {formatDate(lang, payment.paidAt)}
                  <span className={styles.small}>
                    {' · '}
                    {formatDate(lang, payment.periodStart)} – {formatDate(lang, payment.periodEnd)}
                  </span>
                </span>
                <span className={styles.amount}>
                  {money(payment.amountGross, payment.currency)}
                  {payment.refundedAmount > 0 ? (
                    <span className={styles.small}> ({t('billing.history.refunded', { amount: money(payment.refundedAmount, payment.currency) })})</span>
                  ) : null}
                </span>
              </li>
            ))}
          </ul>
        </div>
      ) : null}
      {refunds.length > 0 ? (
        <div data-cy="billing-refunds">
          <h3 className={styles.h3}>{t('billing.history.refunds')}</h3>
          <ul className={styles.list}>
            {refunds.map((refund) => (
              <li key={refund.id} className={styles.listItem} data-cy="billing-refund">
                <span>
                  {formatDate(lang, refund.createdAt)}
                  <span className={styles.small}>
                    {' · '}
                    {t(`billing.refundKind.${refund.kind}`)}
                    {' · '}
                    {t(`billing.refundStatus.${refund.status}`)}
                  </span>
                </span>
                <span className={styles.amount}>{money(refund.amount, refund.currency)}</span>
              </li>
            ))}
          </ul>
        </div>
      ) : null}
    </section>
  );
}
