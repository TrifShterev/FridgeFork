import { useTranslation } from 'react-i18next';
import { tierParams, usePlanLimitsOrUndefined } from '../../../lib/planLimits';
import { RadioCard, RadioCardGroup } from '../../../ui/RadioCard/RadioCard';
import type { AllPlanPrices } from '../../../lib/usePlanPrices';
import { PLAN_CHOICES, type PlanChoice } from './signupModel';
import signup from './SignUp.module.css';

export interface PlanStepProps {
  value: PlanChoice;
  onChange: (plan: PlanChoice) => void;
  /** Prices from the API's /plans endpoint, formatted for the UI language. Without them the cards show no price. */
  prices?: AllPlanPrices;
  error?: string;
}

function isPlanChoice(value: string): value is PlanChoice {
  return (PLAN_CHOICES as readonly string[]).includes(value);
}

/** Step 3: Free, Pro and Premium (each monthly or yearly) as radio cards. A paid plan is requested now and activated later. */
export function PlanStep({ value, onChange, prices, error }: PlanStepProps) {
  const { t } = useTranslation();
  // Numbers come from GET /plans; a card shows no limits text until they arrive rather than a wrong figure.
  const limits = usePlanLimitsOrUndefined();

  return (
    <>
      <p className={signup.muted}>{t('auth.signup.planLead')}</p>
      <RadioCardGroup
        legend={t('plans.legend')}
        hideLegend
        name="signup-plan"
        value={value}
        onChange={(next) => {
          if (isPlanChoice(next)) onChange(next);
        }}
        error={error}
        data-cy="signup-plan"
      >
        <RadioCard
          value="free"
          title={t('plans.free.title')}
          price={t('plans.free.price')}
          description={limits ? t('plans.free.description', tierParams(limits.free)) : undefined}
          data-cy="signup-plan-free"
        />
        <RadioCard
          value="proMonthly"
          title={t('plans.proMonthly.title')}
          price={prices ? t('plans.proMonthly.price', { price: prices.monthly }) : undefined}
          description={
            <>
              <strong className={signup.tagline}>{t('plans.proMonthly.tagline')}</strong>
              {limits ? <span>{t('plans.proMonthly.description', tierParams(limits.pro))}</span> : null}
            </>
          }
          data-cy="signup-plan-pro-monthly"
        />
        <RadioCard
          value="proYearly"
          title={t('plans.proYearly.title')}
          price={prices ? t('plans.proYearly.price', { price: prices.yearlyPerMonth }) : undefined}
          badge={prices ? t('plans.bestValue') : undefined}
          description={
            <>
              {prices ? <strong className={signup.tagline}>{t('plans.save', { percent: prices.savePercent })}</strong> : null}
              <span>{t('plans.proYearly.description')}</span>
            </>
          }
          data-cy="signup-plan-pro-yearly"
        />
        <RadioCard
          value="premiumMonthly"
          title={t('plans.premiumMonthly.title')}
          price={prices?.premium ? t('plans.premiumMonthly.price', { price: prices.premium.monthly }) : undefined}
          description={
            <>
              <strong className={signup.tagline}>{t('plans.premiumMonthly.tagline')}</strong>
              {limits ? <span>{t('plans.premiumMonthly.description', tierParams(limits.premium))}</span> : null}
            </>
          }
          data-cy="signup-plan-premium-monthly"
        />
        <RadioCard
          value="premiumYearly"
          title={t('plans.premiumYearly.title')}
          price={prices?.premium ? t('plans.premiumYearly.price', { price: prices.premium.yearlyPerMonth }) : undefined}
          badge={prices?.premium ? t('plans.bestValue') : undefined}
          description={
            <>
              {prices?.premium ? (
                <strong className={signup.tagline}>{t('plans.save', { percent: prices.premium.savePercent })}</strong>
              ) : null}
              <span>{t('plans.premiumYearly.description')}</span>
            </>
          }
          data-cy="signup-plan-premium-yearly"
        />
      </RadioCardGroup>
      <p className={signup.vatNote} data-cy="signup-plan-vat-note">
        {t('plans.vatNote')}
      </p>
      <p className={signup.note} data-cy="signup-payment-note">
        {t('auth.signup.paymentNote')}
      </p>
    </>
  );
}
