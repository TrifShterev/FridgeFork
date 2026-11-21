import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { paths } from '../../app/paths';
import styles from '../../app/StatusPage.module.css';
import { useLanguage } from '../../i18n/useLanguage';
import { NoIndexHead } from '../../seo/SeoHead';
import { ButtonLink } from '../../ui/Button/ButtonLink';

export interface StubPageProps {
  /** The H1 (already translated). */
  title: string;
  /** Selector prefix: `${name}-page` and `${name}-title`. */
  name: string;
  children?: ReactNode;
}

/** A public page that is not built yet: an H1 and a "coming soon" line. It is kept out of search engines until it has content. */
export function StubPage({ title, name, children }: StubPageProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  return (
    <section className={styles.page} aria-labelledby={`${name}-title`} data-cy={`${name}-page`}>
      <NoIndexHead title={title} />
      <p className={styles.eyebrow}>{t('stub.eyebrow')}</p>
      <h1 id={`${name}-title`} className={styles.title} data-cy={`${name}-title`}>
        {title}
      </h1>
      <p className={styles.body}>{t('stub.comingSoon')}</p>
      {children}
      <ButtonLink to={paths.fridge(lang)} variant="primary" size="lg" data-cy={`${name}-fridge`}>
        {t('stub.openFridge')}
      </ButtonLink>
    </section>
  );
}
