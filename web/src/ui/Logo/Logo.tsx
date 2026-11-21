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

const BRAND_TAIL = 'Fork';

/** FridgeFork mark and wordmark ("Fridge" in ink, "Fork" in berry) linking home. */
export function Logo({ to, className, 'data-cy': dataCy }: LogoProps) {
  const { t } = useTranslation();
  const name = t('common.appName');
  const split = name.endsWith(BRAND_TAIL) && name.length > BRAND_TAIL.length;
  return (
    <Link to={to} className={cx(styles.logo, className)} aria-label={t('nav.home')} data-cy={dataCy}>
      <ForkLogoIcon size={44} className={styles.mark} />
      <span className={styles.word} aria-hidden="true">
        {split ? name.slice(0, -BRAND_TAIL.length) : name}
        {split ? <span className={styles.fork}>{BRAND_TAIL}</span> : null}
      </span>
    </Link>
  );
}
