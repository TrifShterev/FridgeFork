import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useSearchParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { trackSubscriptionStarted } from '../../analytics/events';
import { getGetMySubscriptionQueryKey, useGetMySubscription } from '../../api/generated/endpoints/billing/billing';
import { refreshAccessToken } from '../../api/http';
import {
  getGetCurrentUserQueryKey,
  getGetDashboardQueryKey,
  getGetMyScanQuotaQueryKey,
  getGetSpinQuotaQueryKey,
  useDowngradeMyPlan,
  useUpdateMyPlanRequest,
} from '../../api/generated/endpoints/me/me';
import type { CurrentUserDto } from '../../api/generated/model/currentUserDto';
import { DowngradePlan } from '../../api/generated/model/downgradePlan';
import { PlanChoice } from '../../api/generated/model/planChoice';
import { RoleLevel } from '../../api/generated/model/roleLevel';
import { RequestedPlan } from '../../api/generated/model/requestedPlan';
import { SubscriptionStatus } from '../../api/generated/model/subscriptionStatus';
import { isApiError } from '../../api/problem';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { useTrialUsed } from '../../lib/useTrialUsed';
import { usePlanVat } from '../../lib/usePlanPrices';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { formatDate } from '../../ui/format';
import { Modal } from '../../ui/Modal/Modal';
import { RadioCardGroup } from '../../ui/RadioCard/RadioCard';
import { useToast } from '../../ui/Toast/toastContext';
import authStyles from '../auth/Auth.module.css';
import { isLiveSubscription } from '../billing/billingPlans';
import { SubscriptionPanel } from '../billing/SubscriptionPanel';
import { PlanChoiceCards } from '../pro/PlanChoiceCards';
import styles from './Account.module.css';

export interface PlanTabProps {
  user: CurrentUserDto;
  /** `?plan=` of the address: the plan the user came here to ask for (from the plans page or an upgrade prompt). */
  initialPlan?: 'pro' | 'premium';
}

type PaidChoice =
  | typeof PlanChoice.proMonthly
  | typeof PlanChoice.proYearly
  | typeof PlanChoice.premiumMonthly
  | typeof PlanChoice.premiumYearly;

const PAID_CHOICES: readonly PaidChoice[] = [
  PlanChoice.proMonthly,
  PlanChoice.proYearly,
  PlanChoice.premiumMonthly,
  PlanChoice.premiumYearly,
];

function isPaidChoice(value: string): value is PaidChoice {
  return (PAID_CHOICES as readonly string[]).includes(value);
}

