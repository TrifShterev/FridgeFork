import { useQueryClient } from '@tanstack/react-query';
import { useRef, useState, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import {
  getGetOrganizationBusinessQueryKey,
  useCancelBusinessSubscription,
  useGetOrganizationBusiness,
  useSendBusinessCheckout,
  useSetBusinessKitchens,
} from '../../../api/generated/endpoints/admin/admin';
import type { BusinessCheckoutLinkDto } from '../../../api/generated/model/businessCheckoutLinkDto';
import { BillingPeriod } from '../../../api/generated/model/billingPeriod';
import { OrganizationPlan } from '../../../api/generated/model/organizationPlan';
import { SubscriptionStatus } from '../../../api/generated/model/subscriptionStatus';
import type { OrganizationDetailDto } from '../../../api/generated/model/organizationDetailDto';
import { useLanguage } from '../../../i18n/useLanguage';
import { formatMoney } from '../../../lib/usePlanPrices';
import { nextCharge } from '../../billing/nextCharge';
import { PaymentFailedNotice } from '../../billing/PaymentFailedNotice';
import { describeBusinessEnding } from '../../billing/billingErrors';
import { Button } from '../../../ui/Button/Button';
import { formatDate } from '../../../ui/format';
import { Input } from '../../../ui/Input/Input';
import { Modal } from '../../../ui/Modal/Modal';
import { Select } from '../../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { Tag } from '../../../ui/Tag/Tag';
import { useToast } from '../../../ui/Toast/toastContext';
import styles from '../Admin.module.css';
import userStyles from '../AdminUsers.module.css';
import { invalidatePlans } from '../../../lib/usePlanPrices';
import { hasRunningSubscription } from './businessState';
import { describeBusinessAdminError, invalidateOrganizations, parseKitchens } from './organizationErrors';
import sectionStyles from './OrganizationSections.module.css';
import { vatTreatment } from './vatTreatment';

type Dialog = 'checkout' | 'kitchens' | 'cancel';

/**
 * SuperAdmin → one organization: its Business plan (kitchens, status, trial, expiry) and the three actions. The server owns
 * every rule (409 `business-subscription-exists`, `no-company-admin`, ...); this only shows its answer. Business is sold
 * sales-led: the checkout link goes to the company admin by e-mail, never to a public page.
 */
const NEXT_KEY = {
  incl: 'admin.organizations.business.nextAmount',
  reverse: 'admin.organizations.business.nextAmountReverse',
  excl: 'admin.organizations.business.nextAmountNet',
} as const;

export function OrganizationBusinessSection({
  organization,
  onMakeOwner,
}: {
  organization: OrganizationDetailDto;
  /** Opens the "Make Owner" dialog, when a running subscription has no Owner. */
  onMakeOwner: () => void;
}) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const query = useGetOrganizationBusiness(organization.id, { query: { staleTime: 0 } });
  const send = useSendBusinessCheckout();
  const setKitchens = useSetBusinessKitchens();
  const cancel = useCancelBusinessSubscription();
  const cancelRef = useRef<HTMLButtonElement>(null);
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const [kitchens, setKitchensText] = useState('');
  const [period, setPeriod] = useState<BillingPeriod>(BillingPeriod.monthly);
  const [adminId, setAdminId] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [fieldError, setFieldError] = useState<string | null>(null);
  const [sent, setSent] = useState<BusinessCheckoutLinkDto | null>(null);

  const business = query.data;
  const next = business ? nextCharge(business) : null;
  const liveAdmins = organization.companyAdmins.filter((admin) => admin.deletedAt === null);
  const hasSubscription = business?.subscriptionId != null;
  // A cancelled subscription still runs: the server refuses a new link until it ends, so say so before the click.
  const ending = business?.cancelAtPeriodEnd === true;
  const vat = vatTreatment(organization.countryCode, organization.vatNumber);

  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: getGetOrganizationBusinessQueryKey(organization.id) });
    invalidateOrganizations(queryClient);
    invalidatePlans(queryClient);
  };
  const close = () => {
    setDialog(null);
    setError(null);
    setFieldError(null);
    setSent(null);
  };
  const open = (next: Dialog) => {
    setError(null);
    setFieldError(null);
    setSent(null);
    setKitchensText(next === 'kitchens' && business?.kitchens ? String(business.kitchens) : next === 'checkout' && organization.businessKitchens ? String(organization.businessKitchens) : '');
    setDialog(next);
  };

  const submitCheckout: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    const count = parseKitchens(kitchens);
    if (count === null) {
      setFieldError(t('admin.organizations.business.kitchensInvalid'));
      return;
    }
    setFieldError(null);
    setError(null);
    send.mutate(
      { id: organization.id, data: { kitchens: count, period, companyAdminUserId: adminId === '' ? null : adminId } },
      {
        onSuccess: (link) => {
          setSent(link);
          refresh();
        },
        onError: (failure) => {
          setError(describeBusinessAdminError(t, failure));
        },
      },
    );
  };

  const submitKitchens: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    const count = parseKitchens(kitchens);
    if (count === null) {
      setFieldError(t('admin.organizations.business.kitchensInvalid'));
      return;
    }
    setFieldError(null);
    setError(null);
    setKitchens.mutate(
      { id: organization.id, data: { kitchens: count } },
      {
        onSuccess: () => {
          toast.show({ message: t('admin.organizations.business.kitchensDone'), tone: 'success', 'data-cy': 'admin-org-business-kitchens-toast' });
          refresh();
          close();
        },
        onError: (failure) => {
          setError(describeBusinessAdminError(t, failure));
        },
      },
    );
  };

  const runCancel = () => {
    setError(null);
    cancel.mutate(
      { id: organization.id },
      {
        onSuccess: () => {
          toast.show({ message: t('admin.organizations.business.cancelDone'), tone: 'success', 'data-cy': 'admin-org-business-cancel-toast' });
          refresh();
          close();
        },
        onError: (failure) => {
          setError(describeBusinessAdminError(t, failure));
        },
      },
    );
  };

  return (
    <section className={sectionStyles.section} aria-labelledby="admin-org-business-title" data-cy="admin-org-business">
      <h2 id="admin-org-business-title" className={styles.legend}>
        {t('admin.organizations.business.title')}
      </h2>

      {query.isPending ? (
        <SkeletonGroup label={t('common.loading')} data-cy="admin-org-business-loading">
          <Skeleton shape="text" width="lg" />
        </SkeletonGroup>
      ) : query.isError || !business ? (
        <p className={styles.bannerError} role="alert" data-cy="admin-org-business-error">
          {describeBusinessAdminError(t, query.error)}
        </p>
      ) : (
        <>
          {business.paymentFailedAt ? (
            <PaymentFailedNotice
              message={t('admin.organizations.business.paymentFailed', { date: formatDate(lang, business.paymentFailedAt) })}
              payInvoiceUrl={business.payInvoiceUrl}
              payLabel={t('admin.organizations.business.payInvoice')}
              noticeCy="admin-org-business-payment-failed"
              linkCy="admin-org-business-pay-invoice"
            />
          ) : null}
          <div className={styles.rowTags}>
            <Tag tone={business.plan === OrganizationPlan.business ? 'success' : 'neutral'} data-cy="admin-org-business-plan">
              {t(business.plan === OrganizationPlan.business ? 'admin.organizations.business.planBusiness' : 'admin.organizations.business.planNone')}
            </Tag>
            {/* A cancelled subscription is named once, by the "ends at period end" tag below. */}
            {business.status && !(business.cancelAtPeriodEnd && business.status === SubscriptionStatus.cancelAtPeriodEnd) ? (
              <Tag tone="neutral" data-cy="admin-org-business-status">
                {t(`billing.subscription.statuses.${business.status}`)}
              </Tag>
            ) : null}
            <Tag tone="neutral" data-cy="admin-org-business-kitchens">
              {t('admin.organizations.business.kitchens', { count: business.kitchens ?? 0 })}
            </Tag>
            {business.businessExpiresAt ? (
              <Tag tone={business.active ? 'success' : 'missing'} data-cy="admin-org-business-expires">
                {t(business.active ? 'admin.organizations.business.activeUntil' : 'admin.organizations.business.expiredOn', {
                  date: formatDate(lang, business.businessExpiresAt),
                })}
              </Tag>
            ) : null}
            {business.trialEndsAt ? (
              <Tag tone="neutral" data-cy="admin-org-business-trial">
                {t('admin.organizations.business.trialEnds', { date: formatDate(lang, business.trialEndsAt) })}
              </Tag>
            ) : null}
            {next ? (
              <Tag tone="neutral" data-cy="admin-org-business-next">
                {t(NEXT_KEY[next.kind], { amount: formatMoney(lang, next.amount, business.currency) })}
              </Tag>
            ) : null}
            {business.cancelAtPeriodEnd ? (
              <Tag tone="missing" data-cy="admin-org-business-canceling">
                {t('admin.organizations.business.canceling')}
              </Tag>
            ) : null}
          </div>
          {business.ownerUserId != null ? (
            <p className={styles.hint} data-cy="admin-org-business-holder">
              {t('admin.organizations.business.holder', { email: business.ownerEmail ?? '' })}
            </p>
          ) : hasRunningSubscription(business) ? (
            <div className={styles.bannerError} role="alert" data-cy="admin-org-business-no-holder">
              <p id="admin-org-business-no-holder-text">{t('admin.organizations.business.noHolder')}</p>
              <div>
                <Button
                  variant="primary"
                  size="md"
                  aria-describedby="admin-org-business-no-holder-text"
                  onClick={onMakeOwner}
                  data-cy="admin-org-business-make-owner"
                >
                  {t('admin.organizations.makeOwner.action')}
                </Button>
              </div>
            </div>
          ) : null}
          <div className={styles.rowTags}>
            <Button
              variant="primary"
              size="md"
              // aria-disabled, not disabled: the button stays focusable, so a screen reader reads why it is off.
              aria-disabled={ending}
              aria-describedby={ending ? 'admin-org-business-send-blocked' : undefined}
              onClick={() => {
                open('checkout');
              }}
              data-cy="admin-org-business-send"
            >
              {t('admin.organizations.business.send')}
            </Button>
            <Button
              variant="outline"
              size="md"
              disabled={!hasSubscription}
              onClick={() => {
                open('kitchens');
              }}
              data-cy="admin-org-business-kitchens-change"
            >
              {t('admin.organizations.business.change')}
            </Button>
            <Button
              variant="danger"
              size="md"
              disabled={!hasSubscription || business.cancelAtPeriodEnd}
              onClick={() => {
                open('cancel');
              }}
              data-cy="admin-org-business-cancel"
            >
              {t('admin.organizations.business.cancel')}
            </Button>
          </div>
          {ending ? (
            <p id="admin-org-business-send-blocked" className={styles.bannerInfo} data-cy="admin-org-business-send-blocked">
              {describeBusinessEnding(t, business.currentPeriodEnd ?? business.businessExpiresAt)}
            </p>
          ) : null}
        </>
      )}

      <Modal
        open={dialog === 'checkout'}
        onClose={close}
        title={t('admin.organizations.business.sendTitle')}
        description={t('admin.organizations.business.sendBody')}
        confirmCloseWhenDirty={sent === null}
        data-cy="admin-org-business-send-dialog"
      >
        {sent ? (
          <div className={userStyles.form} data-cy="admin-org-business-sent">
            <p role="status" data-cy="admin-org-business-sent-text">
              {t(sent.emailSent ? 'admin.organizations.business.sentOk' : 'admin.organizations.business.sentNoEmail', { email: sent.companyAdminEmail })}
            </p>
            <p data-cy="admin-org-business-sent-offer">
              {t('admin.organizations.business.offer', {
                kitchens: sent.kitchens,
                price: formatMoney(lang, sent.unitNet, sent.currency),
                period: t(`billing.period.${sent.period}`),
                trial: sent.trialDays,
              })}
            </p>
            {sent.emailSent ? null : (
              <Input label={t('admin.organizations.business.link')} value={sent.checkoutUrl} readOnly data-cy="admin-org-business-sent-link" />
            )}
            <div className={userStyles.formActions}>
              <Button variant="primary" size="md" onClick={close} data-cy="admin-org-business-sent-close">
                {t('common.close')}
              </Button>
            </div>
          </div>
        ) : (
          <form className={userStyles.form} onSubmit={submitCheckout} noValidate data-cy="admin-org-business-send-form">
            <Input
              label={t('admin.organizations.business.kitchensLabel')}
              type="number"
              inputMode="numeric"
              min={1}
              max={500}
              step={1}
              value={kitchens}
              onChange={(event) => {
                setKitchensText(event.target.value);
              }}
              hint={t('admin.organizations.business.kitchensHint')}
              {...(fieldError ? { error: fieldError } : {})}
              data-cy="admin-org-business-send-kitchens"
            />
            <Select
              label={t('admin.organizations.business.periodLabel')}
              value={period}
              options={[
                { value: BillingPeriod.monthly, label: t('pro.billing.monthly') },
                { value: BillingPeriod.yearly, label: t('pro.billing.yearly') },
              ]}
              onChange={(event) => {
                setPeriod(event.target.value === BillingPeriod.yearly ? BillingPeriod.yearly : BillingPeriod.monthly);
              }}
              data-cy="admin-org-business-send-period"
            />
            <Select
              label={t('admin.organizations.business.adminLabel')}
              value={adminId}
              options={[
                { value: '', label: t('admin.organizations.business.adminFirst') },
                ...liveAdmins.map((admin) => ({ value: admin.userId, label: admin.displayName ? `${admin.displayName} (${admin.email})` : admin.email })),
              ]}
              onChange={(event) => {
                setAdminId(event.target.value);
              }}
              data-cy="admin-org-business-send-admin"
            />
            <p
              id="admin-org-business-send-vat"
              className={vat === 'numberMissing' ? styles.bannerInfo : styles.hint}
              data-cy="admin-org-business-send-vat"
            >
              {t(`admin.organizations.business.vat.${vat}`, { vatNumber: organization.vatNumber ?? '' })}
            </p>
            {error ? (
              <p className={userStyles.formError} role="alert" data-cy="admin-org-business-send-error">
                {error}
              </p>
            ) : null}
            <div className={userStyles.formActions}>
              <Button variant="ghost" size="md" onClick={close} data-cy="admin-org-business-send-cancel">
                {t('common.cancel')}
              </Button>
              <Button type="submit" variant="primary" size="md" loading={send.isPending} aria-describedby="admin-org-business-send-vat" data-cy="admin-org-business-send-submit">
                {t('admin.organizations.business.sendConfirm')}
              </Button>
            </div>
          </form>
        )}
      </Modal>

      <Modal
        open={dialog === 'kitchens'}
        onClose={close}
        title={t('admin.organizations.business.changeTitle')}
        description={t('admin.organizations.business.changeBody')}
        confirmCloseWhenDirty
        data-cy="admin-org-business-kitchens-dialog"
      >
        <form className={userStyles.form} onSubmit={submitKitchens} noValidate data-cy="admin-org-business-kitchens-form">
          <Input
            label={t('admin.organizations.business.kitchensLabel')}
            type="number"
            inputMode="numeric"
            min={1}
            max={500}
            step={1}
            value={kitchens}
            onChange={(event) => {
              setKitchensText(event.target.value);
            }}
            hint={t('admin.organizations.business.kitchensHint')}
            {...(fieldError ? { error: fieldError } : {})}
            data-cy="admin-org-business-kitchens-input"
          />
          {error ? (
            <p className={userStyles.formError} role="alert" data-cy="admin-org-business-kitchens-error">
              {error}
            </p>
          ) : null}
          <div className={userStyles.formActions}>
            <Button variant="ghost" size="md" onClick={close} data-cy="admin-org-business-kitchens-cancel">
              {t('common.cancel')}
            </Button>
            <Button type="submit" variant="primary" size="md" loading={setKitchens.isPending} data-cy="admin-org-business-kitchens-submit">
              {t('admin.organizations.business.changeConfirm')}
            </Button>
          </div>
        </form>
      </Modal>

      <Modal
        open={dialog === 'cancel'}
        onClose={close}
        title={t('admin.organizations.business.cancelTitle')}
        description={t('admin.organizations.business.cancelBody')}
        initialFocusRef={cancelRef}
        data-cy="admin-org-business-cancel-dialog"
      >
        <div className={userStyles.form}>
          {error ? (
            <p className={userStyles.formError} role="alert" data-cy="admin-org-business-cancel-error">
              {error}
            </p>
          ) : null}
          <div className={userStyles.formActions}>
            <Button ref={cancelRef} variant="ghost" size="md" onClick={close} data-cy="admin-org-business-cancel-keep">
              {t('admin.organizations.business.cancelKeep')}
            </Button>
            <Button variant="danger" size="md" loading={cancel.isPending} onClick={runCancel} data-cy="admin-org-business-cancel-confirm">
              {t('admin.organizations.business.cancelConfirm')}
            </Button>
          </div>
        </div>
      </Modal>
    </section>
  );
}
