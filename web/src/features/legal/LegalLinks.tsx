import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import styles from './Legal.module.css';

export interface LegalLinksProps {
  className?: string;
  /** Prefix: the links get `${data-cy}-terms` and `${data-cy}-privacy`. */
  'data-cy'?: string;
  /** Extra items after the two links, such as the cookie settings button. */
  children?: ReactNode;
}

/** Links to the Terms of Use and the Privacy Notice, for footers. */
export function LegalLinks({ className, 'data-cy': dataCy, children }: LegalLinksProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  return (
    <nav aria-label={t('legal.nav')} className={className ?? styles.links} data-cy={dataCy}>
      <Link to={paths.terms(lang)} className={styles.link} data-cy={dataCy ? `${dataCy}-terms` : undefined}>
        {t('legal.terms.title')}
      </Link>
      <Link to={paths.privacy(lang)} className={styles.link} data-cy={dataCy ? `${dataCy}-privacy` : undefined}>
        {t('legal.privacy.title')}
      </Link>
      <Link to={paths.withdraw(lang)} className={styles.link} data-cy={dataCy ? `${dataCy}-withdraw` : undefined}>
        {t('legal.withdrawLink')}
      </Link>
      {children}
    </nav>
  );
}
