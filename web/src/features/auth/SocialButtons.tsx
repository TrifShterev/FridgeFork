import { useTranslation } from 'react-i18next';
import { buttonClasses } from '../../ui/Button/buttonClasses';
import styles from './Auth.module.css';
import type { ProviderHrefs } from './externalProviders';

export interface SocialButtonsProps {
  hrefs: ProviderHrefs;
  /** Selector prefix: `${prefix}-social`, `${prefix}-google`, `${prefix}-facebook`, `${prefix}-divider`. */
  prefix: string;
}

/**
 * "Continue with Google / Facebook" and the "or" divider. Renders nothing when no provider is configured.
 * The buttons are plain links: the browser navigates to the API, which redirects to the provider.
 */
export function SocialButtons({ hrefs, prefix }: SocialButtonsProps) {
  const { t } = useTranslation();
  if (!hrefs.google && !hrefs.facebook) return null;
  const look = buttonClasses({ variant: 'outline', size: 'lg', block: true });

  return (
    <>
      <div className={styles.social} data-cy={`${prefix}-social`}>
        {hrefs.google ? (
          <a href={hrefs.google} className={look} data-cy={`${prefix}-google`}>
            {t('auth.signup.google')}
          </a>
        ) : null}
        {hrefs.facebook ? (
          <a href={hrefs.facebook} className={look} data-cy={`${prefix}-facebook`}>
            {t('auth.signup.facebook')}
          </a>
        ) : null}
      </div>
      <p className={styles.divider} data-cy={`${prefix}-divider`}>
        <span>{t('auth.login.or')}</span>
      </p>
    </>
  );
}
