import { useTranslation } from 'react-i18next';
import { useLanguage } from '../i18n/useLanguage';
import { ButtonLink } from '../ui/Button/ButtonLink';
import { paths } from './paths';
import styles from './StatusPage.module.css';
import { StatusBell } from './StatusBell';

/** Shown instead of the app while the site is closed (site-status isPublic=false, or a `prelaunch` 403). */
export function ComingSoonPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  return (
    <section className={styles.page} aria-labelledby="coming-soon-title" data-cy="coming-soon">
      <StatusBell note={t('comingSoon.note')} />
      <p className={styles.eyebrow}>{t('comingSoon.eyebrow')}</p>
      <h1 id="coming-soon-title" className={styles.title} data-cy="coming-soon-title">
        {t('comingSoon.title')}
      </h1>
      <p className={styles.body}>{t('comingSoon.body')}</p>
      <ButtonLink to={paths.login(lang)} variant="outline" size="lg" data-cy="coming-soon-login">
        {t('comingSoon.staffLogin')}
      </ButtonLink>
    </section>
  );
}
