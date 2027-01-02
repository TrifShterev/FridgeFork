import { useQueryClient } from '@tanstack/react-query';
import { useRef, useState, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import {
  getGetUserBillingQueryKey,
  useGetUserBilling,
  useIssueRefund,
  useRecordWithdrawal,
} from '../../api/generated/endpoints/admin/admin';
import type { AdminPaymentDto } from '../../api/generated/model/adminPaymentDto';
import type { AdminRefundDto } from '../../api/generated/model/adminRefundDto';
import type { AdminUserDto } from '../../api/generated/model/adminUserDto';
import { AdminRefundKind } from '../../api/generated/model/adminRefundKind';
import { isApiError } from '../../api/problem';
import { useLanguage } from '../../i18n/useLanguage';
import { formatMoney } from '../../lib/usePlanPrices';
import { Button } from '../../ui/Button/Button';
import { Checkbox } from '../../ui/Checkbox/Checkbox';
import { formatDate, formatDateTime } from '../../ui/format';
import { Input } from '../../ui/Input/Input';
import { Modal } from '../../ui/Modal/Modal';
import { Select } from '../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Tag } from '../../ui/Tag/Tag';
import { Textarea } from '../../ui/Textarea/Textarea';
import { useToast } from '../../ui/Toast/toastContext';
import { describeBillingError } from '../billing/billingErrors';
import styles from '../billing/Billing.module.css';
import { PriceRegionEditor } from './PriceRegionEditor';

export interface UserBillingDialogProps {
  /** The account whose billing is shown; the dialog is open while this is set. */
  user: AdminUserDto | null;
  onClose: () => void;
}

/** Admin: a user's subscriptions, payments, refunds, consent records and withdrawals, with the refund and record-withdrawal forms. */
export function UserBillingDialog({ user, onClose }: UserBillingDialogProps) {
  const { t } = useTranslation();
  return (
    <Modal
      open={user !== null}
      onClose={onClose}
      title={t('admin.billing.title', { email: user?.email ?? '' })}
      description={t('admin.billing.lead')}
      data-cy="admin-billing-dialog"
    >
      {user ? <BillingBody key={user.id} user={user} /> : null}
    </Modal>
  );
}

function BillingBody({ user }: { user: AdminUserDto }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const query = useGetUserBilling(user.id, { query: { staleTime: 0 } });
  const money = (amount: number, currency: string) => formatMoney(lang, amount, currency);

  if (query.isPending) {
    return (
      <SkeletonGroup label={t('common.loading')} data-cy="admin-billing-loading">
        <Skeleton shape="block" width="full" />
      </SkeletonGroup>
    );
  }
  // A failed refresh keeps what is shown, so the forms keep what was typed.
  if (query.data === undefined) {
    return (
      <p className={styles.error} role="alert" data-cy="admin-billing-error">
        {describeBillingError(t, query.error)}
      </p>
    );
  }
  const data = query.data;

  return (
    <div className={styles.form} data-cy="admin-billing">
      <PriceRegionEditor user={user} />

      <section aria-labelledby="admin-billing-subs" data-cy="admin-billing-subscriptions">
        <h3 id="admin-billing-subs" className={styles.h3}>
          {t('admin.billing.subscriptions')}
        </h3>
        {data.subscriptions.length === 0 ? (
          <p className={styles.muted} data-cy="admin-billing-subscriptions-empty">
            {t('admin.billing.none')}
          </p>
        ) : (
          <ul className={styles.list}>
            {data.subscriptions.map(({ subscription: s, provider }) => (
              <li key={s.id} className={styles.listItem} data-cy="admin-billing-subscription">
                <span>
                  <strong>{t(`plans.${s.plan}.title`)}</strong>{' '}
                  <Tag tone="neutral">{t(`billing.subscription.statuses.${s.status}`)}</Tag>
                  <span className={styles.small}>
                    {' · '}
                    {s.contractRef}
                    {' · '}
                    {t(`billing.method.${s.paymentMethod}`)}
                    {' · '}
                    {provider}
                  </span>
                </span>
                <span className={styles.small}>{formatDate(lang, s.contractConcludedAt)}</span>
              </li>
            ))}
          </ul>
        )}
      </section>

      <section aria-labelledby="admin-billing-payments" data-cy="admin-billing-payments">
        <h3 id="admin-billing-payments" className={styles.h3}>
          {t('billing.history.payments')}
        </h3>
        <ul className={styles.list}>
          {data.payments.map(({ payment, remaining }) => (
            <li key={payment.id} className={styles.listItem} data-cy="admin-billing-payment">
              <span>
                {formatDate(lang, payment.paidAt)}
                <span className={styles.small}>
                  {' · '}
                  {t('admin.billing.remaining', { amount: money(remaining, payment.currency) })}
                </span>
              </span>
              <span className={styles.amount}>{money(payment.amountGross, payment.currency)}</span>
            </li>
          ))}
        </ul>
      </section>

      <section aria-labelledby="admin-billing-refunds" data-cy="admin-billing-refunds">
        <h3 id="admin-billing-refunds" className={styles.h3}>
          {t('billing.history.refunds')}
        </h3>
        <ul className={styles.list}>
          {data.refunds.map(({ refund, reason, initiatedBy }) => (
            <li key={refund.id} className={styles.listItem} data-cy="admin-billing-refund">
              <span>
                {formatDate(lang, refund.createdAt)}
                <span className={styles.small}>
                  {' · '}
                  {t(`billing.refundKind.${refund.kind}`)}
                  {' · '}
                  {t(`billing.refundStatus.${refund.status}`)}
                  {reason ? ` · ${reason}` : ''}
                  {initiatedBy ? ` · ${initiatedBy}` : ''}
                </span>
              </span>
              <span className={styles.amount}>{money(refund.amount, refund.currency)}</span>
            </li>
          ))}
        </ul>
      </section>

      <section aria-labelledby="admin-billing-consents" data-cy="admin-billing-consents">
        <h3 id="admin-billing-consents" className={styles.h3}>
          {t('admin.billing.consents')}
        </h3>
        <ul className={styles.list}>
          {data.consents.map((c) => (
            <li key={c.id} className={styles.listItem} data-cy="admin-billing-consent">
              <span>
                {formatDateTime(lang, c.consentedAt)}
                <span className={styles.small}>
                  {' · '}
                  {t('admin.billing.consentTicked', { ticked: c.ticked ? t('billing.yes') : t('billing.no'), initially: c.initiallyTicked ? t('billing.yes') : t('billing.no') })}
                  {' · '}
                  {c.wordingVersion}
                  {' · IP '}
                  {c.ip ?? '-'}
                </span>
                <span className={styles.small} data-cy="admin-billing-consent-ua">
                  {' · '}
                  {c.userAgent ?? '-'}
                </span>
              </span>
              <span className={styles.amount}>{money(c.quotedGross, c.currency)}</span>
            </li>
          ))}
        </ul>
      </section>

      <section aria-labelledby="admin-billing-withdrawals" data-cy="admin-billing-withdrawals">
        <h3 id="admin-billing-withdrawals" className={styles.h3}>
          {t('admin.billing.withdrawals')}
        </h3>
        <ul className={styles.list}>
          {data.withdrawals.map((w) => (
            <li key={w.id} className={styles.listItem} data-cy="admin-billing-withdrawal">
              <span>
                {formatDateTime(lang, w.receivedAt)}{' '}
                <Tag tone="neutral">{t(`billing.withdraw.statuses.${w.status}`)}</Tag>{' '}
                {w.overdue ? (
                  <Tag tone="missing" data-cy="admin-billing-withdrawal-overdue">
                    {t('admin.withdrawals.overdue')}
                  </Tag>
                ) : null}
                {w.calculationJson ? (
                  <pre className={styles.plain} data-cy="admin-billing-withdrawal-calculation">
                    {w.calculationJson}
                  </pre>
                ) : null}
              </span>
            </li>
          ))}
        </ul>
      </section>

      <RefundForm user={user} payments={data.payments} refunds={data.refunds} />
      <RecordWithdrawalForm user={user} />
    </div>
  );
}

function RefundForm({ user, payments, refunds }: { user: AdminUserDto; payments: AdminPaymentDto[]; refunds: AdminRefundDto[] }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const refund = useIssueRefund();
  const [paymentId, setPaymentId] = useState('');
  const [failedPaymentId, setFailedPaymentId] = useState<string | null>(null);
  const [kind, setKind] = useState<AdminRefundKind>(AdminRefundKind.goodwill);
  const [amount, setAmount] = useState('');
  const [reason, setReason] = useState('');
  const [endAccess, setEndAccess] = useState(false);
  const [error, setError] = useState<string | null>(null);
  // The id of the refund last sent, so that the API recognizes a repeat of it and does not refund twice.
  const attempt = useRef<{ body: string; requestId: string | null } | null>(null);
  // A refund without an answer can be repeated, also when it has reserved everything left of its payment.
  const unanswered = new Set(
    refunds.filter((r) => r.refund.status === 'pending' && r.initiatedBy && !r.providerRefundId).map((r) => r.refund.paymentId),
  );
  const refundable = payments.filter((p) => p.remaining > 0 || p.payment.id === failedPaymentId || unanswered.has(p.payment.id));
  const selected = refundable.some((p) => p.payment.id === paymentId) ? paymentId : (refundable[0]?.payment.id ?? '');
  const refreshBilling = () => {
    void queryClient.invalidateQueries({ queryKey: getGetUserBillingQueryKey(user.id) });
  };

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    setError(null);
    const parsed = amount.trim() === '' ? null : Number(amount.replace(',', '.'));
    if (parsed !== null && (!Number.isFinite(parsed) || parsed <= 0)) {
      setError(t('admin.billing.errors.amount'));
      return;
    }
    if (reason.trim() === '' || selected === '') {
      setError(t('admin.billing.errors.reason'));
      return;
    }
    // Pinned, so that a refresh cannot move the default choice and a repeat sends the same body.
    setPaymentId(selected);
    // An empty amount means the whole remaining amount: sent as an explicit null.
    const data = { paymentId: selected, kind, amount: parsed, reason: reason.trim(), endAccess };
    const body = JSON.stringify(data);
    if (attempt.current?.body !== body) {
      // randomUUID exists in secure contexts only; the field is optional.
      attempt.current = { body, requestId: typeof crypto.randomUUID === 'function' ? crypto.randomUUID() : null };
    }
    refund.mutate(
      { id: user.id, data: { ...data, requestId: attempt.current.requestId } },
      {
        onSuccess: () => {
          attempt.current = null;
          toast.show({ message: t('admin.billing.refundDone'), tone: 'success', 'data-cy': 'admin-billing-refund-toast' });
          setAmount('');
          setReason('');
          setEndAccess(false);
          setFailedPaymentId(null);
          refreshBilling();
        },
        onError: (failure) => {
          setFailedPaymentId(selected);
          refreshBilling();
          if (isApiError(failure) && (failure.status === 502 || failure.kind === 'network')) {
            setError(t('admin.billing.errors.unanswered'));
          } else if (isApiError(failure) && failure.problem.code === 'refund-exceeds-remaining') {
            const remaining = failure.problem.remaining;
            const currency = refundable.find((p) => p.payment.id === selected)?.payment.currency ?? 'EUR';
            setError(
              remaining === undefined
                ? t('billing.errors.refund-exceeds-remaining')
                : t('admin.billing.errors.exceeds', { remaining: formatMoney(lang, remaining, currency) }),
            );
          } else setError(describeBillingError(t, failure));
        },
      },
    );
  };

  return (
    <form className={styles.form} onSubmit={submit} noValidate data-cy="admin-billing-refund-form">
      <h3 className={styles.h3}>{t('admin.billing.refundTitle')}</h3>
      {refundable.length === 0 ? (
        <p className={styles.muted} data-cy="admin-billing-refund-none">
          {t('admin.billing.nothingToRefund')}
        </p>
      ) : (
        <>
          <div className={styles.refundGrid}>
            <Select
              label={t('admin.billing.payment')}
              value={selected}
              options={refundable.map((p) => ({
                value: p.payment.id,
                label: `${formatDate(lang, p.payment.paidAt)} · ${formatMoney(lang, p.remaining, p.payment.currency)}`,
              }))}
              onChange={(event) => {
                setPaymentId(event.target.value);
              }}
              data-cy="admin-billing-refund-payment"
            />
            <Select
              label={t('admin.billing.kind')}
              value={kind}
              options={[
                { value: AdminRefundKind.serviceDefect, label: t('billing.refundKind.serviceDefect') },
                { value: AdminRefundKind.goodwill, label: t('billing.refundKind.goodwill') },
              ]}
              onChange={(event) => {
                setKind(event.target.value === AdminRefundKind.serviceDefect ? AdminRefundKind.serviceDefect : AdminRefundKind.goodwill);
              }}
              data-cy="admin-billing-refund-kind"
            />
            <Input
              label={t('admin.billing.amount')}
              inputMode="decimal"
              value={amount}
              onChange={(event) => {
                setAmount(event.target.value);
              }}
              hint={t('admin.billing.amountHint')}
              data-cy="admin-billing-refund-amount"
            />
          </div>
          <Textarea
            label={t('admin.billing.reason')}
            value={reason}
            maxLength={500}
            required
            onChange={(event) => {
              setReason(event.target.value);
            }}
            data-cy="admin-billing-refund-reason"
          />
          <Checkbox checked={endAccess} onChange={setEndAccess} label={t('admin.billing.endAccess')} data-cy="admin-billing-refund-end-access" />
          {error ? (
            <p className={styles.error} role="alert" data-cy="admin-billing-refund-error">
              {error}
            </p>
          ) : null}
          <div className={styles.actions}>
            <Button type="submit" variant="danger" size="md" loading={refund.isPending} data-cy="admin-billing-refund-submit">
              {t('admin.billing.refundSubmit')}
            </Button>
          </div>
        </>
      )}
    </form>
  );
}

