import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { getGetCurrentUserQueryKey, useUpdateMyPlanRequest } from '../../api/generated/endpoints/me/me';
import type { CurrentUserDto } from '../../api/generated/model/currentUserDto';
import { PlanChoice } from '../../api/generated/model/planChoice';
import { RequestedPlan } from '../../api/generated/model/requestedPlan';
import { isApiError } from '../../api/problem';
import { useLanguage } from '../../i18n/useLanguage';
import { usePlanPrices } from '../../lib/usePlanPrices';
import { Button } from '../../ui/Button/Button';
import { formatDate } from '../../ui/format';
import { RadioCard, RadioCardGroup } from '../../ui/RadioCard/RadioCard';
import { useToast } from '../../ui/Toast/toastContext';
import authStyles from '../auth/Auth.module.css';
import styles from './Account.module.css';

export interface PlanTabProps {
  user: CurrentUserDto;
}

type ProChoice = typeof PlanChoice.proMonthly | typeof PlanChoice.proYearly;

/** Plan tab: what the account has now, the pending Pro request (change or cancel) and how to ask for Pro. */
export function PlanTab({ user }: PlanTabProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const prices = usePlanPrices();
  const update = useUpdateMyPlanRequest();
  const [choice, setChoice] = useState<ProChoice>(PlanChoice.proYearly);
  const [error, setError] = useState<string | null>(null);
  const isStaff = user.capabilities.canManageRecipes;
  const isPro = user.capabilities.canSearchCatalogue;
  const requested = user.requestedPlan;
  const pending = requested !== RequestedPlan.none;

  const send = (plan: PlanChoice, message: string) => {
    setError(null);
    update.mutate(
      { data: { plan } },
      {
        onSuccess: (updated) => {
          queryClient.setQueryData(getGetCurrentUserQueryKey(), updated);
          toast.show({ message, tone: 'success', 'data-cy': 'account-plan-toast' });
        },
        onError: (failure) => {
          if (isApiError(failure) && failure.problem.code === 'plan-not-applicable') setError(t('account.plan.notApplicable'));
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
          {isStaff ? t('account.plan.staff') : isPro ? t('account.plan.currentPro') : t('account.plan.currentFree')}
        </p>
        {isPro && !isStaff && user.proExpiresAt ? (
          <p className={styles.muted} data-cy="account-plan-until">
            {t('account.plan.proUntil', { date: formatDate(lang, user.proExpiresAt) })}
          </p>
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
                data-cy="account-plan-cancel"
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

      {!isStaff && !isPro ? (
        <section className={styles.card} aria-labelledby="account-plan-choose-title" data-cy="account-plan-choose">
          <h2 id="account-plan-choose-title" className={styles.h2}>
            {t('account.plan.choose')}
          </h2>
          <p className={styles.muted}>{t('account.plan.chooseLead')}</p>
          <RadioCardGroup
            legend={t('plans.legend')}
            hideLegend
            name="account-plan"
            value={choice}
            onChange={(value) => {
              if (value === PlanChoice.proMonthly || value === PlanChoice.proYearly) setChoice(value);
            }}
            data-cy="account-plan-options"
          >
            <RadioCard
              value={PlanChoice.proMonthly}
              title={t('plans.proMonthly.title')}
              price={prices ? t('plans.proMonthly.price', { price: prices.monthly }) : undefined}
              description={t('plans.proMonthly.tagline')}
              data-cy="account-plan-pro-monthly"
            />
            <RadioCard
              value={PlanChoice.proYearly}
              title={t('plans.proYearly.title')}
              price={prices ? t('plans.proYearly.price', { price: prices.yearlyPerMonth }) : undefined}
              badge={prices ? t('plans.bestValue') : undefined}
              description={prices ? t('plans.save', { percent: prices.savePercent }) : undefined}
              data-cy="account-plan-pro-yearly"
            />
          </RadioCardGroup>
          <div className={styles.actions}>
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
              {t('account.plan.request')}
            </Button>
          </div>
        </section>
      ) : null}
    </div>
  );
}
