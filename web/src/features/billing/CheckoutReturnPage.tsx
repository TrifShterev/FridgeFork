import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';
import { useIsSignedIn } from '../../api/authToken';
import { getGetMySubscriptionQueryKey, useGetMySubscription } from '../../api/generated/endpoints/billing/billing';
import type { MySubscriptionResponse } from '../../api/generated/model/mySubscriptionResponse';
import { RenewalMode } from '../../api/generated/model/renewalMode';
import { SubscriptionStatus } from '../../api/generated/model/subscriptionStatus';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { formatDate } from '../../ui/format';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import styles from './Billing.module.css';
import { isPaidTrial } from './billingPlans';
import { useRefreshAccount } from './useRefreshAccount';

const POLL_MS = 2000;
/** About a minute of waiting; after that the page says the payment is still on its way. */
const MAX_POLLS = 30;

/** FridgeFork's own reference of a free trial that started without a payment (no provider checkout behind it). */
const TRIAL_REFERENCE_PREFIX = 'trial_';

function isReady(data: MySubscriptionResponse | undefined, paying: boolean): boolean {
  const subscription = data?.subscription;
  const status = subscription?.status;
  // Back from paying through the pay link: an unpaid trial only means the payment has not been reported yet.
  if (paying && status === SubscriptionStatus.trialing && subscription?.renewalMode === RenewalMode.prepaid) return false;
  return (
    status === SubscriptionStatus.active ||
    status === SubscriptionStatus.trialing ||
    status === SubscriptionStatus.pendingStart ||
    status === SubscriptionStatus.cancelAtPeriodEnd
  );
}

/**
 * Where the payment provider sends the customer back to. The webhook, not this page, grants the plan: the page polls
 * the subscription (bounded) until it is active or waiting to start, then renews the token so the new plan is in it.
 */
export function CheckoutReturnPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const signedIn = useIsSignedIn();
  const refreshAccount = useRefreshAccount();
  const queryClient = useQueryClient();
  const refreshed = useRef(false);
  const [searchParams] = useSearchParams();
  const sessionId = searchParams.get('session_id');
  const paying = sessionId !== null && !sessionId.startsWith(TRIAL_REFERENCE_PREFIX);
  const [now] = useState(() => Date.now());
  const query = useGetMySubscription({
    query: {
      enabled: signedIn,
      refetchOnMount: 'always',
      staleTime: 0,
      refetchInterval: (q) => (isReady(q.state.data, paying) || q.state.dataUpdateCount >= MAX_POLLS ? false : POLL_MS),
    },
  });
  const ready = isReady(query.data, paying);
  const timedOut = !ready && (queryClient.getQueryState(getGetMySubscriptionQueryKey())?.dataUpdateCount ?? 0) >= MAX_POLLS;
  const subscription = query.data?.subscription ?? null;

  useEffect(() => {
    if (!ready || refreshed.current) return;
    refreshed.current = true;
    void refreshAccount();
  }, [ready, refreshAccount]);

  const paidYearEnd = subscription ? (subscription.endsAt ?? subscription.currentPeriodEnd) : null;
  const paidTrialText =
    subscription && isPaidTrial(subscription, now) && subscription.trialEndsAt && paidYearEnd
      ? t('billing.return.paidTrial', { trialEndsAt: formatDate(lang, subscription.trialEndsAt), endsAt: formatDate(lang, paidYearEnd) })
      : null;
  const accountLink = `${paths.account(lang)}?tab=plan`;

  if (!signedIn) {
    return (
      <article className={styles.page} aria-labelledby="billing-return-title" data-cy="billing-return">
        <h1 id="billing-return-title" className={styles.title}>
          {t('billing.return.title')}
        </h1>
        <ButtonLink to={paths.login(lang)} variant="primary" size="lg" data-cy="billing-return-login">
          {t('nav.login')}
        </ButtonLink>
      </article>
    );
  }

  return (
    <article className={styles.page} aria-labelledby="billing-return-title" data-cy="billing-return">
      <h1 id="billing-return-title" className={styles.title} data-cy="billing-return-title">
        {t('billing.return.title')}
      </h1>
      {ready && subscription ? (
        <section className={styles.card} role="status" data-cy="billing-return-done">
          <p className={styles.success} data-cy="billing-return-done-text">
            {paidTrialText ?? (subscription.status === SubscriptionStatus.pendingStart
              ? t('billing.return.pendingStart', { date: subscription.serviceStartsAt ? formatDate(lang, subscription.serviceStartsAt) : '' })
              : subscription.status === SubscriptionStatus.trialing
                ? subscription.renewalMode === RenewalMode.prepaid
                  ? t('billing.return.trialPrepaid', { date: subscription.trialEndsAt ? formatDate(lang, subscription.trialEndsAt) : '' })
                  : t('billing.return.trialing', { plan: t(`plans.${subscription.plan}.title`), date: subscription.trialEndsAt ? formatDate(lang, subscription.trialEndsAt) : '' })
                : t('billing.return.active', { plan: t(`plans.${subscription.plan}.title`) }))}
          </p>
          <div className={styles.actions}>
            <ButtonLink to={accountLink} variant="primary" size="lg" data-cy="billing-return-account">
              {t('billing.return.toAccount')}
            </ButtonLink>
          </div>
        </section>
      ) : timedOut ? (
        <section className={styles.card} role="status" data-cy="billing-return-waiting">
          <p className={styles.note}>{t('billing.return.waiting')}</p>
          <div className={styles.actions}>
            <ButtonLink to={accountLink} variant="outline" size="lg" data-cy="billing-return-waiting-account">
              {t('billing.return.toAccount')}
            </ButtonLink>
          </div>
        </section>
      ) : (
        <section className={styles.card} data-cy="billing-return-checking">
          <p className={styles.lead} role="status">
            {t('billing.return.checking')}
          </p>
          <SkeletonGroup label={t('common.loading')}>
            <Skeleton shape="text" width="lg" />
          </SkeletonGroup>
        </section>
      )}
    </article>
  );
}
