import { useEffect, useRef, useState, type ReactNode, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '../../../ui/Button/Button';
import { WizardProgress } from '../../../ui/WizardProgress/WizardProgress';
import { AuthShell } from '../AuthShell';
import styles from '../Auth.module.css';
import { AccountStep, type AccountStepProps } from './AccountStep';
import { AgreementsStep } from './AgreementsStep';
import { PlanStep } from './PlanStep';
import { ProfileStep } from './ProfileStep';
import {
  allConsentsGiven,
  emptyDraft,
  firstStepWithError,
  SIGNUP_STEPS,
  validateStep,
  type ExternalSignUp,
  type SignUpDraft,
  type SignUpField,
  type SignUpFieldErrors,
} from './signupModel';
import signup from './SignUp.module.css';

export interface SignUpWizardProps {
  /** Social sign-up in progress (`?ext=`): the provider supplied the e-mail, so step 1 only confirms it. */
  external?: ExternalSignUp;
  providerHrefs?: AccountStepProps['providerHrefs'];
  /** Starting values, e.g. the name the sign-in provider returned. */
  initial?: Partial<SignUpDraft>;
  loginHref: string;
  /** Server-side field errors (already translated). The wizard jumps to the first step that owns one. */
  serverErrors?: SignUpFieldErrors;
  /** A general failure under the form (network, rate limit, Turnstile, ...). */
  formError?: string;
  /** True while the registration request runs. */
  submitting?: boolean;
  /** The Turnstile widget, shown on the last step. */
  turnstile?: ReactNode;
  /** Called with the finished draft when Create account is pressed with every consent given. */
  onSubmit: (draft: SignUpDraft) => void;
}

const LAST_STEP = SIGNUP_STEPS.length - 1;

/** The error field that belongs to each draft value. */
const FIELD_OF_DRAFT_KEY: Record<keyof SignUpDraft, SignUpField> = {
  email: 'email',
  password: 'password',
  displayName: 'displayName',
  phone: 'phone',
  addressLine: 'addressLine',
  city: 'city',
  postCode: 'postCode',
  countryCode: 'countryCode',
  avatarPresetId: 'avatar',
  avatarFile: 'avatar',
  plan: 'plan',
  consents: 'consents',
  enableTwoFactor: 'consents',
};

/**
 * The 4-step sign-up wizard (Account, Profile, Plan, Agreements). It is purely presentational: the draft
 * lives in memory here, nothing is persisted, and the parent decides what Create account does.
 */
export function SignUpWizard({
  external,
  providerHrefs,
  initial,
  loginHref,
  serverErrors,
  formError,
  submitting = false,
  turnstile,
  onSubmit,
}: SignUpWizardProps) {
  const { t } = useTranslation();
  const [draft, setDraft] = useState<SignUpDraft>(() => ({ ...emptyDraft(), ...initial }));
  const [stepIndex, setStepIndex] = useState(0);
  const [localErrors, setLocalErrors] = useState<SignUpFieldErrors>({});
  const [seenServerErrors, setSeenServerErrors] = useState(serverErrors);
  const titleRef = useRef<HTMLHeadingElement>(null);
  const previousStep = useRef(stepIndex);
  const formRef = useRef<HTMLFormElement>(null);
  // Counts the times the form asked for focus on its first error (a failed Next/Create, or an error from the server).
  const [errorFocus, setErrorFocus] = useState(0);

  // New server errors send the user back to the step that owns the first of them (409 e-mail -> step 1).
  if (serverErrors !== seenServerErrors) {
    setSeenServerErrors(serverErrors);
    const owner = serverErrors ? firstStepWithError(serverErrors) : null;
    if (owner !== null) setStepIndex(owner);
    if (owner !== null || (serverErrors && Object.keys(serverErrors).length > 0)) setErrorFocus((n) => n + 1);
  }

  // Move focus to the step heading when the step changes, so keyboard and screen-reader users land on it.
  useEffect(() => {
    if (previousStep.current !== stepIndex) {
      previousStep.current = stepIndex;
      titleRef.current?.focus();
    }
  }, [stepIndex]);

  // A failed step: focus goes to the first invalid field (after the errors are on screen).
  useEffect(() => {
    if (errorFocus === 0) return;
    formRef.current?.querySelector<HTMLElement>('[aria-invalid="true"]')?.focus();
  }, [errorFocus]);

  const step = SIGNUP_STEPS[stepIndex] ?? 'account';
  const errors: SignUpFieldErrors = { ...localErrors, ...serverErrors };
  const isLast = stepIndex === LAST_STEP;

  const update = (patch: Partial<SignUpDraft>) => {
    setDraft((current) => ({ ...current, ...patch }));
    // Editing a field clears its own error.
    const edited = (Object.keys(patch) as (keyof SignUpDraft)[]).map((key) => FIELD_OF_DRAFT_KEY[key]);
    setLocalErrors((current) => Object.fromEntries(Object.entries(current).filter(([field]) => !edited.includes(field as SignUpField))));
  };

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    if (isLast && !allConsentsGiven(draft.consents)) return;
    const problems = validateStep(step, draft, external !== undefined);
    const fields = Object.keys(problems) as SignUpField[];
    setLocalErrors(Object.fromEntries(fields.map((field) => [field, t(`auth.signup.errors.${problems[field] ?? 'generic'}`)])));
    if (fields.length > 0) {
      setErrorFocus((n) => n + 1);
      return;
    }
    if (isLast) onSubmit(draft);
    else setStepIndex(stepIndex + 1);
  };

  const steps = SIGNUP_STEPS.map((id) => ({ id, label: t(`auth.signup.steps.${id}`) }));
  const blocked = isLast && !allConsentsGiven(draft.consents);

  return (
    <AuthShell labelledBy="signup-title" data-cy="signup-page" tab="signup" guest wide>
        <header className={signup.header}>
          <h1 id="signup-title" className={styles.title} data-cy="signup-title">
            {t('auth.signup.title')}
          </h1>
          <p className={styles.lead}>{t('auth.signup.lead')}</p>
        </header>
        <WizardProgress steps={steps} current={stepIndex} label={t('auth.signup.progress')} data-cy="signup-progress" />

        <form ref={formRef} className={styles.form} onSubmit={submit} noValidate data-cy="signup-form">
          <section className={styles.stepBody} aria-labelledby="signup-step-title" data-cy={`signup-step-${step}`}>
            <h2 id="signup-step-title" ref={titleRef} tabIndex={-1} className={signup.stepTitle} data-cy="signup-step-title">
              {t(`auth.signup.stepTitle.${step}`)}
            </h2>
            {step === 'account' ? (
              <AccountStep draft={draft} onChange={update} errors={errors} external={external} providerHrefs={providerHrefs} loginHref={loginHref} />
            ) : null}
            {step === 'profile' ? <ProfileStep draft={draft} onChange={update} errors={errors} /> : null}
            {step === 'plan' ? <PlanStep value={draft.plan} onChange={(plan) => { update({ plan }); }} error={errors.plan} country={draft.countryCode} /> : null}
            {step === 'agreements' ? <AgreementsStep draft={draft} onChange={update} errors={errors} turnstile={turnstile} /> : null}
          </section>

          {formError ? (
            <p className={styles.formError} role="alert" data-cy="signup-error">
              {formError}
            </p>
          ) : null}
          {blocked ? (
            <p id="signup-consents-hint" className={styles.hint} data-cy="signup-consents-hint">
              {t('auth.signup.errors.consentsRequired')}
            </p>
          ) : null}

          <div className={signup.actions}>
            {stepIndex > 0 ? (
              <Button
                variant="outline"
                size="lg"
                disabled={submitting}
                onClick={() => {
                  setStepIndex(stepIndex - 1);
                }}
                data-cy="signup-back"
              >
                {t('auth.signup.back')}
              </Button>
            ) : null}
            {isLast ? (
              <Button type="submit" variant="primary" size="lg" loading={submitting} aria-disabled={blocked} aria-describedby={blocked ? 'signup-consents-hint' : undefined} data-cy="signup-submit">
                {t('auth.signup.submit')}
              </Button>
            ) : (
              <Button type="submit" variant="primary" size="lg" data-cy="signup-next">
                {t('auth.signup.next')}
              </Button>
            )}
          </div>
        </form>
    </AuthShell>
  );
}
