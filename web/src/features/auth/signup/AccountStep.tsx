import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { Button } from '../../../ui/Button/Button';
import { Input } from '../../../ui/Input/Input';
import styles from '../Auth.module.css';
import type { ProviderHrefs } from '../externalProviders';
import { SocialButtons } from '../SocialButtons';
import { checkPasswordRules, PASSWORD_RULE_IDS } from '../passwordRules';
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

/** Step 1: sign up with Google, Facebook or e-mail + password. */
export function AccountStep({ draft, onChange, errors, external, providerHrefs, loginHref }: AccountStepProps) {
  const { t } = useTranslation();
  const [visible, setVisible] = useState(false);
  const rules = checkPasswordRules(draft.password);

  if (external) {
    const provider = external.provider === 'google' ? 'Google' : 'Facebook';
    return (
      <p className={styles.formSuccess} role="status" data-cy="signup-external-note">
        {t('auth.signup.signedInWith', { provider, email: external.email })}
      </p>
    );
  }

  const toggle = (
    <Button
      variant="link"
      size="sm"
      onClick={() => {
        setVisible((value) => !value);
      }}
      aria-pressed={visible}
      data-cy="signup-password-toggle"
    >
      {visible ? t('auth.reset.hide') : t('auth.reset.show')}
    </Button>
  );

  return (
    <>
      <SocialButtons hrefs={providerHrefs ?? {}} prefix="signup" />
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
      <Input
        label={t('auth.signup.fields.password')}
        type={visible ? 'text' : 'password'}
        value={draft.password}
        onChange={(event) => {
          onChange({ password: event.target.value });
        }}
        autoComplete="new-password"
        required
        labelAside={toggle}
        error={errors.password}
        data-cy="signup-password"
      />
      <ul className={styles.rules} aria-label={t('auth.reset.rulesTitle')} data-cy="signup-password-rules">
        {PASSWORD_RULE_IDS.map((id) => (
          <li
            key={id}
            className={rules[id] ? `${styles.rule} ${styles.ruleMet}` : styles.rule}
            data-met={rules[id]}
            data-cy={`signup-password-rule-${id}`}
          >
            {t(`auth.reset.rules.${id}`)}
          </li>
        ))}
      </ul>
      <p className={styles.alt}>
        <span>{t('auth.signup.haveAccount')}</span>
        <Link to={loginHref} className={styles.inlineLink} data-cy="signup-login-link">
          {t('auth.signup.login')}
        </Link>
      </p>
    </>
  );
}
