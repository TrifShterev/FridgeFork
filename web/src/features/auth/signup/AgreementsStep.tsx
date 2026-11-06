import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { paths } from '../../../app/paths';
import { useLanguage } from '../../../i18n/useLanguage';
import { Checkbox } from '../../../ui/Checkbox/Checkbox';
import { VisuallyHidden } from '../../../ui/VisuallyHidden/VisuallyHidden';
import { CONSENT_IDS, type ConsentId, type SignUpDraft, type SignUpFieldErrors } from './signupModel';
import signup from './SignUp.module.css';

export interface AgreementsStepProps {
  draft: SignUpDraft;
  onChange: (patch: Partial<SignUpDraft>) => void;
  errors: SignUpFieldErrors;
  /** The Turnstile widget (or a test stand-in), rendered under the checkboxes. */
  turnstile?: ReactNode;
}

const SELECTOR: Record<ConsentId, string> = {
  terms: 'signup-consent-terms',
  conduct: 'signup-consent-conduct',
  contentLicence: 'signup-consent-content-licence',
  privacy: 'signup-consent-privacy',
};

/** Anchors in the legal pages: the conduct and content-licence rules are sections of the Terms of Use. */
const LINK_HASH: Record<ConsentId, string> = { terms: '', conduct: '#conduct', contentLicence: '#content', privacy: '' };

/** Step 4: four separate, required, unticked consents (each links to its full text), optional 2FA and Turnstile. */
export function AgreementsStep({ draft, onChange, errors, turnstile }: AgreementsStepProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const hrefFor = (id: ConsentId) => `${id === 'privacy' ? paths.privacy(lang) : paths.terms(lang)}${LINK_HASH[id]}`;

  return (
    <>
      <p className={signup.muted}>{t('auth.signup.agreementsLead')}</p>
      <div className={signup.consents} role="group" aria-label={t('auth.signup.steps.agreements')} data-cy="signup-consents">
        {CONSENT_IDS.map((id) => (
          <Checkbox
            key={id}
            checked={draft.consents[id]}
            onChange={(checked) => {
              onChange({ consents: { ...draft.consents, [id]: checked } });
            }}
            label={t(`auth.signup.consents.${id}`)}
            description={
              // The full text opens in a new tab so the draft (kept in memory only) is not lost.
              <Link to={hrefFor(id)} target="_blank" rel="noopener noreferrer" className={signup.consentLink} data-cy={`${SELECTOR[id]}-link`}>
                {t(`auth.signup.consentLinks.${id}`)}
                <VisuallyHidden> {t('auth.signup.consentLinks.newTab')}</VisuallyHidden>
              </Link>
            }
            data-cy={SELECTOR[id]}
          />
        ))}
      </div>
      {errors.consents ? (
        <p className={signup.error} role="alert" data-cy="signup-consents-error">
          {errors.consents}
        </p>
      ) : null}
      <Checkbox
        checked={draft.enableTwoFactor}
        onChange={(checked) => {
          onChange({ enableTwoFactor: checked });
        }}
        label={t('auth.signup.consents.twoFactor')}
        description={t('auth.signup.twoFactorHint')}
        data-cy="signup-consent-two-factor"
      />
      {turnstile ? <div data-cy="signup-turnstile">{turnstile}</div> : null}
    </>
  );
}
