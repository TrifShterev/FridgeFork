import { useEffect, useId, useSyncExternalStore } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { cx } from '../../ui/cx';
import { hydrateConsent } from './consentStore';
import styles from './ConsentBanner.module.css';
import { useConsent } from './useConsent';

const subscribeNever = () => () => undefined;

export interface ConsentBannerProps {
  /** The layout has the floating tab bar: on a phone the banner sits above it. */
  aboveTabBar?: boolean;
}

/**
 * The analytics choice. Off until the visitor accepts. Accept and Reject look and weigh the same.
 * It is a region, not a dialog: focus is never trapped or moved, and the page stays usable behind it.
 * It renders after mount only, so a server render and the first client render match and nothing shifts.
 */
export function ConsentBanner({ aboveTabBar = false }: ConsentBannerProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const titleId = useId();
  const { isOpen, grant, deny } = useConsent();
  const mounted = useSyncExternalStore(subscribeNever, () => true, () => false);

  useEffect(() => {
    hydrateConsent();
  }, []);

  if (!mounted || !isOpen) return null;

  return (
    <section aria-labelledby={titleId} className={cx(styles.banner, aboveTabBar && styles.aboveTabBar)} data-cy="consent-banner">
      <div className={styles.text}>
        <h2 id={titleId} className={styles.title} data-cy="consent-title">
          {t('consent.title')}
        </h2>
        <p className={styles.body}>{t('consent.body')}</p>
      </div>
      <div className={styles.actions}>
        <Button variant="outline" size="md" onClick={deny} data-cy="consent-reject">
          {t('consent.reject')}
        </Button>
        <Button variant="outline" size="md" onClick={grant} data-cy="consent-accept">
          {t('consent.accept')}
        </Button>
        <Link to={paths.privacy(lang)} className={styles.more} data-cy="consent-more">
          {t('consent.more')}
        </Link>
      </div>
    </section>
  );
}