/** Plan tab: what the account has now, the pending Pro request (change or cancel) and how to ask for Pro. */
export function PlanTab({ user, initialPlan }: PlanTabProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const update = useUpdateMyPlanRequest();
  const downgrade = useDowngradeMyPlan();
  const [searchParams] = useSearchParams();
  const { checkoutEnabled } = usePlanVat();
  const trialUsed = useTrialUsed();
  const subscriptionQuery = useGetMySubscription();
  const subscriptionData = subscriptionQuery.data;
  // A running subscription gives the plan: it is changed here (cancel, resume, withdraw), not asked for by hand.
  const live = isLiveSubscription(subscriptionData?.subscription ?? null);
  // A cancelled subscription never renews, so there is no next renewal to move to Pro at.
  const canceled = subscriptionData?.subscription?.status === SubscriptionStatus.cancelAtPeriodEnd;
  const renewNotice = searchParams.get('renew');
  const hasBilling = subscriptionData !== undefined && (subscriptionData.subscription !== null || subscriptionData.payments.length > 0 || subscriptionData.refunds.length > 0);
  const [downgradeTo, setDowngradeTo] = useState<DowngradePlan | null>(null);
  const [error, setError] = useState<string | null>(null);
  /** The downgrade whose button was clicked and waits for the subscription. */
  const [awaiting, setAwaiting] = useState<DowngradePlan | null>(null);
  /** The load error on screen while its retry runs: the query drops its own error as soon as it loads again. */
  const [retrying, setRetrying] = useState<string | null>(null);
  // Display only (which plans and buttons to offer); what a plan allows always comes from capabilities.
  // A company member's plan is set by the company: no plan change and no request (the server refuses both, 403 plan-managed-by-company).
  const managedBy = user.company?.name ?? null;
  const isStaff = user.roleLevel === RoleLevel.admin || user.roleLevel === RoleLevel.superAdmin;
  const isPremium = user.roleLevel === RoleLevel.premium;
  const isPro = user.roleLevel === RoleLevel.pro || isPremium;
  // Pro accounts can only move up, so a `pro` deep link means nothing to them.
  const wantsPremium = isPro || initialPlan === 'premium';
  const [choice, setChoice] = useState<PaidChoice>(wantsPremium ? PlanChoice.premiumYearly : PlanChoice.proYearly);
  const requested = user.requestedPlan;
  const pending = requested !== RequestedPlan.none;
  const mayChoose = !isStaff && !isPremium && managedBy === null;
  const loadError =
    subscriptionData !== undefined
      ? null
      : (retrying ??
        (subscriptionQuery.isError
          ? t(isApiError(subscriptionQuery.error) && subscriptionQuery.error.kind === 'network' ? 'errors.network' : 'errors.generic')
          : null));

  const retryLoad = async (shown: string) => {
    setRetrying(shown);
    await subscriptionQuery.refetch();
    setRetrying(null);
  };

  // The dialog says what happens to a subscriber or to anyone else, so it opens only once the subscription is known.
  const openDowngrade = async (plan: DowngradePlan) => {
    if (awaiting !== null) return;
    setError(null);
    if (subscriptionData === undefined) {
      setAwaiting(plan);
      // Joins a first load still in flight and retries a failed one.
      const { data, error: failure } = await subscriptionQuery.refetch();
      setAwaiting(null);
      if (data === undefined) {
        setError(isApiError(failure) && failure.kind === 'network' ? t('errors.network') : t('account.plan.downgrade.error'));
        return;
      }
      // Cancelled in the meantime: the button goes away and the panel below offers Resume.
      if (plan === DowngradePlan.pro && data.subscription?.status === SubscriptionStatus.cancelAtPeriodEnd) return;
    }
    setDowngradeTo(plan);
  };

  const confirmDowngrade = () => {
    if (downgradeTo === null) return;
    const plan = downgradeTo;
    // Read now: the refetch after the change must not decide what the toast says.
    const done = live
      ? plan === DowngradePlan.free ? 'billing.subscription.cancelDone' : 'account.plan.downgrade.doneSubscriberPro'
      : plan === DowngradePlan.free ? 'account.plan.downgrade.doneFree' : 'account.plan.downgrade.donePro';
    setError(null);
    downgrade.mutate(
      { data: { plan } },
      {
        onSuccess: () => {
          // Without a subscription the server has changed the role and ended our other sessions: a new token carries the
          // new level. A subscriber keeps the role until the renewal; the same refresh and refetches do no harm.
          void refreshAccessToken().then(() => {
            void queryClient.invalidateQueries({ queryKey: getGetCurrentUserQueryKey() });
            void queryClient.invalidateQueries({ queryKey: getGetMySubscriptionQueryKey() });
            void queryClient.invalidateQueries({ queryKey: getGetDashboardQueryKey() });
            void queryClient.invalidateQueries({ queryKey: getGetSpinQuotaQueryKey() });
            void queryClient.invalidateQueries({ queryKey: getGetMyScanQuotaQueryKey() });
            setDowngradeTo(null);
            toast.show({
              message: t(done),
              tone: 'success',
              'data-cy': 'account-plan-toast',
            });
          });
        },
        onError: (failure) => {
          setDowngradeTo(null);
          if (isApiError(failure) && failure.problem.code === 'plan-not-applicable') setError(t('account.plan.notApplicable'));
          else if (isApiError(failure) && failure.problem.code === 'plan-managed-by-company') setError(t('company.errors.plan-managed-by-company'));
          else if (isApiError(failure) && failure.problem.code === 'subscription-not-renewing') setError(t('billing.errors.subscription-not-renewing'));
          else if (isApiError(failure) && failure.problem.code === 'subscription-canceled') {
            // Canceled elsewhere since this page loaded it.
            setError(t('billing.errors.subscription-canceled'));
            void queryClient.invalidateQueries({ queryKey: getGetMySubscriptionQueryKey() });
          }
          else setError(isApiError(failure) && failure.kind === 'network' ? t('errors.network') : t('account.plan.downgrade.error'));
        },
      },
    );
  };

  const send = (plan: PlanChoice, message: string) => {
    setError(null);
    update.mutate(
      { data: { plan } },
      {
        onSuccess: (updated) => {
          trackSubscriptionStarted(plan);
          queryClient.setQueryData(getGetCurrentUserQueryKey(), updated);
          toast.show({ message, tone: 'success', 'data-cy': 'account-plan-toast' });
        },
        onError: (failure) => {
          if (isApiError(failure) && failure.problem.code === 'plan-not-applicable') setError(t('account.plan.notApplicable'));
          else if (isApiError(failure) && failure.problem.code === 'plan-managed-by-company') setError(t('company.errors.plan-managed-by-company'));
          else setError(isApiError(failure) && failure.kind === 'network' ? t('errors.network') : t('account.plan.error'));
        },
      },
    );
  };

  return (
    <div className={styles.tab} data-cy="account-plan">
      <section className={styles.card} aria-labelledby="account-plan-title" data-cy="account-plan-current">
        <h2 id="account-plan-title" className={styles.h2}>
          {t('account.plan.title')}
        </h2>
        <p className={styles.status} data-cy="account-plan-status">
          {isStaff
            ? t('account.plan.staff')
            : isPremium
              ? t('account.plan.currentPremium')
              : isPro
                ? t('account.plan.currentPro')
                : t('account.plan.currentFree')}
        </p>
        {managedBy !== null ? (
          <p className={styles.note} data-cy="account-plan-managed">
            {t('account.plan.managedByCompany', { company: managedBy })}
          </p>
        ) : null}
        {isPro && !isStaff && user.proExpiresAt ? (
          <p className={styles.muted} data-cy="account-plan-until">
            {t('account.plan.activeUntil', { date: formatDate(lang, user.proExpiresAt) })}
          </p>
        ) : null}

        {isPro && !isStaff && managedBy === null ? (
          <div className={styles.actions}>
            {isPremium && !canceled ? (
              <Button
                variant="outline"
                size="md"
                loading={awaiting === DowngradePlan.pro}
                onClick={() => {
                  void openDowngrade(DowngradePlan.pro);
                }}
                data-cy="account-plan-switch-pro"
              >
                {t('account.plan.downgrade.switchCta')}
              </Button>
            ) : null}
            <Button
              variant="outline"
              size="md"
              loading={awaiting === DowngradePlan.free}
              onClick={() => {
                void openDowngrade(DowngradePlan.free);
              }}
              data-cy="account-plan-cancel"
            >
              {t('account.plan.downgrade.cancelCta')}
            </Button>
          </div>
        ) : null}

        {pending ? (
          <>
            <p className={styles.note} data-cy="account-plan-requested">
              {t('account.plan.requested', { plan: t(`plans.${requested}.title`) })}
              {user.planRequestedAt ? ` ${t('account.plan.requestedOn', { date: formatDate(lang, user.planRequestedAt) })}` : ''}
            </p>
            <div className={styles.actions}>
              <Button
                variant="outline"
                size="md"
                loading={update.isPending}
                onClick={() => {
                  send(PlanChoice.free, t('account.plan.cancelled'));
                }}
                data-cy="account-plan-request-cancel"
              >
                {t('account.plan.cancel')}
              </Button>
            </div>
          </>
        ) : null}
        {error ? (
          <p className={authStyles.formError} role="alert" data-cy="account-plan-error">
            {error}
          </p>
        ) : null}
      </section>

      {hasBilling || renewNotice ? (
        <SubscriptionPanel data={subscriptionData} renewNotice={renewNotice} />
      ) : null}

      {/* One alert at a time: a failed click has already said so in the card above, and its button retries. */}
      {mayChoose && loadError !== null && error === null ? (
        <div className={styles.card}>
          <p className={authStyles.formError} role="alert" data-cy="account-plan-load-error">
            {loadError}
          </p>
          <div className={styles.actions}>
            <Button
              variant="outline"
              size="md"
              loading={retrying !== null}
              onClick={() => {
                void retryLoad(loadError);
              }}
              data-cy="account-plan-load-retry"
            >
              {t('errors.retry')}
            </Button>
          </div>
        </div>
      ) : null}

      {mayChoose && subscriptionData !== undefined && !live ? (
        <section className={styles.card} aria-labelledby="account-plan-choose-title" data-cy="account-plan-choose">
          <h2 id="account-plan-choose-title" className={styles.h2}>
            {t(checkoutEnabled ? 'account.plan.chooseCheckout' : 'account.plan.choose')}
          </h2>
          <p className={styles.muted}>{t(checkoutEnabled ? (trialUsed ? 'account.plan.chooseCheckoutLead' : 'account.plan.chooseCheckoutLeadTrial') : 'account.plan.chooseLead')}</p>
          <RadioCardGroup
            legend={t('plans.legend')}
            hideLegend
            name="account-plan"
            value={choice}
            onChange={(value) => {
              if (isPaidChoice(value)) setChoice(value);
            }}
            data-cy="account-plan-options"
          >
            <PlanChoiceCards cyPrefix="account-plan" includePro={!isPro} hideTrial={trialUsed} />
          </RadioCardGroup>
          <p className={styles.muted} data-cy="account-plan-vat-note">
            {t('plans.vatNote')}
          </p>
          <div className={styles.actions}>
            {checkoutEnabled ? (
              <ButtonLink to={paths.checkout(lang, choice)} variant="primary" size="lg" data-cy="account-plan-subscribe">
                {t('account.plan.subscribe', { plan: t(choice === PlanChoice.premiumMonthly || choice === PlanChoice.premiumYearly ? 'pro.compare.planName.premium' : 'pro.compare.planName.pro') })}
              </ButtonLink>
            ) : (
            <Button
              variant="primary"
              size="lg"
              loading={update.isPending}
              disabled={pending && requested === choice}
              onClick={() => {
                send(choice, t('account.plan.savedToast'));
              }}
              data-cy="account-plan-request"
            >
              {t('account.plan.request', { plan: t(choice === PlanChoice.premiumMonthly || choice === PlanChoice.premiumYearly ? 'pro.compare.planName.premium' : 'pro.compare.planName.pro') })}
            </Button>
            )}
          </div>
        </section>
      ) : null}

      <Modal
        open={downgradeTo !== null}
        onClose={() => {
          setDowngradeTo(null);
        }}
        title={t(downgradeTo === DowngradePlan.pro ? 'account.plan.downgrade.titlePro' : 'account.plan.downgrade.titleFree')}
        description={t(live ? (downgradeTo === DowngradePlan.pro ? 'account.plan.downgrade.bodySubscriberPro' : 'account.plan.downgrade.bodySubscriberFree') : 'account.plan.downgrade.body')}
        data-cy="account-plan-downgrade-dialog"
      >
        <div className={styles.actions}>
          <Button
            variant="dark"
            size="lg"
            loading={downgrade.isPending}
            onClick={confirmDowngrade}
            data-cy="account-plan-downgrade-confirm"
          >
            {t('account.plan.downgrade.confirm')}
          </Button>
          <Button
            variant="ghost"
            size="lg"
            onClick={() => {
              setDowngradeTo(null);
            }}
            data-cy="account-plan-downgrade-dismiss"
          >
            {t('account.plan.downgrade.keep')}
          </Button>
        </div>
      </Modal>
    </div>
  );
}
