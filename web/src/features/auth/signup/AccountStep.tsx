import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { Input } from '../../../ui/Input/Input';
import styles from '../Auth.module.css';
import { PROVIDER_NAMES, type ProviderHrefs } from '../externalProviders';
import { SocialButtons } from '../SocialButtons';
import { PasswordInput } from '../PasswordInput';
import { PasswordRulesList } from '../PasswordRulesList';
import type { ExternalSignUp, SignUpDraft, SignUpFieldErrors } from './signupModel';

export interface AccountStepProps {
  draft: SignUpDraft;
  onChange: (patch: Partial<SignUpDraft>) => void;
  errors: SignUpFieldErrors;
  /** Set in `?ext=` mode: the provider already supplied the e-mail, so there are no e-mail or password fields. */
  external?: ExternalSignUp;
  /**
   * Where each social button goes. A button shows only for a provider that has a URL: the API lists the
   * enabled providers, and the buttons are plain navigations to `/api/v1/auth/external/...`, not fetch calls.
   */
  providerHrefs?: ProviderHrefs;
  loginHref: string;
}

/** Step 1: sign up with Google, Facebook, Apple or e-mail + password. */
export function AccountStep({ draft, onChange, errors, external, providerHrefs, loginHref }: AccountStepProps) {
  const { t } = useTranslation();

  if (external) {
    const provider = PROVIDER_NAMES[external.provider];
    return (
      <p className={styles.formSuccess} role="status" data-cy="signup-external-note">
        {t('auth.signup.signedInWith', { provider, email: external.email })}
      </p>
    );
  }

  return (
    <>
      <Input
        label={t('auth.signup.fields.email')}
        type="email"
        value={draft.email}
        onChange={(event) => {
          onChange({ email: event.target.value });
        }}
        autoComplete="email"
        required
        error={errors.email}
        data-cy="signup-email"
      />
      <PasswordInput
        label={t('auth.signup.fields.password')}
        value={draft.password}
        onChange={(event) => {
          onChange({ password: event.target.value });
        }}
        autoComplete="new-password"
        required
        error={errors.password}
        data-cy="signup-password"
      />
      <PasswordRulesList password={draft.password} data-cy="signup-password-rules" ruleDataCy="signup-password-rule" />
      <SocialButtons hrefs={providerHrefs ?? {}} prefix="signup" />
      <p className={styles.alt}>
        <span>{t('auth.signup.haveAccount')}</span>
        <Link to={loginHref} className={styles.inlineLink} data-cy="signup-login-link">
          {t('auth.signup.login')}
        </Link>
      </p>
    </>
  );
}
