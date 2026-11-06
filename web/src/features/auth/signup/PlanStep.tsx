import { useTranslation } from 'react-i18next';
import { RadioCard, RadioCardGroup } from '../../../ui/RadioCard/RadioCard';
import { PLAN_CHOICES, type PlanChoice, type PlanPrices } from './signupModel';
import signup from './SignUp.module.css';

export interface PlanStepProps {
  value: PlanChoice;
  onChange: (plan: PlanChoice) => void;
  /** Prices from the API's /plans endpoint, formatted for the UI language. Without them the cards show no price. */
  prices?: PlanPrices;
  error?: string;
}

function isPlanChoice(value: string): value is PlanChoice {
  return (PLAN_CHOICES as readonly string[]).includes(value);
}

/** Step 3: Free, Pro monthly or Pro yearly as three radio cards. Pro is requested now and activated later. */
export function PlanStep({ value, onChange, prices, error }: PlanStepProps) {
  const { t } = useTranslation();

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
          description={t('plans.free.description')}
          data-cy="signup-plan-free"
        />
        <RadioCard
          value="proMonthly"
          title={t('plans.proMonthly.title')}
          price={prices ? t('plans.proMonthly.price', { price: prices.monthly }) : undefined}
          description={
            <>
              <strong className={signup.tagline}>{t('plans.proMonthly.tagline')}</strong>
              <span>{t('plans.proMonthly.description')}</span>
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