function RecordWithdrawalForm({ user }: { user: AdminUserDto }) {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  const record = useRecordWithdrawal();
  const [contractRef, setContractRef] = useState('');
  const [name, setName] = useState('');
  const [email, setEmail] = useState('');
  const [receivedAt, setReceivedAt] = useState('');
  const [error, setError] = useState<string | null>(null);

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    setError(null);
    const when = receivedAt === '' ? null : new Date(receivedAt);
    if (when === null || Number.isNaN(when.getTime())) {
      setError(t('admin.billing.errors.receivedAt'));
      return;
    }
    const blank = (value: string) => (value.trim() === '' ? null : value.trim());
    record.mutate(
      { data: { userId: user.id, contractRef: blank(contractRef), name: blank(name), email: blank(email), receivedAt: when.toISOString() } },
      {
        onSuccess: () => {
          toast.show({ message: t('admin.billing.recordDone'), tone: 'success', 'data-cy': 'admin-billing-record-toast' });
          setContractRef('');
          setName('');
          setEmail('');
          setReceivedAt('');
          void queryClient.invalidateQueries({ queryKey: getGetUserBillingQueryKey(user.id) });
        },
        onError: (failure) => {
          setError(describeBillingError(t, failure));
        },
      },
    );
  };

  return (
    <form className={styles.form} onSubmit={submit} noValidate data-cy="admin-billing-record-form">
      <h3 className={styles.h3}>{t('admin.billing.recordTitle')}</h3>
      <p className={styles.small}>{t('admin.billing.recordLead')}</p>
      <div className={styles.refundGrid}>
        <Input
          label={t('admin.billing.recordRef')}
          value={contractRef}
          onChange={(event) => {
            setContractRef(event.target.value);
          }}
          data-cy="admin-billing-record-ref"
        />
        <Input
          label={t('billing.publicWithdraw.name')}
          value={name}
          onChange={(event) => {
            setName(event.target.value);
          }}
          data-cy="admin-billing-record-name"
        />
        <Input
          label={t('billing.publicWithdraw.email')}
          type="email"
          value={email}
          onChange={(event) => {
            setEmail(event.target.value);
          }}
          data-cy="admin-billing-record-email"
        />
        <Input
          label={t('admin.billing.recordReceivedAt')}
          type="datetime-local"
          value={receivedAt}
          onChange={(event) => {
            setReceivedAt(event.target.value);
          }}
          data-cy="admin-billing-record-received-at"
        />
      </div>
      {error ? (
        <p className={styles.error} role="alert" data-cy="admin-billing-record-error">
          {error}
        </p>
      ) : null}
      <div className={styles.actions}>
        <Button type="submit" variant="dark" size="md" loading={record.isPending} data-cy="admin-billing-record-submit">
          {t('admin.billing.recordSubmit')}
        </Button>
      </div>
    </form>
  );
}
