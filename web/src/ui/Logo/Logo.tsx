import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { cx } from '../cx';
import { ForkLogoIcon } from '../Icon/icons';
import styles from './Logo.module.css';

export interface LogoProps {
  /** Link target (the language home). */
  to: string;
  className?: string;
  'data-cy'?: string;
}

/** FridgeFork wordmark linking home. */
export function Logo({ to, className, 'data-cy': dataCy }: LogoProps) {
  const { t } = useTranslation();
  return (
    <Link to={to} className={cx(styles.logo, className)} aria-label={t('nav.home')} data-cy={dataCy}>
      <ForkLogoIcon size={34} />
      <span className={styles.word} aria-hidden="true">
        {t('common.appName')}
      </span>
    </Link>
  );
}
