import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';
import { useGetCompanyBusiness } from '../../api/generated/endpoints/company/company';
import { OrganizationPlan } from '../../api/generated/model/organizationPlan';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { formatMoney } from '../../lib/usePlanPrices';
import { nextCharge } from '../billing/nextCharge';
import { PaymentFailedNotice } from '../billing/PaymentFailedNotice';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { formatDate } from '../../ui/format';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Tag } from '../../ui/Tag/Tag';
import adminStyles from '../admin/Admin.module.css';
import styles from './Company.module.css';

/** `?business=` of the company address: where the Business checkout link sent the company admin back to. */
const NOTICES = {
  started: { key: 'company.business.notice.started', tone: 'bannerSuccess' },
  invalid: { key: 'company.business.notice.invalid', tone: 'bannerError' },
  unavailable: { key: 'company.business.notice.unavailable', tone: 'bannerError' },
  'already-subscribed': { key: 'company.business.notice.already-subscribed', tone: 'bannerInfo' },
  canceled: { key: 'company.business.notice.canceled', tone: 'bannerInfo' },
  'subscription-ending': { key: 'company.business.notice.subscription-ending', tone: 'bannerInfo' },
} as const;

function noticeOf(value: string | null) {
  return value !== null && Object.hasOwn(NOTICES, value) ? NOTICES[value as keyof typeof NOTICES] : null;
}

/**
 * The company admin's Business plan: plan, paid kitchens, status, trial end, period end and the next charge,
 * from GET /company/business. FridgeFork manages the subscription, so there is no cancel or change button here.
 */
export function CompanyBusinessCard() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const [searchParams, setSearchParams] = useSearchParams();
  const query = useGetCompanyBusiness({ query: { staleTime: 60_000, retry: false } });
  const notice = noticeOf(searchParams.get('business'));
  const business = query.data;

  const nextInvoice = business ? nextCharge(business) : null;
  // Only the `subscription-ending` notice uses it; the other texts have no date.
  const endsAt = business?.cancelAtPeriodEnd ? (business.currentPeriodEnd ?? business.businessExpiresAt) : null;
  const dismiss = () => {
    const next = new URLSearchParams(searchParams);
    next.delete('business');
    setSearchParams(next, { replace: true });
  };

  return (
    <section className={styles.card} aria-labelledby="company-business-title" data-cy="company-business">
      <div className={styles.businessHead}>
        <h2 id="company-business-title" className={styles.cardTitle}>
          {t('company.business.title')}
        </h2>
        {business ? (
          <Tag tone={business.active ? 'success' : 'neutral'} data-cy="company-business-active">
            {t(business.active ? 'company.business.active' : 'company.business.inactive')}
          </Tag>
        ) : null}
      </div>

      {notice ? (
        <div className={adminStyles[notice.tone]} role="status" data-cy="company-business-notice">
          <p>
            {notice.key === 'company.business.notice.subscription-ending' && endsAt
              ? t('company.business.notice.subscription-ending-until', { date: formatDate(lang, endsAt) })
              : t(notice.key)}
          </p>
          <Button variant="ghost" size="sm" onClick={dismiss} data-cy="company-business-notice-dismiss">
            {t('company.business.dismiss')}
          </Button>
        </div>
      ) : null}

      {query.isPending ? (
        <SkeletonGroup label={t('common.loading')} data-cy="company-business-loading">
          <Skeleton shape="text" width="lg" />
          <Skeleton shape="text" width="md" />
        </SkeletonGroup>
      ) : query.isError || !business ? (
        <p className={styles.businessNote} role="alert" data-cy="company-business-error">
          {t('company.business.error')}
        </p>
      ) : business.plan === OrganizationPlan.none && business.subscriptionId === null ? (
        <>
          <p className={styles.businessNote} data-cy="company-business-none">
            {t('company.business.none')}
          </p>
          <div>
            <ButtonLink to={paths.partners(lang)} variant="outline" size="md" data-cy="company-business-talk">
              {t('company.business.talk')}
            </ButtonLink>
          </div>
        </>
      ) : (
        <>
          {business.paymentFailedAt ? (
            <PaymentFailedNotice
              message={t('company.business.paymentFailed', { date: formatDate(lang, business.paymentFailedAt) })}
              payInvoiceUrl={business.payInvoiceUrl}
              payLabel={t('company.business.payInvoice')}
              noticeCy="company-business-payment-failed"
              linkCy="company-business-pay-invoice"
            />
          ) : null}
          <dl className={styles.businessGrid} data-cy="company-business-details">
            <dt>{t('company.business.plan')}</dt>
            <dd data-cy="company-business-plan">{t('company.business.planName')}</dd>
            <dt>{t('company.business.kitchens')}</dt>
            <dd data-cy="company-business-kitchens">{business.kitchens ?? 0}</dd>
            {business.status ? (
              <>
                <dt>{t('company.business.status')}</dt>
                <dd data-cy="company-business-status">{t(`billing.subscription.statuses.${business.status}`)}</dd>
              </>
            ) : null}
            {business.trialEndsAt ? (
              <>
                <dt>{t('company.business.trialEnds')}</dt>
                <dd data-cy="company-business-trial-ends">{formatDate(lang, business.trialEndsAt)}</dd>
              </>
            ) : null}
            {business.currentPeriodEnd ? (
              <>
                <dt>{t('company.business.periodEnd')}</dt>
                <dd data-cy="company-business-period-end">{formatDate(lang, business.currentPeriodEnd)}</dd>
              </>
            ) : null}
            {nextInvoice ? (
              <>
                <dt>{t('company.business.nextAmount')}</dt>
                <dd data-cy="company-business-next-amount">
                  {formatMoney(lang, nextInvoice.amount, business.currency)}{' '}
                  {t(nextInvoice.kind === 'incl' ? 'company.business.inclVat' : nextInvoice.kind === 'reverse' ? 'company.business.reverseCharge' : 'company.business.exclVat')}
                </dd>
              </>
            ) : null}
            {business.businessExpiresAt ? (
              <>
                <dt>{t('company.business.accessUntil')}</dt>
                <dd data-cy="company-business-expires">{formatDate(lang, business.businessExpiresAt)}</dd>
              </>
            ) : null}
          </dl>
          {business.cancelAtPeriodEnd ? (
            <p className={styles.businessNote} data-cy="company-business-canceling">
              {t('company.business.canceling')}
            </p>
          ) : null}
          <p className={styles.businessNote} data-cy="company-business-managed">
            {t('company.business.managed')}
          </p>
        </>
      )}
    </section>
  );
}
