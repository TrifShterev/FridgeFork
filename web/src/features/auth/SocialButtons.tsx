import { useTranslation } from 'react-i18next';
import { cx } from '../../ui/cx';
import styles from './Auth.module.css';
import { PROVIDERS, type ProviderHrefs } from './externalProviders';
import { ProviderMark } from './ProviderMark';

export interface SocialButtonsProps {
  hrefs: ProviderHrefs;
  /** Selector prefix: `${prefix}-social`, `${prefix}-google`, `${prefix}-facebook`, `${prefix}-apple`, `${prefix}-divider`. */
  prefix: string;
}

/**
 * "Continue with Google / Facebook / Apple" and the "or" divider. Renders nothing when no provider is configured.
 * The buttons are plain links: the browser navigates to the API, which redirects to the provider.
 */
export function SocialButtons({ hrefs, prefix }: SocialButtonsProps) {
  const { t } = useTranslation();
  const enabled = PROVIDERS.filter((provider) => hrefs[provider]);
  if (enabled.length === 0) return null;

  return (
    <>
      <p className={styles.divider} data-cy={`${prefix}-divider`}>
        <span>{t('auth.login.or')}</span>
      </p>
      <div className={styles.social} data-cy={`${prefix}-social`}>
        {enabled.map((provider) => (
          <a
            key={provider}
            href={hrefs[provider]}
            className={cx(styles.socialButton, provider === 'apple' && styles.socialApple)}
            data-cy={`${prefix}-${provider}`}
          >
            <ProviderMark provider={provider} className={styles.socialMark} />
            {t(`auth.signup.${provider}`)}
          </a>
        ))}
      </div>
    </>
  );
}
