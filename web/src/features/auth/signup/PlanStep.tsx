import { useTranslation } from 'react-i18next';
import { usePlanVat } from '../../../lib/usePlanPrices';
import { PlanChoiceCards } from '../../pro/PlanChoiceCards';
import { RadioCardGroup } from '../../../ui/RadioCard/RadioCard';
import { PLAN_CHOICES, type PlanChoice } from './signupModel';
import signup from './SignUp.module.css';

export interface PlanStepProps {
  value: PlanChoice;
  onChange: (plan: PlanChoice) => void;
  error?: string;
  /** The country chosen in the profile step: the plan prices follow its region. */
  country?: string;
}

function isPlanChoice(value: string): value is PlanChoice {
  return (PLAN_CHOICES as readonly string[]).includes(value);
}

/** Step 3: Free, Pro and Premium (each monthly or yearly) as radio cards, priced for the region of the chosen country. A paid plan is requested now and activated later. */
export function PlanStep({ value, onChange, error, country }: PlanStepProps) {
  const { t } = useTranslation();
  const { checkoutEnabled } = usePlanVat();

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
        <PlanChoiceCards cyPrefix="signup-plan" includeFree {...(country ? { country } : {})} />
      </RadioCardGroup>
      <p className={signup.vatNote} data-cy="signup-plan-vat-note">
        {t('plans.vatNote')}
      </p>
      <p className={signup.note} data-cy="signup-payment-note">
        {checkoutEnabled ? t('auth.signup.paymentNoteCheckout') : t('auth.signup.paymentNote')}
      </p>
    </>
  );
}
